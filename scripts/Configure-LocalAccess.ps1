[CmdletBinding(SupportsShouldProcess = $true, ConfirmImpact = 'Medium')]
param(
    [string]$Address = '127.0.0.1',
    [switch]$OpenFirewall
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Get-UpdatedHostsText([string]$Text, [string]$TargetAddress) {
    $hostname = 'root.internal'
    $newlineMatch = [regex]::Match($Text, '\r\n|\r|\n')
    $newline = if ($newlineMatch.Success) { $newlineMatch.Value } else { "`r`n" }
    $result = New-Object Text.StringBuilder
    $mapped = $false
    foreach ($line in [regex]::Matches($Text, '(?<body>[^\r\n]*)(?<ending>\r\n|\r|\n|$)')) {
        if ($line.Length -eq 0) { continue }
        $body = $line.Groups['body'].Value
        $ending = $line.Groups['ending'].Value
        $commentOffset = $body.IndexOf('#')
        $active = if ($commentOffset -ge 0) { $body.Substring(0, $commentOffset) } else { $body }
        $comment = if ($commentOffset -ge 0) { $body.Substring($commentOffset) } else { '' }
        $parts = [regex]::Match($active, '^(?<indent>[ \t]*)(?<address>\S+)(?<separator>[ \t]+)(?<names>.*)$')
        $existingAddress = $null
        if (-not $parts.Success -or -not [Net.IPAddress]::TryParse($parts.Groups['address'].Value, [ref]$existingAddress)) {
            [void]$result.Append($line.Value)
            continue
        }
        $names = $parts.Groups['names'].Value
        $tokens = @([regex]::Matches($names, '\S+'))
        $targets = @($tokens | Where-Object { $_.Value -ieq $hostname })
        if ($targets.Count -eq 0) { [void]$result.Append($line.Value); continue }
        $aliases = @($tokens | Where-Object { $_.Value -ine $hostname })
        if ($aliases.Count -gt 0) {
            # Keep every other alias on its original address, including comments.
            $remaining = [regex]::Replace($names, '(?i)(?<!\S)root\.internal(?!\S)', '')
            [void]$result.Append($parts.Groups['indent'].Value + $parts.Groups['address'].Value + $parts.Groups['separator'].Value + $remaining + $comment)
            [void]$result.Append($(if ($ending) { $ending } else { $newline }))
            if (-not $mapped) { [void]$result.Append($TargetAddress + "`t" + $hostname + $newline); $mapped = $true }
        } elseif (-not $mapped) {
            $trailingSpace = [regex]::Match($names, '[ \t]*$').Value
            [void]$result.Append($parts.Groups['indent'].Value + $TargetAddress + "`t" + $hostname + $trailingSpace + $comment + $ending)
            $mapped = $true
        } else {
            # Remove duplicate mappings, retaining any comment as a comment line.
            [void]$result.Append($parts.Groups['indent'].Value + $comment + $ending)
        }
    }
    if (-not $mapped) {
        if ($result.Length -gt 0 -and $result[$result.Length - 1] -ne "`n" -and $result[$result.Length - 1] -ne "`r") { [void]$result.Append($newline) }
        [void]$result.Append($TargetAddress + "`t" + $hostname + $newline)
    }
    return $result.ToString()
}

function Read-HostsDocument([string]$Path) {
    $bytes = [IO.File]::ReadAllBytes($Path)
    $offset = 0
    $encoding = [Text.Encoding]::GetEncoding(28591)
    # Without a BOM, one-byte decoding preserves every existing byte, including
    # UTF-8 or legacy-encoded comments. All newly inserted text is ASCII.
    if ($bytes.Length -ge 4 -and (($bytes[0] -eq 255 -and $bytes[1] -eq 254 -and $bytes[2] -eq 0 -and $bytes[3] -eq 0) -or ($bytes[0] -eq 0 -and $bytes[1] -eq 0 -and $bytes[2] -eq 254 -and $bytes[3] -eq 255))) { throw 'UTF-32 hosts files are not supported; no changes were made.' }
    if ($bytes.Length -ge 3 -and $bytes[0] -eq 239 -and $bytes[1] -eq 187 -and $bytes[2] -eq 191) { $encoding = New-Object Text.UTF8Encoding($false, $true); $offset = 3 }
    elseif ($bytes.Length -ge 2 -and $bytes[0] -eq 255 -and $bytes[1] -eq 254) { $encoding = New-Object Text.UnicodeEncoding($false, $false, $true); $offset = 2 }
    elseif ($bytes.Length -ge 2 -and $bytes[0] -eq 254 -and $bytes[1] -eq 255) { $encoding = New-Object Text.UnicodeEncoding($true, $false, $true); $offset = 2 }
    elseif ($bytes -contains [byte]0) { throw 'Unsupported hosts encoding; no changes were made.' }
    $preamble = New-Object byte[] $offset
    if ($offset -gt 0) { [Array]::Copy($bytes, 0, $preamble, 0, $offset) }
    return [pscustomobject]@{ Bytes = $bytes; Text = $encoding.GetString($bytes, $offset, $bytes.Length - $offset); Encoding = $encoding; Preamble = $preamble }
}

function Test-LocalAdministrator {
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    try { return (New-Object Security.Principal.WindowsPrincipal($identity)).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator) }
    finally { $identity.Dispose() }
}

$phase = 'preflight'
$hostsChanged = $false
$hostsWriteAttempted = $false
$backup = $null
$firewallState = 'not_requested'
try {
    if ([Environment]::OSVersion.Platform -ne [PlatformID]::Win32NT) { throw 'This script requires Windows.' }
    $ip = $null
    if (-not [Net.IPAddress]::TryParse($Address, [ref]$ip) -or $ip.AddressFamily -ne [Net.Sockets.AddressFamily]::InterNetwork) { throw 'Address must be an IPv4 address; no network adapter is selected automatically.' }
    $Address = $ip.ToString()
    $isAdministrator = Test-LocalAdministrator
    if (-not $isAdministrator -and -not $WhatIfPreference) { throw 'Administrator permission is required. Open an elevated PowerShell window, or use -WhatIf for a read-only preview. No machine configuration was changed.' }
    $hostsPath = Join-Path $env:SystemRoot 'System32\drivers\etc\hosts'
    $phase = 'read_hosts'
    $document = Read-HostsDocument $hostsPath
    $updated = Get-UpdatedHostsText $document.Text $Address
    $wouldChangeHosts = $updated -cne $document.Text
    if ($wouldChangeHosts -and $PSCmdlet.ShouldProcess($hostsPath, "Back up hosts and map only root.internal to $Address")) {
        $phase = 'write_hosts'
        $replacement = [byte[]]($document.Preamble + $document.Encoding.GetBytes($updated))
        $handle = New-Object IO.FileStream($hostsPath, [IO.FileMode]::Open, [IO.FileAccess]::ReadWrite, [IO.FileShare]::Read)
        try {
            $current = New-Object byte[] $handle.Length
            $read = 0
            while ($read -lt $current.Length) {
                $count = $handle.Read($current, $read, $current.Length - $read)
                if ($count -eq 0) { throw 'Could not read the complete hosts file.' }
                $read += $count
            }
            if ([Convert]::ToBase64String($current) -cne [Convert]::ToBase64String($document.Bytes)) { throw 'The hosts file changed during preflight; rerun the script. No hosts content was written.' }
            $backup = $hostsPath + '.managercore-' + [DateTime]::UtcNow.ToString('yyyyMMddTHHmmssfffZ') + '-' + [Guid]::NewGuid().ToString('N') + '.bak'
            $backupHandle = New-Object IO.FileStream($backup, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None)
            try { $backupHandle.Write($current, 0, $current.Length); $backupHandle.Flush($true) }
            finally { $backupHandle.Dispose() }
            $handle.Position = 0
            $hostsWriteAttempted = $true
            $handle.Write($replacement, 0, $replacement.Length)
            $handle.SetLength($replacement.Length)
            $handle.Flush($true)
            $hostsChanged = $true
        } finally { $handle.Dispose() }
        $verified = Read-HostsDocument $hostsPath
        if ($verified.Text -cne $updated) { throw 'The hosts write could not be verified. Use the reported backup for recovery.' }
    }
    if ($OpenFirewall) {
        $ruleName = 'ManagerCore-HTTP80-PrivateSubnet'
        $description = 'ManagerCore local access: root.internal; TCP 80; Private LocalSubnet.'
        if ($PSCmdlet.ShouldProcess($ruleName, 'Allow inbound TCP port 80 only on Private networks from LocalSubnet')) {
            $phase = 'configure_firewall'
            $rule = $null
            try { $rule = Get-NetFirewallRule -PolicyStore PersistentStore -Name $ruleName -ErrorAction Stop }
            catch { if ($_.CategoryInfo.Category -ne [Management.Automation.ErrorCategory]::ObjectNotFound) { throw } }
            if ($rule) {
                if ($rule.Description -ne $description) { throw 'A firewall rule with this name belongs to another configuration and was preserved.' }
                $portFilter = $rule | Get-NetFirewallPortFilter -ErrorAction Stop
                $addressFilter = $rule | Get-NetFirewallAddressFilter -ErrorAction Stop
                if ($rule.Enabled -ne 'True' -or $rule.Direction -ne 'Inbound' -or $rule.Action -ne 'Allow' -or $rule.Profile.ToString() -ne 'Private' -or $portFilter.Protocol -notin @('TCP', '6') -or @($portFilter.LocalPort).Count -ne 1 -or $portFilter.LocalPort -ne '80' -or @($addressFilter.RemoteAddress).Count -ne 1 -or $addressFilter.RemoteAddress -ne 'LocalSubnet') { throw 'The managed firewall rule has different settings. Review that exact rule before rerunning; it was preserved.' }
                $firewallState = 'unchanged'
            } else {
                $null = New-NetFirewallRule -PolicyStore PersistentStore -Name $ruleName -DisplayName 'ManagerCore HTTP (Private subnet)' -Group 'ManagerCore' -Description $description -Enabled True -Direction Inbound -Action Allow -Protocol TCP -LocalPort 80 -Profile Private -RemoteAddress LocalSubnet -ErrorAction Stop
                $firewallState = 'created'
            }
        } elseif ($WhatIfPreference) { $firewallState = 'what_if' }
        else { $firewallState = 'skipped' }
    }
    $skipped = ($wouldChangeHosts -and -not $hostsChanged) -or $firewallState -eq 'skipped'
    [pscustomobject]@{ status = $(if ($WhatIfPreference) { 'WHAT_IF' } elseif ($skipped) { 'CHANGES_SKIPPED' } else { 'LOCAL_ACCESS_CONFIGURED' }); hostname = 'root.internal'; address = $Address; administrator = $isAdministrator; hostsWouldChange = $wouldChangeHosts; hostsChanged = $hostsChanged; hostsBackup = $backup; firewall = $firewallState; note = 'Server port 80 listener, browser access and other LAN devices were not configured or verified by this script.' } | ConvertTo-Json
} catch {
    throw ("Local access configuration failed during $phase. HostsChanged=$hostsChanged; HostsWriteAttempted=$hostsWriteAttempted; HostsBackup=$backup; Firewall=$firewallState. If a hosts write was attempted but failed, inspect the file and use the backup for recovery. " + $_.Exception.Message)
}
