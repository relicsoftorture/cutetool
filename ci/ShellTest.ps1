# CuteShell on a real Windows desktop: reliability, coverage and cost. Uses the compiled programs, never a mock-up.
#   ShellTest.ps1 -Bin <folder with the new cuteshell.exe> -Old <folder with the released one, optional> -Out <pictures and reports>
param([string]$Bin, [string]$Old = '', [string]$Out = "$PWD\shell-out")
$ErrorActionPreference = 'Continue'
$d = "$env:LOCALAPPDATA\CuteOS"; New-Item -ItemType Directory -Force $Out, $d | Out-Null
$exe = "$Bin\cuteshell.exe"; $script:fail = @()
Add-Type -AssemblyName System.Windows.Forms, System.Drawing
Add-Type -Namespace S -Name T -MemberDefinition @'
[DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindow(string c, string n);
[DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindowEx(IntPtr p, IntPtr a, string c, string n);
[DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
[DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, uint m, IntPtr w, IntPtr l);
[DllImport("user32.dll")] public static extern void keybd_event(byte vk, byte s, uint f, UIntPtr e);
[DllImport("user32.dll")] public static extern int GetGuiResources(IntPtr p, int k);
[DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
[DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
[DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint p);
[DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
[DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
[DllImport("user32.dll")] public static extern void mouse_event(uint f, int x, int y, uint d, UIntPtr e);
'@
[void][S.T]::SetProcessDPIAware()
function Check([string]$n, [bool]$ok) { "[$(if ($ok) { 'PASS' } else { 'FAIL' })] $n"; if (-not $ok) { $script:fail += $n } }
function CS([string[]]$a, [string]$prog = $exe) {
  $f = "$Out\answer-$([guid]::NewGuid().ToString('N')).txt"
  $p = Start-Process $prog -ArgumentList ($a + @('--out', $f)) -NoNewWindow -PassThru; $null = $p.Handle
  if (-not $p.WaitForExit(60000)) { $p.Kill(); 'timed out'; $script:rc = 999; return }
  $script:rc = $p.ExitCode; Get-Content $f -ErrorAction SilentlyContinue; Remove-Item $f -ErrorAction SilentlyContinue
}
function Win([string]$c) { [S.T]::FindWindow($c, [NullString]::Value) }
function StartUp { $h = Win 'CuteShellStart'; $h -ne [IntPtr]::Zero -and [S.T]::IsWindowVisible($h) }
function Wait([scriptblock]$b, [int]$ms = 5000) { $t = [Diagnostics.Stopwatch]::StartNew(); while ($t.ElapsedMilliseconds -lt $ms) { if (& $b) { return $true }; Start-Sleep -Milliseconds 40 }; return $false }
function Key([byte]$vk) { [S.T]::keybd_event($vk, 0, 0, [UIntPtr]::Zero); Start-Sleep -Milliseconds 25; [S.T]::keybd_event($vk, 0, 2, [UIntPtr]::Zero) }
function Shot([string]$n) { $b = [Windows.Forms.Screen]::PrimaryScreen.Bounds; $m = New-Object Drawing.Bitmap $b.Width, $b.Height; $g = [Drawing.Graphics]::FromImage($m); $g.CopyFromScreen($b.X, $b.Y, 0, 0, $m.Size); $g.Dispose(); $m.Save("$Out\$n.png"); $m.Dispose() }
function Agent([string]$prog = $exe) { $p = Start-Process $prog -PassThru; $null = $p.Handle; [void](Wait { (Win 'CuteShellAgent') -ne [IntPtr]::Zero } 8000); $p }
function Quit { foreach ($c in 'CuteShellAgent', 'CuteShellThemer') { $h = Win $c; if ($h -ne [IntPtr]::Zero) { [void][S.T]::PostMessage($h, 0x10, [IntPtr]::Zero, [IntPtr]::Zero) } }; Start-Sleep 1; Get-Process cuteshell -ErrorAction SilentlyContinue | Stop-Process -Force; Start-Sleep -Milliseconds 300 }
Quit

'== settings: all or nothing'
$ini = "$d\cuteshell.ini"; Remove-Item $ini -ErrorAction SilentlyContinue; [void](CS @('status'))
$t0 = [IO.File]::ReadAllText($ini)
Set-Content "$Out\sets.txt" "taskbar.opacity = 61`r`nstart.recent = 0`r`nrules.notepad = caption=#112233 corner=round"
CS @('set-file', "$Out\sets.txt"); Check 'several settings at once' ($rc -eq 0 -and (Get-Content $ini) -contains 'taskbar.opacity = 61'.Substring(8) -and (Get-Content $ini) -match '^notepad = caption=#112233')
$t1 = [IO.File]::ReadAllText($ini)
Set-Content "$Out\sets.txt" "taskbar.opacity = 20`r`ntaskbar.style = nonsense"
CS @('set-file', "$Out\sets.txt"); Check 'one wrong value: error, file unchanged' ($rc -eq 1 -and [IO.File]::ReadAllText($ini) -eq $t1)
$fs = [IO.File]::Open($ini, 'Open', 'Read', 'None'); CS @('set', 'taskbar.opacity', '33'); $r1 = $rc; $fs.Close()
Check 'settings file locked by another program: error, not success' ($r1 -eq 1 -and [IO.File]::ReadAllText($ini) -eq $t1)
$jobs = 1..6 | ForEach-Object { Start-Process $exe -ArgumentList 'set', 'taskbar.opacity', "$(40 + $_)" -PassThru -WindowStyle Hidden }; $jobs | Wait-Process -Timeout 30
Check 'six writers at once leave a whole file' (([IO.File]::ReadAllText($ini) -split "`n").Count -eq ($t1 -split "`n").Count)
# a registry value Windows refuses
function Deny([bool]$on) {   # opened with the right to change permissions only: the owner always has that, also while writing is denied
  $r = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey('Control Panel\Colors', [Microsoft.Win32.RegistryKeyPermissionCheck]::ReadWriteSubTree, [Security.AccessControl.RegistryRights]'ReadPermissions, ChangePermissions')
  $a = $r.GetAccessControl('Access'); $u = New-Object Security.AccessControl.RegistryAccessRule([Security.Principal.WindowsIdentity]::GetCurrent().Name, 'SetValue', 'Deny'); if ($on) { $a.AddAccessRule($u) } else { [void]$a.RemoveAccessRule($u) }; $r.SetAccessControl($a); $r.Close()
}
Deny $true
$x = CS @('apply'); $x | Where-Object { $_ -match 'failed' } | Select-Object -First 3; Check 'a refused registry value: exit code 2 and named' ($rc -eq 2 -and ($x -match 'failed: HKCU\\Control Panel\\Colors'))
Deny $false
CS @('apply') | Out-Null; Check 'the next apply succeeds' ($rc -eq 0)
CS @('apply') | Tee-Object -Variable y | Out-Null; Check 'applying again changes nothing' ($rc -eq 0 -and ($y -match 'nothing to change'))
[IO.File]::WriteAllText($ini, $t0)

'== agent, Windows key'
$p = Agent
Check 'Windows-key hook installed' (Wait { Select-String "$d\cuteshell.log" -Pattern 'agent: Windows-key hook on' -Quiet })
Start-Sleep 4
Key 0x5B; Check 'Windows key opens CuteShell Start' (Wait { StartUp } 2000)
Start-Sleep 3; Shot 'start-home'
Key 0x5B; Check 'and closes it' (Wait { -not (StartUp) } 2000)
$bad = 0; 1..40 | ForEach-Object { Key 0x5B; Start-Sleep -Milliseconds 30 }; Start-Sleep 1; Check '40 rapid presses: closed at the end, agent alive' (-not (StartUp) -and -not $p.HasExited)
Key 0x5B; [void](Wait { StartUp }); foreach ($c in 0x4E, 0x4F, 0x54) { Key $c; Start-Sleep -Milliseconds 60 }; Start-Sleep 2; Shot 'start-search'
Key 0x1B; Start-Sleep -Milliseconds 300; Check 'Esc clears the search first' (StartUp); Key 0x1B; Check 'then closes' (Wait { -not (StartUp) } 2000)
[S.T]::keybd_event(0x5B, 0, 0, [UIntPtr]::Zero); Key 0x52; [S.T]::keybd_event(0x5B, 0, 2, [UIntPtr]::Zero); $r = Wait { [S.T]::IsWindowVisible((Win 'CuteShellPanel')) } 2000; Start-Sleep -Milliseconds 400; Shot 'run-box'; Check 'Win+R opens the Run box, not Start' ($r -and -not (StartUp)); Key 0x1B
$ab = Start-Process $exe -ArgumentList 'about' -PassThru; Start-Sleep 2; Shot 'about-windows'; Stop-Process -Id $ab.Id -Force
Key 0x5B; [void](Wait { StartUp }); foreach ($i in 1..2) { Key 0x09; Start-Sleep -Milliseconds 80 }; Start-Sleep -Milliseconds 400; Shot 'start-keyboard'; Key 0x5B; Start-Sleep 1

'== a program with administrator rights in front'
Quit
$st = Start-Process runas.exe -ArgumentList '/trustlevel:0x20000', "`"$exe`"" -PassThru -WindowStyle Hidden; $m = Wait { (Win 'CuteShellAgent') -ne [IntPtr]::Zero } 10000
if ($m) {
  $f = New-Object Windows.Forms.Form; $f.Text = 'administrator window'; $f.TopMost = $true; $f.Show(); $f.Activate(); [Windows.Forms.Application]::DoEvents(); Start-Sleep 5; [Windows.Forms.Application]::DoEvents()
  function Front { $q = $f.PointToScreen((New-Object Drawing.Point 60, 60)); [void][S.T]::SetCursorPos($q.X, $q.Y); [S.T]::mouse_event(2, 0, 0, 0, [UIntPtr]::Zero); [S.T]::mouse_event(4, 0, 0, 0, [UIntPtr]::Zero); 1..8 | ForEach-Object { [Windows.Forms.Application]::DoEvents(); Start-Sleep -Milliseconds 60 }
    if ([S.T]::GetForegroundWindow() -ne $f.Handle) { [S.T]::keybd_event(0x12, 0, 0, [UIntPtr]::Zero); [void][S.T]::SetForegroundWindow($f.Handle); [S.T]::keybd_event(0x12, 0, 2, [UIntPtr]::Zero); 1..8 | ForEach-Object { [Windows.Forms.Application]::DoEvents(); Start-Sleep -Milliseconds 60 } }
    $fp = 0; [void][S.T]::GetWindowThreadProcessId([S.T]::GetForegroundWindow(), [ref]$fp); "foreground process: $((Get-Process -Id $fp -ErrorAction SilentlyContinue).ProcessName) ($fp), this test: $PID" }   # a click brings it to the front like a user would
  Front
  "in front: $([S.T]::GetForegroundWindow() -eq $f.Handle)"
  Key 0x5B; [Windows.Forms.Application]::DoEvents(); $alone = Wait { [Windows.Forms.Application]::DoEvents(); StartUp } 2000
  "normal-rights agent alone sees the key: $alone   (False = the leak that this version closes)"
  if ($alone) { Key 0x5B; Start-Sleep 1 } else { Key 0x1B; Start-Sleep 1 }
  $th = Start-Process $exe -ArgumentList 'themer' -PassThru; $null = $th.Handle; Start-Sleep 3
  Front; "in front: $([S.T]::GetForegroundWindow() -eq $f.Handle)"
  Key 0x5B; $both = Wait { [Windows.Forms.Application]::DoEvents(); StartUp } 3000
  Check 'with the elevated helper the key opens CuteShell Start' $both
  Key 0x5B; Start-Sleep 1; [Windows.Forms.Application]::DoEvents(); Check 'one press is counted once (helper and agent do not both act)' (-not (StartUp))
  $f.Close(); $f.Dispose()
} else { 'a normal-rights agent could not be started on this runner - test skipped' }
Quit

'== crash, Explorer restart, recovery'
$p = Agent; Start-Sleep 3
CS @('recover'); Check 'recover restarts a running agent' ($rc -eq 0 -and $p.HasExited -and (Win 'CuteShellAgent') -ne [IntPtr]::Zero)
Get-Process cuteshell | Stop-Process -Force; Start-Sleep -Milliseconds 300; CS @('recover'); Check 'recover starts a missing agent' ($rc -eq 0)
Start-Sleep 3; $ap = Get-Process cuteshell | Select-Object -First 1
$tb = Win 'Shell_TrayWnd'; $ep = [uint32]0; [void][S.T]::GetWindowThreadProcessId($tb, [ref]$ep); Stop-Process -Id $ep -Force
Check 'Explorer is back' (Wait { $n = Win 'Shell_TrayWnd'; $n -ne [IntPtr]::Zero -and $n -ne $tb } 30000)
$cov = Wait { $h = Win 'CuteShellStartButton'; $h -ne [IntPtr]::Zero -and [S.T]::IsWindowVisible($h) } 20000
Check 'after an Explorer restart: button covered, key works, same agent' ($cov -and $(Key 0x5B; Wait { StartUp } 2000) -and -not $ap.HasExited); Key 0x5B; Start-Sleep 1
[void][S.T]::PostMessage((Win 'CuteShellAgent'), 0x2B1, [IntPtr]8, [IntPtr]::Zero); [void][S.T]::PostMessage((Win 'CuteShellAgent'), 0x218, [IntPtr]0x12, [IntPtr]::Zero); [void][S.T]::PostMessage((Win 'CuteShellAgent'), 0x7E, [IntPtr]32, [IntPtr]::Zero); Start-Sleep 1
Key 0x5B; Check 'after unlock, resume and display-change messages the key works' (Wait { StartUp } 2000); Key 0x5B; Start-Sleep 1
CS @('diag', "$Out\diag.txt") | Select-Object -First 16; Check 'diagnostic report written' ((Get-Item "$Out\diag.txt").Length -gt 500)
Quit

'== colours: what is reached in Windows programs'
$p = Agent; Start-Sleep 2
$apps = @(@('explorer', 'explorer.exe', 'C:\Windows'), @('regedit', 'regedit.exe', '-m'), @('taskmgr', 'taskmgr.exe', ''), @('devmgmt (mmc)', 'mmc.exe', 'devmgmt.msc'), @('services (mmc)', 'mmc.exe', 'services.msc'), @('eventvwr (mmc)', 'mmc.exe', 'eventvwr.msc'), @('diskmgmt (mmc)', 'mmc.exe', 'diskmgmt.msc'), @('msinfo32', 'msinfo32.exe', ''), @('resmon', 'perfmon.exe', '/res'),
  @('control panel', 'control.exe', ''), @('notepad', 'notepad.exe', ''), @('cmd', 'conhost.exe', 'cmd.exe'), @('powershell', 'conhost.exe', 'powershell.exe'), @('winver', 'winver.exe', ''), @('dxdiag', 'dxdiag.exe', ''), @('settings', 'explorer.exe', 'ms-settings:about'), @('charmap', 'charmap.exe', ''))
$cover = @()
foreach ($a in $apps) {
  $before = @((CS @('themes')) | ForEach-Object { ($_ -split "`t")[2] })
  if ($a[2]) { Start-Process $a[1] -ArgumentList $a[2] -ErrorAction SilentlyContinue } else { Start-Process $a[1] -ErrorAction SilentlyContinue }
  Start-Sleep 4; if ($a[0] -match 'mmc|msinfo|dxdiag|resmon') { Start-Sleep 4 }
  Shot ('app-' + ($a[0] -replace '[^a-z0-9]', ''))
  $new = @(CS @('themes') | Where-Object { $q = $_ -split "`t"; $q.Count -ge 8 -and $before -notcontains $q[2] })
  if (-not $new) { $cover += "$($a[0])`tno window with a Windows title bar" }
  foreach ($n in $new) { $cover += "$($a[0])`t$n" }
  foreach ($n in $new) { $id = [int](($n -split "`t")[1]); if ($id -ne $PID -and $id -ne $p.Id) { $q = Get-Process -Id $id -ErrorAction SilentlyContinue; if ($q -and $q.ProcessName -notin 'explorer', 'ApplicationFrameHost') { Stop-Process -Id $id -Force -ErrorAction SilentlyContinue } } }
  Get-Process SystemSettings, Taskmgr, mmc, regedit, notepad, dxdiag, msinfo32, perfmon, control -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
}
$cover | Set-Content "$Out\coverage.txt"; $cover
Check 'Registry Editor: frame and controls' (($cover -match '^regedit\t.*caption=ok,border=ok,text=ok').Count -gt 0)
'-- a removed rule and an excluded program get Windows'' look back'
$f = New-Object Windows.Forms.Form; $f.Text = 'rule test'; $f.Show(); [Windows.Forms.Application]::DoEvents()
$me = (Get-Process -Id $PID).ProcessName.ToLower(); $line = { @(CS @('themes') | Where-Object { ($_ -split "`t")[0] -eq $me -and ($_ -split "`t")[2] -eq "$($f.Handle)" }) }
CS @('set', "rules.$me", 'corner=square') | Out-Null; CS @('apply') | Out-Null; Start-Sleep 2; [Windows.Forms.Application]::DoEvents(); $l = & $line; Check 'rule applied' ("$l" -match 'corner=ok')
CS @('set', "rules.$me", '""') | Out-Null; CS @('apply') | Out-Null; Start-Sleep 2; $l = & $line; Check 'rule removed: corner given back, frame stays coloured' ("$l" -match 'corner=off' -and "$l" -match 'caption=ok')
CS @('set', 'theme.skip', $me) | Out-Null; CS @('apply') | Out-Null; Start-Sleep 2; Check 'excluded program is not touched any more' (@(& $line).Count -eq 0)
$f.Close(); $f.Dispose(); CS @('set', 'theme.skip', '') | Out-Null
Quit

'== cost: this version and the released one, same PC, same steps'
function Cost([string]$prog, [string]$name) {
  Remove-Item "$d\cuteshell.ini" -ErrorAction SilentlyContinue
  $p = Agent $prog; Start-Sleep 30
  $t = [Diagnostics.Stopwatch]::StartNew(); while ($t.Elapsed.TotalSeconds -lt 150) { $c = (Get-Process -Id $p.Id).TotalProcessorTime.TotalSeconds; Start-Sleep 5; if ((Get-Process -Id $p.Id).TotalProcessorTime.TotalSeconds - $c -lt 0.05) { break } }
  $sw = { (Get-CimInstance Win32_PerfRawData_PerfProc_Thread -Filter "IDProcess=$($p.Id)" | Measure-Object ContextSwitchesPersec -Sum).Sum }
  $q = Get-Process -Id $p.Id; $c0 = $q.TotalProcessorTime.TotalMilliseconds; $s0 = & $sw; $w = [Diagnostics.Stopwatch]::StartNew(); Start-Sleep 60
  $q = Get-Process -Id $p.Id; $s1 = & $sw; $sec = $w.Elapsed.TotalSeconds
  $g = [S.T]::GetGuiResources($q.Handle, 0); $u = [S.T]::GetGuiResources($q.Handle, 1)
  $o = [ordered]@{ version = $name; idle_cpu_ms_per_min = [math]::Round(($q.TotalProcessorTime.TotalMilliseconds - $c0) * 60 / $sec, 1); wakeups_per_s = [math]::Round(($s1 - $s0) / $sec, 2); private_mb = [math]::Round($q.PrivateMemorySize64 / 1MB, 1); working_set_mb = [math]::Round($q.WorkingSet64 / 1MB, 1); gdi = $g; user = $u; threads = $q.Threads.Count }
  $h = Win 'CuteShellAgent'; $lat = @()
  1..15 | ForEach-Object { $t = [Diagnostics.Stopwatch]::StartNew(); [void][S.T]::PostMessage($h, 0x8002, [IntPtr]::Zero, [IntPtr]::Zero); while (-not (StartUp) -and $t.ElapsedMilliseconds -lt 3000) { [Threading.Thread]::SpinWait(200) }; $lat += $t.Elapsed.TotalMilliseconds; Start-Sleep -Milliseconds 350; [void][S.T]::PostMessage($h, 0x8002, [IntPtr]::Zero, [IntPtr]::Zero); Start-Sleep -Milliseconds 350 }
  $o.wakeups_by_thread = @(Get-CimInstance Win32_PerfRawData_PerfProc_Thread -Filter "IDProcess=$($p.Id)" | ForEach-Object { "$($_.IDThread):$($_.ContextSwitchesPersec)" }) -join ' '
  $lat = $lat | Sort-Object; $o.start_open_ms_median = [math]::Round($lat[7], 1); $o.start_open_ms_worst = [math]::Round($lat[-1], 1)
  1..150 | ForEach-Object { [void][S.T]::PostMessage($h, 0x8002, [IntPtr]::Zero, [IntPtr]::Zero); Start-Sleep -Milliseconds 40 }; Start-Sleep 3
  $q = Get-Process -Id $p.Id; $o.gdi_after_150_toggles = [S.T]::GetGuiResources($q.Handle, 0); $o.private_mb_after = [math]::Round($q.PrivateMemorySize64 / 1MB, 1)
  Quit; [pscustomobject]$o
}
$rows = @(); if ($Old -and (Test-Path "$Old\cuteshell.exe")) { $rows += Cost "$Old\cuteshell.exe" 'released 3.48.0' }
$rows += Cost $exe 'this branch'
$rows | Format-List | Out-String | Write-Host; $rows | ConvertTo-Json | Set-Content "$Out\cost.json"
$n = $rows[-1]; Check 'no handle leak over 150 openings' ($n.gdi_after_150_toggles -le $n.gdi + 12)
Select-String "$d\cuteshell.log" -Pattern 'file index' | Select-Object -Last 2 | ForEach-Object { $_.Line }

'== pictures of every page at every scale (drawn by the same code)'
foreach ($s in @(100, 1920, 1032), @(100, 1366, 720), @(125, 1920, 1020), @(150, 2560, 1380), @(175, 2560, 1380), @(200, 3840, 2080), @(200, 1366, 688)) { CS @('snapshot-start', "$Out\s$($s[0])-$($s[1]).bmp", "$($s[0])", "$($s[1])", "$($s[2])") }
CS @('snapshot-panels', "$Out\panels.bmp")
Get-ChildItem "$Out\*.bmp" | ForEach-Object { $i = [Drawing.Image]::FromFile($_.FullName); $i.Save(($_.FullName -replace 'bmp$', 'png')); $i.Dispose(); Remove-Item $_.FullName }
Copy-Item "$d\cuteshell.log" $Out -ErrorAction SilentlyContinue
CS @('restore') | Out-Null
if ($script:fail.Count) { "FAILED: $($script:fail -join '; ')"; exit 1 } else { 'CuteShell: every check passed' }
