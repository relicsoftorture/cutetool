<#
    CuteOS-NetTest.ps1 - finds the lowest-latency setting for each disputed network value ON THIS PC.
    Run once by CuteTool at its first start after an install / update (nothing else is launched while it
    runs), and again from the tray (Network test). Takes about 8 minutes; the connection drops for a few
    seconds each time the adapter restarts. Don't game or download during it.

    How it decides: for every candidate value it alternates  baseline -> candidate -> baseline -> candidate,
    each time measuring the round trip to your router (300 pings, sub-millisecond timer) while idle and
    while a download runs. A candidate is kept only if it beats the baseline in BOTH rounds, by more than
    5 % on the median AND without a worse 99th percentile or any extra packet loss. Otherwise the CuteOS
    default stays (a tie is not a win - most of these change less than the ping noise).

    Tested (only what your adapter has):  RSS on/off, RSC, USO, LSO, URO (UDP receive coalescing),
    Realtek hidden: Tx/RxOptimizeThreshold, EnableEDT, SwIML, IntMitiInterval.
    Buffers are NOT tested: they stay at 2048 (your choice).
    Winners -> C:\ProgramData\PUPPYOS\nic-test.json (CuteOS-Network.ps1 applies them from then on)
    Report  -> C:\ProgramData\PUPPYOS\nic-test.txt     Log: network.log
#>
param([switch]$Auto)
$ErrorActionPreference = 'Continue'
$root = Join-Path $env:ProgramData 'PUPPYOS'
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
Set-Content -LiteralPath $running -Value (Get-Date -Format s)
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
    $props = (Get-ItemProperty -Path $key).PSObject.Properties.Name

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
        $a = $t.ToArray(); [Array]::Sort($a)
        if ($a.Length -eq 0) { return @{ Med = 9999; P99 = 9999; Lost = $lost } }
        return @{ Med = $a[[int][Math]::Floor($a.Length / 2)]; P99 = $a[[Math]::Min($a.Length - 1, [int][Math]::Floor($a.Length * 0.99))]; Lost = $lost }
    }
    $haveNet = $false
    try { $haveNet = (Test-NetConnection -ComputerName 'speed.cloudflare.com' -Port 443 -InformationLevel Quiet -WarningAction SilentlyContinue) } catch { }
    function Measure-Now {
        $idle = Sample 300
        $load = $null
        if ($haveNet) {
            $job = Start-Job -ScriptBlock {
                try { $w = New-Object System.Net.WebClient; $s = $w.OpenRead('https://speed.cloudflare.com/__down?bytes=200000000'); $b = New-Object byte[] 65536; $end = (Get-Date).AddSeconds(12); while ((Get-Date) -lt $end -and $s.Read($b, 0, $b.Length) -gt 0) { }; $s.Close() } catch { }
            }
            Start-Sleep -Milliseconds 1500
            $load = Sample 300
            Stop-Job $job -ErrorAction SilentlyContinue; Remove-Job $job -Force -ErrorAction SilentlyContinue
        }
        return @{ Idle = $idle; Load = $load }
    }
    function Fmt($m) { $s = 'idle {0:0.000}/{1:0.000} ms' -f $m.Idle.Med, $m.Idle.P99; if ($m.Load) { $s += ', download {0:0.000}/{1:0.000} ms' -f $m.Load.Med, $m.Load.P99 }; return $s + ' (median/99th)' }
    # candidate better than baseline? (both idle and load must not get worse; at least one median >5 % better)
    function Better($c, $b) {
        $parts = @(, @($c.Idle, $b.Idle)); if ($c.Load -and $b.Load) { $parts += , @($c.Load, $b.Load) }
        $gain = $false
        foreach ($p in $parts) {
            $x = $p[0]; $y = $p[1]
            if ($x.Lost -gt $y.Lost -or $x.P99 -gt $y.P99 * 1.02 -or $x.Med -gt $y.Med * 1.02) { return $false }
            if ($x.Med -lt $y.Med * 0.95) { $gain = $true }
        }
        return $gain
    }

    # ---------------------------------------------------------------- setting values
    function Set-Adapter([hashtable]$vals) {
        foreach ($k in $vals.Keys) {
            if ($k -eq 'URO') { & netsh.exe int udp set global ('uro=' + $vals[$k]) | Out-Null; continue }
            $kind = 'String'; try { $kind = (Get-Item -Path $key).GetValueKind($k).ToString() } catch { }   # keep the driver's own type
            $v = $vals[$k]; if ($kind -eq 'DWord') { $v = [int]$(if ("$v" -like '0x*') { [Convert]::ToInt32("$v".Substring(2), 16) } else { "$v" }) }
            New-ItemProperty -Path $key -Name $k -Value $v -PropertyType $kind -Force | Out-Null
        }
        if (@($vals.Keys | Where-Object { $_ -ne 'URO' }).Count) { Restart-NetAdapter -Name $nic.Name -Confirm:$false -ErrorAction SilentlyContinue; [void](Wait-Link) }
    }
    function Cur($k) { if ($k -eq 'URO') { if ((& netsh.exe int udp show global | Out-String) -match 'Receive Offload.*:\s*enabled') { 'enabled' } else { 'disabled' } } else { "$((Get-ItemProperty -Path $key -Name $k -ErrorAction SilentlyContinue).$k)" } }

    $cands = New-Object System.Collections.ArrayList
    function Add-Cand([string]$label, [hashtable]$base, [hashtable]$alt) {
        foreach ($k in $alt.Keys) { if ($k -ne 'URO' -and -not ($props -contains $k)) { return } }   # adapter doesn't have it
        [void]$cands.Add(@{ Label = $label; Base = $base; Alt = $alt })
    }
    Add-Cand 'RSS off (1 queue on vs off)' @{ '*RSS' = '1' } @{ '*RSS' = '0' }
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

    $win = @{}
    foreach ($c in $cands) {
        Set-Adapter $c.Base; $b1 = Measure-Now
        Set-Adapter $c.Alt;  $a1 = Measure-Now
        Set-Adapter $c.Base; $b2 = Measure-Now
        Set-Adapter $c.Alt;  $a2 = Measure-Now
        $won = (Better $a1 $b1) -and (Better $a2 $b2)
        R ("{0}: {1}" -f $c.Label, $(if ($won) { 'KEPT - lower latency in both rounds' } else { 'not kept (no clear win) - CuteOS default stays' }))
        R ("    default: {0} | {1}" -f (Fmt $b1), (Fmt $b2))
        R ("    tested : {0} | {1}" -f (Fmt $a1), (Fmt $a2))
        if ($won) { foreach ($k in $c.Alt.Keys) { $win[$k] = $c.Alt[$k] } } else { Set-Adapter $c.Base }
    }
    # final state: defaults + winners
    if ($win.Count) { Set-Adapter $win }
    $out = [ordered]@{ date = (Get-Date -Format s); adapter = $nic.InterfaceDescription; router = $gw; values = $win }
    $out | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $json -Encoding UTF8
    R ("done - {0} value(s) changed from the CuteOS defaults" -f $win.Count)
} catch { R ('test stopped: ' + $_.Exception.Message) }
finally {
    try { Set-Content -LiteralPath $report -Value ($rep -join "`r`n") -Encoding UTF8 } catch { }
    Set-Content -LiteralPath $done -Value (Get-Date -Format s)
    Remove-Item -LiteralPath $running -Force -ErrorAction SilentlyContinue
}
