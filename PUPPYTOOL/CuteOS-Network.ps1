<#
    CuteOS-Network.ps1 - ALL CuteOS network settings in one script (3.40.51).
    Replaces the old 13-network.yml's adapter/TCP lines, PUPPYOS-Network.bat, Apply-Network.ps1,
    Set-AutoMTU.ps1, the network part of Apply-Checklist.ps1 and the 3.40.50 network extras.
    Duplicates merged; conflicts settled for lowest latency (RSS up to 2 queues, adaptive buffers, RSC / USO / URO /
    LSO off, autotuning normal instead of "experimental", BBR2 kept).

      (no switch)   apply everything (backed up for -Undo). Adapter changes need a restart.
      -Install      playbook: network stack reset + NIC reinstall, wait for the wired NIC, apply.
                    No wired NIC yet -> HKLM RunOnce runs -Deferred at the next logon.
      -Deferred     wait up to 15 min for the wired NIC, apply, restart the adapter.
      -Once         skip if this version already ran (CuteTool installer: install + updates)
      -Mtu          auto MTU: largest unfragmented packet to 1.1.1.1 (runs once at first logon)
      -RssPin       only make RSS follow the NIC's interrupt pin (CuteTool's Affinity tool calls it)
      -Undo         put back everything saved in network-backup.json (registry, TCP globals, protocol bindings)
      -Defaults     the driver's own default for every setting it exposes (for comparisons)
      -Caps         list what this adapter's driver really supports: value, default, allowed values
      -Recover      put the last adapter snapshot back if a change was interrupted (RunOnce / watchdog)
      -Repair       reapply existing preset without changing security/protocol bindings or restarting adapters
      -Confirmed    restart the adapter even during a game or a remote session (you asked for it)
    Since 3.48.0 every adapter value is checked against the driver's own list first (Ndi\params). Nothing the driver
    does not offer is created, too large numbers are lowered to its maximum, and an adapter restart that kills the
    connection is rolled back by itself.
    Values chosen by CuteTool's network test (nic-test.json) override the defaults below.
    Log: C:\ProgramData\PUPPYOS\network.log
#>
param([switch]$Install, [switch]$Deferred, [switch]$Once, [switch]$Mtu, [switch]$RssPin, [switch]$Undo,
    [switch]$Defaults, [switch]$Caps, [switch]$Recover, [switch]$Watch, [switch]$Confirmed, [switch]$Repair)
$ErrorActionPreference = 'Continue'
if ($Repair -and ($Watch -or $Install -or $Deferred -or $Mtu -or $Undo -or $Defaults -or $Recover -or $RssPin)) { throw 'Repair cannot be combined with reset, restart or rollback modes.' }
. (Join-Path $PSScriptRoot 'CuteOS-NicLib.ps1')
$root = $NicRoot
New-Item -ItemType Directory -Path $root -Force | Out-Null
$marker = Join-Path $root 'network-2.done'
$backup = Join-Path $root 'network-backup.json'
$testFile = Join-Path $root 'nic-test.json'
$NicClass = 'HKLM:\SYSTEM\CurrentControlSet\Control\Class\{4d36e972-e325-11ce-bfc1-08002be10318}'
function L($m) {
    $line = '{0}  {1}' -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'), $m
    Write-Host $line
    try { Add-Content -LiteralPath (Join-Path $root 'network.log') -Value $line -Encoding UTF8 } catch { }
}
L ("===== CuteOS-Network (Install={0} Deferred={1} Once={2} Mtu={3} RssPin={4} Undo={5})" -f $Install, $Deferred, $Once, $Mtu, $RssPin, $Undo)

# ---------------------------------------------------------------- helpers
$saved = New-Object System.Collections.ArrayList
if (Test-Path $backup) { try { foreach ($b in (Get-Content $backup -Raw | ConvertFrom-Json)) { [void]$saved.Add($b) } } catch { } }
function Save-Backup { try { $saved | ConvertTo-Json -Depth 3 | Set-Content -LiteralPath $backup -Encoding UTF8 } catch { } }
function Set-Val([string]$path, [string]$name, $value, [string]$type) {
    try {
        if (-not (Test-Path $path)) { New-Item -Path $path -Force -ErrorAction Stop | Out-Null }
        $old = (Get-ItemProperty -Path $path -Name $name -ErrorAction SilentlyContinue).$name
        if ("$old" -eq "$value") { return }
        if (-not ($saved | Where-Object { $_.Path -eq $path -and $_.Name -eq $name })) { [void]$saved.Add([pscustomobject]@{ Path = $path; Name = $name; Old = $old }) }
        New-ItemProperty -Path $path -Name $name -Value $value -PropertyType $type -Force -ErrorAction Stop | Out-Null
        L ('{0}\{1} = {2}' -f ($path -replace '^.*\\(Class|Services|Control)\\', '$1\'), $name, $value)
    } catch { L ('FAILED {0}\{1}: {2}' -f $path, $name, $_.Exception.Message) }
}
function Netsh([string]$a) {
    $o = (& netsh.exe ($a -split ' ') 2>&1 | Out-String).Trim() -replace '\s+', ' '
    L ('netsh {0} -> {1}' -f $a, $o)
}
function Get-WiredNics {
    $o = @()
    foreach ($d in @(Get-PnpDevice -Class Net -Status OK -ErrorAction SilentlyContinue | Where-Object { $_.InstanceId -like 'PCI\*' })) {
        $drv = (Get-PnpDeviceProperty -InstanceId $d.InstanceId -KeyName 'DEVPKEY_Device_Driver' -ErrorAction SilentlyContinue).Data
        if (-not $drv) { continue }
        $key = 'HKLM:\SYSTEM\CurrentControlSet\Control\Class\' + $drv
        try { if ((Get-ItemProperty -Path $key -ErrorAction Stop).PSObject.Properties.Name -contains '*SpeedDuplex') { $o += [pscustomobject]@{ Name = $d.FriendlyName; InstanceId = $d.InstanceId; Key = $key } } } catch { }
    }
    return ,$o
}

# one adapter value: only if the driver has it. Values it advertises are checked against its list; a value that exists
# but is not advertised is kept writable as before (hidden Realtek values), it is only marked in the log.
$capsCache = @{}
function Set-NicVal([string]$path, [string]$name, [string]$value) {
    if (-not $capsCache.ContainsKey($path)) { $capsCache[$path] = Get-NicCaps $path }
    $c = $capsCache[$path]
    if ($c.ContainsKey($name)) {
        $t = Test-NicValue $c $name $value
        if (-not $t.Ok) { L ("skipped {0} = {1}: {2}" -f $name, $value, $t.Why); return $false }
        if ($t.Why) { L ("{0}: {1} {2} ({3})" -f $name, $value, $t.Why, $t.Value) }
        Set-Val $path $name $t.Value String; return $true
    }
    if ($null -eq (Get-NicValue $path $name)) { return $false }
    Set-Val $path $name $value String; return $true
}
function Remove-Val([string]$path, [string]$name) {
    $old = Get-NicValue $path $name; if ($null -eq $old) { return }
    if (-not ($saved | Where-Object { $_.Path -eq $path -and $_.Name -eq $name })) { [void]$saved.Add([pscustomobject]@{ Path = $path; Name = $name; Old = $old }) }
    Remove-ItemProperty -Path $path -Name $name -ErrorAction SilentlyContinue; L ('removed {0}' -f $name)
}
# TCP globals and protocol bindings before the first change, for -Undo
$globalsFile = Join-Path $root 'network-globals-backup.json'
function Save-Globals {
    if (Test-Path $globalsFile) { return }
    try {
        $s = @(Get-NetTCPSetting -ErrorAction Stop | Select-Object SettingName, CongestionProvider, MinRtoMs, InitialRtoMs, Timestamps, EcnCapability, AutoTuningLevelLocal, NonSackRttResiliency, MaxSynRetransmissions | ForEach-Object { $h = [ordered]@{}; foreach ($p in $_.PSObject.Properties) { $h[$p.Name] = "$($p.Value)" }; [pscustomobject]$h })
        $g = Get-NetOffloadGlobalSetting -ErrorAction Stop
        $b = @(Get-NetAdapterBinding -Name '*' -ComponentID vmware_bridge, ms_lldp, ms_lltdio, ms_implat, ms_rspndr, ms_server, ms_msclient -ErrorAction SilentlyContinue | Where-Object Enabled | ForEach-Object { [pscustomobject]@{ Name = $_.Name; Id = $_.ComponentID } })
        $uro = $(if ((& netsh.exe int udp show global | Out-String) -match 'Receive Offload.*:\s*enabled') { 'enabled' } else { 'disabled' })
        [pscustomobject]@{ Tcp = $s; Rss = "$($g.ReceiveSideScaling)"; Rsc = "$($g.ReceiveSegmentCoalescing)"; Packet = "$($g.PacketCoalescingFilter)"; Task = "$($g.TaskOffload)"; Uro = $uro; Bindings = $b } | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $globalsFile -Encoding UTF8
        L 'TCP globals and bindings saved for -Undo'
    } catch { L ('TCP globals could not be saved: ' + $_.Exception.Message) }
}
function Restore-Globals {
    if (-not (Test-Path $globalsFile)) { L 'no saved TCP globals (settings from before 3.48.0 were not recorded)'; return }
    try {
        $j = Get-Content $globalsFile -Raw | ConvertFrom-Json; $i = @($j.Tcp | Where-Object { $_.SettingName -eq 'Internet' })[0]
        foreach ($x in @($j.Tcp)) { if ($x.SettingName -in 'Internet', 'Datacenter', 'Compat', 'DatacenterCustom', 'InternetCustom' -and $x.CongestionProvider) { Netsh ("int tcp set supplemental template={0} congestionprovider={1}" -f $x.SettingName, "$($x.CongestionProvider)".ToLower()) } }
        if ($i) {
            $on = { param($v) if ("$v" -match '^(Enabled|True|1)$') { 'enabled' } else { 'disabled' } }
            Netsh ('int tcp set global autotuninglevel={0}' -f "$($i.AutoTuningLevelLocal)".ToLower()); Netsh ('int tcp set global timestamps={0}' -f (& $on $i.Timestamps)); Netsh ('int tcp set global ecncapability={0}' -f (& $on $i.EcnCapability))
            Netsh ('int tcp set global nonsackrttresiliency={0}' -f (& $on $i.NonSackRttResiliency)); if ($i.InitialRtoMs) { Netsh ('int tcp set global initialRto={0}' -f $i.InitialRtoMs) }; if ($i.MaxSynRetransmissions) { Netsh ('int tcp set global maxsynretransmissions={0}' -f $i.MaxSynRetransmissions) }; if ($i.MinRtoMs) { Netsh ('int tcp set supplemental template=Internet minrto={0}' -f $i.MinRtoMs) }
        }
        Set-NetOffloadGlobalSetting -ReceiveSideScaling $j.Rss -ReceiveSegmentCoalescing $j.Rsc -PacketCoalescingFilter $j.Packet -TaskOffload $j.Task -ErrorAction SilentlyContinue
        Netsh ('int udp set global uro={0}' -f $j.Uro)
        foreach ($b in @($j.Bindings)) { if ($b.Id) { Enable-NetAdapterBinding -Name $b.Name -ComponentID $b.Id -ErrorAction SilentlyContinue } }
        Remove-Item $globalsFile -Force -ErrorAction SilentlyContinue; L 'TCP globals and bindings restored'
    } catch { L ('TCP globals: ' + $_.Exception.Message) }
}

# ---------------------------------------------------------------- -Recover: an adapter change was interrupted
if ($Recover) {
    if ($Watch) { while (Test-Path $NicPending) { try { $dl = [datetime](Get-Content $NicPending -Raw | ConvertFrom-Json).Deadline } catch { break }; if ((Get-Date) -gt $dl) { break }; Start-Sleep -Seconds 5 } }
    if (-not (Test-Path $NicPending)) { exit 0 }
    try {
        $p = Get-Content $NicPending -Raw | ConvertFrom-Json; $n = Restore-NicSnapshot $p.Snapshot @($p.Added)
        L ("recover: a network change did not finish - {0} value(s) put back" -f $n)
        if ($p.Adapter) { Restart-NetAdapter -Name $p.Adapter -Confirm:$false -ErrorAction SilentlyContinue }
    } catch { L ('recover: ' + $_.Exception.Message) }
    Clear-NicPending; exit 0
}

# ---------------------------------------------------------------- -Caps
if ($Caps) {
    foreach ($n in (Get-WiredNics)) {
        $c = Get-NicCaps $n.Key; L ("{0} | driver {1} | {2} settings" -f $n.Name, (Get-NicValue $n.Key 'DriverVersion'), $c.Count)
        foreach ($k in ($c.Keys | Sort-Object)) { $x = $c[$k]; L ('  {0,-28} now {1,-8} default {2,-8} {3}' -f $k, (Get-NicValue $n.Key $k), $x.Default, $(if ($x.Values.Count) { 'allowed: ' + ($x.Values -join ', ') } elseif ($x.Max) { "allowed: $($x.Min) to $($x.Max)" } else { '' })) }
        foreach ($k in '*RSS', '*NumRssQueues', '*RscIPv4', '*UsoIPv4', '*InterruptModerationRate', 'DMACoalescing') { if (-not $c.ContainsKey($k)) { L ("  {0,-28} not offered by this driver" -f $k) } }
    }
    exit 0
}

# ---------------------------------------------------------------- -Undo
if ($Undo) {
    Restore-Globals
    foreach ($snapshot in @(Get-ChildItem -LiteralPath $root -Filter 'mtu-*-before.json' -File -ErrorAction SilentlyContinue)) {
        try {
            $m=Get-Content -LiteralPath $snapshot.FullName -Raw | ConvertFrom-Json
            $a=Get-NetAdapter -Physical -ErrorAction SilentlyContinue | Where-Object { "$($_.InterfaceGuid)" -eq "$($m.InterfaceGuid)" } | Select-Object -First 1
            if ($a -and [int]$m.Mtu -ge 1280) {
                Set-NetIPInterface -InterfaceIndex $a.ifIndex -AddressFamily IPv4 -NlMtuBytes ([int]$m.Mtu) -ErrorAction Stop
                Remove-Item -LiteralPath $snapshot.FullName -Force
            }
        } catch { L "MTU undo failed: $_" }
    }
    foreach ($b in $saved) {
        if ($null -eq $b.Old) { Remove-ItemProperty -Path $b.Path -Name $b.Name -ErrorAction SilentlyContinue }
        else { Set-ItemProperty -Path $b.Path -Name $b.Name -Value $b.Old -ErrorAction SilentlyContinue }
        L ('undo: {0}\{1}' -f $b.Path, $b.Name)
    }
    Remove-Item $backup, $marker -Force -ErrorAction SilentlyContinue
    L 'undo finished - restart to finish'
    exit 0
}

# ---------------------------------------------------------------- -Mtu (first logon, internet up)
if ($Mtu) {
    $targets = @('1.1.1.1','8.8.8.8','9.9.9.9')
    $route = Get-NetRoute -DestinationPrefix '0.0.0.0/0' -ErrorAction SilentlyContinue |
        Sort-Object @{Expression={$_.RouteMetric + (Get-NetIPInterface -InterfaceIndex $_.InterfaceIndex -AddressFamily IPv4 -ErrorAction SilentlyContinue).InterfaceMetric}} | Select-Object -First 1
    if (!$route) { L 'MTU: no route; skipped'; exit 0 }
    $idx=$route.InterfaceIndex
    $nic=Get-NetAdapter -Physical -ErrorAction SilentlyContinue | Where-Object ifIndex -eq $idx | Select-Object -First 1
    $ipif=Get-NetIPInterface -InterfaceIndex $idx -AddressFamily IPv4 -ErrorAction SilentlyContinue
    $source=Get-NetIPAddress -InterfaceIndex $idx -AddressFamily IPv4 -ErrorAction SilentlyContinue | Where-Object { $_.AddressState -eq 'Preferred' -and !$_.SkipAsSource } | Select-Object -First 1
    if (!$nic -or !$source -or !$ipif -or $ipif.NlMtu -lt 1280) { L 'MTU: no safe physical route; skipped'; exit 0 }
    $old=[int]$ipif.NlMtu
    # Compare public resolvers as diagnostics. Keep configured DNS (local names, VPN and policy).
    $dnsResults = @()
    foreach ($resolver in @('1.1.1.1','8.8.8.8','9.9.9.9','208.67.222.222')) {
        $times=@()
        foreach ($hostName in @('www.microsoft.com','www.cloudflare.com','www.iana.org')) {
            try {
                $dnsStopwatch=[Diagnostics.Stopwatch]::StartNew()
                Resolve-DnsName -Name $hostName -Server $resolver -Type A -DnsOnly -QuickTimeout -ErrorAction Stop | Out-Null
                $dnsStopwatch.Stop(); $times += $dnsStopwatch.ElapsedMilliseconds
            } catch {}
        }
        if ($times.Count -eq 3) { $dnsResults += [pscustomobject]@{Server=$resolver;MedianMs=(@($times | Sort-Object))[1]} }
    }
    if ($dnsResults.Count) {
        $dnsResults | Sort-Object MedianMs | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $root 'dns-measurements.json') -Encoding UTF8
        L 'DNS measurements saved; resolver settings unchanged'
    }
    function Test-Size([string]$target,[int]$payload) {
        return ((& ping.exe -4 -S $source.IPAddress -n 2 -w 1100 -f -l $payload $target 2>&1 | Out-String) -match 'TTL=')
    }
    $results=@()
    foreach ($target in $targets) {
        if (!(Test-Size $target 1252)) { continue }
        $lo=1252; $hi=[Math]::Min(1472,$old-28)
        while ($lo -lt $hi) {
            $mid=[int][Math]::Ceiling(($hi+$lo)/2.0)
            if (Test-Size $target $mid) { $lo=$mid } else { $hi=$mid-1 }
        }
        $results += $lo+28
        L "MTU: $target reachable at $($lo+28)"
    }
    if ($results.Count -lt 2) { L 'MTU: fewer than two responding targets; skipped'; exit 0 }
    $new=($results | Measure-Object -Minimum).Minimum
    # Only reduce when a repeat on at least two destinations supports it. A single
    # ICMP failure is not proof of MTU failure; no forced jumbo/MTU increase.
    if ($new -ge $old -or $new -lt 1280 -or @($results | Where-Object {$_ -eq $new}).Count -lt 2) { L 'MTU: no corroborated reduction'; exit 0 }
    $current=Get-NetRoute -DestinationPrefix '0.0.0.0/0' -InterfaceIndex $idx -ErrorAction SilentlyContinue | Where-Object NextHop -eq $route.NextHop
    if (!$current) { L 'MTU: route changed; skipped'; exit 0 }
    $backupPath=Join-Path $root "mtu-$idx-before.json"
    if (!(Test-Path $backupPath)) { @{InterfaceGuid="$($nic.InterfaceGuid)";Mtu=$old} | ConvertTo-Json | Set-Content -LiteralPath $backupPath -Encoding UTF8 }
    try {
        Set-NetIPInterface -InterfaceIndex $idx -AddressFamily IPv4 -NlMtuBytes $new -ErrorAction Stop
        if (@($targets | Where-Object { Test-Size $_ 1252 }).Count -lt 2) { throw 'post-change connectivity check failed' }
        L "MTU: $old -> $new on $idx"
    } catch { Set-NetIPInterface -InterfaceIndex $idx -AddressFamily IPv4 -NlMtuBytes $old -ErrorAction SilentlyContinue; L "MTU rolled back: $_" }
    exit 0
}

# ---------------------------------------------------------------- RSS follows the NIC's interrupt pin
function Sync-RssPin($nics) {
    foreach ($n in $nics) {
        $ap = "HKLM:\SYSTEM\CurrentControlSet\Enum\$($n.InstanceId)\Device Parameters\Interrupt Management\Affinity Policy"
        $pol = Get-ItemProperty -Path $ap -ErrorAction SilentlyContinue
        $cpu = -1
        if ($pol -and $pol.DevicePolicy -eq 4 -and $pol.AssignmentSetOverride) {
            $b = [byte[]]$pol.AssignmentSetOverride; $mask = [uint64]0
            for ($i = 0; $i -lt [Math]::Min(8, $b.Length); $i++) { $mask = $mask -bor ([uint64]$b[$i] -shl (8 * $i)) }
            $bits = @(); for ($i = 0; $i -lt 64; $i++) { if ($mask -band ([uint64]1 -shl $i)) { $bits += $i } }
            if ($bits.Count -ge 1) { $cpu = $bits[0] }
        }
        $rc = Get-NicCaps $n.Key; $hasRss = $rc.ContainsKey('*RSS') -or $rc.ContainsKey('*NumRssQueues')
        if ($cpu -ge 0 -and -not $hasRss) {
            # e.g. Realtek 2.5GbE driver 1125.31: its driver offers no RSS at all, these values would never be read
            foreach ($v in '*RssBaseProcNumber', '*RssMaxProcNumber', '*MaxRssProcessors') { if (-not $rc.ContainsKey($v)) { Remove-Val $n.Key $v } }
            L ("{0}: interrupts go to CPU {1}; this driver has no RSS setting, so there is nothing else to pin" -f $n.Name, $cpu)
        }
        elseif ($cpu -ge 0) {
            Set-Val $n.Key '*RssBaseProcNumber' "$cpu" String
            Set-Val $n.Key '*RssMaxProcNumber' "$cpu" String
            Set-Val $n.Key '*MaxRssProcessors' '1' String
            if ($rc.ContainsKey('*NumRssQueues')) { [void](Set-NicVal $n.Key '*NumRssQueues' '1') }
            L ("{0}: RSS follows the interrupt pin -> CPU {1}" -f $n.Name, $cpu)
        } else {
            foreach ($v in '*RssBaseProcNumber', '*RssMaxProcNumber', '*MaxRssProcessors') { Remove-Val $n.Key $v }
            L ("{0}: no interrupt pin - Windows picks the RSS CPU" -f $n.Name)
        }
    }
}
if ($RssPin) { Sync-RssPin (Get-WiredNics); Save-Backup; exit 0 }
if ($Once -and (Test-Path $marker) -and ((Get-Content $marker -Raw -ErrorAction SilentlyContinue) -match '^adaptive-v3:')) { L 'already applied (-Once) - skipped'; exit 0 }

# ---------------------------------------------------------------- -Install: stack reset + NIC reinstall
if ($Install) {
    foreach ($a in 'int ip reset', 'interface ipv4 reset', 'interface ipv6 reset', 'interface tcp reset', 'winsock reset') { Netsh $a }
    $net = { @(Get-PnpDevice -Class Net -Status OK -ErrorAction SilentlyContinue | Where-Object { $_.InstanceId -notmatch '^(ROOT|SWD|BTH)\\' }) }
    $devs = & $net
    foreach ($d in $devs) { & pnputil.exe /remove-device $d.InstanceId 2>&1 | Out-Null }
    & pnputil.exe /scan-devices 2>&1 | Out-Null
    for ($i = 0; $i -lt 120 -and (& $net).Count -lt $devs.Count; $i++) { Start-Sleep -Milliseconds 500 }
    L ("network devices reinstalled: {0}" -f $devs.Count)
}

# ---------------------------------------------------------------- wait for the wired NIC
$wait = if ($Deferred) { 900 } elseif ($Install) { 120 } else { 10 }
$deadline = (Get-Date).AddSeconds($wait)
$nics = Get-WiredNics
while (-not $nics.Count -and (Get-Date) -lt $deadline) { Start-Sleep -Seconds 5; $nics = Get-WiredNics }
if (-not $nics.Count) {
    if ($Install) {
        $cmd = 'powershell.exe -NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File "{0}" -Deferred' -f $PSCommandPath
        New-ItemProperty -Path 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\RunOnce' -Name 'CuteOS Network' -Value $cmd -PropertyType String -Force | Out-Null
        L 'no wired NIC driver yet - adapter values deferred to the next logon (RunOnce "CuteOS Network"); global values applied now'
    } else { L 'no wired NIC found - adapter values skipped, global values applied' }
}
foreach ($n in $nics) { L ("adapter: {0} | {1}" -f $n.Name, $n.InstanceId) }

# ---------------------------------------------------------------- adapter values (only where the driver has the value)
$adapter = [ordered]@{
    # power saving / wake (all adapters that have them)
    'EnablePME' = '0'; '*DeviceSleepOnDisconnect' = '0'; '*EEE' = '0'; '*EnergyEfficientEthernet' = '0'; '*ModernStandbyWoLMagicPacket' = '0'
    '*SelectiveSuspend' = '0'; '*WakeOnMagicPacket' = '0'; '*WakeOnPattern' = '0'; 'AutoPowerSaveModeEnabled' = '0'; 'EEELinkAdvertisement' = '0'
    'EeePhyEnable' = '0'; 'EnableGreenEthernet' = '0'; 'GreenEthernet' = '0'; 'AdvancedEEE' = '0'; 'AutoDisableGigabit' = '0'; 'EnableModernStandby' = '0'
    'GigaLite' = '0'; 'PowerDownPll' = '0'; 'PowerSavingMode' = '0'; 'ReduceSpeedOnPowerDown' = '0'; 'S5WakeOnLan' = '0'; 'SavePowerNowEnabled' = '0'
    'ULPMode' = '0'; 'WakeOnLink' = '0'; 'WakeOnSlot' = '0'; 'WakeUpModeCap' = '0'; 'WaitAutoNegComplete' = '0'; '*NicAutoPowerSaver' = '0'
    'EnablePowerManagement' = '0'; 'ForceWakeFromMagicPacketOnModernStandby' = '0'; 'WakeFromS5' = '0'; 'WakeOn' = '0'; 'OBFFEnabled' = '0'
    'DMACoalescing' = '0'; 'EnableSavePowerNow' = '0'; 'EnableD0PHYFlexibleSpeed' = '0'; 'EnablePHYWakeUp' = '0'; 'EnablePHYFlexibleSpeed' = '0'
    'AllowAllSpeedsLPLU' = '0'; '*EnableDynamicPowerGating' = '0'; 'EnableD3ColdInS0' = '0'; 'LatencyToleranceReporting' = '0'; 'EnableAspm' = '0'
    'LTROBFF' = '0'; 'S0MgcPkt' = '0'; 'WakeFromPowerOff' = '0'; 'WakeOnMagicPacketFromS5' = '0'; 'LogLinkStateEvent' = '16'; 'WolShutdownLinkSpeed' = '2'
    '*PMNSOffload' = '1'; '*PMARPOffload' = '1'; '*PMWiFiRekeyOffload' = '1'; 'LinkNegotiationProcess' = '0'; 'MulticastFilterType' = '0'; 'Downshift' = '0'
    # latency: no batching / coalescing, no interrupt moderation, no flow control
    '*FlowControl' = '0'; '*InterruptModeration' = '0'; 'ITR' = '0'
    '*RscIPv4' = '0'; '*RscIPv6' = '0'; '*UdpRsc' = '1'; '*UsoIPv4' = '1'; '*UsoIPv6' = '1'; '*LsoV1IPv4' = '0'; '*LsoV2IPv4' = '0'; '*LsoV2IPv6' = '0'
    '*RSS' = '1'; '*NumRssQueues' = '2'
    # checksum offload stays on (3 = Rx & Tx): it saves CPU without delaying packets
    '*TCPChecksumOffloadIPv4' = '3'; '*TCPChecksumOffloadIPv6' = '3'; '*TCPUDPChecksumOffloadIPv4' = '3'; '*TCPUDPChecksumOffloadIPv6' = '3'
    '*UDPChecksumOffloadIPv4' = '3'; '*UDPChecksumOffloadIPv6' = '3'; '*IPChecksumOffloadIPv4' = '3'
    '*TCPConnectionOffloadIPv4' = '3'; '*TCPConnectionOffloadIPv6' = '3'; '*IPsecOffloadV2IPv4' = '3'; '*IPsecOffloadV2' = '3'; '*IPsecOffloadV1IPv4' = '3'
    '*QoSOffload' = '1'; 'TeredoOffload' = '1'; '*EncapsulatedPacketTaskOffload' = '1'; '*EncapsulatedPacketTaskOffloadVxlan' = '1'; '*EncapsulatedPacketTaskOffloadNvgre' = '1'
    '*QOS' = '1'; '*PriorityVLANTag' = '0'; 'PriorityVLANTag' = '0'
}
# winners from CuteTool's network test override the defaults
$tested = @{}
if (Test-Path $testFile) {
    try { $j = Get-Content $testFile -Raw | ConvertFrom-Json; foreach ($p in $j.values.PSObject.Properties) { $tested[$p.Name] = "$($p.Value)" }; L ("using {0} value(s) chosen by the network test ({1})" -f $tested.Count, $j.date) } catch { L ('nic-test.json unreadable: ' + $_.Exception.Message) }
}
foreach ($k in @(Get-ChildItem $NicClass -ErrorAction SilentlyContinue | Where-Object { $_.PSChildName -match '^\d{4}$' })) {
    $props = (Get-ItemProperty -Path $k.PSPath -ErrorAction SilentlyContinue).PSObject.Properties.Name
    if (-not $props) { continue }
    $path = 'HKLM:\SYSTEM\CurrentControlSet\Control\Class\{4d36e972-e325-11ce-bfc1-08002be10318}\' + $k.PSChildName
    $wired = $props -contains '*SpeedDuplex'
    if ($wired -and $Defaults) { $dc = Get-NicCaps $path; foreach ($name in $dc.Keys) { if ($name -ne 'NetworkAddress' -and $dc[$name].Default -ne '') { [void](Set-NicVal $path $name $dc[$name].Default) } }; continue }
    $adapterCaps = Get-NicCaps $path
    foreach ($name in $adapter.Keys) {
        if ($name -in @('*NumRssQueues','*RSS','*UdpRsc','*UsoIPv4','*UsoIPv6') -and !$adapterCaps.ContainsKey($name)) { continue }
        if ($props -contains $name) { [void](Set-NicVal $path $name $adapter[$name]) }
    }
    # Link speed is an upper bound, not a measured throughput result. Preserve driver-managed
    # buffers if the link/driver limits are unknown, and let measured manual winners override.
    if ($wired) {
        $nid = (Get-NicValue $path 'NetCfgInstanceId')
        $live = Get-NetAdapter -Physical -ErrorAction SilentlyContinue | Where-Object { "$($_.InterfaceGuid)" -eq "$nid" -or ("$($_.InterfaceGuid)").Trim('{}') -eq ("$nid").Trim('{}') } | Select-Object -First 1
        $bps = 0.0
        if ($live -and $live.Status -eq 'Up') { $bps = [double]$live.ReceiveLinkSpeed }
        $model=if ($live -and $live.PnPDeviceID) {Get-CuteNicDriverModel $live.PnPDeviceID} else {'Unknown'}
        L "Network driver model: $model"
        # Nova NetAdapterCx override, only when explicitly advertised by the active driver.
        if ($model -eq 'NetAdapterCx' -and $adapterCaps.ContainsKey('*IdleRestriction')) {
            [void](Set-NicVal $path '*IdleRestriction' '1')
        }
        if ($bps -gt 0 -and !$Defaults -and ("$($live.PhysicalMediaType)" -eq '802.3' -or "$($live.MediaType)" -eq '802.3')) {
            foreach ($aliasName in @(Get-CuteWiredPowerAliases $adapterCaps $props)) {
                if ((Get-NicValue $path $aliasName) -eq '1') { [void](Set-NicVal $path $aliasName '0') }
            }
        }
        if ($bps -gt 0 -and $model -eq 'NDIS') {
            $mbps = $bps / 1000000.0
            $target = if ($mbps -ge 500) { 1040 } elseif ($mbps -ge 100) { 528 } else { 272 }
            foreach ($name in '*ReceiveBuffers','*TransmitBuffers') {
                if ($adapterCaps.ContainsKey($name)) { [void](Set-NicVal $path $name "$target") }
            }
            L "Adaptive buffers: negotiated $mbps Mbps; requested $target; driver bounds checked"
        } else { L 'Adaptive buffers: unconfirmed NDIS model or link speed; preserving driver-managed values' }
    }
    if ($props -contains 'PnPCapabilities') { Set-Val $path 'PnPCapabilities' 24 DWord }
    if ($wired) {
        foreach ($name in $tested.Keys) {   # test winners (incl. hidden Realtek values it kept), in the driver's own value type
            if ($name -eq 'URO') { continue }
            if (-not $capsCache.ContainsKey($path)) { $capsCache[$path] = Get-NicCaps $path }
            if ($capsCache[$path].ContainsKey($name)) { [void](Set-NicVal $path $name $tested[$name]); continue }
            $kind = 'String'; try { $kind = (Get-Item -Path $path).GetValueKind($name).ToString() } catch { }
            $v = $tested[$name]; if ($kind -eq 'DWord') { $v = [int]$(if ("$v" -like '0x*') { [Convert]::ToInt32("$v".Substring(2), 16) } else { "$v" }) }
            Set-Val $path $name $v $kind
        }
        if (Test-Path "$path\WDF") { Set-Val "$path\WDF" 'WdfDefaultIdleInWorkingState' 0 DWord }   # never power the NIC down while in use
    }
}
foreach ($n in $nics) {
    $wdf = "HKLM:\SYSTEM\CurrentControlSet\Enum\$($n.InstanceId)\Device Parameters\WDF"
    if (Test-Path $wdf) { Set-Val $wdf 'WdfDefaultIdleInWorkingState' 0 DWord }
}
function Restart-Nics {
    $busy = $(if ($Confirmed) { '' } else { Get-NicBusyReason })
    if ($busy) { L "adapter not restarted: $busy. The new values start with the next Windows restart." }
    else {
        foreach ($n in $nics) {
            $a = Get-NetAdapter -ErrorAction SilentlyContinue | Where-Object { $_.PnPDeviceID -eq $n.InstanceId } | Select-Object -First 1; $gw = ''; $was = $false
            if ($a) { $gw = Get-NicGateway $a.ifIndex; $was = Test-NicConnected $a.Name $a.ifIndex $gw 5 }
            & pnputil.exe /restart-device "$($n.InstanceId)" 2>&1 | Out-Null; L ("restarted {0}" -f $n.Name)
            if ($was -and -not (Test-NicConnected $a.Name $a.ifIndex $gw 60)) {
                L 'the connection did not come back within 60 s - putting the previous adapter values back'
                foreach ($b in @($saved | Where-Object { $_.Path -eq $n.Key -or $_.Path -like ($n.Key + '\*') })) { if ($null -eq $b.Old) { Remove-ItemProperty -Path $b.Path -Name $b.Name -ErrorAction SilentlyContinue } else { Set-ItemProperty -Path $b.Path -Name $b.Name -Value $b.Old -ErrorAction SilentlyContinue } }
                & pnputil.exe /restart-device "$($n.InstanceId)" 2>&1 | Out-Null; L ('connected again: {0}' -f (Test-NicConnected $a.Name $a.ifIndex $gw 60))
            }
        }
    }
}
Sync-RssPin $nics
if ($Defaults) { Save-Backup; L 'adapter set to the driver defaults; run this script without a switch for the CuteOS values, or -Undo'; if ($Deferred) { Restart-Nics } else { L 'restart to apply' }; exit 0 }
Save-Globals

# ---------------------------------------------------------------- per-interface values
foreach ($k in @(Get-ChildItem 'HKLM:\SYSTEM\CurrentControlSet\Services\NetBT\Parameters\Interfaces' -ErrorAction SilentlyContinue | Where-Object { $_.PSChildName -like 'Tcpip_*' })) {
    Set-Val ($k.PSPath -replace '^Microsoft\.PowerShell\.Core\\Registry::HKEY_LOCAL_MACHINE', 'HKLM:') 'NetbiosOptions' 2 DWord
}
foreach ($k in @(Get-ChildItem 'HKLM:\SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces' -ErrorAction SilentlyContinue | Where-Object { $_.PSChildName -match '^\{.*\}$' })) {
    $p = $k.PSPath -replace '^Microsoft\.PowerShell\.Core\\Registry::HKEY_LOCAL_MACHINE', 'HKLM:'
    Set-Val $p 'TcpAckFrequency' 1 DWord; Set-Val $p 'TcpDelAckTicks' 0 DWord; Set-Val $p 'TCPNoDelay' 1 DWord
}

# ---------------------------------------------------------------- global registry
$svc = 'HKLM:\SYSTEM\CurrentControlSet\Services'
Set-Val "$svc\NDIS\Parameters" 'TrackNblOwner' 0 DWord
Set-Val "$svc\NDIS\Parameters" 'DefaultPnPCapabilities' 24 DWord
Set-Val "$svc\Psched" 'NonBestEffortLimit' 0 DWord
Set-Val 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\WcmSvc\Local' 'fDisablePowerManagement' 1 DWord
Set-Val 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\WcmSvc\GroupPolicy' 'fDisablePowerManagement' 1 DWord
Set-Val "$svc\Tcpip\ServiceProvider" 'LocalPriority' 4 DWord
Set-Val "$svc\Tcpip\ServiceProvider" 'HostsPriority' 5 DWord
Set-Val "$svc\Tcpip\ServiceProvider" 'DnsPriority' 6 DWord
Set-Val "$svc\Tcpip\ServiceProvider" 'NetbtPriority' 7 DWord
Set-Val "$svc\Tcpip\Parameters" 'MaxUserPort' 65534 DWord
Set-Val "$svc\Tcpip\Parameters" 'TcpTimedWaitDelay' 30 DWord
Save-Backup

# ---------------------------------------------------------------- TCP/IP globals
foreach ($t in 'Internet', 'Datacenter', 'Compat', 'DatacenterCustom', 'InternetCustom') { Netsh "int tcp set supplemental template=$t congestionprovider=bbr2" }
foreach ($a in @(
    'int tcp set global autotuninglevel=normal', 'int tcp set global timestamps=disabled', 'int tcp set global rsc=disabled',
    'int tcp set global ecncapability=enabled', 'int tcp set global initialRto=300', 'int tcp set global maxsynretransmissions=2',
    'int tcp set global nonsackrttresiliency=disabled', 'int tcp set global rss=enabled',
    'int tcp set supplemental template=Internet minrto=300', 'int tcp set supplemental template=InternetCustom minrto=300',
    ('int udp set global uro=' + $(if ($tested['URO']) { $tested['URO'] } else { 'disabled' })), 'int tcp set security mpp=disabled', 'int tcp set security profiles=disabled',
    'int tcp set heuristics disabled', 'int tcp set heuristics wsh=disabled',
    'int ipv4 set global loopbacklargemtu=disable', 'int ipv6 set global loopbacklargemtu=disable',
    'int ip set global sourceroutingbehavior=drop', 'int ipv6 set global sourceroutingbehavior=drop', 'int ip set global taskoffload=enabled',
    'int ipv6 6to4 set state disabled', 'int teredo set state disabled', 'int isatap set state disabled')) { if (!$Repair -or $a -notmatch '^int (tcp set security |ipv6 (6to4|isatap) |teredo )') { Netsh $a } }
try { Set-NetOffloadGlobalSetting -ReceiveSegmentCoalescing Disabled -PacketCoalescingFilter Disabled -ErrorAction Stop; L 'offload globals: RSC off, packet coalescing filter off' } catch { L ('offload globals: ' + $_.Exception.Message) }
if ($Install -and !$Repair) { try { Disable-NetAdapterBinding -Name '*' -ComponentID vmware_bridge, ms_lldp, ms_lltdio, ms_implat, ms_rspndr, ms_server, ms_msclient -ErrorAction SilentlyContinue; L 'unused protocol bindings off' } catch { } }
& ipconfig.exe /flushdns | Out-Null

if ($Deferred) { Restart-Nics }
if ($nics.Count) { Set-Content -LiteralPath $marker -Value ('adaptive-v3:' + (Get-Date -Format s)) }
L 'network settings applied - adapter changes take effect after a restart'
exit 0
