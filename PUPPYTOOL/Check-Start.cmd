@echo off
setlocal
title CuteOS - Start diagnostics
echo Checking Start for the current Windows user. No settings will be changed.
set "CuteCheckFile=%~f0"
set "CuteReport=%TEMP%\CuteOS-Start-%RANDOM%-%RANDOM%.txt"
"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoLogo -NoProfile -NonInteractive -Command "try { $src=[IO.File]::ReadAllText($env:CuteCheckFile); $result = & ([scriptblock]::Create(($src -split '(?m)^:REPORT\r?\n',2)[1])) *>&1 | Out-String -Stream | ForEach-Object { Write-Host $_; $_ } | Out-String -Width 180; $rc=0 } catch { $result=($_ | Out-String); $rc=1 ; Write-Host $result }; Set-Content -LiteralPath $env:CuteReport -Value $result -Encoding UTF8; exit $rc"
set "rc=%ERRORLEVEL%"
if exist "%CuteReport%" echo Report saved to "%CuteReport%"
if not "%rc%"=="0" echo The check encountered an error. Please share the message above.
if /i not "%~1"=="--ci" pause
exit /b %rc%
:REPORT
$ErrorActionPreference='Stop'
$name='Microsoft.Windows.StartMenuExperienceHost'
$manifest=Join-Path $env:windir 'SystemApps\Microsoft.Windows.StartMenuExperienceHost_cw5n1h2txyewy\AppxManifest.xml'
$pkg=Get-AppxPackage -Name $name
$session=[Diagnostics.Process]::GetCurrentProcess().SessionId
function Get-SessionProcesses([string]$Image) {
    Get-Process -Name $Image -ErrorAction SilentlyContinue | Where-Object { $_.SessionId -eq $session }
}
$hostProcesses=@(Get-SessionProcesses 'StartMenuExperienceHost')
$service=Get-Service -Name BrokerInfrastructure -ErrorAction SilentlyContinue
$build=Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion'
[pscustomobject]@{
 Build="$($build.CurrentBuild).$($build.UBR)"
 Registered=[bool]$pkg
 Status=$pkg.Status
 ManifestPresent=(Test-Path -LiteralPath $manifest)
 ShellCount=@(Get-SessionProcesses 'cuteshell').Count
 ExplorerCount=@(Get-SessionProcesses 'explorer').Count
 NativeStartCount=$hostProcesses.Count
 BrokerInfrastructure=$service.Status
 EventLogService=(Get-Service -Name EventLog -ErrorAction SilentlyContinue).Status
}
$log=Join-Path $env:LOCALAPPDATA 'CuteOS\cuteshell.log'
try { if(Test-Path -LiteralPath $log){Get-Content -LiteralPath $log -Tail 1000 | Select-String 'Start button|Windows-key hook|Start key mask|Start key toggle processed|agent started|agent stopped' | Select-Object -Last 30 | ForEach-Object {$_.Line}} } catch { Write-Output 'CuteShell log unavailable.' }

# Read only: record boot/login timing and the relevant configuration, with no keyboard capture.
try {
    $dir=Join-Path $env:ProgramData 'PUPPYOS\PUPPYTOOL'
    $ver=Join-Path $dir 'version.txt'
    if(Test-Path -LiteralPath $ver){ Write-Output ("Installed CuteTool: " + (Get-Content -LiteralPath $ver -Raw).Trim()) }
    foreach($taskName in 'PUPPYTOOL','CuteShell Early Start'){
        $task=Get-ScheduledTask -TaskName $taskName -TaskPath '\' -ErrorAction SilentlyContinue
        if($task){
            $info=Get-ScheduledTaskInfo -TaskName $taskName -TaskPath '\'
            Write-Output ("Task {0}: state={1}; delay={2}; last={3}; result={4}" -f $taskName,$task.State,($task.Triggers.Delay -join ','),$info.LastRunTime,$info.LastTaskResult)
        }else{ Write-Output "Task $taskName absent" }
    }
    foreach($p in @(Get-SessionProcesses 'cuteshell')){
        try { Write-Output ("CuteShell process PID={0}, started={1:u}" -f $p.Id,$p.StartTime) } catch {}
    }
    $ini=Join-Path $env:LOCALAPPDATA 'CuteOS\cuteshell.ini'
    if(Test-Path -LiteralPath $ini){
        $section=''
        foreach($line in Get-Content -LiteralPath $ini){
            if($line -match '^\s*\[([^\]]+)\]'){ $section=$Matches[1] }
            elseif($section -eq 'start' -and $line -match '^\s*(enabled|win_key|taskbar_button)\s*='){ Write-Output ("Start config: "+$line.Trim()) }
        }
    }
    $shell=Join-Path $dir 'cuteshell.exe'
    if(Test-Path -LiteralPath $shell){
        Write-Output ("CuteShell SHA256: " + (Get-FileHash -LiteralPath $shell).Hash)
    }
} catch { Write-Output ("Startup details unavailable: " + $_.Exception.Message) }
Write-Output 'For key diagnosis: after the error, dismiss it if possible without signing out, then rerun this report. If signing out is necessary, run it again after signing in; previous key events may still be in the log.'

# A dormant Start host is normal. Look for actual failure events instead.
try {
$events=@(Get-WinEvent -FilterHashtable @{LogName='Application';Id=1000,1001,1002;StartTime=(Get-Date).AddDays(-1)} -MaxEvents 300 -ErrorAction Stop |
 Where-Object { $_.Message -match '(StartMenuExperienceHost|ShellExperienceHost|explorer|cuteshell)\.exe' } | Select-Object -First 6)
foreach ($event in $events) {
    $app=[regex]::Match($event.Message,'(?i)(StartMenuExperienceHost|ShellExperienceHost|explorer|cuteshell)\.exe').Value
    Write-Output ("Recent event {0:u} ID={1} Image={2}" -f $event.TimeCreated,$event.Id,$app)
}
} catch {
    if ($_.FullyQualifiedErrorId -like 'NoMatchingEventsFound*') {
        Write-Output 'No recent application crash events found.'
    } else {
        Write-Output ('Event history unavailable (optional): ' + $_.Exception.Message)
    }
}
if (!$pkg -and (Test-Path -LiteralPath $manifest)) { Write-Output 'Native Start missing for this account. The Microsoft manifest is available for current-user registration.' }
elseif (!$pkg) { Write-Warning 'Start files are missing. Registration alone cannot fix this installation. Restore the Windows component using a supported Windows repair or a known-good backup; CuteOS customizations may need reapplication.' }
elseif ($pkg.Status -ne 'Ok') { Write-Warning 'Native Start package is present but unhealthy. Inspect deployment events before attempting repairs.' }
