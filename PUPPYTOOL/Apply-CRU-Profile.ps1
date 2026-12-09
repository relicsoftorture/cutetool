<#
    Apply-CRU-Profile.ps1 - PUPPYOS
    Puts the PUPPYOS XG270 "fastscan" CRU profile on your monitor - the same thing CRU's Import does:
    the 256-byte EDID (base block + DisplayID 2.0 extension) goes into the monitor's EDID_OVERRIDE
    registry key (only for XG270 connections that are plugged in right now), then CRU's restart64.exe
    restarts the graphics driver so it takes effect without a reboot.

      (no switch)  apply + "Keep this display mode?" window - reverts by itself after 20 seconds
                   unless you click Keep (so a black / out-of-range screen fixes itself)
      -Install     apply during the PUPPYOS install; the keep/revert window appears at the first
                   sign-in instead
      -Confirm     only show the keep/revert window (used at that first sign-in)
      -Undo        remove the override (back to the monitor's own EDID)
      -Profile standard   use the standard profile instead of fastscan

    Backup of any earlier override: C:\ProgramData\PUPPYOS\cru-backup-*.reg   Log: cru.log
    Black screen and no way back? Plug the monitor into another port (that connection has no
    override), or boot Safe Mode, and run: PUPPYOS Manual\CRU\Undo-CRU-Profile.bat
#>
param([switch]$Install, [switch]$Confirm, [switch]$Undo, [ValidateSet('fastscan', 'standard')][string]$Profile = 'fastscan')
$ErrorActionPreference = 'Continue'
$Root = Join-Path $env:ProgramData 'PUPPYOS'
function L($m) { $l = '{0}  {1}' -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'), $m; Write-Host $l; Add-Content -LiteralPath (Join-Path $Root 'cru.log') -Value $l -ErrorAction SilentlyContinue }
$MonId = 'VSCF638'   # ViewSonic XG270 (manufacturer VSC, product F638 - from the EDID in the profile)

function Find-Bin {
    foreach ($d in (Join-Path $env:PUBLIC 'Desktop\CuteOS Manual\CRU'), (Join-Path $env:PUBLIC 'Desktop\PUPPYOS Manual\CRU'), (Join-Path $Root 'CRU')) {
        $f = Join-Path $d "XG270-PUPPYOS-240-$Profile.bin"; if (Test-Path $f) { return $f }
    }
    return $null
}
function Monitors { @(Get-PnpDevice -Class Monitor -PresentOnly -ErrorAction SilentlyContinue | Where-Object { $_.InstanceId -like "DISPLAY\$MonId\*" }) }
function Restart-Driver {
    $r = Get-ChildItem (Join-Path $Root 'Tools\cru') -Recurse -Filter 'restart64.exe' -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($r) { Start-Process $r.FullName -Wait; L 'graphics driver restarted (restart64)'; return $true }
    L 'restart64.exe not found (CRU not downloaded yet) - takes effect after a reboot'; return $false
}
function Remove-Override {
    foreach ($m in Monitors) {
        $k = "HKLM:\SYSTEM\CurrentControlSet\Enum\$($m.InstanceId)\Device Parameters\EDID_OVERRIDE"
        if (Test-Path $k) { Remove-Item $k -Recurse -Force; L "override removed: $($m.InstanceId)" }
    }
}
function Write-Override([byte[]]$edid) {
    $n = 0
    foreach ($m in Monitors) {
        $dp = "HKLM:\SYSTEM\CurrentControlSet\Enum\$($m.InstanceId)\Device Parameters"
        $k = "$dp\EDID_OVERRIDE"
        if (Test-Path $k) {
            $bak = Join-Path $Root ('cru-backup-{0}-{1}.reg' -f ($m.InstanceId -replace '[\\&]', '_'), (Get-Date -Format 'yyyyMMdd-HHmmss'))
            & reg.exe export ("HKLM\SYSTEM\CurrentControlSet\Enum\$($m.InstanceId)\Device Parameters\EDID_OVERRIDE") $bak /y | Out-Null
            Remove-Item $k -Recurse -Force
        }
        New-Item -Path $k -Force | Out-Null
        for ($b = 0; $b -lt $edid.Length / 128; $b++) {
            [byte[]]$blk = $edid[($b * 128)..($b * 128 + 127)]
            New-ItemProperty -Path $k -Name "$b" -PropertyType Binary -Value $blk -Force | Out-Null
        }
        $n++; L "override written ($($edid.Length / 128) blocks): $($m.InstanceId)"
    }
    return $n
}
function Show-KeepDialog {
    Add-Type -AssemblyName System.Windows.Forms, System.Drawing
    $f = New-Object System.Windows.Forms.Form
    $f.Text = 'CuteOS display'; $f.FormBorderStyle = 'FixedDialog'; $f.StartPosition = 'CenterScreen'; $f.TopMost = $true
    $f.ClientSize = New-Object System.Drawing.Size(380, 150); $f.BackColor = [System.Drawing.Color]::FromArgb(18, 10, 31); $f.ForeColor = [System.Drawing.Color]::White
    $f.MaximizeBox = $false; $f.MinimizeBox = $false
    $l = New-Object System.Windows.Forms.Label; $l.Location = New-Object System.Drawing.Point(16, 14); $l.Size = New-Object System.Drawing.Size(350, 60)
    $l.Font = New-Object System.Drawing.Font('Segoe UI', 10); $f.Controls.Add($l)
    $k = New-Object System.Windows.Forms.Button; $k.Text = 'Keep'; $k.Location = New-Object System.Drawing.Point(176, 98); $k.Size = New-Object System.Drawing.Size(90, 32)
    $r = New-Object System.Windows.Forms.Button; $r.Text = 'Revert'; $r.Location = New-Object System.Drawing.Point(274, 98); $r.Size = New-Object System.Drawing.Size(90, 32)
    foreach ($b in $k, $r) { $b.FlatStyle = 'Flat'; $b.BackColor = [System.Drawing.Color]::FromArgb(46, 26, 76); $b.ForeColor = [System.Drawing.Color]::White; $f.Controls.Add($b) }
    $script:keep = $false; $script:left = 20
    $k.Add_Click({ $script:keep = $true; $f.Close() }); $r.Add_Click({ $f.Close() })
    $t = New-Object System.Windows.Forms.Timer; $t.Interval = 1000
    $upd = { $l.Text = "CuteOS applied the CRU $Profile profile (240 Hz).`r`nKeep this display mode? Reverting in $($script:left) s." }
    & $upd
    $t.Add_Tick({ $script:left--; & $upd; if ($script:left -le 0) { $f.Close() } }); $t.Start()
    [void]$f.ShowDialog(); $t.Stop()
    return $script:keep
}

if ($Undo) { Remove-Override; [void](Restart-Driver); exit 0 }
if ($Confirm) {
    if (Show-KeepDialog) { L 'kept by the user' } else { L 'not confirmed - reverting'; Remove-Override; if (-not (Restart-Driver)) { Restart-Computer -Force } }
    exit 0
}
$bin = Find-Bin
if (-not $bin) { L "XG270-PUPPYOS-240-$Profile.bin not found"; exit 1 }
[byte[]]$edid = [System.IO.File]::ReadAllBytes($bin)
if ($edid.Length -lt 128 -or $edid.Length % 128 -ne 0 -or $edid[0] -ne 0 -or $edid[1] -ne 0xFF) { L 'profile file is not a valid EDID - nothing changed'; exit 1 }
if (-not (Monitors).Count) { L "no ViewSonic XG270 ($MonId) connected - nothing changed"; exit 0 }
# already applied with exactly this EDID?
$same = $true
foreach ($m in Monitors) {
    $k = "HKLM:\SYSTEM\CurrentControlSet\Enum\$($m.InstanceId)\Device Parameters\EDID_OVERRIDE"
    $cur = $null; try { $cur = (Get-ItemProperty -Path $k -ErrorAction Stop) } catch { }
    for ($b = 0; $b -lt $edid.Length / 128; $b++) {
        $v = if ($cur) { $cur."$b" } else { $null }
        if (-not $v -or (Compare-Object $v ([byte[]]$edid[($b * 128)..($b * 128 + 127)]) -SyncWindow 0)) { $same = $false }
    }
}
if ($same) { L "CRU $Profile profile already active - nothing to do"; exit 0 }
$n = Write-Override $edid
if ($n -eq 0) { exit 0 }
if ($Install) {
    New-ItemProperty -Path 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\RunOnce' -Name 'PUPPYOS CRU confirm' -PropertyType String -Force `
        -Value ('powershell.exe -NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File "{0}" -Confirm' -f (Join-Path $Root 'PUPPYTOOL\Apply-CRU-Profile.ps1')) | Out-Null
    L 'applied at install - confirmation window at the first sign-in'
    exit 0
}
[void](Restart-Driver)
Start-Sleep -Seconds 2
if (Show-KeepDialog) { L 'kept by the user' } else { L 'not confirmed - reverting'; Remove-Override; [void](Restart-Driver) }
