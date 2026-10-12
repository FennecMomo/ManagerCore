[CmdletBinding()]
param()
. (Join-Path $PSScriptRoot 'Deployment.Common.ps1')
Assert-Administrator
$install = Read-Installation
$service = Get-OwnedService
if ($service) {
    $null = Stop-OwnedService
    Invoke-Sc -Arguments @('delete', 'ManagerCore')
}
$rule = Get-NetFirewallRule -Name 'ManagerCore-Inbound' -ErrorAction SilentlyContinue
if ($rule) {
    $filter = $rule | Get-NetFirewallApplicationFilter
    if ($filter.Program -ne (Join-Path $install.programDirectory 'ManagerCore.Server.exe')) { throw 'Firewall rule belongs to another program and was preserved.' }
    Remove-NetFirewallRule -Name 'ManagerCore-Inbound'
}
$deadline = [DateTimeOffset]::UtcNow.AddSeconds(15)
while ((Get-CimInstance Win32_Service -Filter "Name='ManagerCore'") -and [DateTimeOffset]::UtcNow -lt $deadline) { Start-Sleep -Milliseconds 500 }
if (Get-CimInstance Win32_Service -Filter "Name='ManagerCore'") { throw 'Service is still pending deletion. Program and data were preserved; close service-management handles and verify removal again.' }
[pscustomobject]@{ status = 'SERVICE_REMOVED_DATA_PRESERVED'; programDirectory = $install.programDirectory; dataDirectory = $install.dataDirectory } | ConvertTo-Json
