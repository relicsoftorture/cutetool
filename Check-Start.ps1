# Run in Windows PowerShell as the affected user. No changes without -RegisterMissing.
param([switch]$RegisterMissing)
$ErrorActionPreference='Stop'
$name='Microsoft.Windows.StartMenuExperienceHost'
$manifest=Join-Path $env:windir 'SystemApps\Microsoft.Windows.StartMenuExperienceHost_cw5n1h2txyewy\AppxManifest.xml'
$pkg=Get-AppxPackage -Name $name
$build=Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion'
[pscustomobject]@{
 Build="$($build.CurrentBuild).$($build.UBR)"
 Registered=[bool]$pkg
 Status=$pkg.Status
 ManifestPresent=(Test-Path -LiteralPath $manifest)
 ShellCount=@(Get-Process -Name cuteshell -ErrorAction SilentlyContinue).Count
}
$log=Join-Path $env:LOCALAPPDATA 'CuteOS\cuteshell.log'
if(Test-Path -LiteralPath $log){Get-Content -LiteralPath $log -Tail 150 | Select-String 'Start button|Windows-key hook|agent started' | Select-Object -Last 12}
if (!$RegisterMissing -or $pkg) {return}
$id=[Security.Principal.WindowsIdentity]::GetCurrent()
if ([Security.Principal.WindowsPrincipal]::new($id).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {throw 'Run in a non-elevated Windows PowerShell window.'}
if (!(Test-Path -LiteralPath $manifest)) {throw 'Missing Windows component. Registration cannot restore absent files.'}
Add-AppxPackage -Path $manifest -Register -DisableDevelopmentMode
if (!(Get-AppxPackage -Name $name)) {throw 'Still missing.'}
Write-Output 'Start package registered for this user. Retest after sign-out.'
