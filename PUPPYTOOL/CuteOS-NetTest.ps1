<#
    CuteOS-NetTest.ps1 - finds the lowest-latency setting for each disputed network value ON THIS PC.
    Run once by CuteTool at its first start after an install / update (nothing else is launched while it
    runs), and again from the tray (Network test). Takes 10 to 20 minutes; the connection drops for a few
    seconds each time the adapter restarts. Don't game or download during it.

    How it decides: every candidate is compared with the CuteOS value in pairs, the order inside each pair is random.
    Two pairs first; a candidate that loses either one is out. A candidate that wins both gets four more pairs, and is
    kept only if the 95 % confidence interval of the difference is completely on the better side, without more packet
    loss, receive discards or errors. A tie keeps the CuteOS value.

    Measured each time: round trip to your router (idle and during a download), jitter, loss, adapter discards and
    errors, interrupts and DPCs per second, CPU use, download speed. With -Endpoint also numbered UDP packets to another
    PC in your home network (jitter, loss, order) - that is the best test because it leaves out the router's slow ping.

    Tested: only settings and values this driver really offers (Ndi\params). A driver without RSS, RSC or USO - like
    Realtek 2.5GbE 1125.31 - is told so in the report instead of getting values it never reads.
    Safety: never during a game or a remote session; if the connection does not come back after a change, the snapshot
    from before the test is put back.
    Winners -> C:\ProgramData\PUPPYOS\nic-test.json (CuteOS-Network.ps1 applies them from then on)
    Report  -> C:\ProgramData\PUPPYOS\nic-test.txt     Log: network.log
#>
param([switch]$Auto, [string]$Endpoint = '', [switch]$Confirmed)
$ErrorActionPreference = 'Continue'
. (Join-Path $PSScriptRoot 'CuteOS-NicLib.ps1')
$root = $NicRoot
New-Item -ItemType Directory -Path $root -Force | Out-Null
$running = Join-Path $root 'nic-test.running'
$done = Join-Path $root 'nic-test.done'
$json = Join-Path $root 'nic-test.json'
$report = Join-Path $root 'nic-test.txt'
function L($m) {
    $line = '{0}  {1}' -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'), ('nettest: ' + $m)
    Write-Host $line
    try { Add-Content -LiteralPath (Join-Path $root 'network.log') -Value $line -Encoding UTF8 } catch { }
}
$rep = New-Object System.Collections.ArrayList
function R($m) { [void]$rep.Add($m); L $m }
$busy = $(if ($Confirmed) { '' } else { Get-NicBusyReason })
if ($busy) { L "not started: $busy - the test restarts the network adapter many times"; exit 2 }
Set-Content -LiteralPath $running -Value (Get-Date -Format s)
$snapshot = ''; $finished = $false
try {
    # ---------------------------------------------------------------- adapter + router
    $nic = @(Get-NetAdapter -Physical -ErrorAction SilentlyContinue | Where-Object { $_.Status -eq 'Up' -and $_.NdisPhysicalMedium -eq 14 }) | Select-Object -First 1
    if (-not $nic) { R 'no wired adapter with a link - test skipped'; return }
    $gw = (Get-NetRoute -DestinationPrefix '0.0.0.0/0' -InterfaceIndex $nic.ifIndex -ErrorAction SilentlyContinue | Sort-Object RouteMetric | Select-Object -First 1).NextHop
    if (-not $gw -or $gw -eq '0.0.0.0') { R 'no router (default gateway) - test skipped'; return }
    $drv = (Get-NetAdapter -Name $nic.Name).PnPDeviceID
    $key = $null
    foreach ($k in @(Get-ChildItem 'HKLM:\SYSTEM\CurrentControlSet\Control\Class\{4d36e972-e325-11ce-bfc1-08002be10318}' -ErrorAction SilentlyContinue)) {
        if ((Get-ItemProperty $k.PSPath -ErrorAction SilentlyContinue).NetCfgInstanceId -eq $nic.InterfaceGuid) { $key = $k.PSPath -replace '^Microsoft\.PowerShell\.Core\\Registry::HKEY_LOCAL_MACHINE', 'HKLM:'; break }
    }
    if (-not $key) { R 'adapter registry key not found - test skipped'; return }
    R ("adapter {0} ({1}), router {2}" -f $nic.Name, $nic.InterfaceDescription, $gw)
    $caps = Get-NicCaps $key
    R ("driver {0} offers {1} settings; not offered: {2}" -f (Get-NicValue $key 'DriverVersion'), $caps.Count, ((@('*RSS', '*NumRssQueues', '*RscIPv4', '*UsoIPv4', '*InterruptModerationRate', 'DMACoalescing') | Where-Object { -not $caps.ContainsKey($_) }) -join ', '))
    $snapshot = Save-NicSnapshot $key $drv 'before network test'; Set-NicPending $snapshot $nic.Name @() 90
    $props = (Get-ItemProperty -Path $key).PSObject.Properties.Name
    $probe = $false
    if ($Endpoint) { try { Add-Type -Path (Join-Path $PSScriptRoot 'PUPPYTOOL-NetProbe.cs') -ErrorAction Stop; $u0 = [NetProbe]::Run($Endpoint, [NetProbe]::Port, 200, 200); if ($u0.Error) { R ('UDP endpoint: ' + $u0.Error + ' - ping only') } else { $probe = $true; R ("UDP endpoint {0} answers" -f $Endpoint) } } catch { R ('UDP endpoint: ' + $_.Exception.Message) } }

    # ---------------------------------------------------------------- measuring
    $pinger = New-Object System.Net.NetworkInformation.Ping
    $buf = New-Object byte[] 32
    function Wait-Link {
        for ($i = 0; $i -lt 60; $i++) {
            Start-Sleep -Milliseconds 500
            if ((Get-NetAdapter -Name $nic.Name -ErrorAction SilentlyContinue).Status -eq 'Up') {
                try { if ($pinger.Send($gw, 500).Status -eq 'Success') { Start-Sleep -Seconds 2; return $true } } catch { }
            }
        }
        return $false
    }
    function Sample([int]$n) {
        $t = New-Object System.Collections.Generic.List[double]; $lost = 0
        $sw = New-Object System.Diagnostics.Stopwatch
        for ($i = 0; $i -lt 20; $i++) { try { [void]$pinger.Send($gw, 1000, $buf) } catch { } }   # warm-up
        for ($i = 0; $i -lt $n; $i++) {
            $sw.Restart()
            $ok = $false; try { $ok = ($pinger.Send($gw, 1000, $buf).Status -eq 'Success') } catch { }
            $sw.Stop()
            if ($ok) { $t.Add($sw.Elapsed.TotalMilliseconds) } else { $lost++ }
            Start-Sleep -Milliseconds 5
        }
        $jit = 0; for ($i = 1; $i -lt $t.Count; $i++) { $jit += [Math]::Abs($t[$i] - $t[$i - 1]) }; if ($t.Count -gt 1) { $jit /= ($t.Count - 1) }
        $a = $t.ToArray(); [Array]::Sort($a)
        if ($a.Length -eq 0) { return @{ Med = 9999; P99 = 9999; Lost = $lost; Jit = 9999 } }
        return @{ Med = $a[[int][Math]::Floor($a.Length / 2)]; P99 = $a[[Math]::Min($a.Length - 1, [int][Math]::Floor($a.Length * 0.99))]; Lost = $lost; Jit = $jit }
    }
    $haveNet = $false
    try { $haveNet = (Test-NetConnection -ComputerName 'speed.cloudflare.com' -Port 443 -InformationLevel Quiet -WarningAction SilentlyContinue) } catch { }
    function Counters { $s = Get-NetAdapterStatistics -Name $nic.Name -ErrorAction SilentlyContinue; return @{ T = Get-Date; Rx = [long]$s.ReceivedBytes; Disc = [long]$s.ReceivedDiscardedPackets; Err = [long]$s.ReceivedPacketErrors + [long]$s.OutboundPacketErrors + [long]$s.OutboundDiscardedPackets } }
    function Measure-Now {
        $c0 = Counters; $idle = Sample 300; $udp = $null; $load = $null; $mbit = 0; $cpu = $null
        if ($probe) { $udp = [NetProbe]::Run($Endpoint, [NetProbe]::Port, 1500, 250) }
        if ($haveNet) {
            $job = Start-Job -ScriptBlock {
                try { $w = New-Object System.Net.WebClient; $s = $w.OpenRead('https://speed.cloudflare.com/__down?bytes=200000000'); $b = New-Object byte[] 65536; $end = (Get-Date).AddSeconds(12); while ((Get-Date) -lt $end -and $s.Read($b, 0, $b.Length) -gt 0) { }; $s.Close() } catch { }
            }
            Start-Sleep -Milliseconds 1500
            $x0 = Counters; $cpu = Get-CimInstance Win32_PerfFormattedData_Counters_ProcessorInformation -Filter "Name='_Total'" -ErrorAction SilentlyContinue | Select-Object InterruptsPersec, DPCsQueuedPersec, PercentProcessorTime
            $load = Sample 300; $x1 = Counters; $mbit = ($x1.Rx - $x0.Rx) * 8 / 1MB / [Math]::Max(0.1, ($x1.T - $x0.T).TotalSeconds)
            Stop-Job $job -ErrorAction SilentlyContinue; Remove-Job $job -Force -ErrorAction SilentlyContinue
        }
        $c1 = Counters
        return @{ Idle = $idle; Load = $load; Udp = $udp; Mbit = $mbit; Disc = $c1.Disc - $c0.Disc; Err = $c1.Err - $c0.Err; Irq = $(if ($cpu) { [long]$cpu.InterruptsPersec } else { 0 }); Dpc = $(if ($cpu) { [long]$cpu.DPCsQueuedPersec } else { 0 }); Cpu = $(if ($cpu) { [long]$cpu.PercentProcessorTime } else { 0 }) }
    }
    function Fmt($m) {
        $s = 'idle {0:0.000}/{1:0.000} ms' -f $m.Idle.Med, $m.Idle.P99; if ($m.Load) { $s += ', download {0:0.000}/{1:0.000} ms at {2:0} Mbit/s, {3} interrupts/s, {4} DPCs/s, CPU {5} %' -f $m.Load.Med, $m.Load.P99, $m.Mbit, $m.Irq, $m.Dpc, $m.Cpu }
        if ($m.Udp) { $s += ', UDP {0:0.000}/{1:0.000} ms jitter {2:0.000} lost {3} reordered {4}' -f $m.Udp.MedianMs, $m.Udp.P99Ms, $m.Udp.JitterMs, $m.Udp.Lost, $m.Udp.Reordered }
        return $s + (', discards {0}, errors {1}' -f $m.Disc, $m.Err)
    }
    # one number per run (lower is better): median plus a share of the 99th percentile, UDP first when there is an endpoint
    function Score($m) { $s = $m.Idle.Med + 0.25 * $m.Idle.P99; if ($m.Load) { $s += $m.Load.Med + 0.25 * $m.Load.P99 }; if ($m.Udp) { $s += 2 * $m.Udp.MedianMs + 0.5 * $m.Udp.P99Ms }; return $s }
    function Losses($m) { $n = $m.Idle.Lost + $m.Disc + $m.Err; if ($m.Load) { $n += $m.Load.Lost }; if ($m.Udp) { $n += $m.Udp.Lost }; return $n }

    # ---------------------------------------------------------------- setting values
    function Set-Adapter([hashtable]$vals) {
        foreach ($k in $vals.Keys) {
            if ($k -eq 'URO') { & netsh.exe int udp set global ('uro=' + $vals[$k]) | Out-Null; continue }
            $kind = 'String'; try { $kind = (Get-Item -Path $key).GetValueKind($k).ToString() } catch { }   # keep the driver's own type
            $v = $vals[$k]; if ($kind -eq 'DWord') { $v = [int]$(if ("$v" -like '0x*') { [Convert]::ToInt32("$v".Substring(2), 16) } else { "$v" }) }
            New-ItemProperty -Path $key -Name $k -Value $v -PropertyType $kind -Force | Out-Null
        }
        if (@($vals.Keys | Where-Object { $_ -ne 'URO' }).Count) { Restart-NetAdapter -Name $nic.Name -Confirm:$false -ErrorAction SilentlyContinue; if (-not (Wait-Link)) { throw ('the connection did not come back after ' + (($vals.Keys | ForEach-Object { $_ + '=' + $vals[$_] }) -join ', ')) } }
    }
    function Cur($k) { if ($k -eq 'URO') { if ((& netsh.exe int udp show global | Out-String) -match 'Receive Offload.*:\s*enabled') { 'enabled' } else { 'disabled' } } else { "$((Get-ItemProperty -Path $key -Name $k -ErrorAction SilentlyContinue).$k)" } }

    $cands = New-Object System.Collections.ArrayList
    function Add-Cand([string]$label, [hashtable]$base, [hashtable]$alt) {
        foreach ($k in @($alt.Keys)) {
            if ($k -eq 'URO') { continue }
            if ($caps.ContainsKey($k)) { $v = Test-NicValue $caps $k $alt[$k]; if (-not $v.Ok) { return }; $alt[$k] = $v.Value; $v = Test-NicValue $caps $k $base[$k]; if ($v.Ok) { $base[$k] = $v.Value } }
            elseif (-not ($props -contains $k)) { return }   # adapter doesn't have it
        }
        [void]$cands.Add(@{ Label = $label; Base = $base; Alt = $alt })
    }
    Add-Cand 'RSS off (1 queue on vs off)' @{ '*RSS' = '1' } @{ '*RSS' = '0' }
    foreach ($q in '2', '4') { Add-Cand "RSS with $q queues" @{ '*RSS' = '1'; '*NumRssQueues' = '1' } @{ '*RSS' = '1'; '*NumRssQueues' = $q } }
    Add-Cand 'Interrupt moderation on' @{ '*InterruptModeration' = '0' } @{ '*InterruptModeration' = '1' }
    Add-Cand 'Flow control on' @{ '*FlowControl' = '0' } @{ '*FlowControl' = '3' }
    if ($caps['*ReceiveBuffers']) { Add-Cand 'Receive buffers: driver default' @{ '*ReceiveBuffers' = '2048' } @{ '*ReceiveBuffers' = $caps['*ReceiveBuffers'].Default } }
    if ($caps['*TransmitBuffers']) { Add-Cand 'Transmit buffers: driver default' @{ '*TransmitBuffers' = '2048' } @{ '*TransmitBuffers' = $caps['*TransmitBuffers'].Default } }
    Add-Cand 'RSC on (receive coalescing)' @{ '*RscIPv4' = '0'; '*RscIPv6' = '0' } @{ '*RscIPv4' = '1'; '*RscIPv6' = '1' }
    Add-Cand 'USO on (UDP send offload)' @{ '*UsoIPv4' = '0'; '*UsoIPv6' = '0' } @{ '*UsoIPv4' = '1'; '*UsoIPv6' = '1' }
    Add-Cand 'LSO on (large send offload)' @{ '*LsoV2IPv4' = '0'; '*LsoV2IPv6' = '0' } @{ '*LsoV2IPv4' = '1'; '*LsoV2IPv6' = '1' }
    Add-Cand 'URO on (UDP receive coalescing)' @{ 'URO' = 'disabled' } @{ 'URO' = 'enabled' }
    Add-Cand 'Realtek Tx/RxOptimizeThreshold 0' @{ 'TxOptimizeThreshold' = "$(Cur 'TxOptimizeThreshold')"; 'RxOptimizeThreshold' = "$(Cur 'RxOptimizeThreshold')" } @{ 'TxOptimizeThreshold' = '0'; 'RxOptimizeThreshold' = '0' }
    Add-Cand 'Realtek EnableEDT off' @{ 'EnableEDT' = "$(Cur 'EnableEDT')" } @{ 'EnableEDT' = '0' }
    Add-Cand 'Realtek SwIML 0' @{ 'SwIML' = "$(Cur 'SwIML')" } @{ 'SwIML' = '0' }
    Add-Cand 'Realtek IntMitiInterval 0' @{ 'IntMitiInterval' = "$(Cur 'IntMitiInterval')" } @{ 'IntMitiInterval' = '0' }
    # a candidate that equals the baseline already isn't a test
    $cands = @($cands | Where-Object { $c = $_; @($c.Alt.Keys | Where-Object { $c.Alt[$_] -ne $c.Base[$_] }).Count -gt 0 })
    R ("{0} candidate(s); download load: {1}" -f $cands.Count, $(if ($haveNet) { 'yes (Cloudflare)' } else { 'no internet - idle only' }))

    $win = @{}; $rnd = New-Object Random; $clock = [Diagnostics.Stopwatch]::StartNew()
    foreach ($c in $cands) {
        if ($clock.Elapsed.TotalMinutes -gt 18) { R ('{0}: not tested, 18 minutes are over' -f $c.Label); continue }
        $sb = @(); $sa = @(); $lb = 0; $la = 0; $lines = @(); $out = ''
        for ($p = 1; $p -le 6; $p++) {
            $first = $rnd.Next(2)
            foreach ($which in $(if ($first) { 'base', 'alt' } else { 'alt', 'base' })) {
                if ($which -eq 'base') { Set-Adapter $c.Base; $m = Measure-Now; $sb += (Score $m); $lb += (Losses $m); $lines += ('    CuteOS : ' + (Fmt $m)) }
                else { Set-Adapter $c.Alt; $m = Measure-Now; $sa += (Score $m); $la += (Losses $m); $lines += ('    tested : ' + (Fmt $m)) }
            }
            if ($p -le 2 -and $sa[-1] -ge $sb[-1]) { $out = "not kept - no better in pair $p"; break }
        }
        $won = $false
        if (-not $out) {
            $r = Compare-Paired $sb $sa; $won = $r.Hi -lt 0 -and $la -le $lb
            $out = $(if ($won) { 'KEPT' } elseif ($la -gt $lb) { 'not kept - more loss, discards or errors' } else { 'not kept - the difference is within the noise' }) + (' (difference {0:0.000}, 95 % between {1:0.000} and {2:0.000}, {3} pairs)' -f $r.Diff, $r.Lo, $r.Hi, $r.N)
        }
        R ("{0}: {1}" -f $c.Label, $out); foreach ($x in $lines) { R $x }
        if ($won) { foreach ($k in $c.Alt.Keys) { $win[$k] = $c.Alt[$k] } } else { Set-Adapter $c.Base }
    }
    # final state: defaults + winners
    if ($win.Count) { Set-Adapter $win }
    $out = [ordered]@{ date = (Get-Date -Format s); adapter = $nic.InterfaceDescription; router = $gw; values = $win }
    $out | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $json -Encoding UTF8
    R ("done - {0} value(s) changed from the CuteOS defaults" -f $win.Count); $finished = $true
} catch { R ('test stopped: ' + $_.Exception.Message) }
finally {
    if ($snapshot -and -not $finished) {
        try { $n = Restore-NicSnapshot $snapshot; Restart-NetAdapter -Name $nic.Name -Confirm:$false -ErrorAction SilentlyContinue; R ("adapter put back to how it was before the test ({0} value(s)); connected: {1}" -f $n, (Wait-Link)) } catch { R ('restore: ' + $_.Exception.Message) }
    }
    if ($snapshot) { Clear-NicPending }
    try { Set-Content -LiteralPath $report -Value ($rep -join "`r`n") -Encoding UTF8 } catch { }
    Set-Content -LiteralPath $done -Value (Get-Date -Format s)
    Remove-Item -LiteralPath $running -Force -ErrorAction SilentlyContinue
}
