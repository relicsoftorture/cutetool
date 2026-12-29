# WinRust v0.9.0 official shared settings. No install or process replacement.
[CmdletBinding()]
param(
    [ValidateSet('Apply','Undo')] [string]$Action = 'Apply',
    [ValidateSet('Seaside','Hu Tao','Cappie','Phoenix')] [string]$Style,
    [switch]$Plan
)
$ErrorActionPreference = 'Stop'
$alignment = 'center'
$ini = Join-Path $env:LOCALAPPDATA 'CuteOS\cuteshell.ini'
$section = ''; if (!$Style) { $Style = 'Seaside' }
if (Test-Path -LiteralPath $ini) {
    foreach ($line in Get-Content -LiteralPath $ini) {
        if ($line -match '^\s*\[([^\]]+)\]') { $section = $Matches[1] }
        elseif ($section -eq 'taskbar' -and $line -match '^\s*alignment\s*=\s*(left|center|keep)\s*$') { $alignment = $Matches[1] }
        elseif (!$PSBoundParameters.ContainsKey('Style') -and $section -eq 'cutetool' -and $line -match '^\s*style\s*=\s*(Seaside|Hu Tao|Cappie|Phoenix)\s*$') { $Style = $Matches[1] }
    }
}
$palettes = [ordered]@{
    'Seaside' = 'bg=191B2A;line=605575;hover=52435E;active=343650;accent=F29BAF;text=FFF3F5;dim=D6C7D6;'
    'Hu Tao' = 'bg=22111C;line=7B414B;hover=703640;active=4D2732;accent=FF9277;text=FFF0D9;dim=E8C1B7;'
    'Cappie' = 'bg=0C1230;line=545A91;hover=51396E;active=253D76;accent=FF81C5;text=FFF6FE;dim=C5CFF5;'
    'Phoenix' = 'bg=09162C;line=456183;hover=3F5674;active=263D5F;accent=FFD477;text=FFF9ED;dim=C4D7EA;'
}
$settings = [ordered]@{
    'colors.txt' = $palettes[$Style].Replace(';', [string][char]10)
    'style.txt' = 'normal'; 'bar-opacity.txt' = '0'; 'align-left.txt' = '0'; 'start-left.txt' = '0'
    'windows-looks.txt' = "light=`ndark=`n"
}
foreach ($key in 'align-left.txt','start-left.txt') {
    if ($alignment -eq 'left') { $settings[$key] = '1' }
    elseif ($alignment -eq 'keep') { $settings.Remove($key) }
}
if ($Plan) { [pscustomobject]@{Style=$Style;Settings=$settings;Themes=@($palettes.Keys)} | ConvertTo-Json -Depth 4; return }
$root = Join-Path $env:ProgramData 'WinRust'
$marker = Join-Path $env:ProgramData 'PUPPYOS\winrust-desktop.active'
$programRoot = if ($env:ProgramW6432) { $env:ProgramW6432 } else { $env:ProgramFiles }
if (!(Test-Path -LiteralPath $marker) -or (Get-Content -LiteralPath $marker -Raw).Trim() -ne 'active' -or
    !(Test-Path -LiteralPath (Join-Path $programRoot 'topbar\topbar.exe') -PathType Leaf)) {
    throw 'Open Desktop > WinRust > Install WinRust taskbar to set up or repair the integration.'
}
# WinRust can start with factory defaults before any shared settings exist.
if ($Action -eq 'Apply') { New-Item -ItemType Directory -Path $root -Force | Out-Null }
$backupPath = Join-Path $env:ProgramData 'PUPPYOS\winrust-look-undo.json'
$utf8 = New-Object Text.UTF8Encoding($false,$true)
$names = @($settings.Keys) + 'themes.txt'
function Read-State {
    $snap = [ordered]@{}
    foreach ($name in $names) {
        $path = Join-Path $root $name
        $snap[$name] = if (Test-Path -LiteralPath $path) { [Convert]::ToBase64String([IO.File]::ReadAllBytes($path)) } else { $null }
    }
    return $snap
}
function Write-Bytes([string]$path,[byte[]]$bytes) {
    $tmp = "$path.cute-$([guid]::NewGuid().ToString('N')).tmp"
    try {
        [IO.File]::WriteAllBytes($tmp,$bytes)
        if ([IO.File]::Exists($path)) {
            # Windows PowerShell 5.1 converts a null string argument to an empty path.
            # Use an actual same-directory backup path and remove it only after replacement succeeds.
            $old = "$tmp.bak"
            [IO.File]::Replace($tmp,$path,$old)
            try { [IO.File]::Delete($old) } catch { Write-Warning "Theme backup retained: $old" }
        } else { [IO.File]::Move($tmp,$path) }
    } finally { if ([IO.File]::Exists($tmp)) { [IO.File]::Delete($tmp) } }
}
function Restore-State($snap) {
    foreach ($name in $names) {
        $path = Join-Path $root $name
        $value = $snap[$name]
        if ($null -eq $value) { if ([IO.File]::Exists($path)) { [IO.File]::Delete($path) } }
        else { Write-Bytes $path ([Convert]::FromBase64String($value)) }
    }
}
$mutex = New-Object Threading.Mutex($false,'Global\CuteToolWinRustOperation')
$held = $false
try {
    try { $held = $mutex.WaitOne(5000) } catch [Threading.AbandonedMutexException] { $held = $true }
    if (!$held) { throw 'Another theme update is running.' }
    $before = Read-State
    if ($Action -eq 'Undo') {
        if (!(Test-Path -LiteralPath $backupPath)) { throw 'No WinRust theme undo snapshot exists.' }
        $b = Get-Content -LiteralPath $backupPath -Raw | ConvertFrom-Json
        # Undo only keys captured at Apply, even if alignment has changed since.
        $names = @($b.After.PSObject.Properties.Name | Where-Object {
            $_ -in @('colors.txt','style.txt','bar-opacity.txt','align-left.txt','start-left.txt','windows-looks.txt','themes.txt')
        })
        $before = Read-State
        $saved = [ordered]@{}; $applied = [ordered]@{}
        foreach ($name in $names) {
            $saved[$name] = $b.Before.PSObject.Properties[$name].Value
            $applied[$name] = $b.After.PSObject.Properties[$name].Value
            if ($before[$name] -cne $applied[$name]) { throw "WinRust settings changed externally ($name); refusing to overwrite them." }
        }
        try { Restore-State $saved } catch { Restore-State $before; throw }
        Remove-Item -LiteralPath $backupPath -Force
    } else {
        $themePath = Join-Path $root 'themes.txt'
        $lines = @()
        if (Test-Path -LiteralPath $themePath) { $lines = @([IO.File]::ReadAllLines($themePath,$utf8)) }
        # Only replace our reserved names; leave custom templates and unknown lines alone.
        $reserved = @($palettes.Keys | ForEach-Object { "CuteOS - $_" })
        $lines = @($lines | Where-Object { ($_ -split "`t",2)[0] -notin $reserved })
        foreach ($name in $palettes.Keys) { $lines += "CuteOS - $name`tnormal`t0`t$($palettes[$name])" }
        $settings['themes.txt'] = ($lines -join "`n") + "`n"
        try {
            foreach ($name in $names) { Write-Bytes (Join-Path $root $name) ($utf8.GetBytes([string]$settings[$name])) }
            $snapshot = [ordered]@{Before=$before;After=(Read-State)}
            Write-Bytes $backupPath ($utf8.GetBytes(($snapshot | ConvertTo-Json -Depth 5)))
        } catch { Restore-State $before; throw }
    }
    # Upstream shares this registered message; no restart needed for supported programs.
    if (!('CuteOS.WinRustBroadcast' -as [type])) {
        Add-Type -Namespace CuteOS -Name WinRustBroadcast -MemberDefinition @'
[System.Runtime.InteropServices.DllImport("user32.dll",CharSet=System.Runtime.InteropServices.CharSet.Unicode)]
public static extern uint RegisterWindowMessage(string name);
[System.Runtime.InteropServices.DllImport("user32.dll")]
public static extern bool PostMessage(System.IntPtr hwnd,uint msg,System.IntPtr w,System.IntPtr l);
'@
    }
    $msg = [CuteOS.WinRustBroadcast]::RegisterWindowMessage('WinRustStyleChanged')
    [void][CuteOS.WinRustBroadcast]::PostMessage([IntPtr]0xffff,$msg,[IntPtr]::Zero,[IntPtr]::Zero)
    Write-Output "WinRust theme $Action completed ($Style)."
} finally { if ($held) { $mutex.ReleaseMutex() }; $mutex.Dispose() }
