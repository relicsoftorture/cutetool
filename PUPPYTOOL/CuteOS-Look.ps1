<#
    CuteOS-Look.ps1 - the CuteTool look for all of Windows: CuteTool palette accent (Theme.Accent #F29BAF),
    dark graphite translucent taskbar/Start, minimal cursors, sound scheme and the "CuteOS" theme.
    Only Windows settings: copies the cursors to C:\Windows\Cursors\CuteOS and the sounds to
    C:\Windows\Media\CuteOS, writes the per-user cursor/sound schemes and accent colour, renames the
    leftover PUPPYOS labels (system info, boot menu) and installs C:\Windows\Resources\Themes\CuteOS.theme
    so the whole look can be re-picked in Settings > Personalization > Themes. Without -Once it also sets the
    CuteOS wallpaper (C:\Windows\Web\Wallpaper\CuteOS\CuteOS-Wallpaper.png).
    -Once     skip if it already ran (CuteTool installer / updates)
    -NoAccent keep the current accent colour
    Run elevated as the signed-in user (HKCU must be theirs). Log: C:\ProgramData\PUPPYOS\cute-look.log
#>
param([switch]$Once, [switch]$NoAccent)
$ErrorActionPreference = 'Continue'
$root = Join-Path $env:ProgramData 'PUPPYOS'
$marker = Join-Path $root 'cute-look-8.done'   # 7 = accessibility hotkeys off (REG_SZ); 6 = see-through consoles (~80%); 5 = PowerShell shortcut colours; 4 = + Windows Terminal/console colours + winver About (re-applies once after the update)
New-Item -ItemType Directory -Path $root -Force | Out-Null
function L($m) {
    $line = '{0}  {1}' -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'), $m
    Write-Host $line
    try { Add-Content -LiteralPath (Join-Path $root 'cute-look.log') -Value $line -Encoding UTF8 } catch { }
}
if ($Once -and (Test-Path $marker)) { L 'already applied (-Once) - skipped'; exit 0 }
$src = Join-Path $PSScriptRoot 'Look'
if (-not (Test-Path $src)) { L ('Look folder missing: ' + $src); exit 1 }

Add-Type -Namespace CuteOS -Name Native -MemberDefinition @'
[DllImport("user32.dll", SetLastError = true)] public static extern bool SystemParametersInfo(uint a, uint b, IntPtr c, uint d);
[DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] public static extern bool SystemParametersInfoW(uint a, uint b, string c, uint d);
[DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr SendMessageTimeout(IntPtr h, uint m, UIntPtr w, string l, uint f, uint t, out UIntPtr r);
'@ -ErrorAction SilentlyContinue

function Set-Default([string]$key, [string]$value, [string]$kind = 'String') {
    if (-not (Test-Path $key)) { New-Item -Path $key -Force | Out-Null }
    Set-ItemProperty -Path $key -Name '(default)' -Value $value -Type $kind -ErrorAction SilentlyContinue
}

# ---------------------------------------------------------------- cursors
$curDir = Join-Path $env:SystemRoot 'Cursors\CuteOS'
New-Item -ItemType Directory -Path $curDir -Force | Out-Null
Copy-Item (Join-Path $src 'Cursors\*') $curDir -Force
# Windows cursor roles, in the order the Mouse control panel stores a scheme
$roles = [ordered]@{
    Arrow = 'arrow.cur'; Help = 'help.cur'; AppStarting = 'working.ani'; Wait = 'busy.ani'; Crosshair = 'cross.cur'
    IBeam = 'text.cur'; NWPen = 'pen.cur'; No = 'unavailable.cur'; SizeNS = 'vert.cur'; SizeWE = 'horz.cur'
    SizeNWSE = 'dgn1.cur'; SizeNESW = 'dgn2.cur'; SizeAll = 'move.cur'; UpArrow = 'alternate.cur'; Hand = 'link.cur'
    Pin = 'pin.cur'; Person = 'person.cur'
}
$ck = 'HKCU:\Control Panel\Cursors'
$paths = @()
foreach ($r in $roles.Keys) {
    $p = '%SystemRoot%\Cursors\CuteOS\' + $roles[$r]
    $paths += $p
    New-ItemProperty -Path $ck -Name $r -Value $p -PropertyType ExpandString -Force | Out-Null
}
Set-ItemProperty -Path $ck -Name '(default)' -Value 'CuteOS'
New-ItemProperty -Path $ck -Name 'Scheme Source' -Value 1 -PropertyType DWord -Force | Out-Null
if (-not (Test-Path "$ck\Schemes")) { New-Item -Path "$ck\Schemes" -Force | Out-Null }
New-ItemProperty -Path "$ck\Schemes" -Name 'CuteOS' -Value ($paths -join ',') -PropertyType ExpandString -Force | Out-Null
[void][CuteOS.Native]::SystemParametersInfo(0x57, 0, [IntPtr]::Zero, 3)     # SPI_SETCURSORS, save + broadcast
L 'cursors: CuteOS scheme applied'

# ---------------------------------------------------------------- sounds
$sndDir = Join-Path $env:SystemRoot 'Media\CuteOS'
New-Item -ItemType Directory -Path $sndDir -Force | Out-Null
Copy-Item (Join-Path $src 'Sounds\*.wav') $sndDir -Force
$events = [ordered]@{
    '.Default' = 'default.wav'; 'Notification.Default' = 'notify.wav'; 'SystemAsterisk' = 'asterisk.wav'
    'SystemExclamation' = 'exclaim.wav'; 'SystemHand' = 'error.wav'; 'SystemQuestion' = 'question.wav'
    'DeviceConnect' = 'connect.wav'; 'DeviceDisconnect' = 'disconnect.wav'; 'DeviceFail' = 'fail.wav'
    'Notification.Mail' = 'mail.wav'; 'Notification.Reminder' = 'reminder.wav'; 'Notification.IM' = 'im.wav'
    'WindowsUAC' = 'uac.wav'
}
$apps = 'HKCU:\AppEvents\Schemes\Apps\.Default'
foreach ($e in $events.Keys) {
    $f = Join-Path $sndDir $events[$e]
    Set-Default "$apps\$e\.Current" $f
    Set-Default "$apps\$e\CuteOS" $f
}
Set-Default 'HKCU:\AppEvents\Schemes\Names\CuteOS' 'CuteOS'
Set-Default 'HKCU:\AppEvents\Schemes' 'CuteOS'
L 'sounds: CuteOS scheme applied (other events stay silent)'

# ---------------------------------------------------------------- accent = CuteTool Theme.Accent #F29BAF (+ Accent2 #A5CFF5)
if (-not $NoAccent) {
    $pal = [byte[]](0xFF,0xEA,0xF0,0x00,0xFF,0xD5,0xDF,0x00,0xFF,0xBE,0xCE,0x00,0xF2,0x9B,0xAF,0x00,0xBB,0x62,0x7C,0x00,0x81,0x3F,0x5B,0x00,0x55,0x2B,0x44,0x00,0xA5,0xCF,0xF5,0x00)
    $ak = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\Accent'
    if (-not (Test-Path $ak)) { New-Item -Path $ak -Force | Out-Null }
    New-ItemProperty -Path $ak -Name AccentPalette -Value $pal -PropertyType Binary -Force | Out-Null
    function D([string]$k, [string]$n, [uint32]$v) { New-ItemProperty -Path $k -Name $n -Value ([BitConverter]::ToInt32([BitConverter]::GetBytes($v), 0)) -PropertyType DWord -Force | Out-Null }
    D $ak AccentColorMenu 4289698802          # 0xFFAF9BF2 (ABGR; decimal - PS 5.1 reads big hex literals as negative Int32)
    D $ak StartColorMenu 4286341819           # 0xFF7C62BB
    $dk = 'HKCU:\Software\Microsoft\Windows\DWM'
    if (-not (Test-Path $dk)) { New-Item -Path $dk -Force | Out-Null }
    D $dk AccentColor 4289698802               # 0xFFAF9BF2
    D $dk ColorizationColor 3304233903         # 0xC4F29BAF (ARGB)
    D $dk ColorizationAfterglow 3304233903
    New-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize' -Name AutoColorization -Value 0 -PropertyType DWord -Force -ErrorAction SilentlyContinue | Out-Null
    $pk = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize'
    D $pk EnableTransparency 1                 # translucent taskbar / Start (same as playbook 10-explorer.yml)
    D $pk ColorPrevalence 0                    # neutral graphite taskbar and title bars
    D $pk SystemUsesLightTheme 0
    D $pk AppsUseLightTheme 0
    L 'accent: CuteTool #F29BAF, dark mode, transparency on (Settings > Personalization > Colors to change)'
}

# ---------------------------------------------------------------- Themes service (older CuteOS installs had it disabled)
try {
    Set-Service -Name Themes -StartupType Automatic -ErrorAction Stop
    if ((Get-Service Themes).Status -ne 'Running') { Start-Service Themes -ErrorAction Stop }
    L 'Themes service: automatic + running'
} catch { L ('Themes service: ' + $_.Exception.Message) }

# ---------------------------------------------------------------- leftover PUPPYOS labels -> CuteOS
$cv = 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion'
foreach ($n in 'ProductName', 'EditionSubVersion', 'RegisteredOrganization') {
    $v = (Get-ItemProperty -Path $cv -Name $n -ErrorAction SilentlyContinue).$n
    if ($v -eq 'PUPPYOS') { Set-ItemProperty -Path $cv -Name $n -Value 'CuteOS'; L ('renamed ' + $n) }
}
$oem = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\OEMInformation'
foreach ($n in 'Model', 'Manufacturer') {
    $v = (Get-ItemProperty -Path $oem -Name $n -ErrorAction SilentlyContinue).$n
    if ($v -eq 'PUPPYOS') { Set-ItemProperty -Path $oem -Name $n -Value 'CuteOS'; L ('renamed OEM ' + $n) }
}
try {
    $bcd = (& bcdedit.exe /enum '{current}' 2>$null) -join "`n"
    if ($bcd -match '(?m)^description\s+PUPPYOS\s*$') { & bcdedit.exe /set '{current}' description CuteOS | Out-Null; L 'boot menu entry renamed to CuteOS' }
} catch { L ('bcdedit: ' + $_.Exception.Message) }

# ---------------------------------------------------------------- wallpaper (Cute look button; not the silent once-after-update run,
# so an update never replaces a wallpaper you picked yourself). Same file and place as the playbook (Set-Wallpaper.ps1).
$wallpaperFailed = $false
$defaultWall = Join-Path $env:SystemRoot 'Web\Wallpaper\CuteOS\CuteOS-Wallpaper.png'
$currentWall = (Get-ItemProperty -Path 'HKCU:\Control Panel\Desktop' -Name WallPaper -ErrorAction SilentlyContinue).WallPaper
if (-not $Once -or $currentWall -eq $defaultWall) {
    try {
        $wsrc = Join-Path $src 'CuteOS-Wallpaper.png'
        $wdir = Join-Path $env:SystemRoot 'Web\Wallpaper\CuteOS'
        $wdst = Join-Path $wdir 'CuteOS-Wallpaper.png'
        if (-not (Test-Path -LiteralPath $wsrc -PathType Leaf)) { throw "Bundled wallpaper missing: $wsrc" }
        New-Item -ItemType Directory -Path $wdir -Force -ErrorAction Stop | Out-Null
        # Always restore the bundled default, even if an old image has the same file size.
        Copy-Item -LiteralPath $wsrc -Destination $wdst -Force -ErrorAction Stop
        $dk = 'HKCU:\Control Panel\Desktop'
        New-ItemProperty -Path $dk -Name JPEGImportQuality -Value 100 -PropertyType DWord -Force -ErrorAction Stop | Out-Null
        Set-ItemProperty -Path $dk -Name WallPaper -Value $wdst -ErrorAction Stop
        Set-ItemProperty -Path $dk -Name WallpaperStyle -Value '10' -ErrorAction Stop   # Fill
        Set-ItemProperty -Path $dk -Name TileWallpaper -Value '0' -ErrorAction Stop
        if (-not [CuteOS.Native]::SystemParametersInfoW(20, 0, $wdst, 3)) {
            throw ('SystemParametersInfo failed ' + [Runtime.InteropServices.Marshal]::GetLastWin32Error())
        }
        L ('wallpaper: ' + $wdst)
    } catch {
        $wallpaperFailed = $true
        L ('wallpaper: ' + $_.Exception.Message)
    }
}

# ---------------------------------------------------------------- CuteOS.theme
try {
    $wall = (Get-ItemProperty -Path 'HKCU:\Control Panel\Desktop' -Name WallPaper -ErrorAction SilentlyContinue).WallPaper
    $sys = 'Dark'; $app = 'Dark'
    $t = New-Object System.Collections.Generic.List[string]
    $t.Add('; CuteOS theme - written by CuteTool (CuteOS-Look.ps1)')
    $t.Add('[Theme]'); $t.Add('DisplayName=CuteOS'); $t.Add('')
    $t.Add('[Control Panel\Desktop]')
    if ($wall) { $t.Add('Wallpaper=' + $wall) }
    $t.Add('TileWallpaper=0'); $t.Add('WallpaperStyle=10'); $t.Add('')
    $t.Add('[VisualStyles]')
    $t.Add('Path=%SystemRoot%\resources\themes\Aero\Aero.msstyles'); $t.Add('ColorStyle=NormalColor'); $t.Add('Size=NormalSize')
    $t.Add('AutoColorization=0'); $t.Add('ColorizationColor=0XC4F29BAF')
    $t.Add('SystemMode=' + $sys); $t.Add('AppMode=' + $app); $t.Add('')
    $t.Add('[Control Panel\Cursors]')
    foreach ($r in $roles.Keys) { $t.Add($r + '=%SystemRoot%\Cursors\CuteOS\' + $roles[$r]) }
    $t.Add('DefaultValue=CuteOS'); $t.Add('')
    $t.Add('[Sounds]'); $t.Add('SchemeName=CuteOS'); $t.Add('')
    $t.Add('[MasterThemeSelector]'); $t.Add('MTSM=RJSPBS')
    $tp = Join-Path $env:SystemRoot 'Resources\Themes\CuteOS.theme'
    [IO.File]::WriteAllLines($tp, $t.ToArray(), (New-Object System.Text.UnicodeEncoding($false, $true)))
    L ('theme written: ' + $tp)
} catch { L ('theme: ' + $_.Exception.Message) }

# ---------------------------------------------------------------- Windows Terminal + console colours (CuteTool palette)
try {
    $pal = [ordered]@{
        background = '#09090B'; foreground = '#FFF3F5'; cursorColor = '#F29BAF'; selectionBackground = '#392530'
        black = '#241719'; red = '#F77570'; green = '#A8D5BA'; yellow = '#A5CFF5'; blue = '#9DB4E8'; purple = '#D3AECA'; cyan = '#A5D8E0'; white = '#ECD7CB'
        brightBlack = '#392530'; brightRed = '#FFABA0'; brightGreen = '#C0E6CE'; brightYellow = '#F5E8C4'; brightBlue = '#B8C9F2'; brightPurple = '#F0B2CB'; brightCyan = '#C2E8EE'; brightWhite = '#FFF3F5'
    }
    $scheme = [ordered]@{ name = 'CuteOS' }
    foreach ($k in $pal.Keys) { $scheme[$k] = $pal[$k] }
    # fragment: CuteOS shows up in Windows Terminal's colour scheme list even before its settings file exists
    $frag = Join-Path $env:LOCALAPPDATA 'Microsoft\Windows Terminal\Fragments\CuteOS'
    New-Item -ItemType Directory -Path $frag -Force | Out-Null
    [IO.File]::WriteAllText((Join-Path $frag 'cuteos.json'), (ConvertTo-Json @{ schemes = @($scheme) } -Depth 5), (New-Object Text.UTF8Encoding($false)))
    $sets = @(
        (Join-Path $env:LOCALAPPDATA 'Packages\Microsoft.WindowsTerminal_8wekyb3d8bbwe\LocalState\settings.json'),
        (Join-Path $env:LOCALAPPDATA 'Packages\Microsoft.WindowsTerminalPreview_8wekyb3d8bbwe\LocalState\settings.json'),
        (Join-Path $env:LOCALAPPDATA 'Microsoft\Windows Terminal\settings.json'))
    foreach ($f in $sets) {
        if (-not (Test-Path -LiteralPath $f)) { continue }
        try {
            if (-not (Test-Path -LiteralPath ($f + '.cuteos-backup'))) { Copy-Item -LiteralPath $f -Destination ($f + '.cuteos-backup') -Force }
            $raw = Get-Content -LiteralPath $f -Raw
            # settings.json allows // comments and trailing commas; PowerShell 5.1 does not
            $txt = (($raw -split "`n") | Where-Object { $_ -notmatch '^\s*//' }) -join "`n"
            $txt = [regex]::Replace($txt, ',(\s*[}\]])', '$1')
            $o = $txt | ConvertFrom-Json
            $others = @(); if ($o.PSObject.Properties['schemes']) { $others = @($o.schemes | Where-Object { $_.name -ne 'CuteOS' }) }
            $o | Add-Member -NotePropertyName schemes -NotePropertyValue (@($others) + @([pscustomobject]$scheme)) -Force
            if (-not $o.PSObject.Properties['profiles']) { $o | Add-Member -NotePropertyName profiles -NotePropertyValue ([pscustomobject]@{}) }
            if (-not $o.profiles.PSObject.Properties['defaults']) { $o.profiles | Add-Member -NotePropertyName defaults -NotePropertyValue ([pscustomobject]@{}) }
            $o.profiles.defaults | Add-Member -NotePropertyName colorScheme -NotePropertyValue 'CuteOS' -Force
            $o.profiles.defaults | Add-Member -NotePropertyName opacity -NotePropertyValue 80 -Force
            $o.profiles.defaults | Add-Member -NotePropertyName useAcrylic -NotePropertyValue $true -Force
            [IO.File]::WriteAllText($f, ($o | ConvertTo-Json -Depth 30), (New-Object Text.UTF8Encoding($false)))
            L ('Windows Terminal scheme applied: ' + $f + ' (original kept as .cuteos-backup)')
        } catch { L ('Windows Terminal ' + $f + ': ' + $_.Exception.Message + ' - left unchanged') }
    }
    # classic console (cmd / PowerShell window defaults): ColorTable is BGR, index order is the console's
    $order = 'black', 'blue', 'green', 'cyan', 'red', 'purple', 'yellow', 'white', 'brightBlack', 'brightBlue', 'brightGreen', 'brightCyan', 'brightRed', 'brightPurple', 'brightYellow', 'brightWhite'
    $ck = 'HKCU:\Console'
    if (-not (Test-Path $ck)) { New-Item -Path $ck -Force | Out-Null }
    for ($i = 0; $i -lt 16; $i++) {
        $h = $pal[$order[$i]].TrimStart('#')
        $bgr = ([Convert]::ToInt32($h.Substring(4, 2), 16) * 65536) + ([Convert]::ToInt32($h.Substring(2, 2), 16) * 256) + [Convert]::ToInt32($h.Substring(0, 2), 16)
        Set-ItemProperty -Path $ck -Name ('ColorTable{0:D2}' -f $i) -Value $bgr -Type DWord
    }
    $bh = $pal['background'].TrimStart('#')
    Set-ItemProperty -Path $ck -Name 'ColorTable00' -Value (([Convert]::ToInt32($bh.Substring(4, 2), 16) * 65536) + ([Convert]::ToInt32($bh.Substring(2, 2), 16) * 256) + [Convert]::ToInt32($bh.Substring(0, 2), 16)) -Type DWord
    Set-ItemProperty -Path $ck -Name 'ScreenColors' -Value 7 -Type DWord
    Set-ItemProperty -Path $ck -Name 'PopupColors' -Value 0xF5 -Type DWord
    Set-ItemProperty -Path $ck -Name 'WindowAlpha' -Value 204 -Type DWord   # ~80% opaque: see-through cmd / PowerShell (255 = solid)
    # PowerShell keeps its own console settings (blue background) that beat the defaults above: drop them so it uses the palette
    Get-ChildItem 'HKCU:\Console' -ErrorAction SilentlyContinue | Where-Object { $_.PSChildName -match 'powershell|pwsh' } | ForEach-Object {
        foreach ($n in (@('ScreenColors', 'PopupColors', 'WindowAlpha') + (0..15 | ForEach-Object { 'ColorTable{0:D2}' -f $_ }))) { Remove-ItemProperty -Path $_.PSPath -Name $n -ErrorAction SilentlyContinue }
    }
    # ...and the PowerShell / cmd shortcuts carry their own console colours inside the .lnk files
    $cl = Join-Path $PSScriptRoot 'CuteOS-ConsoleLnk.ps1'
    if (Test-Path -LiteralPath $cl) { try { (& powershell.exe -NoProfile -ExecutionPolicy Bypass -File $cl) | ForEach-Object { L ('shortcut: ' + $_) } } catch { L ('shortcuts: ' + $_.Exception.Message) } }
    L 'console colours: CuteOS palette (new cmd / PowerShell windows)'
} catch { L ('terminal colours: ' + $_.Exception.Message) }

# ---------------------------------------------------------------- winver -> CuteOS About window (CuteShell; undo: cuteshell.exe winver off)
try {
    $cs = Join-Path $env:ProgramData 'PUPPYOS\PUPPYTOOL\cuteshell.exe'
    if (Test-Path -LiteralPath $cs) {
        $p = Start-Process -FilePath $cs -ArgumentList 'winver', 'on' -Wait -PassThru -WindowStyle Hidden
        L ('winver redirect: exit ' + $p.ExitCode + ' (0 = winver opens the CuteOS About window)')
    } else { L 'winver: cuteshell.exe not installed yet - skipped' }
} catch { L ('winver: ' + $_.Exception.Message) }

# ---------------------------------------------------------------- tell Windows
try {
    $r = [UIntPtr]::Zero
    foreach ($s in 'ImmersiveColorSet', 'WindowsThemeElement', 'Environment') {
        [void][CuteOS.Native]::SendMessageTimeout([IntPtr]0xffff, 0x1A, [UIntPtr]::Zero, $s, 2, 3000, [ref]$r)
    }
} catch { }
if (!$wallpaperFailed) { Set-Content -LiteralPath $marker -Value (Get-Date -Format s) -ErrorAction SilentlyContinue }
# Accessibility hotkeys (5x Shift = Sticky Keys, 8 s Shift = Filter Keys, ...) must be REG_SZ: a DWORD is ignored and the popups stay on. 506/58/122 = feature off, hotkey off.
foreach ($kv in @(@('StickyKeys','506'), @('ToggleKeys','58'), @('Keyboard Response','122'), @('MouseKeys','186'), @('HighContrast','4198'))) {
    try {
        $ak = 'HKCU:\Control Panel\Accessibility\' + $kv[0]
        if (-not (Test-Path $ak)) { New-Item -Path $ak -Force | Out-Null }
        Remove-ItemProperty -Path $ak -Name 'Flags' -ErrorAction SilentlyContinue
        New-ItemProperty -Path $ak -Name 'Flags' -Value $kv[1] -PropertyType String -Force | Out-Null
    } catch { L ('accessibility hotkeys: ' + $_.Exception.Message) }
}
L 'typing: Sticky / Filter / Toggle Keys hotkeys off (stored as text values, as Windows reads them)'
L 'CuteOS look applied - sign out once if the taskbar/Start colour has not changed yet'
# A failed wallpaper restore must be visible to the repair stage's child-process check.
if ($wallpaperFailed) { exit 1 }
