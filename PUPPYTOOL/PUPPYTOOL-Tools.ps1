<#
    PUPPYTOOL-Tools.ps1 -Tool <id> [-NoLaunch]
    Used by the PUPPYTOOL "Tools" tab: checks the tool's official source for a newer version,
    downloads it if it is newer (or not installed yet), then opens it. Offline or source down ->
    opens the installed copy. Tools live in C:\ProgramData\PUPPYOS\Tools\<id>\ (version.txt).
    Log: C:\ProgramData\PUPPYOS\tools.log

    biosedit    BiosEditor (lxeoz, GitHub)          - SCEWIN from CuteOS Manual is copied next to it
    nvtoolkit   NvToolKit (lxeoz, GitHub)
    kernelprofiler Kernel Profiler (lxeoz, GitHub)
    nvpi        NVIDIA Profile Inspector (Orbmu2k, GitHub)
    nvclean     NVCleanstall (TechPowerUp, SourceForge mirror)
    cru         Custom Resolution Utility (ToastyX, monitortests.com) + auto-import of the CuteOS XG270 fastscan profile
    restart64   CRU's graphics-driver restart (applies CRU changes without a reboot; not while a game runs)
    hwinfo      HWiNFO64 portable (hwinfo.com)
    rawaccel    Raw Accel GUI (checks GitHub, tells you when a new version exists)
    afterburner MSI Afterburner (has its own updater)
    scewin      SCEWIN export of the hidden BIOS settings (AMI publishes no updates)
    nvprofile   Re-import the CuteOS NVIDIA profile (updates Profile Inspector first)
#>
param([Parameter(Mandatory = $true)][string]$Tool, [switch]$NoLaunch, [switch]$SilentProfile)
$ErrorActionPreference = 'Stop'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
$ProgressPreference = 'SilentlyContinue'
$Root = Join-Path $env:ProgramData 'PUPPYOS'
$TR = Join-Path $Root 'Tools'
$Manual = Join-Path $env:PUBLIC 'Desktop\CuteOS Manual'
$UA = 'Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36'
try { $Host.UI.RawUI.WindowTitle = "CuteTool - $Tool" } catch {}
function L($m, [string]$c = 'Gray') {
    Write-Host $m -ForegroundColor $c
    Add-Content -LiteralPath (Join-Path $Root 'tools.log') -Value ('{0}  [{1}] {2}' -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'), $Tool, $m) -ErrorAction SilentlyContinue
}
function Fail($m) { L $m 'Red'; exit 1 }
function Done { L 'Completed.' 'Green'; exit 0 }
function Get-Installed($id) { $f = Join-Path $TR "$id\version.txt"; if (Test-Path $f) { (Get-Content $f -Raw).Trim() } else { '' } }
function Set-Installed($id, $v) { Set-Content -LiteralPath (Join-Path $TR "$id\version.txt") -Value $v }
function Ver($s) { $m = [regex]::Match("$s", '\d+(\.\d+)+'); if ($m.Success) { try { return [version]$m.Value } catch { } }; return $null }
function Newer($latest, $installed) {
    if (-not $installed) { return $true }
    $a = Ver $latest; $b = Ver $installed
    if ($a -and $b) { return $a -gt $b }
    return ($latest -ne $installed)
}
function Get-File($url, $out, $ref = '') {
    $h = @{ 'Accept' = '*/*' }; if ($ref) { $h['Referer'] = $ref }
    Invoke-WebRequest -Uri $url -OutFile $out -UseBasicParsing -UserAgent $UA -Headers $h -TimeoutSec 300 -ErrorAction Stop
}
# newest non-draft release (pre-releases included - some tools only publish those)
# 3.24.5: the GitHub API allows 60 requests an hour without a login - when it refuses, the release
# page itself is read instead (no limit), and a refusal is no longer reported as "no download".
# Version = the tag, or tag@upload-time when the tag isn't a version number (BiosEditor's tag is just
# "BiosEditor", so a new upload under the same tag is still detected as an update).
function Rel-Ver($tag, $when) { if ((Ver $tag) -or -not $when) { return [string]$tag } return ('{0}@{1}' -f $tag, ([datetime]$when).ToUniversalTime().ToString('yyyyMMddHHmm')) }
function Get-GitHubReleasePage($repo, $assetRegex) {
    $r = Invoke-WebRequest "https://github.com/$repo/releases/latest" -UseBasicParsing -UserAgent $UA -TimeoutSec 30 -ErrorAction Stop
    $tag = [uri]::UnescapeDataString(($r.BaseResponse.ResponseUri.AbsolutePath -split '/tag/')[-1])
    if (-not $tag -or $tag -match '/releases') { return $null }
    $html = (Invoke-WebRequest "https://github.com/$repo/releases/expanded_assets/$([uri]::EscapeDataString($tag))" -UseBasicParsing -UserAgent $UA -TimeoutSec 30 -ErrorAction Stop).Content
    $rx = 'href="(/' + [regex]::Escape($repo) + '/releases/download/[^"]+)"'
    foreach ($m in [regex]::Matches($html, $rx, 'IgnoreCase')) {
        $path = $m.Groups[1].Value; $name = [uri]::UnescapeDataString(($path -split '/')[-1])
        if ($name -notmatch $assetRegex) { continue }
        $after = $html.Substring($m.Index); $dt = [regex]::Match($after, 'datetime="([^"]+)"')
        return @{ ver = (Rel-Ver $tag $(if ($dt.Success) { $dt.Groups[1].Value } else { $null })); url = 'https://github.com' + $path; name = $name; page = "https://github.com/$repo/releases/tag/$tag" }
    }
    return $null
}
function Get-GitHubRelease($repo, $assetRegex) {
    $rels = $null
    try { $rels = Invoke-RestMethod "https://api.github.com/repos/$repo/releases?per_page=10" -UserAgent 'PUPPYTOOL' -TimeoutSec 30 -ErrorAction Stop }
    catch {
        L ("GitHub API refused ({0}) - reading the release page instead" -f $_.Exception.Message) 'DarkGray'
        return Get-GitHubReleasePage $repo $assetRegex      # throws if github.com can't be reached either
    }
    foreach ($r in @($rels)) {
        if ($r.draft -or (($repo -like 'lxeoz/*' -or $repo -eq 'gelenmedya/rustyfiles') -and $r.prerelease)) { continue }
        $a = @($r.assets | Where-Object { $_.name -match $assetRegex }) | Select-Object -First 1
        if ($a) { return @{ ver = (Rel-Ver $r.tag_name $a.updated_at); url = $a.browser_download_url; name = $a.name; page = $r.html_url; digest = $a.digest } }
    }
    if (@($rels).Count) { L ('releases found, but no file matching {0}: {1}' -f $assetRegex, ((@($rels)[0].assets | ForEach-Object { $_.name }) -join ', ')) 'Yellow' }
    return $null
}
# $signer: expected publisher. -Optional: an unsigned file is accepted (hash logged), but a file
# signed by someone else is still rejected.
function Check-File($path, $signer, [switch]$Optional) {
    $hash = (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash
    $s = Get-AuthenticodeSignature -LiteralPath $path
    $subj = if ($s.SignerCertificate) { $s.SignerCertificate.Subject } else { '' }
    if ($signer -and $Optional -and $s.Status -eq 'NotSigned') { L "SHA-256 $hash (unsigned)" 'DarkGray'; return $hash }
    if ($signer) {
        if ($s.Status -ne 'Valid' -or $subj -notmatch $signer) { Remove-Item $path -Force; Fail "signature not as expected ($($s.Status) $subj) - not installed" }
        L "signature OK: $($s.SignerCertificate.GetNameInfo('SimpleName', $false))" 'DarkGray'
    } else { L "SHA-256 $hash (not signed by its author)" 'DarkGray' }
    return $hash
}
# installs a downloaded .zip / .7z / .exe into Tools\<id> (old copy replaced, tool settings kept)
function Install-To($id, $file) {
    $dir = Join-Path $TR $id
    New-Item -ItemType Directory -Path $dir -Force | Out-Null
    if ($file -match '\.zip$') {
        $tmp = Join-Path $env:TEMP ("pt-" + [guid]::NewGuid().ToString('N'))
        Expand-Archive -LiteralPath $file -DestinationPath $tmp -Force
        $items = @(Get-ChildItem $tmp)
        $src = if ($items.Count -eq 1 -and $items[0].PSIsContainer) { $items[0].FullName } else { $tmp }
        Copy-Item (Join-Path $src '*') $dir -Recurse -Force
        Remove-Item $tmp -Recurse -Force
    } elseif ($file -match '\.7z$') {
        # Prefer 7-Zip if present (common on systems that use BiosEditor)
        $7z = @(Get-Command 7z -ErrorAction SilentlyContinue).Source
        if (-not $7z) { $7z = @(Get-Item 'C:\Program Files\7-Zip\7z.exe','C:\Program Files (x86)\7-Zip\7z.exe' -ErrorAction SilentlyContinue).FullName | Select-Object -First 1 }
        if ($7z) {
            $tmp = Join-Path $env:TEMP ("pt-" + [guid]::NewGuid().ToString('N'))
            New-Item -ItemType Directory $tmp -Force | Out-Null
            & $7z x $file "-o$tmp" -y | Out-Null
            if ($LASTEXITCODE -ne 0) { Remove-Item $tmp -Recurse -Force -ErrorAction SilentlyContinue; Fail "7-Zip extraction failed: $LASTEXITCODE" }
            $items = @(Get-ChildItem $tmp)
            $src = if ($items.Count -eq 1 -and $items[0].PSIsContainer) { $items[0].FullName } else { $tmp }
            Copy-Item (Join-Path $src '*') $dir -Recurse -Force
            Remove-Item $tmp -Recurse -Force
        } else {
            # Windows 11 ships bsdtar/libarchive. Try it without requiring 7-Zip.
            $tar = Join-Path $env:SystemRoot 'System32\tar.exe'
            $tmp = Join-Path $env:TEMP ("pt-" + [guid]::NewGuid().ToString('N'))
            New-Item -ItemType Directory $tmp -Force | Out-Null
            try {
                if (!(Test-Path -LiteralPath $tar)) { Fail 'No archive extractor available; install 7-Zip and retry.' }
                & $tar -xf $file -C $tmp
                if ($LASTEXITCODE -ne 0) { Fail 'Windows archive extraction failed; install 7-Zip and retry.' }
                $items = @(Get-ChildItem $tmp)
                $src = if ($items.Count -eq 1 -and $items[0].PSIsContainer) { $items[0].FullName } else { $tmp }
                Copy-Item (Join-Path $src '*') $dir -Recurse -Force -ErrorAction Stop
            } finally { Remove-Item $tmp -Recurse -Force -ErrorAction SilentlyContinue }
        }
    } else { Copy-Item $file (Join-Path $dir (Split-Path $file -Leaf)) -Force }
    Get-ChildItem $dir -Recurse -File | Unblock-File
    Remove-Item $file -Force -ErrorAction SilentlyContinue
}
function Find-Exe($id, $pattern) {
    Get-ChildItem (Join-Path $TR $id) -Recurse -File -Filter $pattern -ErrorAction SilentlyContinue | Sort-Object { $_.FullName.Length } | Select-Object -First 1
}
# Portable distribution uses <root>\current\rustyfiles.exe and <root>\.portable.
function Get-RustyFilesRoot($exe) {
    $folder = $exe.Directory
    if ($folder.Name -ne 'current' -or !(Test-Path -LiteralPath (Join-Path $folder.Parent.FullName '.portable') -PathType Leaf)) {
        throw 'Unexpected RustyFiles portable package layout.'
    }
    return $folder.Parent.FullName
}
function Initialize-RustyFiles($exe) {
    $data = Join-Path (Get-RustyFilesRoot $exe) 'data'
    New-Item -ItemType Directory -Path $data -Force | Out-Null
    $config = Join-Path $data 'settings.toml'
    # Never overwrite existing settings or inherited changes. Portable mode leaves Windows' folder handler alone.
    if (!(Test-Path -LiteralPath $config)) {
        $preset = @'
theme = "dark"
backdrop = "glass"
accent_color = "#F29BAF"
hg_freeze_behind = true
run_in_background = false
auto_update = false
quick_setup_closed = true
dock_enabled = false
catch_explorer_windows = false
shell_desktop_cover = false
shell_win_key = false
shell_own_switcher = false
shell_tray_host = false
shell_hide_taskbar = false
shell_volume_keys = false
'@
        [IO.File]::WriteAllText($config,$preset + [Environment]::NewLine,(New-Object Text.UTF8Encoding($false)))
    }
}

# generic GitHub tool: check, update, return exe
function Update-GitHubTool($id, $repo, $assetRegex, $exePattern, [switch]$VirusTotal) {
    $inst = Get-Installed $id
    # A version stamp alone does not mean the executable survived cleanup or extraction.
    if (!(Find-Exe $id $exePattern)) { $inst = '' }
    L ("installed: {0}" -f $(if ($inst) { $inst } else { 'not installed' }))
    $checkFailed = $false
    try { $rel = Get-GitHubRelease $repo $assetRegex } catch { $rel = $null; $checkFailed = $true; L ("update check failed - GitHub could not be reached: " + $_.Exception.Message) 'Yellow' }
    if ($checkFailed -and -not $inst) { Fail 'GitHub could not be reached right now (no internet, or blocked) - try again in a few minutes' }
    if ($rel -and (Newer $rel.ver $inst)) {
        $strict = $repo -like 'lxeoz/*' -or $id -eq 'rustyfiles'
        if ($id -eq 'rustyfiles' -and $inst -and (Get-Process -Name rustyfiles -ErrorAction SilentlyContinue)) {
            L 'New RustyFiles release available. Close RustyFiles completely and open this action again to update safely.' 'Yellow'
            return (Find-Exe $id $exePattern)
        }
        if ($strict -and $rel.digest -notmatch '^sha256:[a-f0-9]{64}$') {
            if ($inst) { L 'Release checksum unavailable; retaining installed version.' 'Yellow'; return (Find-Exe $id $exePattern) }
            Fail 'Official SHA-256 digest unavailable; try again when GitHub API is reachable.'
        }
        L ("downloading {0} {1}..." -f $rel.name, $rel.ver) 'Cyan'
        $download = Join-Path $env:TEMP ("CuteTool-" + [guid]::NewGuid().ToString('N'))
        New-Item -ItemType Directory -Path $download -Force | Out-Null
        $f = Join-Path $download ([IO.Path]::GetFileName($rel.name))
        try { Get-File $rel.url $f } catch { Fail ("download failed: " + $_.Exception.Message) }
        $h = Check-File $f $null
        if ($rel.digest -and $rel.digest -ne ("sha256:" + $h)) { Remove-Item -LiteralPath $f -Force; Fail "SHA-256 mismatch; existing tool was not changed." }
        if ($strict) {
            # Extract into a staging directory and check the exact executable before touching the installed copy.
            $stageId = "$id-stage-$([guid]::NewGuid().ToString('N'))"
            $stage = Join-Path $TR $stageId
            $live = Join-Path $TR $id
            $old = "$live-old-$([guid]::NewGuid().ToString('N'))"
            try {
                Install-To $stageId $f
                $candidate = Find-Exe $stageId $exePattern
                if (!$candidate) { throw "Extraction did not produce $exePattern" }
                if ($id -eq 'kernelprofiler' -and !(Test-Path -LiteralPath (Join-Path $candidate.DirectoryName 'kprof.exe'))) { throw 'Kernel Profiler recorder is missing.' }
                if ($id -eq 'rustyfiles') {
                    $portableRoot = Get-RustyFilesRoot $candidate
                    $previous = Find-Exe $id $exePattern
                    if ($previous) {
                        $priorData = Join-Path (Get-RustyFilesRoot $previous) 'data'
                        $nextData = Join-Path $portableRoot 'data'
                        if (Test-Path -LiteralPath $priorData) {
                            New-Item -ItemType Directory -Path $nextData -Force | Out-Null
                            Get-ChildItem -LiteralPath $priorData -Force | Copy-Item -Destination $nextData -Recurse -Force -ErrorAction Stop
                        }
                    }
                    Initialize-RustyFiles $candidate
                }
                Set-Installed $stageId $rel.ver
                if (Test-Path -LiteralPath $live) { Move-Item -LiteralPath $live -Destination $old }
                try { Move-Item -LiteralPath $stage -Destination $live } catch {
                    if (Test-Path -LiteralPath $old) { Move-Item -LiteralPath $old -Destination $live }
                    throw
                }
                # Keep the prior directory (including settings/captures) for recovery.
                if (Test-Path -LiteralPath $old) { L "Previous version retained at $old" 'DarkGray' }
            } finally { if (Test-Path -LiteralPath $stage) { Remove-Item -LiteralPath $stage -Recurse -Force -ErrorAction SilentlyContinue } }
        } else {
            Install-To $id $f
            if (!(Find-Exe $id $exePattern)) { Fail "Extraction did not produce $exePattern; version not recorded." }
            Set-Installed $id $rel.ver
        }
        Remove-Item -LiteralPath $download -Recurse -Force -ErrorAction SilentlyContinue
        L "updated to $($rel.ver)" 'Green'
        if ($VirusTotal -and !$NoLaunch) { L 'first run of a new version: opening its VirusTotal report (by hash) - check it before using the tool' 'Yellow'; Start-Process "https://www.virustotal.com/gui/file/$h" }
    } elseif ($rel) { L "up to date ($($rel.ver))" 'Green' }
    elseif (-not $inst) {
        L 'no download found in its GitHub releases - opening the project page' 'Yellow'
        exit 1
    }
    $e = Find-Exe $id $exePattern
    if (-not $e) { Fail "$exePattern not found in $(Join-Path $TR $id)" }
    return $e
}

# CRU (ToastyX): newest version from the monitortests.com thread; used by 'cru' and 'restart64'
function Update-Cru {
    $inst = Get-Installed 'cru'; L ("installed: {0}" -f $(if ($inst) { $inst } else { 'not installed' }))
    $latest = $null
    try {
        $p = (Invoke-WebRequest 'https://www.monitortests.com/forum/Thread-Custom-Resolution-Utility-CRU' -UseBasicParsing -UserAgent $UA -TimeoutSec 30).Content
        $latest = [regex]::Matches($p, 'cru-(\d+\.\d+(?:\.\d+)?)\.zip') | ForEach-Object { [version]$_.Groups[1].Value } | Sort-Object -Descending | Select-Object -First 1
    } catch { L ("update check failed: " + $_.Exception.Message) 'Yellow' }
    if (-not $latest -and -not $inst) { $latest = [version]'1.5.3' }
    if ($latest -and (Newer $latest.ToString() $inst)) {
        $f = Join-Path $env:TEMP "cru-$latest.zip"
        L "downloading CRU $latest..." 'Cyan'
        try { Get-File "https://www.monitortests.com/download/cru/cru-$latest.zip" $f 'https://www.monitortests.com/forum/Thread-Custom-Resolution-Utility-CRU' } catch { Fail ("download failed: " + $_.Exception.Message) }
        [void](Check-File $f $null); Install-To 'cru' $f; Set-Installed 'cru' $latest.ToString(); L "updated to $latest" 'Green'
    } elseif ($latest) { L "up to date ($latest)" 'Green' }
}

New-Item -ItemType Directory -Path $TR -Force | Out-Null
L "===== $Tool =====" 'Magenta'
switch ($Tool) {
    'rustyfiles' {
        $e = Update-GitHubTool 'rustyfiles' 'gelenmedya/rustyfiles' '^rustyfiles-win-Portable\.zip    'explorerglass' {
        if ($NoLaunch) { Done }
        if ([Environment]::OSVersion.Version.Build -lt 22000) { Fail 'Explorer glass preview requires Windows 11.' }
        $dir = Join-Path $TR 'explorerglass'
        $dll = Find-Exe 'explorerglass' 'ExplorerBlurMica.dll'
        if (!$dll) {
            $f = Join-Path $env:TEMP ("CuteTool-glass-" + [guid]::NewGuid().ToString('N') + '.zip')
            Get-File 'https://github.com/Maplespe/ExplorerBlurMica/releases/download/2.1.0/Release_x64.zip' $f
            if ((Get-FileHash -LiteralPath $f -Algorithm SHA256).Hash -ne '71f678c2356a11a18f9b1e3935d64e035c4f3db71ecf76ff3d27878694f358d5') { Remove-Item $f -Force; Fail 'ExplorerBlurMica checksum mismatch.' }
            Install-To 'explorerglass' $f
            $dll = Find-Exe 'explorerglass' 'ExplorerBlurMica.dll'
        }
        if (!$dll) { Fail 'ExplorerBlurMica.dll not found.' }
        $cfg = Join-Path $dll.DirectoryName 'config.ini'
        if ((Test-Path -LiteralPath $cfg) -and !(Test-Path -LiteralPath "$cfg.cute-backup")) { Copy-Item -LiteralPath $cfg -Destination "$cfg.cute-backup" }
        @'
[config]
effect=1
clearAddress=true
clearBarBg=true
clearWinUIBg=true
showLine=true
[light]
r=230
g=210
b=220
a=220
[dark]
r=20
g=12
b=19
a=190
'@ | Set-Content -LiteralPath $cfg -Encoding ASCII
        $proc = Start-Process -FilePath "$env:SystemRoot\System32\regsvr32.exe" -ArgumentList @('/s', ('"{0}"' -f $dll.FullName)) -WindowStyle Hidden -Wait -PassThru
        if ($proc.ExitCode -ne 0) { Fail "Explorer glass registration exit $($proc.ExitCode)" }
        L 'Reopen File Explorer to see acrylic. If Explorer fails, hold Esc while opening it, then use Disable Explorer glass.' 'Green'
        Done
    }
    'explorerglassundo' {
        if ($NoLaunch) { Done }
        $dll = Find-Exe 'explorerglass' 'ExplorerBlurMica.dll'
        if ($dll) {
            $proc = Start-Process -FilePath "$env:SystemRoot\System32\regsvr32.exe" -ArgumentList @('/s','/u', ('"{0}"' -f $dll.FullName)) -WindowStyle Hidden -Wait -PassThru
            if ($proc.ExitCode -ne 0) { Fail "Explorer glass unregister exit $($proc.ExitCode)" }
        }
        L 'Explorer glass disabled; reopen File Explorer.' 'Green'
        Done
    }
    'kernelprofiler' {
        $e = Update-GitHubTool 'kernelprofiler' 'lxeoz/kernel-profiler' '^Kernel-Profiler-.*-win-x64\.zip$' 'kprof-gui.exe'
        if (!(Test-Path -LiteralPath (Join-Path $e.DirectoryName 'kprof.exe'))) { Fail 'Kernel Profiler recorder is missing.' }
        if (!$NoLaunch) { Start-Process -FilePath $e.FullName -WorkingDirectory $e.DirectoryName -ErrorAction Stop }
        Done
    }
    'biosedit' {
        $e = Update-GitHubTool 'biosedit' 'lxeoz/BiosEditor' '^BiosEditor.*\.(7z|zip)$' 'bios_editor.exe'
        # BiosEditor reads/writes through SCEWIN: put the PUPPYOS copy next to it (and in .\SCEWIN)
        $sce = Get-ChildItem $Manual -Directory -Filter 'SCEWIN*' -ErrorAction SilentlyContinue | Select-Object -First 1
        if ($sce) {
            foreach ($d in $e.DirectoryName, (Join-Path $e.DirectoryName 'SCEWIN')) {
                New-Item -ItemType Directory $d -Force | Out-Null
                foreach ($f in 'SCEWIN_64.exe', 'amifldrv64.sys', 'amigendrv64.sys') { Copy-Item (Join-Path $sce.FullName $f) $d -Force -ErrorAction SilentlyContinue }
            }
            L 'SCEWIN placed next to BiosEditor' 'DarkGray'
        }
        L 'Tip: Export first and keep that file as a backup; always read the Import preview.' 'Yellow'
        if (-not $NoLaunch) { Start-Process $e.FullName -WorkingDirectory $e.DirectoryName }; Done
    }
    'nvtoolkit' {
        $e = Update-GitHubTool 'nvtoolkit' 'lxeoz/NvToolKit' '^NvToolKit\.exe$' 'NvToolKit.exe'
        L 'Tip: a wrong driver DWORD can black-screen the driver - restore with %LOCALAPPDATA%\NvToolKit\NvToolKit-restore.reg (Safe Mode).' 'Yellow'
        if (-not $NoLaunch) { Start-Process $e.FullName -WorkingDirectory $e.DirectoryName }; Done
    }
    { $_ -in 'nvpi', 'nvprofile' } {
        $e = Update-GitHubTool 'nvpi' 'Orbmu2k/nvidiaProfileInspector' '\.zip$' 'nvidiaProfileInspector.exe'
        Copy-Item $e.FullName (Join-Path $Root 'nvidiaProfileInspector.exe') -Force   # used by Import-NVIDIA-Profile.bat
        if ($Tool -eq 'nvprofile') {
            # Always use the installed versioned profile, not a stale ProgramData root copy.
            $nip = Join-Path $PSScriptRoot 'PUPPYOS-Base.nip'
            if (-not (Test-Path -LiteralPath $nip)) { Fail 'Bundled profile missing. Reinstall/update CuteTool.' }
            Copy-Item -LiteralPath $nip -Destination (Join-Path $Root 'PUPPYOS-Base.nip') -Force -ErrorAction Stop
            if ($NoLaunch) { L 'Profile staged; import skipped (NoLaunch).' 'Yellow'; exit 0 }
            L ('Importing NVIDIA profile: ' + $nip)
            try {
                & (Join-Path $PSScriptRoot 'PUPPYTOOL-NvidiaProfile.ps1') -Inspector $e.FullName -ProfilePath $nip -Root $Root -Silent:$SilentProfile -Once:($SilentProfile -and $env:CUTETOOL_BACKGROUND -ne '1')
            } catch { Fail ('NVIDIA profile not verified: ' + $_.Exception.Message) }
            L 'Uncapped customized profile verified; restart your games. Details: nvidia-profile.log.' 'Green'
            if (!$SilentProfile) { Start-Sleep 2 }; exit 0
        }
        if (-not $NoLaunch) { Start-Process $e.FullName -WorkingDirectory $e.DirectoryName }; Done
    }
    'nvclean' {
        $inst = Get-Installed 'nvclean'; L ("installed: {0}" -f $(if ($inst) { $inst } else { 'not installed' }))
        try {
            $rq = [System.Net.HttpWebRequest]::Create('https://sourceforge.net/projects/nvcleanstall/files/latest/download')
            $rq.Method = 'HEAD'; $rq.UserAgent = 'Wget/1.21'; $rq.AllowAutoRedirect = $true; $rq.Timeout = 30000
            $rs = $rq.GetResponse(); $final = $rs.ResponseUri.AbsoluteUri; $rs.Close()
            $name = [System.IO.Path]::GetFileName(([uri]$final).AbsolutePath)
            if ($name -notmatch '^NVCleanstall.*\.exe$') { throw "unexpected file: $name" }
            $latest = (Ver $name).ToString()
            if (Newer $latest $inst) {
                L "downloading $name..." 'Cyan'
                $f = Join-Path $env:TEMP $name
                $wc = New-Object System.Net.WebClient; $wc.Headers['User-Agent'] = 'Wget/1.21'; $wc.DownloadFile($final, $f)
                [void](Check-File $f 'TechPowerUp' -Optional)
                Get-ChildItem (Join-Path $TR 'nvclean') -Filter 'NVCleanstall*.exe' -ErrorAction SilentlyContinue | Remove-Item -Force
                Install-To 'nvclean' $f; Set-Installed 'nvclean' $latest; L "updated to $latest" 'Green'
            } else { L "up to date ($latest)" 'Green' }
        } catch { L ("update check failed: " + $_.Exception.Message) 'Yellow' }
        $e = Find-Exe 'nvclean' 'NVCleanstall*.exe'
        if (-not $e) { L 'opening the TechPowerUp download page instead' 'Yellow'; Start-Process 'https://www.techpowerup.com/download/techpowerup-nvcleanstall/'; Start-Sleep 2; exit 1 }
        L 'Guide: CuteOS Manual\NVCleanstall\README.md' 'DarkGray'
        if (-not $NoLaunch) { Start-Process $e.FullName -WorkingDirectory $e.DirectoryName }; Done
    }
    'cru' {
        Update-Cru
        $e = Find-Exe 'cru' 'CRU.exe'; if (-not $e) { Fail 'CRU.exe not found' }
        # CuteOS XG270 profile (Hyyote's 240.000 Hz timing): imported automatically (keep/revert window, 20 s auto-revert)
        $ap = Join-Path $PSScriptRoot 'Apply-CRU-Profile.ps1'
        if (Test-Path $ap) {
            if ($NoLaunch) { & $ap -Install } else { L 'applying the CuteOS XG270 240 Hz profile...' 'Cyan'; & $ap }
        }
        if (-not $NoLaunch) { Start-Process $e.FullName -WorkingDirectory $e.DirectoryName }; Done
    }
    'restart64' {
        # CRU's restart64.exe restarts the graphics driver, so new CRU resolutions / refresh rates
        # apply without a reboot. PUPPYTOOL refuses it while a game runs.
        $e = Find-Exe 'cru' 'restart64.exe'
        if (-not $e) { Update-Cru; $e = Find-Exe 'cru' 'restart64.exe' }
        if (-not $e) { Fail 'restart64.exe not found in the CRU download' }
        L 'Restarting the graphics driver: the screen goes black for a few seconds.' 'Yellow'
        L 'It normally comes back on its own; if it stays black for more than ~20 s, reboot.' 'DarkGray'
        Start-Sleep 2
        $p = Start-Process $e.FullName -WorkingDirectory $e.DirectoryName -PassThru -Wait
        L ("restart64 exit code {0}" -f $p.ExitCode) 'Green'
        # Afterburner re-applies its profile after a driver restart only when it is told to
        $ab = Join-Path ${env:ProgramFiles(x86)} 'MSI Afterburner\MSIAfterburner.exe'
        if ((Test-Path $ab) -and (Get-Process MSIAfterburner -ErrorAction SilentlyContinue)) { Start-Process $ab '-Profile1' -ErrorAction SilentlyContinue; L 'Afterburner profile 1 re-applied' 'DarkGray' }
        Start-Sleep 2; exit 0
    }
    'hwinfo' {
        $inst = Get-Installed 'hwinfo'; L ("installed: {0}" -f $(if ($inst) { $inst } else { 'not installed' }))
        try {
            $p = (Invoke-WebRequest 'https://www.hwinfo.com/download/' -UseBasicParsing -UserAgent $UA -TimeoutSec 30).Content
            $zip = [regex]::Matches($p, 'hwi_?(\d+)\.zip') | Sort-Object { [int]$_.Groups[1].Value } -Descending | Select-Object -First 1
            if (-not $zip) { throw 'no portable zip on the download page' }
            $latest = $zip.Groups[1].Value
            if ($inst -ne $latest) {
                $f = Join-Path $env:TEMP $zip.Value
                L "downloading $($zip.Value)..." 'Cyan'
                Get-File "https://www.hwinfo.com/files/$($zip.Value)" $f 'https://www.hwinfo.com/download/'
                Install-To 'hwinfo' $f
                $e = Find-Exe 'hwinfo' 'HWiNFO64.exe'; if ($e) { [void](Check-File $e.FullName 'Martin Mal|REALiX') }
                Set-Installed 'hwinfo' $latest; L "updated ($latest)" 'Green'
            } else { L "up to date ($latest)" 'Green' }
        } catch { L ("update check failed: " + $_.Exception.Message) 'Yellow' }
        $e = Find-Exe 'hwinfo' 'HWiNFO64.exe'
        if (-not $e) { Start-Process 'https://www.hwinfo.com/download/'; Fail 'HWiNFO could not be downloaded - the download page is open' }
        if (-not $NoLaunch) { Start-Process $e.FullName -WorkingDirectory $e.DirectoryName }; Done
    }
    'rawaccel' {
        $ra = Join-Path $env:ProgramFiles 'RawAccel'
        $inst = (Get-Item (Join-Path $ra 'rawaccel.exe') -ErrorAction SilentlyContinue).VersionInfo.ProductVersion
        if (-not $inst) { $inst = '1.7.1' }
        L "installed: $inst"
        try {
            $rel = Get-GitHubRelease 'RawAccelOfficial/rawaccel' '\.zip$'
            if ($rel -and (Newer $rel.ver $inst)) {
                L "Raw Accel $($rel.ver) is available. It includes a driver, so it is not updated automatically:" 'Yellow'
                L 'download it from the page that opens, close Raw Accel, run installer.exe, reboot. Your curve stays (CuteOS re-applies it at logon).' 'Yellow'
                Start-Process $rel.page
            } elseif ($rel) { L "up to date ($($rel.ver))" 'Green' }
        } catch { L ("update check failed: " + $_.Exception.Message) 'Yellow' }
        if (-not (Test-Path (Join-Path $ra 'rawaccel.exe'))) { Fail 'Raw Accel is not installed' }
        Start-Process (Join-Path $ra 'rawaccel.exe') -WorkingDirectory $ra; Done
    }
    'afterburner' {
        $ab = Join-Path ${env:ProgramFiles(x86)} 'MSI Afterburner\MSIAfterburner.exe'
        if (-not (Test-Path $ab)) { Fail 'MSI Afterburner is not installed (Manual\Tuning\Install-Afterburner.bat)' }
        L 'Afterburner checks for its own updates' 'DarkGray'
        Start-Process $ab; Done
    }
    'scewin' {
        $sce = Get-ChildItem $Manual -Directory -Filter 'SCEWIN*' -ErrorAction SilentlyContinue | Select-Object -First 1
        if (-not $sce) { Fail 'SCEWIN folder not found in CuteOS Manual' }
        $exe = Join-Path $sce.FullName 'SCEWIN_64.exe'
        if (-not (Test-Path $exe)) { Fail 'SCEWIN_64.exe not found' }
        L 'SCEWIN is a fixed tool from AMI (no updates)' 'DarkGray'
        if (-not $NoLaunch) { Start-Process $exe -WorkingDirectory $sce.FullName }; Done
    }
    default { Fail "unknown tool: $Tool" }
}
 'rustyfiles.exe'
        Initialize-RustyFiles $e
        $programs = [Environment]::GetFolderPath('Programs')
        if ($programs) {
            $shortcut = (New-Object -ComObject WScript.Shell).CreateShortcut((Join-Path $programs 'RustyFiles.lnk'))
            $shortcut.TargetPath = $e.FullName
            $shortcut.WorkingDirectory = $e.DirectoryName
            $shortcut.Save()
        }
        if (!$NoLaunch) { Start-Process -FilePath $e.FullName -WorkingDirectory $e.DirectoryName }
        Done
    }
    'explorerglass' {
        if ($NoLaunch) { Done }
        if ([Environment]::OSVersion.Version.Build -lt 22000) { Fail 'Explorer glass preview requires Windows 11.' }
        $dir = Join-Path $TR 'explorerglass'
        $dll = Find-Exe 'explorerglass' 'ExplorerBlurMica.dll'
        if (!$dll) {
            $f = Join-Path $env:TEMP ("CuteTool-glass-" + [guid]::NewGuid().ToString('N') + '.zip')
            Get-File 'https://github.com/Maplespe/ExplorerBlurMica/releases/download/2.1.0/Release_x64.zip' $f
            if ((Get-FileHash -LiteralPath $f -Algorithm SHA256).Hash -ne '71f678c2356a11a18f9b1e3935d64e035c4f3db71ecf76ff3d27878694f358d5') { Remove-Item $f -Force; Fail 'ExplorerBlurMica checksum mismatch.' }
            Install-To 'explorerglass' $f
            $dll = Find-Exe 'explorerglass' 'ExplorerBlurMica.dll'
        }
        if (!$dll) { Fail 'ExplorerBlurMica.dll not found.' }
        $cfg = Join-Path $dll.DirectoryName 'config.ini'
        if ((Test-Path -LiteralPath $cfg) -and !(Test-Path -LiteralPath "$cfg.cute-backup")) { Copy-Item -LiteralPath $cfg -Destination "$cfg.cute-backup" }
        @'
[config]
effect=1
clearAddress=true
clearBarBg=true
clearWinUIBg=true
showLine=true
[light]
r=230
g=210
b=220
a=220
[dark]
r=20
g=12
b=19
a=190
'@ | Set-Content -LiteralPath $cfg -Encoding ASCII
        $proc = Start-Process -FilePath "$env:SystemRoot\System32\regsvr32.exe" -ArgumentList @('/s', ('"{0}"' -f $dll.FullName)) -WindowStyle Hidden -Wait -PassThru
        if ($proc.ExitCode -ne 0) { Fail "Explorer glass registration exit $($proc.ExitCode)" }
        L 'Reopen File Explorer to see acrylic. If Explorer fails, hold Esc while opening it, then use Disable Explorer glass.' 'Green'
        Done
    }
    'explorerglassundo' {
        if ($NoLaunch) { Done }
        $dll = Find-Exe 'explorerglass' 'ExplorerBlurMica.dll'
        if ($dll) {
            $proc = Start-Process -FilePath "$env:SystemRoot\System32\regsvr32.exe" -ArgumentList @('/s','/u', ('"{0}"' -f $dll.FullName)) -WindowStyle Hidden -Wait -PassThru
            if ($proc.ExitCode -ne 0) { Fail "Explorer glass unregister exit $($proc.ExitCode)" }
        }
        L 'Explorer glass disabled; reopen File Explorer.' 'Green'
        Done
    }
    'kernelprofiler' {
        $e = Update-GitHubTool 'kernelprofiler' 'lxeoz/kernel-profiler' '^Kernel-Profiler-.*-win-x64\.zip$' 'kprof-gui.exe'
        if (!(Test-Path -LiteralPath (Join-Path $e.DirectoryName 'kprof.exe'))) { Fail 'Kernel Profiler recorder is missing.' }
        if (!$NoLaunch) { Start-Process -FilePath $e.FullName -WorkingDirectory $e.DirectoryName -ErrorAction Stop }
        Done
    }
    'biosedit' {
        $e = Update-GitHubTool 'biosedit' 'lxeoz/BiosEditor' '^BiosEditor.*\.(7z|zip)$' 'bios_editor.exe'
        # BiosEditor reads/writes through SCEWIN: put the PUPPYOS copy next to it (and in .\SCEWIN)
        $sce = Get-ChildItem $Manual -Directory -Filter 'SCEWIN*' -ErrorAction SilentlyContinue | Select-Object -First 1
        if ($sce) {
            foreach ($d in $e.DirectoryName, (Join-Path $e.DirectoryName 'SCEWIN')) {
                New-Item -ItemType Directory $d -Force | Out-Null
                foreach ($f in 'SCEWIN_64.exe', 'amifldrv64.sys', 'amigendrv64.sys') { Copy-Item (Join-Path $sce.FullName $f) $d -Force -ErrorAction SilentlyContinue }
            }
            L 'SCEWIN placed next to BiosEditor' 'DarkGray'
        }
        L 'Tip: Export first and keep that file as a backup; always read the Import preview.' 'Yellow'
        if (-not $NoLaunch) { Start-Process $e.FullName -WorkingDirectory $e.DirectoryName }; Done
    }
    'nvtoolkit' {
        $e = Update-GitHubTool 'nvtoolkit' 'lxeoz/NvToolKit' '^NvToolKit\.exe$' 'NvToolKit.exe'
        L 'Tip: a wrong driver DWORD can black-screen the driver - restore with %LOCALAPPDATA%\NvToolKit\NvToolKit-restore.reg (Safe Mode).' 'Yellow'
        if (-not $NoLaunch) { Start-Process $e.FullName -WorkingDirectory $e.DirectoryName }; Done
    }
    { $_ -in 'nvpi', 'nvprofile' } {
        $e = Update-GitHubTool 'nvpi' 'Orbmu2k/nvidiaProfileInspector' '\.zip$' 'nvidiaProfileInspector.exe'
        Copy-Item $e.FullName (Join-Path $Root 'nvidiaProfileInspector.exe') -Force   # used by Import-NVIDIA-Profile.bat
        if ($Tool -eq 'nvprofile') {
            # Always use the installed versioned profile, not a stale ProgramData root copy.
            $nip = Join-Path $PSScriptRoot 'PUPPYOS-Base.nip'
            if (-not (Test-Path -LiteralPath $nip)) { Fail 'Bundled profile missing. Reinstall/update CuteTool.' }
            Copy-Item -LiteralPath $nip -Destination (Join-Path $Root 'PUPPYOS-Base.nip') -Force -ErrorAction Stop
            if ($NoLaunch) { L 'Profile staged; import skipped (NoLaunch).' 'Yellow'; exit 0 }
            L ('Importing NVIDIA profile: ' + $nip)
            try {
                & (Join-Path $PSScriptRoot 'PUPPYTOOL-NvidiaProfile.ps1') -Inspector $e.FullName -ProfilePath $nip -Root $Root -Silent:$SilentProfile -Once:($SilentProfile -and $env:CUTETOOL_BACKGROUND -ne '1')
            } catch { Fail ('NVIDIA profile not verified: ' + $_.Exception.Message) }
            L 'Uncapped customized profile verified; restart your games. Details: nvidia-profile.log.' 'Green'
            if (!$SilentProfile) { Start-Sleep 2 }; exit 0
        }
        if (-not $NoLaunch) { Start-Process $e.FullName -WorkingDirectory $e.DirectoryName }; Done
    }
    'nvclean' {
        $inst = Get-Installed 'nvclean'; L ("installed: {0}" -f $(if ($inst) { $inst } else { 'not installed' }))
        try {
            $rq = [System.Net.HttpWebRequest]::Create('https://sourceforge.net/projects/nvcleanstall/files/latest/download')
            $rq.Method = 'HEAD'; $rq.UserAgent = 'Wget/1.21'; $rq.AllowAutoRedirect = $true; $rq.Timeout = 30000
            $rs = $rq.GetResponse(); $final = $rs.ResponseUri.AbsoluteUri; $rs.Close()
            $name = [System.IO.Path]::GetFileName(([uri]$final).AbsolutePath)
            if ($name -notmatch '^NVCleanstall.*\.exe$') { throw "unexpected file: $name" }
            $latest = (Ver $name).ToString()
            if (Newer $latest $inst) {
                L "downloading $name..." 'Cyan'
                $f = Join-Path $env:TEMP $name
                $wc = New-Object System.Net.WebClient; $wc.Headers['User-Agent'] = 'Wget/1.21'; $wc.DownloadFile($final, $f)
                [void](Check-File $f 'TechPowerUp' -Optional)
                Get-ChildItem (Join-Path $TR 'nvclean') -Filter 'NVCleanstall*.exe' -ErrorAction SilentlyContinue | Remove-Item -Force
                Install-To 'nvclean' $f; Set-Installed 'nvclean' $latest; L "updated to $latest" 'Green'
            } else { L "up to date ($latest)" 'Green' }
        } catch { L ("update check failed: " + $_.Exception.Message) 'Yellow' }
        $e = Find-Exe 'nvclean' 'NVCleanstall*.exe'
        if (-not $e) { L 'opening the TechPowerUp download page instead' 'Yellow'; Start-Process 'https://www.techpowerup.com/download/techpowerup-nvcleanstall/'; Start-Sleep 2; exit 1 }
        L 'Guide: CuteOS Manual\NVCleanstall\README.md' 'DarkGray'
        if (-not $NoLaunch) { Start-Process $e.FullName -WorkingDirectory $e.DirectoryName }; Done
    }
    'cru' {
        Update-Cru
        $e = Find-Exe 'cru' 'CRU.exe'; if (-not $e) { Fail 'CRU.exe not found' }
        # CuteOS XG270 profile (Hyyote's 240.000 Hz timing): imported automatically (keep/revert window, 20 s auto-revert)
        $ap = Join-Path $PSScriptRoot 'Apply-CRU-Profile.ps1'
        if (Test-Path $ap) {
            if ($NoLaunch) { & $ap -Install } else { L 'applying the CuteOS XG270 240 Hz profile...' 'Cyan'; & $ap }
        }
        if (-not $NoLaunch) { Start-Process $e.FullName -WorkingDirectory $e.DirectoryName }; Done
    }
    'restart64' {
        # CRU's restart64.exe restarts the graphics driver, so new CRU resolutions / refresh rates
        # apply without a reboot. PUPPYTOOL refuses it while a game runs.
        $e = Find-Exe 'cru' 'restart64.exe'
        if (-not $e) { Update-Cru; $e = Find-Exe 'cru' 'restart64.exe' }
        if (-not $e) { Fail 'restart64.exe not found in the CRU download' }
        L 'Restarting the graphics driver: the screen goes black for a few seconds.' 'Yellow'
        L 'It normally comes back on its own; if it stays black for more than ~20 s, reboot.' 'DarkGray'
        Start-Sleep 2
        $p = Start-Process $e.FullName -WorkingDirectory $e.DirectoryName -PassThru -Wait
        L ("restart64 exit code {0}" -f $p.ExitCode) 'Green'
        # Afterburner re-applies its profile after a driver restart only when it is told to
        $ab = Join-Path ${env:ProgramFiles(x86)} 'MSI Afterburner\MSIAfterburner.exe'
        if ((Test-Path $ab) -and (Get-Process MSIAfterburner -ErrorAction SilentlyContinue)) { Start-Process $ab '-Profile1' -ErrorAction SilentlyContinue; L 'Afterburner profile 1 re-applied' 'DarkGray' }
        Start-Sleep 2; exit 0
    }
    'hwinfo' {
        $inst = Get-Installed 'hwinfo'; L ("installed: {0}" -f $(if ($inst) { $inst } else { 'not installed' }))
        try {
            $p = (Invoke-WebRequest 'https://www.hwinfo.com/download/' -UseBasicParsing -UserAgent $UA -TimeoutSec 30).Content
            $zip = [regex]::Matches($p, 'hwi_?(\d+)\.zip') | Sort-Object { [int]$_.Groups[1].Value } -Descending | Select-Object -First 1
            if (-not $zip) { throw 'no portable zip on the download page' }
            $latest = $zip.Groups[1].Value
            if ($inst -ne $latest) {
                $f = Join-Path $env:TEMP $zip.Value
                L "downloading $($zip.Value)..." 'Cyan'
                Get-File "https://www.hwinfo.com/files/$($zip.Value)" $f 'https://www.hwinfo.com/download/'
                Install-To 'hwinfo' $f
                $e = Find-Exe 'hwinfo' 'HWiNFO64.exe'; if ($e) { [void](Check-File $e.FullName 'Martin Mal|REALiX') }
                Set-Installed 'hwinfo' $latest; L "updated ($latest)" 'Green'
            } else { L "up to date ($latest)" 'Green' }
        } catch { L ("update check failed: " + $_.Exception.Message) 'Yellow' }
        $e = Find-Exe 'hwinfo' 'HWiNFO64.exe'
        if (-not $e) { Start-Process 'https://www.hwinfo.com/download/'; Fail 'HWiNFO could not be downloaded - the download page is open' }
        if (-not $NoLaunch) { Start-Process $e.FullName -WorkingDirectory $e.DirectoryName }; Done
    }
    'rawaccel' {
        $ra = Join-Path $env:ProgramFiles 'RawAccel'
        $inst = (Get-Item (Join-Path $ra 'rawaccel.exe') -ErrorAction SilentlyContinue).VersionInfo.ProductVersion
        if (-not $inst) { $inst = '1.7.1' }
        L "installed: $inst"
        try {
            $rel = Get-GitHubRelease 'RawAccelOfficial/rawaccel' '\.zip$'
            if ($rel -and (Newer $rel.ver $inst)) {
                L "Raw Accel $($rel.ver) is available. It includes a driver, so it is not updated automatically:" 'Yellow'
                L 'download it from the page that opens, close Raw Accel, run installer.exe, reboot. Your curve stays (CuteOS re-applies it at logon).' 'Yellow'
                Start-Process $rel.page
            } elseif ($rel) { L "up to date ($($rel.ver))" 'Green' }
        } catch { L ("update check failed: " + $_.Exception.Message) 'Yellow' }
        if (-not (Test-Path (Join-Path $ra 'rawaccel.exe'))) { Fail 'Raw Accel is not installed' }
        Start-Process (Join-Path $ra 'rawaccel.exe') -WorkingDirectory $ra; Done
    }
    'afterburner' {
        $ab = Join-Path ${env:ProgramFiles(x86)} 'MSI Afterburner\MSIAfterburner.exe'
        if (-not (Test-Path $ab)) { Fail 'MSI Afterburner is not installed (Manual\Tuning\Install-Afterburner.bat)' }
        L 'Afterburner checks for its own updates' 'DarkGray'
        Start-Process $ab; Done
    }
    'scewin' {
        $sce = Get-ChildItem $Manual -Directory -Filter 'SCEWIN*' -ErrorAction SilentlyContinue | Select-Object -First 1
        if (-not $sce) { Fail 'SCEWIN folder not found in CuteOS Manual' }
        $exe = Join-Path $sce.FullName 'SCEWIN_64.exe'
        if (-not (Test-Path $exe)) { Fail 'SCEWIN_64.exe not found' }
        L 'SCEWIN is a fixed tool from AMI (no updates)' 'DarkGray'
        if (-not $NoLaunch) { Start-Process $exe -WorkingDirectory $sce.FullName }; Done
    }
    default { Fail "unknown tool: $Tool" }
}
