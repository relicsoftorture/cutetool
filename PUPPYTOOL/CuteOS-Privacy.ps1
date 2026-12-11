<#
    CuteOS-Privacy.ps1 - privacy / AI switches CuteOS did not set yet (from the ShimmerOS review).
    Extra diagnostic-data policies, disk-controller (StorPort) telemetry, cross-device / Phone Link,
    cloud clipboard upload, voice activation, Bluetooth advertising, apps reading diagnostic info,
    Notepad AI + Writing Tools, file encryption (EFS) off.
    -Once     skip if it already ran (CuteTool installer: playbook install and updates)
    -Undo     put back the values saved in C:\ProgramData\PUPPYOS\privacy-extras-backup.json
    Log: C:\ProgramData\PUPPYOS\privacy-extras.log
#>
param([switch]$Once, [switch]$Undo)
$ErrorActionPreference = 'Continue'
$root = Join-Path $env:ProgramData 'PUPPYOS'
$marker = Join-Path $root 'privacy-extras-1.done'
$backup = Join-Path $root 'privacy-extras-backup.json'
New-Item -ItemType Directory -Path $root -Force | Out-Null
function L($m) {
    $line = '{0}  {1}' -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'), $m
    Write-Host $line
    try { Add-Content -LiteralPath (Join-Path $root 'privacy-extras.log') -Value $line -Encoding UTF8 } catch { }
}

if ($Undo) {
    if (-not (Test-Path $backup)) { L 'undo: no backup found'; exit 0 }
    foreach ($b in (Get-Content $backup -Raw | ConvertFrom-Json)) {
        if ($b.Path -eq 'fsutil') { & fsutil.exe behavior set disableencryption $(if ($b.Old -eq '1') { 1 } else { 0 }) | Out-Null; L 'undo: EFS'; continue }
        if ($null -eq $b.Old) { Remove-ItemProperty -Path $b.Path -Name $b.Name -ErrorAction SilentlyContinue }
        else { Set-ItemProperty -Path $b.Path -Name $b.Name -Value $b.Old -ErrorAction SilentlyContinue }
        L ('undo: {0}\{1}' -f $b.Path, $b.Name)
    }
    Remove-Item $backup, $marker -Force -ErrorAction SilentlyContinue
    L 'undo finished'
    exit 0
}
if ($Once -and (Test-Path $marker)) { L 'already applied (-Once) - skipped'; exit 0 }

$saved = New-Object System.Collections.ArrayList
if (Test-Path $backup) { foreach ($b in (Get-Content $backup -Raw | ConvertFrom-Json)) { [void]$saved.Add($b) } }
function Set-Val([string]$path, [string]$name, $value, [string]$type) {
    try {
        if (-not (Test-Path $path)) { New-Item -Path $path -Force -ErrorAction Stop | Out-Null }
        $old = (Get-ItemProperty -Path $path -Name $name -ErrorAction SilentlyContinue).$name
        if (-not ($saved | Where-Object { $_.Path -eq $path -and $_.Name -eq $name })) { [void]$saved.Add([pscustomobject]@{ Path = $path; Name = $name; Old = $old }) }
        New-ItemProperty -Path $path -Name $name -Value $value -PropertyType $type -Force -ErrorAction Stop | Out-Null
        L ('{0}\{1} = {2}' -f $path, $name, $value)
    } catch { L ('FAILED {0}\{1}: {2}' -f $path, $name, $_.Exception.Message) }
}

# extra diagnostic-data policies
$dc = 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\DataCollection'
foreach ($n in 'AllowDeviceNameInDiagnosticData', 'AllowCommercialDataPipeline', 'AllowUpdateComplianceProcessing', 'AllowDesktopAnalyticsProcessing', 'MicrosoftEdgeDataOptIn', 'AllowWUfBCloudProcessing') { Set-Val $dc $n 0 DWord }
# disk-controller telemetry
foreach ($n in 'TelemetryDeviceHealthEnabled', 'TelemetryErrorDataEnabled', 'TelemetryPerformanceEnabled') { Set-Val 'HKLM:\SYSTEM\CurrentControlSet\Control\StorPort' $n 0 DWord }
# cross-device / Phone Link / Nearby Share (connected devices platform)
Set-Val 'HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\Mobility' 'CrossDeviceEnabled' 0 DWord
Set-Val 'HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\CDP' 'RomeSdkChannelUserAuthzPolicy' 0 DWord
Set-Val 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\System' 'EnableCdp' 0 DWord
# cloud clipboard upload
Set-Val 'HKCU:\SOFTWARE\Microsoft\Clipboard' 'CloudClipboardAutomaticUpload' 0 DWord
# voice activation agent
Set-Val 'HKCU:\SOFTWARE\Microsoft\Speech_OneCore\Settings\VoiceActivation\UserPreferenceForAllApps' 'AgentActivationEnabled' 0 DWord
foreach ($n in 'VoiceActivationOn', 'VoiceActivationDefaultOn', 'VoiceActivationEnableAboveLockscreen') { Set-Val 'HKCU:\SOFTWARE\Microsoft\Speech_OneCore\Preferences' $n 0 DWord }
Set-Val 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\AppPrivacy' 'LetAppsActivateWithVoice' 2 DWord
# Bluetooth advertising (the PC announcing itself; connecting headphones / mice is unaffected)
Set-Val 'HKLM:\SOFTWARE\Microsoft\PolicyManager\current\device\Bluetooth' 'AllowAdvertising' 0 DWord
# apps reading diagnostic info about other apps
Set-Val 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\AppPrivacy' 'LetAppsGetDiagnosticInfo' 2 DWord
# Notepad AI + Writing Tools (CuteOS already sets the official DisableAIFeatures)
Set-Val 'HKLM:\SOFTWARE\Policies\WindowsNotepad' 'DisableAIFeatures' 1 DWord
Set-Val 'HKLM:\SOFTWARE\Policies\WindowsNotepad' 'DisableAIFeaturesInNotepad' 1 DWord
Set-Val 'HKLM:\SOFTWARE\Policies\WindowsNotepad' 'DisableWritingTools' 1 DWord
# file encryption (EFS) off - harmless unless you encrypt files with EFS
try {
    $q = (& fsutil.exe behavior query disableencryption 2>$null | Out-String)
    $was = if ($q -match '=\s*1') { '1' } else { '0' }
    if (-not ($saved | Where-Object { $_.Path -eq 'fsutil' })) { [void]$saved.Add([pscustomobject]@{ Path = 'fsutil'; Name = 'disableencryption'; Old = $was }) }
    & fsutil.exe behavior set disableencryption 1 | Out-Null
    L 'fsutil disableencryption = 1'
} catch { L ('FAILED fsutil: ' + $_.Exception.Message) }

$saved | ConvertTo-Json -Depth 3 | Set-Content -LiteralPath $backup -Encoding UTF8
Set-Content -LiteralPath $marker -Value (Get-Date -Format s)
L 'privacy extras applied'
