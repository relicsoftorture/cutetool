<#
    CuteOS-Look.ps1 - CuteOS cursors, sound scheme, violet accent and the "CuteOS" theme.
    Only Windows settings: copies the cursors to C:\Windows\Cursors\CuteOS and the sounds to
    C:\Windows\Media\CuteOS, writes the per-user cursor/sound schemes and accent colour, renames the
    leftover PUPPYOS labels (system info, boot menu) and installs C:\Windows\Resources\Themes\CuteOS.theme
    so the whole look can be re-picked in Settings > Personalization > Themes.
    -Once     skip if it already ran (CuteTool installer / updates)
    -NoAccent keep the current accent colour
    Run elevated as the signed-in user (HKCU must be theirs). Log: C:\ProgramData\PUPPYOS\cute-look.log
#>
param([switch]$Once, [switch]$NoAccent)
$ErrorActionPreference = 'Continue'
$root = Join-Path $env:ProgramData 'PUPPYOS'
$marker = Join-Path $root 'cute-look-1.done'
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

# ---------------------------------------------------------------- accent (violet #9B5CFF)
if (-not $NoAccent) {
    $pal = [byte[]](0xD9,0xC1,0xFF,0, 0xC5,0xA0,0xFF,0, 0xAF,0x7D,0xFF,0, 0x9B,0x5C,0xFF,0, 0x79,0x48,0xC7,0, 0x5A,0x35,0x94,0, 0x3E,0x25,0x66,0, 0x88,0x17,0x98,0)
    $ak = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\Accent'
    if (-not (Test-Path $ak)) { New-Item -Path $ak -Force | Out-Null }
    New-ItemProperty -Path $ak -Name AccentPalette -Value $pal -PropertyType Binary -Force | Out-Null
    function D([string]$k, [string]$n, [uint32]$v) { New-ItemProperty -Path $k -Name $n -Value ([BitConverter]::ToInt32([BitConverter]::GetBytes($v), 0)) -PropertyType DWord -Force | Out-Null }
    D $ak AccentColorMenu 4294925467          # 0xFFFF5C9B (ABGR; decimal - PS 5.1 reads big hex literals as negative Int32)
    D $ak StartColorMenu 4291250297           # 0xFFC74879
    $dk = 'HKCU:\Software\Microsoft\Windows\DWM'
    if (-not (Test-Path $dk)) { New-Item -Path $dk -Force | Out-Null }
    D $dk AccentColor 4294925467               # 0xFFFF5C9B
    D $dk ColorizationColor 3298516223         # 0xC49B5CFF (ARGB)
    D $dk ColorizationAfterglow 3298516223
    New-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize' -Name AutoColorization -Value 0 -PropertyType DWord -Force -ErrorAction SilentlyContinue | Out-Null
    L 'accent: violet #9B5CFF (Settings > Personalization > Colors to change)'
}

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

# ---------------------------------------------------------------- CuteOS.theme
try {
    $wall = (Get-ItemProperty -Path 'HKCU:\Control Panel\Desktop' -Name WallPaper -ErrorAction SilentlyContinue).WallPaper
    $pers = Get-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize' -ErrorAction SilentlyContinue
    $sys = 'Dark'; $app = 'Dark'
    if ($pers -and $pers.SystemUsesLightTheme -eq 1) { $sys = 'Light' }
    if ($pers -and $pers.AppsUseLightTheme -eq 1) { $app = 'Light' }
    $t = New-Object System.Collections.Generic.List[string]
    $t.Add('; CuteOS theme - written by CuteTool (CuteOS-Look.ps1)')
    $t.Add('[Theme]'); $t.Add('DisplayName=CuteOS'); $t.Add('')
    $t.Add('[Control Panel\Desktop]')
    if ($wall) { $t.Add('Wallpaper=' + $wall) }
    $t.Add('TileWallpaper=0'); $t.Add('WallpaperStyle=10'); $t.Add('')
    $t.Add('[VisualStyles]')
    $t.Add('Path=%SystemRoot%\resources\themes\Aero\Aero.msstyles'); $t.Add('ColorStyle=NormalColor'); $t.Add('Size=NormalSize')
    $t.Add('AutoColorization=0'); $t.Add('ColorizationColor=0XC49B5CFF')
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

# ---------------------------------------------------------------- tell Windows
try {
    $r = [UIntPtr]::Zero
    foreach ($s in 'ImmersiveColorSet', 'WindowsThemeElement', 'Environment') {
        [void][CuteOS.Native]::SendMessageTimeout([IntPtr]0xffff, 0x1A, [UIntPtr]::Zero, $s, 2, 3000, [ref]$r)
    }
} catch { }
Set-Content -LiteralPath $marker -Value (Get-Date -Format s) -ErrorAction SilentlyContinue
L 'CuteOS look applied - sign out once if the taskbar/Start colour has not changed yet'
