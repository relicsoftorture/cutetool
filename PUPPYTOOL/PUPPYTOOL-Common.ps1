# PUPPYTOOL-Common.ps1 - shared paths/helpers for PUPPYTOOL (dot-sourced)
$PT = @{
    Root     = $(if ($env:PUPPYOS_TEST_ROOT) { $env:PUPPYOS_TEST_ROOT } else { Join-Path $env:ProgramData 'PUPPYOS' })   # CI tests point this at a temp folder
    Dir      = $(if ($env:PUPPYOS_TEST_ROOT) { Join-Path $env:PUPPYOS_TEST_ROOT 'PUPPYTOOL' } else { Join-Path $env:ProgramData 'PUPPYOS\PUPPYTOOL' })
    Config   = $(if ($env:PUPPYOS_TEST_ROOT) { Join-Path $env:PUPPYOS_TEST_ROOT 'puppytool.json' } else { Join-Path $env:ProgramData 'PUPPYOS\puppytool.json' })
    LowGuid  = '77777777-7777-7777-7777-777777777777'   # CuteOS Low Latency (imported by the playbook)
    DeskGuid = '77777777-7777-7777-7777-777777777778'   # CuteOS Desktop (created by PUPPYTOOL)
}
function PT-Log([string]$file, [string]$m) {
    $line = '{0}  {1}' -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'), $m
    Write-Host $line
    try { Add-Content -LiteralPath (Join-Path $PT.Root $file) -Value $line -Encoding UTF8 } catch { }
}
function PT-DefaultConfig {
    [ordered]@{
        mode       = 'Auto'      # Auto | LowLatency | Desktop
        games      = @('FortniteClient-Win64-Shipping', 'VALORANT-Win64-Shipping', 'javaw')
        switchBackSeconds = 30
        closeApps  = $false      # game mode: close the apps below while a game runs
        closeList  = @('EpicGamesLauncher', 'EpicWebHelper', 'steam', 'steamwebhelper')
        reopenApps = $false
        matchReport = $false     # PresentMon match report (off = nothing recorded)
        threadBoost = $true      # while a game runs: background apps on the E-cores, game High priority
        highGames  = @()         # games PUPPYTOOL gave High priority (removed when thread boost is turned off)
        notGames   = @()         # "Never a game": auto-detect skips these (CuteOS apps are always skipped)
        timerOn    = $false      # timer resolution while a game runs (only after the PUPPYTOOL timer test)
        timerTested = $false
        timerRes   = 0           # best value from the test, 100-ns units (0 = no gain)
        windowsPin = 'installed' # Windows feature-update lock: 'installed' = stay on the installed version (e.g. 23H2 / 25H2),
                                 # 'off' = no lock (CuteTool removes only its own lock), or a version like '24H2'
    }
}
function PT-ReadConfig {
    $d = PT-DefaultConfig
    try {
        if (Test-Path $PT.Config) {
            $c = Get-Content $PT.Config -Raw | ConvertFrom-Json
            foreach ($k in @($d.Keys)) { if ($null -ne $c.$k) { $d[$k] = $c.$k } }
        }
    } catch { }
    return $d
}
# Writes the keys in $cfg INTO the existing file: keys this script doesn't know (CuteTool's dock, music EQ, GitHub, ...)
# are kept. Written to a temp file first and swapped in, with the previous file kept as puppytool.json.bak.
function PT-WriteConfig($cfg) {
    try {
        $all = [ordered]@{}; $fromBak = $false; $old = $null
        if (Test-Path $PT.Config) {
            try { $old = Get-Content $PT.Config -Raw | ConvertFrom-Json } catch { $old = $null }
            if ($null -eq $old) { $fromBak = $true; try { $old = Get-Content ($PT.Config + '.bak') -Raw -ErrorAction Stop | ConvertFrom-Json } catch { $old = $null } }
        }
        if ($null -ne $old) { foreach ($p in $old.PSObject.Properties) { $all[$p.Name] = $p.Value } }
        foreach ($k in @($cfg.Keys)) { $all[$k] = $cfg[$k] }
        $tmp = $PT.Config + '.tmp'
        ($all | ConvertTo-Json -Depth 6) | Set-Content -LiteralPath $tmp -Encoding UTF8
        $null = Get-Content $tmp -Raw | ConvertFrom-Json            # only swap in a file that parses
        # a damaged current file is set aside (.damaged) instead of replacing the good .bak
        if (Test-Path $PT.Config) { if ($fromBak) { Move-Item -LiteralPath $PT.Config -Destination ($PT.Config + '.damaged') -Force } else { Copy-Item -LiteralPath $PT.Config -Destination ($PT.Config + '.bak') -Force } }
        Move-Item -LiteralPath $tmp -Destination $PT.Config -Force
    } catch { }
}
# Windows feature-update lock (TargetReleaseVersion policy). Replaces the old fixed "stay on 23H2", which on a 24H2+
# install pointed at an older release than the one installed. CuteTool only changes a lock it set itself: if the
# policy holds a value CuteTool didn't write (you or another tool set it), it's left alone.
function PT-FeaturePin([scriptblock]$log) {
    $wu = 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate'
    $mark = Join-Path $PT.Root 'feature-pin.txt'
    $mode = [string](PT-ReadConfig).windowsPin; if (-not $mode) { $mode = 'installed' }
    $cur = [string](Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion' -ErrorAction SilentlyContinue).DisplayVersion
    $have = [string](Get-ItemProperty $wu -ErrorAction SilentlyContinue).TargetReleaseVersionInfo
    $ours = if (Test-Path $mark) { (Get-Content $mark -Raw).Trim() } else { '' }
    # before 3.40.49 CuteTool always wrote '23H2' and kept no marker - that value counts as CuteTool's;
    # the CuteOS playbook writes the installed version (no marker) - also CuteTool's to manage
    $owned = (-not $have) -or ($have -eq $ours) -or ((-not $ours) -and ($have -eq '23H2' -or $have -eq $cur))
    if (-not $owned) { & $log ('feature-update lock: left as is ({0}) - not set by CuteTool' -f $have); return }
    if ($mode -eq 'off') {
        if ($have) { foreach ($n in 'TargetReleaseVersion', 'ProductVersion', 'TargetReleaseVersionInfo') { Remove-ItemProperty -Path $wu -Name $n -ErrorAction SilentlyContinue } }
        Remove-Item $mark -Force -ErrorAction SilentlyContinue
        & $log 'feature-update lock: off (windowsPin = off)'; return
    }
    $target = if ($mode -eq 'installed') { $cur } else { $mode.ToUpper() }
    if ($target -notmatch '^\d\dH[12]$') { & $log ('feature-update lock: no valid version (windowsPin = {0}, installed = {1}) - not changed' -f $mode, $cur); return }
    if ($cur -match '^\d\dH[12]$' -and $target -lt $cur) { & $log ('feature-update lock: {0} is older than the installed {1} - locking to {1} instead' -f $target, $cur); $target = $cur }
    New-Item -Path $wu -Force | Out-Null
    New-ItemProperty -Path $wu -Name TargetReleaseVersion -PropertyType DWord -Value 1 -Force | Out-Null
    New-ItemProperty -Path $wu -Name ProductVersion -PropertyType String -Value 'Windows 11' -Force | Out-Null
    New-ItemProperty -Path $wu -Name TargetReleaseVersionInfo -PropertyType String -Value $target -Force | Out-Null
    Set-Content -LiteralPath $mark -Value $target
    & $log ('feature-update lock: stay on {0} (installed {1}, windowsPin = {2})' -f $target, $cur, $mode)
}
function PT-PlanExists([string]$guid) {
    return [bool]((& powercfg.exe /list) -match [regex]::Escape($guid))
}
# "CuteOS Desktop": a copy of CuteOS Low Latency tuned to be quiet for Discord / Spotify / YouTube:
#   - turbo off (max processor state 99 % -> CPU stays at about 3.4 GHz base, much lower voltage)
#   - CPU may clock down (min state 5 %) and idle
#   - EPP 60 (P-cores) / 80 (E-cores): prefer efficiency
# Everything else (PCIe, USB, core parking off) stays as in Low Latency. Created if missing; the
# settings are re-applied every time, so updates to this list reach existing installs.
function PT-EnsureDesktopPlan {
    # a desktop plan shipped from the power plan editor (CuteOS_Desktop.pow) wins over the built-in defaults
    $shipped = Join-Path $PT.Dir 'CuteOS_Desktop.pow'
    $haveShipped = Test-Path $shipped
    if (-not (PT-PlanExists $PT.DeskGuid)) {
        if ($haveShipped) {
            & powercfg.exe -import $shipped $PT.DeskGuid | Out-Null
        } else {
            if (-not (PT-PlanExists $PT.LowGuid)) { return $false }
            & powercfg.exe -duplicatescheme $PT.LowGuid $PT.DeskGuid | Out-Null
        }
        if (-not (PT-PlanExists $PT.DeskGuid)) { return $false }
    }
    & powercfg.exe -changename $PT.DeskGuid 'CuteOS Desktop' 'CuteOS: quiet plan while no game runs (turbo off, CPU may idle)' | Out-Null
    # when a desktop plan was shipped, it already carries the wanted values - don't re-apply the built-in ones
    if (-not $haveShipped) {
    $sub = '54533251-82be-4824-96c1-47b60b740d00'
    foreach ($s in @(
        @('bc5038f7-23e0-4960-96da-33abaf5935ec', 99),   # maximum processor state 99 % = turbo off
        @('893dee8e-2bef-41e0-89c6-b55d0929964c', 5),    # minimum processor state 5 %
        @('5d76a2ca-e8c0-402f-a133-2158492d58ad', 0),    # processor idle allowed
        @('36687f9e-e3a5-4dbf-b1dc-15eb381c6863', 60),   # EPP P-cores: efficiency
        @('36687f9e-e3a5-4dbf-b1dc-15eb381c6864', 80))) { # EPP E-cores
        & powercfg.exe /setacvalueindex $PT.DeskGuid $sub $s[0] $s[1] 2>&1 | Out-Null
        & powercfg.exe /setdcvalueindex $PT.DeskGuid $sub $s[0] $s[1] 2>&1 | Out-Null
    }
    }
    # re-activate if it is the active plan, so changed values take effect
    if ((& powercfg.exe /getactivescheme) -match [regex]::Escape($PT.DeskGuid)) { & powercfg.exe /setactive $PT.DeskGuid | Out-Null }
    return $true
}
# PUPPYTOOL logon task: native exe if it was built, otherwise the PowerShell tray version
function PT-RegisterPuppytoolTask {
    $exe = Join-Path $PT.Dir 'PUPPYTOOL.exe'
    if (Test-Path $exe) { PT-RegisterLogonTask 'PUPPYTOOL' $exe '--tray' $PT.Dir 'PT0S' 'S-1-5-32-544' }
    else { PT-RegisterLogonTask 'PUPPYTOOL' 'wscript.exe' ('"{0}"' -f (Join-Path $PT.Dir 'PUPPYTOOL.vbs')) $PT.Dir 'PT0S' 'S-1-5-32-544' }
}
function PT-RegisterLogonTask([string]$name, [string]$exe, [string]$arguments, [string]$workDir, [string]$delay = 'PT10S', [string]$groupId = 'S-1-5-32-545') {
    if ($arguments) { $act = New-ScheduledTaskAction -Execute $exe -Argument $arguments -WorkingDirectory $workDir }
    else { $act = New-ScheduledTaskAction -Execute $exe -WorkingDirectory $workDir }
    $trg = New-ScheduledTaskTrigger -AtLogOn; if ($delay -ne 'PT0S') { $trg.Delay = $delay }
    $prn = New-ScheduledTaskPrincipal -GroupId $groupId -RunLevel Highest
    $set = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -ExecutionTimeLimit ([TimeSpan]::Zero) -MultipleInstances IgnoreNew
    Register-ScheduledTask -TaskName $name -Action $act -Trigger $trg -Principal $prn -Settings $set -Force -ErrorAction Stop | Out-Null
}
