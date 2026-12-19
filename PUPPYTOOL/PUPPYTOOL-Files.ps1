<#
    PUPPYTOOL-Files.ps1 - the CuteOS file manager look: the open-source Files app (files.community, MIT)
    in the CuteOS colours.

    -Action Install  install Files if it is missing, apply the CuteOS colours, make Files the default
                     file manager (folders and Win+E). -SkipDefault keeps File Explorer as the default.
            Theme    only (re)apply the CuteOS colours
            Default  make Files the default for folders and Win+E
            Revert   File Explorer is the default again (Files stays installed)
            Status   prints what is installed / default / themed

    How it works (read from the Files source, MIT):
      - colours: Files keeps its look in <package>\LocalState\settings\user_settings.json (flat JSON,
        keys AppTheme*Color). Only those keys are changed, the rest of the file is left as it is,
        and a copy is kept once as user_settings.json.cuteos.bak.
      - default file manager: the same per-user (HKCU) registry change as Files > Settings > Advanced >
        "Set Files as the default file manager". If Files is uninstalled, Files' own launcher puts
        File Explorer back. Never touches system files, services or a game.
    Install source: the official Files sideload installer (cdn.files.community), then winget
    (FilesCommunity.Files) if that fails. Needs internet; a failure is logged and nothing else changes.
    Log: C:\ProgramData\PUPPYOS\files-app.log
#>
param(
    [ValidateSet('Install', 'Theme', 'Default', 'Revert', 'Status')][string]$Action = 'Install',
    [switch]$SkipDefault,
    [switch]$Playbook   # run by the CuteOS playbook: always exit 0 so a failed download never stops the install
)
$ErrorActionPreference = 'Continue'
. (Join-Path $PSScriptRoot 'PUPPYTOOL-Common.ps1')
function L($m) { PT-Log 'files-app.log' $m }
function Done([int]$code) { if ($Playbook) { exit 0 } else { exit $code } }
L ("===== PUPPYTOOL Files ({0}) =====" -f $Action)

# CuteTool palette: Bg #09080E, Card #12101B, Panel #1F1C2B. The accent (lavender/pink) comes from the
# Windows accent colour that CuteOS sets - Files uses it for selection, the active drive bar and buttons.
$Colours = [ordered]@{
    AppThemeMode                            = 'Dark'
    AppThemeBackgroundColor                 = '#FF09080E'
    AppThemeAddressBarBackgroundColor       = '#FF12101B'
    AppThemeToolbarBackgroundColor          = '#FF12101B'
    AppThemeSidebarBackgroundColor          = '#FF0D0B14'
    AppThemeFileAreaBackgroundColor         = '#FF0F0D18'
    AppThemeFileAreaSecondaryBackgroundColor = '#FF1F1C2B'
    AppThemeInfoPaneBackgroundColor         = '#FF12101B'
}
# Files starts with a tray icon by default (it keeps a background process). Off = nothing resident after you
# close the window. (UNVERIFIED here: whether Files then exits its background process completely.)
# CuteOS runs with UAC off, so every program counts as 'administrator' and Files shows its 'running as administrator /
# no drag and drop' notice on every start. That limit is inside Files (it turns drag and drop off for an administrator
# token) and cannot be changed from outside without turning UAC on, so the notice is only hidden here.
$Switches = [ordered]@{ ShowSystemTrayIcon = 'false'; ShowRunningAsAdminPrompt = 'false' }

function Get-FilesPkg {
    foreach ($n in 'Files', 'FilesStable', '49306atecsolution.FilesUWP') {
        $p = Get-AppxPackage -Name $n -ErrorAction SilentlyContinue | Sort-Object { [version]$_.Version } -Descending | Select-Object -First 1
        if ($p) { return $p }
    }
    return $null
}

function Install-Files {
    $url = 'https://cdn.files.community/files/stable/Files.Package.appinstaller'
    try { Add-AppxPackage -AppInstallerFile $url -ErrorAction Stop; L 'installed Files from the official sideload installer' }
    catch { L ('official installer failed: ' + $_.Exception.Message) }
    if (-not (Get-FilesPkg)) {
        $wg = Get-Command winget.exe -ErrorAction SilentlyContinue
        if ($wg) {
            L 'trying winget (FilesCommunity.Files)'
            & $wg.Source install -e --id FilesCommunity.Files --source winget --silent --accept-package-agreements --accept-source-agreements 2>&1 | ForEach-Object { L ('winget: ' + $_) }
        } else { L 'winget is not available on this PC' }
    }
    return [bool](Get-FilesPkg)
}

function Set-FilesTheme($pkg) {
    $dir = Join-Path $env:LOCALAPPDATA ('Packages\{0}\LocalState\settings' -f $pkg.PackageFamilyName)
    New-Item -ItemType Directory -Force -Path $dir | Out-Null
    $file = Join-Path $dir 'user_settings.json'
    $text = ''
    if (Test-Path -LiteralPath $file) {
        $text = [IO.File]::ReadAllText($file).TrimStart([char]0xFEFF)
        if ($text.Trim().Length -gt 0) {
            try { $null = $text | ConvertFrom-Json -ErrorAction Stop } catch { L ('user_settings.json is not valid JSON, left alone: ' + $_.Exception.Message); return $false }
        }
        $bak = $file + '.cuteos.bak'
        if (-not (Test-Path -LiteralPath $bak)) { Copy-Item -LiteralPath $file -Destination $bak -ErrorAction SilentlyContinue }
    }
    if ($text.Trim().Length -eq 0) { $text = '{ }' }
    $add = New-Object System.Collections.Generic.List[string]
    $all = [ordered]@{}
    foreach ($k in $Colours.Keys)  { $all[$k] = '"' + $Colours[$k] + '"' }
    foreach ($k in $Switches.Keys) { $all[$k] = $Switches[$k] }
    foreach ($k in $all.Keys) {
        $pat = '("' + [regex]::Escape($k) + '"\s*:\s*)("[^"]*"|true|false)'
        if ($text -match $pat) { $text = [regex]::Replace($text, $pat, { param($m) $m.Groups[1].Value + $all[$k] }) }
        else { $add.Add('"' + $k + '": ' + $all[$k]) }
    }
    if ($add.Count -gt 0) {
        $i = $text.LastIndexOf('}')
        $before = $text.Substring(0, $i).TrimEnd()
        $comma = if ($before.EndsWith('{')) { '' } else { ',' }
        $text = $before + $comma + "`r`n  " + ($add -join ",`r`n  ") + "`r`n}"
    }
    try { $null = $text | ConvertFrom-Json -ErrorAction Stop } catch { L ('result would not be valid JSON, nothing written: ' + $_.Exception.Message); return $false }
    [IO.File]::WriteAllText($file, $text, (New-Object System.Text.UTF8Encoding($false)))
    L ('CuteOS colours written to ' + $file)
    return $true
}

function Set-FilesDefault($pkg) {
    $src = Join-Path $pkg.InstallLocation 'Assets\FilesOpenDialog'
    $dest = Join-Path $env:LOCALAPPDATA 'Files'
    if (-not (Test-Path -LiteralPath $src)) { L ('Files launcher files not found in ' + $src); return $false }
    New-Item -ItemType Directory -Force -Path $dest | Out-Null
    try { Copy-Item -Path (Join-Path $src '*') -Destination $dest -Recurse -Force -ErrorAction Stop } catch { L ('could not copy the Files launcher: ' + $_.Exception.Message); return $false }
    $launcher = Join-Path $dest 'Files.App.Launcher.exe'
    if (-not (Test-Path -LiteralPath $launcher)) { L 'Files.App.Launcher.exe is missing - default not changed'; return $false }
    Set-Content -LiteralPath (Join-Path $dest 'Branch.txt') -Value 'files-stable' -Encoding UTF8
    $cmd = '"%LOCALAPPDATA%\Files\Files.App.Launcher.exe" "%1"'
    $cmdNew = '"%LOCALAPPDATA%\Files\Files.App.Launcher.exe"'
    $cu = [Microsoft.Win32.Registry]::CurrentUser
    foreach ($sub in 'SOFTWARE\Classes\Folder\shell\open\command', 'SOFTWARE\Classes\Folder\shell\explore\command') {
        $k = $cu.CreateSubKey($sub); $k.SetValue('', $cmd, [Microsoft.Win32.RegistryValueKind]::ExpandString); $k.SetValue('DelegateExecute', '', [Microsoft.Win32.RegistryValueKind]::String); $k.Close()
    }
    $k = $cu.CreateSubKey('SOFTWARE\Classes\CLSID\{52205fd8-5dfb-447d-801a-d0b52f2e83e1}\shell\opennewwindow\command')
    $k.SetValue('', $cmdNew, [Microsoft.Win32.RegistryValueKind]::ExpandString); $k.SetValue('DelegateExecute', '', [Microsoft.Win32.RegistryValueKind]::String); $k.Close()
    L 'Files is now the default file manager (folders and Win+E)'
    return $true
}

function Clear-FilesDefault {
    $cu = [Microsoft.Win32.Registry]::CurrentUser
    foreach ($sub in 'SOFTWARE\Classes\Folder\shell\open\command', 'SOFTWARE\Classes\Folder\shell\explore\command', 'SOFTWARE\Classes\CLSID\{52205fd8-5dfb-447d-801a-d0b52f2e83e1}') { $cu.DeleteSubKeyTree($sub, $false) }
    Remove-Item -LiteralPath (Join-Path $env:LOCALAPPDATA 'Files') -Recurse -Force -ErrorAction SilentlyContinue
    L 'File Explorer is the default file manager again'
}

function Test-FilesDefault {
    $v = (Get-ItemProperty -Path 'HKCU:\SOFTWARE\Classes\Folder\shell\open\command' -ErrorAction SilentlyContinue).'(default)'
    return ([string]$v) -like '*Files.App.Launcher.exe*'
}

$pkg = Get-FilesPkg
switch ($Action) {
    'Status' {
        L ('installed: ' + $(if ($pkg) { $pkg.Version } else { 'no' }))
        L ('default file manager: ' + $(if (Test-FilesDefault) { 'Files' } else { 'File Explorer' }))
        Done 0
    }
    'Revert' { Clear-FilesDefault; Done 0 }
    'Install' {
        if (-not $pkg) { if (-not (Install-Files)) { L 'Files could not be installed - File Explorer stays as it is'; Done 1 } ; $pkg = Get-FilesPkg }
        else { L ('Files {0} is already installed' -f $pkg.Version) }
    }
}
if (-not $pkg) { L 'Files is not installed - run "Files app, CuteOS look" in CuteTool first'; Done 1 }
$ok = Set-FilesTheme $pkg
if ($Action -eq 'Default' -or ($Action -eq 'Install' -and -not $SkipDefault)) { if (-not (Set-FilesDefault $pkg)) { $ok = $false } }
if (-not $ok) { Done 1 }
L 'done - if Files is open, close and reopen it to see the colours'
Done 0
