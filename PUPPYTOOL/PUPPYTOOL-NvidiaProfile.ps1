# NVIDIA Profile Inspector 3.0.2.3+; use exported customized settings, never rewrite the DRS database directly.
[CmdletBinding()]
param(
    [string]$Inspector,
    [string]$ProfilePath = (Join-Path $PSScriptRoot 'PUPPYOS-Base.nip'),
    [string]$Root = (Join-Path $env:ProgramData 'PUPPYOS'),
    [switch]$Silent,
    [switch]$Once,
    [string]$PlanFrom,
    [string]$PlanTo
)
$ErrorActionPreference = 'Stop'
# Explicit FPS-limit/enable masks, including legacy, cached CPL and power/idle limits.
# IDs checked against Orbmu2k Reference.xml + CustomSettingNames.xml and NVIDIA NvApiDriverSettings.
# Maximum pre-rendered frames and OpenGL maximum queued frames are NOT FPS caps.
$limitIds = [uint32[]](@(0x10115C89,0x10115C8A,0x10115C8B,0x10115C8C,0x10115C8D,
    0x10834FEE,0x10834FFF,0x10835002,0x10835005,0x10835006,0x1083500A,0x1083500F,
    0x10835016,0x10835018,0x1083501F,0x1083502F,0x10835021,0x10834FFE,0x0045AB1F,0x10CF4125))
function Read-Nip([string]$path) {
    $doc = [System.Xml.XmlDocument]::new()
    $doc.XmlResolver = $null
    # Inspector can serialize through a UTF-16 StringWriter and persist UTF-8 bytes.
    # Trust byte signatures for these exports. Keep the original backup untouched.
    try {
        $bytes = [IO.File]::ReadAllBytes((Get-Item -LiteralPath $path -ErrorAction Stop).FullName)
        $encoding = [Text.UTF8Encoding]::new($false,$true)
        if ($bytes.Length -ge 4) {
            $prefix = [BitConverter]::ToString($bytes,0,4)
            if ($prefix -match '^(FF-FE-|3C-00-)') {
                $encoding = [Text.UnicodeEncoding]::new($false,$false,$true)
            } elseif ($prefix -match '^(FE-FF-|00-3C-)') {
                $encoding = [Text.UnicodeEncoding]::new($true,$false,$true)
            }
        }
        $text = $encoding.GetString($bytes).TrimStart([char]0xFEFF)
        $options = [Xml.XmlReaderSettings]::new()
        $options.DtdProcessing = [Xml.DtdProcessing]::Prohibit
        $options.XmlResolver = $null
        $inputText = [IO.StringReader]::new($text)
        try {
            $reader = [Xml.XmlReader]::Create($inputText,$options)
            try { $doc.Load($reader) } finally { $reader.Dispose() }
        } finally { $inputText.Dispose() }
        if ($doc.FirstChild -is [Xml.XmlDeclaration]) { $doc.FirstChild.Encoding = 'utf-8' }
    } catch { throw "Cannot read NVIDIA profile '$path': $($_.Exception.Message)" }
    if ($doc.DocumentElement.LocalName -ne 'ArrayOfProfile') { throw "Invalid profile export: $path" }
    return ,$doc
}
function Test-Base($doc) {
    $p = @($doc.SelectNodes('/ArrayOfProfile/Profile[ProfileName="Base Profile"]'))
    if ($p.Count -ne 1) { throw 'Expected exactly one Base Profile.' }
    foreach ($id in $limitIds) {
        $s = @($p[0].SelectNodes("Settings/ProfileSetting[SettingID='$id']"))
        if ($s.Count -ne 1 -or $s[0].ValueType -ne 'Dword' -or $s[0].SettingValue -ne '0') {
            throw "Bundled profile missing disabled limiter $id or has a duplicate/nonzero value."
        }
    }
    foreach ($pair in @(@(11041231,138504007),@(543843714,4026531840),@(278196567,0),@(294973784,0))) {
        $s = @($p[0].SelectNodes("Settings/ProfileSetting[SettingID='$($pair[0])']"))
        if ($s.Count -ne 1 -or $s[0].SettingValue -ne [string]$pair[1]) { throw "Bundled sync setting $($pair[0]) is not disabled." }
    }
}
function Get-ActiveLimits($doc) {
    foreach ($p in $doc.SelectNodes('/ArrayOfProfile/Profile')) {
        foreach ($s in $p.SelectNodes('Settings/ProfileSetting')) {
            if ($s.ValueType -eq 'Dword' -and [uint32]$s.SettingID -in $limitIds -and [uint32]$s.SettingValue -ne 0) {
                [pscustomobject]@{Profile=[string]$p.ProfileName; ID=[uint32]$s.SettingID; Value=[uint32]$s.SettingValue; Node=$s}
            }
        }
    }
}
function Build-Import($base,$before) {
    # Merge only explicitly customized, nonzero FPS limiter settings in existing app profiles.
    # No app associations, predefined-only profiles, or unrelated settings are modified.
    foreach ($group in @(Get-ActiveLimits $before | Where-Object Profile -ne 'Base Profile' | Group-Object Profile)) {
        $p = $base.CreateElement('Profile')
        $name = $base.CreateElement('ProfileName'); $name.InnerText = $group.Name; [void]$p.AppendChild($name)
        [void]$p.AppendChild($base.CreateElement('Executeables'))
        $settings = $base.CreateElement('Settings'); [void]$p.AppendChild($settings)
        foreach ($item in $group.Group) {
            $s = $base.ImportNode($item.Node,$true)
            $s.SelectSingleNode('SettingValue').InnerText = '0'
            [void]$settings.AppendChild($s)
        }
        [void]$base.DocumentElement.AppendChild($p)
    }
}
$base = Read-Nip $ProfilePath
Test-Base $base
if ($PlanFrom) {
    if (!$PlanTo) { throw 'PlanTo required.' }
    Build-Import $base (Read-Nip $PlanFrom)
    $base.Save($PlanTo)
    return
}
function Log([string]$message) {
    Write-Host $message
    Add-Content -LiteralPath (Join-Path $Root 'nvidia-profile.log') -Value ("$(Get-Date -Format s) $message")
}
$hash = (Get-FileHash -LiteralPath $ProfilePath -Algorithm SHA256).Hash
$marker = Join-Path $Root 'nvidia-profile-applied.sha256'
if ($Once -and (Test-Path -LiteralPath $marker) -and (Get-Content -LiteralPath $marker -Raw).Trim() -eq $hash) { return }
if (!$Inspector) {
    $Inspector = (Get-ChildItem -LiteralPath (Join-Path $Root 'Tools\nvpi') -Filter 'nvidiaProfileInspector.exe' -File -Recurse -ErrorAction SilentlyContinue | Sort-Object {$_.FullName.Length} | Select-Object -First 1).FullName
}
if (!$Inspector) { $Inspector = Join-Path $Root 'nvidiaProfileInspector.exe' }
$exe = Get-Item -LiteralPath $Inspector
$mutex = [Threading.Mutex]::new($false,'Global\CuteToolNvidiaProfile')
$held = $false
function Invoke-Inspector([string[]]$arguments) {
    if (Get-Process nvidiaProfileInspector -ErrorAction SilentlyContinue) { throw 'Close NVIDIA Profile Inspector before importing; another instance could intercept the command.' }
    $p = Start-Process -FilePath $exe.FullName -WorkingDirectory $exe.DirectoryName -ArgumentList $arguments -PassThru
    # In unattended mode never hang the CuteOS setup/updater on an unexpected GUI.
    if ($Silent) {
        if (!$p.WaitForExit(90000)) { throw 'Inspector did not exit within 90 seconds; close its window and use the NVIDIA profile button.' }
    } else { $p.WaitForExit() }
    if ($p.ExitCode -ne 0) { throw "Inspector process exit $($p.ExitCode)." }
}
function Export-Inspector([string]$destination) {
    # NPI writes CustomProfiles_yyyy-MM-dd_HH-mm-ss.nip next to its executable.
    # Avoid overwriting a user's same-second export, and never accept an old export as readback.
    while (Test-Path -LiteralPath (Join-Path $exe.DirectoryName ("CustomProfiles_$(Get-Date -Format 'yyyy-MM-dd_HH-mm-ss').nip"))) { Start-Sleep -Milliseconds 1100 }
    $old = @(Get-ChildItem -LiteralPath $exe.DirectoryName -Filter 'CustomProfiles_*.nip' -File | ForEach-Object Name)
    Invoke-Inspector @('-exportCustomized')
    $new = @(Get-ChildItem -LiteralPath $exe.DirectoryName -Filter 'CustomProfiles_*.nip' -File | Where-Object Name -NotIn $old)
    if ($new.Count -ne 1) { throw 'Inspector did not produce exactly one fresh customized-profile export; import cannot be verified.' }
    Move-Item -LiteralPath $new[0].FullName -Destination $destination -ErrorAction Stop
    return ,(Read-Nip $destination)
}
try {
    try { $held = $mutex.WaitOne(0) } catch [Threading.AbandonedMutexException] { $held = $true }
    if (!$held) { throw 'Another CuteTool NVIDIA import is already running.' }
    $backup = Join-Path $Root ('NvidiaProfiles\' + (Get-Date -Format 'yyyyMMdd-HHmmss') + '-' + [guid]::NewGuid().ToString('N').Substring(0,8))
    New-Item -ItemType Directory -Path $backup -Force | Out-Null
    $before = Export-Inspector (Join-Path $backup 'before.nip')
    $left = @(Get-ActiveLimits $before)
    foreach ($item in $left) { Log ("Removing exported FPS limiter: {0} ID 0x{1:X8}, value {2}" -f $item.Profile,$item.ID,$item.Value) }
    Build-Import $base $before
    $import = Join-Path $backup 'uncapped-import.nip'
    $base.Save($import)
    $args = @('-mergeImport', ('"{0}"' -f $import))
    if ($Silent) { $args = @('-silentImport') + $args }
    Invoke-Inspector $args
    $after = Export-Inspector (Join-Path $backup 'after.nip')
    $remaining = @(Get-ActiveLimits $after)
    if ($remaining.Count) {
        foreach ($item in $remaining) { Log ("Still capped: {0} ID 0x{1:X8}, value {2}" -f $item.Profile,$item.ID,$item.Value) }
        throw 'Nonzero limiter settings remain in the customized-profile export.'
    }
    # Force-off VSync is not typically a driver default; verify it really appeared in the base export.
    $vsync = @($after.SelectNodes('/ArrayOfProfile/Profile[ProfileName="Base Profile"]/Settings/ProfileSetting[SettingID="11041231"]'))
    if ($vsync.Count -ne 1 -or $vsync[0].SettingValue -ne '138504007') {
        throw 'No nonzero FPS limiters were exported, but Base Profile VSync could not be verified as forced off.'
    }
    Set-Content -LiteralPath $marker -Value $hash -Encoding ASCII
    Log "No nonzero recognized FPS limiter remains in the customized export. Base Profile VSync forced off. Backup/readback: $backup"
    Log 'Driver predefined-only settings, in-game limiters, RTSS and app-controlled synchronization are not verified; restart games.'
} catch {
    Log ("NVIDIA profile not verified: " + $_.Exception.Message)
    throw
} finally {
    if ($held) { $mutex.ReleaseMutex() }
    $mutex.Dispose()
}
