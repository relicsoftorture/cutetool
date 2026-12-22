# Run in Windows PowerShell as the affected user. No changes without -RegisterMissing.
param([switch]$RegisterMissing)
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
try { if(Test-Path -LiteralPath $log){Get-Content -LiteralPath $log -Tail 150 | Select-String 'Start button|Windows-key hook|Start key mask|agent started' | Select-Object -Last 12} } catch { Write-Output 'CuteShell log unavailable.' }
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
if (!$pkg -and (Test-Path -LiteralPath $manifest)) { Write-Output 'Native Start missing for this account. Run .\Check-Start.ps1 -RegisterMissing in non-admin Windows PowerShell to register it.' }
elseif (!$pkg) { Write-Warning 'Start files are missing. Registration alone cannot fix this installation.' }
elseif ($pkg.Status -ne 'Ok') { Write-Warning 'Native Start package is present but unhealthy. Inspect deployment events before attempting repairs.' }
if (!$RegisterMissing -or $pkg) {return}
$id=[Security.Principal.WindowsIdentity]::GetCurrent()
if ([Security.Principal.WindowsPrincipal]::new($id).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {throw 'Run in a non-elevated Windows PowerShell window.'}
if (!(Test-Path -LiteralPath $manifest)) {throw 'Missing Windows component. Registration cannot restore absent files.'}
Add-AppxPackage -Path $manifest -Register -DisableDevelopmentMode
if (!(Get-AppxPackage -Name $name)) {throw 'Still missing.'}
Write-Output 'Start package registered for this user. Retest after sign-out.'
