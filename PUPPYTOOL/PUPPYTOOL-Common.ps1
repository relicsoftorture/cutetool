# PUPPYTOOL-Common.ps1 - shared paths/helpers for PUPPYTOOL (dot-sourced)
$PT = @{
    Root     = Join-Path $env:ProgramData 'PUPPYOS'
    Dir      = Join-Path $env:ProgramData 'PUPPYOS\PUPPYTOOL'
    Config   = Join-Path $env:ProgramData 'PUPPYOS\puppytool.json'
    LowGuid  = '77777777-7777-7777-7777-777777777777'   # PUPPYOS Low Latency (imported by the playbook)
    DeskGuid = '77777777-7777-7777-7777-777777777778'   # PUPPYOS Desktop (created by PUPPYTOOL)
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
        notGames   = @()         # "Never a game": auto-detect skips these (Vain apps are always skipped)
        timerOn    = $false      # timer resolution while a game runs (only after the PUPPYTOOL timer test)
        timerTested = $false
        timerRes   = 0           # best value from the test, 100-ns units (0 = no gain)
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
function PT-WriteConfig($cfg) {
    try { ($cfg | ConvertTo-Json -Depth 4) | Set-Content -LiteralPath $PT.Config -Encoding UTF8 } catch { }
}
function PT-PlanExists([string]$guid) {
    return [bool]((& powercfg.exe /list) -match [regex]::Escape($guid))
}
# "PUPPYOS Desktop": a copy of PUPPYOS Low Latency tuned to be quiet for Discord / Spotify / YouTube:
#   - turbo off (max processor state 99 % -> CPU stays at about 3.4 GHz base, much lower voltage)
#   - CPU may clock down (min state 5 %) and idle
#   - EPP 60 (P-cores) / 80 (E-cores): prefer efficiency
# Everything else (PCIe, USB, core parking off) stays as in Low Latency. Created if missing; the
# settings are re-applied every time, so updates to this list reach existing installs.
function PT-EnsureDesktopPlan {
    # a desktop plan shipped from the power plan editor (PUPPYOS_Desktop.pow) wins over the built-in defaults
    $shipped = Join-Path $PT.Dir 'PUPPYOS_Desktop.pow'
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
    & powercfg.exe -changename $PT.DeskGuid 'PUPPYOS Desktop' 'PUPPYTOOL: quiet plan while no game runs (turbo off, CPU may idle)' | Out-Null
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
    if (Test-Path $exe) { PT-RegisterLogonTask 'PUPPYTOOL' $exe '' $PT.Dir 'PT8S' }
    else { PT-RegisterLogonTask 'PUPPYTOOL' 'wscript.exe' ('"{0}"' -f (Join-Path $PT.Dir 'PUPPYTOOL.vbs')) $PT.Dir 'PT8S' }
}
function PT-RegisterLogonTask([string]$name, [string]$exe, [string]$arguments, [string]$workDir, [string]$delay = 'PT10S') {
    if ($arguments) { $act = New-ScheduledTaskAction -Execute $exe -Argument $arguments -WorkingDirectory $workDir }
    else { $act = New-ScheduledTaskAction -Execute $exe -WorkingDirectory $workDir }
    $trg = New-ScheduledTaskTrigger -AtLogOn; $trg.Delay = $delay
    $prn = New-ScheduledTaskPrincipal -GroupId 'S-1-5-32-545' -RunLevel Highest
    $set = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -ExecutionTimeLimit ([TimeSpan]::Zero) -MultipleInstances IgnoreNew
    Register-ScheduledTask -TaskName $name -Action $act -Trigger $trg -Principal $prn -Settings $set -Force | Out-Null
}
