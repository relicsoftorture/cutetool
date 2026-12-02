<#
    PUPPYTOOL-Backup.ps1 -Backup | -Restore
    Backup: Documents\PUPPYOS Backup\<date>\ - hidden BIOS settings (NVRAM, SCEWIN export),
    Raw Accel (active curve, PUPPYOS master, all curves),
    MSI Afterburner profiles (GPU tune + fan curve), NVIDIA base profile, PUPPYTOOL settings,
    PUPPYOS reports/logs, BIOS notes. Keeps the 10 newest backups.
    Restore: Raw Accel + Afterburner from the newest backup.
#>
param([switch]$Backup, [switch]$Restore)
$ErrorActionPreference = 'Continue'
. (Join-Path $PSScriptRoot 'PUPPYTOOL-Common.ps1')
function L($m) { PT-Log 'backup.log' $m }
$base = Join-Path ([Environment]::GetFolderPath('MyDocuments')) 'PUPPYOS Backup'
New-Item -ItemType Directory -Path $base -Force | Out-Null
$ra = Join-Path $env:ProgramFiles 'RawAccel'
$abDir = Join-Path ${env:ProgramFiles(x86)} 'MSI Afterburner'

if ($Restore) {
    $last = Get-ChildItem $base -Directory | Sort-Object Name -Descending | Select-Object -First 1
    if (-not $last) { L 'no backup found'; Read-Host 'No backup found. Enter to close' | Out-Null; exit }
    L ("===== Restore from {0} =====" -f $last.Name)
    $m = Join-Path $last.FullName 'RawAccel\rawaccel-settings.json'
    if (Test-Path $m) {
        Copy-Item $m (Join-Path $PT.Root 'rawaccel-settings.json') -Force
        $apply = Join-Path $PT.Root 'Apply-RawAccel.ps1'; if (Test-Path $apply) { & $apply }
        L 'Raw Accel curve restored and applied'
    }
    $p = Join-Path $last.FullName 'Afterburner\Profiles'
    if ((Test-Path $p) -and (Test-Path $abDir)) {
        Get-Process MSIAfterburner -ErrorAction SilentlyContinue | Stop-Process -Force
        Start-Sleep -Seconds 1
        Copy-Item (Join-Path $p '*') (Join-Path $abDir 'Profiles') -Recurse -Force
        Start-Process (Join-Path $abDir 'MSIAfterburner.exe') -ArgumentList '-Profile1'
        L 'Afterburner profiles restored, profile 1 applied'
    }
    Read-Host 'Restore done. Enter to close' | Out-Null
    exit
}

$dst = Join-Path $base (Get-Date -Format 'yyyy-MM-dd_HHmm')
L "===== Backup to $dst ====="
New-Item -ItemType Directory -Path (Join-Path $dst 'RawAccel') -Force | Out-Null
foreach ($f in (Join-Path $ra 'settings.json'), (Join-Path $PT.Root 'rawaccel-settings.json')) {
    if (Test-Path $f) { Copy-Item $f (Join-Path $dst 'RawAccel') -Force }
}
$alt = Join-Path $env:PUBLIC 'Desktop\PUPPYOS Manual\RawAccel\Alternatives'
if (Test-Path $alt) { Copy-Item $alt (Join-Path $dst 'RawAccel\Alternatives') -Recurse -Force }
if (Test-Path (Join-Path $abDir 'Profiles')) {
    New-Item -ItemType Directory -Path (Join-Path $dst 'Afterburner') -Force | Out-Null
    Copy-Item (Join-Path $abDir 'Profiles') (Join-Path $dst 'Afterburner\Profiles') -Recurse -Force
}
New-Item -ItemType Directory -Path (Join-Path $dst 'PUPPYOS') -Force | Out-Null
foreach ($f in 'PUPPYOS-Base.nip', 'puppytool.json', 'check.txt', 'mtu.log', 'rawaccel-apply.log') {
    $s = Join-Path $PT.Root $f; if (Test-Path $s) { Copy-Item $s (Join-Path $dst 'PUPPYOS') -Force }
}
# hidden BIOS settings (NVRAM) via AMI SCEWIN - read-only export
$sce = Get-ChildItem (Join-Path $env:PUBLIC 'Desktop\PUPPYOS Manual') -Directory -Filter 'SCEWIN*' -ErrorAction SilentlyContinue | Select-Object -First 1
if ($sce -and (Test-Path (Join-Path $sce.FullName 'SCEWIN_64.exe'))) {
    New-Item -ItemType Directory -Path (Join-Path $dst 'BIOS') -Force | Out-Null
    $nv = Join-Path $dst 'BIOS\nvram.txt'
    Push-Location $sce.FullName
    $o = & .\SCEWIN_64.exe /O /S $nv 2>&1 | Out-String
    Pop-Location
    if ((Test-Path $nv) -and (Get-Item $nv).Length -gt 1000) { L ('NVRAM exported ({0:N0} KB)' -f ((Get-Item $nv).Length / 1KB)) }
    else { L ('NVRAM export FAILED: ' + ($o.Trim() -replace '\s+', ' ')); Set-Content (Join-Path $dst 'BIOS\nvram-export-failed.txt') $o }
} else { L 'SCEWIN not found in PUPPYOS Manual - NVRAM not backed up' }
$info = Join-Path ([Environment]::GetFolderPath('Desktop')) 'PUPPYOS-tuning-info.txt'
if (Test-Path $info) { Copy-Item $info (Join-Path $dst 'PUPPYOS') -Force }
@"
PUPPYOS - BIOS notes (set by hand after a BIOS update / CMOS clear)
Board Z790 EAGLE AX, BIOS F4, i7-14700KF, Patriot Viper DDR5-7400 2x16 GB (SK Hynix)
- XMP 1: DDR5-7400 36-44-44-110 1.45 V
- Performance CPU Clock Ratio: 56
- CPU Internal AC/DC Load line: Auto
- LEDs in System Power On State: Off
- Smart Fan 6, CPU_FAN (drives all 7 fans): Manual, input CPU, interval 3,
    30C 30% / 45C 35% / 55C 45% / 65C 60% / 75C 80% / 82C 95% / 88C 100%
- Smart Fan 6, CPU_OPT (pump): Full Speed
- Hidden settings: BIOS\nvram.txt in this backup (SCEWIN export). Import it ONLY on the same BIOS
  version (F4) with PUPPYOS Manual\SCEWIN\Import.bat - after a BIOS update the layout changes.
Also save the BIOS itself: Save & Exit > Save Profiles > Save to File (USB stick).
"@ | Set-Content -LiteralPath (Join-Path $dst 'BIOS-notes.txt') -Encoding UTF8
Get-ChildItem $base -Directory | Sort-Object Name -Descending | Select-Object -Skip 10 | Remove-Item -Recurse -Force
L 'backup done'
Start-Process explorer.exe ('"' + $dst + '"')
