<#
.SYNOPSIS
    SoundGuard offline protection: creates, repairs or verifies the Windows Firewall
    outbound block rule for SoundGuard.exe.

.DESCRIPTION
    Default (no switches): elevated add/repair. Removes stale rules in the chosen group,
    creates one outbound block rule for -ProgramPath covering Domain, Private and Public,
    then verifies six checks and prints the result.

    -VerifyOnly : read-only check, no elevation needed.
    -Remove     : removes the rules in the chosen group (or only -RuleName when given).
    -Json       : machine-readable result (also written to -ResultFile when given).

    Exit codes: 0 Protected, 2 UAC cancelled / not elevated, 3 FirewallOff, 4 StalePath,
    5 Unknown, 1 other error / not set up.

    This script never touches other programs and never changes firewall defaults.
#>
[CmdletBinding()]
param(
    [string]$ProgramPath,
    [switch]$VerifyOnly,
    [switch]$Json,
    [switch]$Remove,
    [string]$RuleName = 'SoundGuard (Block Outbound)',
    [string]$RuleGroup = 'SoundGuard',
    [string]$ResultFile,
    [switch]$Inner,
    [switch]$Pause
)

$ErrorActionPreference = 'Stop'
try { [Console]::OutputEncoding = New-Object System.Text.UTF8Encoding($false) } catch { }

function Write-Out([string]$text) { [Console]::Out.WriteLine($text) }

function Resolve-ExePath([string]$path) {
    if ([string]::IsNullOrWhiteSpace($path)) { return '' }
    $p = $path.Trim().Trim('"')
    $p = [Environment]::ExpandEnvironmentVariables($p)
    try { $p = [IO.Path]::GetFullPath($p) } catch { }
    return $p
}

function Normalize-RuleProgram([string]$prog) {
    if ([string]::IsNullOrWhiteSpace($prog)) { return '' }
    $p = $prog.Trim().Trim('"')
    if ($p -match '^(?i)any$') { return '' }
    if ($p.StartsWith('\??\')) { $p = $p.Substring(4) }
    $p = [Environment]::ExpandEnvironmentVariables($p)
    try { $p = [IO.Path]::GetFullPath($p) } catch { }
    return $p
}

function Test-Admin {
    try {
        $id = [Security.Principal.WindowsIdentity]::GetCurrent()
        $principal = New-Object Security.Principal.WindowsPrincipal($id)
        return $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
    } catch { return $false }
}

function Get-RuleProgramText($rule) {
    try {
        $filters = @($rule | Get-NetFirewallApplicationFilter -ErrorAction SilentlyContinue)
        if ($filters.Count -gt 0 -and $filters[0].Program) { return [string]$filters[0].Program }
    } catch { }
    return ''
}

function Get-Verification {
    param([string]$ExpectedExe, [string]$Name, [string]$Group)

    $checks = [ordered]@{
        exists          = [ordered]@{ ok = $false; detail = 'rule not found' }
        enabled         = [ordered]@{ ok = $false; detail = 'n/a' }
        directionAction = [ordered]@{ ok = $false; detail = 'n/a' }
        program         = [ordered]@{ ok = $false; detail = 'n/a' }
        profiles        = [ordered]@{ ok = $false; detail = 'n/a' }
        firewallOn      = [ordered]@{ ok = $false; detail = 'n/a' }
    }
    $firewall = [ordered]@{ service = ''; domain = ''; private = ''; public = '' }
    $ruleProgram = ''

    # Check 6: Windows Firewall service running and all three profiles on.
    $fwOk = $false
    try {
        $svc = Get-Service -Name MpsSvc -ErrorAction Stop
        $firewall.service = [string]$svc.Status
        $profiles = @(Get-NetFirewallProfile -Profile Domain, Private, Public -ErrorAction Stop)
        foreach ($pf in $profiles) {
            switch ([string]$pf.Name) {
                'Domain'  { $firewall.domain = [string]$pf.Enabled }
                'Private' { $firewall.private = [string]$pf.Enabled }
                'Public'  { $firewall.public = [string]$pf.Enabled }
            }
        }
        $fwOk = ($firewall.service -eq 'Running') -and ($firewall.domain -eq 'True') -and ($firewall.private -eq 'True') -and ($firewall.public -eq 'True')
        $checks.firewallOn = [ordered]@{ ok = $fwOk; detail = "service=$($firewall.service), Domain=$($firewall.domain), Private=$($firewall.private), Public=$($firewall.public)" }
    } catch {
        $checks.firewallOn = [ordered]@{ ok = $false; detail = "could not read firewall state: $($_.Exception.Message)" }
    }

    # Check 1: a rule with this name exists in this group.
    $rules = @()
    try {
        $rules = @(Get-NetFirewallRule -Group $Group -ErrorAction SilentlyContinue | Where-Object { $_.DisplayName -eq $Name })
    } catch {
        $result = [pscustomobject]@{
            result = 'Unknown'; reason = "Could not read firewall rules: $($_.Exception.Message)"
            expectedPath = $ExpectedExe; ruleProgram = ''; ruleName = $Name; ruleGroup = $Group
            checks = $checks; firewall = $firewall
        }
        return $result
    }

    if ($rules.Count -eq 0) {
        $checks.exists = [ordered]@{ ok = $false; detail = "no rule named '$Name' in group '$Group'" }
        return [pscustomobject]@{
            result = 'NotSetUp'; reason = 'No firewall rule found.'
            expectedPath = $ExpectedExe; ruleProgram = ''; ruleName = $Name; ruleGroup = $Group
            checks = $checks; firewall = $firewall
        }
    }

    $rule = $rules[0]
    $checks.exists = [ordered]@{ ok = $true; detail = "rule '$Name' in group '$Group'" }

    # Check 2: enabled.
    $enabled = ([string]$rule.Enabled -eq 'True')
    $checks.enabled = [ordered]@{ ok = $enabled; detail = "Enabled=$($rule.Enabled)" }

    # Check 3: outbound + block.
    $dir = [string]$rule.Direction
    $act = [string]$rule.Action
    $dirActionOk = ($dir -eq 'Outbound') -and ($act -eq 'Block')
    $checks.directionAction = [ordered]@{ ok = $dirActionOk; detail = "Direction=$dir, Action=$act" }

    # Check 4: program filter equals the expected exe (normalized, case-insensitive).
    $rawProgram = Get-RuleProgramText $rule
    $ruleProgram = $rawProgram
    $normRule = Normalize-RuleProgram $rawProgram
    $normExpected = Normalize-RuleProgram $ExpectedExe
    $programOk = ($normRule -ne '') -and ($normExpected -ne '') -and ($normRule -ieq $normExpected)
    $checks.program = [ordered]@{ ok = $programOk; detail = "rule program='$rawProgram', expected='$ExpectedExe'" }

    # Check 5: all three profiles (Any or Domain + Private + Public).
    $profileText = [string]$rule.Profile
    $profilesOk = ($profileText -match '(?i)Any') -or (($profileText -match '(?i)Domain') -and ($profileText -match '(?i)Private') -and ($profileText -match '(?i)Public'))
    $checks.profiles = [ordered]@{ ok = $profilesOk; detail = "Profile=$profileText" }

    if ($normRule -eq '') {
        $result = 'NotSetUp'; $reason = 'The firewall rule has no program filter.'
    } elseif (-not $programOk) {
        $result = 'StalePath'; $reason = "The rule targets another program: $normRule"
    } elseif (-not $fwOk) {
        $result = 'FirewallOff'; $reason = 'Windows Firewall is off or the firewall service is not running.'
    } elseif (-not ($enabled -and $dirActionOk -and $profilesOk)) {
        $result = 'NotSetUp'; $reason = 'The firewall rule exists but does not have the required fields (enabled, outbound, block, all profiles).'
    } else {
        $result = 'Protected'; $reason = ''
    }

    return [pscustomobject]@{
        result = $result; reason = $reason
        expectedPath = $ExpectedExe; ruleProgram = $ruleProgram; ruleName = $Name; ruleGroup = $Group
        checks = $checks; firewall = $firewall
    }
}

function Get-ExitCodeFor([string]$result) {
    switch ($result) {
        'Protected'   { return 0 }
        'FirewallOff' { return 3 }
        'StalePath'   { return 4 }
        'Unknown'     { return 5 }
        default       { return 1 }
    }
}

function Write-Result($verification, [string[]]$removed) {
    $exit = Get-ExitCodeFor $verification.result
    $checks = $verification.checks
    if ($null -eq $checks) { $checks = [ordered]@{} }
    $fw = $verification.firewall
    if ($null -eq $fw) { $fw = [ordered]@{} }

    $obj = [ordered]@{
        result       = [string]$verification.result
        reason       = [string]$verification.reason
        expectedPath = [string]$verification.expectedPath
        ruleProgram  = [string]$verification.ruleProgram
        ruleName     = [string]$verification.ruleName
        ruleGroup    = [string]$verification.ruleGroup
        checks       = $checks
        firewall     = $fw
        removed      = @($removed)
        timestamp    = (Get-Date).ToString('o')
        exitCode     = $exit
    }
    $jsonText = $obj | ConvertTo-Json -Depth 6

    if ($ResultFile) {
        try { [IO.File]::WriteAllText($ResultFile, $jsonText, (New-Object System.Text.UTF8Encoding($false))) } catch { }
    }

    if ($Json) {
        Write-Out $jsonText
    } else {
        Write-Out ''
        Write-Out 'SoundGuard offline protection'
        Write-Out ("  Rule         : {0}  (group: {1})" -f $verification.ruleName, $verification.ruleGroup)
        Write-Out ("  Expected exe : {0}" -f $verification.expectedPath)
        Write-Out ("  Rule program : {0}" -f $verification.ruleProgram)
        foreach ($k in $checks.Keys) {
            $c = $checks[$k]
            $mark = 'FAIL'
            if ($c.ok) { $mark = 'PASS' }
            Write-Out ("  [{0}] {1}: {2}" -f $mark, $k, $c.detail)
        }
        foreach ($r in @($removed)) { if ($r) { Write-Out ("  Removed: {0}" -f $r) } }
        Write-Out ''
        Write-Out ("RESULT: {0}" -f $verification.result)
        switch ([string]$verification.result) {
            'Protected'   { Write-Out 'Outbound network blocked by Windows Firewall (Domain, Private, Public).' }
            'NotSetUp'    { Write-Out 'Offline protection not verified — outbound network is not blocked by Windows Firewall.' }
            'StalePath'   { Write-Out 'Offline protection not verified for this copy of SoundGuard — the firewall rule targets another path.' }
            'FirewallOff' { Write-Out 'Windows Firewall is off — outbound network is not blocked.' }
            'Unknown'     { Write-Out ("Offline protection not verified — status could not be read. {0}" -f $verification.reason) }
            default       { Write-Out ("Offline protection not verified — {0}" -f $verification.reason) }
        }
    }
    return $exit
}

function Exit-WithPause([int]$code) {
    if ($Pause) { try { Read-Host 'Press Enter to close' | Out-Null } catch { } }
    exit $code
}

# ---------------------------------------------------------------- main

if ([string]::IsNullOrWhiteSpace($ProgramPath)) {
    $ProgramPath = Join-Path $PSScriptRoot '..\publish\SoundGuard.exe'
}
$exe = Resolve-ExePath $ProgramPath
$scriptPath = $PSCommandPath

$isAdmin = Test-Admin

# Add/repair/remove need administrator rights. -VerifyOnly never elevates.
if ((-not $VerifyOnly) -and (-not $isAdmin) -and (-not $Inner)) {
    $tempResult = $ResultFile
    if (-not $tempResult) {
        $tempResult = Join-Path ([IO.Path]::GetTempPath()) ('soundguard-elev-' + [Guid]::NewGuid().ToString('N') + '.json')
    }
    $parts = @(
        '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', ('"' + $scriptPath + '"'),
        '-Inner', '-ProgramPath', ('"' + $exe + '"'),
        '-RuleName', ('"' + $RuleName + '"'), '-RuleGroup', ('"' + $RuleGroup + '"'),
        '-ResultFile', ('"' + $tempResult + '"')
    )
    if ($Remove) { $parts += '-Remove' }
    if ($Json) { $parts += '-Json' }
    $argString = $parts -join ' '

    try {
        $proc = Start-Process -FilePath 'powershell.exe' -Verb RunAs -PassThru -Wait -ArgumentList $argString
        $code = $proc.ExitCode
    } catch {
        $native = 0
        try { $native = [int]$_.Exception.NativeErrorCode } catch { }
        if ($native -eq 1223 -or ($_.Exception.Message -match '(?i)cancel')) {
            Write-Out 'Offline protection not verified — setup was cancelled.'
            Exit-WithPause 2
        }
        Write-Out ("Offline protection setup could not start: {0}" -f $_.Exception.Message)
        Exit-WithPause 1
    }

    if ($code -eq 2) {
        Write-Out 'Offline protection not verified — setup was cancelled.'
    }

    if (Test-Path -LiteralPath $tempResult) {
        try {
            $text = [IO.File]::ReadAllText($tempResult)
            if ($Json) {
                Write-Out $text
            } else {
                $o = $text | ConvertFrom-Json
                if ($o.result -eq 'Removed') {
                    foreach ($r in @($o.removed)) { if ($r) { Write-Out ("Removed: {0}" -f $r) } }
                    Write-Out ("RESULT: Removed {0} rule(s) from group '{1}'." -f @($o.removed).Count, $o.ruleGroup)
                } else {
                    Write-Out ''
                    Write-Out 'SoundGuard offline protection'
                    Write-Out ("  Rule         : {0}  (group: {1})" -f $o.ruleName, $o.ruleGroup)
                    Write-Out ("  Expected exe : {0}" -f $o.expectedPath)
                    Write-Out ("  Rule program : {0}" -f $o.ruleProgram)
                    foreach ($r in @($o.removed)) { if ($r) { Write-Out ("  Removed: {0}" -f $r) } }
                    Write-Out ("RESULT: {0}" -f $o.result)
                    if ($o.reason) { Write-Out ("  Reason: {0}" -f $o.reason) }
                }
            }
        } catch { }
        if (-not $ResultFile) { Remove-Item -LiteralPath $tempResult -Force -ErrorAction SilentlyContinue }
    }
    Exit-WithPause $code
}

try {
    if ($VerifyOnly) {
        $verification = Get-Verification -ExpectedExe $exe -Name $RuleName -Group $RuleGroup
        $code = Write-Result $verification @()
        Exit-WithPause $code
    }

    if ($Remove) {
        $removed = @()
        $rules = @(Get-NetFirewallRule -Group $RuleGroup -ErrorAction SilentlyContinue)
        if ($PSBoundParameters.ContainsKey('RuleName')) {
            $rules = @($rules | Where-Object { $_.DisplayName -eq $RuleName })
        }
        foreach ($r in $rules) {
            $p = Get-RuleProgramText $r
            Remove-NetFirewallRule -Name $r.Name -ErrorAction Stop
            $removed += ("{0} -> {1}" -f $r.DisplayName, $(if ($p) { $p } else { '(no program)' }))
        }

        $stillThere = @(Get-NetFirewallRule -Group $RuleGroup -ErrorAction SilentlyContinue)
        if ($PSBoundParameters.ContainsKey('RuleName')) {
            $stillThere = @($stillThere | Where-Object { $_.DisplayName -eq $RuleName })
        }
        if ($stillThere.Count -gt 0) { throw 'The rule is still present after removal.' }

        $obj = [ordered]@{
            result    = 'Removed'
            reason    = ''
            ruleName  = $RuleName
            ruleGroup = $RuleGroup
            removed   = @($removed)
            timestamp = (Get-Date).ToString('o')
            exitCode  = 0
        }
        $jsonText = $obj | ConvertTo-Json -Depth 5
        if ($ResultFile) {
            try { [IO.File]::WriteAllText($ResultFile, $jsonText, (New-Object System.Text.UTF8Encoding($false))) } catch { }
        }
        if ($Json) {
            Write-Out $jsonText
        } else {
            foreach ($r in $removed) { Write-Out ("Removed: {0}" -f $r) }
            Write-Out ("RESULT: Removed {0} rule(s) from group '{1}'." -f $removed.Count, $RuleGroup)
        }
        Exit-WithPause 0
    }

    # ---- Add or repair ----
    if (-not (Test-Path -LiteralPath $exe -PathType Leaf)) {
        throw "Executable not found: $exe"
    }

    $removed = @()
    $existing = @()
    try { $existing = @(Get-NetFirewallRule -Group $RuleGroup -ErrorAction SilentlyContinue) } catch { $existing = @() }

    foreach ($r in $existing) {
        $raw = Get-RuleProgramText $r
        $norm = Normalize-RuleProgram $raw
        $isTargetName = ($r.DisplayName -eq $RuleName)
        $isStale = ($norm -ne '') -and ($norm -ine $exe)
        $hasNoProgram = ($norm -eq '')
        if ($isTargetName -or $isStale -or $hasNoProgram) {
            Remove-NetFirewallRule -Name $r.Name -ErrorAction Stop
            $shown = '(no program)'
            if ($norm) { $shown = $norm }
            $removed += ("{0} -> {1}" -f $r.DisplayName, $shown)
        }
    }

    $created = $false
    $firstError = ''
    try {
        New-NetFirewallRule -DisplayName $RuleName -Group $RuleGroup -Direction Outbound -Action Block `
            -Program $exe -Profile Domain, Private, Public -Protocol Any -Enabled True -ErrorAction Stop | Out-Null
        $created = $true
    } catch {
        $firstError = $_.Exception.Message
        # Fallback per Appendix D. Note: netsh rules have no group, so verification will still report NotSetUp.
        try {
            $netshOut = & netsh.exe advfirewall firewall add rule ("name=" + $RuleName) dir=out action=block ("program=" + $exe) profile=any enable=yes 2>&1
            if ($LASTEXITCODE -eq 0) { $created = $true; $firstError = 'New-NetFirewallRule failed; added with netsh (no group membership).' }
            else { $firstError = $firstError + ' / netsh: ' + (($netshOut | Out-String).Trim()) }
        } catch {
            $firstError = $firstError + ' / netsh: ' + $_.Exception.Message
        }
    }

    if (-not $created) {
        $failed = [pscustomobject]@{
            result = 'Failed'; reason = "Could not create the firewall rule: $firstError"
            expectedPath = $exe; ruleProgram = ''; ruleName = $RuleName; ruleGroup = $RuleGroup
            checks = [ordered]@{}; firewall = [ordered]@{}
        }
        $code = Write-Result $failed $removed
        Exit-WithPause 1
    }

    $verification = Get-Verification -ExpectedExe $exe -Name $RuleName -Group $RuleGroup
    if ($verification.result -eq 'NotSetUp' -and $firstError) {
        $verification.reason = ($verification.reason + ' ' + $firstError).Trim()
    }
    $code = Write-Result $verification $removed
    Exit-WithPause $code
} catch {
    $failed = [pscustomobject]@{
        result = 'Failed'; reason = $_.Exception.Message
        expectedPath = $exe; ruleProgram = ''; ruleName = $RuleName; ruleGroup = $RuleGroup
        checks = [ordered]@{}; firewall = [ordered]@{}
    }
    $null = Write-Result $failed @()
    Exit-WithPause 1
}
