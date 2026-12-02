<#
    PUPPYTOOL-FootstepEQ.ps1 - PUPPYOS footstep EQ (Equalizer APO)
    -Install  downloads Equalizer APO (open source, SourceForge), installs it silently, writes the
              PUPPYOS presets and opens Equalizer APO's Configurator once so you can tick the output
              your IEMs are plugged into. Reboot afterwards (Equalizer APO needs it once).
    PUPPYTOOL then switches the preset on while a game runs and off on the desktop
    (config\puppyos-switch.txt). Toggle: PUPPYTOOL > Footstep EQ.

    Preset for Moondrop Lan (neutral-bright IEM: mild bass shelf, leaner lower mids, a peak around
    5 kHz). Footsteps live around 150-400 Hz (the thud) and 1.5-4 kHz (the scuff), gunfire and
    explosions mostly in the sub-bass and above 6 kHz:
      - sub-bass down (explosions, engine rumble mask steps)
      - small lift at 280 Hz (step body / distance cue)
      - lift at 2.2 kHz (step detail, direction)
      - Lan's 5 kHz peak tamed (fatiguing with gunfire)
      - a little less 9 kHz+ (gunshot sizzle)
      - preamp -5 dB so the boosts can't clip
    Log: C:\ProgramData\PUPPYOS\footstep-eq.log
#>
param([switch]$Install)
$ErrorActionPreference = 'Continue'
$Root = Join-Path $env:ProgramData 'PUPPYOS'
function L($m) { $l = '{0}  {1}' -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'), $m; Write-Host $l; Add-Content -LiteralPath (Join-Path $Root 'footstep-eq.log') -Value $l -ErrorAction SilentlyContinue }
[Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
$EqRoot = Join-Path $env:ProgramFiles 'EqualizerAPO'
$Cfg = Join-Path $EqRoot 'config'

$preset = @'
# PUPPYOS footsteps - Moondrop Lan (written by PUPPYTOOL, edit freely)
Preamp: -5 dB
Filter: ON LSC Fc 90 Hz Gain -4 dB Q 0.71
Filter: ON PK Fc 280 Hz Gain 2 dB Q 1.1
Filter: ON PK Fc 2200 Hz Gain 3.5 dB Q 1.3
Filter: ON PK Fc 5000 Hz Gain -3 dB Q 3
Filter: ON HSC Fc 9000 Hz Gain -2 dB Q 0.71
'@

function Write-Presets {
    Set-Content -LiteralPath (Join-Path $Cfg 'puppyos-footsteps.txt') -Value $preset -Encoding ASCII
    $sw = Join-Path $Cfg 'puppyos-switch.txt'
    if (-not (Test-Path $sw)) { Set-Content -LiteralPath $sw -Value '# PUPPYOS: footstep EQ off (desktop)' -Encoding ASCII }
    $main = Join-Path $Cfg 'config.txt'
    $want = "# PUPPYOS - the footstep EQ is switched on while a game runs (PUPPYTOOL > Footstep EQ)`r`nInclude: puppyos-switch.txt"
    if ((Test-Path $main) -and -not ((Get-Content $main -Raw) -match 'puppyos-switch')) {
        Copy-Item $main (Join-Path $Cfg ('config.before-puppyos-{0}.txt' -f (Get-Date -Format 'yyyyMMdd-HHmm'))) -Force
    }
    Set-Content -LiteralPath $main -Value $want -Encoding ASCII
    L 'presets written (puppyos-footsteps.txt, puppyos-switch.txt, config.txt)'
}

if (-not $Install) { if (Test-Path $Cfg) { Write-Presets }; exit 0 }

L '===== Footstep EQ install ====='
if (-not (Test-Path (Join-Path $EqRoot 'Configurator.exe'))) {
    $dl = Join-Path $env:TEMP 'EqualizerAPO-setup.exe'
    try {
        Write-Host 'Downloading Equalizer APO from SourceForge...'
        Invoke-WebRequest 'https://sourceforge.net/projects/equalizerapo/files/latest/download' -OutFile $dl -UserAgent 'Wget/1.21.4' -MaximumRedirection 10 -UseBasicParsing -TimeoutSec 180 -ErrorAction Stop
    } catch { L ('download failed: ' + $_.Exception.Message); Read-Host 'Download failed - get it from sourceforge.net/projects/equalizerapo and run this again. Enter to close' | Out-Null; exit 1 }
    $sig = Get-AuthenticodeSignature $dl
    L ('installer: {0:N1} MB, signature {1} {2}, SHA-256 {3}' -f ((Get-Item $dl).Length / 1MB), $sig.Status, $(if ($sig.SignerCertificate) { $sig.SignerCertificate.Subject } else { '' }), (Get-FileHash $dl -Algorithm SHA256).Hash)
    if ((Get-Item $dl).Length -lt 1MB) { L 'download is not an installer (too small) - stopped'; Read-Host 'Enter to close' | Out-Null; exit 1 }
    Write-Host 'Installing Equalizer APO...'
    $p = Start-Process $dl -ArgumentList '/S' -PassThru -Wait
    L ('installer exit code {0}' -f $p.ExitCode)
    Remove-Item $dl -Force -ErrorAction SilentlyContinue
}
if (-not (Test-Path $Cfg)) { L 'Equalizer APO folder not found after install'; Read-Host 'Install failed. Enter to close' | Out-Null; exit 1 }
Write-Presets

Add-Type -AssemblyName System.Windows.Forms
[void][System.Windows.Forms.MessageBox]::Show(
    "Equalizer APO is installed. Its Configurator opens next - one step:`r`n`r`n" +
    "Tick the output your Moondrop Lan are plugged into (your DAC / headphone jack / Realtek), click OK, and allow the reboot (or reboot later).`r`n`r`n" +
    "After that PUPPYTOOL turns the footstep EQ on when a game starts and off on the desktop.",
    'PUPPYOS Footstep EQ', 'OK', 'Information')
$conf = Join-Path $EqRoot 'Configurator.exe'
if (Test-Path $conf) { Start-Process $conf -Wait }
L 'Configurator closed - footstep EQ ready (after the reboot Equalizer APO asks for)'
