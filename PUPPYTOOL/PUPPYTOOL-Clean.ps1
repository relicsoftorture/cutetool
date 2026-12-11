<#
    CuteTool-Clean.ps1 - CuteOS cleaner
    Runs at every logon (scheduled task "PUPPYTOOL Clean", 90 s after sign-in) and from PUPPYTOOL.
    It can't cause lag: it runs in Windows' background mode (lowest CPU, disk and memory priority),
    stops as soon as a game starts, and skips files that are in use and the caches of apps that are
    running.

    Cleaned every time:
      - temp folders: your %TEMP%, C:\Windows\Temp (items older than 2 hours - installers that are
        running right now keep their files)
      - Windows Update download cache (only while Windows Update is stopped), Delivery Optimization
      - crash dumps, Windows Error Reporting queue/archive, CBS / DISM logs older than 7 days
      - Discord, Steam (web cache), Spotify (only its temporary data, NOT downloaded songs) and
        browser caches (Chrome, Edge, Brave, Opera GX, Firefox: page/code/GPU cache - never cookies,
        logins or history) - each only when that app is closed
      - Fortnite / Valorant logs and crash reports (only when the game is closed)
    Cleaned only when needed:
      - DirectX / NVIDIA shader caches: only after the NVIDIA driver version changes. Clearing them
        on every start would make games rebuild shaders = stutter, the opposite of the goal.
    Never touched (clearing them would cause lag or lose data): Prefetch, thumbnail and font caches,
    the Recycle Bin, Downloads, game shader caches between driver updates.

    Log: C:\ProgramData\PUPPYOS\clean.log   Last result: puppytool-clean.json (shown in CuteTool)
    Switches: -Now (run immediately, no start delay)
#>
param([switch]$Now)
$ErrorActionPreference = 'SilentlyContinue'
. (Join-Path $PSScriptRoot 'PUPPYTOOL-Common.ps1')
function L($m) { PT-Log 'clean.log' $m }
# the first-start network test is running: CuteTool runs this cleanup itself right after it (no noise during the test)
if (-not $Now -and (Test-Path (Join-Path $PT.Root 'nic-test.running'))) { L 'network test running - CuteTool runs the cleanup when it is done'; exit 0 }

# background mode: lowest CPU / IO / memory priority for this process
Add-Type @'
using System; using System.Runtime.InteropServices;
public static class PTBg {
    [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32.dll")] static extern bool SetPriorityClass(IntPtr h, uint c);
    public static bool Begin() { return SetPriorityClass(GetCurrentProcess(), 0x00100000); } // PROCESS_MODE_BACKGROUND_BEGIN
}
'@
[void][PTBg]::Begin()

$cfg = PT-ReadConfig
function GameRunning {
    foreach ($n in @($cfg.games)) { if ($n -and [System.Diagnostics.Process]::GetProcessesByName([string]$n).Length) { return [string]$n } }
    return $null
}
function AppRunning([string[]]$names) {
    foreach ($n in $names) { if ([System.Diagnostics.Process]::GetProcessesByName($n).Length) { return $true } }
    return $false
}

if (-not $Now) { Start-Sleep -Seconds 90 }
$g = GameRunning
if ($g) { L "skipped - $g is running"; exit }
L '===== clean ====='

$script:freed = [int64]0; $script:items = 0; $script:stopped = $false
# Deletes the contents of $path (not the folder itself). $minAgeHours: only items older than that.
function Clear-Dir([string]$path, [double]$minAgeHours = 0, [string]$label = '') {
    if ($script:stopped -or -not $path -or -not (Test-Path -LiteralPath $path)) { return }
    $cut = (Get-Date).AddHours(-$minAgeHours)
    $before = $script:freed
    foreach ($e in @(Get-ChildItem -LiteralPath $path -Force -ErrorAction SilentlyContinue)) {
        if (GameRunning) { $script:stopped = $true; L 'stopped - a game started'; return }
        if ($minAgeHours -gt 0 -and $e.LastWriteTime -gt $cut) { continue }
        $size = 0
        if ($e.PSIsContainer) { $size = (Get-ChildItem -LiteralPath $e.FullName -Recurse -Force -File -ErrorAction SilentlyContinue | Measure-Object Length -Sum).Sum }
        else { $size = $e.Length }
        try {
            Remove-Item -LiteralPath $e.FullName -Recurse -Force -ErrorAction Stop
            $script:freed += [int64]$size; $script:items++
        } catch {
            # in use: for folders, still remove what can be removed inside
            if ($e.PSIsContainer) {
                Get-ChildItem -LiteralPath $e.FullName -Recurse -Force -File -ErrorAction SilentlyContinue | ForEach-Object {
                    $l = $_.Length; try { Remove-Item -LiteralPath $_.FullName -Force -ErrorAction Stop; $script:freed += [int64]$l; $script:items++ } catch { } }
            }
        }
    }
    $mb = [math]::Round(($script:freed - $before) / 1MB, 1)
    if ($mb -gt 0) { L ("  {0,-34} {1,8} MB" -f $(if ($label) { $label } else { $path }), $mb) }
}

$LA = $env:LOCALAPPDATA; $RA = $env:APPDATA; $W = $env:SystemRoot

# ---- temp
Clear-Dir $env:TEMP 2 'user temp'
Clear-Dir (Join-Path $W 'Temp') 2 'Windows temp'

# ---- Windows Update / Delivery Optimization / error reports / dumps / logs
if ((Get-Service wuauserv).Status -ne 'Running' -and (Get-Service bits).Status -ne 'Running') {
    Clear-Dir (Join-Path $W 'SoftwareDistribution\Download') 0 'Windows Update downloads'
}
Clear-Dir (Join-Path $W 'ServiceProfiles\NetworkService\AppData\Local\Microsoft\Windows\DeliveryOptimization\Cache') 0 'Delivery Optimization'
Clear-Dir (Join-Path $env:ProgramData 'Microsoft\Windows\WER\ReportQueue') 0 'error reports (queue)'
Clear-Dir (Join-Path $env:ProgramData 'Microsoft\Windows\WER\ReportArchive') 0 'error reports (archive)'
Clear-Dir (Join-Path $LA 'CrashDumps') 0 'crash dumps'
Clear-Dir (Join-Path $LA 'Microsoft\Windows\WER') 0 'error reports (user)'
Clear-Dir (Join-Path $W 'Logs\CBS') 168 'CBS logs (>7 days)'
Clear-Dir (Join-Path $W 'Logs\DISM') 168 'DISM logs (>7 days)'
$md = Join-Path $W 'MEMORY.DMP'; if (Test-Path $md) { $l = (Get-Item $md).Length; Remove-Item $md -Force; if (-not (Test-Path $md)) { $script:freed += $l; L '  MEMORY.DMP removed' } }

# ---- apps (only when closed)
$chromium = 'Cache\Cache_Data', 'Code Cache', 'GPUCache', 'Service Worker\CacheStorage', 'DawnGraphiteCache', 'DawnWebGPUCache'
if (-not (AppRunning 'Discord')) {
    foreach ($c in 'Cache\Cache_Data', 'Code Cache', 'GPUCache', 'DawnCache') { Clear-Dir (Join-Path $RA "discord\$c") 0 "Discord $c" }
}
if (-not (AppRunning 'steam', 'steamwebhelper')) {
    Clear-Dir (Join-Path $LA 'Steam\htmlcache') 0 'Steam web cache'
    Clear-Dir (Join-Path ${env:ProgramFiles(x86)} 'Steam\appcache\httpcache') 0 'Steam http cache'
}
if (-not (AppRunning 'Spotify')) {
    foreach ($c in 'Browser\Cache\Cache_Data', 'Browser\Code Cache', 'Browser\GPUCache') { Clear-Dir (Join-Path $LA "Spotify\$c") 0 "Spotify $c" }
}
$browsers = @(
    @{ n = 'chrome';  p = Join-Path $LA 'Google\Chrome\User Data' },
    @{ n = 'msedge';  p = Join-Path $LA 'Microsoft\Edge\User Data' },
    @{ n = 'brave';   p = Join-Path $LA 'BraveSoftware\Brave-Browser\User Data' },
    @{ n = 'opera';   p = Join-Path $RA 'Opera Software\Opera GX Stable' })
foreach ($b in $browsers) {
    if (-not (Test-Path $b.p) -or (AppRunning $b.n)) { continue }
    $profiles = @(Get-ChildItem -LiteralPath $b.p -Directory -ErrorAction SilentlyContinue | Where-Object { $_.Name -eq 'Default' -or $_.Name -like 'Profile *' })
    if ($b.n -eq 'opera') { $profiles = @(Get-Item -LiteralPath $b.p) }
    foreach ($pr in $profiles) { foreach ($c in $chromium) { Clear-Dir (Join-Path $pr.FullName $c) 0 ("{0} {1}" -f $b.n, $c) } }
    Clear-Dir (Join-Path $b.p 'ShaderCache') 0 ("{0} ShaderCache" -f $b.n)
    Clear-Dir (Join-Path $b.p 'GrShaderCache') 0 ("{0} GrShaderCache" -f $b.n)
}
if (-not (AppRunning 'firefox')) {
    Get-ChildItem (Join-Path $LA 'Mozilla\Firefox\Profiles') -Directory -ErrorAction SilentlyContinue | ForEach-Object {
        Clear-Dir (Join-Path $_.FullName 'cache2') 0 'Firefox cache'
        Clear-Dir (Join-Path $_.FullName 'startupCache') 0 'Firefox startup cache'
    }
}
if (-not (AppRunning 'FortniteClient-Win64-Shipping', 'FortniteLauncher', 'EpicGamesLauncher')) {
    Clear-Dir (Join-Path $LA 'FortniteGame\Saved\Logs') 0 'Fortnite logs'
    Clear-Dir (Join-Path $LA 'FortniteGame\Saved\Crashes') 0 'Fortnite crash reports'
    Clear-Dir (Join-Path $LA 'EpicGamesLauncher\Saved\Logs') 0 'Epic launcher logs'
    Clear-Dir (Join-Path $LA 'EpicGamesLauncher\Saved\webcache_4430') 0 'Epic launcher web cache'
}
if (-not (AppRunning 'VALORANT-Win64-Shipping', 'RiotClientServices')) {
    Clear-Dir (Join-Path $LA 'VALORANT\Saved\Logs') 0 'Valorant logs'
    Clear-Dir (Join-Path $LA 'VALORANT\Saved\Crashes') 0 'Valorant crash reports'
}

# ---- shader caches: only after an NVIDIA driver change
$drv = ''
try {
    $nv = Get-CimInstance Win32_VideoController | Where-Object { $_.Name -match 'NVIDIA' } | Select-Object -First 1
    if ($nv) { $drv = [string]$nv.DriverVersion }
} catch { }
$statePath = Join-Path $PT.Root 'puppytool-clean.json'
$state = $null; try { $state = Get-Content $statePath -Raw | ConvertFrom-Json } catch { }
$lastDrv = ''; if ($state -and $state.driver) { $lastDrv = [string]$state.driver }
if ($drv -and $lastDrv -and $drv -ne $lastDrv) {
    L "  NVIDIA driver changed ($lastDrv -> $drv): clearing shader caches once"
    Clear-Dir (Join-Path $LA 'NVIDIA\DXCache') 0 'NVIDIA DX shader cache'
    Clear-Dir (Join-Path $LA 'NVIDIA\GLCache') 0 'NVIDIA GL shader cache'
    Clear-Dir (Join-Path $LA 'NVIDIA Corporation\NV_Cache') 0 'NVIDIA NV_Cache'
    Clear-Dir (Join-Path $LA 'D3DSCache') 0 'DirectX shader cache'
}

$mbAll = [math]::Round($script:freed / 1MB, 1)
L ("done: {0} MB freed, {1} items{2}" -f $mbAll, $script:items, $(if ($script:stopped) { ' (stopped early - game started)' } else { '' }))
@{ last = (Get-Date -Format 'yyyy-MM-dd HH:mm'); freedMB = $mbAll; items = $script:items; driver = $(if ($drv) { $drv } else { $lastDrv }) } |
    ConvertTo-Json | Set-Content -LiteralPath $statePath -Encoding UTF8
