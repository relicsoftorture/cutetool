<#
    PUPPYTOOL-Backup.ps1 -Backup | -Restore   (3.40.49: backup format 1)
    Backup: Documents\CuteOS Backup\<date>\ with manifest.json - format version, CuteTool version, Windows build, the
    hardware it was made on (read live, plus the Hardware Hub's last scan) and a SHA-256 for every file.
      restorable : settings (puppytool.json), hub (Hardware Hub + RAM tuner state), rawaccel, afterburner, powerplans
      kept only  : nvidia (.nip base profile), bios (SCEWIN NVRAM export), logs (reports)
    Restore: pick a backup -> every file is checked against its hash -> preview of what changes -> pick categories ->
    confirm -> the current state of those categories is saved first (_pre-restore-<date>) -> restore. If a category
    fails, everything already restored is put back from that snapshot.
    Old backups (before 3.40.49, no manifest) restore Raw Accel, Afterburner and settings, without hash checks.
    Keeps the 10 newest backups (pre-restore snapshots: the 3 newest).
    Test switches (CI): -Base <folder> -Pick <backup name> -Categories a,b -Yes (no questions) -NoApply (no Raw Accel apply, Afterburner or CuteTool restart)
#>
param([switch]$Backup, [switch]$Restore, [string]$Base = '', [string]$Pick = '', [string[]]$Categories = @(),
      [switch]$Yes, [switch]$NoApply)
$ErrorActionPreference = 'Continue'
. (Join-Path $PSScriptRoot 'PUPPYTOOL-Common.ps1')
function L($m) { PT-Log 'backup.log' $m }
# powershell -File passes "a,b" as one string - split it here
$Categories = @($Categories | ForEach-Object { $_ -split '[,\s]+' } | Where-Object { $_ })
if (-not $Base) { $Base = Join-Path ([Environment]::GetFolderPath('MyDocuments')) 'CuteOS Backup' }
New-Item -ItemType Directory -Path $Base -Force | Out-Null
$ra = Join-Path $env:ProgramFiles 'RawAccel'
$abDir = Join-Path ${env:ProgramFiles(x86)} 'MSI Afterburner'
$FORMAT = 1
$Restorable = @('settings', 'hub', 'rawaccel', 'afterburner', 'powerplans')
$Labels = @{ settings = 'CuteTool settings'; hub = 'Hardware Hub + RAM tuner state'; rawaccel = 'Raw Accel curves'
    afterburner = 'MSI Afterburner profiles (GPU tune, fan curve)'; powerplans = 'CuteOS power plans'
    nvidia = 'NVIDIA base profile (.nip)'; bios = 'hidden BIOS settings (SCEWIN export)'; logs = 'reports and logs' }

# what each category holds: live path -> path inside the backup (folders are copied whole)
function Get-Items {
    $i = @(
        @{ Cat = 'settings'; Live = $PT.Config; Rel = 'settings\puppytool.json' },
        @{ Cat = 'hub'; Live = (Join-Path $PT.Root 'hardware-hub.json'); Rel = 'hub\hardware-hub.json' },
        @{ Cat = 'hub'; Live = (Join-Path $PT.Root 'ram-tuner.json'); Rel = 'hub\ram-tuner.json' },
        @{ Cat = 'rawaccel'; Live = (Join-Path $PT.Root 'rawaccel-settings.json'); Rel = 'rawaccel\rawaccel-settings.json' },
        @{ Cat = 'rawaccel'; Live = (Join-Path $ra 'settings.json'); Rel = 'rawaccel\settings.json' },
        @{ Cat = 'afterburner'; Live = (Join-Path $abDir 'Profiles'); Rel = 'afterburner\Profiles' },
        @{ Cat = 'nvidia'; Live = (Join-Path $PT.Root 'PUPPYOS-Base.nip'); Rel = 'nvidia\PUPPYOS-Base.nip' },
        @{ Cat = 'logs'; Live = (Join-Path $PT.Root 'check.txt'); Rel = 'logs\check.txt' },
        @{ Cat = 'logs'; Live = (Join-Path $PT.Root 'mtu.log'); Rel = 'logs\mtu.log' },
        @{ Cat = 'logs'; Live = (Join-Path $PT.Root 'rawaccel-apply.log'); Rel = 'logs\rawaccel-apply.log' },
        @{ Cat = 'logs'; Live = (Join-Path ([Environment]::GetFolderPath('Desktop')) 'PUPPYOS-tuning-info.txt'); Rel = 'logs\PUPPYOS-tuning-info.txt' },
        @{ Cat = 'logs'; Live = (Join-Path $PT.Root 'bios'); Rel = 'logs\hub-bios' }
    )
    $alt = Join-Path $env:PUBLIC 'Desktop\CuteOS Manual\RawAccel\Alternatives'
    if (Test-Path $alt) { $i += @{ Cat = 'rawaccel'; Live = $alt; Rel = 'rawaccel\Alternatives'; NoRestore = $true } }
    return $i
}
$Plans = @(@{ Guid = $PT.LowGuid; File = 'powerplans\cuteos-lowlatency.pow' })

function Hash($f) { (Get-FileHash -LiteralPath $f -Algorithm SHA256).Hash.ToLower() }
function RelUnder($root, $full) { $full.Substring($root.TrimEnd('\').Length + 1) }

# hardware the backup was made on: always read live (CIM), plus the Hardware Hub's last scan when there is one
function Get-Hardware {
    $h = [ordered]@{}
    try {
        $os = Get-CimInstance Win32_OperatingSystem -ErrorAction Stop
        $cv = Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion' -ErrorAction SilentlyContinue
        $h.os = $os.Caption; $h.displayVersion = [string]$cv.DisplayVersion; $h.build = '{0}.{1}' -f $os.BuildNumber, $cv.UBR
        $h.cpu = ((Get-CimInstance Win32_Processor | Select-Object -First 1).Name -replace '\s+', ' ').Trim()
        $bb = Get-CimInstance Win32_BaseBoard | Select-Object -First 1; $h.board = ('{0} {1}' -f $bb.Manufacturer, $bb.Product).Trim()
        $bi = Get-CimInstance Win32_BIOS | Select-Object -First 1; $h.bios = [string]$bi.SMBIOSBIOSVersion
        $h.gpu = @(Get-CimInstance Win32_VideoController | Where-Object { $_.PNPDeviceID -like 'PCI\*' } | ForEach-Object { $_.Name })
        $h.ram = @(Get-CimInstance Win32_PhysicalMemory | ForEach-Object { '{0} {1} {2} GB {3} MT/s' -f $_.DeviceLocator, ([string]$_.PartNumber).Trim(), [math]::Round($_.Capacity / 1GB), $_.ConfiguredClockSpeed })
    } catch { $h.error = $_.Exception.Message }
    $sum = Join-Path $PT.Root 'hardware-summary.json'
    if (Test-Path $sum) { try { $h.hub = Get-Content $sum -Raw | ConvertFrom-Json } catch { } }
    return $h
}

# copies the given categories into $dst and writes its manifest; returns the manifest
function New-Backup($dst, [string[]]$cats, [string]$kind) {
    New-Item -ItemType Directory -Path $dst -Force | Out-Null
    $files = New-Object System.Collections.ArrayList
    $present = @{}; $failed = @()
    foreach ($it in (Get-Items)) {
        if ($cats -notcontains $it.Cat) { continue }
        $target = Join-Path $dst $it.Rel
        if (Test-Path -LiteralPath $it.Live -PathType Container) {
            New-Item -ItemType Directory -Path (Split-Path $target) -Force | Out-Null
            try { Copy-Item -LiteralPath $it.Live -Destination $target -Recurse -Force -ErrorAction Stop } catch { $failed += $it.Rel; L ('could not back up {0}: {1}' -f $it.Live, $_.Exception.Message); continue }
        } elseif (Test-Path -LiteralPath $it.Live) {
            New-Item -ItemType Directory -Path (Split-Path $target) -Force | Out-Null
            try { Copy-Item -LiteralPath $it.Live -Destination $target -Force -ErrorAction Stop } catch { $failed += $it.Rel; L ('could not back up {0}: {1}' -f $it.Live, $_.Exception.Message); continue }
        } else { if (-not $present.ContainsKey($it.Rel)) { $present[$it.Rel] = $false }; continue }
        $present[$it.Rel] = $true
    }
    if ($cats -contains 'powerplans') {
        foreach ($p in $Plans) {
            if (-not (PT-PlanExists $p.Guid)) { continue }
            $f = Join-Path $dst $p.File; New-Item -ItemType Directory -Path (Split-Path $f) -Force | Out-Null
            $o = & powercfg.exe /export $f $p.Guid 2>&1
            if (-not (Test-Path $f)) { $failed += $p.File; L ('power plan {0}: export failed: {1}' -f $p.Guid, ($o | Out-String).Trim()) }
        }
    }
    if ($cats -contains 'bios') {
        $sce = Get-ChildItem (Join-Path $env:PUBLIC 'Desktop\CuteOS Manual') -Directory -Filter 'SCEWIN*' -ErrorAction SilentlyContinue | Select-Object -First 1
        if ($sce -and (Test-Path (Join-Path $sce.FullName 'SCEWIN_64.exe'))) {
            New-Item -ItemType Directory -Path (Join-Path $dst 'bios') -Force | Out-Null
            $nv = Join-Path $dst 'bios\nvram.txt'
            Push-Location $sce.FullName; $o = & .\SCEWIN_64.exe /O /S $nv 2>&1 | Out-String; Pop-Location
            if ((Test-Path $nv) -and (Get-Item $nv).Length -gt 1000) { L ('NVRAM exported ({0:N0} KB)' -f ((Get-Item $nv).Length / 1KB)) }
            else { Remove-Item $nv -ErrorAction SilentlyContinue; L ('NVRAM export FAILED: ' + ($o.Trim() -replace '\s+', ' ')) }
        } else { L 'SCEWIN not found in CuteOS Manual - hidden BIOS settings not backed up' }
    }
    # .NET enumeration keeps the folder spelling we pass in (Get-ChildItem may expand 8.3 names like RUNNER~1)
    foreach ($full in [IO.Directory]::GetFiles($dst, '*', 'AllDirectories')) {
        $rel = RelUnder $dst $full
        if ($rel -eq 'manifest.json') { continue }
        [void]$files.Add([ordered]@{ path = $rel; cat = ($rel -split '\\')[0]; size = (Get-Item -LiteralPath $full).Length; sha256 = (Hash $full) })
    }
    $ver = ''; try { $ver = (Get-Content (Join-Path $PSScriptRoot 'version.txt') -Raw).Trim() } catch { }
    $m = [ordered]@{
        format = $FORMAT; kind = $kind; created = (Get-Date).ToUniversalTime().ToString('o'); cutetool = $ver
        categories = @($cats); hardware = (Get-Hardware); files = @($files)
        failed = @($failed)
        missing = @($present.Keys | Where-Object { -not $present[$_] } | Sort-Object)   # nothing to back up there (not installed)
    }
    ($m | ConvertTo-Json -Depth 8) | Set-Content -LiteralPath (Join-Path $dst 'manifest.json') -Encoding UTF8
    return $m
}

# reads a backup: format 1 = manifest, format 0 = a pre-3.40.49 folder (mapped to the same categories, no hashes)
function Read-BackupInfo($dir) {
    $mf = Join-Path $dir 'manifest.json'
    if (Test-Path $mf) {
        try { $m = Get-Content $mf -Raw | ConvertFrom-Json } catch { return @{ Dir = $dir; Format = -1; Error = 'manifest.json is damaged' } }
        if ($m.format -gt $FORMAT) { return @{ Dir = $dir; Format = [int]$m.format; Error = ('made by a newer CuteTool (format {0}) - update CuteTool to restore it' -f $m.format) } }
        $bad = @{}; $byCat = @{}
        foreach ($f in $m.files) {
            $p = Join-Path $dir $f.path
            if (-not $byCat.ContainsKey($f.cat)) { $byCat[$f.cat] = 0 }
            $byCat[$f.cat]++
            if (-not (Test-Path -LiteralPath $p)) { $bad[$f.cat] = ('{0} is missing' -f $f.path) }
            elseif ((Hash $p) -ne $f.sha256) { $bad[$f.cat] = ('{0} was changed or damaged' -f $f.path) }
        }
        return @{ Dir = $dir; Format = [int]$m.format; Manifest = $m; Bad = $bad; Count = $byCat; Cats = @($byCat.Keys) }
    }
    # format 0
    $map = @{ 'RawAccel\rawaccel-settings.json' = 'rawaccel'; 'RawAccel\settings.json' = 'rawaccel'; 'Afterburner\Profiles' = 'afterburner'; 'PUPPYOS\puppytool.json' = 'settings' }
    $cats = @(); $count = @{}
    foreach ($k in $map.Keys) { if (Test-Path (Join-Path $dir $k)) { $c = $map[$k]; if ($cats -notcontains $c) { $cats += $c }; $count[$c] = 1 } }
    return @{ Dir = $dir; Format = 0; Bad = @{}; Count = $count; Cats = $cats }
}
# where a file inside a backup goes back to; '' = not restorable
function Live-For($info, [string]$rel) {
    if ($info.Format -eq 0) {
        $legacy = @{ 'RawAccel\rawaccel-settings.json' = 'rawaccel\rawaccel-settings.json'; 'RawAccel\settings.json' = 'rawaccel\settings.json'; 'PUPPYOS\puppytool.json' = 'settings\puppytool.json' }
        if ($legacy.ContainsKey($rel)) { $rel = $legacy[$rel] } elseif ($rel -like 'Afterburner\Profiles\*') { $rel = 'afterburner' + $rel.Substring(11) }
    }
    foreach ($it in (Get-Items)) {
        if ($it.NoRestore -or $Restorable -notcontains $it.Cat) { continue }
        if ($rel -eq $it.Rel) { return $it.Live }
        if ($rel.StartsWith($it.Rel + '\', [StringComparison]::OrdinalIgnoreCase)) { return Join-Path $it.Live $rel.Substring($it.Rel.Length + 1) }
    }
    return ''
}
function Files-Of($info, [string]$cat) {
    if ($info.Format -ge 1) { return @($info.Manifest.files | Where-Object { $_.cat -eq $cat } | ForEach-Object { $_.path }) }
    $roots = @{ rawaccel = @('RawAccel\rawaccel-settings.json', 'RawAccel\settings.json'); settings = @('PUPPYOS\puppytool.json'); afterburner = @('Afterburner\Profiles') }
    $out = @()
    foreach ($r in $roots[$cat]) {
        $p = Join-Path $info.Dir $r
        if (Test-Path $p -PathType Container) { $out += [IO.Directory]::GetFiles($p, '*', 'AllDirectories') | ForEach-Object { RelUnder $info.Dir $_ } }
        elseif (Test-Path $p) { $out += $r }
    }
    return $out
}

function Compare-Hardware($m) {
    if (-not $m -or -not $m.hardware) { return @() }
    $now = Get-Hardware; $d = @()
    foreach ($k in 'cpu', 'board', 'bios') { if ($m.hardware.$k -and $now.$k -and $m.hardware.$k -ne $now.$k) { $d += ('{0}: backup {1} / now {2}' -f $k, $m.hardware.$k, $now.$k) } }
    $g1 = (@($m.hardware.gpu) -join ', '); $g2 = (@($now.gpu) -join ', ')
    if ($g1 -and $g2 -and $g1 -ne $g2) { $d += ('gpu: backup {0} / now {1}' -f $g1, $g2) }
    return $d
}

function Restore-Plan($file, $guid) {
    $active = (& powercfg.exe /getactivescheme | Out-String) -match $guid
    if ($active) { & powercfg.exe /setactive SCHEME_BALANCED | Out-Null }
    if (PT-PlanExists $guid) { & powercfg.exe /delete $guid | Out-Null }
    $o = & powercfg.exe /import $file $guid 2>&1
    if (-not (PT-PlanExists $guid)) { throw ('power plan import failed: ' + ($o | Out-String).Trim()) }
    if ($active) { & powercfg.exe /setactive $guid | Out-Null }
}
# copies one category back; $created collects files that didn't exist before (removed again on rollback)
function Restore-Category($info, [string]$cat, $created) {
    if ($cat -eq 'powerplans') {
        foreach ($p in $Plans) { $f = Join-Path $info.Dir $p.File; if (Test-Path $f) { Restore-Plan $f $p.Guid; L ('  power plan restored: ' + $p.Guid) } }
        return
    }
    if ($cat -eq 'afterburner' -and -not $NoApply) { Get-Process MSIAfterburner -ErrorAction SilentlyContinue | Stop-Process -Force; Start-Sleep -Seconds 1 }
    foreach ($rel in (Files-Of $info $cat)) {
        $live = Live-For $info $rel
        if (-not $live) { continue }
        if (-not (Test-Path -LiteralPath $live)) { [void]$created.Add($live) }
        New-Item -ItemType Directory -Path (Split-Path $live) -Force | Out-Null
        Copy-Item -LiteralPath (Join-Path $info.Dir $rel) -Destination $live -Force -ErrorAction Stop
    }
    if ($NoApply) { return }
    if ($cat -eq 'rawaccel') { $apply = Join-Path $PT.Root 'Apply-RawAccel.ps1'; if (Test-Path $apply) { & $apply; L '  Raw Accel curve applied' } }
    if ($cat -eq 'afterburner' -and (Test-Path (Join-Path $abDir 'MSIAfterburner.exe'))) { Start-Process (Join-Path $abDir 'MSIAfterburner.exe') -ArgumentList '-Profile1'; L '  Afterburner started with profile 1' }
}

$script:promptNotes = @()
function PromptNote([string]$line) { Write-Host $line; $script:promptNotes += $line }
function Ask($q, $def) {
    if ($Yes) { return $def }
    if ($env:CUTETOOL_BACKGROUND -eq '1') {
        Add-Type -AssemblyName Microsoft.VisualBasic
        $message = (@($script:promptNotes) + @('', $q)) -join "`r`n"
        $script:promptNotes = @()
        $default = if ($q -match '^Restore .*\? \(y/n\)') { 'n' } else { $def }
        return [Microsoft.VisualBasic.Interaction]::InputBox($message, 'CuteTool backup / restore', $default).Trim()
    }
    $a = Read-Host $q
    if ([string]::IsNullOrWhiteSpace($a)) { return $def }
    return $a.Trim()
}
function Done($msg) { L $msg; if (-not $Yes -and $env:CUTETOOL_BACKGROUND -ne '1') { Read-Host 'Enter to close' | Out-Null } }

# ---------------------------------------------------------------- restore
if ($Restore) {
    L '===== CuteOS restore ====='
    $all = @(Get-ChildItem $Base -Directory | Where-Object { $_.Name -notlike '_*' } | Sort-Object Name -Descending)
    if ($all.Count -eq 0) { Done 'No backup found.'; exit 1 }
    $info = $null
    if ($Pick) { $d = $all | Where-Object { $_.Name -eq $Pick } | Select-Object -First 1; if (-not $d) { Done ('Backup {0} not found.' -f $Pick); exit 1 }; $info = Read-BackupInfo $d.FullName }
    else {
        $list = @($all | Select-Object -First 10)
        for ($n = 0; $n -lt $list.Count; $n++) {
            $i = Read-BackupInfo $list[$n].FullName
            $what = if ($i.Error) { 'unusable: ' + $i.Error } elseif ($i.Format -eq 0) { 'old format (no checks): ' + ($i.Cats -join ', ') } else { 'CuteTool {0}: {1}' -f $i.Manifest.cutetool, ($i.Cats -join ', ') }
            PromptNote ('  [{0}] {1}  {2}' -f ($n + 1), $list[$n].Name, $what)
        }
        $k = Ask 'Which backup? (number, Enter = 1)' '1'
        $idx = 0; if (-not [int]::TryParse($k, [ref]$idx) -or $idx -lt 1 -or $idx -gt $list.Count) { Done 'Cancelled.'; exit 1 }
        $info = Read-BackupInfo $list[$idx - 1].FullName
    }
    if ($info.Error) { Done ('Cannot restore {0}: {1}' -f (Split-Path $info.Dir -Leaf), $info.Error); exit 1 }
    L ('backup {0} (format {1})' -f (Split-Path $info.Dir -Leaf), $info.Format)
    if ($info.Format -eq 0) { L 'old backup without a manifest: files cannot be checked for damage' }
    $hw = Compare-Hardware $info.Manifest
    if ($hw.Count -gt 0) { PromptNote 'Made on DIFFERENT hardware:'; $hw | ForEach-Object { PromptNote ('  ' + $_) } }

    # preview
    $offer = @()
    foreach ($c in $Restorable) {
        if ($info.Cats -notcontains $c) { continue }
        if ($info.Bad.ContainsKey($c)) { L ('  {0}: NOT restorable - {1}' -f $Labels[$c], $info.Bad[$c]); continue }
        $fl = @(Files-Of $info $c)
        $repl = @($fl | ForEach-Object { Live-For $info $_ } | Where-Object { $_ -and (Test-Path -LiteralPath $_) }).Count
        $note = if ($c -eq 'powerplans') { 'replaces the CuteOS plans' } else { '{0} file(s), {1} replace current ones' -f $fl.Count, $repl }
        if ($c -eq 'hub' -and $hw.Count -gt 0) { $note += ' - hardware differs: the Hub will not re-apply GPU tuning made for other hardware' }
        $offer += $c
        PromptNote ('  [{0}] {1}: {2}' -f $offer.Count, $Labels[$c], $note)
    }
    foreach ($c in $info.Cats) { if ($Restorable -notcontains $c -and $Labels.ContainsKey($c)) { Write-Host ('      {0}: kept in the backup only (restore by hand)' -f $Labels[$c]) } }
    if ($offer.Count -eq 0) { Done 'Nothing in this backup can be restored.'; exit 1 }
    $sel = @()
    if ($Categories.Count -gt 0) { $sel = @($Categories | Where-Object { $offer -contains $_ }) }
    else {
        $def = if ($hw.Count -gt 0) { (@(1..$offer.Count) | Where-Object { $offer[$_ - 1] -ne 'hub' }) -join ',' } else { 'all' }
        $k = Ask ('Restore which? (numbers like 1,3 - Enter = {0})' -f $def) $def
        if ($k -eq 'all') { $sel = $offer } else { foreach ($x in ($k -split '[ ,]+')) { $n = 0; if ([int]::TryParse($x, [ref]$n) -and $n -ge 1 -and $n -le $offer.Count) { $sel += $offer[$n - 1] } } }
    }
    $sel = @($sel | Select-Object -Unique)
    if ($sel.Count -eq 0) { Done 'Nothing selected.'; exit 1 }
    if ((Ask ('Restore {0}? (y/n)' -f ($sel -join ', ')) 'y') -notmatch '^y') { Done 'Cancelled.'; exit 1 }

    # snapshot of the current state of exactly these categories
    $snap = Join-Path $Base ('_pre-restore-' + (Get-Date -Format 'yyyy-MM-dd_HHmmss-fff'))
    $sm = New-Backup $snap $sel 'pre-restore'
    if (@($sm.failed).Count -gt 0) { Done ('Restore NOT started: the current state of ' + (@($sm.failed) -join ', ') + ' could not be saved first (file in use?). Nothing was changed.'); exit 2 }
    L ('current state saved to ' + $snap)
    $done = @(); $created = New-Object System.Collections.ArrayList; $failed = ''
    # the Hub keeps its state in memory and writes it back - CuteTool is closed during a Hub restore and started again after
    $restartTool = ($sel -contains 'hub') -and -not $NoApply -and (Get-Process PUPPYTOOL -ErrorAction SilentlyContinue)
    if ($restartTool -and $env:CUTETOOL_ACTION_LOG) {
        # The parent app must stop for Hub restore. The script keeps a separate durable transcript.
        Start-Transcript -LiteralPath ($env:CUTETOOL_ACTION_LOG + '.restore.log') -Force | Out-Null
    }
    if ($restartTool) { Get-Process PUPPYTOOL -ErrorAction SilentlyContinue | Stop-Process -Force; Start-Sleep -Seconds 1; L 'CuteTool closed for the Hub restore' }
    foreach ($c in $sel) {
        try { Restore-Category $info $c $created; $done += $c; L ('restored: ' + $Labels[$c]) }
        catch { $failed = ('{0}: {1}' -f $Labels[$c], $_.Exception.Message); $done += $c; break }
    }
    if ($failed) {
        L ('restore FAILED at ' + $failed + ' - putting everything back')
        $si = Read-BackupInfo $snap
        foreach ($c in $done) { try { Restore-Category $si $c (New-Object System.Collections.ArrayList) } catch { L ('  rollback of {0} failed: {1}' -f $c, $_.Exception.Message) } }
        foreach ($f in $created) { Remove-Item -LiteralPath $f -Force -ErrorAction SilentlyContinue }
        if ($restartTool -and (Test-Path (Join-Path $PT.Dir 'PUPPYTOOL.exe'))) { Start-Process (Join-Path $PT.Dir 'PUPPYTOOL.exe') -ArgumentList '--tray' }
        Done ('Restore failed and was rolled back. Your previous state is also in ' + $snap); exit 2
    }
    Get-ChildItem $Base -Directory -Filter '_pre-restore-*' | Sort-Object Name -Descending | Select-Object -Skip 3 | Remove-Item -Recurse -Force
    $tail = ''
    if ($restartTool -and (Test-Path (Join-Path $PT.Dir 'PUPPYTOOL.exe'))) { Start-Process (Join-Path $PT.Dir 'PUPPYTOOL.exe') -ArgumentList '--tray'; $tail = ' CuteTool was restarted.' }
    Done ('Restore done.' + $tail + ' To undo: restore the "' + (Split-Path $snap -Leaf) + '" entry the same way.'); exit 0
}

# ---------------------------------------------------------------- backup
$dst = Join-Path $Base (Get-Date -Format 'yyyy-MM-dd_HHmmss')
L "===== Backup to $dst ====="
$cats = if ($Categories.Count -gt 0) { $Categories } else { @('settings', 'hub', 'rawaccel', 'afterburner', 'powerplans', 'nvidia', 'bios', 'logs') }
$m = New-Backup $dst $cats 'backup'
$bad = (Read-BackupInfo $dst).Bad
if ($bad.Count -gt 0) { L ('backup check FAILED: ' + (($bad.Values) -join '; ')) } else { L ('backup checked: {0} files, hashes match' -f @($m.files).Count) }
Get-ChildItem $Base -Directory | Where-Object { $_.Name -notlike '_*' } | Sort-Object Name -Descending | Select-Object -Skip 10 | Remove-Item -Recurse -Force
L 'backup done. BIOS profile itself: save it in the BIOS (Save & Exit > Save Profiles > Save to File) - the SCEWIN export only imports on the same BIOS version.'
if (-not $Yes) { Start-Process explorer.exe ('"' + $dst + '"') }

if ($bad.Count -gt 0 -or @($m.failed).Count -gt 0) { exit 1 }
