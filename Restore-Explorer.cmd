@echo off
setlocal
title CuteOS - Restore Windows Explorer
set "CuteFile=%~f0"
"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoLogo -NoProfile -Command "try { $src=[IO.File]::ReadAllText($env:CuteFile); & ([scriptblock]::Create(($src -split '(?m)^:BEGIN\r?\n',2)[1])) } catch { Write-Host $_.Exception.Message -ForegroundColor Red; exit 1 }"
set "rc=%ERRORLEVEL%"
pause
exit /b %rc%
:BEGIN
$ErrorActionPreference='Stop'
function Invoke-ExplorerMigration {
# Current user only. Preview by default. Close Files before applying.
[CmdletBinding(SupportsShouldProcess=$true)]
param([switch]$Apply,[switch]$UninstallFiles)
$ErrorActionPreference='Stop'
$root=[Microsoft.Win32.Registry]::CurrentUser
$launcher='"%LOCALAPPDATA%\Files\Files.App.Launcher.exe"'
$entries=[ordered]@{
 'Software\Classes\Folder\shell\open\command'=($launcher+' "%1"')
 'Software\Classes\Folder\shell\explore\command'=($launcher+' "%1"')
 'Software\Classes\CLSID\{52205fd8-5dfb-447d-801a-d0b52f2e83e1}\shell\opennewwindow\command'=$launcher
}
function Test-Redirect($key,$expected) {
 if (!$key) {return $false}
 $raw=$key.GetValue('', $null, [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames)
 if ($raw -ne $expected) {
  if ($raw -like '*Files.App.Launcher.exe*') {throw 'Custom Files redirect found. Check manually before removing Files.'}
  return $false
 }
 if ($key.GetValueNames() -contains 'DelegateExecute' -and $key.GetValue('DelegateExecute') -ne '') {throw 'Custom folder handler found.'}
 return $true
}
$matchesFound=@(foreach($sub in $entries.Keys){
 $k=$root.OpenSubKey($sub)
 try {if (Test-Redirect $k $entries[$sub]) {$sub}} finally {if ($k){$k.Dispose()}}
})
$packages=@(foreach($n in 'Files','FilesStable','49306atecsolution.FilesUWP'){
 foreach($p in (Get-AppxPackage -Name $n)) {
  if ($p.InstallLocation -and (Test-Path -LiteralPath (Join-Path $p.InstallLocation 'Assets\FilesOpenDialog\Files.App.Launcher.exe'))) {$p}
 }
})
Write-Output "CuteOS folder redirects found: $($matchesFound.Count)"
$matchesFound
$packages | Select-Object Name,PackageFullName,Publisher
if (!$Apply){Write-Output 'Preview only. -Apply restores Explorer. Add -UninstallFiles to remove the listed app for this user.';return}
if ($UninstallFiles -and $packages.Count -gt 1){throw 'Multiple Files packages found. Choose the correct app in Windows Settings.'}
if ($UninstallFiles -and !$packages.Count){Write-Warning 'No verified Files package. Skipping package removal.'}
if ($matchesFound.Count -and $PSCmdlet.ShouldProcess('Current user folder commands','Back up and remove CuteOS Files overrides')) {
 $backup=Join-Path $env:LOCALAPPDATA ('CuteOS\ExplorerBackup-'+[guid]::NewGuid().ToString())
 New-Item -ItemType Directory -Path $backup | Out-Null
 Write-Output "Registry backups: $backup"
 $i=0
 foreach ($sub in $matchesFound) {
  $i++
  & "$env:SystemRoot\System32\reg.exe" export "HKCU\$sub" (Join-Path $backup "$i.reg") /y
  if ($LASTEXITCODE -ne 0) {throw 'Registry backup failed. No changes applied.'}
 }
 foreach ($sub in $matchesFound) {
  $k=$root.OpenSubKey($sub,$true)
  try {
   if (!(Test-Redirect $k $entries[$sub])) {throw 'Folder handler changed. Stop and review the backups.'}
   $k.DeleteValue('DelegateExecute',$false)
   $k.DeleteValue('')
  } finally {if ($k){$k.Dispose()}}
 }
}
if ($UninstallFiles -and $packages.Count -eq 1 -and $PSCmdlet.ShouldProcess($packages[0].PackageFullName,'Uninstall Files for current user')) {
 foreach ($sub in $entries.Keys) {
  $k=$root.OpenSubKey($sub)
  try {if (Test-Redirect $k $entries[$sub]) {throw 'Files still handles folders. Uninstall skipped.'}} finally {if ($k){$k.Dispose()}}
 }
 Remove-AppxPackage -Package $packages[0].PackageFullName -ErrorAction Stop
 if (Get-AppxPackage -Name $packages[0].Name) {throw 'Package still registered. Check Windows Settings.'}
}

}
if ([Security.Principal.WindowsIdentity]::GetCurrent().IsSystem) {throw 'Use the desktop account that opens Files.'}
Write-Host 'Current account only. Finish any transfers and close Files before proceeding.'
Invoke-ExplorerMigration | Out-Host
Write-Host '1  Restore Explorer and uninstall verified Files (its local settings can be lost)'
Write-Host '2  Restore Explorer only'
Write-Host 'Other keys cancel. Known redirects are backed up before removal.'
$answer=Read-Host 'Choose 1 or 2'
if ($answer -notin '1','2') {Write-Host 'Cancelled.'; return}
Invoke-ExplorerMigration -Apply -UninstallFiles:($answer -eq '1') -Confirm:$false | Out-Host
Write-Host 'Test Win+E and opening folders. If necessary, sign out and back in.'
Write-Host 'Pinned Files shortcuts are separate. Unpin Files and pin File Explorer.'
