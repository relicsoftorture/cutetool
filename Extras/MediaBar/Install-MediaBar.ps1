<#
    Install-MediaBar.ps1 - PUPPYOS

    Installs the PUPPYOS Media Bar (PUPPYOS-MediaBar.ps1): a fully transparent media player in the
    middle of the taskbar. Replaces the Windhawk media mods, which are removed here if present
    (Windhawk itself is left installed; uninstall it from Settings > Apps if you don't use it).

      - copies PUPPYOS-MediaBar.ps1 + .vbs to C:\ProgramData\PUPPYOS
      - all-users Startup shortcut "PUPPYOS Media Bar" (wscript -> hidden PowerShell)
      - starts it right away when run by a signed-in user (not during the AME install)

    Log: C:\ProgramData\PUPPYOS\media-bar.log
#>
$ErrorActionPreference = 'Continue'
$Root = Join-Path $env:ProgramData 'PUPPYOS'
if (-not (Test-Path $Root)) { New-Item -ItemType Directory -Path $Root -Force | Out-Null }
$LogPath = Join-Path $Root 'media-bar.log'
function Log([string]$m) {
    $line = '{0}  {1}' -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'), $m
    Write-Host $line
    try { Add-Content -LiteralPath $LogPath -Value $line -Encoding UTF8 } catch { }
}
Log '===== Install-MediaBar ====='

foreach ($f in 'PUPPYOS-MediaBar.ps1', 'PUPPYOS-MediaBar.vbs') {
    $src = Join-Path $PSScriptRoot $f
    if (-not (Test-Path $src)) { Log "missing $src - not installed"; exit 0 }
    Copy-Item -LiteralPath $src -Destination (Join-Path $Root $f) -Force
}
Log 'files copied'

# Windhawk media mods off the taskbar (only one player)
$cli = Join-Path $env:ProgramFiles 'Windhawk\windhawk-cli.exe'
if (Test-Path $cli) {
    foreach ($m in 'local@puppyos-media-bar', 'taskbar-music-lounge', 'island-media-controls', 'taskbar-fluent-media-player') {
        $out = & $cli --yes mod remove $m 2>&1
        Log ("windhawk mod remove {0}: exit {1}" -f $m, $LASTEXITCODE)
    }
}

try {
    $startup = Join-Path $env:ProgramData 'Microsoft\Windows\Start Menu\Programs\StartUp'
    $w = New-Object -ComObject WScript.Shell
    $l = $w.CreateShortcut((Join-Path $startup 'PUPPYOS Media Bar.lnk'))
    $l.TargetPath = Join-Path $env:SystemRoot 'System32\wscript.exe'
    $l.Arguments = '"' + (Join-Path $Root 'PUPPYOS-MediaBar.vbs') + '"'
    $l.WorkingDirectory = $Root
    $l.Description = 'PUPPYOS Media Bar - transparent media player in the middle of the taskbar'
    $l.Save()
    Log 'Startup shortcut created (all users)'
} catch { Log ('shortcut failed: ' + $_.Exception.Message) }

if ($env:USERNAME -notlike '*$') {
    # restart it so a reinstall picks up the new version
    Get-CimInstance Win32_Process -Filter "Name='powershell.exe'" -ErrorAction SilentlyContinue |
        Where-Object { $_.CommandLine -like '*PUPPYOS-MediaBar.ps1*' } |
        ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
    Start-Sleep -Milliseconds 500
    Start-Process -FilePath (Join-Path $env:SystemRoot 'System32\wscript.exe') -ArgumentList ('"' + (Join-Path $Root 'PUPPYOS-MediaBar.vbs') + '"')
    Log 'started'
} else { Log 'install-time run - it starts at the next sign-in' }
exit 0
