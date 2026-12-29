# WinRust integration. Upstream MIT/Apache-2.0: https://github.com/HuhDept/WinRust
# Prepare only caches the installer; QuickInstall activates the taskbar after explicit selection or fresh CuteOS setup.
[CmdletBinding()]
param(
    [ValidateSet('Prepare','QuickInstall','Status','FileManager','Search','TaskManager','Taskbar','Desktop','Manage','Rollback','Theme','UndoTheme','RepairLaunch')]
    [string]$Action = 'Status',
    [switch]$Plan
)
$ErrorActionPreference = 'Stop'
$root = Join-Path $env:ProgramData 'PUPPYOS'
$marker = Join-Path $root 'winrust-desktop.active'
$cache = Join-Path $root 'Tools\WinRust\v0.9.0'
$exe = Join-Path $cache 'WinRust.exe'
$sha = '4FE374A3B960CC1A7D1CDCF80CECB418960C457B2EE693BE333E57C7CB8EC55D'
$uri = 'https://github.com/HuhDept/WinRust/releases/download/v0.9.0/WinRust.exe'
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
}
# The plan path is safe on CI and has no filesystem or network side effects.
$programRoot = if ($env:ProgramW6432) { $env:ProgramW6432 } else { $env:ProgramFiles }
$bar = Join-Path $programRoot 'topbar\topbar.exe'
$handoff = $Action -in @('QuickInstall','Taskbar','Desktop','Manage')
if ($Plan) { [pscustomobject]@{Action=$Action; Arguments=$commands[$Action]; SuspendCuteShell=$handoff; Version='0.9.0'} | ConvertTo-Json -Compress; return }
function Invoke-CheckedProcess([string]$Path, [string[]]$Arguments) {
    $opts = @{FilePath=$Path; WorkingDirectory=(Split-Path -Parent $Path); PassThru=$true}
    if ($Arguments.Count) { $opts.ArgumentList = $Arguments }
    $p = Start-Process @opts
    $p.WaitForExit()
    if ($p.ExitCode -ne 0) { throw "$([IO.Path]::GetFileName($Path)) exited with code $($p.ExitCode). Review WinRust install.log." }
}
function Get-WinRust {
    if ((Test-Path -LiteralPath $exe) -and ((Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash -eq $sha)) { return }
    New-Item -ItemType Directory -Path $cache -Force | Out-Null
    for ($attempt=1; $attempt -le 3; $attempt++) {
        $temp = Join-Path $cache ('WinRust-' + [guid]::NewGuid().ToString('N') + '.download')
        try {
            [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
            try { Invoke-WebRequest -Uri $uri -OutFile $temp -UseBasicParsing -TimeoutSec 90 }
            catch {
                $curl = Join-Path $env:SystemRoot 'System32\curl.exe'
                if (!(Test-Path -LiteralPath $curl)) { throw }
                & $curl --fail --location --silent --show-error --max-time 90 --output $temp $uri
                if ($LASTEXITCODE -ne 0) { throw "WinRust download failed (curl $LASTEXITCODE)." }
            }
            if ((Get-FileHash -LiteralPath $temp -Algorithm SHA256).Hash -ne $sha) { throw 'WinRust SHA-256 mismatch. No executable was launched.' }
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
    if ((Test-Path -LiteralPath $marker) -and ((Get-Content -LiteralPath $marker -Raw).Trim() -eq 'active')) { return }
    # The marker prevents CuteTool watchdog and theme helper from racing the replacement.
    Set-Content -LiteralPath $marker -Value 'pending' -Encoding ASCII
    if (Test-Path -LiteralPath $shell) {
        Invoke-CheckedProcess $shell @('quit')
        Start-Sleep -Milliseconds 500
        $session = (Get-Process -Id $PID).SessionId
        Get-Process -Name cuteshell -ErrorAction SilentlyContinue | Where-Object SessionId -eq $session | Stop-Process -Force -ErrorAction Stop
        Invoke-CheckedProcess $shell @('restore','--hard')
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
            try { if ($policy.GetValue('EnableLUA',1) -eq 0) { Write-Warning 'UAC is disabled: WinRust expects a non-elevated desktop token. Some elevated apps and packaged apps may fail to launch. Enable UAC and restart Windows to test this compatibility issue.' } }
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
        (Test-Path -LiteralPath $marker) -and (Get-Content -LiteralPath $marker -Raw).Trim() -eq 'active' -and
        (Get-Process -Name topbar -ErrorAction SilentlyContinue | Where-Object SessionId -eq (Get-Process -Id $PID).SessionId)) {
        $Action = 'Theme'
    }
    if ($Action -eq 'RepairLaunch') { Repair-WinRustLaunch $true; return }
    if ($Action -in @('Theme','UndoTheme')) {
        & (Join-Path $PSScriptRoot 'CuteOS-WinRustTheme.ps1') -Action $(if ($Action -eq 'Theme') {'Apply'} else {'Undo'})
        if ($Action -eq 'Theme') { if (Test-Path -LiteralPath $shell) { Invoke-CheckedProcess $shell @('apply-look') }; Enable-CuteShellExtras; Repair-WinRustLaunch $false }
        return
    }
    Write-Host 'Checking the official WinRust installer...'
    $ProgressPreference = 'SilentlyContinue'
    Get-WinRust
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
        if ($Action -ne 'QuickInstall') {
            Write-Warning 'WinRust may replace the Windows taskbar, Search, Explorer and Task Manager. Its own installer backs up changes. The stock desktop can be restored using Return to CuteShell.'
            if ((Read-Host 'Type ENABLE to continue') -cne 'ENABLE') { return }
        }
    } elseif ($Action -eq 'Rollback') {
        if ((Read-Host 'Type RESTORE to remove all WinRust components') -cne 'RESTORE') { return }
    } elseif ((Read-Host "Type INSTALL to install $Action") -cne 'INSTALL') { return }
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
            if (Test-Path -LiteralPath $shell) { Invoke-CheckedProcess $shell @('apply','--restart-explorer') }
            Remove-Item -LiteralPath $marker -Force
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

