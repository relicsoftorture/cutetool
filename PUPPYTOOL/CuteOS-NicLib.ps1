<#
    CuteOS-NicLib.ps1 - shared network-adapter functions (dot-sourced by CuteOS-Network.ps1 and CuteOS-NetTest.ps1).

    The driver says what it supports: every setting it exposes has a key  <adapter>\Ndi\params\<keyword>  with its type,
    the allowed values (enum) or min / max / step (int) and the default. Nothing outside that is written.
    A snapshot of the adapter is taken before a change. If the connection worked before and is dead afterwards, the
    snapshot is put back and the adapter restarted - also when this script or the PC dies halfway (RunOnce + watchdog).
#>
$NicRoot = $(if ($env:PUPPYOS_TEST_ROOT) { $env:PUPPYOS_TEST_ROOT } else { Join-Path $env:ProgramData 'PUPPYOS' })
$NicPending = Join-Path $NicRoot 'nic-change.pending'
$NicSnapDir = Join-Path $NicRoot 'nic-snapshots'

# what the driver exposes: name -> Type, Values, Min, Max, Step, Default, Desc
function Get-NicCaps([string]$key) {
    $o = @{}
    foreach ($k in @(Get-ChildItem -LiteralPath "$key\Ndi\params" -ErrorAction SilentlyContinue)) {
        $p = Get-ItemProperty -LiteralPath $k.PSPath -ErrorAction SilentlyContinue
        $vals = @(); $e = Get-Item -LiteralPath (Join-Path $k.PSPath 'enum') -ErrorAction SilentlyContinue
        if ($e) { $vals = @($e.GetValueNames() | Where-Object { $_ -ne '' }) }
        $o[$k.PSChildName] = [pscustomobject]@{ Name = $k.PSChildName; Type = "$($p.type)".ToLower(); Values = $vals; Min = "$($p.min)"; Max = "$($p.max)"; Step = "$($p.step)"; Default = "$($p.default)"; Desc = "$($p.ParamDesc)" }
    }
    return $o
}
# may this value be written? Ok, the value to use (a number above the driver's maximum becomes the maximum), and why not
function Test-NicValue($caps, [string]$name, [string]$value) {
    $c = $caps[$name]
    if (-not $c) { return @{ Ok = $false; Value = $null; Why = 'the driver does not offer this setting' } }
    if ($c.Values.Count) {
        if ($c.Values -contains $value) { return @{ Ok = $true; Value = $value; Why = '' } }
        return @{ Ok = $false; Value = $null; Why = "not one of the driver's values ($($c.Values -join ', '))" }
    }
    if ($c.Type -in 'int', 'long', 'word', 'dword') {
        $n = 0L; if (-not [long]::TryParse($value, [ref]$n)) { return @{ Ok = $false; Value = $null; Why = 'not a number' } }
        $min = 0L; $max = 0L; $step = 0L; $hasMin = [long]::TryParse($c.Min, [ref]$min); $hasMax = [long]::TryParse($c.Max, [ref]$max); [void][long]::TryParse($c.Step, [ref]$step); $why = ''
        if ($hasMin -and $n -lt $min) { $n = $min; $why = "raised to the driver's minimum" }
        if ($hasMax -and $n -gt $max) { $n = $max; $why = "lowered to the driver's maximum" }
        if ($step -gt 1 -and $hasMin -and (($n - $min) % $step) -ne 0) { $n = $min + [Math]::Floor(($n - $min) / $step) * $step; $why = "rounded to the driver's step of $step" }
        return @{ Ok = $true; Value = "$n"; Why = $why }
    }
    return @{ Ok = $true; Value = $value; Why = '' }
}
function Get-NicValue([string]$key, [string]$name) { return (Get-ItemProperty -LiteralPath $key -Name $name -ErrorAction SilentlyContinue).$name }

# ---- snapshot: every plain value on the adapter key plus its interrupt policy
function Save-NicSnapshot([string]$key, [string]$instanceId, [string]$label) {
    New-Item -ItemType Directory -Path $NicSnapDir -Force | Out-Null
    $vals = @(); $item = Get-Item -LiteralPath $key -ErrorAction Stop
    foreach ($n in $item.GetValueNames()) { if ($n) { $k = $item.GetValueKind($n).ToString(); if ($k -in 'String', 'DWord', 'ExpandString') { $vals += [pscustomobject]@{ Name = $n; Kind = $k; Data = "$($item.GetValue($n))" } } } }
    $f = Join-Path $NicSnapDir ('nic-{0}.json' -f (Get-Date -Format 'yyyyMMdd-HHmmss-fff'))
    [pscustomobject]@{ Date = (Get-Date -Format s); Label = $label; Key = $key; InstanceId = $instanceId; Driver = "$(Get-NicValue $key 'DriverVersion')"; Values = $vals } | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $f -Encoding UTF8
    # keep the 10 newest
    @(Get-ChildItem -LiteralPath $NicSnapDir -Filter 'nic-*.json' | Sort-Object Name -Descending | Select-Object -Skip 10) | Remove-Item -Force -ErrorAction SilentlyContinue
    return $f
}
# puts back only what differs; values that did not exist in the snapshot are removed if the caller names them
function Restore-NicSnapshot([string]$file, [string[]]$added = @()) {
    $s = Get-Content -LiteralPath $file -Raw | ConvertFrom-Json; $n = 0
    if (-not (Test-Path -LiteralPath $s.Key)) { throw 'the adapter from this snapshot is not there any more' }
    $now = "$(Get-NicValue $s.Key 'DriverVersion')"; if ($s.Driver -and $now -and $now -ne $s.Driver) { throw "the driver changed since this snapshot ($($s.Driver) -> $now)" }
    foreach ($v in $s.Values) {
        if ("$(Get-NicValue $s.Key $v.Name)" -eq "$($v.Data)") { continue }
        $d = $(if ($v.Kind -eq 'DWord') { [int]$v.Data } else { $v.Data }); New-ItemProperty -LiteralPath $s.Key -Name $v.Name -Value $d -PropertyType $v.Kind -Force -ErrorAction Stop | Out-Null; $n++
    }
    $had = @($s.Values | ForEach-Object { $_.Name })
    foreach ($a in $added) { if ($had -notcontains $a -and $null -ne (Get-NicValue $s.Key $a)) { Remove-ItemProperty -LiteralPath $s.Key -Name $a -ErrorAction SilentlyContinue; $n++ } }
    return $n
}

# ---- is it safe to restart the adapter right now? '' = yes
function Get-NicBusyReason {
    if ("$env:SESSIONNAME" -like 'RDP-*') { return 'this is a remote session' }
    try { if ((& qwinsta.exe 2>$null | Out-String) -match '(?m)rdp-tcp#\d+\s+\S+\s+\d+\s+Active') { return 'someone is connected by Remote Desktop' } } catch { }
    $games = @('FortniteClient-Win64-Shipping', 'VALORANT-Win64-Shipping', 'RobloxPlayerBeta', 'FPSAimTrainer-Win64-Shipping', 'FPSAimTrainer', 'javaw')
    try { $c = Get-Content (Join-Path $NicRoot 'puppytool.json') -Raw -ErrorAction Stop | ConvertFrom-Json; $games += @($c.games) } catch { }
    foreach ($g in @($games | Where-Object { $_ } | Select-Object -Unique)) { if (Get-Process -Name $g -ErrorAction SilentlyContinue) { return "a game is running ($g)" } }
    return ''
}
function Get-NicGateway([int]$ifIndex) { $r = Get-NetRoute -DestinationPrefix '0.0.0.0/0' -InterfaceIndex $ifIndex -ErrorAction SilentlyContinue | Sort-Object RouteMetric | Select-Object -First 1; if ($r -and $r.NextHop -ne '0.0.0.0') { return $r.NextHop } return '' }
# connected = link up and either the router answers or (some routers ignore ping) Windows still has an address and a neighbour
function Test-NicConnected([string]$name, [int]$ifIndex, [string]$gw, [int]$timeoutSec) {
    $end = (Get-Date).AddSeconds($timeoutSec); $p = New-Object System.Net.NetworkInformation.Ping
    do {
        if ((Get-NetAdapter -Name $name -ErrorAction SilentlyContinue).Status -eq 'Up') {
            if (-not $gw) { return $true }
            try { if ($p.Send($gw, 500).Status -eq 'Success') { return $true } } catch { }
            $nb = Get-NetNeighbor -InterfaceIndex $ifIndex -IPAddress $gw -ErrorAction SilentlyContinue; if ($nb -and "$($nb.State)" -in 'Reachable', 'Stale', 'Delay', 'Probe', 'Permanent' -and $nb.LinkLayerAddress -notmatch '^(00-?){6}$') { if ((Get-Date) -gt $end.AddSeconds(-5)) { return $true } }
        }
        Start-Sleep -Milliseconds 500
    } while ((Get-Date) -lt $end)
    return $false
}
# ---- crash safety: RunOnce puts the snapshot back at the next sign-in, the watchdog does it after N minutes
function Set-NicPending([string]$snapshot, [string]$name, [string[]]$added, [int]$minutes) {
    [pscustomobject]@{ Snapshot = $snapshot; Adapter = $name; Added = $added; Date = (Get-Date -Format s); Deadline = (Get-Date).AddMinutes($minutes).ToString('o') } | ConvertTo-Json | Set-Content -LiteralPath $NicPending -Encoding UTF8
    if ($env:PUPPYOS_TEST_ROOT) { return }
    $cmd = 'powershell.exe -NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File "{0}" -Recover' -f (Join-Path $PSScriptRoot 'CuteOS-Network.ps1')
    New-ItemProperty -Path 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\RunOnce' -Name 'CuteOS Network Recover' -Value $cmd -PropertyType String -Force -ErrorAction SilentlyContinue | Out-Null
    Start-Process powershell.exe -ArgumentList ('-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File "{0}" -Recover -Watch' -f (Join-Path $PSScriptRoot 'CuteOS-Network.ps1')) -WindowStyle Hidden
}
function Clear-NicPending { Remove-Item -LiteralPath $NicPending -Force -ErrorAction SilentlyContinue; if (-not $env:PUPPYOS_TEST_ROOT) { Remove-ItemProperty -Path 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\RunOnce' -Name 'CuteOS Network Recover' -ErrorAction SilentlyContinue } }
# one guarded change: validate -> snapshot -> write -> restart -> check -> keep or roll back
#   $restart and $connected are script blocks so this can be tested without a network card
function Invoke-NicChange([string]$key, [string]$instanceId, [hashtable]$values, [scriptblock]$restart, [scriptblock]$connected, [string]$label, [string]$adapter = '', [int]$minutes = 3) {
    $caps = Get-NicCaps $key; $todo = @{}; $skipped = @()
    foreach ($k in $values.Keys) { $t = Test-NicValue $caps $k "$($values[$k])"; if ($t.Ok) { if ("$(Get-NicValue $key $k)" -ne $t.Value) { $todo[$k] = $t.Value } } else { $skipped += "${k}: $($t.Why)" } }
    if (-not $todo.Count) { return @{ Changed = 0; RolledBack = $false; Skipped = $skipped; Snapshot = '' } }
    $was = [bool](& $connected); $snap = Save-NicSnapshot $key $instanceId $label; $added = @($todo.Keys | Where-Object { $null -eq (Get-NicValue $key $_) }); Set-NicPending $snap $adapter $added $minutes
    try {
        foreach ($k in $todo.Keys) { $kind = 'String'; try { $kind = (Get-Item -LiteralPath $key).GetValueKind($k).ToString() } catch { }; $d = $(if ($kind -eq 'DWord') { [int]$todo[$k] } else { $todo[$k] }); New-ItemProperty -LiteralPath $key -Name $k -Value $d -PropertyType $kind -Force -ErrorAction Stop | Out-Null }
        & $restart | Out-Null
        if ($was -and -not (& $connected)) { throw 'the connection did not come back' }
        Clear-NicPending; return @{ Changed = $todo.Count; RolledBack = $false; Skipped = $skipped; Snapshot = $snap }
    } catch {
        $why = $_.Exception.Message; [void](Restore-NicSnapshot $snap $added); try { & $restart | Out-Null } catch { $why += ' (and the adapter restart failed again: ' + $_.Exception.Message + ')' }; $back = [bool](& $connected); Clear-NicPending
        return @{ Changed = 0; RolledBack = $true; Why = $why; Recovered = $back; Skipped = $skipped; Snapshot = $snap }
    }
}
# mean difference b-a with a 95% t interval; needs 5 pairs
function Compare-Paired([double[]]$a, [double[]]$b) {
    $t = 12.706, 4.303, 3.182, 2.776, 2.571, 2.447, 2.365, 2.306, 2.262; $n = [Math]::Min($a.Count, $b.Count); $d = @(for ($i = 0; $i -lt $n; $i++) { $b[$i] - $a[$i] }); $m = ($d | Measure-Object -Average).Average
    if ($n -lt 2) { return @{ N = $n; Diff = $m; Lo = [double]::NegativeInfinity; Hi = [double]::PositiveInfinity } }
    $v = 0; foreach ($x in $d) { $v += ($x - $m) * ($x - $m) }; $h = $t[[Math]::Min(8, $n - 2)] * [Math]::Sqrt($v / ($n - 1) / $n); return @{ N = $n; Diff = $m; Lo = $m - $h; Hi = $m + $h }
}

# Read PE imports without loading/executing a driver. A malformed or unrecognized file is Unknown.
function Get-NicPeImports([byte[]]$bytes) {
    try {
        if ($bytes.Length -lt 256 -or [BitConverter]::ToUInt16($bytes,0) -ne 0x5A4D) { return }
        $pe=[BitConverter]::ToInt32($bytes,60)
        if ($pe -lt 64 -or $pe -gt ($bytes.Length-24) -or [BitConverter]::ToUInt32($bytes,$pe) -ne 0x4550) { return }
        $sections=[BitConverter]::ToUInt16($bytes,$pe+6)
        $optSize=[BitConverter]::ToUInt16($bytes,$pe+20)
        $opt=$pe+24
        if ($sections -gt 96 -or $opt+$optSize+40*$sections -gt $bytes.Length) { return }
        $magic=[BitConverter]::ToUInt16($bytes,$opt)
        $dataOffset=if ($magic -eq 0x20B) {112} elseif ($magic -eq 0x10B) {96} else {return}
        if ($optSize -lt $dataOffset+16) {return}
        if ([BitConverter]::ToUInt32($bytes,$opt+$dataOffset-4) -lt 2) {return}
        $rva=[BitConverter]::ToUInt32($bytes,$opt+$dataOffset+8)
        $dirSize=[BitConverter]::ToUInt32($bytes,$opt+$dataOffset+12)
        $headers=[BitConverter]::ToUInt32($bytes,$opt+60)
        if (!$rva -or $dirSize -lt 20) {return}
        $sectionBase=$opt+$optSize
        function Offset([uint32]$address) {
            if ($address -lt $headers -and $address -lt $bytes.Length) {return [int]$address}
            for($i=0;$i -lt $sections;$i++) {
                $idx=$sectionBase+40*$i
                $va=[BitConverter]::ToUInt32($bytes,$idx+12)
                $rawSize=[BitConverter]::ToUInt32($bytes,$idx+16)
                $raw=[BitConverter]::ToUInt32($bytes,$idx+20)
                if ($address -ge $va -and ([long]$address-$va) -lt $rawSize) {
                    $o=[long]$raw+$address-$va
                    if ($o -ge 0 -and $o -lt $bytes.Length) {return [int]$o}
                }
            }
            return -1
        }
        $limit=[Math]::Min(512,[Math]::Floor($dirSize/20))
        for($i=0;$i -lt $limit;$i++) {
            $entry=Offset ([uint32]($rva+20*$i))
            if ($entry -lt 0 -or $entry -gt $bytes.Length-20) { break }
            $nameRva=[BitConverter]::ToUInt32($bytes,$entry+12)
            if (!$nameRva) {break}
            $start=Offset $nameRva
            if ($start -lt 0) {continue}
            $end=$start
            while ($end -lt $bytes.Length -and $end-$start -lt 256 -and $bytes[$end] -ne 0) {$end++}
            if ($end -lt $bytes.Length -and $bytes[$end] -eq 0 -and $end -gt $start) { [Text.Encoding]::ASCII.GetString($bytes,$start,$end-$start).ToLowerInvariant() }
        }
    } catch {return}
}
function Get-CuteNicDriverModel([string]$instanceId) {
    try {
        $service=(Get-PnpDeviceProperty -InstanceId $instanceId -KeyName 'DEVPKEY_Device_Service' -ErrorAction Stop).Data
        if (!$service -or $service -notmatch '^[A-Za-z0-9_.-]+$') {return 'Unknown'}
        $image=(Get-ItemProperty -LiteralPath ("HKLM:\SYSTEM\CurrentControlSet\Services\"+$service) -Name ImagePath -ErrorAction Stop).ImagePath
        $image=[Environment]::ExpandEnvironmentVariables("$image").Trim().Trim('"')
        if ($image.StartsWith('\SystemRoot\',[StringComparison]::OrdinalIgnoreCase)) {$image=Join-Path $env:SystemRoot $image.Substring(12)}
        elseif ($image.StartsWith('\??\')) {$image=$image.Substring(4)}
        elseif ($image.StartsWith('System32\',[StringComparison]::OrdinalIgnoreCase)) {$image=Join-Path $env:SystemRoot $image}
        $file=Get-Item -LiteralPath $image -ErrorAction Stop
        if ($file.Extension -ne '.sys' -or $file.Length -gt 64MB -or $file.PSIsContainer) {return 'Unknown'}
        $imports=@(Get-NicPeImports ([IO.File]::ReadAllBytes($file.FullName)))
        if ($imports -contains 'netadaptercx.sys') {return 'NetAdapterCx'}
        if ($imports -contains 'ndis.sys') {return 'NDIS'}
        return 'Unknown'
    } catch {return 'Unknown'}
}

# Alternate WindowsHero power-saving keywords. Do not invent registry entries
# or override an existing standard keyword for the same feature.
function Get-CuteWiredPowerAliases($caps, [string[]]$properties) {
    $aliases = [ordered]@{
        EEE = @('*EEE','*EnergyEfficientEthernet','EeePhyEnable')
        UltraLowPowerMode = @('ULPMode')
        SipsEnabled = @('SystemIdlePowerSaver')
    }
    foreach ($aliasName in $aliases.Keys) {
        if ($properties -notcontains $aliasName -or !$caps.ContainsKey($aliasName)) { continue }
        $values = @($caps[$aliasName].Values)
        if ($values.Count -ne 2 -or $values -notcontains '0' -or $values -notcontains '1') { continue }
        if (@($aliases[$aliasName] | Where-Object { $properties -contains $_ }).Count) { continue }
        $aliasName
    }
}
