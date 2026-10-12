[CmdletBinding()]
param()
# Isolated file/manifest checks. Does not register services or change ACL/firewall.
. (Join-Path $PSScriptRoot 'Deployment.Common.ps1')
$repository = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$scratchParent = Get-SafeDirectory (Join-Path $repository 'examples\FeedbackClient\obj')
$scratch = Get-SafeDirectory (Join-Path $scratchParent ('deployment-check-' + [Guid]::NewGuid().ToString('N')))
$null = New-Item -ItemType Directory -Path $scratch -Force
$checks = 0
function Expect-Rejection([scriptblock]$Action, [string]$Name) {
    $rejected = $false
    try { & $Action | Out-Null } catch { $rejected = $true }
    if (-not $rejected) { throw "Expected rejection: $Name" }
    $script:checks++
    Write-Output ('PASS ' + $Name)
}
function Save-Json($Value, [string]$Path) { $Value | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath $Path -Encoding UTF8 }
# ACL assignment is tested only in administrator acceptance. This test confines
# files to the current user's sandbox and leaves inherited permissions unchanged.
function Grant-DataAccess([string]$Directory) { $null = Get-SafeDirectory $Directory }
try {
    $package = Join-Path $scratch 'package'
    $null = New-Item -ItemType Directory -Path $package
    $exe = Join-Path $package 'ManagerCore.Server.exe'
    [IO.File]::WriteAllText($exe, 'isolated-package-fixture')
    $entry = @{ path = 'ManagerCore.Server.exe'; size = (Get-Item -LiteralPath $exe).Length; sha256 = (Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash }
    $manifest = @{ product = 'ManagerCore'; version = '0.1.0'; files = @($entry) }
    $manifestPath = Join-Path $package 'ManagerCore.package.json'
    Save-Json $manifest $manifestPath
    $null = Read-PackageManifest $package
    $checks++; 'PASS package-checksum'
    [IO.File]::AppendAllText($exe, 'tampered')
    Expect-Rejection { Read-PackageManifest $package } 'package-tamper-rejected'
    [IO.File]::WriteAllText($exe, 'isolated-package-fixture')
    $entry.path = '../outside.exe'
    Save-Json $manifest $manifestPath
    Expect-Rejection { Read-PackageManifest $package } 'package-traversal-rejected'
    $entry.path = 'ManagerCore.Server.exe'
    Save-Json $manifest $manifestPath
    [IO.File]::WriteAllText((Join-Path $package 'unrelated.txt'), 'unlisted')
    Expect-Rejection { Read-PackageManifest $package } 'package-unlisted-file-rejected'
    Remove-Item -LiteralPath (Join-Path $package 'unrelated.txt')
    Expect-Rejection { Assert-DisjointDirectory $package (Join-Path $package 'nested') } 'overlapping-directory-rejected'
    Expect-Rejection { Get-SafeDirectory ([IO.Path]::GetPathRoot($scratch)) } 'volume-root-rejected'

    $program = Join-Path $scratch 'program'
    $data = Join-Path $scratch 'data'
    $null = New-Item -ItemType Directory -Path $program, (Join-Path $data 'attachments\ready'), (Join-Path $data 'keys') -Force
    Copy-DirectoryContents $package $program
    $install = [pscustomobject]@{ product = 'ManagerCore'; version = '0.1.0'; programDirectory = $program; dataDirectory = $data; serviceName = 'ManagerCore'; port = 5088; listenAddress = '127.0.0.1'; files = @('ManagerCore.Server.exe', 'ManagerCore.package.json') }
    Save-Json $install (Join-Path $program 'ManagerCore.install.json')
    Save-Json @{ product = 'ManagerCore' } (Join-Path $data 'ManagerCore.data.json')
    foreach ($relative in @('managercore.db', 'managercore.db-wal', 'managercore.db-shm', 'attachments\ready\file.bin', 'keys\key.xml')) { [IO.File]::WriteAllText((Join-Path $data $relative), ('fixture-' + $relative)) }
    $backup = New-ManagerCoreBackup (Join-Path $scratch 'backup') $install
    $checked = Test-ManagerCoreBackup $backup
    if (@($checked.files).Count -ne 9) { throw 'Full program/database/sidecar/attachment/key backup was not preserved.' }
    $checks++; 'PASS complete-backup-and-checksums'
    [IO.File]::AppendAllText((Join-Path $backup 'data\keys\key.xml'), 'tampered')
    Expect-Rejection { Test-ManagerCoreBackup $backup } 'backup-tamper-rejected'
    [IO.File]::WriteAllText((Join-Path $backup 'data\keys\key.xml'), 'fixture-keys\key.xml')
    $backupManifestPath = Join-Path $backup 'ManagerCore.backup.json'
    $backupManifest = Get-Content -LiteralPath $backupManifestPath -Raw | ConvertFrom-Json
    $backupManifest.files[0].path = 'data/../../outside'
    Save-Json $backupManifest $backupManifestPath
    Expect-Rejection { Test-ManagerCoreBackup $backup } 'backup-traversal-rejected'
    [pscustomobject]@{ status = 'DEPLOYMENT_FILE_CHECKS_PASSED'; checks = $checks; exclusions = 'Windows service, ACL, firewall, startup and LAN acceptance were not executed.' } | ConvertTo-Json
} finally {
    $resolved = Get-SafeDirectory $scratch
    if (-not $resolved.StartsWith($scratchParent + '\', [StringComparison]::OrdinalIgnoreCase) -or -not [IO.Path]::GetFileName($resolved).StartsWith('deployment-check-')) { throw 'Unsafe test cleanup path.' }
    Remove-Item -LiteralPath $resolved -Recurse -Force
}
