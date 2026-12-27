param([Parameter(Mandatory=$true)][string]$Controller)
$ErrorActionPreference='Stop'
$root = Join-Path $env:ProgramData 'PUPPYOS'
$marker = Join-Path $root 'winrust-desktop.active'
$before = Test-Path -LiteralPath $marker
$cases = @{
  Status = 'list'
  FileManager = 'install rust-explorer-app --yes'
  Search = 'install rust-search --yes'
  TaskManager = 'install rtaskmgr-win32 --yes'
  Taskbar = 'install topbar rust-search --yes'
  Desktop = 'install topbar rust-search rust-explorer rtaskmgr-win32 --yes'
  Manage = ''
  Rollback = 'rollback --yes'
}
foreach ($k in $cases.Keys) {
  $plan = & $Controller -Action $k -Plan | ConvertFrom-Json
  if (($plan.Arguments -join ' ') -ne $cases[$k] -or $plan.Version -ne '0.9.0') { throw "Wrong command for $k" }
  if ($plan.SuspendCuteShell -ne ($k -in @('Taskbar','Desktop','Manage'))) { throw "Wrong handoff for $k" }
}
if ((Test-Path -LiteralPath $marker) -ne $before) { throw 'Preview changed handoff marker' }
Write-Host 'WinRust controller plans verified (no installation).'
