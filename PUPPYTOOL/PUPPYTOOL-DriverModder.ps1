<#
    PUPPYTOOL-DriverModder.ps1 - PUPPYOS barebone NVIDIA driver
    You pick a Game Ready driver from NVIDIA's list; this downloads it from NVIDIA, checks NVIDIA's
    signature, unpacks only the display driver itself, strips the rest and installs it clean:

      kept     Display.Driver (the driver), NVI2 + MSVCRT (NVIDIA's installer core), setup files
               (+ HD Audio / Control Panel / PhysX only if you tick them)
      removed  NVIDIA App / GeForce Experience, telemetry, FrameView SDK, ShadowPlay/NvVAD, USB-C
               driver, Shield controller, updater, EULA/consent prompts (setup.cfg)
      after    NVIDIA Control Panel app removed, NVIDIA display container service disabled (it only
               serves the Control Panel), NVIDIA telemetry opt-out, then PUPPYOS re-applies its
               NVIDIA profile (PUPPYOS-Base.nip) and dynamic P-states off, restarts Afterburner

    The driver files themselves are NOT modified: NVIDIA/Microsoft signatures stay valid, no test
    signing (Vanguard / anti-cheat safe). Install = NVIDIA's own clean install (-clean).
    The downloaded package is kept in C:\ProgramData\PUPPYOS\Drivers - pick an older version to roll back.
    Log: C:\ProgramData\PUPPYOS\driver-modder.log
#>
$ErrorActionPreference = 'Continue'
$Root = Join-Path $env:ProgramData 'PUPPYOS'
$Store = Join-Path $Root 'Drivers'
New-Item -ItemType Directory $Store -Force | Out-Null
[Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
Add-Type -AssemblyName System.Windows.Forms, System.Drawing

# 7-Zip console (official, ip7z/7zip release 25.01) - pinned by hash
$SevenZipUrl = 'https://github.com/ip7z/7zip/releases/download/25.01/7zr.exe'
$SevenZipSha = '27CBE3D5804AD09E90BBCAA916DA0D5C3B0BE9462D0E0FB6CB54BE5ED9030875'
# NVIDIA driver list: GeForce RTX 30 series, Windows 10/11 64-bit, DCH, WHQL, Game Ready
$ListUrl = 'https://gfwsl.geforce.com/services_toolkit/services/com/nvidia/services/AjaxDriverService.php?func=DriverManualLookup&psid=120&pfid=929&osID=57&languageCode=1033&isWHQL=1&dch=1&upCRD=0&sort1=0&numberOfResults=25'

# ---------------------------------------------------------------- UI
$bg = [Drawing.Color]::FromArgb(18, 10, 31); $panel = [Drawing.Color]::FromArgb(32, 20, 52); $fg = [Drawing.Color]::White; $acc = [Drawing.Color]::FromArgb(155, 92, 255)
$f = New-Object Windows.Forms.Form
$f.Text = 'PUPPYOS Driver modder'; $f.ClientSize = New-Object Drawing.Size(640, 560); $f.StartPosition = 'CenterScreen'; $f.BackColor = $bg; $f.ForeColor = $fg
$f.FormBorderStyle = 'FixedSingle'; $f.MaximizeBox = $false; $f.Font = New-Object Drawing.Font('Segoe UI', 9.5)
$head = New-Object Windows.Forms.Label; $head.Location = '16,12'; $head.Size = '608,40'; $head.Font = New-Object Drawing.Font('Segoe UI Semibold', 10.5); $f.Controls.Add($head)
$lv = New-Object Windows.Forms.ListView; $lv.Location = '16,58'; $lv.Size = '608,220'; $lv.View = 'Details'; $lv.FullRowSelect = $true; $lv.MultiSelect = $false
$lv.BackColor = $panel; $lv.ForeColor = $fg; $lv.BorderStyle = 'None'; $lv.HideSelection = $false
[void]$lv.Columns.Add('Version', 90); [void]$lv.Columns.Add('Released', 110); [void]$lv.Columns.Add('Driver', 380)
$f.Controls.Add($lv)
function Box($text, $x, $y) { $c = New-Object Windows.Forms.CheckBox; $c.Text = $text; $c.Location = New-Object Drawing.Point($x, $y); $c.AutoSize = $true; $f.Controls.Add($c); $c }
$kCpl = Box 'Keep NVIDIA Control Panel' 16 288
$kAud = Box 'Keep HD Audio (sound over DisplayPort)' 230 288
$kPhx = Box 'Keep PhysX' 520 288
$go = New-Object Windows.Forms.Button; $go.Text = 'Download, mod and install'; $go.Location = '16,318'; $go.Size = '608,40'; $go.FlatStyle = 'Flat'; $go.BackColor = $acc; $go.ForeColor = $fg; $f.Controls.Add($go)
$bar = New-Object Windows.Forms.ProgressBar; $bar.Location = '16,366'; $bar.Size = '608,10'; $f.Controls.Add($bar)
$log = New-Object Windows.Forms.TextBox; $log.Location = '16,384'; $log.Size = '608,160'; $log.Multiline = $true; $log.ScrollBars = 'Vertical'; $log.ReadOnly = $true
$log.BackColor = $panel; $log.ForeColor = [Drawing.Color]::FromArgb(210, 200, 235); $log.BorderStyle = 'None'; $log.Font = New-Object Drawing.Font('Consolas', 9); $f.Controls.Add($log)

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
$head.Text = ('GPU: {0}   |   installed driver: {1}' -f $(if ($gpu) { $gpu.FriendlyName } else { 'no NVIDIA GPU found' }), $(if (Installed-Version) { Installed-Version } else { 'none' })) + "`r`nPick a driver, untick nothing for the most barebone driver, then click the button."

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
    [void](WaitProc $p 900)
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
$go.Add_Click({
    if (-not $lv.SelectedItems.Count) { return }
    $x = $lv.SelectedItems[0].Tag
    $ans = [Windows.Forms.MessageBox]::Show(("Install a barebone {0} driver now?`r`n`r`nThe screen goes black a few times during the install. Close your games first. A reboot is needed at the end." -f $x.Version), 'PUPPYOS Driver modder', 'YesNo', 'Question')
    if ($ans -ne 'Yes') { return }
    $go.Enabled = $false; $lv.Enabled = $false
    try {
        L ('===== {0} | keep: CPL={1} HDAudio={2} PhysX={3} | GPU DEV_{4}' -f $x.Version, $kCpl.Checked, $kAud.Checked, $kPhx.Checked, $devId)
        # 1. download (kept for rollback)
        $exe = Join-Path $Store ('{0}.exe' -f $x.Version)
        if (-not (Test-Path $exe) -or (Get-Item $exe).Length -lt 100MB) {
            L ('downloading {0}' -f $x.Url); Download $x.Url ($exe + '.part'); Move-Item ($exe + '.part') $exe -Force
        } else { L 'using the package downloaded earlier' }
        $sig = Get-AuthenticodeSignature $exe
        L ('signature: {0} | {1}' -f $sig.Status, $(if ($sig.SignerCertificate) { $sig.SignerCertificate.Subject } else { '-' }))
        if ($sig.Status -ne 'Valid' -or $sig.SignerCertificate.Subject -notmatch 'NVIDIA Corporation') { Remove-Item $exe -Force; throw 'the download is not a valid NVIDIA-signed package - stopped and deleted' }

        # 2. unpack only what's needed
        $z = Get-7z
        $dir = Join-Path $env:TEMP ('PUPPYOS-NV-' + $x.Version); Remove-Item $dir -Recurse -Force -ErrorAction SilentlyContinue
        $keep = @('Display.Driver', 'NVI2', 'MSVCRT', 'EULA.txt', 'ListDevices.txt', 'setup.cfg', 'setup.exe', 'NvApp\*.txt')
        if ($kAud.Checked) { $keep += 'HDAudio' }; if ($kPhx.Checked) { $keep += 'PhysX' }
        L ('unpacking: ' + ($keep -join ', ')); $bar.Value = 0
        $rc = Extract $z $exe $dir $keep
        if ($rc -gt 1 -or -not (Test-Path (Join-Path $dir 'Display.Driver'))) { throw "7-Zip couldn't unpack the driver (exit code $rc)" }
        # 3. the driver must support this GPU
        if ($devId) {
            $inf = Get-ChildItem (Join-Path $dir 'Display.Driver') -Filter '*.inf' | Where-Object { (Get-Content $_.FullName -Raw) -match ('DEV_' + $devId) } | Select-Object -First 1
            if (-not $inf) { throw "this driver doesn't list your GPU (DEV_$devId) - stopped" }
            L ('your GPU is supported ({0})' -f $inf.Name)
        }
        # 4. no EULA / consent prompts
        $cfgf = Join-Path $dir 'setup.cfg'
        $c = Get-Content $cfgf | Where-Object { $_ -notmatch 'name="\$\{\{(EulaHtmlFile|FunctionalConsentFile|PrivacyPolicyFile)\}\}' }
        Set-Content $cfgf $c -Encoding UTF8
        L 'setup.cfg: EULA / consent / privacy prompts removed'

        # 5. install (clean)
        foreach ($n in 'MSIAfterburner', 'RTSS') { Get-Process $n -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue }
        L 'installing (clean) - the screen will flicker...'; $bar.Style = 'Marquee'
        $before = Installed-Version
        $p = Start-Process (Join-Path $dir 'setup.exe') -ArgumentList '-s -clean -noreboot -noeula -nofinish' -PassThru
        [void](WaitProc $p 1500); $bar.Style = 'Blocks'; $bar.Value = 100
        L ('setup exit code {0}' -f $p.ExitCode)
        if ((Installed-Version) -ne $x.Version -and $p.ExitCode -ne 0) {
            # some driver versions refuse to install without their NvApp folder: unpack all, then strip
            L 'setup refused the minimal package - retrying with the full package stripped instead'
            Remove-Item $dir -Recurse -Force -ErrorAction SilentlyContinue
            [void](Extract $z $exe $dir @())
            $keepDirs = @('Display.Driver', 'NVI2', 'MSVCRT', 'NvApp') + $(if ($kAud.Checked) { 'HDAudio' }) + $(if ($kPhx.Checked) { 'PhysX' })
            Get-ChildItem $dir -Directory | Where-Object { $keepDirs -notcontains $_.Name } | Remove-Item -Recurse -Force -ErrorAction SilentlyContinue
            $na = Join-Path $dir 'NvApp'
            if (Test-Path $na) { Get-ChildItem $na -Recurse -File | Where-Object { $_.Extension -ne '.txt' -and $_.DirectoryName -notmatch 'EULA|Privacy' } | Remove-Item -Force -ErrorAction SilentlyContinue }
            Get-ChildItem $dir -Directory -Recurse | Where-Object { $_.Name -match 'Telemetry|FrameView' } | Remove-Item -Recurse -Force -ErrorAction SilentlyContinue
            $c = Get-Content $cfgf | Where-Object { $_ -notmatch 'name="\$\{\{(EulaHtmlFile|FunctionalConsentFile|PrivacyPolicyFile)\}\}' }; Set-Content $cfgf $c -Encoding UTF8
            $bar.Style = 'Marquee'
            $p = Start-Process (Join-Path $dir 'setup.exe') -ArgumentList '-s -clean -noreboot -noeula -nofinish' -PassThru
            [void](WaitProc $p 1500); $bar.Style = 'Blocks'
            L ('setup exit code {0}' -f $p.ExitCode)
        }
        $now = Installed-Version
        L ('driver now: {0} (before: {1})' -f $(if ($now) { $now } else { 'unknown' }), $before)

        # 6. barebone extras + PUPPYOS settings back
        if (-not $kCpl.Checked) {
            Get-AppxPackage -AllUsers -Name '*NVIDIAControlPanel*' -ErrorAction SilentlyContinue | Remove-AppxPackage -AllUsers -ErrorAction SilentlyContinue
            Get-AppxProvisionedPackage -Online -ErrorAction SilentlyContinue | Where-Object { $_.DisplayName -like '*NVIDIAControlPanel*' } | Remove-AppxProvisionedPackage -Online -ErrorAction SilentlyContinue | Out-Null
            $svc = Get-Service 'NVDisplay.ContainerLocalSystem' -ErrorAction SilentlyContinue
            if ($svc) { Stop-Service $svc.Name -Force -ErrorAction SilentlyContinue; Set-Service $svc.Name -StartupType Disabled -ErrorAction SilentlyContinue }
            L 'NVIDIA Control Panel removed, NVIDIA display container service disabled'
        }
        foreach ($k in @(@('HKLM:\SOFTWARE\NVIDIA Corporation\NvControlPanel2\Client', 'OptInOrOutPreference'),
                         @('HKLM:\SOFTWARE\NVIDIA Corporation\Global\FTS', 'EnableRID44231'),
                         @('HKLM:\SOFTWARE\NVIDIA Corporation\Global\FTS', 'EnableRID64640'),
                         @('HKLM:\SOFTWARE\NVIDIA Corporation\Global\FTS', 'EnableRID66610'))) {
            New-Item -Path $k[0] -Force -ErrorAction SilentlyContinue | Out-Null
            New-ItemProperty -Path $k[0] -Name $k[1] -Value 0 -PropertyType DWord -Force -ErrorAction SilentlyContinue | Out-Null
        }
        L 'NVIDIA telemetry opt-out set'
        $gpuPs = Join-Path $Root 'PUPPYOS-GPU.ps1'
        if (Test-Path $gpuPs) { & $gpuPs; L 'dynamic P-states off re-applied (active after the reboot)' }
        $nvpi = Join-Path $Root 'nvidiaProfileInspector.exe'; $nip = Join-Path $Root 'PUPPYOS-Base.nip'
        if ((Test-Path $nvpi) -and (Test-Path $nip)) {
            $q = Start-Process $nvpi -ArgumentList @('-silentImport', ('"{0}"' -f $nip)) -PassThru -WindowStyle Hidden
            if (WaitProc $q 60) { L 'PUPPYOS NVIDIA profile imported' } else { $q | Stop-Process -Force -ErrorAction SilentlyContinue; L 'profile import hung - import PUPPYOS-Base.nip by hand' }
        }
        if ($gpu) {
            $ap = Get-ItemProperty ("HKLM:\SYSTEM\CurrentControlSet\Enum\{0}\Device Parameters\Interrupt Management\Affinity Policy" -f $gpu.InstanceId) -ErrorAction SilentlyContinue
            L ('GPU interrupt pin (Vain Toolbox): {0}' -f $(if ($ap -and $ap.DevicePolicy -eq 4) { 'still set' } else { 'NOT set - set it again in Vain Toolbox (GPU -> CPU 0)' }))
        }
        Start-ScheduledTask -TaskName 'PUPPYOS Afterburner' -ErrorAction SilentlyContinue
        Remove-Item $dir -Recurse -Force -ErrorAction SilentlyContinue
        L 'done - reboot now to finish'
        if ([Windows.Forms.MessageBox]::Show("Barebone driver $($x.Version) installed. Reboot now?", 'PUPPYOS Driver modder', 'YesNo', 'Question') -eq 'Yes') { Restart-Computer -Force }
    } catch { L ('STOPPED: ' + $_.Exception.Message); $bar.Style = 'Blocks'; $bar.Value = 0 }
    finally { $go.Enabled = $true; $lv.Enabled = $true }
})
[void]$f.ShowDialog()
