# CI: network-adapter functions against a made-up adapter key in HKCU (Windows PowerShell 5.1). No network card is touched.
$ErrorActionPreference = 'Stop'
$env:PUPPYOS_TEST_ROOT = Join-Path $env:TEMP ('nictest-' + [guid]::NewGuid()); New-Item -ItemType Directory $env:PUPPYOS_TEST_ROOT | Out-Null
. (Join-Path $PSScriptRoot '..\PUPPYTOOL\CuteOS-NicLib.ps1')
$fail = 0; function Ok($c, $m) { if ($c) { Write-Host "ok   $m" } else { Write-Host "FAIL $m"; $script:fail++ } }
$key = 'HKCU:\Software\CuteOSNicTest'; Remove-Item $key -Recurse -Force -ErrorAction SilentlyContinue; New-Item $key -Force | Out-Null
function P($n, $type, $def, $enum, $min, $max, $step) {
    $k = "$key\Ndi\params\$n"; New-Item $k -Force | Out-Null; Set-ItemProperty -LiteralPath $k -Name type -Value $type; Set-ItemProperty -LiteralPath $k -Name default -Value $def
    if ($enum) { New-Item "$k\enum" -Force | Out-Null; foreach ($e in $enum) { New-ItemProperty -LiteralPath "$k\enum" -Name $e -Value "v$e" | Out-Null } }
    if ($max) { Set-ItemProperty -LiteralPath $k -Name min -Value $min; Set-ItemProperty -LiteralPath $k -Name max -Value $max; Set-ItemProperty -LiteralPath $k -Name step -Value $step }
}
# the shape of Realtek's rt25cx21x64.inf 1125.31: no RSS, buffers 32-4096 in steps of 8
P '*InterruptModeration' 'enum' '1' @('0', '1'); P '*FlowControl' 'enum' '3' @('0', '3'); P '*ReceiveBuffers' 'int' '1024' $null '32' '4096' '8'; P '*EEE' 'enum' '0' @('0', '1')
foreach ($v in @{ '*InterruptModeration' = '1'; '*FlowControl' = '3'; '*ReceiveBuffers' = '1024'; 'DriverVersion' = '1125.31.50.603' }.GetEnumerator()) { New-ItemProperty -LiteralPath $key -Name $v.Key -Value $v.Value -PropertyType String | Out-Null }
$caps = Get-NicCaps $key
Ok ($caps.Count -eq 4 -and $caps['*FlowControl'].Values.Count -eq 2 -and $caps['*ReceiveBuffers'].Max -eq '4096') 'reads what the driver exposes'
Ok (-not (Test-NicValue $caps '*RSS' '1').Ok) 'a setting the driver does not have is refused'
Ok (-not (Test-NicValue $caps '*NumRssQueues' '4').Ok) 'queue count without RSS is refused'
Ok (-not (Test-NicValue $caps '*FlowControl' '1').Ok) 'a value outside the driver list is refused'
Ok ((Test-NicValue $caps '*ReceiveBuffers' '9999').Value -eq '4096') 'too many buffers become the maximum'
Ok ((Test-NicValue $caps '*ReceiveBuffers' '101').Value -eq '96') 'buffers follow the step size'
Ok (-not (Test-NicValue $caps '*ReceiveBuffers' 'lots').Ok) 'text in a number setting is refused'

$script:restarts = 0; $up = { $true }; $restart = { $script:restarts++ }
$r = Invoke-NicChange $key 'TEST' @{ '*InterruptModeration' = '0'; '*RSS' = '1' } $restart $up 'good change'
Ok ($r.Changed -eq 1 -and $r.Skipped.Count -eq 1 -and (Get-NicValue $key '*InterruptModeration') -eq '0' -and $null -eq (Get-NicValue $key '*RSS')) 'valid value written, unsupported one skipped and not created'
Ok ($script:restarts -eq 1 -and -not (Test-Path $NicPending)) 'one adapter restart, nothing left pending'
# connection dies after the change -> everything back
$script:n = 0; $dies = { $script:n++; $script:n -ne 2 }
$r = Invoke-NicChange $key 'TEST' @{ '*InterruptModeration' = '1'; '*EEE' = '1' } $restart $dies 'bad change'
Ok ($r.RolledBack -and $r.Recovered -and (Get-NicValue $key '*InterruptModeration') -eq '0' -and $null -eq (Get-NicValue $key '*EEE')) 'dead connection: old value back, added value removed, connected again'
# offline before -> offline after is not blamed on the change
$r = Invoke-NicChange $key 'TEST' @{ '*FlowControl' = '0' } $restart { $false } 'offline'
Ok (-not $r.RolledBack -and (Get-NicValue $key '*FlowControl') -eq '0') 'already offline before: the change is kept'
$r = Invoke-NicChange $key 'TEST' @{ '*FlowControl' = '3' } { throw 'device error' } $up 'restart fails' -ErrorAction SilentlyContinue
Ok $r.RolledBack 'restart error: rolled back'
Ok ((Get-NicValue $key '*FlowControl') -eq '0') 'restart error: old value back'
# process killed in the middle: the pending file is enough to recover
$snap = Save-NicSnapshot $key 'TEST' 'crash'; Set-NicPending $snap '' @('*EEE') 3; Set-ItemProperty -LiteralPath $key -Name '*ReceiveBuffers' -Value '32'; New-ItemProperty -LiteralPath $key -Name '*EEE' -Value '1' | Out-Null
& (Join-Path $PSScriptRoot '..\PUPPYTOOL\CuteOS-Network.ps1') -Recover
Ok ((Get-NicValue $key '*ReceiveBuffers') -eq '1024' -and $null -eq (Get-NicValue $key '*EEE') -and -not (Test-Path $NicPending)) 'interrupted change: -Recover puts the snapshot back'
# the driver changed in between: a snapshot from another version is not applied
Set-ItemProperty -LiteralPath $key -Name 'DriverVersion' -Value '9.9'; $threw = $false; try { [void](Restore-NicSnapshot $snap) } catch { $threw = $true }; Ok $threw 'snapshot of another driver version is refused'
for ($i = 0; $i -lt 12; $i++) { [void](Save-NicSnapshot $key 'TEST' "s$i") }; Ok (@(Get-ChildItem $NicSnapDir).Count -eq 10) 'only the 10 newest snapshots stay'

$c = Compare-Paired @(1.0, 1.1, 0.9, 1.0, 1.05, 0.95) @(0.8, 0.9, 0.7, 0.8, 0.84, 0.76); Ok ($c.Hi -lt 0) ('a real difference is found ({0:0.000} .. {1:0.000})' -f $c.Lo, $c.Hi)
$c = Compare-Paired @(1.0, 1.3, 0.8, 1.1, 0.9, 1.2) @(0.95, 1.35, 0.7, 1.2, 0.85, 1.1); Ok ($c.Lo -lt 0 -and $c.Hi -gt 0) 'noise is called noise'
Add-Type -Path (Join-Path $PSScriptRoot '..\PUPPYTOOL\PUPPYTOOL-NetProbe.cs')
# a process of its own: a PowerShell job cannot be stopped while it waits inside .NET
$np = (Resolve-Path (Join-Path $PSScriptRoot '..\PUPPYTOOL\PUPPYTOOL-NetProbe.cs')).Path; $echoFile = Join-Path $env:PUPPYOS_TEST_ROOT 'echo.ps1'
Set-Content $echoFile ("Add-Type -Path '$np'; `$e = New-Object Threading.ManualResetEvent `$false; [NetProbe]::Echo([NetProbe]::Port, `$e)")
$job = Start-Process powershell.exe -ArgumentList ('-NoProfile -ExecutionPolicy Bypass -File "{0}"' -f $echoFile) -PassThru -WindowStyle Hidden
Start-Sleep 6; $u = [NetProbe]::Run('127.0.0.1', [NetProbe]::Port, 1000, 250); Stop-Process -Id $job.Id -Force
Ok ($u.Error -eq '' -and $u.Sent -eq 1000 -and $u.Lost -le 5 -and $u.MedianMs -lt 5) ('UDP echo test: {0} sent, {1} lost, median {2:0.000} ms, p99 {3:0.000} ms, jitter {4:0.000} ms' -f $u.Sent, $u.Lost, $u.MedianMs, $u.P99Ms, $u.JitterMs)
Ok ([NetProbe]::Run('8.8.8.8', 47811, 10, 100).Error -ne '') 'UDP test refuses addresses outside the home network'
$gone = [NetProbe]::Run('127.0.0.1', 47999, 20, 100); Ok ($gone.Error -ne '') 'no echo side: says so instead of inventing numbers'
Remove-Item $key -Recurse -Force; Remove-Item $env:PUPPYOS_TEST_ROOT -Recurse -Force -ErrorAction SilentlyContinue; $env:PUPPYOS_TEST_ROOT = $null
if ($fail) { Write-Host "$fail network check(s) failed"; exit 1 }; Write-Host 'network adapter checks OK'
