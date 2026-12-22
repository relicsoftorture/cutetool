# CI only: what CuteTool costs while nothing happens - the released version against this branch, both built from source with Windows' own compiler.
param([string]$Old, [string]$New, [int]$Seconds = 60)
$ErrorActionPreference = 'Stop'
$csc = Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'; $wpf = Join-Path (Split-Path $csc) 'WPF'
Add-Type -Name N -Namespace C -MemberDefinition '[DllImport("user32.dll")] public static extern int GetGuiResources(IntPtr p, int k);'
function Measure-Tool($name, $dir) {
  $exe = Join-Path $env:TEMP "cost-$name.exe"
  & $csc /nologo /target:winexe /optimize+ /platform:x64 "/out:$exe" /define:UIA "/r:$wpf\UIAutomationClient.dll" "/r:$wpf\UIAutomationTypes.dll" "/r:$wpf\WindowsBase.dll" /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Web.Extensions.dll /r:System.Management.dll /r:System.Xml.dll /r:System.Security.dll /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll "$dir\*.cs" | Out-Host
  if ($LASTEXITCODE -ne 0) { throw "compile $name" }
  $sw = [Diagnostics.Stopwatch]::StartNew(); $p = Start-Process $exe -PassThru; [void]$p.WaitForInputIdle(30000); $start = $sw.ElapsedMilliseconds
  Start-Sleep 75; $p.Refresh(); if ($p.HasExited) { throw "$name ended (code $($p.ExitCode))" }
  function Sw { $s = 0L; Get-CimInstance Win32_PerfRawData_PerfProc_Thread -Filter "IDProcess=$($p.Id)" | ForEach-Object { $s += $_.ContextSwitchesPersec }; $s }
  $c0 = $p.TotalProcessorTime.TotalMilliseconds; $w0 = Sw; $t = [Diagnostics.Stopwatch]::StartNew(); Start-Sleep $Seconds; $p.Refresh(); $el = $t.Elapsed.TotalSeconds; $c1 = $p.TotalProcessorTime.TotalMilliseconds; $w1 = Sw
  $r = [ordered]@{ version = $name; idle_cpu_ms_per_min = [math]::Round(($c1 - $c0) * 60 / $el, 1); wakeups_per_s = [math]::Round(($w1 - $w0) / $el, 1); private_mb = [math]::Round($p.PrivateMemorySize64 / 1MB, 1); working_set_mb = [math]::Round($p.WorkingSet64 / 1MB, 1); threads = $p.Threads.Count; gdi = [C.N]::GetGuiResources($p.Handle, 0); user = [C.N]::GetGuiResources($p.Handle, 1); start_ms = $start }
  Stop-Process -Id $p.Id -Force; Start-Sleep 2; Get-Process cuteshell -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
  [pscustomobject]$r
}
$a = Measure-Tool 'released' $Old; $b = Measure-Tool 'branch' $New
$a, $b | Format-List | Out-Host
New-Item -ItemType Directory -Force shots | Out-Null; $a, $b | ConvertTo-Json | Set-Content shots\cutetool-cost.json
