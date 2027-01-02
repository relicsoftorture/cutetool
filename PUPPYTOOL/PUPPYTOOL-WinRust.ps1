# WinRust integration. Upstream MIT/Apache-2.0: https://github.com/HuhDept/WinRust
# Prepare only caches the installer; QuickInstall activates the taskbar after explicit selection or fresh CuteOS setup.
[CmdletBinding()]
param(
    [ValidateSet('Prepare','QuickInstall','Status','FileManager','Search','TaskManager','Taskbar','Desktop','Manage','Rollback','Theme','UndoTheme','RepairLaunch','Update')]
    [string]$Action = 'Status',
    [switch]$Plan,
    [switch]$Confirmed,
    [string]$ReleaseJson # offline test fixture, accepted only with -Plan
)
$ErrorActionPreference = 'Stop'
$root = Join-Path $env:ProgramData 'PUPPYOS'
$marker = Join-Path $root 'winrust-desktop.active'
$releaseApi = 'https://api.github.com/repos/HuhDept/WinRust/releases/latest'
$legacyCache = Join-Path $root 'Tools\WinRust\v0.9.0\WinRust.exe'
$legacySha = '4FE374A3B960CC1A7D1CDCF80CECB418960C457B2EE693BE333E57C7CB8EC55D'
$exe = $null
$shell = Join-Path $PSScriptRoot 'cuteshell.exe'
$commands = @{
    Prepare = @()
    QuickInstall = @('install','topbar','--yes')
    Status = @('list')
    FileManager = @('install','rust-explorer-app','--yes')
    Search = @('install','rust-search','--yes')
    TaskManager = @('install','rtaskmgr-win32','--yes')
    Taskbar = @('install','topbar','rust-search','--yes')
    Desktop = @('install','topbar','rust-search','rust-explorer','rtaskmgr-win32','--yes')
    Manage = @()
    Rollback = @('rollback','--yes')
    Theme = @()
    UndoTheme = @()
    RepairLaunch = @()
    Update = @('update','all')
}
# The plan path is safe on CI and has no filesystem or network side effects.
$programRoot = if ($env:ProgramW6432) { $env:ProgramW6432 } else { $env:ProgramFiles }
$bar = Join-Path $programRoot 'topbar\topbar.exe'
$handoff = $Action -in @('QuickInstall','Taskbar','Desktop','Manage')
# Only an immutable stable release with the exact x64 installer and GitHub's published digest is accepted.
function Convert-WinRustRelease($release) {
    $tag = [string]$release.tag_name
    if ($release.draft -ne $false -or $release.prerelease -ne $false -or $release.immutable -ne $true -or $tag -cnotmatch '^v[0-9]+\.[0-9]+\.[0-9]+$') {
        throw 'WinRust latest release is not an immutable stable version; no installer was launched.'
    }
    $asset = @($release.assets | Where-Object { $_.name -ceq 'WinRust.exe' -and $_.state -ceq 'uploaded' })
    if ($asset.Count -ne 1) { throw 'WinRust release must contain one uploaded WinRust.exe.' }
    $asset = $asset[0]
    $url = "https://github.com/HuhDept/WinRust/releases/download/$tag/WinRust.exe"
    $size = 0L
    if ($asset.browser_download_url -cne $url -or [string]$asset.digest -cnotmatch '^sha256:[a-fA-F0-9]{64}$' -or
        (-not [long]::TryParse([string]$asset.size,[ref]$size)) -or $size -le 0) {
        throw 'WinRust release metadata is incomplete or invalid; no installer was launched.'
    }
    [pscustomobject]@{Version=$tag; Uri=$url; Sha=([string]$asset.digest).Substring(7).ToUpperInvariant(); Size=$size}
}
if ($ReleaseJson -and !$Plan) { throw 'ReleaseJson is only for offline plan tests.' }
if ($Plan) {
    $release = if ($ReleaseJson) { Convert-WinRustRelease ($ReleaseJson | ConvertFrom-Json) } else { $null }
    [pscustomobject]@{Action=$Action; Arguments=$commands[$Action]; SuspendCuteShell=$handoff; Version='latest-stable'; Release=$release} | ConvertTo-Json -Depth 4 -Compress
    return
}
function Invoke-CheckedProcess([string]$Path, [string[]]$Arguments) {
    if ($script:resolvedSha -and $Path -eq $script:exe -and (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash -ne $script:resolvedSha) { throw 'WinRust installer changed after verification.' }
    if ($env:CUTETOOL_BACKGROUND -eq '1' -and $Arguments.Count -and $Path -eq $script:exe) {
        Push-Location (Split-Path -Parent $Path)
        try {
            & $Path @Arguments
            if ($LASTEXITCODE -ne 0) { throw "$([IO.Path]::GetFileName($Path)) exited with code $LASTEXITCODE" }
        } finally { Pop-Location }
        return
    }
    $opts = @{FilePath=$Path; WorkingDirectory=(Split-Path -Parent $Path); PassThru=$true}
    if ($Arguments.Count) { $opts.ArgumentList = $Arguments }
    $p = Start-Process @opts
    $p.WaitForExit()
    if ($p.ExitCode -ne 0) { throw "$([IO.Path]::GetFileName($Path)) exited with code $($p.ExitCode). Review WinRust install.log." }
}
function Get-WinRust {
    [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
    $headers = @{Accept='application/vnd.github+json';'X-GitHub-Api-Version'='2022-11-28'}
    $release = Convert-WinRustRelease (Invoke-RestMethod -Uri $releaseApi -Headers $headers -UserAgent CuteTool-WinRust -UseBasicParsing -TimeoutSec 30 -MaximumRedirection 0)
    $cache = Join-Path $root ('Tools\WinRust\' + $release.Version)
    $script:exe = Join-Path $cache 'WinRust.exe'
    $script:resolvedVersion = $release.Version
    $script:resolvedSha = $release.Sha
    if ((Test-Path -LiteralPath $exe -PathType Leaf) -and ((Get-Item -LiteralPath $exe).Length -eq $release.Size) -and ((Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash -eq $release.Sha)) { return }
    New-Item -ItemType Directory -Path $cache -Force | Out-Null
    for ($attempt=1; $attempt -le 3; $attempt++) {
        $temp = Join-Path $cache ('WinRust-' + [guid]::NewGuid().ToString('N') + '.download')
        try {
            # No credentials are sent to the release asset CDN.
            $curl = Join-Path $env:SystemRoot 'System32\curl.exe'
            if (!(Test-Path -LiteralPath $curl)) { throw 'Windows curl.exe is required for HTTPS-only downloads.' }
            & $curl --fail --location --silent --show-error --proto '=https' --proto-redir '=https' --max-time 180 --output $temp $release.Uri
            if ($LASTEXITCODE -ne 0) { throw "WinRust download failed (curl $LASTEXITCODE)." }
            if ((Get-Item -LiteralPath $temp).Length -ne $release.Size -or (Get-FileHash -LiteralPath $temp -Algorithm SHA256).Hash -ne $release.Sha) { throw 'WinRust size or SHA-256 mismatch. No executable was launched.' }
            Move-Item -LiteralPath $temp -Destination $exe -Force
            return
        } catch {
            if ($attempt -eq 3) { throw }
            Write-Warning "WinRust download attempt $attempt failed: $($_.Exception.Message)"
            Start-Sleep -Seconds (2*$attempt)
        } finally { Remove-Item -LiteralPath $temp -Force -ErrorAction SilentlyContinue }
    }
}
function Suspend-CuteShell {
    $alreadyActive = (Test-Path -LiteralPath $marker) -and ((Get-Content -LiteralPath $marker -Raw).Trim() -eq 'active')
    # The marker prevents CuteTool watchdog and theme helper from racing the replacement.
    if (!$alreadyActive) { Set-Content -LiteralPath $marker -Value 'pending' -Encoding ASCII }
    if (Test-Path -LiteralPath $shell) {
        Invoke-CheckedProcess $shell @('quit')
        Start-Sleep -Milliseconds 500
        $session = (Get-Process -Id $PID).SessionId
        Get-Process -Name cuteshell -ErrorAction SilentlyContinue | Where-Object SessionId -eq $session | Stop-Process -Force -ErrorAction Stop
        if (!$alreadyActive) { Invoke-CheckedProcess $shell @('restore','--hard') }
    }
}
# CuteShell features that don't need its taskbar: dark Registry Editor / MMC panes and the About window.
# Restore the stock Task Manager only when WinRust owns its exact IFEO redirect.
function Repair-WinRustLaunch([bool]$Explicit) {
    $base = [Microsoft.Win32.RegistryKey]::OpenBaseKey([Microsoft.Win32.RegistryHive]::LocalMachine,[Microsoft.Win32.RegistryView]::Registry64)
    try {
        $key = $base.OpenSubKey('SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options\taskmgr.exe',$true)
        if ($key) {
            try {
                $target = Join-Path $programRoot 'rtaskmgr\rtaskmgr-win32.exe'
                $debugger = [string]$key.GetValue('Debugger','')
                if ($debugger.Trim() -ieq ('"' + $target + '"') -or $debugger.Trim() -ieq $target) {
                    if ($Explicit -or !(Test-Path -LiteralPath $target -PathType Leaf)) {
                        $state = $base.OpenSubKey('SOFTWARE\plugin-launcher\rtaskmgr-win32')
                        $old = $null
                        if ($state) { try { $old = $state.GetValue('Debugger',$null) } finally { $state.Dispose() } }
                        if ($old -and $old -ine $debugger) {
                            $key.SetValue('Debugger',[string]$old,[Microsoft.Win32.RegistryValueKind]::String)
                            Write-Warning 'Restored the pre-WinRust debugger; verify it opens Task Manager.'
                        } else { $key.DeleteValue('Debugger',$false); Write-Host 'Restored native Windows Task Manager.' }
                    }
                } elseif ($debugger) { Write-Warning 'Task Manager has a non-WinRust debugger; left it unchanged.' }
            } finally { $key.Dispose() }
        }
        $policy = $base.OpenSubKey('SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System')
        if ($policy) {
            try { if ($policy.GetValue('EnableLUA',1) -eq 0) { Write-Warning 'UAC is disabled. If apps still fail after updating WinRust, test with UAC enabled and restart Windows.' } }
            finally { $policy.Dispose() }
        }
    } finally { $base.Dispose() }
    if ($Explicit) {
        $app = Join-Path $env:SystemRoot 'System32\Taskmgr.exe'
        if (!(Test-Path -LiteralPath $app -PathType Leaf)) { throw 'Windows Task Manager binary is missing. Run Windows integrity repair.' }
        $lnk = Join-Path ([Environment]::GetFolderPath('Programs')) 'Task Manager (Windows).lnk'
        if (!(Test-Path -LiteralPath $lnk)) {
            $ws = New-Object -ComObject WScript.Shell
            $shortcut = $ws.CreateShortcut($lnk); $shortcut.TargetPath = $app; $shortcut.WorkingDirectory = Split-Path -Parent $app; $shortcut.Save()
        }
        Start-Process -FilePath $app
        Write-Host 'Task Manager launch requested. Verify its window opens; use this shortcut from Start.'
    }
}
function Enable-CuteShellExtras {
    if (!(Test-Path -LiteralPath $shell)) { return }
    Invoke-CheckedProcess $shell @('set','theme.old_tools','1')
    Invoke-CheckedProcess $shell @('winver','on')
}
$principal = [Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { throw 'Run this from elevated CuteTool.' }
$mutex = [Threading.Mutex]::new($false,'Global\CuteToolWinRustOperation')
$held = $false
try {
    try { $held = $mutex.WaitOne(0) } catch [Threading.AbandonedMutexException] { $held = $true }
    if (-not $held) { throw 'Another WinRust operation is running.' }
    if ($Action -eq 'QuickInstall' -and (Test-Path -LiteralPath $bar -PathType Leaf) -and
        (Test-Path -LiteralPath $marker) -and (Get-Content -LiteralPath $marker -Raw).Trim() -eq 'active') {
        $Action = 'Update'
    }
    if ($Action -eq 'RepairLaunch') { Repair-WinRustLaunch $true; return }
    if ($Action -in @('Theme','UndoTheme')) {
        & (Join-Path $PSScriptRoot 'CuteOS-WinRustTheme.ps1') -Action $(if ($Action -eq 'Theme') {'Apply'} else {'Undo'})
        if ($Action -eq 'Theme') { if (Test-Path -LiteralPath $shell) { Invoke-CheckedProcess $shell @('apply-look') }; Enable-CuteShellExtras; Repair-WinRustLaunch $false }
        return
    }
    Write-Host 'Checking the official WinRust installer...'
    $ProgressPreference = 'SilentlyContinue'
    $winRustHome = Join-Path $programRoot 'WinRust'
    $installedExe = Join-Path $winRustHome 'WinRust.exe'
    # Recovery and read-only status should work offline with the installer WinRust installed in Program Files.
    if ($Action -in @('Status','Rollback') -and (Test-Path -LiteralPath $installedExe -PathType Leaf)) {
        $exe = $installedExe
    } elseif ($Action -in @('Status','Rollback') -and (Test-Path -LiteralPath $legacyCache -PathType Leaf) -and ((Get-FileHash -LiteralPath $legacyCache -Algorithm SHA256).Hash -eq $legacySha)) {
        $exe = $legacyCache
    } else { Get-WinRust }
    if ($Action -eq 'Update') {
        if (!(Test-Path -LiteralPath $installedExe -PathType Leaf)) { throw 'WinRust is not installed. Use Install WinRust taskbar first.' }
        $installedVersion = Join-Path $winRustHome 'version.txt'
        if (Test-Path -LiteralPath $installedVersion) {
            $current = (Get-Content -LiteralPath $installedVersion -Raw).Trim().TrimStart('v')
            $parsed = [version]'0.0'
            if ([version]::TryParse($current,[ref]$parsed) -and $parsed -gt [version]($resolvedVersion.TrimStart('v'))) { throw 'Installed WinRust is newer than the latest stable release; refusing a downgrade.' }
        }
        # Upstream update all updates installed components only and skips cleanup tools.
        Invoke-CheckedProcess $exe $commands[$Action]
        if ((Test-Path -LiteralPath $marker) -and (Test-Path -LiteralPath $bar -PathType Leaf) -and (Get-Content -LiteralPath $marker -Raw).Trim() -eq 'active') {
            & (Join-Path $PSScriptRoot 'CuteOS-WinRustTheme.ps1')
            Enable-CuteShellExtras
            Repair-WinRustLaunch $false
        }
        Write-Host "WinRust $resolvedVersion update completed. Sign out and back in if any old component remains running."
        return
    }
    if ($Action -eq 'Prepare') {
        Write-Host 'Official WinRust installer cached and SHA-256 verified. No shell changes made.'
        return
    }
    if ($Action -eq 'Status') {
        Write-Host "CuteShell suspended: $(Test-Path -LiteralPath $marker)"
        Invoke-CheckedProcess $exe $commands[$Action]
        return
    }
    if (Test-Path -LiteralPath $marker) { Write-Host 'CuteShell is suspended until Return to CuteShell succeeds.' }
    if ($handoff) {
        if ($Action -ne 'QuickInstall' -and !$Confirmed) {
            Write-Warning 'WinRust may replace the Windows taskbar, Search, Explorer and Task Manager. Its own installer backs up changes. The stock desktop can be restored using Return to CuteShell.'
            if ((Read-Host 'Type ENABLE to continue') -cne 'ENABLE') { return }
        }
    } elseif ($Action -eq 'Rollback') {
        if (!$Confirmed -and (Read-Host 'Type RESTORE to remove all WinRust components') -cne 'RESTORE') { return }
    } elseif (!$Confirmed -and (Read-Host "Type INSTALL to install $Action") -cne 'INSTALL') { return }
    if ($handoff) {
        try {
            Suspend-CuteShell
            Write-Host 'Running WinRust installer...'
            Invoke-CheckedProcess $exe $commands[$Action]
            if (!(Test-Path -LiteralPath $bar -PathType Leaf)) {
                if ($Action -eq 'Manage') { return }
                throw 'WinRust did not install topbar.exe. Check %ProgramData%\plugin-launcher\install.log.'
            }
        } finally {
            # Partial installs can leave a running bar. Never start a competing shell.
            if (Test-Path -LiteralPath $bar -PathType Leaf) {
                Set-Content -LiteralPath $marker -Value active -Encoding ASCII
            } else {
                $win = Get-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon' -Name Shell
                if ($win.Shell -match '^\s*"?explorer\.exe"?\s*$' -and !(Get-Process -Name topbar -ErrorAction SilentlyContinue)) {
                    Remove-Item -LiteralPath $marker -Force -ErrorAction SilentlyContinue
                    if (Test-Path -LiteralPath $shell) { Invoke-CheckedProcess $shell @('apply') }
                }
            }
        }
    } else { Invoke-CheckedProcess $exe $commands[$Action] }
    if ($Action -eq 'Rollback') {
        # Leave the handoff in place on failure instead of launching competing shells.
        $winlogon = Get-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon' -Name Shell
        if ($winlogon.Shell -notmatch '^\s*"?explorer\.exe"?\s*$') { throw "Windows shell is still '$($winlogon.Shell)'. Use WinRust recovery before returning to CuteShell." }
        if (Test-Path -LiteralPath $marker) {
            Remove-Item -LiteralPath $marker -Force
            try { if (Test-Path -LiteralPath $shell) { Invoke-CheckedProcess $shell @('apply','--restart-explorer') } } catch { Set-Content -LiteralPath $marker -Value 'pending' -Encoding ASCII; throw }
        }
        Write-Host 'WinRust rollback completed. CuteTool restarts CuteShell within 30 seconds; sign out and back in if needed.'
    } else {
        if ($Action -in @('QuickInstall','Taskbar','Desktop')) {
            try { & (Join-Path $PSScriptRoot 'CuteOS-WinRustTheme.ps1'); if (Test-Path -LiteralPath $shell) { Invoke-CheckedProcess $shell @('apply-look') }; Enable-CuteShellExtras; Repair-WinRustLaunch $false }
            catch { throw ('WinRust installed, but theme sync failed: ' + $_.Exception.Message) }
        }
        Write-Host 'WinRust operation finished. For the component status, use Status; for recovery use Return to CuteShell.'
        Write-Host 'Upstream may set up its signed-manifest auto-updater. Review WinRust settings before using it.'
    }
} catch {
    Write-Warning 'If the desktop is blank: Ctrl+Alt+Del, Task Manager, Run new task, explorer.exe. Then use WinRust rollback.'
    throw
} finally {
    if ($held) { $mutex.ReleaseMutex() }
    $mutex.Dispose()
}


