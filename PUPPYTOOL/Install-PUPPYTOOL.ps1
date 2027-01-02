<#
    Install-PUPPYTOOL.ps1 - PUPPYOS
    Copies PUPPYTOOL to C:\ProgramData\PUPPYOS\PUPPYTOOL, creates the YURI power plan,
    writes default settings (Auto mode, Fortnite / Valorant / Minecraft), the logon task "PUPPYTOOL"
    and a Start menu shortcut, blocks the automatic feature upgrade, and starts it when run by a
    signed-in user. Log: C:\ProgramData\PUPPYOS\puppytool.log
    -FromUpdate  run by PUPPYTOOL's GitHub updater (from the unpacked release): the current version is
                 kept in C:\ProgramData\PUPPYOS\PUPPYTOOL.prev first (tray > Roll back PUPPYTOOL)
    -Rollback    run from PUPPYTOOL.prev: puts that version back
    Also installs the extras that ride along in the puppytool release (Check PUPPYOS, media bar,
    CRU profiles) so an update covers what the old Apply-x.bat files did.
#>
param([switch]$FromUpdate, [switch]$Rollback, [switch]$AutoWinRust)
$ErrorActionPreference = 'Continue'
. (Join-Path $PSScriptRoot 'PUPPYTOOL-Common.ps1')
# Apply-PUPPYTOOL.bat uses -FromUpdate even for the first installation.
function Test-CuteFirstInstall([string]$Path,[bool]$RollingBack) {
    if ($RollingBack) { return $false }
    foreach ($item in 'PUPPYTOOL.exe','PUPPYTOOL.cs','PUPPYTOOL.ps1','version.txt') {
        if (Test-Path -LiteralPath (Join-Path $Path $item) -ErrorAction Stop) { return $false }
    }
    return $true
}
$firstInstall = Test-CuteFirstInstall $PT.Dir ([bool]$Rollback)
New-Item -ItemType Directory -Path $PT.Dir -Force | Out-Null
function L($m) { PT-Log 'puppytool.log' $m }

# Keep the user's existing 7-Zip Explorer commands and add the missing "Add to archive..." item.
# 7-Zip stores this command mask per-user; bit 0x100 is "Add to archive...".
# Only OR the bit into an existing custom mask so all other choices remain unchanged.
try {
    $sevenZipOptions = 'HKCU:\Software\7-Zip\Options'
    if (Test-Path $sevenZipOptions) {
        $sevenZipSettings = Get-ItemProperty -Path $sevenZipOptions -ErrorAction Stop
        if ($null -ne $sevenZipSettings.ContextMenu) {
            $oldMask = [int]$sevenZipSettings.ContextMenu
            $newMask = $oldMask -bor 0x100
            if ($newMask -ne $oldMask) {
                Set-ItemProperty -Path $sevenZipOptions -Name ContextMenu -Value $newMask -ErrorAction Stop
                L ('7-Zip context menu: enabled Add to archive (0x{0:X} -> 0x{1:X}); existing items preserved' -f $oldMask, $newMask)
            } else {
                L ('7-Zip context menu: Add to archive already enabled (mask 0x{0:X})' -f $oldMask)
            }
        } else {
            L '7-Zip context menu: no custom command mask; left default 7-Zip menu unchanged'
        }
    } else {
        L '7-Zip context menu: options key not present; skipped'
    }
} catch { L ('7-Zip context menu configuration failed: ' + $_.Exception.Message) }
L ('===== Install-PUPPYTOOL {0}{1}{2} =====' -f $(try { (Get-Content (Join-Path $PSScriptRoot 'version.txt') -ErrorAction Stop).Trim() } catch { '?' }), $(if ($FromUpdate) { ' (GitHub update)' }), $(if ($Rollback) { ' (rollback)' }))
# stop a running PUPPYTOOL (native or script) so the new version starts. 3.24.2: matches only
# ...\PUPPYTOOL.ps1 and never this script - "Install-PUPPYTOOL.ps1" used to match and kill itself
try { PT-PausePuppytoolTask } catch { L ("Could not pause scheduled recovery: " + $_.Exception.Message); throw }
Get-Process PUPPYTOOL -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
Get-Process cuteshell -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue   # CuteShell agent (CuteTool restarts it)
Get-Process cutedock -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue   # retire the removed Cute Dock process
Remove-Item -LiteralPath (Join-Path $PT.Dir 'cutedock.exe') -Force -ErrorAction SilentlyContinue
Remove-Item -LiteralPath (Join-Path $env:LOCALAPPDATA 'CuteOS\dock.txt') -Force -ErrorAction SilentlyContinue
Get-CimInstance Win32_Process -Filter "Name='powershell.exe'" -ErrorAction SilentlyContinue | Where-Object { $_.ProcessId -ne $PID -and $_.CommandLine -match '[\\/]PUPPYTOOL\.ps1' } | ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
Start-Sleep -Milliseconds 600
# keep the running version for rollback (not when this IS the rollback)
if ($FromUpdate -and -not $Rollback -and (Test-Path (Join-Path $PT.Dir 'PUPPYTOOL.cs'))) {
    $prev = Join-Path $PT.Root 'PUPPYTOOL.prev'
    $nextPrev = Join-Path $PT.Root ('PUPPYTOOL.prev.new-' + [guid]::NewGuid().ToString('N'))
    try {
        Copy-Item -LiteralPath $PT.Dir -Destination $nextPrev -Recurse -Force -ErrorAction Stop
        if (!(Test-Path -LiteralPath (Join-Path $nextPrev 'Install-PUPPYTOOL.ps1'))) { throw 'Backup is missing the previous installer.' }
        if (Test-Path -LiteralPath $prev) { Remove-Item -LiteralPath $prev -Recurse -Force -ErrorAction Stop }
        Move-Item -LiteralPath $nextPrev -Destination $prev -ErrorAction Stop
        # Keep the old CuteShell binaries as well as native sources for a real rollback.
        L ('previous version kept in {0}' -f $prev)
    } catch {
        $reason = 'Update cancelled: could not back up the running version: ' + $_.Exception.Message
        L $reason
        Set-Content -LiteralPath (Join-Path $PT.Root 'update-result.txt') -Value $reason -ErrorAction SilentlyContinue
        Remove-Item -LiteralPath $nextPrev -Recurse -Force -ErrorAction SilentlyContinue
        PT-ResumePuppytoolTask
        exit 1
    }
}
foreach ($f in 'PUPPYOS-Base.nip', 'PUPPYTOOL-NvidiaProfile.ps1', 'CuteOS-v2-3060Ti.nip', 'NVIDIA-v2.txt', 'PUPPYTOOL-Files.ps1', 'PUPPYTOOL-WinRust.ps1', 'PUPPYTOOL-Dependencies.ps1', 'CuteOS-WinRustTheme.ps1', 'Check-Start.cmd', 'Restore-Explorer.cmd', 'TransferLikes.py', 'Kovaaks.py', 'manifest.json', 'optimizations.json', 'Orbit.json', 'LAN-Clarity.txt', 'LAN-Air.txt', 'LAN-Legacy.txt', 'version.txt', 'Install-PUPPYTOOL.ps1', 'PUPPYTOOL.cs', 'PUPPYTOOL-SystemTools.cs', 'PUPPYTOOL-Hardware.cs', 'PUPPYTOOL-HardwareTune.cs', 'PUPPYTOOL-HardwareLow.cs', 'PUPPYTOOL-HardwareRam.cs', 'PUPPYTOOL-Shell.cs', 'PUPPYTOOL-Display.cs', 'PUPPYTOOL-Pages.cs', 'PUPPYTOOL-Appearance.cs', 'PUPPYTOOL-Wallpaper.cs', 'PUPPYTOOL-Studios.cs', 'PUPPYTOOL-FileTools.cs', 'PUPPYTOOL-SysUtils.cs', 'PUPPYTOOL-Rpc.cs', 'PUPPYTOOL-WinActions.cs', 'PUPPYTOOL-Play.cs', 'PUPPYTOOL-Tweaks.cs', 'PUPPYTOOL-DiscordInput.cs', 'PUPPYTOOL-Controls.cs', 'PUPPYTOOL-Desktop.cs', 'PUPPYTOOL-Edid.cs', 'PUPPYTOOL-Cru.cs', 'PUPPYTOOL-WinDisplay.cs', 'PUPPYTOOL-Sched.cs', 'PUPPYTOOL-Bench.cs', 'PUPPYTOOL-NetProbe.cs', 'PUPPYTOOL-Driver.cs', 'PUPPYTOOL-Inventory.cs', 'PUPPYTOOL-PerfPages.cs', 'PUPPYTOOL.ps1', 'PUPPYTOOL.vbs', 'PUPPYTOOL-Common.ps1', 'PUPPYTOOL-Repair.ps1', 'CuteOS-RepairBaseline.ps1', 'CuteOS-RepairBaseline.json', 'PUPPYOS-GPU.ps1', 'PUPPYTOOL-Backup.ps1', 'PUPPYTOOL-Clean.ps1', 'PUPPYTOOL-Hidden.vbs', 'PUPPYTOOL-PresentMon.ps1', 'Set-GPUFanCurve.ps1', 'PUPPYTOOL-Tools.ps1', 'Apply-CRU-Profile.ps1', 'PUPPYTOOL-MusicEQ.ps1', 'PUPPYTOOL-DriverModder.ps1', 'PUPPYOS-Update-3.32.ps1', 'PUPPYTOOL.manifest', 'CuteOS-LowLatency-Settings.cmd', 'CuteOS_Low_Latency.pow.b64', 'CuteOS-Look.ps1', 'CuteOS-ConsoleLnk.ps1', 'CuteOS-Network.ps1', 'CuteOS-NicLib.ps1', 'CuteOS-Privacy.ps1', 'CuteOS-Copilot.ps1', 'CuteOS-PowerPlans.ps1', 'CuteOS-HardwarePolicy.ps1', 'CuteOS-NetTest.ps1', 'CuteOS-Health.ps1', 'cuteshell.exe', 'cuteshell_tap.dll') {
    $src = Join-Path $PSScriptRoot $f
    if ((Test-Path $src) -and ((Resolve-Path $src).Path -ne (Join-Path $PT.Dir $f))) { Copy-Item -LiteralPath $src -Destination $PT.Dir -Force }
}
# CuteShell comes with the release zip / playbook; record its version (CuteTool fetches it otherwise)
if (Test-Path (Join-Path $PSScriptRoot 'cuteshell.exe')) { Set-Content -LiteralPath (Join-Path $PT.Dir 'rust-version.txt') -Value ((Get-Content (Join-Path $PSScriptRoot 'version.txt') -Raw).Trim()) -ErrorAction SilentlyContinue }
# extras from the release zip (..\Extras) or the playbook (..\)
foreach ($c in (Join-Path $PSScriptRoot '..\Extras\Check-CuteOS.ps1'), (Join-Path $PSScriptRoot '..\Check-CuteOS.ps1')) {
    if (Test-Path $c) { Copy-Item $c (Join-Path $PT.Root 'Check-CuteOS.ps1') -Force; break }
}
# 3.32.0: the media bar is built into PUPPYTOOL (Tray customization) - the old standalone one is retired by PUPPYTOOL itself
# PawnIO modules (CPU temperature, LGPL-2.1, SHA-256 checked by PUPPYTOOL before use)
$pio = Join-Path $PSScriptRoot 'pawnio'
if ((Test-Path $pio) -and ((Resolve-Path $pio).Path -ne (Join-Path $PT.Dir 'pawnio'))) { New-Item -ItemType Directory (Join-Path $PT.Dir 'pawnio') -Force | Out-Null; Copy-Item (Join-Path $pio '*') (Join-Path $PT.Dir 'pawnio') -Force }
# CuteOS look: cursors + sounds (applied once below, CuteTool > Tools > Cute look reapplies)
$look = Join-Path $PSScriptRoot 'Look'
if ((Test-Path $look) -and ((Resolve-Path $look).Path -ne (Join-Path $PT.Dir 'Look'))) { Remove-Item (Join-Path $PT.Dir 'Look') -Recurse -Force -ErrorAction SilentlyContinue; Copy-Item $look (Join-Path $PT.Dir 'Look') -Recurse -Force }
# Checklist is a shared extra. The NVIDIA profile lives inside the versioned tool folder
# (including rollback copies); the old ProgramData root file is only a compatibility mirror.
foreach ($c in (Join-Path $PSScriptRoot '..\Extras\Apply-Checklist.ps1'), (Join-Path $PSScriptRoot '..\Apply-Checklist.ps1')) {
    if (Test-Path -LiteralPath $c) { Copy-Item -LiteralPath $c -Destination (Join-Path $PT.Dir 'Apply-Checklist.ps1') -Force; break }
}
$profile = Join-Path $PT.Dir 'PUPPYOS-Base.nip'
if (Test-Path -LiteralPath $profile) {
    Copy-Item -LiteralPath $profile -Destination (Join-Path $PT.Root 'PUPPYOS-Base.nip') -Force -ErrorAction Stop
    L ('NVIDIA profile synchronized: ' + (Get-FileHash -LiteralPath $profile -Algorithm SHA256).Hash)
}

# Build the native HUD (PUPPYTOOL.exe) with Windows' built-in .NET Framework compiler - no
# downloads. Falls back to the PowerShell tray version if the build fails (see puppytool.log).
$exe = Join-Path $PT.Dir 'PUPPYTOOL.exe'
Remove-Item $exe -Force -ErrorAction SilentlyContinue
$csc = Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
# UI Automation (where the taskbar's app buttons end - the sensor bar's 'After apps' / 'Left side' positions)
$wpf = Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319\WPF'
$uia = @()
if ((Test-Path (Join-Path $wpf 'UIAutomationClient.dll')) -and (Test-Path (Join-Path $wpf 'UIAutomationTypes.dll')) -and (Test-Path (Join-Path $wpf 'WindowsBase.dll'))) {
    $uia = @('/define:UIA', ('/r:' + (Join-Path $wpf 'UIAutomationClient.dll')), ('/r:' + (Join-Path $wpf 'UIAutomationTypes.dll')), ('/r:' + (Join-Path $wpf 'WindowsBase.dll')))
}
if (Test-Path $csc) {
    $out = & $csc /nologo /target:winexe /optimize+ /platform:x64 ('/out:' + $exe) `
        /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Web.Extensions.dll /r:System.Management.dll `
        /r:System.Security.dll /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll `
        ('/win32icon:' + (Join-Path $PT.Dir 'Look\CuteTool.ico')) ('/win32manifest:' + (Join-Path $PT.Dir 'PUPPYTOOL.manifest')) $uia (Join-Path $PT.Dir 'PUPPYTOOL.cs') (Join-Path $PT.Dir 'PUPPYTOOL-SystemTools.cs') (Join-Path $PT.Dir 'PUPPYTOOL-Hardware.cs') (Join-Path $PT.Dir 'PUPPYTOOL-HardwareTune.cs') (Join-Path $PT.Dir 'PUPPYTOOL-HardwareLow.cs') (Join-Path $PT.Dir 'PUPPYTOOL-HardwareRam.cs') (Join-Path $PT.Dir 'PUPPYTOOL-Shell.cs') (Join-Path $PT.Dir 'PUPPYTOOL-Display.cs') (Join-Path $PT.Dir 'PUPPYTOOL-Pages.cs') (Join-Path $PT.Dir 'PUPPYTOOL-Appearance.cs') (Join-Path $PT.Dir 'PUPPYTOOL-Wallpaper.cs') (Join-Path $PT.Dir 'PUPPYTOOL-Studios.cs') (Join-Path $PT.Dir 'PUPPYTOOL-FileTools.cs') (Join-Path $PT.Dir 'PUPPYTOOL-SysUtils.cs') (Join-Path $PT.Dir 'PUPPYTOOL-Rpc.cs') (Join-Path $PT.Dir 'PUPPYTOOL-WinActions.cs') (Join-Path $PT.Dir 'PUPPYTOOL-Play.cs') (Join-Path $PT.Dir 'PUPPYTOOL-Tweaks.cs') (Join-Path $PT.Dir 'PUPPYTOOL-DiscordInput.cs') (Join-Path $PT.Dir 'PUPPYTOOL-Controls.cs') (Join-Path $PT.Dir 'PUPPYTOOL-Desktop.cs') (Join-Path $PT.Dir 'PUPPYTOOL-Edid.cs') (Join-Path $PT.Dir 'PUPPYTOOL-Cru.cs') (Join-Path $PT.Dir 'PUPPYTOOL-WinDisplay.cs') (Join-Path $PT.Dir 'PUPPYTOOL-Sched.cs') (Join-Path $PT.Dir 'PUPPYTOOL-Bench.cs') (Join-Path $PT.Dir 'PUPPYTOOL-NetProbe.cs') (Join-Path $PT.Dir 'PUPPYTOOL-Driver.cs') (Join-Path $PT.Dir 'PUPPYTOOL-Inventory.cs') (Join-Path $PT.Dir 'PUPPYTOOL-PerfPages.cs') 2>&1
    if ((Test-Path $exe) -and $LASTEXITCODE -eq 0) { L 'native PUPPYTOOL.exe built' }
    else {
        L ('native build FAILED: ' + (($out | Out-String).Trim() -replace '\s+', ' ')); Remove-Item $exe -Force -ErrorAction SilentlyContinue
        # an update that doesn't build goes back to the previous version instead of leaving the PowerShell fallback
        $prevInst = Join-Path $PT.Root 'PUPPYTOOL.prev\Install-PUPPYTOOL.ps1'
        if ($FromUpdate -and -not $Rollback -and (Test-Path $prevInst)) {
            L 'update rolled back automatically: the new version did not build'
            Set-Content -LiteralPath (Join-Path $PT.Root 'update-result.txt') -Value 'Update rolled back: compilation failed. See puppytool.log.' -ErrorAction SilentlyContinue
            Set-Content -LiteralPath (Join-Path $PT.Root 'update-blocked.txt') -Value (Get-Content (Join-Path $PSScriptRoot 'version.txt') -Raw).Trim() -ErrorAction SilentlyContinue
            Set-Content -LiteralPath (Join-Path $PT.Root 'update-notes-rollback.txt') -Value ('CuteTool update rolled back: the new version did not build (details: puppytool.log)') -ErrorAction SilentlyContinue
            & $prevInst -Rollback; exit 1
        }
        L 'using the PowerShell tray version'
    }
} else { L 'csc.exe not found - using the PowerShell tray version' }
# Retire the old Raw Accel-based Aim Tuner from existing PUPPYTOOL installs.
Get-Process 'PUPPYOS-AimTuner' -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
Remove-Item (Join-Path $PT.Dir 'PUPPYOS-AimTuner.exe') -Force -ErrorAction SilentlyContinue
Remove-Item (Join-Path $PT.Dir 'AimTuner.cs') -Force -ErrorAction SilentlyContinue
if (-not (Test-Path $PT.Config)) { PT-WriteConfig (PT-DefaultConfig) }
# CRU profiles (also kept here in case the Manual folder is deleted)
$cruSrc = Join-Path $PSScriptRoot '..\Manual\CRU'
if (-not (Test-Path $cruSrc)) { $cruSrc = Join-Path $PSScriptRoot '..\CRU' }
if (Test-Path $cruSrc) { New-Item -ItemType Directory (Join-Path $PT.Root 'CRU') -Force | Out-Null; Copy-Item (Join-Path $cruSrc '*.bin') (Join-Path $PT.Root 'CRU') -Force }
# Only the installing account. Do not remove a later user choice on update.
if ($firstInstall) {
    try {
        $migration = Join-Path $PSScriptRoot 'PUPPYTOOL-Files.ps1'
        if ([Security.Principal.WindowsIdentity]::GetCurrent().IsSystem) { throw 'Requires the signed-in user.' }
        if (!(Test-Path -LiteralPath $migration)) { throw 'Files migration script missing.' }
        & $migration -Apply -UninstallFiles -Confirm:$false 3>&1 | ForEach-Object { L ("Explorer: " + $_) }
        L 'Explorer: first-install migration finished'
    } catch {
        $reason = 'Explorer migration needs attention: ' + $_.Exception.Message
        L $reason
        Write-Warning $reason
    }
}
# CuteOS cursors, sounds, Orbit accent, theme + leftover PUPPYOS labels - once per install (marker), never on rollback
if ($firstInstall -and !$Rollback -and !(Test-Path -LiteralPath "$env:LOCALAPPDATA\CuteOS\cuteshell.ini")) {
    $advanced = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced'
    New-ItemProperty -Path $advanced -Name TaskbarAl -PropertyType DWord -Value 1 -Force | Out-Null
}
$lookPs = Join-Path $PT.Dir 'CuteOS-Look.ps1'
if ((-not $Rollback) -and (Test-Path $lookPs)) { try { & $lookPs -Once:(-not $firstInstall) } catch { L ('CuteOS look: ' + $_.Exception.Message) } }
# Migrate the active WinRust preset in the same interactive account; never install/replace a shell during update.
if (!$Rollback -and $FromUpdate -and -not ([Security.Principal.WindowsIdentity]::GetCurrent().IsSystem) -and [Diagnostics.Process]::GetCurrentProcess().SessionId -ne 0) {
    $wrMarker=Join-Path $PT.Root 'winrust-desktop.active'
    if ((Test-Path -LiteralPath $wrMarker) -and (Get-Content -LiteralPath $wrMarker -Raw).Trim() -eq 'active') {
        try { & (Join-Path $PT.Dir 'CuteOS-WinRustTheme.ps1') -Action Apply; L 'WinRust centered preset and clock restored' }
        catch { L ('WinRust theme migration: ' + $_.Exception.Message) }
    }
}
# 3.40.51: all network settings are in CuteOS-Network.ps1 - remove the old copies so nothing re-applies old values
foreach ($old in 'Apply-Network.ps1', 'PUPPYOS-Network.bat', 'Set-AutoMTU.ps1') { Remove-Item -LiteralPath (Join-Path $PT.Root $old) -Force -ErrorAction SilentlyContinue }
Remove-ItemProperty -Path 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\RunOnce' -Name 'PUPPYOS Network', 'PUPPYOS MTU' -ErrorAction SilentlyContinue
# all CuteOS network settings - once per version, backed up; undo: CuteOS-Network.ps1 -Undo
$netPs = Join-Path $PT.Dir 'CuteOS-Network.ps1'
if ((-not $Rollback) -and (Test-Path $netPs)) { try { & $netPs -Once } catch { L ('CuteOS network: ' + $_.Exception.Message) } }
# privacy / AI extras - once, backed up; undo: CuteOS-Privacy.ps1 -Undo
$privPs = Join-Path $PT.Dir 'CuteOS-Privacy.ps1'
if ((-not $Rollback) -and (Test-Path $privPs)) { try { & $privPs -Once } catch { L ('CuteOS privacy: ' + $_.Exception.Message) } }
# Copilot removal - every install / update (Windows Update can bring it back)
$copPs = Join-Path $PT.Dir 'CuteOS-Copilot.ps1'
if ((-not $Rollback) -and (Test-Path $copPs)) { try { & $copPs } catch { L ('CuteOS Copilot: ' + $_.Exception.Message) } }
# 3.40.51: the XG270 CRU profile (since 3.46.0 fastscan-only; Hyyote's profile gave a black screen) - once.
# Takes effect after the next restart; at the next sign-in a keep/revert window appears (no click in 20 s -> previous).
$cruMark = Join-Path $PT.Root 'cru-hyyote-1.done'
$cruPs = Join-Path $PT.Dir 'Apply-CRU-Profile.ps1'
if ((-not $Rollback) -and (Test-Path $cruPs) -and -not (Test-Path $cruMark)) {
    try { & $cruPs -Install | Out-Null; Set-Content -LiteralPath $cruMark -Value (Get-Date -Format s); L 'CRU: XG270 240 Hz profile staged (confirm window at next sign-in)' } catch { L ('CRU: ' + $_.Exception.Message) }
}
# music EQ boot keeper (SYSTEM task) - only if Equalizer APO is installed
$eqs = Join-Path $PT.Dir 'PUPPYTOOL-MusicEQ.ps1'
if (Test-Path $eqs) { & $eqs -Register }
$plansPs = Join-Path $PT.Dir 'CuteOS-PowerPlans.ps1'
try { & $plansPs -Activate low | Out-Null } catch { L ('power plans: ' + $_.Exception.Message) }
$migrationMarker=Join-Path $PT.Root ('performance-v3-'+[System.Security.Principal.WindowsIdentity]::GetCurrent().User.Value+'.done')
if (!$Rollback -and !(Test-Path $migrationMarker)) {
    try {
        & (Join-Path $PT.Dir 'CuteOS-RepairBaseline.ps1') -Action Apply -PerformanceMigration
        Set-Content -LiteralPath $migrationMarker -Value (Get-Date -Format s)
    } catch { L ('Performance migration: '+$_.Exception.Message) }
}
# Per-user privacy migration, journaled and applied only once.
$permissionMarker=Join-Path $PT.Root ('nova-permissions-v1-'+[System.Security.Principal.WindowsIdentity]::GetCurrent().User.Value+'.done')
if (!$Rollback -and !(Test-Path $permissionMarker)) {
    try {
        & (Join-Path $PT.Dir 'CuteOS-RepairBaseline.ps1') -Action Apply -PermissionMigration
        Set-Content -LiteralPath $permissionMarker -Value (Get-Date -Format s)
    } catch { L ('Permission migration: '+$_.Exception.Message) }
}
$hardwarePolicy=Join-Path $PT.Dir 'CuteOS-HardwarePolicy.ps1'
if (!$Rollback -and (Test-Path $hardwarePolicy)) { try { & $hardwarePolicy } catch { L ('Hardware policy: '+$_.Exception.Message) } }
L ('Power plans: Low Latency={0}; Desktop={1} (details: powerplans.log)' -f (PT-PlanExists $PT.LowGuid), (PT-PlanExists $PT.DeskGuid))
foreach ($old in (Join-Path $env:ProgramData 'Microsoft\Windows\Start Menu\Programs\StartUp\PUPPYTOOL.lnk')) { if (Test-Path $old) { Remove-Item $old -Force } }
try {
    PT-RegisterPuppytoolTask
    L ('logon task "PUPPYTOOL" created ({0})' -f $(if (Test-Path $exe) { 'native' } else { 'script' }))
    PT-RegisterLogonTask 'PUPPYTOOL Clean' 'wscript.exe' ('"{0}" "{1}"' -f (Join-Path $PT.Dir 'PUPPYTOOL-Hidden.vbs'), (Join-Path $PT.Dir 'PUPPYTOOL-Clean.ps1')) $PT.Dir 'PT5S'
    L 'logon task "PUPPYTOOL Clean" created (runs 90 s after sign-in, background priority)'
} catch { L ('logon task failed: ' + $_.Exception.Message); Enable-ScheduledTask -TaskName 'PUPPYTOOL' -ErrorAction SilentlyContinue | Out-Null }
try {
    $w = New-Object -ComObject WScript.Shell
    $oldShortcut = Join-Path $env:ProgramData 'Microsoft\Windows\Start Menu\Programs\PUPPYTOOL.lnk'
    if (Test-Path $oldShortcut) { Remove-Item -LiteralPath $oldShortcut -Force -ErrorAction SilentlyContinue }
    $l = $w.CreateShortcut((Join-Path $env:ProgramData 'Microsoft\Windows\Start Menu\Programs\CuteTool.lnk'))
    if (Test-Path $exe) { $l.TargetPath = $exe; $l.Arguments = '' }
    else { $l.TargetPath = Join-Path $env:SystemRoot 'System32\wscript.exe'; $l.Arguments = '"' + (Join-Path $PT.Dir 'PUPPYTOOL.vbs') + '"' }
    $l.WorkingDirectory = $PT.Dir
    $l.IconLocation = (Join-Path $PT.Dir 'Look\CuteTool.ico') + ',0'
    $l.Description = 'CuteTool - CuteOS tray tool'; $l.Save()
} catch { }
# PUPPYOS GPU fan curve into MSI Afterburner (once; re-run Set-GPUFanCurve.ps1 to apply it again)
if ((Test-Path (Join-Path ${env:ProgramFiles(x86)} 'MSI Afterburner\MSIAfterburner.exe')) -and -not (Test-Path (Join-Path $PT.Root 'gpu-fancurve-v2.done'))) {
    & (Join-Path $PT.Dir 'Set-GPUFanCurve.ps1')
    L 'GPU fan curve v2 written to Afterburner'
}
# Windows feature-update lock: the INSTALLED version by default (setting windowsPin), never someone else's lock
try { PT-FeaturePin { param($m) L $m } } catch { L ('feature-update lock: ' + $_.Exception.Message) }
if ($env:USERNAME -notlike '*$') {
    $startedAt = Get-Date
    if (Test-Path $exe) {
        try { PT-StartPuppytoolTask } catch { L ('Scheduled launch unavailable, direct tray launch: ' + $_.Exception.Message); Start-Process $exe -ArgumentList '--tray' }
    } else { Start-Process wscript.exe ('"' + (Join-Path $PT.Dir 'PUPPYTOOL.vbs') + '"') }
    L 'started'
    # health check after an update: the new CuteTool writes health.txt (version|time) once it has run for 15 s.
    # If that doesn't happen within 2 minutes, the previous version is put back.
    $prevInst = Join-Path $PT.Root 'PUPPYTOOL.prev\Install-PUPPYTOOL.ps1'
    if ($FromUpdate -and -not $Rollback -and (Test-Path $exe) -and (Test-Path $prevInst)) {
        $ver = (Get-Content (Join-Path $PT.Dir 'version.txt') -Raw).Trim(); $hf = Join-Path $PT.Root 'health.txt'; $ok = $false
        for ($i = 0; $i -lt 60 -and -not $ok; $i++) {
            Start-Sleep -Seconds 2
            if ((Test-Path $hf) -and (Get-Item $hf).LastWriteTime -gt $startedAt -and (Get-Content $hf -Raw).StartsWith($ver + '|')) { $ok = $true }
        }
        if ($ok) { L ('health check passed: {0} is running' -f $ver); Set-Content -LiteralPath (Join-Path $PT.Root 'update-result.txt') -Value ('Installed CuteTool ' + $ver + ' successfully.') -ErrorAction SilentlyContinue; Remove-Item -LiteralPath (Join-Path $PT.Root 'update-blocked.txt') -Force -ErrorAction SilentlyContinue }
        else {
            L ('health check FAILED: {0} did not report running within 2 minutes - rolling back' -f $ver)
            Set-Content -LiteralPath (Join-Path $PT.Root 'update-result.txt') -Value ('CuteTool ' + $ver + ' rolled back: startup health check failed. See puppytool.log.') -ErrorAction SilentlyContinue
            PT-PausePuppytoolTask
            Get-Process PUPPYTOOL -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
            Set-Content -LiteralPath (Join-Path $PT.Root 'update-blocked.txt') -Value $ver -ErrorAction SilentlyContinue
            Set-Content -LiteralPath (Join-Path $PT.Root 'update-notes-rollback.txt') -Value ('CuteTool ' + $ver + ' did not start correctly and was rolled back (details: puppytool.log)') -ErrorAction SilentlyContinue
            & $prevInst -Rollback; exit 1
        }
    }
} else { L 'install-time run - starts at the next sign-in' }
# Apply the corrected NVIDIA profile once per profile hash, after successful install/update.
# Run off the tray startup path; use the existing official Inspector updater and do not prompt.
if (!$Rollback -and (Test-Path -LiteralPath $profile) -and (Get-CimInstance Win32_VideoController -ErrorAction SilentlyContinue | Where-Object Name -Match 'NVIDIA')) {
    $mark = Join-Path $PT.Root 'nvidia-profile-applied.sha256'
    $hash = (Get-FileHash -LiteralPath $profile -Algorithm SHA256).Hash
    if (!(Test-Path -LiteralPath $mark) -or (Get-Content -LiteralPath $mark -Raw).Trim() -ne $hash) {
        try {
            $tool = Join-Path $PT.Dir 'PUPPYTOOL-Tools.ps1'
            Start-Process -FilePath 'powershell.exe' -ArgumentList @('-NoProfile','-NonInteractive','-ExecutionPolicy','Bypass','-File',('"{0}"' -f $tool),'-Tool','nvprofile','-SilentProfile') -WindowStyle Hidden
            L 'Uncapped NVIDIA profile import started in background; see nvidia-profile.log and tools.log.'
        } catch { L ('NVIDIA profile import launch failed: ' + $_.Exception.Message) }
    }
}
# One-shot prerequisites, never on a rollback and never part of the tray's startup path.
if (!$Rollback) {
    $deps = Join-Path $PT.Dir 'PUPPYTOOL-Dependencies.ps1'
    $depArgs = '-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -WindowStyle Hidden -File "{0}" -Action Prepare' -f $deps
    try {
        if ($AutoWinRust -and $firstInstall) {
            PT-RegisterLogonTask 'CuteTool Prepare Dependencies' 'powershell.exe' ($depArgs + ' -Scheduled -AutoWinRust') $PT.Dir 'PT30S' 'S-1-5-32-544'
            L 'First interactive sign-in: prepare dependencies and install WinRust taskbar (one shot)'
        } elseif ($env:USERNAME -notlike '*$' -and (Get-Process explorer -ErrorAction SilentlyContinue | Where-Object SessionId -eq (Get-Process -Id $PID).SessionId)) {
            Start-Process -FilePath 'powershell.exe' -ArgumentList $depArgs -WindowStyle Hidden
            L 'Dependency preparation started in the background'
        } else {
            PT-RegisterLogonTask 'CuteTool Prepare Dependencies' 'powershell.exe' ($depArgs + ' -Scheduled') $PT.Dir 'PT30S' 'S-1-5-32-544'
            L 'First available administrator sign-in: prepare dependencies (one shot)'
        }
    } catch { L ('Dependency preparation scheduling failed: ' + $_.Exception.Message) }
}
exit 0

