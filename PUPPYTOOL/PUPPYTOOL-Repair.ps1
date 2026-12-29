<#
    Complete, non-destructive CuteOS baseline repair. Does not reinstall Windows, delete apps,
    disable security, reset hardware, override chosen theme or run old/deprecated setup scripts.
    -FeaturePin retains the old standalone feature-lock action.
    -Plan previews scope; -UndoBaseline restores only the journaled baseline values.
#>
param([string]$FeaturePin = '',[switch]$Plan,[switch]$UndoBaseline)
$ErrorActionPreference='Stop'
. (Join-Path $PSScriptRoot 'PUPPYTOOL-Common.ps1')
function L($m) { PT-Log 'repair.log' $m }
if ($FeaturePin) {
    if ($FeaturePin -notmatch '^(installed|off|\d\dH[12])$') { L ('windowsPin: invalid value ' + $FeaturePin); exit 1 }
    PT-WriteConfig @{ windowsPin = $FeaturePin.ToLower() -replace 'h', 'H' }
    PT-FeaturePin { param($m) L $m }
    exit 0
}
$baseline=Join-Path $PSScriptRoot 'CuteOS-RepairBaseline.ps1'
if ($Plan) { & $baseline -Action Plan; return }
if ($UndoBaseline) { & $baseline -Action Undo; return }
$admin=[Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())
if (!$admin.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {throw 'Open elevated CuteTool to repair CuteOS.'}
$mutex=[Threading.Mutex]::new($false,'Global\CuteToolFullRepair')
$held=$false
$failed=0
$skipped=0
function Step([string]$label,[scriptblock]$body) {
    L "---- $label"
    try { & $body; L "Completed: $label" } catch { $script:failed++; L "FAILED: $label - $($_.Exception.Message)" }
}
function Skip([string]$reason) {$script:skipped++; L "SKIP: $reason"}
function Child([string]$path,[string[]]$arguments=@()) {
    if (!(Test-Path -LiteralPath $path -PathType Leaf)) { throw "Missing bundled component: $path" }
    # Isolate legacy scripts that use exit; preserve the parent log and continue other steps.
    $argList=@('-NoLogo','-NoProfile','-ExecutionPolicy','Bypass','-File',('"{0}"' -f $path))+$arguments
    $p=Start-Process -FilePath 'powershell.exe' -ArgumentList $argList -WindowStyle Hidden -Wait -PassThru
    if ($p.ExitCode -ne 0) {throw "$([IO.Path]::GetFileName($path)) exit $($p.ExitCode)"}
}
try {
    try {$held=$mutex.WaitOne(0)} catch [Threading.AbandonedMutexException] {$held=$true}
    if (!$held) {throw 'Repair already running.'}
    $config=PT-ReadConfig
    $active=@($config.games | Where-Object { $_ -and (Get-Process -Name ([IO.Path]::GetFileNameWithoutExtension($_)) -ErrorAction SilentlyContinue) })
    if ($active.Count) {throw ('Close running games before repair: '+($active -join ', '))}
    L '===== Complete CuteOS repair ====='
    L 'Close games before repair. Registry changes may need a restart. No forced reboot or driver restart.'
    Step 'Reviewed OS registry, services and scheduled-task baseline' { & $baseline -Action Apply }
    Step 'CuteTool logon and tray integration' {
        PT-RegisterPuppytoolTask
        if (!(Get-ScheduledTask -TaskName 'PUPPYTOOL Clean' -ErrorAction SilentlyContinue)) {
            PT-RegisterLogonTask 'PUPPYTOOL Clean' 'wscript.exe' ('"{0}" "{1}"' -f (Join-Path $PT.Dir 'PUPPYTOOL-Hidden.vbs'), (Join-Path $PT.Dir 'PUPPYTOOL-Clean.ps1')) $PT.Dir 'PT5S'
        }
        # Do not recreate retired Raw Accel or force Afterburner fan/clock profiles.
        $mb=Join-Path $env:ProgramData 'Microsoft\Windows\Start Menu\Programs\StartUp\PUPPYOS Media Bar.lnk'
        if (Test-Path -LiteralPath $mb) {Remove-Item -LiteralPath $mb -Force}
    }
    Step 'Power plans (repair missing plans, retain user edits and active plan)' {Child (Join-Path $PSScriptRoot 'CuteOS-PowerPlans.ps1') @('-Activate','none')}
    Step 'Current desktop appearance' {
        $shell=Join-Path $PSScriptRoot 'cuteshell.exe'
        if (!(Test-Path -LiteralPath $shell)) {throw 'CuteShell missing; update CuteTool.'}
        $marker=Join-Path $PT.Root 'winrust-desktop.active'
        if (Test-Path -LiteralPath $marker) {
            if ((Get-Content -LiteralPath $marker -Raw).Trim() -ne 'active') {throw 'WinRust handoff is pending; use Desktop > WinRust recovery.'}
            Child (Join-Path $PSScriptRoot 'PUPPYTOOL-WinRust.ps1') @('-Action','Theme')
            $action='apply-look'
        } else { $action='apply' }
        $process=Start-Process -FilePath $shell -ArgumentList $action -Wait -PassThru
        if ($process.ExitCode -ne 0) {throw "CuteShell exit $($process.ExitCode)"}
    }
    # Require the existing network ownership marker; don't take over a new PC or a user-restored adapter.
    if (Test-Path -LiteralPath (Join-Path $PT.Root 'network-2.done')) {
        if ($env:SESSIONNAME -match '^RDP') {Skip 'Network repair during a remote session'}
        else {Step 'Previously applied network settings (no reset, restart or binding changes)' {Child (Join-Path $PSScriptRoot 'CuteOS-Network.ps1') @('-Repair')}}
    } else {Skip 'Network preset not previously owned by CuteOS; use the Network page to apply it.'}
    $nvidia=[bool](Get-CimInstance Win32_VideoController -ErrorAction SilentlyContinue | Where-Object Name -Match 'NVIDIA')
    if ($nvidia) {
        $gpu=Join-Path $PSScriptRoot 'PUPPYOS-GPU.ps1'
        if (!(Test-Path -LiteralPath $gpu)) {$gpu=Join-Path $PT.Root 'PUPPYOS-GPU.ps1'}
        Step 'NVIDIA per-adapter power settings (preserve GPU tuning history)' {Child $gpu}
        # Only reuse an existing installed inspector. Do not fetch and execute an unsigned tool silently.
        $inspector=Join-Path $PT.Root 'nvidiaProfileInspector.exe'
        $nip=Join-Path $PSScriptRoot 'PUPPYOS-Base.nip'
        if (!(Test-Path -LiteralPath $nip)) {$nip=Join-Path $PT.Root 'PUPPYOS-Base.nip'}
        if ((Test-Path -LiteralPath $inspector) -and (Test-Path -LiteralPath $nip) -and !(Get-Process nvidiaProfileInspector -ErrorAction SilentlyContinue)) {
            Step 'Bundled NVIDIA profile (Inspector may show a result dialog)' {
                $doc=[xml](Get-Content -LiteralPath $nip -Raw)
                if ($doc.DocumentElement.LocalName -ne 'ArrayOfProfile' -or !$doc.ArrayOfProfile.Profile) {throw 'Invalid bundled NVIDIA profile.'}
                $p=Start-Process -FilePath $inspector -ArgumentList @('-replaceImport',('"{0}"' -f $nip)) -WorkingDirectory (Split-Path -Parent $inspector) -Wait -PassThru
                if ($p.ExitCode -ne 0) {throw "Inspector exit $($p.ExitCode)"}
                L 'Inspector exited; review its displayed import result, exit code does not prove import.'
            }
        } else {Skip 'NVIDIA profile: installed Inspector/profile missing or Inspector is open. Use GPU > NVIDIA profile.'}
    } else {Skip 'NVIDIA-specific settings on non-NVIDIA PC'}
    Step 'Dependency preparation and enabled match-report recovery' {Child (Join-Path $PSScriptRoot 'PUPPYTOOL-Dependencies.ps1') @('-Action','Prepare')}
    Step 'Configured feature-version pin' {PT-FeaturePin {param($m) L $m}}
    L 'Not repeated: boot/BCD, driver install, app removal, security and logging changes, device disabling, permissions, clean-up/resetbase, display/CRU, affinity masks, fan curves, accessibility or shell replacement.'
    L "Repair finished: $failed failed stages, $skipped skipped components. Review repair-baseline.log and repair.log. Baseline undo: CuteOS-RepairBaseline.ps1 -Action Undo."
    $chk=Join-Path $PT.Root 'Check-CuteOS.ps1'
    if (Test-Path -LiteralPath $chk) {
        try {Start-Process -FilePath 'powershell.exe' -ArgumentList @('-NoProfile','-ExecutionPolicy','Bypass','-File',('"{0}"' -f $chk)) -WindowStyle Hidden} catch {L "Report could not open: $($_.Exception.Message)"}
    } else {Start-Process notepad.exe ('"{0}"' -f (Join-Path $PT.Root 'repair.log'))}
    if ($failed) {exit 1}
} finally {if ($held) {$mutex.ReleaseMutex()};$mutex.Dispose()}
