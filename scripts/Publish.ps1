[CmdletBinding()]
param([ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version = '0.8.1', [switch]$SideBySide)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'Deployment.Common.ps1')
$repository = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$dist = Join-Path $repository 'dist'
$folderName = if ($SideBySide) { "ManagerCore-$Version-win-x64" } else { 'ManagerCore-win-x64' }
$output = Get-SafeDirectory (Join-Path $dist $folderName)
if (-not $output.StartsWith($repository.TrimEnd('\') + '\dist\', [StringComparison]::OrdinalIgnoreCase)) { throw 'Publish output must stay inside this repository dist directory.' }
$running = @(Get-CimInstance Win32_Process -Filter "Name='ManagerCore.Server.exe'" | Where-Object { $_.ExecutablePath -and $_.ExecutablePath.Equals((Join-Path $output 'ManagerCore.Server.exe'), [StringComparison]::OrdinalIgnoreCase) })
if ($running.Count -gt 0) { throw 'The package is running. Stop it before replacing, or publish with -SideBySide.' }
if (Test-Path -LiteralPath $output) {
    $null = Read-PackageManifest $output
    Remove-Item -LiteralPath $output -Recurse -Force
}
$null = New-Item -ItemType Directory -Path $output -Force
try {
    & dotnet publish (Join-Path $repository 'ManagerCore.Server\ManagerCore.Server.csproj') -c Release -r win-x64 --self-contained true '-p:PublishSingleFile=true' '-p:IncludeNativeLibrariesForSelfExtract=true' '-p:DebugType=None' "-p:Version=$Version" "-p:InformationalVersion=$Version" -o $output
    if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed.' }
    foreach ($name in @('scripts', 'docs', 'skills', 'README.md')) {
        $source = Join-Path $repository $name
        if (-not (Test-Path -LiteralPath $source)) { continue }
        if (Test-Path -LiteralPath $source -PathType Leaf) { Copy-Item -LiteralPath $source -Destination $output; continue }
        foreach ($file in @(Get-ChildItem -LiteralPath $source -Recurse -File | Where-Object { $_.FullName -notmatch '[\\/](__pycache__|node_modules|bin|obj)[\\/]' -and $_.Extension -ne '.pyc' -and $_.Name -ne 'connection.json' })) {
            $destination = Join-Path (Join-Path $output $name) $file.FullName.Substring($source.Length + 1)
            $null = New-Item -ItemType Directory -Path (Split-Path $destination -Parent) -Force
            Copy-Item -LiteralPath $file.FullName -Destination $destination
        }
    }
    $exampleTarget = Join-Path $output 'examples\FeedbackClient'
    $null = New-Item -ItemType Directory -Path $exampleTarget -Force
    foreach ($name in @('FeedbackClient.csproj', 'Program.cs', 'README.md')) {
        Copy-Item -LiteralPath (Join-Path $repository ('examples\FeedbackClient\' + $name)) -Destination $exampleTarget
    }
    # Copy only SDK sources and its pinned tool; never include build outputs or local caches.
    foreach ($folder in @('ManagerCore.Updates', 'examples\UpdateClient')) {
        $sourceRoot = Join-Path $repository $folder
        foreach ($file in @(Get-ChildItem -LiteralPath $sourceRoot -Recurse -File | Where-Object { $_.FullName.Substring($sourceRoot.Length + 1) -notmatch '^(bin|obj)[\\/]' })) {
            $destination = Join-Path (Join-Path $output $folder) $file.FullName.Substring($sourceRoot.Length + 1)
            $null = New-Item -ItemType Directory -Path (Split-Path $destination -Parent) -Force
            Copy-Item -LiteralPath $file.FullName -Destination $destination
        }
    }
    $files = @(Get-ChildItem -LiteralPath $output -Recurse -File | ForEach-Object {
        @{ path = $_.FullName.Substring($output.Length + 1).Replace('\', '/'); size = $_.Length; sha256 = Get-PackageFileHash $_.FullName }
    })
    @{ product = 'ManagerCore'; version = $Version; createdUtc = [DateTimeOffset]::UtcNow.ToString('O'); files = $files } | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $output 'ManagerCore.package.json') -Encoding UTF8
    $null = Read-PackageManifest $output
    $zip = Join-Path $dist ("ManagerCore-$Version-win-x64.zip")
    if (Test-Path -LiteralPath $zip) { Remove-Item -LiteralPath $zip -Force }
    Invoke-PackageSharingRetry { Compress-Archive -Path (Join-Path $output '*') -DestinationPath $zip -CompressionLevel Optimal -Force }
    [pscustomobject]@{ status = 'PACKAGE_READY'; version = $Version; directory = $output; archive = $zip; sha256 = Get-PackageFileHash $zip } | ConvertTo-Json
} catch {
    Write-Warning ('Publish failed. Incomplete output remains at ' + $output + '. ' + $_.Exception.Message)
    throw
}
