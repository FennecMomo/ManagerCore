[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$PackagePath,
    [string]$DataDirectory = (Join-Path $env:ProgramData 'ManagerCore'),
    [ValidateRange(1, 65535)][int]$Port = 5088,
    [ValidateRange(0, 65535)][int]$HttpPort = 80,
    [string]$ListenAddress = '0.0.0.0'
)
. (Join-Path $PSScriptRoot 'Deployment.Common.ps1')
Assert-Administrator
if ($HttpPort -ne 0 -and $HttpPort -eq $Port) { throw "HttpPort must differ from Port, or be 0 to disable it." }
$parsedAddress = $null
if (-not [Net.IPAddress]::TryParse($ListenAddress, [ref]$parsedAddress)) { throw 'ListenAddress must be an IP address.' }
$package = Get-SafeDirectory $PackagePath
$program = Get-SafeDirectory $script:ManagerCoreProgramDirectory
$data = Get-SafeDirectory $DataDirectory
Assert-DisjointDirectory $package $program
Assert-DisjointDirectory $package $data
Assert-DisjointDirectory $program $data
$manifest = Read-PackageManifest $package
$oldInstall = $null
$backup = $null
$service = Get-OwnedService
if (Test-Path -LiteralPath $program) {
    if (@(Get-ChildItem -LiteralPath $program -Force).Count -gt 0) { $oldInstall = Read-Installation }
}
if ($service -and -not $oldInstall) { throw 'Service exists without an owned installation marker.' }
if ($oldInstall -and $oldInstall.dataDirectory -ne $data) { throw 'Changing DataDirectory during upgrade is not supported. Restore/move data separately while stopped.' }
if (Test-Path -LiteralPath $data) {
    Assert-NoReparsePoints $data
    if (@(Get-ChildItem -LiteralPath $data -Force).Count -gt 0) {
        $markerPath = Join-Path $data 'ManagerCore.data.json'
        if (-not (Test-Path -LiteralPath $markerPath -PathType Leaf)) { throw 'Nonempty data directory is not marked as ManagerCore data; no files were changed.' }
        $marker = Get-Content -LiteralPath $markerPath -Raw | ConvertFrom-Json
        if ($marker.product -ne 'ManagerCore') { throw 'Data ownership marker is invalid.' }
    }
}
$firewallName = 'ManagerCore-Inbound'
$firewall = Get-NetFirewallRule -Name $firewallName -ErrorAction SilentlyContinue
if ($firewall) {
    $filter = $firewall | Get-NetFirewallApplicationFilter
    if ($filter.Program -ne (Join-Path $program 'ManagerCore.Server.exe')) { throw 'Existing firewall rule belongs to another program; no changes were made.' }
}
$wasRunning = Stop-OwnedService
try {
    if ($oldInstall) {
        $backupDirectory = Join-Path (Join-Path $env:ProgramData 'ManagerCoreBackups') ([DateTime]::UtcNow.ToString('yyyyMMddTHHmmssZ') + '-' + [Guid]::NewGuid().ToString('N'))
        $backup = New-ManagerCoreBackup $backupDirectory $oldInstall
    }
    $null = New-Item -ItemType Directory -Path $program -Force
    $null = New-Item -ItemType Directory -Path $data -Force
    Grant-DataAccess $data
    @{ product = 'ManagerCore'; dataDirectory = $data } | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $data 'ManagerCore.data.json') -Encoding UTF8
    Copy-DirectoryContents $package $program
    $newFiles = @('ManagerCore.package.json') + @($manifest.files | ForEach-Object { [string]$_.path })
    if ($oldInstall) {
        foreach ($relative in $oldInstall.files) {
            if ($newFiles -notcontains $relative) {
                $oldFile = [IO.Path]::GetFullPath((Join-Path $program $relative))
                if (-not $oldFile.StartsWith($program + '\', [StringComparison]::OrdinalIgnoreCase)) { throw 'Unsafe prior package file path.' }
                if (Test-Path -LiteralPath $oldFile -PathType Leaf) { Remove-Item -LiteralPath $oldFile -Force }
            }
        }
    }
    $install = @{ product = 'ManagerCore'; version = $manifest.version; serviceName = 'ManagerCore'; programDirectory = $program; dataDirectory = $data; port = $Port; httpPort = $HttpPort; listenAddress = $ListenAddress; installedUtc = [DateTimeOffset]::UtcNow.ToString('O'); files = $newFiles }
    $install | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $program 'ManagerCore.install.json') -Encoding UTF8
    $exe = Join-Path $program 'ManagerCore.Server.exe'
    & icacls.exe $program /grant '*S-1-5-19:(OI)(CI)RX' /T /C /Q | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Could not grant LocalService access to program files.' }
    $command = '"' + $exe + '" --data-dir "' + $data + '" --listen-address ' + $ListenAddress + ' --port ' + $Port + ' --http-port ' + $HttpPort
    if ($service) { Invoke-Sc -Arguments @('config', 'ManagerCore', 'binPath=', $command, 'start=', 'delayed-auto', 'obj=', 'NT AUTHORITY\LocalService') }
    else { Invoke-Sc -Arguments @('create', 'ManagerCore', 'binPath=', $command, 'start=', 'delayed-auto', 'obj=', 'NT AUTHORITY\LocalService', 'DisplayName=', 'ManagerCore') }
    Invoke-Sc -Arguments @('description', 'ManagerCore', 'ManagerCore software management and feedback platform')
    if ($firewall) { Remove-NetFirewallRule -Name $firewallName }
    $listenPorts = @($Port); if ($HttpPort -gt 0) { $listenPorts += $HttpPort }
    $null = New-NetFirewallRule -Name $firewallName -DisplayName 'ManagerCore LAN (Private subnet)' -Direction Inbound -Action Allow -Protocol TCP -LocalPort $listenPorts -Program $exe -Profile Private -RemoteAddress LocalSubnet
    Start-Service -Name ManagerCore
    (Get-Service -Name ManagerCore).WaitForStatus('Running', [TimeSpan]::FromSeconds(30))
    $ready = Wait-ManagerCoreReady $Port $ListenAddress $manifest.version
    $verified = Get-OwnedService
    $delayed = (Get-ItemProperty -LiteralPath 'HKLM:\SYSTEM\CurrentControlSet\Services\ManagerCore' -Name DelayedAutoStart).DelayedAutoStart
    if ($verified.StartName -ne 'NT AUTHORITY\LocalService' -or $verified.State -ne 'Running' -or $verified.StartMode -ne 'Auto' -or $delayed -ne 1) { throw 'Service identity/state/startup verification failed.' }
    [pscustomobject]@{ status = 'SERVICE_READY'; version = $manifest.version; readiness = $ready; dataDirectory = $data; backup = $backup; note = 'A second LAN device and reboot acceptance are still required.' } | ConvertTo-Json
} catch {
    try { $null = Stop-OwnedService } catch { }
    Write-Error ('Installation failed. Service was left stopped. Backup: ' + $backup + '. Restore matching program and data together before starting old code. ' + $_.Exception.Message)
    throw
}
