<#
    CuteOS-Network.ps1 - ALL CuteOS network settings in one script (3.40.51).
    Replaces the old 13-network.yml's adapter/TCP lines, PUPPYOS-Network.bat, Apply-Network.ps1,
    Set-AutoMTU.ps1, the network part of Apply-Checklist.ps1 and the 3.40.50 network extras.
    Duplicates merged; conflicts settled for lowest latency (RSS on with 1 queue, RSC / USO / URO /
    LSO off, autotuning normal instead of "experimental", BBR2 kept).

      (no switch)   apply everything (backed up for -Undo). Adapter changes need a restart.
      -Install      playbook: network stack reset + NIC reinstall, wait for the wired NIC, apply.
                    No wired NIC yet -> HKLM RunOnce runs -Deferred at the next logon.
      -Deferred     wait up to 15 min for the wired NIC, apply, restart the adapter.
      -Once         skip if this version already ran (CuteTool installer: install + updates)
      -Mtu          auto MTU: largest unfragmented packet to 1.1.1.1 (runs once at first logon)
      -RssPin       only make RSS follow the NIC's interrupt pin (CuteTool's Affinity tool calls it)
      -Undo         put back the registry values saved in network-backup.json
    Values chosen by CuteTool's network test (nic-test.json) override the defaults below.
    Log: C:\ProgramData\PUPPYOS\network.log
#>
param([switch]$Install, [switch]$Deferred, [switch]$Once, [switch]$Mtu, [switch]$RssPin, [switch]$Undo)
$ErrorActionPreference = 'Continue'
$root = Join-Path $env:ProgramData 'PUPPYOS'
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

# ---------------------------------------------------------------- -Undo
if ($Undo) {
    foreach ($b in $saved) {
        if ($null -eq $b.Old) { Remove-ItemProperty -Path $b.Path -Name $b.Name -ErrorAction SilentlyContinue }
        else { Set-ItemProperty -Path $b.Path -Name $b.Name -Value $b.Old -ErrorAction SilentlyContinue }
        L ('undo: {0}\{1}' -f $b.Path, $b.Name)
    }
    Remove-Item $backup, $marker -Force -ErrorAction SilentlyContinue
    L 'undo finished (netsh globals are not undone) - restart to finish'
    exit 0
}

# ---------------------------------------------------------------- -Mtu (first logon, internet up)
if ($Mtu) {
    $target = '1.1.1.1'
    function Test-Size([int]$payload) { return ((& ping.exe -n 1 -w 1500 -f -l $payload $target 2>&1 | Out-String) -match 'TTL=') }
    $deadline = (Get-Date).AddMinutes(5)
    while (-not (Test-Size 64)) { if ((Get-Date) -gt $deadline) { L "MTU: $target not reachable after 5 minutes - not changed"; exit 0 }; Start-Sleep -Seconds 10 }
    $lo = 1200; $hi = 1472
    if (Test-Size $hi) { $best = $hi }
    else {
        if (-not (Test-Size $lo)) { L "MTU: even $lo bytes fragment - not changed"; exit 0 }
        while ($hi - $lo -gt 1) { $mid = [int](($lo + $hi) / 2); if (Test-Size $mid) { $lo = $mid } else { $hi = $mid } }
        $best = $lo
    }
    $mtuVal = $best + 28
    if ($mtuVal -lt 1280) { L "MTU: $mtuVal is below 1280 - not changed"; exit 0 }
    $route = Get-CimInstance -ClassName Win32_IP4RouteTable -Filter "Destination='0.0.0.0'" -ErrorAction SilentlyContinue | Sort-Object Metric1 | Select-Object -First 1
    if (-not $route) { L 'MTU: no default route - not changed'; exit 0 }
    Netsh ("interface ipv4 set subinterface {0} mtu={1} store=persistent" -f $route.InterfaceIndex, $mtuVal)
    L "MTU: largest unfragmented payload $best -> MTU $mtuVal on interface $($route.InterfaceIndex)"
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
        if ($cpu -ge 0) {
            Set-Val $n.Key '*RssBaseProcNumber' "$cpu" String
            Set-Val $n.Key '*RssMaxProcNumber' "$cpu" String
            Set-Val $n.Key '*MaxRssProcessors' '1' String
            L ("{0}: RSS follows the interrupt pin -> CPU {1}" -f $n.Name, $cpu)
        } else {
            foreach ($v in '*RssBaseProcNumber', '*RssMaxProcNumber', '*MaxRssProcessors') { Remove-ItemProperty -Path $n.Key -Name $v -ErrorAction SilentlyContinue }
            L ("{0}: no interrupt pin - Windows picks the RSS CPU" -f $n.Name)
        }
    }
}
if ($RssPin) { Sync-RssPin (Get-WiredNics); Save-Backup; exit 0 }
if ($Once -and (Test-Path $marker)) { L 'already applied (-Once) - skipped'; exit 0 }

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
    '*RscIPv4' = '0'; '*RscIPv6' = '0'; '*UdpRsc' = '0'; '*UsoIPv4' = '0'; '*UsoIPv6' = '0'; '*LsoV1IPv4' = '0'; '*LsoV2IPv4' = '0'; '*LsoV2IPv6' = '0'
    '*RSS' = '1'; '*NumRssQueues' = '1'; '*ReceiveBuffers' = '2048'; '*TransmitBuffers' = '2048'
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
    foreach ($name in $adapter.Keys) { if ($props -contains $name) { Set-Val $path $name $adapter[$name] String } }
    if ($props -contains 'PnPCapabilities') { Set-Val $path 'PnPCapabilities' 24 DWord }
    if ($wired) {
        foreach ($name in $tested.Keys) {   # test winners (incl. hidden Realtek values it kept), in the driver's own value type
            if ($name -eq 'URO') { continue }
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
Sync-RssPin $nics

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
    'int ipv6 6to4 set state disabled', 'int teredo set state disabled', 'int isatap set state disabled')) { Netsh $a }
try { Set-NetOffloadGlobalSetting -ReceiveSegmentCoalescing Disabled -PacketCoalescingFilter Disabled -ErrorAction Stop; L 'offload globals: RSC off, packet coalescing filter off' } catch { L ('offload globals: ' + $_.Exception.Message) }
try { Disable-NetAdapterBinding -Name '*' -ComponentID vmware_bridge, ms_lldp, ms_lltdio, ms_implat, ms_rspndr, ms_server, ms_msclient -ErrorAction SilentlyContinue; L 'unused protocol bindings off' } catch { }
& ipconfig.exe /flushdns | Out-Null

if ($Deferred) { foreach ($n in $nics) { & pnputil.exe /restart-device "$($n.InstanceId)" 2>&1 | Out-Null; L ("restarted {0}" -f $n.Name) } }
if ($nics.Count) { Set-Content -LiteralPath $marker -Value (Get-Date -Format s) }
L 'network settings applied - adapter changes take effect after a restart'
exit 0
