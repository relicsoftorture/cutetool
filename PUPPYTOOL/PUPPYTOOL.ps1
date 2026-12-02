<#
    PUPPYTOOL.ps1 - PUPPYOS tray tool
    Tray icon (right-click):
      Power plan  - Auto (Low Latency while a game runs, Desktop otherwise) / always Low Latency /
                    always Desktop. Games: C:\ProgramData\PUPPYOS\puppytool.json ("games", process
                    names without .exe). Switch back to Desktop 30 s after the last game closes.
      Repair PUPPYOS, Backup / Restore settings, Tools (Check, Raw Accel curves, Flush DNS, clean
      temp files, restart media bar, Manual folder).
    Icon colour: pink = Low Latency active, blue = Desktop active.
    Started at logon by the scheduled task "PUPPYTOOL". Log: C:\ProgramData\PUPPYOS\puppytool.log
#>
$ErrorActionPreference = 'SilentlyContinue'
. (Join-Path $PSScriptRoot 'PUPPYTOOL-Common.ps1')
$created = $false
$mutex = New-Object System.Threading.Mutex($true, 'Global\PUPPYTOOL', [ref]$created)
if (-not $created) { exit }

Add-Type -AssemblyName System.Windows.Forms, System.Drawing
Add-Type @'
using System; using System.Runtime.InteropServices;
public static class PTPower {
    [DllImport("powrprof.dll")] static extern uint PowerGetActiveScheme(IntPtr root, out IntPtr guid);
    [DllImport("powrprof.dll")] static extern uint PowerSetActiveScheme(IntPtr root, ref Guid guid);
    [DllImport("kernel32.dll")] static extern IntPtr LocalFree(IntPtr p);
    public static string Get() { IntPtr p; if (PowerGetActiveScheme(IntPtr.Zero, out p) != 0) return "";
        Guid g = (Guid)Marshal.PtrToStructure(p, typeof(Guid)); LocalFree(p); return g.ToString(); }
    public static bool Set(string s) { Guid g = new Guid(s); return PowerSetActiveScheme(IntPtr.Zero, ref g) == 0; }
}
'@

$cfg = PT-ReadConfig
$hasDesk = PT-EnsureDesktopPlan
PT-Log 'puppytool.log' ("PUPPYTOOL started (user {0}, mode {1}, desktop plan {2})" -f $env:USERNAME, $cfg.mode, $hasDesk)

function New-PTIcon([string]$hex) {
    $bmp = New-Object System.Drawing.Bitmap 32, 32
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'; $g.TextRenderingHint = 'AntiAliasGridFit'
    $c = [System.Drawing.ColorTranslator]::FromHtml($hex)
    $g.FillEllipse((New-Object System.Drawing.SolidBrush $c), 1, 1, 30, 30)
    $f = New-Object System.Drawing.Font('Segoe UI', 15, [System.Drawing.FontStyle]::Bold, [System.Drawing.GraphicsUnit]::Pixel)
    $sf = New-Object System.Drawing.StringFormat; $sf.Alignment = 'Center'; $sf.LineAlignment = 'Center'
    $g.DrawString('P', $f, [System.Drawing.Brushes]::White, (New-Object System.Drawing.RectangleF(0, 1, 32, 32)), $sf)
    $g.Dispose()
    return [System.Drawing.Icon]::FromHandle($bmp.GetHicon())
}
$icoLow = New-PTIcon '#FF5AA0'; $icoDesk = New-PTIcon '#5B8DEF'

$tray = New-Object System.Windows.Forms.NotifyIcon
$tray.Icon = $icoLow; $tray.Visible = $true; $tray.Text = 'PUPPYTOOL'
$menu = New-Object System.Windows.Forms.ContextMenuStrip
function Add-Item($parent, [string]$text, [scriptblock]$action) {
    $i = New-Object System.Windows.Forms.ToolStripMenuItem $text
    if ($action) { $i.add_Click($action) }
    [void]$parent.Items.Add($i); return $i
}
function Add-Sub($parentItem, [string]$text, [scriptblock]$action) {
    $i = New-Object System.Windows.Forms.ToolStripMenuItem $text
    if ($action) { $i.add_Click($action) }
    [void]$parentItem.DropDownItems.Add($i); return $i
}
function Run-PS([string]$script, [string]$arguments = '', [switch]$Visible) {
    $style = if ($Visible) { 'Normal' } else { 'Hidden' }
    Start-Process powershell.exe -ArgumentList ('-NoProfile -ExecutionPolicy Bypass -File "{0}" {1}' -f $script, $arguments) -WindowStyle $style
}

$status = Add-Item $menu 'PUPPYTOOL' $null; $status.Enabled = $false
[void]$menu.Items.Add((New-Object System.Windows.Forms.ToolStripSeparator))
$pp = Add-Item $menu 'Power plan' $null
$mAuto = Add-Sub $pp 'Auto - Low Latency only while a game runs' { Set-Mode 'Auto' }
$mLow  = Add-Sub $pp 'Always PUPPYOS Low Latency' { Set-Mode 'LowLatency' }
$mDesk = Add-Sub $pp 'Always PUPPYOS Desktop (quiet, turbo off)' { Set-Mode 'Desktop' }
[void]$pp.DropDownItems.Add((New-Object System.Windows.Forms.ToolStripSeparator))
Add-Sub $pp 'Edit game list...' { Start-Process notepad.exe ('"' + $PT.Config + '"') } | Out-Null
if (-not $hasDesk) { $mAuto.Enabled = $false; $mDesk.Enabled = $false }

Add-Item $menu 'Repair PUPPYOS' {
    $tray.ShowBalloonTip(3000, 'PUPPYTOOL', 'Repairing PUPPYOS... the check report opens when done.', 'Info')
    Run-PS (Join-Path $PSScriptRoot 'PUPPYTOOL-Repair.ps1')
} | Out-Null
$bk = Add-Item $menu 'Backup' $null
Add-Sub $bk 'Back up settings now' { Run-PS (Join-Path $PSScriptRoot 'PUPPYTOOL-Backup.ps1') '-Backup' -Visible } | Out-Null
Add-Sub $bk 'Restore Raw Accel + Afterburner from last backup' { Run-PS (Join-Path $PSScriptRoot 'PUPPYTOOL-Backup.ps1') '-Restore' -Visible } | Out-Null
Add-Sub $bk 'Open backup folder' { $d = Join-Path ([Environment]::GetFolderPath('MyDocuments')) 'PUPPYOS Backup'; New-Item -ItemType Directory $d -Force | Out-Null; Start-Process explorer.exe ('"' + $d + '"') } | Out-Null
Add-Item $menu 'Clean now (temp + caches)' {
    $tray.ShowBalloonTip(2500, 'PUPPYTOOL', 'Cleaning in the background...', 'Info')
    Run-PS (Join-Path $PSScriptRoot 'PUPPYTOOL-Clean.ps1') '-Now'
} | Out-Null
$tl = Add-Item $menu 'Tools' $null
Add-Sub $tl 'Check PUPPYOS' { Run-PS (Join-Path $PT.Root 'Check-PUPPYOS.ps1') } | Out-Null
Add-Sub $tl 'Raw Accel curves (switch)' {
    $u = Join-Path $env:PUBLIC 'Desktop\PUPPYOS Manual\RawAccel\Alternatives\Use-Curve.ps1'
    if (Test-Path $u) { Run-PS $u -Visible } else { $tray.ShowBalloonTip(3000, 'PUPPYTOOL', 'Use-Curve.ps1 not found in PUPPYOS Manual\RawAccel\Alternatives', 'Warning') }
} | Out-Null
Add-Sub $tl 'Flush DNS' { & ipconfig.exe /flushdns | Out-Null; $tray.ShowBalloonTip(2000, 'PUPPYTOOL', 'DNS cache flushed.', 'Info') } | Out-Null
Add-Sub $tl 'Clean temp files' {
    $n = 0
    foreach ($d in $env:TEMP, (Join-Path $env:SystemRoot 'Temp')) {
        Get-ChildItem -LiteralPath $d -Force -ErrorAction SilentlyContinue | ForEach-Object {
            try { Remove-Item -LiteralPath $_.FullName -Recurse -Force -ErrorAction Stop; $n++ } catch { } }
    }
    $tray.ShowBalloonTip(2500, 'PUPPYTOOL', ("Removed {0} temp items (files in use were skipped)." -f $n), 'Info')
} | Out-Null
Add-Sub $tl 'Restart media bar' {
    Get-CimInstance Win32_Process -Filter "Name='powershell.exe'" | Where-Object { $_.CommandLine -like '*PUPPYOS-MediaBar.ps1*' } | ForEach-Object { Stop-Process -Id $_.ProcessId -Force }
    Start-Sleep -Milliseconds 500
    Start-Process wscript.exe ('"' + (Join-Path $PT.Root 'PUPPYOS-MediaBar.vbs') + '"')
} | Out-Null
Add-Sub $tl 'Open PUPPYOS Manual' { Start-Process explorer.exe ('"' + (Join-Path $env:PUBLIC 'Desktop\PUPPYOS Manual') + '"') } | Out-Null
[void]$menu.Items.Add((New-Object System.Windows.Forms.ToolStripSeparator))
Add-Item $menu 'Exit PUPPYTOOL' { $script:quit = $true; $tray.Visible = $false; [System.Windows.Forms.Application]::Exit() } | Out-Null
$tray.ContextMenuStrip = $menu

$script:lastGameSeen = [datetime]::MinValue
$script:game = ''
function Set-Mode([string]$m) {
    $script:cfg.mode = $m; PT-WriteConfig $script:cfg
    PT-Log 'puppytool.log' "mode -> $m"
    Tick
}
$script:cfgStamp = $null
function Tick {
    # pick up edits to puppytool.json (game list) without restarting
    $st = (Get-Item -LiteralPath $PT.Config -ErrorAction SilentlyContinue).LastWriteTimeUtc
    if ($st -and $st -ne $script:cfgStamp) { $script:cfgStamp = $st; $script:cfg = PT-ReadConfig }
    $running = ''
    foreach ($n in @($script:cfg.games)) {
        if ($n -and [System.Diagnostics.Process]::GetProcessesByName([string]$n).Length -gt 0) { $running = [string]$n; break }
    }
    if ($running) { $script:lastGameSeen = Get-Date; $script:game = $running }
    $want = $PT.LowGuid
    switch ($script:cfg.mode) {
        'Desktop' { $want = $PT.DeskGuid }
        'Auto' {
            if (-not $running -and ((Get-Date) - $script:lastGameSeen).TotalSeconds -gt [int]$script:cfg.switchBackSeconds) { $want = $PT.DeskGuid }
        }
    }
    if (-not $hasDesk) { $want = $PT.LowGuid }
    $cur = [PTPower]::Get()
    if ($cur -ne $want) {
        if ([PTPower]::Set($want)) { PT-Log 'puppytool.log' ("plan -> {0} ({1})" -f $(if ($want -eq $PT.LowGuid) { 'Low Latency' } else { 'Desktop' }), $(if ($running) { "game: $running" } else { "mode $($script:cfg.mode)" })) }
        $cur = [PTPower]::Get()
    }
    $isLow = ($cur -eq $PT.LowGuid)
    $tray.Icon = $(if ($isLow) { $icoLow } else { $icoDesk })
    $planName = $(if ($isLow) { 'Low Latency' } elseif ($cur -eq $PT.DeskGuid) { 'Desktop' } else { 'other plan' })
    $why = $(if ($running) { " - $running" } else { '' })
    $status.Text = "PUPPYTOOL - $planName$why"
    $t = "PUPPYTOOL: $planName$why"; if ($t.Length -gt 63) { $t = $t.Substring(0, 63) }
    $tray.Text = $t
    $mAuto.Checked = ($script:cfg.mode -eq 'Auto'); $mLow.Checked = ($script:cfg.mode -eq 'LowLatency'); $mDesk.Checked = ($script:cfg.mode -eq 'Desktop')
}
$timer = New-Object System.Windows.Forms.Timer
$timer.Interval = 2000
$timer.add_Tick({ Tick })
$timer.Start()
Tick
[System.Windows.Forms.Application]::Run()
$timer.Stop(); $tray.Dispose(); $mutex.ReleaseMutex()
