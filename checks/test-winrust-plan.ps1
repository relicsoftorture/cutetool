param([Parameter(Mandatory=$true)][string]$Controller)
$ErrorActionPreference='Stop'
$root = Join-Path $env:ProgramData 'PUPPYOS'
$marker = Join-Path $root 'winrust-desktop.active'
$before = Test-Path -LiteralPath $marker
$cases = @{
  Prepare = ''
  QuickInstall = 'install topbar --yes'
  Status = 'list'
  FileManager = 'install rust-explorer-app --yes'
  Search = 'install rust-search --yes'
  TaskManager = 'install rtaskmgr-win32 --yes'
  Taskbar = 'install topbar rust-search --yes'
  Desktop = 'install topbar rust-search rust-explorer rtaskmgr-win32 --yes'
  Manage = ''
  RepairLaunch = ''
  Update = 'update all'
  Rollback = 'rollback --yes'
}
foreach ($k in $cases.Keys) {
  $plan = & $Controller -Action $k -Plan | ConvertFrom-Json
  if (($plan.Arguments -join ' ') -ne $cases[$k] -or $plan.Version -ne 'latest-stable') { throw "Wrong command for $k" }
  if ($plan.SuspendCuteShell -ne ($k -in @('QuickInstall','Taskbar','Desktop','Manage'))) { throw "Wrong handoff for $k" }
}
if ((Test-Path -LiteralPath $marker) -ne $before) { throw 'Preview changed handoff marker' }
Write-Host 'WinRust controller plans verified (no installation).'

# The offline fixture exercises the exact release parser used for real installs.
$good = @{tag_name='v0.9.1';draft=$false;prerelease=$false;immutable=$true;assets=@(
    @{name='WinRust.exe';state='uploaded';digest=('sha256:' + ('a' * 64));size=42;browser_download_url='https://github.com/HuhDept/WinRust/releases/download/v0.9.1/WinRust.exe'}
)} | ConvertTo-Json -Depth 5 -Compress
$result = & $Controller -Action Prepare -Plan -ReleaseJson $good | ConvertFrom-Json
if ($result.Release.Version -ne 'v0.9.1' -or $result.Release.Size -ne 42 -or $result.Release.Sha -cne ('A' * 64)) { throw 'Valid release not selected' }
$future = & $Controller -Action Prepare -Plan -ReleaseJson ($good.Replace('v0.9.1','v1.2.3')) | ConvertFrom-Json
if ($future.Release.Version -ne 'v1.2.3') { throw 'Release parser is pinned to old version' }
foreach ($bad in @($good.Replace('"prerelease":false','"prerelease":true'),$good.Replace('"immutable":true','"immutable":false'),$good.Replace('sha256:','md5:'),$good.Replace('https://github.com/HuhDept/WinRust/','https://example.com/'),$good.Replace('"state":"uploaded"','"state":"new"'),$good.Replace('"size":42','"size":0'),$good.Replace('"draft":false','"draft":true'))) {
    $rejected=$false
    try { & $Controller -Action Prepare -Plan -ReleaseJson $bad | Out-Null } catch { $rejected=$true }
    if (!$rejected) { throw 'Unsafe release metadata accepted' }
}
Write-Host 'Latest stable WinRust release validation verified without network or installation.'

$theme = Join-Path (Split-Path -Parent $Controller) 'CuteOS-WinRustTheme.ps1'
$oldLocal = $env:LOCALAPPDATA
$env:LOCALAPPDATA = Join-Path ([IO.Path]::GetTempPath()) ('seaside-' + [guid]::NewGuid().ToString('N'))
try {
$dir = Join-Path $env:LOCALAPPDATA 'CuteOS'
New-Item -ItemType Directory -Path $dir -Force | Out-Null
$defaultPlan = & $theme -Plan | ConvertFrom-Json
if ($defaultPlan.Style -ne 'Seaside' -or $defaultPlan.Settings.'colors.txt' -notmatch '(?m)^bg=09090B$' -or $defaultPlan.Settings.'colors.txt' -notmatch '(?m)^line=392530$') { throw 'Wrong default palette' }
foreach ($name in 'Seaside','Hu Tao','Cappie','Phoenix') {
    $plan = & $theme -Style $name -Plan | ConvertFrom-Json
    if ($plan.Style -ne $name -or $plan.Settings.'bar-opacity.txt' -ne '0' -or
        $plan.Settings.'align-left.txt' -ne '0' -or $plan.Settings.'start-left.txt' -ne '0' -or
        $plan.Settings.'appdata:topbar-no-tray-line.txt' -ne '1' -or $plan.Settings.'style.txt' -ne 'normal' -or @($plan.Themes).Count -ne 4) { throw "Invalid WinRust theme plan: $name" }
    foreach ($key in 'bg','line','hover','active','accent','text','dim') {
        if ($plan.Settings.'colors.txt' -notmatch "(?m)^${key}=[0-9A-F]{6}$") { throw "Missing $key in $name" }
    }
}
$ini = Join-Path $dir 'cuteshell.ini'
Set-Content $ini -Value '[cutetool]','style = Phoenix','[taskbar]','alignment = left'
$plan = & $theme -Plan | ConvertFrom-Json
if ($plan.Style -ne 'Phoenix' -or $plan.Settings.'align-left.txt' -ne '0' -or $plan.Settings.'start-left.txt' -ne '0') { throw 'Legacy left alignment overrode preset' }
Set-Content $ini -Value '[taskbar]','alignment = keep'
$plan = & $theme -Plan | ConvertFrom-Json
if ($plan.Settings.'align-left.txt' -ne '0' -or $plan.Settings.'start-left.txt' -ne '0') { throw 'Legacy keep alignment overrode preset' }
} finally {
    Remove-Item -LiteralPath $env:LOCALAPPDATA -Recurse -Force
    $env:LOCALAPPDATA = $oldLocal
}
# Exercise real file writes/Undo in an isolated temporary ProgramData tree.
$real = $env:ProgramData
$oldPrograms = $env:ProgramW6432
$tmp = Join-Path ([IO.Path]::GetTempPath()) ('cute-theme-test-' + [guid]::NewGuid().ToString('N'))
$oldAppData = $env:APPDATA
try {
    $env:ProgramData = $tmp
    $env:APPDATA = Join-Path $tmp 'AppData'
    New-Item -ItemType Directory -Path $env:APPDATA -Force | Out-Null
    $env:ProgramW6432 = $tmp
    New-Item -ItemType Directory -Path (Join-Path $tmp 'topbar'),(Join-Path $tmp 'PUPPYOS') -Force | Out-Null
    Set-Content -LiteralPath (Join-Path $tmp 'PUPPYOS\winrust-desktop.active') -Value active -Encoding ASCII
    $rejected = $false
    try { & $theme -Style Seaside } catch { $rejected = $_.Exception.Message -like '*Install WinRust taskbar*' }
    if (!$rejected -or (Test-Path (Join-Path $tmp 'WinRust'))) { throw 'Accepted stale handoff marker' }
    New-Item -ItemType File -Path (Join-Path $tmp 'topbar\topbar.exe') | Out-Null
    & $theme -Style Seaside
    foreach ($n in 'gear','search','taskview','network','sound','lang','tray-line') {
        if ((Get-Content -LiteralPath (Join-Path $env:APPDATA "topbar-no-$n.txt") -Raw) -ne '1') { throw "Taskbar item not hidden: $n" }
    }
    foreach ($file in 'topbar-no-clock.txt','topbar-second-no-clock.txt') { if ((Get-Content -LiteralPath (Join-Path $env:APPDATA $file) -Raw) -ne '0') { throw 'Clock hidden' } }
    if ((Get-Content -LiteralPath (Join-Path $env:APPDATA 'topbar-hide-tray-icons.txt') -Raw) -notmatch 'PUPPYTOOL.exe') { throw 'Tray icons not hidden' }
    if (!(Test-Path (Join-Path $tmp 'WinRust\colors.txt'))) { throw 'First theme sync failed' }
    & $theme -Style Seaside
    & $theme -Action Undo
    if ((Test-Path (Join-Path $env:APPDATA 'topbar-no-gear.txt')) -or (Test-Path (Join-Path $env:APPDATA 'topbar-no-tray-line.txt'))) { throw 'Repeated sync lost original undo baseline' }
    $tpath = Join-Path $tmp 'WinRust\themes.txt'
    $original = "Personal`tnormal`t85`tbg=112233;"
    [IO.File]::WriteAllText($tpath,$original)
    & $theme -Style Cappie
    if ((Get-Content -LiteralPath $tpath -Raw) -notmatch 'Personal' -or (Get-Content -LiteralPath $tpath -Raw) -notmatch 'CuteOS - Cappie') { throw 'Saved theme merge failed' }
    if ((Get-Content -LiteralPath (Join-Path $tmp 'WinRust\bar-opacity.txt') -Raw) -ne '0') { throw 'Transparency not applied' }
    & $theme -Action Undo
    if ([IO.File]::ReadAllText($tpath) -cne $original -or (Test-Path (Join-Path $tmp 'WinRust\bar-opacity.txt'))) { throw 'Undo did not restore exact prior state' }
    & $theme -Style Phoenix
    Set-Content -LiteralPath (Join-Path $tmp 'WinRust\bar-opacity.txt') -Value '85' -Encoding ASCII
    $refused = $false
    try { & $theme -Action Undo } catch { $refused = $true }
    if (!$refused) { throw 'Undo overwrote external change' }
} finally { $env:APPDATA = $oldAppData; $env:ProgramData = $real; $env:ProgramW6432 = $oldPrograms; Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue }
Write-Host 'WinRust themes, merging, rollback and external-change guard verified.'

$deps=Join-Path (Split-Path -Parent $Controller) 'PUPPYTOOL-Dependencies.ps1'
$normal = & $deps -Plan | ConvertFrom-Json
$setup = & $deps -Plan -AutoWinRust -Scheduled | ConvertFrom-Json
$helper = & $deps -Plan -Action RunPythonHelper -Helper TransferLikes.py | ConvertFrom-Json
if ($normal.ChangesShell -or !$setup.ChangesShell -or !$setup.Scheduled -or $helper.ChangesShell) { throw 'Wrong dependency automation scope' }
if ($normal.RuntimeUrls.x64 -ne 'https://aka.ms/vc14/vc_redist.x64.exe' -or $normal.RuntimeUrls.x86 -ne 'https://aka.ms/vc14/vc_redist.x86.exe' -or $helper.PythonUrl -notlike 'https://www.python.org/ftp/python/*-amd64.exe') { throw 'Unexpected installer source' }
if ((Test-Path -LiteralPath $marker) -ne $before) { throw 'Dependency preview changed handoff marker' }
Write-Host 'Dependency preparation and fresh-install automation plans verified.'

$repair=Join-Path (Split-Path -Parent $Controller) 'PUPPYTOOL-Repair.ps1'
$baseline=Join-Path (Split-Path -Parent $Controller) 'CuteOS-RepairBaseline.ps1'
$plan=& $repair -Plan | ConvertFrom-Json
if ($plan.Registry -lt 300 -or $plan.Services -lt 10 -or $plan.Tasks -lt 10 -or $plan.DestructiveSetup) {throw 'Unexpected repair scope'}
& $baseline -Action SelfTest
Write-Host 'Repair catalog, typed registry write and guarded undo verified.'

# RustyFiles: verify installed-edition preset without real install or shell registration.
$toolScript = Join-Path (Split-Path -Parent $Controller) 'PUPPYTOOL-Tools.ps1'
$tokens=$null; $errors=$null
$ast=[System.Management.Automation.Language.Parser]::ParseFile($toolScript,[ref]$tokens,[ref]$errors)
if ($errors.Count) { throw ('Tools script syntax: ' + ($errors -join '; ')) }
$def=$ast.Find({param($n) $n -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -eq 'Initialize-RustyFiles'},$true)
if (!$def) { throw 'Missing RustyFiles preset' }
. ([scriptblock]::Create($def.Extent.Text))
$rfTemp=Join-Path ([IO.Path]::GetTempPath()) ('cute-rf-' + [guid]::NewGuid().ToString('N'))
try {
    $conf=Join-Path $rfTemp 'settings.toml'
    Initialize-RustyFiles $conf 26100
    $actual=Get-Content -LiteralPath $conf -Raw
    foreach ($line in 'theme = "dark"','backdrop = "glass"','accent_color = "#F29BAF"','dock_enabled = false','catch_explorer_windows = false','shell_win_key = false','hg_freeze_behind = true','run_in_background = false','quick_setup_closed = false') {
        if ($actual -notmatch [regex]::Escape($line)) { throw "Missing RustyFiles preset: $line" }
    }
    [IO.File]::AppendAllText($conf,'# user setting')
    Initialize-RustyFiles $conf 26300
    if ((Get-Content -LiteralPath $conf -Raw) -notmatch '# user setting') { throw 'Existing RustyFiles config overwritten' }
    $newConf=Join-Path $rfTemp 'new-settings.toml'
    Initialize-RustyFiles $newConf 26300
    if ((Get-Content -LiteralPath $newConf -Raw) -notmatch 'run_in_background = true') { throw 'New-build Win+E support needs background mode' }
} finally { Remove-Item -LiteralPath $rfTemp -Recurse -Force -ErrorAction SilentlyContinue }
Write-Host 'RustyFiles installed-edition glass preset and non-destructive config handling verified.'
