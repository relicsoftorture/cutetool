# Shared one-shot dependency setup. No permanent watcher, no winget/Store requirement.
[CmdletBinding()]
param(
    [ValidateSet('Prepare','Status','RunPythonHelper')][string]$Action = 'Prepare',
    [ValidateSet('TransferLikes.py','Kovaaks.py')][string]$Helper = 'TransferLikes.py',
    [switch]$AutoWinRust,
    [switch]$SkipRuntimes,
    [switch]$Scheduled,
    [switch]$Plan
)
$ErrorActionPreference = 'Stop'
$root = Join-Path $env:ProgramData 'PUPPYOS'
$log = Join-Path $root 'dependencies.log'
$taskName = 'CuteTool Prepare Dependencies'
$programRoot = if ($env:ProgramW6432) { $env:ProgramW6432 } else { $env:ProgramFiles }
$pythonDir = Join-Path $programRoot 'CuteTool Python'
$python = Join-Path $pythonDir 'python.exe'
$pythonVersion = '3.14.11'
$pythonUri = "https://www.python.org/ftp/python/$pythonVersion/python-$pythonVersion-amd64.exe"
$vc = [ordered]@{
    x64 = 'https://aka.ms/vc14/vc_redist.x64.exe'
    x86 = 'https://aka.ms/vc14/vc_redist.x86.exe'
}
if ($Plan) {
    [pscustomobject]@{Action=$Action; AutoWinRust=[bool]$AutoWinRust; Scheduled=[bool]$Scheduled; RuntimeUrls=$vc; PythonUrl=$pythonUri; PythonHelper=$Helper; ChangesShell=($Action -eq 'Prepare' -and [bool]$AutoWinRust)} | ConvertTo-Json -Compress
    return
}
function Log([string]$message) {
    $line = "$(Get-Date -Format s) $message"
    Write-Host $line
    Add-Content -LiteralPath $log -Value $line -ErrorAction SilentlyContinue
}
function Test-Vc([string]$arch) {
    foreach ($view in [Microsoft.Win32.RegistryView]::Registry64,[Microsoft.Win32.RegistryView]::Registry32) {
        $base = [Microsoft.Win32.RegistryKey]::OpenBaseKey([Microsoft.Win32.RegistryHive]::LocalMachine,$view)
        try {
            $key = $base.OpenSubKey("SOFTWARE\Microsoft\VisualStudio\14.0\VC\Runtimes\$arch")
            if ($key) {
                try { if ($key.GetValue('Installed',0) -eq 1 -and $key.GetValue('Major',0) -ge 14) { return $true } }
                finally { $key.Dispose() }
            }
        } finally { $base.Dispose() }
    }
    return $false
}
function Test-Python([string]$candidate = $python) {
    if (!(Test-Path -LiteralPath $candidate -PathType Leaf)) { return $false }
    # The managed interpreter is in Program Files, not PATH or a user-controlled launcher.
    $sig = Get-AuthenticodeSignature -LiteralPath $candidate
    if ($sig.Status -ne 'Valid' -or $sig.SignerCertificate.Subject -notmatch 'Python Software Foundation') { return $false }
    & $candidate -I -c 'import sys,tkinter; sys.exit(0 if sys.version_info >= (3,10) else 1)' 2>$null
    return ($LASTEXITCODE -eq 0)
}
function Get-SignedInstaller([string]$url,[string]$dst,[string]$publisher) {
    for ($i=1; $i -le 3; $i++) {
        try {
            Remove-Item -LiteralPath $dst -Force -ErrorAction SilentlyContinue
            try { Invoke-WebRequest -Uri $url -OutFile $dst -UseBasicParsing -TimeoutSec 90 }
            catch {
                $curl = Join-Path $env:SystemRoot 'System32\curl.exe'
                if (!(Test-Path -LiteralPath $curl)) { throw }
                & $curl --fail --location --silent --show-error --max-time 90 --output $dst $url
                if ($LASTEXITCODE -ne 0) { throw "curl exited with $LASTEXITCODE" }
            }
            $sig = Get-AuthenticodeSignature -LiteralPath $dst
            if ($sig.Status -ne 'Valid' -or !$sig.SignerCertificate -or $sig.SignerCertificate.Subject -notmatch $publisher) {
                throw "Untrusted installer signature ($($sig.Status)); refusing to run."
            }
            return
        } catch {
            Remove-Item -LiteralPath $dst -Force -ErrorAction SilentlyContinue
            if ($i -eq 3) { throw }
            Log "Download attempt $i failed: $($_.Exception.Message)"
            Start-Sleep -Seconds (2*$i)
        }
    }
}
function Ensure-Vc([string]$arch) {
    if (Test-Vc $arch) { Log "VC++ $arch already installed"; return }
    $dst = Join-Path $root ("vc-redist-$arch-" + [guid]::NewGuid().ToString('N') + '.exe')
    try {
        Get-SignedInstaller $vc[$arch] $dst 'CN=Microsoft Corporation(,|$)'
        $p = Start-Process -FilePath $dst -ArgumentList '/install','/quiet','/norestart' -Wait -PassThru
        if ($p.ExitCode -notin @(0,1638,3010)) { throw "VC++ $arch installer exit $($p.ExitCode)" }
        if (!(Test-Vc $arch)) { throw "VC++ $arch not detected after setup (exit $($p.ExitCode)); retry after restart if requested." }
        Log "VC++ $arch installed (exit $($p.ExitCode))"
    } finally { Remove-Item -LiteralPath $dst -Force -ErrorAction SilentlyContinue }
}
function Ensure-Python {
    if (Test-Python) { Log 'Managed Python ready'; return }
    foreach ($dir in @(Get-ChildItem -LiteralPath $programRoot -Directory -Filter 'Python3*' -ErrorAction SilentlyContinue)) {
        $candidate = Join-Path $dir.FullName 'python.exe'
        if (Test-Python $candidate) { $script:python = $candidate; Log "Reusing signed machine Python at $candidate"; return }
    }
    $dst = Join-Path $root ('python-' + [guid]::NewGuid().ToString('N') + '.exe')
    try {
        Get-SignedInstaller $pythonUri $dst 'CN=Python Software Foundation(,|$)'
        $installerArgs = @('/quiet','InstallAllUsers=1',('TargetDir="{0}"' -f $pythonDir),'PrependPath=0','Include_launcher=0','Include_test=0','Include_doc=0','Include_pip=0','Include_tcltk=1','Shortcuts=0')
        $p = Start-Process -FilePath $dst -ArgumentList $installerArgs -Wait -PassThru
        if ($p.ExitCode -notin @(0,3010)) { throw "Python installer exit $($p.ExitCode)" }
        if (!(Test-Python)) { throw 'Python setup completed but the managed interpreter or tkinter is unavailable.' }
        Log "Python $pythonVersion ready"
    } finally { Remove-Item -LiteralPath $dst -Force -ErrorAction SilentlyContinue }
}
if ($Action -eq 'Status') {
    Write-Host "VC++ x64: $(Test-Vc x64) | x86: $(Test-Vc x86)"
    Write-Host "Managed Python: $(Test-Python)"
    Write-Host "WinRust taskbar: $(Test-Path -LiteralPath (Join-Path $programRoot 'topbar\topbar.exe'))"
    Write-Host "Log: $log"
    return
}
$principal = [Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())
if (!$principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { throw 'Run dependency setup from elevated CuteTool.' }
New-Item -ItemType Directory -Path $root -Force | Out-Null
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
$ProgressPreference = 'SilentlyContinue'
$mutex = [Threading.Mutex]::new($false,'Global\CuteToolDependencies')
$held = $false
try {
    try { $held = $mutex.WaitOne(0) } catch [Threading.AbandonedMutexException] { $held = $true }
    if (!$held) { throw 'Dependency setup is already running; retry when it finishes.' }
    if ($Scheduled) { Disable-ScheduledTask -TaskName $taskName -ErrorAction Stop | Out-Null }
    if ($Action -eq 'RunPythonHelper') {
        Ensure-Python
    } else {
        $failures = @()
        if (!$SkipRuntimes) {
          foreach ($arch in $vc.Keys) {
            try { Ensure-Vc $arch } catch { $failures += "VC++ ${arch}: $($_.Exception.Message)"; Log $failures[-1] }
          }
        }
        try {
            $controller = Join-Path $PSScriptRoot 'PUPPYTOOL-WinRust.ps1'
            & $controller -Action Prepare
            if ($AutoWinRust) {
                # Never overwrite an existing or partially configured shell.
                $marker = Join-Path $root 'winrust-desktop.active'
                $bar = Join-Path $programRoot 'topbar\topbar.exe'
                $winlogon = Get-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon' -Name Shell
                if (!(Test-Path -LiteralPath $marker) -and !(Test-Path -LiteralPath $bar) -and $winlogon.Shell -match '^\s*"?explorer\.exe"?\s*$' -and (Get-Process explorer -ErrorAction SilentlyContinue | Where-Object SessionId -eq (Get-Process -Id $PID).SessionId)) {
                    & $controller -Action QuickInstall
                    Log 'WinRust taskbar installed during fresh CuteOS setup.'
                } else { Log 'Automatic WinRust activation skipped: existing shell or no interactive Explorer session.' }
            }
        } catch { $failures += "WinRust: $($_.Exception.Message)"; Log $failures[-1] }
        if ($AutoWinRust) {
            try {
                # First interactive login: use the installed edition so native folder registration can be confirmed in RustyFiles.
                & powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'PUPPYTOOL-Tools.ps1') -Tool rustyfiles
                if ($LASTEXITCODE -ne 0) { throw "RustyFiles setup exited $LASTEXITCODE" }
                Log 'RustyFiles prepared; its native default-file-manager confirmation preserves WinRust.'
            } catch { $failures += "RustyFiles: $($_.Exception.Message)"; Log $failures[-1] }
        }
        try {
            $config = Join-Path $root 'puppytool.json'
            $pm = Join-Path $PSScriptRoot 'PresentMon\PresentMon.exe'
            if ((Test-Path -LiteralPath $config) -and !(Test-Path -LiteralPath $pm)) {
                $c = Get-Content -LiteralPath $config -Raw | ConvertFrom-Json
                if ($c.matchReport -eq $true) {
                    $p = Start-Process -FilePath 'powershell.exe' -ArgumentList @('-NoProfile','-NonInteractive','-ExecutionPolicy','Bypass','-File',('"{0}"' -f (Join-Path $PSScriptRoot 'PUPPYTOOL-PresentMon.ps1'))) -WindowStyle Hidden -Wait -PassThru
                    if ($p.ExitCode -ne 0 -or !(Test-Path -LiteralPath $pm)) { throw 'PresentMon setup failed' }
                    Log 'PresentMon prepared for previously enabled match reports.'
                }
            }
        } catch { $failures += "Match report: $($_.Exception.Message)"; Log $failures[-1] }
        if ($failures.Count) { throw ("Dependency preparation incomplete. Retry in Maintenance. " + ($failures -join '; ')) }
        Log 'Dependency preparation finished.'
    }
} catch { Log $_.Exception.Message; throw }
finally { if ($held) { if ($Scheduled) { Unregister-ScheduledTask -TaskName $taskName -Confirm:$false -ErrorAction SilentlyContinue }; $mutex.ReleaseMutex() }; $mutex.Dispose() }
if ($Action -eq 'RunPythonHelper') {
    $path = Join-Path $PSScriptRoot $Helper
    if (!(Test-Path -LiteralPath $path -PathType Leaf)) { throw "Missing bundled helper: $Helper" }
    & $python -I $path
    if ($LASTEXITCODE -ne 0) { throw "Python helper exited with code $LASTEXITCODE." }
}
