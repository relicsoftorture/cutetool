# WinRust integration. Upstream MIT/Apache-2.0: https://github.com/HuhDept/WinRust
# Explicit user actions only. No shell is replaced during CuteOS setup.
[CmdletBinding()]
param(
    [ValidateSet('Status','FileManager','Search','TaskManager','Taskbar','Desktop','Manage','Rollback','Theme','UndoTheme')]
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
}
# The plan path is safe on CI and has no filesystem or network side effects.
$handoff = $Action -in @('Taskbar','Desktop','Manage')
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
    $temp = Join-Path $cache ('WinRust-' + [guid]::NewGuid().ToString('N') + '.download')
    try {
        [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
        Invoke-WebRequest -Uri $uri -OutFile $temp -UseBasicParsing -TimeoutSec 180
        if ((Get-FileHash -LiteralPath $temp -Algorithm SHA256).Hash -ne $sha) { throw 'WinRust SHA-256 mismatch. No executable was launched.' }
        Move-Item -LiteralPath $temp -Destination $exe -Force
    } finally { Remove-Item -LiteralPath $temp -Force -ErrorAction SilentlyContinue }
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
    Set-Content -LiteralPath $marker -Value 'active' -Encoding ASCII
}
$principal = [Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { throw 'Run this from elevated CuteTool.' }
$mutex = [Threading.Mutex]::new($false,'Global\CuteToolWinRustOperation')
$held = $false
try {
    try { $held = $mutex.WaitOne(0) } catch [Threading.AbandonedMutexException] { $held = $true }
    if (-not $held) { throw 'Another WinRust operation is running.' }
    if ($Action -in @('Theme','UndoTheme')) {
        & (Join-Path $PSScriptRoot 'CuteOS-WinRustTheme.ps1') -Action $(if ($Action -eq 'Theme') {'Apply'} else {'Undo'})
        return
    }
    Get-WinRust
    if ($Action -eq 'Status') {
        Write-Host "CuteShell suspended: $(Test-Path -LiteralPath $marker)"
        Invoke-CheckedProcess $exe $commands[$Action]
        return
    }
    if (Test-Path -LiteralPath $marker) { Write-Host 'CuteShell is suspended until Return to CuteShell succeeds.' }
    if ($handoff) {
        Write-Warning 'WinRust may replace the Windows taskbar, Search, Explorer and Task Manager. Its own installer backs up changes. The stock desktop can be restored using Return to CuteShell.'
        if ((Read-Host 'Type ENABLE to continue') -cne 'ENABLE') { return }
        Suspend-CuteShell
    } elseif ($Action -eq 'Rollback') {
        if ((Read-Host 'Type RESTORE to remove all WinRust components') -cne 'RESTORE') { return }
    } elseif ((Read-Host "Type INSTALL to install $Action") -cne 'INSTALL') { return }
    Invoke-CheckedProcess $exe $commands[$Action]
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
        if ($Action -in @('Taskbar','Desktop')) {
            try { & (Join-Path $PSScriptRoot 'CuteOS-WinRustTheme.ps1'); if (Test-Path -LiteralPath $shell) { Invoke-CheckedProcess $shell @('apply-look') } }
            catch { Write-Warning ('WinRust installed, theme not applied: ' + $_.Exception.Message) }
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

