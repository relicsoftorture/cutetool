# Apply-Checklist.ps1 - PUPPYOS 3.32.0
# The parts of the "PUPPYOS tweak checklist" that can't be written as plain AME actions
# (Configuration\puppyos\25-checklist.yml holds the registry values, services, tasks and apps).
#   - memory compression off
#   - boot: no logo / spinner (quietboot)
#   - non-Microsoft scheduled tasks (their names end in a GUID, so they're matched by name)
# Log: C:\ProgramData\PUPPYOS\checklist.log   Safe to re-run.
$ErrorActionPreference = 'Continue'
$logDir = Join-Path $env:ProgramData 'PUPPYOS'
New-Item -ItemType Directory -Path $logDir -Force | Out-Null
$log = Join-Path $logDir 'checklist.log'
function Log($m) { ('{0} {1}' -f (Get-Date -Format 's'), $m) | Add-Content -Path $log }
Log '---- Apply-Checklist start'

# (network adapter keywords + netsh globals moved to CuteOS-Network.ps1 in 3.40.51 - one network script)
# (NVIDIA HDCP 2.2 off moved to PUPPYOS-GPU.ps1 in 3.40.51 - all per-adapter GPU values in one script)

# ---------------- memory compression off
try { Disable-MMAgent -MemoryCompression -ErrorAction Stop; Log 'memory compression off' }
catch { Log ('memory compression: ' + $_.Exception.Message + ' (it is already off when SysMain is disabled)') }

# ---------------- boot: no logo / spinner
$out = & bcdedit.exe /set '{current}' quietboot yes 2>&1 | Out-String
Log ('bcdedit quietboot: ' + $out.Trim())

# ---------------- non-Microsoft scheduled tasks
$names = @('GoogleUpdateTaskMachineCore*', 'GoogleUpdateTaskMachineUA*', 'NvBatteryBoostCheckOnLogon*', 'NvDriverUpdateCheckDaily*',
           'NVIDIA GeForce Experience SelfUpdate*', 'NvNodeLauncher*', 'NvProfileUpdater*', 'NvProfile_*', 'NvTmMon*', 'NvTmRep*')
try {
    $all = @(Get-ScheduledTask -ErrorAction Stop)
    foreach ($pat in $names) {
        foreach ($t in @($all | Where-Object { $_.TaskName -like $pat -and $_.State -ne 'Disabled' })) {
            try { Disable-ScheduledTask -TaskPath $t.TaskPath -TaskName $t.TaskName -ErrorAction Stop | Out-Null; Log ('task off: ' + $t.TaskPath + $t.TaskName) }
            catch { Log ('task ' + $t.TaskName + ': ' + $_.Exception.Message) }
        }
    }
} catch { Log ('tasks: ' + $_.Exception.Message) }
Log '---- Apply-Checklist done'
