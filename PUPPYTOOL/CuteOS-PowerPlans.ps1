<#
    CuteOS-PowerPlans.ps1 - makes sure BOTH CuteOS power plans exist (3.40.51).
      CuteOS Low Latency  77777777-7777-7777-7777-777777777777   (games)
      CuteOS Desktop      77777777-7777-7777-7777-777777777778   (everything else)
    Used by the CuteOS playbook (Install-PowerPlans.ps1), the CuteTool installer and every CuteTool
    launch, so a plan that is missing for any reason is created again.
    Never stops halfway: every step is checked and logged, and the next one still runs.
      -Force              re-create both from the shipped files (playbook install)
      -Activate desktop   make CuteOS Desktop active afterwards   (low = Low Latency, none = leave as is)
    Existing plans are left as they are (edits made in CuteTool's power-plan editor survive) unless -Force.
    Log: C:\ProgramData\PUPPYOS\powerplans.log      Exit code 0 = both plans exist.
#>
param([switch]$Force, [ValidateSet('none', 'desktop', 'low')][string]$Activate = 'none')
$ErrorActionPreference = 'Continue'
$low = '77777777-7777-7777-7777-777777777777'
$desk = '77777777-7777-7777-7777-777777777778'
$balanced = '381b4222-f694-41f0-9685-ff5bb260df2e'
$root = Join-Path $env:ProgramData 'PUPPYOS'
New-Item -ItemType Directory -Path $root -Force | Out-Null
function L($m) {
    $line = '{0}  {1}' -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'), $m
    Write-Host $line
    try { Add-Content -LiteralPath (Join-Path $root 'powerplans.log') -Value $line -Encoding UTF8 } catch { }
}
function PC([string[]]$a) { $o = (& powercfg.exe $a 2>&1 | Out-String).Trim(); return @{ Code = $LASTEXITCODE; Out = ($o -replace '\s+', ' ') } }
function Has([string]$g) { return ((PC @('/list')).Out -match [regex]::Escape($g)) }
function Active { $m = [regex]::Match((PC @('/getactivescheme')).Out, '[0-9a-fA-F]{8}-([0-9a-fA-F]{4}-){3}[0-9a-fA-F]{12}'); if ($m.Success) { return $m.Value.ToLower() } else { return '' } }
# shipped files: next to this script (CuteTool folder) or one level up (playbook Executables)
function Find([string[]]$names) {
    foreach ($d in @($PSScriptRoot, (Split-Path $PSScriptRoot -Parent), (Join-Path $root 'PUPPYTOOL'))) {
        foreach ($n in $names) { $p = Join-Path $d $n; if (Test-Path -LiteralPath $p) { return $p } }
    }
    return $null
}
L ("===== CuteOS-PowerPlans (Force={0}, Activate={1}) - before: Low={2} Desktop={3} active={4}" -f $Force, $Activate, (Has $low), (Has $desk), (Active))

# a plan can't be deleted while it is active - park on Balanced first
function Park([string]$g) {
    if ((Active) -eq $g) {
        $r = PC @('/setactive', $balanced)
        if ($r.Code -ne 0) { foreach ($m in [regex]::Matches((PC @('/list')).Out, '[0-9a-fA-F]{8}-([0-9a-fA-F]{4}-){3}[0-9a-fA-F]{12}')) { if ($m.Value -ne $low -and $m.Value -ne $desk) { [void](PC @('/setactive', $m.Value)); break } } }
    }
}
function Import-Pow([string]$guid, [string]$pow, [string]$b64) {
    $file = $pow
    if (-not $file -and $b64) {
        $file = Join-Path $env:TEMP ('cuteos-' + $guid + '.pow')
        try { [IO.File]::WriteAllBytes($file, [Convert]::FromBase64String((Get-Content -LiteralPath $b64 -Raw).Trim())) } catch { L ('decode failed: ' + $_.Exception.Message); return $false }
    }
    if (-not $file) { return $false }
    $r = PC @('/import', $file, $guid)
    if ($b64 -and -not $pow) { Remove-Item -LiteralPath $file -Force -ErrorAction SilentlyContinue }
    $ok = Has $guid
    L ('import {0} -> {1} (exit {2}) {3}' -f (Split-Path $file -Leaf), $(if ($ok) { 'ok' } else { 'FAILED' }), $r.Code, $(if (-not $ok) { $r.Out } else { '' }))
    return $ok
}

# ---------------------------------------------------------------- Low Latency
if ($Force -and (Has $low)) { Park $low; [void](PC @('/delete', $low)) }
$lowCreated = $false
if (-not (Has $low)) {
    $lowCreated = Import-Pow $low (Find @('CuteOS_Low_Latency.pow')) (Find @('CuteOS_Low_Latency.pow.b64'))
    if (-not $lowCreated) {
        # fallback: copy Balanced (never SCHEME_MIN - missing on some images), or any scheme Windows lists
        $r = PC @('/duplicatescheme', $balanced, $low)
        if (-not (Has $low)) { $m = [regex]::Match((PC @('/list')).Out, '[0-9a-fA-F]{8}-([0-9a-fA-F]{4}-){3}[0-9a-fA-F]{12}'); if ($m.Success) { [void](PC @('/duplicatescheme', $m.Value, $low)) } }
        $lowCreated = Has $low
        L ('Low Latency created from a copy of an existing plan: {0}' -f $lowCreated)
    }
}
if (Has $low) {
    [void](PC @('/changename', $low, 'CuteOS Low Latency', 'CuteOS gaming plan: latency-focused settings'))
    if ($lowCreated) {
        # the command profile is the canonical value list (also fixes a .pow from an older Windows build)
        $cmd = Find @('CuteOS-LowLatency-Settings.cmd')
        if ($cmd) { $o = & $env:ComSpec /d /c ('call "' + $cmd + '" "' + $low + '"') 2>&1; L ('Low Latency settings applied (exit {0})' -f $LASTEXITCODE) }
        else { L 'CuteOS-LowLatency-Settings.cmd not found - .pow values kept' }
    }
} else { L 'ERROR: Low Latency could not be created' }

# Migrate the existing gaming plan once, without overwriting user-edited settings en masse.
# On battery/battery-powered hardware keep the existing policy; Nova's 100% minimum is desktop AC only.
$policyMarker = Join-Path $root 'gaming-minimum-v2.done'
if (Has $low) {
    $portable = @(Get-CimInstance Win32_SystemEnclosure -ErrorAction SilentlyContinue | ForEach-Object ChassisTypes | Where-Object { $_ -in 8,9,10,11,12,14,30,31,32 }).Count -gt 0
    $portable = $portable -or @(Get-CimInstance Win32_Battery -ErrorAction SilentlyContinue).Count -gt 0
    if ($portable -and $lowCreated) {
        [void](PC @('/setacvalueindex',$low,'54533251-82be-4824-96c1-47b60b740d00','893dee8e-2bef-41e0-89c6-b55d0929964c','5'))
    } elseif (!$portable -and ($lowCreated -or !(Test-Path $policyMarker))) {
        $r=PC @('/setacvalueindex',$low,'54533251-82be-4824-96c1-47b60b740d00','893dee8e-2bef-41e0-89c6-b55d0929964c','100')
        if ($r.Code -eq 0) { Set-Content -LiteralPath $policyMarker -Value (Get-Date -Format s); L 'Gaming AC minimum migrated to 100%; Desktop and battery settings unchanged' }
        else { L ('Gaming minimum migration failed: '+$r.Out) }
    }
}

# ---------------------------------------------------------------- Desktop
if ($Force -and (Has $desk)) { Park $desk; [void](PC @('/delete', $desk)) }
$deskCreated = $false
$deskPow = Find @('CuteOS_Desktop.pow')
if (-not (Has $desk)) {
    if ($deskPow) { $deskCreated = Import-Pow $desk $deskPow $null }
    if (-not $deskCreated) {
        $src = if (Has $balanced) { $balanced } else {
            $available = [regex]::Matches((PC @('/list')).Out, '[0-9a-fA-F]{8}-([0-9a-fA-F]{4}-){3}[0-9a-fA-F]{12}')
            $fallback = @($available | ForEach-Object { $_.Value.ToLower() } | Where-Object { $_ -ne $low -and $_ -ne $desk } | Select-Object -First 1)
            if ($fallback.Count -gt 0) { $fallback[0] } else { $low }
        }
        [void](PC @('/duplicatescheme', $src, $desk)); $deskCreated = Has $desk
        L ('Desktop created from {0}: {1}' -f $(if ($src -eq $low) { 'Low Latency fallback (no other scheme available)' } else { 'Balanced/default' }), $deskCreated)
    }
}
if (Has $desk) {
    [void](PC @('/changename', $desk, 'CuteOS Desktop', 'CuteOS: quiet plan while no game runs (turbo off, CPU may idle)'))
    if ($deskCreated -and -not $deskPow) {
        $sub = '54533251-82be-4824-96c1-47b60b740d00'
        foreach ($s in @(@('bc5038f7-23e0-4960-96da-33abaf5935ec', 99), @('893dee8e-2bef-41e0-89c6-b55d0929964c', 5), @('5d76a2ca-e8c0-402f-a133-2158492d58ad', 0), @('36687f9e-e3a5-4dbf-b1dc-15eb381c6863', 60), @('36687f9e-e3a5-4dbf-b1dc-15eb381c6864', 80))) {
            [void](PC @('/setacvalueindex', $desk, $sub, $s[0], "$($s[1])")); [void](PC @('/setdcvalueindex', $desk, $sub, $s[0], "$($s[1])"))
        }
        L 'Desktop values applied (turbo off, min 5 %, idle allowed, EPP 60/80)'
    }
} else { L 'ERROR: Desktop could not be created' }

# ---------------------------------------------------------------- activate
$want = switch ($Activate) { 'desktop' { $desk } 'low' { $low } default { '' } }
if ($want -and -not (Has $want)) { $want = if (Has $low) { $low } elseif (Has $desk) { $desk } else { '' } }
if ($want) { $r = PC @('/setactive', $want); L ('activated {0} (exit {1})' -f $(if ($want -eq $low) { 'Low Latency' } else { 'Desktop' }), $r.Code) }
$both = (Has $low) -and (Has $desk)
L ('after: Low={0} Desktop={1} active={2}' -f (Has $low), (Has $desk), (Active))
if ($both) { exit 0 } else { exit 1 }
