[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',
    [switch]$NoBuild
)

$ErrorActionPreference = 'Stop'
$workspaceDirectory = Split-Path -Parent $PSScriptRoot
$testProject = Join-Path $workspaceDirectory 'ManagerCore.Tests\ManagerCore.Tests.csproj'
$testArguments = @('test', $testProject, '-c', $Configuration, '--logger', 'console;verbosity=minimal')
if ($NoBuild) { $testArguments += '--no-build' }
& dotnet @testArguments
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
& git -C $workspaceDirectory diff --check
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
Write-Host 'ManagerCore 自动化接口检查与补丁格式检查通过。'
