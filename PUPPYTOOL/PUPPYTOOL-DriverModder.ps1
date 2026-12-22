<#
    PUPPYTOOL-DriverModder.ps1 - CuteOS NVIDIA driver manager
    You pick a Game Ready driver from NVIDIA's list (or a package you already have); this downloads it from NVIDIA,
    checks it, shows exactly what will be installed and why, and lets NVIDIA's own setup install only those parts.

      MINIMAL   the display driver alone
      GAMING    + NVIDIA Control Panel, + HDMI/DisplayPort sound, USB-C or PhysX only if this PC uses them
      CUSTOM    you tick the parts; whatever a part requires is added from NVIDIA's own manifests

    Checked before anything is installed: the address is NVIDIA's, the installer is signed by NVIDIA Corporation, the
    driver lists this exact card for this Windows build, and the INF and every file it installs really are in the signed
    catalog (not just "a signed catalog is there").
    Kept for going back: the driver you have now is exported as its original signed package (Drivers\previous), with the
    adapter's registry key and the NVIDIA profile database. If the card is not OK after an install, that package is put
    back by itself; the 'Go back' button does the same later, without internet.
    The driver files themselves are NOT modified: NVIDIA/Microsoft signatures stay valid, no test signing (Vanguard /
    anti-cheat safe). Setup runs with NVIDIA's own switches: -s (silent), -clean, -n (no restart).
    After the reboot the driver is checked once more. Log: C:\ProgramData\PUPPYOS\driver-modder.log
    History (version, size, services, background use): C:\ProgramData\PUPPYOS\driver-history.jsonl

      -Verify   the check after the reboot (runs once by itself)
#>
param([switch]$Verify)
$ErrorActionPreference = 'Stop'
$Root = Join-Path $env:ProgramData 'PUPPYOS'
$Store = Join-Path $Root 'Drivers'
New-Item -ItemType Directory $Store -Force | Out-Null
[Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
Add-Type -AssemblyName System.Windows.Forms, System.Drawing
Add-Type -Path (Join-Path $PSScriptRoot 'PUPPYTOOL-Driver.cs') -ReferencedAssemblies System.Xml
$Prev = Join-Path $Store 'previous'
$History = Join-Path $Root 'driver-history.jsonl'
$PendingFile = Join-Path $Root 'driver-verify.pending'
$build = [int](Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion').CurrentBuildNumber
$arch = $(if ($env:PROCESSOR_ARCHITECTURE -eq 'ARM64') { 'arm64' } else { 'amd64' })
function FileLog($m) { Add-Content -LiteralPath (Join-Path $Root 'driver-modder.log') -Value ((Get-Date -Format 'yyyy-MM-dd HH:mm:ss  ') + $m) -ErrorAction SilentlyContinue }
function Add-History($what, $extra) {
    try { $fp = [DriverLib]::Footprint(5); $h = [ordered]@{ Event = $what; Date = (Get-Date -Format s); Version = $fp.Version; StoreMb = [Math]::Round($fp.StoreMb); Files = $fp.Files; Services = @($fp.ServiceNames); Processes = @($fp.ProcessNames); WorkingSetMb = [Math]::Round($fp.WorkingSetMb); CpuMsPerMinute = [Math]::Round($fp.CpuMsPerMinute); KernelModules = @($fp.ModuleNames) }; foreach ($k in $extra.Keys) { $h[$k] = $extra[$k] }; Add-Content -LiteralPath $History -Value ([pscustomobject]$h | ConvertTo-Json -Compress -Depth 4) -Encoding UTF8 } catch { FileLog ('history: ' + $_.Exception.Message) }
}
# after the reboot: is the driver that was installed really the one running, signed, and is the card OK?
if ($Verify) {
    if (-not (Test-Path $PendingFile)) { exit 0 }
    $pend = Get-Content $PendingFile -Raw | ConvertFrom-Json; Start-Sleep -Seconds 20
    $card = Get-PnpDevice -Class Display -PresentOnly -ErrorAction SilentlyContinue | Where-Object { $_.InstanceId -match 'VEN_10DE' } | Select-Object -First 1
    $drv = Get-CimInstance Win32_PnPSignedDriver -ErrorAction SilentlyContinue | Where-Object { $_.DeviceID -eq $card.InstanceId } | Select-Object -First 1
    $good = $card -and $card.Status -eq 'OK' -and $drv.IsSigned -and [DriverLib]::ShortVersion($drv.DriverVersion) -eq $pend.Version
    FileLog ('after the reboot: card {0}, driver {1}, signed {2} by {3} -> {4}' -f $card.Status, [DriverLib]::ShortVersion($drv.DriverVersion), $drv.IsSigned, $drv.Signer, $(if ($good) { 'OK' } else { 'NOT OK - open the driver manager and use Go back' }))
    Add-History $(if ($good) { 'verified after reboot' } else { 'failed after reboot' }) @{ Packages = @($pend.Packages) }
    Remove-Item $PendingFile -Force -ErrorAction SilentlyContinue
    if (-not $good) { [void][Windows.Forms.MessageBox]::Show('The new graphics driver did not pass the check after the restart. Open CuteTool > Driver manager > Install a driver and choose Go back to return to the previous one.', 'CuteOS driver manager', 'OK', 'Warning') }
    exit 0
}

# 7-Zip console (official, ip7z/7zip release 25.01) - pinned by hash
$SevenZipUrl = 'https://github.com/ip7z/7zip/releases/download/25.01/7zr.exe'
$SevenZipSha = '27CBE3D5804AD09E90BBCAA916DA0D5C3B0BE9462D0E0FB6CB54BE5ED9030875'
# NVIDIA driver list: GeForce RTX 30 series, Windows 10/11 64-bit, DCH, WHQL, Game Ready
$ListUrl = 'https://gfwsl.geforce.com/services_toolkit/services/com/nvidia/services/AjaxDriverService.php?func=DriverManualLookup&psid=120&pfid=929&osID=57&languageCode=1033&isWHQL=1&dch=1&upCRD=0&sort1=0&numberOfResults=25'

# ---------------------------------------------------------------- UI
# Orbit colours: near-black plum, cinnabar, warm ivory
$bg = [Drawing.Color]::FromArgb(22, 15, 17); $panel = [Drawing.Color]::FromArgb(36, 23, 25); $fg = [Drawing.Color]::FromArgb(255, 241, 217); $acc = [Drawing.Color]::FromArgb(255, 121, 109); $mut = [Drawing.Color]::FromArgb(150, 130, 128)
$f = New-Object Windows.Forms.Form
$f.Text = 'CuteOS NVIDIA driver manager'; $f.ClientSize = New-Object Drawing.Size(760, 742); $f.StartPosition = 'CenterScreen'; $f.BackColor = $bg; $f.ForeColor = $fg
$f.FormBorderStyle = 'FixedSingle'; $f.MaximizeBox = $false; $f.Font = New-Object Drawing.Font('Segoe UI', 9.5)
$head = New-Object Windows.Forms.Label; $head.Location = '20,14'; $head.Size = '720,48'; $head.Font = New-Object Drawing.Font('Segoe UI Semibold', 10.5); $f.Controls.Add($head)
$lv = New-Object Windows.Forms.ListView; $lv.Location = '20,72'; $lv.Size = '720,250'; $lv.View = 'Details'; $lv.FullRowSelect = $true; $lv.MultiSelect = $false
$lv.BackColor = $panel; $lv.ForeColor = $fg; $lv.BorderStyle = 'None'; $lv.HideSelection = $false
[void]$lv.Columns.Add('Version', 100); [void]$lv.Columns.Add('Released', 125); [void]$lv.Columns.Add('Driver', 470)
$f.Controls.Add($lv)
function Box($text, $x, $y) { $c = New-Object Windows.Forms.CheckBox; $c.Text = $text; $c.Location = New-Object Drawing.Point($x, $y); $c.AutoSize = $true; $f.Controls.Add($c); $c }
function Radio($text, $x) { $c = New-Object Windows.Forms.RadioButton; $c.Text = $text; $c.Location = New-Object Drawing.Point($x, 334); $c.AutoSize = $true; $c.Font = New-Object Drawing.Font('Segoe UI Semibold', 9.5); $f.Controls.Add($c); $c }
$rMin = Radio 'Minimal' 20; $rGame = Radio 'Gaming' 130; $rCustom = Radio 'Custom' 240
$hint = New-Object Windows.Forms.Label; $hint.Location = '20,362'; $hint.Size = '720,40'; $hint.ForeColor = [Drawing.Color]::FromArgb(214, 182, 170); $f.Controls.Add($hint)
$kCpl = Box 'NVIDIA Control Panel' 20 406
$kAud = Box 'HDMI / DisplayPort sound' 200 406
$kPhx = Box 'PhysX (old games)' 400 406
$kUsb = Box 'USB-C port driver' 560 406
$kKeep = Box 'Keep the installer (about 800 MB) so it can be installed again without internet' 20 432
$needs = [DriverLib]::Needs(); $need = @{}; foreach ($n in $needs) { $need[$n.Package] = $n }
function Set-Preset {
    $c = $rCustom.Checked; foreach ($b in $kCpl, $kAud, $kPhx, $kUsb) { $b.AutoCheck = $c; $b.ForeColor = $(if ($c) { $fg } else { $mut }) }
    if ($rMin.Checked) { $kCpl.Checked = $false; $kAud.Checked = $false; $kPhx.Checked = $false; $kUsb.Checked = $false; $hint.Text = 'Only the display driver. No Control Panel, no sound over HDMI or DisplayPort.' + $(if ($need['HDAudio.Driver'].Needed) { ' This PC uses that sound now: ' + $need['HDAudio.Driver'].Reason + '.' } else { '' }) }
    elseif ($rGame.Checked) { $kCpl.Checked = $true; $kAud.Checked = $need['HDAudio.Driver'].Needed; $kPhx.Checked = $need['Display.PhysX'].Needed; $kUsb.Checked = $need['USBC'].Needed; $hint.Text = 'Display driver and Control Panel, plus what this PC uses. Sound: ' + $need['HDAudio.Driver'].Reason + '. PhysX: ' + $need['Display.PhysX'].Reason + '.' }
    else { $hint.Text = 'Tick what you want. Parts that something needs are added by themselves, and you see the full list before the install.' }
}
$rMin.Add_CheckedChanged({ Set-Preset }); $rGame.Add_CheckedChanged({ Set-Preset }); $rCustom.Add_CheckedChanged({ Set-Preset }); $rMin.Checked = $true
function Btn($text, $x, $w, $color) { $b = New-Object Windows.Forms.Button; $b.Text = $text; $b.Location = New-Object Drawing.Point($x, 462); $b.Size = New-Object Drawing.Size($w, 42); $b.FlatStyle = 'Flat'; $b.BackColor = $color; $b.ForeColor = $fg; $f.Controls.Add($b); $b }
$go = Btn 'Download, check and install' 20 340 $acc; $go.ForeColor = $bg
$fromFile = Btn 'Use a package I have' 370 180 $panel
$back = Btn 'Go back' 560 180 $panel
$bar = New-Object Windows.Forms.ProgressBar; $bar.Location = '20,514'; $bar.Size = '720,10'; $f.Controls.Add($bar)
$log = New-Object Windows.Forms.TextBox; $log.Location = '20,534'; $log.Size = '720,188'; $log.Multiline = $true; $log.ScrollBars = 'Vertical'; $log.ReadOnly = $true
$log.BackColor = $panel; $log.ForeColor = [Drawing.Color]::FromArgb(222, 205, 198); $log.BorderStyle = 'None'; $log.Font = New-Object Drawing.Font('Consolas', 9); $f.Controls.Add($log)

function L($m) {
    $l = '{0}  {1}' -f (Get-Date -Format 'HH:mm:ss'), $m
    $log.AppendText($l + "`r`n"); [Windows.Forms.Application]::DoEvents()
    Add-Content -LiteralPath (Join-Path $Root 'driver-modder.log') -Value ((Get-Date -Format 'yyyy-MM-dd ') + $l) -ErrorAction SilentlyContinue
}
function Pump { [Windows.Forms.Application]::DoEvents() }
function WaitProc($p, $maxSec) { $t = [Diagnostics.Stopwatch]::StartNew(); while (-not $p.HasExited -and $t.Elapsed.TotalSeconds -lt $maxSec) { Start-Sleep -Milliseconds 100; Pump }; return $p.HasExited }

function Installed-Version {
    $v = (Get-CimInstance Win32_VideoController -ErrorAction SilentlyContinue | Where-Object { $_.Name -match 'NVIDIA' } | Select-Object -First 1).DriverVersion
    if (-not $v) { return '' }
    $d = $v -replace '\.', ''; if ($d.Length -lt 5) { return '' }
    $d = $d.Substring($d.Length - 5); return ('{0}.{1}' -f $d.Substring(0, 3), $d.Substring(3))
}
$gpu = Get-PnpDevice -Class Display -PresentOnly -ErrorAction SilentlyContinue | Where-Object { $_.InstanceId -match 'VEN_10DE' } | Select-Object -First 1
$devId = if ($gpu -and $gpu.InstanceId -match 'DEV_([0-9A-F]{4})') { $Matches[1] } else { '' }
$head.Text = ('GPU: {0}   |   installed driver: {1}' -f $(if ($gpu) { $gpu.FriendlyName } else { 'no NVIDIA GPU found' }), $(if (Installed-Version) { Installed-Version } else { 'none' })) + "`r`nPick a driver and what goes with it. You see the full list of parts before anything is installed."

# plain read loop: progress bar + a responsive window, no background events
function Download($url, $dest) {
    $req = [Net.HttpWebRequest]::Create($url); $req.UserAgent = 'Mozilla/5.0 (Windows NT 10.0; Win64; x64)'; $req.Timeout = 60000; $req.ReadWriteTimeout = 60000
    $resp = $req.GetResponse(); $total = $resp.ContentLength; $in = $resp.GetResponseStream(); $out = [IO.File]::Create($dest)
    try {
        $buf = New-Object byte[] 1048576; $sum = 0
        while (($n = $in.Read($buf, 0, $buf.Length)) -gt 0) {
            $out.Write($buf, 0, $n); $sum += $n
            if ($total -gt 0) { $bar.Value = [Math]::Min(100, [int](100 * $sum / $total)) }
            Pump
        }
        if ($total -gt 0 -and $sum -lt $total) { throw ('download incomplete ({0:N0} of {1:N0} MB)' -f ($sum / 1MB), ($total / 1MB)) }
    } finally { $out.Close(); $in.Close(); $resp.Close() }
}

function Get-7z {
    $z = Join-Path $Root 'Tools\7zr.exe'
    if ((Test-Path $z) -and (Get-FileHash $z -Algorithm SHA256).Hash -eq $SevenZipSha) { return $z }
    New-Item -ItemType Directory (Split-Path $z) -Force | Out-Null
    L 'downloading 7-Zip console (7zr.exe 25.01, official GitHub release)'
    Invoke-WebRequest $SevenZipUrl -OutFile $z -UseBasicParsing -TimeoutSec 60
    if ((Get-FileHash $z -Algorithm SHA256).Hash -ne $SevenZipSha) { Remove-Item $z -Force; throw '7zr.exe hash does not match the pinned one - stopped' }
    return $z
}

function Extract($z, $exe, $dir, [string[]]$items) {
    $a = @('x', '-y', ('-o"{0}"' -f $dir), ('"{0}"' -f $exe)) + @($items | ForEach-Object { '"' + $_ + '"' })
    $p = Start-Process $z -ArgumentList $a -PassThru -WindowStyle Hidden
    if (-not (WaitProc $p 900)) { try { $p.Kill() } catch { }; throw '7-Zip extraction timed out after 15 minutes' }
    return $p.ExitCode
}

# ---------------------------------------------------------------- driver list
$rels = @()
try {
    $r = Invoke-RestMethod $ListUrl -UseBasicParsing -TimeoutSec 30
    foreach ($i in @($r.IDS)) {
        $d = $i.downloadInfo; if (-not $d) { continue }
        $rels += [pscustomobject]@{ Version = [string]$d.Version; Date = [string]$d.ReleaseDateTime; Name = [uri]::UnescapeDataString([string]$d.Name); Url = [string]$d.DownloadURL }
    }
} catch { }
if (-not $rels.Count) { L ("couldn't get NVIDIA's driver list - check the internet connection") }
foreach ($x in $rels) {
    $it = New-Object Windows.Forms.ListViewItem($x.Version); [void]$it.SubItems.Add(($x.Date -replace '^\w+, ', '')); [void]$it.SubItems.Add($x.Name); $it.Tag = $x
    if ($x.Version -eq (Installed-Version)) { $it.ForeColor = $acc; $it.SubItems[2].Text += '   (installed)' }
    [void]$lv.Items.Add($it)
}
if ($lv.Items.Count) { $lv.Items[0].Selected = $true }

# ---------------------------------------------------------------- the job
function Test-Package($exe, [switch]$DeleteBad) {
    $sig = Get-AuthenticodeSignature $exe
    L ('signature: {0} | {1}' -f $sig.Status, $(if ($sig.SignerCertificate) { $sig.SignerCertificate.Subject } else { '-' }))
    if ($sig.Status -ne 'Valid' -or -not [DriverLib]::IsNvidiaSubject($sig.SignerCertificate.Subject)) { if ($DeleteBad) { Remove-Item $exe -Force }; throw 'this is not a valid NVIDIA-signed package - stopped' }
}
# the running driver as its original signed package + the settings around it. Returns the folder or ''
function Backup-Driver {
    if (-not $gpu) { return '' }
    $v = Installed-Version; $inf = (Get-PnpDeviceProperty -InstanceId $gpu.InstanceId -KeyName 'DEVPKEY_Device_DriverInfPath' -ErrorAction SilentlyContinue).Data
    if (-not $v -or $inf -notmatch '^oem\d+\.inf$') { L 'no NVIDIA driver to keep (Windows is using its basic one)'; return '' }
    $to = Join-Path $Prev $v; if (Test-Path (Join-Path $to 'ok.txt')) { L ("driver {0} is already kept for going back" -f $v); return $to }
    Remove-Item $to -Recurse -Force -ErrorAction SilentlyContinue; New-Item -ItemType Directory $to -Force | Out-Null
    L ('keeping the current driver {0} as its signed package ({1})...' -f $v, $inf)
    $q = Start-Process pnputil.exe -ArgumentList @('/export-driver', $inf, ('"{0}"' -f $to)) -PassThru -WindowStyle Hidden
    if (-not (WaitProc $q 600) -or $q.ExitCode -ne 0 -or -not @(Get-ChildItem $to -Filter '*.inf').Count) { Remove-Item $to -Recurse -Force -ErrorAction SilentlyContinue; throw 'the current driver could not be kept - stopped before changing anything' }
    $chk = [DriverLib]::CheckPackage(@(Get-ChildItem $to -Filter '*.inf')[0].FullName, $false, $null); if (-not $chk.Ok) { throw ('the kept driver did not verify: ' + $chk.Why) }
    $cls = (Get-PnpDeviceProperty -InstanceId $gpu.InstanceId -KeyName 'DEVPKEY_Device_Driver' -ErrorAction SilentlyContinue).Data
    if ($cls) { & reg.exe export ('HKLM\SYSTEM\CurrentControlSet\Control\Class\' + $cls) (Join-Path $to 'adapter-settings.reg') /y 2>&1 | Out-Null }
    New-Item -ItemType Directory (Join-Path $to 'Drs') -Force | Out-Null; Copy-Item (Join-Path $env:ProgramData 'NVIDIA Corporation\Drs\*.bin') (Join-Path $to 'Drs') -Force -ErrorAction SilentlyContinue
    Set-Content (Join-Path $to 'ok.txt') ("{0} kept {1}" -f $v, (Get-Date -Format s))
    # one previous version is enough
    Get-ChildItem $Prev -Directory | Where-Object { $_.Name -ne $v } | Remove-Item -Recurse -Force -ErrorAction SilentlyContinue
    return $to
}
function Restore-Driver($from) {
    $inf = @(Get-ChildItem $from -Filter '*.inf')[0]; $chk = [DriverLib]::CheckPackage($inf.FullName, $false, $null); if (-not $chk.Ok) { throw ('the kept driver did not verify: ' + $chk.Why) }
    $cur = (Get-PnpDeviceProperty -InstanceId $gpu.InstanceId -KeyName 'DEVPKEY_Device_DriverInfPath' -ErrorAction SilentlyContinue).Data; $bad = Installed-Version; $want = Split-Path $from -Leaf
    L ('putting driver {0} back (signed package, no internet needed)...' -f $want)
    # Windows prefers the newer driver, so the newer package has to leave the store first
    if ($cur -match '^oem\d+\.inf$' -and $bad -ne $want) { $q = Start-Process pnputil.exe -ArgumentList @('/delete-driver', $cur, '/uninstall', '/force') -PassThru -WindowStyle Hidden; [void](WaitProc $q 600); L ('driver {0} removed (exit code {1})' -f $bad, $q.ExitCode) }
    $q = Start-Process pnputil.exe -ArgumentList @('/add-driver', ('"{0}"' -f $inf.FullName), '/install') -PassThru -WindowStyle Hidden; [void](WaitProc $q 900); L ('install exit code {0}' -f $q.ExitCode)
    & pnputil.exe /scan-devices 2>&1 | Out-Null; for ($i = 0; $i -lt 60 -and (Installed-Version) -ne $want; $i++) { Start-Sleep -Milliseconds 500; Pump }
    $ok = (Installed-Version) -eq $want; L ('driver now: {0}' -f (Installed-Version)); if ($ok) { Add-History 'went back' @{ From = $bad } }; return $ok
}
$back.Add_Click({
    $k = @(Get-ChildItem $Prev -Directory -ErrorAction SilentlyContinue | Where-Object { Test-Path (Join-Path $_.FullName 'ok.txt') })[0]
    if (-not $k) { [void][Windows.Forms.MessageBox]::Show('There is no previous driver yet. One is kept each time you install a driver here.', 'CuteOS driver manager'); return }
    if ([Windows.Forms.MessageBox]::Show(("Go back to driver {0}? The screen goes black for a moment. Close your games first; a restart finishes it." -f $k.Name), 'CuteOS driver manager', 'YesNo', 'Question') -ne 'Yes') { return }
    $go.Enabled = $false; $fromFile.Enabled = $false; $back.Enabled = $false
    try { if (-not (Restore-Driver $k.FullName)) { L 'the previous driver is not active yet - restart Windows, then look here again' } else { L 'done - restart Windows to finish' } } catch { L ('STOPPED: ' + $_.Exception.Message) } finally { $go.Enabled = $true; $fromFile.Enabled = $true; $back.Enabled = $true }
})
$fromFile.Add_Click({
    $o = New-Object Windows.Forms.OpenFileDialog; $o.Filter = 'NVIDIA driver package|*.exe'; if (Test-Path $Store) { $o.InitialDirectory = $Store }
    if ($o.ShowDialog() -ne 'OK') { return }
    if ((Split-Path $o.FileName -Leaf) -notmatch '^(\d{3}\.\d{2})') { L 'the file name must start with the version, like 621.47-desktop-win10-win11-64bit-international-dch-whql.exe'; return }
    Start-Install ([pscustomobject]@{ Version = $Matches[1]; Url = ''; File = $o.FileName })
})
$go.Add_Click({ if ($lv.SelectedItems.Count) { Start-Install $lv.SelectedItems[0].Tag } })

function Start-Install($x) {
    $own = [bool]$x.File; $prevDir = ''; $changed = $false
    $ans = [Windows.Forms.MessageBox]::Show((($(if ($own) { "Check this {0} package and prepare it?" } else { "Download driver {0} and check it?" }) + "`r`n`r`nNothing is installed yet: you see the list of parts first.") -f $x.Version), 'CuteOS driver manager', 'YesNo', 'Question')
    if ($ans -ne 'Yes') { return }
    foreach ($c in $go, $fromFile, $back, $lv) { $c.Enabled = $false }
    try {
        L ('===== {0} | {1} | CPL={2} HDAudio={3} PhysX={4} USBC={5} | GPU DEV_{6} | Windows build {7}' -f $x.Version, $(if ($rMin.Checked) { 'MINIMAL' } elseif ($rGame.Checked) { 'GAMING' } else { 'CUSTOM' }), $kCpl.Checked, $kAud.Checked, $kPhx.Checked, $kUsb.Checked, $devId, $build)
        $free = (New-Object IO.DriveInfo ($env:SystemDrive)).AvailableFreeSpace / 1GB; if ($free -lt 8) { throw ('not enough free space: {0:0.0} GB, about 8 GB are needed while installing' -f $free) }
        # 1. the package: yours, one kept earlier, or a download from NVIDIA
        $exe = $(if ($own) { $x.File } else { Join-Path $Store ('{0}.exe' -f $x.Version) })
        if (-not $own) {
            if (-not (Test-Path $exe) -or (Get-Item $exe).Length -lt 100MB) {
                $u = [DriverLib]::CheckUrl($x.Url); if ($u) { throw ('the download address was refused: ' + $u) }
                L ('downloading {0}' -f $x.Url); Download $x.Url ($exe + '.part'); Move-Item ($exe + '.part') $exe -Force
            } else { L 'using the package downloaded earlier' }
        }
        Test-Package $exe -DeleteBad:(-not $own)

        # 2. Extract the COMPLETE signed NVIDIA package.
        # NVI2/setup.cfg may reference NvApp and other sibling payload directories even
        # when only Display.Driver is selected. Pruning those directories before setup
        # causes ERROR_PATH_NOT_FOUND (0x80070003). Keep the installer tree intact.
        $z = Get-7z
        $dir = Join-Path $env:TEMP ('PUPPYOS-NV-' + $x.Version); Remove-Item $dir -Recurse -Force -ErrorAction SilentlyContinue
        L 'extracting the complete NVIDIA package; component selection is passed to NVIDIA Setup'
        $bar.Value = 0
        $rc = Extract $z $exe $dir @()
        if ($rc -gt 1 -or -not (Test-Path (Join-Path $dir 'Display.Driver')) -or -not (Test-Path (Join-Path $dir 'setup.exe')) -or -not (Test-Path (Join-Path $dir 'NVI2'))) {
            throw "7-Zip couldn't extract a complete NVIDIA package (exit code $rc)"
        }
        # 3. the driver must list this exact card for this Windows build
        $dd = Join-Path $dir 'Display.Driver'; $infFile = ''
        if ($gpu) {
            $m = [DriverLib]::FindInf($dd, [DriverLib]::HardwareIds($gpu.InstanceId), $build, $arch)
            if (-not $m.Ok) { throw ("this driver does not fit: " + $m.Why) }
            $infFile = $m.Inf; L ('your card is supported: {0} in {1} ({2}, for Windows build {3} and newer)' -f $m.HardwareId, (Split-Path $m.Inf -Leaf), $(if ($m.Exact) { "listed for this board" } else { 'general entry for this chip' }), $m.MinBuild)
        }
        $catalogs = @(Get-ChildItem $dd -Filter '*.cat' -Recurse -File)
        if ($catalogs.Count -eq 0) { throw 'no driver catalog (.cat) found in Display.Driver - package integrity check failed' }
        foreach ($cat in $catalogs) {
            $csig = Get-AuthenticodeSignature -LiteralPath $cat.FullName
            if ($csig.Status -ne 'Valid' -or -not $csig.SignerCertificate) { throw ('driver catalog signature invalid: ' + $cat.Name + ' (' + $csig.Status + ')') }
        }
        if ($infFile) {
            $c = [DriverLib]::CheckPackage($infFile, $true, [Action[string]]{ param($n) Pump }); if (-not $c.Ok) { throw ('driver files: ' + $c.Why) }
            L ('all {0} driver files are in the signed catalog ({1})' -f $c.Checked, ($c.Signer -replace '^CN=([^,]+),.*$', '$1'))
        }
        L 'original INF/CAT/SYS files are not modified; the complete package stays together for NVIDIA Setup'

        # 4. what NVIDIA Setup will install: names and requirements come from the package's own manifests
        $all = [DriverLib]::Packages($dir)
        $packages = @('Display.Driver')
        if ($kAud.Checked) { $packages += 'HDAudio.Driver' }
        if ($kPhx.Checked) { $packages += 'Display.PhysX' }
        if ($kUsb.Checked) { $packages += 'USBC' }
        if ($kCpl.Checked) { $cp = [DriverLib]::ControlPanelPackage($all); if ($cp) { $packages += $cp } else { L 'this package has no Control Panel - get it from the Microsoft Store' } }
        $plan = [DriverLib]::Plan($all, [string[]]$packages)
        if (-not $plan.Ok) { throw ('parts missing from this package: ' + (@($plan.Missing | ForEach-Object { $_ + ' (' + $plan.Because[$_] + ')' }) -join ', ')) }
        foreach ($n in $packages) { if ($n -eq 'Display.Driver') { continue }; foreach ($i2 in @(Get-ChildItem (Join-Path $dir $all[$n].Folder) -Filter '*.inf' -ErrorAction SilentlyContinue)) { $c = [DriverLib]::CheckPackage($i2.FullName, $false, $null); if (-not $c.Ok) { throw ($n + ': ' + $c.Why) } } }
        $txt = "Will be installed:`r`n" + (@($plan.Selected | ForEach-Object { '   ' + $_ }) -join "`r`n")
        if ($plan.Added.Count) { $txt += "`r`n`r`nAdded because something needs it:`r`n" + (@($plan.Added | ForEach-Object { '   ' + $_ + ' - ' + $plan.Because[$_] }) -join "`r`n") }
        $txt += "`r`n`r`nLeft out:`r`n   " + ($plan.Left -join ', ')
        if (-not $kAud.Checked -and $need['HDAudio.Driver'].Needed) { $txt += "`r`n`r`nSound will stop on: " + ($need['HDAudio.Driver'].Reason -replace '^in use: ', '') }
        L ($txt -replace "`r`n", ' | ')
        if ([Windows.Forms.MessageBox]::Show($txt + "`r`n`r`nInstall now? The screen goes black a few times. Close your games first; a restart is needed at the end.", ('Driver ' + $x.Version), 'YesNo', 'Question') -ne 'Yes') { L 'cancelled - nothing was changed'; Remove-Item $dir -Recurse -Force -ErrorAction SilentlyContinue; return }
        $prevDir = Backup-Driver
        Add-History 'before install' @{ Next = $x.Version }
        $setupArgs = @('-s', '-clean', '-n') + $packages
        foreach ($n in 'MSIAfterburner', 'RTSS') { Get-Process $n -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue }
        L ('installing selected NVIDIA package(s): ' + ($packages -join ', ') + ' - the screen will flicker...')
        $bar.Style = 'Marquee'
        $before = Installed-Version; $changed = $true
        $p = Start-Process (Join-Path $dir 'setup.exe') -ArgumentList $setupArgs -PassThru -WorkingDirectory $dir
        if (-not (WaitProc $p 1500)) { try { $p.Kill() } catch { }; throw 'NVIDIA setup timed out after 25 minutes' }
        $bar.Style = 'Blocks'; $bar.Value = 100
        L ('setup exit code {0}' -f $p.ExitCode)
        if ($p.ExitCode -notin @(0, 1)) { throw ('NVIDIA Setup failed with exit code ' + $p.ExitCode + '; full package and logs retained for diagnosis') }
        $now = Installed-Version
        L ('driver now: {0} (before: {1})' -f $(if ($now) { $now } else { 'unknown' }), $before)
        if ($now -ne $x.Version) { throw ('driver installation did not verify: expected {0}, detected {1}; original package retained for rollback' -f $x.Version, $(if ($now) { $now } else { 'unknown' })) }
        $gpuAfter = Get-PnpDevice -Class Display -PresentOnly -ErrorAction SilentlyContinue | Where-Object { $_.InstanceId -match 'VEN_10DE' } | Select-Object -First 1
        if (-not $gpuAfter -or $gpuAfter.Status -ne 'OK') { throw 'NVIDIA display device did not return to PnP Status OK; do not continue without checking Device Manager' }
        L ('PnP verification: {0} | {1}' -f $gpuAfter.FriendlyName, $gpuAfter.Status)
        $changed = $false   # from here on the driver itself is fine; nothing below makes it go back

        # 6. barebone extras + PUPPYOS settings back
        if (-not $kCpl.Checked) {
            Get-AppxPackage -AllUsers -Name '*NVIDIAControlPanel*' -ErrorAction SilentlyContinue | Remove-AppxPackage -AllUsers -ErrorAction SilentlyContinue
            Get-AppxProvisionedPackage -Online -ErrorAction SilentlyContinue | Where-Object { $_.DisplayName -like '*NVIDIAControlPanel*' } | Remove-AppxProvisionedPackage -Online -ErrorAction SilentlyContinue | Out-Null
            # Do not disable NVDisplay.ContainerLocalSystem: it is shared by NVIDIA display
            # features and may be needed by later Control Panel / driver components.
            L 'NVIDIA Control Panel package removed; shared display container service left intact'
        }
        foreach ($k in @(@('HKLM:\SOFTWARE\NVIDIA Corporation\NvControlPanel2\Client', 'OptInOrOutPreference'),
                         @('HKLM:\SOFTWARE\NVIDIA Corporation\Global\FTS', 'EnableRID44231'),
                         @('HKLM:\SOFTWARE\NVIDIA Corporation\Global\FTS', 'EnableRID64640'),
                         @('HKLM:\SOFTWARE\NVIDIA Corporation\Global\FTS', 'EnableRID66610'))) {
            New-Item -Path $k[0] -Force -ErrorAction SilentlyContinue | Out-Null
            New-ItemProperty -Path $k[0] -Name $k[1] -Value 0 -PropertyType DWord -Force -ErrorAction SilentlyContinue | Out-Null
        }
        L 'NVIDIA telemetry opt-out set'
        $nvServices = @(Get-Service -ErrorAction SilentlyContinue | Where-Object { $_.Name -match '^NV' } | ForEach-Object { $_.Name + '=' + $_.Status + '/' + $_.StartType })
        L ('remaining NVIDIA services: ' + $(if ($nvServices.Count) { $nvServices -join '; ' } else { 'none detected' }))
        $nvApps = @(Get-AppxPackage -AllUsers -ErrorAction SilentlyContinue | Where-Object { $_.Name -match 'NVIDIA|GeForce|FrameView' } | ForEach-Object { $_.Name })
        L ('remaining NVIDIA AppX packages: ' + $(if ($nvApps.Count) { $nvApps -join '; ' } else { 'none detected' }))
        $gpuPs = Join-Path $Root 'PUPPYOS-GPU.ps1'
        if (Test-Path $gpuPs) { & $gpuPs; L 'dynamic P-states off re-applied (active after the reboot)' }
        $nvpi = Join-Path $Root 'nvidiaProfileInspector.exe'; $nip = Join-Path $Root 'PUPPYOS-Base.nip'
        if ((Test-Path $nvpi) -and (Test-Path $nip)) {
            $q = Start-Process $nvpi -ArgumentList @('-silentImport', ('"{0}"' -f $nip)) -PassThru -WindowStyle Hidden
            if ((WaitProc $q 60) -and $q.ExitCode -eq 0) { L 'PUPPYOS NVIDIA profile import command completed (verify profile in NVIDIA Profile Inspector if needed)' } else { $q | Stop-Process -Force -ErrorAction SilentlyContinue; L 'profile import failed or timed out - import PUPPYOS-Base.nip by hand' }
        }
        if ($gpu) {
            $ap = Get-ItemProperty ("HKLM:\SYSTEM\CurrentControlSet\Enum\{0}\Device Parameters\Interrupt Management\Affinity Policy" -f $gpu.InstanceId) -ErrorAction SilentlyContinue
            L ('GPU interrupt pin: {0}' -f $(if ($ap -and $ap.DevicePolicy -eq 4) { 'still set' } else { 'NOT set - set it again (GPU -> CPU 0)' }))
        }
        Start-ScheduledTask -TaskName 'PUPPYOS Afterburner' -ErrorAction SilentlyContinue
        Remove-Item $dir -Recurse -Force -ErrorAction SilentlyContinue
        # the previous driver is kept as its signed package, so the 800 MB installer can go (unless you want it)
        if (-not $own -and -not $kKeep.Checked) {
            $freed = 0; foreach ($old in @(Get-ChildItem -LiteralPath $Store -File -ErrorAction SilentlyContinue | Where-Object { $_.Extension -in '.exe', '.part' })) { $freed += $old.Length; Remove-Item -LiteralPath $old.FullName -Force -ErrorAction SilentlyContinue }
            L ('installer deleted ({0:N0} MB freed)' -f ($freed / 1MB))
        }
        Add-History 'installed' @{ Packages = @($plan.Selected) + @($plan.Added); Before = $before }
        [pscustomobject]@{ Version = $x.Version; Packages = @($plan.Selected) + @($plan.Added); Date = (Get-Date -Format s) } | ConvertTo-Json | Set-Content -LiteralPath $PendingFile -Encoding UTF8
        New-ItemProperty -Path 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\RunOnce' -Name 'CuteOS Driver Verify' -Value ('powershell.exe -NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File "{0}" -Verify' -f $PSCommandPath) -PropertyType String -Force | Out-Null
        L 'driver installed and checked; restart now to finish (it is checked once more after the restart)'
        if ([Windows.Forms.MessageBox]::Show("Driver $($x.Version) is installed. Restart now?", 'CuteOS driver manager', 'YesNo', 'Question') -eq 'Yes') { Restart-Computer -Force }
    } catch {
        L ('STOPPED: ' + $_.Exception.Message); $bar.Style = 'Blocks'; $bar.Value = 0
        # setup already ran and the card is not OK: back to the driver that worked
        if ($changed) {
            $st = Get-PnpDevice -Class Display -PresentOnly -ErrorAction SilentlyContinue | Where-Object { $_.InstanceId -match 'VEN_10DE' } | Select-Object -First 1
            if ($prevDir -and (-not $st -or $st.Status -ne 'OK')) { L 'the card is not OK - going back to the previous driver by itself'; try { [void](Restore-Driver $prevDir) } catch { L ('going back failed: ' + $_.Exception.Message + ' - restart Windows; the kept driver is in ' + $prevDir) } }
            elseif ($prevDir) { L 'the card still works. Restart Windows and look here again, or use Go back.' }
            Add-History 'install failed' @{ Next = $x.Version; Error = $_.Exception.Message }
        }
    }
    finally { foreach ($c in $go, $fromFile, $back, $lv) { $c.Enabled = $true } }
}
[void]$f.ShowDialog()
