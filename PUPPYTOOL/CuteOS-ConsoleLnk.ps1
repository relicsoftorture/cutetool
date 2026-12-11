<#
    CuteOS-ConsoleLnk.ps1 - give the console shortcuts (Windows PowerShell, cmd, WinX menu entries) the CuteOS colours.
    PowerShell's blue comes from the console data stored inside its .lnk shortcut files, which beats HKCU\Console, so the
    shortcut files themselves are patched: screen colours + the 16-colour table (nothing else in the shortcut changes).
    Only .lnk files are edited - no Windows program files. Each is backed up once as <name>.lnk.cuteos-backup.
    -Path <file.lnk> patches just that file (CI). Without it: the Start menu + WinX shortcuts for PowerShell / cmd.
#>
param([string]$Path)
$ErrorActionPreference = 'Continue'

# CuteTool palette in the console's own colour order (index 0..15), as RGB hex
$rgbTable = '0C0B10', '9DB4E8', 'A8D5BA', 'A5D8E0', 'E58FA8', 'D3AECA', 'EBD9A8', 'D9D3DE',
            '4C4652', 'B8C9F2', 'C0E6CE', 'C2E8EE', 'F2A9BE', 'E3C6DE', 'F5E8C4', 'F1EDF3'

function Update-ConsoleLnk([string]$file) {
    $b = [IO.File]::ReadAllBytes($file)
    # ConsoleDataBlock: BlockSize 0xCC, BlockSignature 0xA0000002
    $at = -1
    for ($i = 0; $i -le $b.Length - 204; $i++) {
        if ($b[$i] -eq 0xCC -and $b[$i+1] -eq 0 -and $b[$i+2] -eq 0 -and $b[$i+3] -eq 0 -and $b[$i+4] -eq 0x02 -and $b[$i+5] -eq 0 -and $b[$i+6] -eq 0 -and $b[$i+7] -eq 0xA0) { $at = $i; break }
    }
    if ($at -lt 0) { return 'no console data in this shortcut' }
    $want = New-Object byte[] 64
    for ($k = 0; $k -lt 16; $k++) {
        $h = $rgbTable[$k]
        $want[$k*4]   = [Convert]::ToByte($h.Substring(0, 2), 16)   # COLORREF = 0x00BBGGRR, little endian: R first
        $want[$k*4+1] = [Convert]::ToByte($h.Substring(2, 2), 16)
        $want[$k*4+2] = [Convert]::ToByte($h.Substring(4, 2), 16)
        $want[$k*4+3] = 0
    }
    $same = ($b[$at+8] -eq 0x07) -and ($b[$at+9] -eq 0)
    for ($k = 0; $same -and $k -lt 64; $k++) { if ($b[$at+140+$k] -ne $want[$k]) { $same = $false } }
    if ($same) { return 'already CuteOS' }
    if (-not (Test-Path -LiteralPath ($file + '.cuteos-backup'))) { Copy-Item -LiteralPath $file -Destination ($file + '.cuteos-backup') -Force }
    $b[$at+8] = 0x07; $b[$at+9] = 0x00          # FillAttributes: grey text on black (index 0 = CuteOS background)
    $b[$at+10] = 0xF5; $b[$at+11] = 0x00        # PopupFillAttributes
    for ($k = 0; $k -lt 64; $k++) { $b[$at+140+$k] = $want[$k] }
    [IO.File]::WriteAllBytes($file, $b)
    return 'patched'
}

if ($Path) { Write-Output ($Path + ': ' + (Update-ConsoleLnk $Path)); exit 0 }

$dirs = @(
    (Join-Path $env:ProgramData 'Microsoft\Windows\Start Menu\Programs\Windows PowerShell'),
    (Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs\Windows PowerShell'),
    (Join-Path $env:ProgramData 'Microsoft\Windows\Start Menu\Programs\System Tools'),
    (Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs\System Tools'),
    (Join-Path $env:LOCALAPPDATA 'Microsoft\Windows\WinX'))
foreach ($d in $dirs) {
    if (-not (Test-Path -LiteralPath $d)) { continue }
    Get-ChildItem -LiteralPath $d -Recurse -Filter '*.lnk' -ErrorAction SilentlyContinue | Where-Object { $_.Name -match 'PowerShell|Command Prompt|cmd' } | ForEach-Object {
        try { Write-Output ($_.FullName + ': ' + (Update-ConsoleLnk $_.FullName)) } catch { Write-Output ($_.FullName + ': ' + $_.Exception.Message) }
    }
}
