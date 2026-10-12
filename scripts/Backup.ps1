[CmdletBinding()]
param([Parameter(Mandatory = $true)][string]$Destination)
. (Join-Path $PSScriptRoot 'Deployment.Common.ps1')
Assert-Administrator
$install = Read-Installation
$target = Get-SafeDirectory $Destination
Assert-DisjointDirectory $target $install.programDirectory
Assert-DisjointDirectory $target $install.dataDirectory
if (Test-Path -LiteralPath $target) { throw 'Backup destination must be a new directory.' }
$wasRunning = Stop-OwnedService
$success = $false
try {
    $backup = New-ManagerCoreBackup $target $install
    $success = $true
    [pscustomobject]@{ status = 'BACKUP_COMPLETE'; directory = $backup; version = $install.version } | ConvertTo-Json
} finally {
    if ($wasRunning -and $success) {
        Start-Service -Name ManagerCore
        (Get-Service -Name ManagerCore).WaitForStatus('Running', [TimeSpan]::FromSeconds(30))
        $null = Wait-ManagerCoreReady $install.port $install.listenAddress $install.version
    } elseif ($wasRunning -and -not $success) { Write-Warning 'Backup failed; ManagerCore remains stopped to preserve a consistent recovery state.' }
}
