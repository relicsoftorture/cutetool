# Single YURI scheme. Accept old -Activate values during upgrades.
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

    if ($lowCreated -or $Force) {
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
    if ($portable -and ($lowCreated -or $Force)) {
        [void](PC @('/setacvalueindex',$low,'54533251-82be-4824-96c1-47b60b740d00','893dee8e-2bef-41e0-89c6-b55d0929964c','5'))
    } elseif (!$portable -and ($lowCreated -or $Force -or !(Test-Path $policyMarker))) {
        $r=PC @('/setacvalueindex',$low,'54533251-82be-4824-96c1-47b60b740d00','893dee8e-2bef-41e0-89c6-b55d0929964c','100')
        if ($r.Code -eq 0) { Set-Content -LiteralPath $policyMarker -Value (Get-Date -Format s); L 'Gaming AC minimum migrated to 100%; Desktop and battery settings unchanged' }
        else { L ('Gaming minimum migration failed: '+$r.Out) }
    }
}


if (!(Has $low)) { throw 'YURI creation failed' }
$key = "HKLM:\SYSTEM\CurrentControlSet\Control\Power\User\PowerSchemes\$low"
$info = Get-ItemProperty -LiteralPath $key -ErrorAction Stop
if ($info.FriendlyName -cne 'YURI' -or $info.Description) {
    $result = PC @('/changename',$low,'YURI')
    if ($result.Code) { throw $result.Out }
    # Send the terminating UTF-16 NUL through the Windows power API.
    if (!('Yuri.Scheme' -as [type])) {
        Add-Type -Namespace Yuri -Name Scheme -MemberDefinition @'
[System.Runtime.InteropServices.DllImport("powrprof.dll")]
public static extern uint PowerWriteDescription(System.IntPtr root, ref System.Guid scheme,
    System.IntPtr subgroup, System.IntPtr setting, byte[] description, uint size);
'@ -ErrorAction Stop
    }
    $guid = [guid]$low
    $zero = [IntPtr]::Zero
    $rc = [Yuri.Scheme]::PowerWriteDescription($zero,[ref]$guid,$zero,$zero,[byte[]]@(0,0),2)
    if ($rc) { throw "Cannot clear YURI description (Windows error $rc)" }
    $info = Get-ItemProperty -LiteralPath $key -ErrorAction Stop
    if ($info.FriendlyName -cne 'YURI' -or $info.Description) { throw 'YURI label verification failed' }
}
if ($Force -or (Active) -ne $low) {
    $result = PC @('/setactive',$low)
    if ($result.Code -or (Active) -ne $low) { throw 'YURI activation failed' }
}
if (Has $desk) {
    $old = Get-ItemProperty -LiteralPath ($key.Replace($low,$desk)) -ErrorAction Stop
    if ($old.FriendlyName -in @('CuteOS Desktop','PUPPYOS Desktop')) {
        $backup = Join-Path $root ('Desktop-' + [guid]::NewGuid().ToString() + '.pow')
        $result = PC @('/export',$backup,$desk)
        if ($result.Code -or !(Test-Path $backup) -or !(Get-Item $backup).Length) { throw 'Keeping Desktop because export failed' }
        L "Archived Desktop at $backup"
        if ((PC @('/delete',$desk)).Code) { throw 'Could not retire Desktop' }
    }
}
L 'YURI active'
exit 0
