<#
    PUPPYTOOL-Repair.ps1 - re-applies the CuteOS components that Windows updates, driver installs or
    apps can undo. Safe to run any time. Log: C:\ProgramData\PUPPYOS\repair.log
    -FeaturePin <installed|off|24H2...>  only sets the Windows version lock setting (windowsPin) and applies it
#>
param([string]$FeaturePin = '')
$ErrorActionPreference = 'Continue'
. (Join-Path $PSScriptRoot 'PUPPYTOOL-Common.ps1')
function L($m) { PT-Log 'repair.log' $m }
if ($FeaturePin) {
    if ($FeaturePin -notmatch '^(installed|off|\d\dH[12])$') { L ('windowsPin: invalid value ' + $FeaturePin); exit 1 }
    PT-WriteConfig @{ windowsPin = $FeaturePin.ToLower() -replace 'h', 'H' }
    PT-FeaturePin { param($m) L $m }
    exit 0
}
L '===== PUPPYTOOL Repair ====='

# 1. below-normal priority for background apps
$ifeo = 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options'
foreach ($e in 'Discord.exe', 'steam.exe', 'steamwebhelper.exe', 'Spotify.exe') {
    $k = "$ifeo\$e\PerfOptions"
    New-Item -Path $k -Force | Out-Null
    New-ItemProperty -Path $k -Name CpuPriorityClass -PropertyType DWord -Value 5 -Force | Out-Null
}
L 'background app priorities (BelowNormal) set'

# Migrate legacy task names once so Task Scheduler shows CuteOS consistently.
foreach ($legacyTask in 'PUPPYOS Raw Accel', 'PUPPYOS Afterburner') {
    if (Get-ScheduledTask -TaskName $legacyTask -ErrorAction SilentlyContinue) {
        Unregister-ScheduledTask -TaskName $legacyTask -Confirm:$false -ErrorAction SilentlyContinue
        L ("removed legacy scheduled task: " + $legacyTask)
    }
}
# 2. Raw Accel: CuteOS curve back + logon task + apply now
$ra = Join-Path $env:ProgramFiles 'RawAccel'
$apply = Join-Path $PT.Root 'Apply-RawAccel.ps1'
if ((Test-Path (Join-Path $ra 'writer.exe')) -and (Test-Path $apply)) {
    if (-not (Get-ScheduledTask -TaskName 'CuteOS Raw Accel' -ErrorAction SilentlyContinue)) {
        PT-RegisterLogonTask 'CuteOS Raw Accel' 'powershell.exe' ('-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File "{0}"' -f $apply) $PT.Root 'PT5S'
        L 'Raw Accel logon task re-created'
    }
    & $apply
    L ('Raw Accel: ' + (Get-Content (Join-Path $PT.Root 'rawaccel-apply.log') -Tail 1))
} else { L 'Raw Accel not installed - skipped' }

# 3. MSI Afterburner logon task (applies profile 1)
$ab = Join-Path ${env:ProgramFiles(x86)} 'MSI Afterburner\MSIAfterburner.exe'
if (Test-Path $ab) {
    if (-not (Get-ScheduledTask -TaskName 'CuteOS Afterburner' -ErrorAction SilentlyContinue)) {
        PT-RegisterLogonTask 'CuteOS Afterburner' $ab '-Profile1' (Split-Path $ab)
        L 'Afterburner logon task re-created'
    } else { L 'Afterburner logon task OK' }
} else { L 'Afterburner not installed - skipped' }

# 4. PUPPYTOOL itself + Desktop power plan
# Re-register on explicit Repair so existing installations migrate to the administrator principal.
try {
    PT-RegisterPuppytoolTask
    L 'PUPPYTOOL elevated logon task registered'
} catch { L ('PUPPYTOOL logon task registration failed: ' + $_.Exception.Message) }
if (-not (Get-ScheduledTask -TaskName 'PUPPYTOOL Clean' -ErrorAction SilentlyContinue)) {
    PT-RegisterLogonTask 'PUPPYTOOL Clean' 'wscript.exe' ('"{0}" "{1}"' -f (Join-Path $PT.Dir 'PUPPYTOOL-Hidden.vbs'), (Join-Path $PT.Dir 'PUPPYTOOL-Clean.ps1')) $PT.Dir 'PT5S'
    L 'PUPPYTOOL Clean logon task re-created'
}
L ('CuteOS Low Latency plan present: {0} | Desktop plan: {1}' -f (PT-PlanExists $PT.LowGuid), (PT-EnsureDesktopPlan))

# 5. 3.32.0: the media bar, sensors and batteries live inside PUPPYTOOL (Tray customization).
#    The old standalone media bar's startup shortcut is removed, and the 3.32.0 OS update runs if it never did.
$mb = Join-Path $env:ProgramData 'Microsoft\Windows\Start Menu\Programs\StartUp\PUPPYOS Media Bar.lnk'
if (Test-Path $mb) { Remove-Item $mb -Force; L 'old media bar startup shortcut removed (built into PUPPYTOOL now)' }
$upd = Join-Path $PSScriptRoot 'PUPPYOS-Update-3.32.ps1'
if ((Test-Path $upd) -and -not (Test-Path (Join-Path $PT.Root 'os-update-3.32.done'))) { & $upd; L 'PUPPYOS 3.32.0 OS update applied (os-update.log)' }

# 6. NVIDIA: dynamic P-states off (driver updates reset it)
$gpu = Join-Path $PT.Root 'PUPPYOS-GPU.ps1'
if (Test-Path $gpu) { & $gpu; L 'NVIDIA P-state script run' }

# 7. keep Windows on the installed version (setting windowsPin; a lock CuteTool didn't set is left alone)
try { PT-FeaturePin { param($m) L $m } } catch { L ('feature-update lock: ' + $_.Exception.Message) }

L 'done - opening the check report'
$chk = Join-Path $PT.Root 'Check-CuteOS.ps1'
if (Test-Path $chk) { & $chk }
