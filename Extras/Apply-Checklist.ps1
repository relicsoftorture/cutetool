# Apply-Checklist.ps1 - PUPPYOS 3.32.0
# The parts of the "PUPPYOS tweak checklist" that can't be written as plain AME actions
# (Configuration\puppyos\25-checklist.yml holds the registry values, services, tasks and apps).
#   - network adapter keywords (only where the adapter's driver has them)
#   - netsh TCP/IP globals
#   - NVIDIA driver key: HDCP 2.2 off (protected 4K streams stop working)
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

# ---------------- network adapters
$nicKeys = [ordered]@{
    'AdvancedEEE' = '0'; 'AutoDisableGigabit' = '0'; 'GreenEthernet' = '0'
    'LinkNegotiationProcess' = '0'; 'MulticastFilterType' = '0'; 'PriorityVLANTag' = '0'
}
try {
    $nics = @(Get-NetAdapter -Physical -ErrorAction Stop)
    foreach ($n in $nics) {
        foreach ($k in $nicKeys.Keys) {
            foreach ($kw in @($k, ('*' + $k))) {
                $p = Get-NetAdapterAdvancedProperty -Name $n.Name -RegistryKeyword $kw -ErrorAction SilentlyContinue
                if (-not $p) { continue }
                try {
                    Set-NetAdapterAdvancedProperty -Name $n.Name -RegistryKeyword $kw -RegistryValue $nicKeys[$k] -NoRestart -ErrorAction Stop
                    Log ('NIC {0}: {1} = {2}' -f $n.Name, $kw, $nicKeys[$k])
                } catch { Log ('NIC {0}: {1} failed: {2}' -f $n.Name, $kw, $_.Exception.Message) }
            }
        }
    }
} catch { Log ('NIC: ' + $_.Exception.Message) }

# ---------------- netsh
$netsh = @(
    'int tcp set global ecncapability=enabled',
    'int tcp set global initialRto=300',
    'int tcp set global maxsynretransmissions=2',
    'int tcp set global nonsackrttresiliency=disabled',
    'int tcp set global rss=enabled',
    'int tcp set supplemental template=Internet minrto=300',
    'int tcp set supplemental template=InternetCustom minrto=300',
    'int ip set global sourceroutingbehavior=drop',
    'int ip set global taskoffload=enabled',
    'int ipv6 set global sourceroutingbehavior=drop'
)
foreach ($c in $netsh) {
    $out = & netsh.exe ($c -split ' ') 2>&1 | Out-String
    Log ('netsh {0}: {1}' -f $c, $out.Trim())
}

# ---------------- NVIDIA driver key: HDCP 2.2 off
try {
    $cls = 'HKLM:\SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}'
    Get-ChildItem $cls -ErrorAction SilentlyContinue | Where-Object { $_.PSChildName -match '^\d{4}$' } | ForEach-Object {
        $prov = (Get-ItemProperty -Path $_.PSPath -Name 'ProviderName' -ErrorAction SilentlyContinue).ProviderName
        if ($prov -match 'NVIDIA') {
            Set-ItemProperty -Path $_.PSPath -Name 'RmDisableHdcp22' -Value 1 -Type DWord -Force
            Set-ItemProperty -Path $_.PSPath -Name 'RMHdcpKeyglobZero' -Value 1 -Type DWord -Force
            Log ('GPU {0}: HDCP 2.2 off' -f $_.PSChildName)
        }
    }
} catch { Log ('GPU key: ' + $_.Exception.Message) }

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
