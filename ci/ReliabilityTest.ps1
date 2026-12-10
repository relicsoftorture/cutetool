# CI only (3.40.49), Windows PowerShell 5.1 as on the user's PC: backup format 1 (manifest, hashes, hardware read live),
# restore with preview/selection, damaged backups refused, a failing restore rolled back, old-format backups, power
# plans exported + imported for real, the merge-safe config writer, and the Windows version lock ownership rules.
$ErrorActionPreference = 'Stop'
$fail = 0
function Check($ok, $what) { if ($ok) { Write-Host ('ok   ' + $what) } else { Write-Host ('FAIL ' + $what); $script:fail++ } }
$repo = Split-Path $PSScriptRoot
$root = Join-Path $env:TEMP ('pt-rel-' + [guid]::NewGuid().ToString('N'))
$env:PUPPYOS_TEST_ROOT = $root
New-Item -ItemType Directory -Path (Join-Path $root 'PUPPYTOOL') -Force | Out-Null
. (Join-Path $repo 'PUPPYTOOL\PUPPYTOOL-Common.ps1')
Check ($PT.Root -eq $root -and $PT.Config -eq (Join-Path $root 'puppytool.json')) 'test root used'
$bs = Join-Path $repo 'PUPPYTOOL\PUPPYTOOL-Backup.ps1'
$base = Join-Path $root 'backups'
function RunB([string[]]$a) { & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $bs @a | Out-Host; return $LASTEXITCODE }

# ---- config writer keeps keys it doesn't know
Set-Content $PT.Config '{"mode":"Desktop","musicEq":false,"dock":true,"trinityDir":"D:\\x","core0Owned":true}'
$c = PT-ReadConfig; $c.mode = 'LowLatency'; PT-WriteConfig $c
$j = Get-Content $PT.Config -Raw | ConvertFrom-Json
Check ($j.mode -eq 'LowLatency' -and $j.musicEq -eq $false -and $j.trinityDir -eq 'D:\x' -and $j.core0Owned -eq $true) 'config: PS write keeps CuteTool-only keys'
Check ((Get-Content ($PT.Config + '.bak') -Raw | ConvertFrom-Json).mode -eq 'Desktop') 'config: PS write keeps .bak'
Set-Content $PT.Config '{"mode":'
PT-WriteConfig @{ windowsPin = 'off' }
$j = Get-Content $PT.Config -Raw | ConvertFrom-Json
Check ($j.windowsPin -eq 'off' -and $j.trinityDir -eq 'D:\x') 'config: damaged file -> merged from .bak'
Check ((Test-Path ($PT.Config + '.damaged')) -and ((Get-Content ($PT.Config + '.bak') -Raw | ConvertFrom-Json).mode -eq 'Desktop')) 'config: damaged file set aside, good .bak kept'

# ---- live state to back up
Set-Content $PT.Config '{"mode":"Auto","windowsPin":"installed"}'
Set-Content (Join-Path $root 'hardware-hub.json') '{"State":"validated","Core":100}'
Set-Content (Join-Path $root 'rawaccel-settings.json') '{"curve":"puppy"}'
Set-Content (Join-Path $root 'check.txt') 'report'
& powercfg.exe /duplicatescheme SCHEME_BALANCED $PT.LowGuid | Out-Null
& powercfg.exe /changename $PT.LowGuid 'CuteOS Test Plan' | Out-Null
Check (PT-PlanExists $PT.LowGuid) 'test power plan created'

Check ((RunB @('-Backup', '-Base', $base, '-Yes', '-Categories', 'settings,hub,rawaccel,powerplans,logs')) -eq 0) 'backup runs'
$b = Get-ChildItem $base -Directory | Select-Object -First 1
$m = Get-Content (Join-Path $b.FullName 'manifest.json') -Raw | ConvertFrom-Json
Check ($m.format -eq 1 -and $m.cutetool -eq (Get-Content (Join-Path $repo 'PUPPYTOOL\version.txt') -Raw).Trim()) 'manifest: format + CuteTool version'
Check ([string]$m.hardware.cpu -ne '' -and [string]$m.hardware.build -ne '') ('manifest: hardware read live (' + $m.hardware.cpu + ', build ' + $m.hardware.build + ')')
$paths = @($m.files | ForEach-Object { $_.path })
foreach ($p in 'settings\puppytool.json', 'hub\hardware-hub.json', 'rawaccel\rawaccel-settings.json', 'powerplans\cuteos-lowlatency.pow', 'logs\check.txt') { Check ($paths -contains $p) ('manifest lists ' + $p) }
Check (@($m.files | Where-Object { $_.sha256 -notmatch '^[0-9a-f]{64}$' }).Count -eq 0) 'manifest: every file has a SHA-256'
Check ((Get-Content (Join-Path $b.FullName 'manifest.json') -Raw) -notmatch 'Z790|14700|Patriot') 'manifest: no hard-coded hardware'

# ---- change everything, then restore 3 categories
Set-Content $PT.Config '{"mode":"Changed"}'
Set-Content (Join-Path $root 'hardware-hub.json') '{"State":"changed"}'
Set-Content (Join-Path $root 'rawaccel-settings.json') '{"curve":"changed"}'
& powercfg.exe /changename $PT.LowGuid 'Changed Plan' | Out-Null
Check ((RunB @('-Restore', '-Base', $base, '-Pick', $b.Name, '-Categories', 'settings,hub,powerplans', '-Yes', '-NoApply')) -eq 0) 'restore runs'
Check ((Get-Content $PT.Config -Raw | ConvertFrom-Json).mode -eq 'Auto') 'restore: settings back'
Check ((Get-Content (Join-Path $root 'hardware-hub.json') -Raw) -match 'validated') 'restore: hub state back'
Check ((Get-Content (Join-Path $root 'rawaccel-settings.json') -Raw) -match 'changed') 'restore: unselected category untouched'
Check (((& powercfg.exe /list) -match [regex]::Escape($PT.LowGuid)) -match 'CuteOS Test Plan') 'restore: power plan imported back (name restored)'
$snap = Get-ChildItem $base -Directory -Filter '_pre-restore-*' | Select-Object -First 1
Check ($snap -and ((Get-Content (Join-Path $snap.FullName 'settings\puppytool.json') -Raw) -match 'Changed')) 'restore: pre-restore snapshot holds the replaced state'

# ---- damaged backup: that category is refused
Add-Content (Join-Path $b.FullName 'settings\puppytool.json') ' '
Set-Content $PT.Config '{"mode":"Mine"}'
Check ((RunB @('-Restore', '-Base', $base, '-Pick', $b.Name, '-Categories', 'settings', '-Yes', '-NoApply')) -ne 0) 'damaged file: restore refuses the category'
Check ((Get-Content $PT.Config -Raw | ConvertFrom-Json).mode -eq 'Mine') 'damaged file: live settings untouched'

# ---- failure mid-restore: settings restored first, hub locked -> everything rolled back
$b2 = Join-Path $base '2099-01-01_000000'
Check ((RunB @('-Backup', '-Base', $base, '-Yes', '-Categories', 'settings,hub')) -eq 0) 'second backup'
Rename-Item -LiteralPath (Get-ChildItem $base -Directory | Where-Object { $_.Name -notlike '_*' -and $_.Name -ne $b.Name } | Select-Object -First 1).FullName -NewName (Split-Path $b2 -Leaf)
Set-Content $PT.Config '{"mode":"BeforeFail"}'
# a file in use: the current state can't be saved first -> nothing is touched
$lock = [IO.File]::Open((Join-Path $root 'hardware-hub.json'), 'Open', 'ReadWrite', 'None')
try { $rc = RunB @('-Restore', '-Base', $base, '-Pick', '2099-01-01_000000', '-Categories', 'settings,hub', '-Yes', '-NoApply') } finally { $lock.Close() }
Check ($rc -eq 2 -and (Get-Content $PT.Config -Raw | ConvertFrom-Json).mode -eq 'BeforeFail') ('file in use: restore not started, settings untouched (exit ' + $rc + ')')
# readable but not writable: settings are restored first, the hub write fails -> settings rolled back
$hf = Join-Path $root 'hardware-hub.json'
$acl = Get-Acl $hf; $deny = New-Object Security.AccessControl.FileSystemAccessRule('Everyone', 'Write, Delete', 'Deny'); $acl.AddAccessRule($deny); Set-Acl $hf $acl
try { $rc = RunB @('-Restore', '-Base', $base, '-Pick', '2099-01-01_000000', '-Categories', 'settings,hub', '-Yes', '-NoApply') }
finally { $acl = Get-Acl $hf; [void]$acl.RemoveAccessRule($deny); Set-Acl $hf $acl }
Check ($rc -eq 2) ('failing restore reports failure (exit ' + $rc + ')')
Check ((Get-Content $PT.Config -Raw | ConvertFrom-Json).mode -eq 'BeforeFail') 'failing restore: settings rolled back'

# ---- old backup format (no manifest)
$old = Join-Path $base '2020-01-01_0000'
New-Item -ItemType Directory -Path (Join-Path $old 'PUPPYOS'), (Join-Path $old 'RawAccel') -Force | Out-Null
Set-Content (Join-Path $old 'PUPPYOS\puppytool.json') '{"mode":"Legacy"}'
Set-Content (Join-Path $old 'RawAccel\rawaccel-settings.json') '{"curve":"legacy"}'
Check ((RunB @('-Restore', '-Base', $base, '-Pick', '2020-01-01_0000', '-Categories', 'settings,rawaccel', '-Yes', '-NoApply')) -eq 0) 'old format: restore runs'
Check ((Get-Content $PT.Config -Raw | ConvertFrom-Json).mode -eq 'Legacy' -and (Get-Content (Join-Path $root 'rawaccel-settings.json') -Raw) -match 'legacy') 'old format: settings + Raw Accel restored'
& powercfg.exe /delete $PT.LowGuid | Out-Null

# ---- Windows version lock
$wu = 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate'
$cur = [string](Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion').DisplayVersion
Write-Host ('runner DisplayVersion: ' + $cur)
foreach ($n in 'TargetReleaseVersion', 'ProductVersion', 'TargetReleaseVersionInfo') { Remove-ItemProperty -Path $wu -Name $n -ErrorAction SilentlyContinue }
function Tri { [string](Get-ItemProperty $wu -ErrorAction SilentlyContinue).TargetReleaseVersionInfo }
$log = { param($x) Write-Host ('     ' + $x) }
PT-WriteConfig @{ windowsPin = 'installed' }; PT-FeaturePin $log
if ($cur -match '^\d\dH[12]$') {
    Check ((Tri) -eq $cur) 'lock: installed version'
    Set-ItemProperty $wu TargetReleaseVersionInfo '22H1'; PT-FeaturePin $log
    Check ((Tri) -eq '22H1') 'lock: a value CuteTool did not set is left alone'
    Set-ItemProperty $wu TargetReleaseVersionInfo '23H2'; Remove-Item (Join-Path $root 'feature-pin.txt'); PT-FeaturePin $log
    Check ((Tri) -eq $cur -or $cur -eq '23H2') 'lock: the old fixed 23H2 (pre-3.40.49) is replaced by the installed version'
    PT-WriteConfig @{ windowsPin = '20H2' }; PT-FeaturePin $log
    Check ((Tri) -eq $cur) 'lock: a version older than the installed one is not used'
    PT-WriteConfig @{ windowsPin = 'off' }; PT-FeaturePin $log
    Check ((Tri) -eq '' -and -not (Test-Path (Join-Path $root 'feature-pin.txt'))) 'lock: off removes CuteTool''s own lock'
} else { Write-Host ('lock tests skipped: runner has no NNHn DisplayVersion (' + $cur + ')') }
foreach ($n in 'TargetReleaseVersion', 'ProductVersion', 'TargetReleaseVersionInfo') { Remove-ItemProperty -Path $wu -Name $n -ErrorAction SilentlyContinue }

Remove-Item $root -Recurse -Force -ErrorAction SilentlyContinue
if ($fail) { Write-Host "$fail FAILED"; exit 1 }
Write-Host 'BACKUP + CONFIG + VERSION LOCK OK'
