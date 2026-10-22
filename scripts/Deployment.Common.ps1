Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$script:ManagerCoreServiceName = 'ManagerCore'
$script:ManagerCoreProgramDirectory = Join-Path $env:ProgramFiles 'ManagerCore'

function Invoke-PackageSharingRetry([scriptblock]$Operation) {
    for ($attempt = 0; $attempt -lt 20; $attempt++) {
        try { return & $Operation }
        catch {
            $exception = $_.Exception
            $sharing = $false
            while ($exception) {
                if (($exception.HResult -band 0xffff) -in @(32, 33)) { $sharing = $true; break }
                $exception = $exception.InnerException
            }
            if (-not $sharing -or $attempt -eq 19) { throw }
            Start-Sleep -Milliseconds 250
        }
    }
}

function Get-PackageFileHash([string]$Path) {
    # Newly published executables can be briefly held by Windows file scanners.
    return Invoke-PackageSharingRetry { (Get-FileHash -LiteralPath $Path -Algorithm SHA256 -ErrorAction Stop).Hash.ToLowerInvariant() }
}

function Assert-Administrator {
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    $principal = New-Object Security.Principal.WindowsPrincipal($identity)
    if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
        throw 'Run this script in an elevated PowerShell window.'
    }
}

function Get-SafeDirectory([string]$Path) {
    if ([string]::IsNullOrWhiteSpace($Path) -or -not [IO.Path]::IsPathRooted($Path)) { throw 'An absolute local directory is required.' }
    $full = [IO.Path]::GetFullPath($Path).TrimEnd('\', '/')
    if ($full.StartsWith('\\') -or $full -eq [IO.Path]::GetPathRoot($full).TrimEnd('\')) { throw 'UNC paths and volume roots are not allowed.' }
    $protected = @($env:ProgramFiles, ${env:ProgramFiles(x86)}, $env:ProgramData, $env:SystemRoot, $env:USERPROFILE)
    foreach ($item in $protected) {
        if ($item -and $full.Equals([IO.Path]::GetFullPath($item).TrimEnd('\'), [StringComparison]::OrdinalIgnoreCase)) { throw "Shared root directory is not allowed: $full" }
    }
    $walk = $full
    while ($walk) {
        if (Test-Path -LiteralPath $walk) {
            $entry = Get-Item -LiteralPath $walk -Force
            if (-not $entry.PSIsContainer -or ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw "Directory or ancestor is a file/reparse point: $walk" }
        }
        $parent = [IO.Directory]::GetParent($walk)
        if (-not $parent) { break }
        $walk = $parent.FullName
    }
    return $full
}

function Assert-DisjointDirectory([string]$First, [string]$Second) {
    $a = (Get-SafeDirectory $First) + '\'
    $b = (Get-SafeDirectory $Second) + '\'
    if ($a.StartsWith($b, [StringComparison]::OrdinalIgnoreCase) -or $b.StartsWith($a, [StringComparison]::OrdinalIgnoreCase)) { throw 'Package, program, data and backup directories must not overlap.' }
}

function Assert-NoReparsePoints([string]$Path) {
    foreach ($item in Get-ChildItem -LiteralPath $Path -Recurse -Force) {
        if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Reparse points are not allowed: $($item.FullName)" }
    }
}

function Read-PackageManifest([string]$Directory) {
    $root = Get-SafeDirectory $Directory
    $manifestPath = Join-Path $root 'ManagerCore.package.json'
    if (-not (Test-Path -LiteralPath $manifestPath -PathType Leaf)) { throw 'Package marker ManagerCore.package.json is missing.' }
    $manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
    if ($manifest.product -ne 'ManagerCore' -or $manifest.version -notmatch '^\d+\.\d+\.\d+$' -or @($manifest.files).Count -eq 0) { throw 'Package manifest is invalid.' }
    Assert-NoReparsePoints $root
    $seen = @{}
    foreach ($file in $manifest.files) {
        $relative = [string]$file.path
        if ($relative -match '(^[\\/]|:|\\|(^|/)\.\.?(/|$))' -or [string]::IsNullOrWhiteSpace($relative)) { throw 'Unsafe package file path.' }
        $path = [IO.Path]::GetFullPath((Join-Path $root $relative))
        if (-not $path.StartsWith($root + '\', [StringComparison]::OrdinalIgnoreCase) -or $seen.ContainsKey($relative)) { throw 'Package file escapes the directory or is duplicated.' }
        $seen[$relative] = $true
        if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { throw "Package file is missing: $relative" }
        if ((Get-Item -LiteralPath $path).Length -ne [long]$file.size -or (Get-PackageFileHash $path) -ne $file.sha256) { throw "Package checksum failed: $relative" }
    }
    if (-not $seen.ContainsKey('ManagerCore.Server.exe')) { throw 'Package does not contain ManagerCore.Server.exe.' }
    foreach ($file in Get-ChildItem -LiteralPath $root -Recurse -Force -File) {
        $relative = $file.FullName.Substring($root.Length + 1).Replace('\', '/')
        if ($relative -ne 'ManagerCore.package.json' -and -not $seen.ContainsKey($relative)) { throw "Unlisted package file: $relative" }
    }
    return $manifest
}

function Read-Installation {
    $root = Get-SafeDirectory $script:ManagerCoreProgramDirectory
    $path = Join-Path $root 'ManagerCore.install.json'
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { throw 'No owned ManagerCore installation marker was found.' }
    $install = Get-Content -LiteralPath $path -Raw | ConvertFrom-Json
    if ($install.product -ne 'ManagerCore' -or $install.programDirectory -ne $root -or $install.serviceName -ne $script:ManagerCoreServiceName) { throw 'Installation marker is invalid.' }
    $null = Get-SafeDirectory $install.dataDirectory
    Assert-DisjointDirectory $root $install.dataDirectory
    Assert-NoReparsePoints $root
    $listed = @{}
    foreach ($file in $install.files) {
        $relative = [string]$file
        if ($relative -match '(^[\\/]|:|\\|(^|/)\.\.?(/|$))' -or [string]::IsNullOrWhiteSpace($relative)) { throw 'Unsafe installed package file path.' }
        $listed[$relative] = $true
    }
    foreach ($file in Get-ChildItem -LiteralPath $root -Recurse -Force -File) {
        $relative = $file.FullName.Substring($root.Length + 1).Replace('\', '/')
        if ($relative -ne 'ManagerCore.install.json' -and -not $listed.ContainsKey($relative)) { throw "Unrelated file found in installed program directory: $relative" }
    }
    return $install
}

function Get-OwnedService {
    $service = Get-CimInstance Win32_Service -Filter "Name='ManagerCore'"
    if ($service) {
        $expected = '"' + (Join-Path $script:ManagerCoreProgramDirectory 'ManagerCore.Server.exe') + '"'
        if (-not $service.PathName.StartsWith($expected, [StringComparison]::OrdinalIgnoreCase)) { throw 'The existing ManagerCore service points to another program. No service changes were made.' }
    }
    return $service
}

function Invoke-Sc([string[]]$Arguments) {
    # Explicit Windows argument quoting also works in Windows PowerShell 5.1.
    $quoted = @($Arguments | ForEach-Object {
        $escaped = [regex]::Replace($_, '(\\*)"', '$1$1\"')
        '"' + [regex]::Replace($escaped, '(\\+)$', '$1$1') + '"'
    })
    $info = New-Object Diagnostics.ProcessStartInfo
    $info.FileName = Join-Path $env:SystemRoot 'System32\sc.exe'
    $info.Arguments = $quoted -join ' '
    $info.UseShellExecute = $false
    $info.CreateNoWindow = $true
    $info.RedirectStandardOutput = $true
    $info.RedirectStandardError = $true
    $process = [Diagnostics.Process]::Start($info)
    $output = $process.StandardOutput.ReadToEnd()
    $errorText = $process.StandardError.ReadToEnd()
    $process.WaitForExit()
    if ($process.ExitCode -ne 0) { throw ('Service Control Manager command failed: ' + $output + $errorText) }
    $process.Dispose()
}

function Stop-OwnedService {
    $service = Get-OwnedService
    $wasRunning = $service -and $service.State -ne 'Stopped'
    if ($wasRunning) {
        Stop-Service -Name $script:ManagerCoreServiceName -ErrorAction Stop
        (Get-Service -Name $script:ManagerCoreServiceName).WaitForStatus('Stopped', [TimeSpan]::FromSeconds(30))
    }
    return [bool]$wasRunning
}

function Grant-DataAccess([string]$Directory) {
    $root = Get-SafeDirectory $Directory
    Assert-NoReparsePoints $root
    $acl = New-Object Security.AccessControl.DirectorySecurity
    $acl.SetAccessRuleProtection($true, $false)
    foreach ($entry in @(@('S-1-5-18', 'FullControl'), @('S-1-5-32-544', 'FullControl'), @('S-1-5-19', 'Modify'))) {
        $sid = New-Object Security.Principal.SecurityIdentifier($entry[0])
        $rule = New-Object Security.AccessControl.FileSystemAccessRule($sid, $entry[1], 'ContainerInherit,ObjectInherit', 'None', 'Allow')
        $null = $acl.AddAccessRule($rule)
    }
    Set-Acl -LiteralPath $root -AclObject $acl
    foreach ($entry in Get-ChildItem -LiteralPath $root -Force) {
        & icacls.exe $entry.FullName /reset /T /C /Q | Out-Null
        if ($LASTEXITCODE -ne 0) { throw 'Could not apply inherited data permissions.' }
    }
}

function Copy-DirectoryContents([string]$Source, [string]$Target) {
    $sourceRoot = Get-SafeDirectory $Source
    $targetRoot = Get-SafeDirectory $Target
    Assert-DisjointDirectory $sourceRoot $targetRoot
    Assert-NoReparsePoints $sourceRoot
    $null = New-Item -ItemType Directory -Path $targetRoot -Force
    foreach ($entry in Get-ChildItem -LiteralPath $sourceRoot -Force) { Copy-Item -LiteralPath $entry.FullName -Destination $targetRoot -Recurse -Force }
}

function New-ManagerCoreBackup([string]$Destination, $Install) {
    $target = Get-SafeDirectory $Destination
    Assert-DisjointDirectory $target $Install.programDirectory
    Assert-DisjointDirectory $target $Install.dataDirectory
    if (Test-Path -LiteralPath $target) { throw 'Backup destination must be a new directory.' }
    $dataMarker = Join-Path $Install.dataDirectory 'ManagerCore.data.json'
    if (-not (Test-Path -LiteralPath $dataMarker -PathType Leaf)) { throw 'Data ownership marker is missing; refusing an incomplete backup.' }
    $null = New-Item -ItemType Directory -Path $target
    Grant-DataAccess $target
    Copy-DirectoryContents $Install.programDirectory (Join-Path $target 'program')
    Copy-DirectoryContents $Install.dataDirectory (Join-Path $target 'data')
    $files = @(Get-ChildItem -LiteralPath $target -Recurse -Force -File | ForEach-Object {
        @{ path = $_.FullName.Substring($target.Length + 1).Replace('\', '/'); size = $_.Length; sha256 = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant() }
    })
    foreach ($file in $files) {
        if ($file.path.StartsWith('program/', [StringComparison]::Ordinal)) { $source = Join-Path $Install.programDirectory $file.path.Substring(8) }
        elseif ($file.path.StartsWith('data/', [StringComparison]::Ordinal)) { $source = Join-Path $Install.dataDirectory $file.path.Substring(5) }
        else { throw 'Unexpected backup content.' }
        if ((Get-Item -LiteralPath $source).Length -ne $file.size -or (Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash -ne $file.sha256) { throw 'Source changed or backup copy does not match. Leave all instances stopped and retry backup.' }
    }
    @{ product = 'ManagerCore'; createdUtc = [DateTimeOffset]::UtcNow.ToString('O'); installation = $Install; files = $files } | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $target 'ManagerCore.backup.json') -Encoding UTF8
    $null = Test-ManagerCoreBackup $target
    return $target
}

function Test-ManagerCoreBackup([string]$Directory) {
    $root = Get-SafeDirectory $Directory
    Assert-NoReparsePoints $root
    $manifest = Get-Content -LiteralPath (Join-Path $root 'ManagerCore.backup.json') -Raw | ConvertFrom-Json
    if ($manifest.product -ne 'ManagerCore' -or @($manifest.files).Count -eq 0) { throw 'Invalid backup manifest.' }
    $seen = @{}
    foreach ($file in $manifest.files) {
        $relative = [string]$file.path
        if ($relative -notmatch '^(program|data)/' -or $relative -match '(:|\\|(^|/)\.\.?(/|$))' -or $seen.ContainsKey($relative)) { throw 'Unsafe or duplicated backup file path.' }
        $path = [IO.Path]::GetFullPath((Join-Path $root $relative))
        if (-not $path.StartsWith($root + '\', [StringComparison]::OrdinalIgnoreCase)) { throw 'Backup file path escapes its directory.' }
        $seen[$relative] = $true
        if (-not (Test-Path -LiteralPath $path -PathType Leaf) -or (Get-Item -LiteralPath $path).Length -ne [long]$file.size -or (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ne $file.sha256) { throw "Backup checksum failed: $relative" }
    }
    if (-not $seen.ContainsKey('data/ManagerCore.data.json') -or -not $seen.ContainsKey('program/ManagerCore.install.json')) { throw 'Backup is missing ownership/configuration markers.' }
    foreach ($file in Get-ChildItem -LiteralPath $root -Recurse -Force -File) {
        $relative = $file.FullName.Substring($root.Length + 1).Replace('\', '/')
        if ($relative -ne 'ManagerCore.backup.json' -and -not $seen.ContainsKey($relative)) { throw "Unlisted backup file: $relative" }
    }
    return $manifest
}

function Wait-ManagerCoreReady([int]$Port, [string]$ListenAddress, [string]$Version) {
    $hostAddress = if ($ListenAddress -eq '0.0.0.0') { '127.0.0.1' } elseif ($ListenAddress -eq '::') { '[::1]' } elseif ($ListenAddress.Contains(':')) { '[' + $ListenAddress + ']' } else { $ListenAddress }
    $url = 'http://' + $hostAddress + ':' + $Port + '/health/ready'
    $deadline = [DateTimeOffset]::UtcNow.AddSeconds(45)
    while ([DateTimeOffset]::UtcNow -lt $deadline) {
        $service = Get-Service -Name $script:ManagerCoreServiceName -ErrorAction Stop
        if ($service.Status -eq 'Stopped') { throw 'ManagerCore stopped before readiness. Check Windows Event Viewer and restore the complete backup if necessary.' }
        try {
            $ready = Invoke-RestMethod -Uri $url -TimeoutSec 2
            $runtime = Get-OwnedService
            $listener = @(Get-NetTCPConnection -LocalPort $Port -State Listen -ErrorAction SilentlyContinue | Where-Object { $_.OwningProcess -eq $runtime.ProcessId })
            if ($ready.status -eq 'ready' -and $ready.version -eq $Version -and $listener.Count -gt 0) { return $url }
        } catch { }
        Start-Sleep -Seconds 1
    }
    throw "Readiness was not confirmed at $url. The installation is not accepted."
}
