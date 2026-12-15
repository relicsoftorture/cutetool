<#
    PUPPYTOOL-MusicEQ.ps1 - CuteOS music EQ (Equalizer APO)
    -Install  downloads Equalizer APO (open source, SourceForge), installs it silently, writes the
              CuteOS presets and opens Equalizer APO's Configurator once so you can tick the output
              your IEMs are plugged into. Reboot afterwards (Equalizer APO needs it once).
    CUTETOOL keeps the music EQ ON at all times (desktop and games), via config\puppyos-switch.txt.
    Toggle: CUTETOOL > Music EQ.
    -Enforce  run as SYSTEM at every boot by the task "CuteOS Music EQ": Equalizer APO runs as a
              Windows sound enhancement, so it re-allows enhancements (Disable_SysFx = 0) on the
              playback devices Equalizer APO is attached to (CuteOS turns enhancements off at
              install), sets the switch to on, puts back missing presets / the config.txt
              include, and writes music-eq-status.txt (CUTETOOL warns when no active playback device
              has Equalizer APO attached - new device / driver reinstall).
    -Register (Install-PUPPYTOOL) creates that task and runs it once, if Equalizer APO is installed.

    Preset for Moondrop LAN: balanced AutoEQ correction derived from crinacle measurements. Includes
    a -2.7 dB preamp for headroom, modest sub-bass shaping, fuller lower mids and controlled presence.
    EQ remains system-wide as before; toggle Music EQ off for an un-EQ'd signal.
    Log: C:\ProgramData\PUPPYOS\music-eq.log
#>
param([switch]$Install, [switch]$Enforce, [switch]$Register)
$ErrorActionPreference = 'Continue'
$Root = Join-Path $env:ProgramData 'PUPPYOS'
function L($m) { $l = '{0}  {1}' -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'), $m; Write-Host $l; Add-Content -LiteralPath (Join-Path $Root 'music-eq.log') -Value $l -ErrorAction SilentlyContinue }
[Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
$EqRoot = Join-Path $env:ProgramFiles 'EqualizerAPO'
$Cfg = Join-Path $EqRoot 'config'

$preset = @'
# CuteOS music EQ - Moondrop LAN balanced correction.
# Source: AutoEQ / crinacle measurement-derived correction, adapted for Equalizer APO.
# A neutral starting point: fuller lower mids, controlled presence/treble, preserved bass detail.
# User taste and ear-tip seal vary; edit or switch profiles in CuteTool when desired.
Preamp: -2.7 dB
Filter: ON LSC Fc 105 Hz Gain -1.5 dB Q 0.70
Filter: ON PK Fc 449 Hz Gain 2.7 dB Q 1.33
Filter: ON PK Fc 1900 Hz Gain -2.4 dB Q 1.33
Filter: ON PK Fc 70 Hz Gain 3.1 dB Q 1.07
Filter: ON PK Fc 4930 Hz Gain -3.9 dB Q 3.24
Filter: ON HSC Fc 10000 Hz Gain 2.3 dB Q 0.70
Filter: ON PK Fc 126 Hz Gain -1.1 dB Q 3.93
Filter: ON PK Fc 106 Hz Gain 1.8 dB Q 4.07
Filter: ON PK Fc 131 Hz Gain -0.6 dB Q 3.16
Filter: ON PK Fc 205 Hz Gain -0.4 dB Q 2.90
'@

function Write-Presets([switch]$KeepEdits) {
    $mus = Join-Path $Cfg 'puppyos-music.txt'
    $writePreset = (-not $KeepEdits) -or (-not (Test-Path $mus))
    if ($KeepEdits -and (Test-Path $mus)) {
        # Migrate the previous bundled preset once, but never overwrite a user's custom EQ.
        $existing = Get-Content -LiteralPath $mus -Raw -ErrorAction SilentlyContinue
        if ($existing -match 'Loud music, clear vocals, keep the bass/beat') { $writePreset = $true }
    }
    if ($writePreset) { Set-Content -LiteralPath $mus -Value $preset -Encoding ASCII }
    # clean up the old footstep preset if a previous CuteOS version left one behind
    $oldfs = Join-Path $Cfg 'puppyos-footsteps.txt'
    if (Test-Path $oldfs) { Remove-Item $oldfs -Force -ErrorAction SilentlyContinue }
    $sw = Join-Path $Cfg 'puppyos-switch.txt'
    # the music EQ is on by default (PUPPYTOOL toggles it from the HUD)
    Set-Content -LiteralPath $sw -Value "# CuteOS: music EQ on`r`nInclude: puppyos-music.txt" -Encoding ASCII
    $main = Join-Path $Cfg 'config.txt'
    $want = "# PUPPYOS - the music EQ is always on (PUPPYTOOL > Music EQ)`r`nInclude: puppyos-switch.txt"
    $has = (Test-Path $main) -and ((Get-Content $main -Raw) -match 'Include:\s*puppyos-switch\.txt')
    if (-not $has) {
        if (Test-Path $main) { Copy-Item $main (Join-Path $Cfg ('config.before-puppyos-{0}.txt' -f (Get-Date -Format 'yyyyMMdd-HHmm'))) -Force }
        Set-Content -LiteralPath $main -Value $want -Encoding ASCII
        L 'config.txt include written'
    }
    L 'presets ok (puppyos-music.txt, puppyos-switch.txt on, config.txt include)'
}

# playback devices Equalizer APO is attached to: its "Child APOs" key (one subkey per device GUID)
# or its CLSID in the device's FxProperties
$SysFx = '{1da5d803-d492-4edd-8c23-e0c0ffee7f0e},5'   # PKEY_AudioEndpoint_Disable_SysFx
function Get-EqDevices {
    $child = @(Get-ChildItem 'HKLM:\SOFTWARE\EqualizerAPO\Child APOs' -ErrorAction SilentlyContinue | ForEach-Object { $_.PSChildName.Trim('{}').ToLower() })
    $base = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\Render'
    foreach ($dev in @(Get-ChildItem $base -ErrorAction SilentlyContinue)) {
        $id = $dev.PSChildName.Trim('{}').ToLower()
        $fx = Get-ItemProperty (Join-Path $dev.PSPath 'FxProperties') -ErrorAction SilentlyContinue
        $clsid = $false
        if ($fx) { foreach ($p in $fx.PSObject.Properties) { if ("$($p.Value)" -match 'EACD2258-FCAC-4FF4-B36D-419E924A6D79') { $clsid = $true; break } } }
        $name = (Get-ItemProperty (Join-Path $dev.PSPath 'Properties') -Name '{a45c254e-df1c-4efd-8020-67d146a850e0},2' -ErrorAction SilentlyContinue).'{a45c254e-df1c-4efd-8020-67d146a850e0},2'
        [pscustomobject]@{
            Key      = $dev.PSPath
            Name     = $(if ($name) { $name } else { $dev.PSChildName })
            Active   = ((Get-ItemProperty $dev.PSPath -Name DeviceState -ErrorAction SilentlyContinue).DeviceState -eq 1)
            Attached = (($child -contains $id) -or $clsid)
            SysFxOff = ($fx -and $fx.$SysFx -eq 1)
        }
    }
}

function Register-EqTask {
    foreach ($old in 'PUPPYOS Footstep EQ', 'CuteOS Footstep EQ') {
        if (Get-ScheduledTask -TaskName $old -ErrorAction SilentlyContinue) {
            Unregister-ScheduledTask -TaskName $old -Confirm:$false -ErrorAction SilentlyContinue
            L ('legacy task removed: ' + $old)
        }
    }
    try {
        $act = New-ScheduledTaskAction -Execute 'powershell.exe' -Argument ('-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File "{0}" -Enforce' -f (Join-Path $Root 'PUPPYTOOL\PUPPYTOOL-MusicEQ.ps1'))
        $trg = New-ScheduledTaskTrigger -AtStartup
        $prn = New-ScheduledTaskPrincipal -UserId 'SYSTEM' -LogonType ServiceAccount -RunLevel Highest
        $set = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -ExecutionTimeLimit (New-TimeSpan -Minutes 5) -MultipleInstances IgnoreNew
        Register-ScheduledTask -TaskName 'CuteOS Music EQ' -Action $act -Trigger $trg -Principal $prn -Settings $set -Force | Out-Null
        L 'task "CuteOS Music EQ" registered (SYSTEM, at startup)'
        Start-ScheduledTask -TaskName 'CuteOS Music EQ' -ErrorAction SilentlyContinue
    } catch { L ('task registration failed: ' + $_.Exception.Message) }
}

if ($Register) { if (Test-Path (Join-Path $EqRoot 'Configurator.exe')) { Register-EqTask }; exit 0 }   # Install-PUPPYTOOL

if ($Enforce) {
    $status = Join-Path $Root 'music-eq-status.txt'
    if (-not (Test-Path (Join-Path $EqRoot 'Configurator.exe'))) { Set-Content $status 'NOT INSTALLED' -Encoding ASCII; exit 0 }
    L '===== Music EQ enforce ====='
    if (Test-Path $Cfg) { Write-Presets -KeepEdits }
    $devs = @(Get-EqDevices)
    $att = @($devs | Where-Object { $_.Attached })
    # nothing detected as attached (unknown Equalizer APO layout): allow enhancements on every active
    # playback device rather than leave the EQ bypassed
    $targets = $(if ($att.Count) { $att } else { @($devs | Where-Object { $_.Active }) })
    $changed = 0
    foreach ($d in $targets) {
        if (-not $d.SysFxOff) { continue }
        try {
            New-ItemProperty -Path (Join-Path $d.Key 'FxProperties') -Name $SysFx -Value 0 -PropertyType DWord -Force -ErrorAction Stop | Out-Null
            $changed++; L ('  enhancements allowed again on "{0}" (Equalizer APO was bypassed)' -f $d.Name)
        } catch { L ('  "{0}": {1}' -f $d.Name, $_.Exception.Message) }
    }
    if ($changed) {
        # the audio engine reads Disable_SysFx when it opens the device - restart it so it counts now
        try { Restart-Service Audiosrv -Force -ErrorAction Stop; L 'Windows Audio restarted' } catch { L ('Windows Audio restart failed (applies after a reboot): ' + $_.Exception.Message) }
    }
    $actAtt = @($att | Where-Object { $_.Active })
    if ($actAtt.Count) { $line = 'OK ' + (($actAtt | ForEach-Object { $_.Name }) -join ', ') }
    elseif ($att.Count) { $line = 'NOT ATTACHED - Equalizer APO is only on unplugged devices: ' + (($att | ForEach-Object { $_.Name }) -join ', ') }
    else { $line = 'NOT ATTACHED - no playback device has Equalizer APO' }
    Set-Content $status $line -Encoding ASCII
    L ('status: ' + $line)
    exit 0
}

if (-not $Install) { if (Test-Path $Cfg) { Write-Presets -KeepEdits }; exit 0 }

L '===== Music EQ install ====='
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
    "After that the music EQ stays on at all times. Toggle it from CUTETOOL > Music EQ.",
    'CuteOS Music EQ', 'OK', 'Information')
$conf = Join-Path $EqRoot 'Configurator.exe'
if (Test-Path $conf) { Start-Process $conf -Wait }
L 'Configurator closed'
# boot-time keeper: enhancements allowed on the attached device, presets / include checked
Register-EqTask
L 'music EQ ready (after the reboot Equalizer APO asks for)'
