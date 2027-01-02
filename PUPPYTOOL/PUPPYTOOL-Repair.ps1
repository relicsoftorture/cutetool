<#
    Complete, non-destructive CuteOS baseline repair. Does not reinstall Windows, delete apps,
    disable security, reset hardware, run old/deprecated setup scripts.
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
    if ($env:CUTETOOL_BACKGROUND -eq '1') {
        & powershell.exe -NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File $path @arguments
        if ($LASTEXITCODE -ne 0) { throw "$([IO.Path]::GetFileName($path)) exit $LASTEXITCODE" }
    } else {
        $p=Start-Process -FilePath 'powershell.exe' -ArgumentList $argList -WindowStyle Hidden -Wait -PassThru
        if ($p.ExitCode -ne 0) {throw "$([IO.Path]::GetFileName($path)) exit $($p.ExitCode)"}
    }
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
    Step 'Restore YURI low latency settings' {Child (Join-Path $PSScriptRoot 'CuteOS-PowerPlans.ps1') @('-Force','-Activate','low')}
    Step 'Hardware-aware storage defaults' {Child (Join-Path $PSScriptRoot 'CuteOS-HardwarePolicy.ps1')}
    Step 'Restore CuteOS wallpaper, cursors, sounds and accent' {Child (Join-Path $PSScriptRoot 'CuteOS-Look.ps1')}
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
    if ($env:SESSIONNAME -match '^RDP') {Skip 'Network repair during a remote session'}
    else {Step 'Network settings (no reset, restart or binding changes)' {Child (Join-Path $PSScriptRoot 'CuteOS-Network.ps1') @('-Repair')}}
    $nvidia=[bool](Get-CimInstance Win32_VideoController -ErrorAction SilentlyContinue | Where-Object Name -Match 'NVIDIA')
    if ($nvidia) {
        $gpu=Join-Path $PSScriptRoot 'PUPPYOS-GPU.ps1'
        if (!(Test-Path -LiteralPath $gpu)) {$gpu=Join-Path $PT.Root 'PUPPYOS-GPU.ps1'}
        Step 'NVIDIA per-adapter power settings (preserve GPU tuning history)' {Child $gpu}
        # Reuse an existing Inspector rather than downloading a tool during repair.
        $inspector=Get-ChildItem -LiteralPath (Join-Path $PT.Root 'Tools\nvpi') -Filter 'nvidiaProfileInspector.exe' -File -Recurse -ErrorAction SilentlyContinue | Sort-Object {$_.FullName.Length} | Select-Object -First 1
        $nip=Join-Path $PSScriptRoot 'PUPPYOS-Base.nip'
        if ($inspector -and (Test-Path -LiteralPath $nip) -and !(Get-Process nvidiaProfileInspector -ErrorAction SilentlyContinue)) {
            Step 'Bundled NVIDIA profile (uncapped export/readback)' {
                Copy-Item -LiteralPath $nip -Destination (Join-Path $PT.Root 'PUPPYOS-Base.nip') -Force -ErrorAction Stop
                & (Join-Path $PSScriptRoot 'PUPPYTOOL-NvidiaProfile.ps1') -Inspector $inspector.FullName -ProfilePath $nip -Root $PT.Root
            }
        } else {Skip 'NVIDIA profile: current Inspector/profile missing or Inspector is open. Use GPU > NVIDIA profile.'}
    } else {Skip 'NVIDIA-specific settings on non-NVIDIA PC'}
    Step 'Dependency preparation and enabled match-report recovery' {Child (Join-Path $PSScriptRoot 'PUPPYTOOL-Dependencies.ps1') @('-Action','Prepare','-SkipRuntimes')}
    Step 'RustyFiles installed file manager (preserve existing folder choice)' {
        & powershell.exe -NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'PUPPYTOOL-Tools.ps1') -Tool rustyfiles -NoLaunch
        if ($LASTEXITCODE -ne 0) { throw "RustyFiles repair exited $LASTEXITCODE" }
    }
    Step 'Configured feature-version pin' {PT-FeaturePin {param($m) L $m}}
    L 'Not repeated: boot/BCD, driver install, app removal, security and logging changes, device disabling, permissions, clean-up/resetbase, display/CRU, affinity masks, fan curves, accessibility or shell replacement.'
    L "Repair finished: $failed failed stages, $skipped skipped components. Review repair-baseline.log and repair.log. Baseline undo: CuteOS-RepairBaseline.ps1 -Action Undo."
    $chk=Join-Path $PT.Root 'Check-CuteOS.ps1'
    if ($env:CUTETOOL_BACKGROUND -eq '1') { L 'Automatic report window suppressed; see the saved repair logs.' }
    elseif (Test-Path -LiteralPath $chk) {
        try {Start-Process -FilePath 'powershell.exe' -ArgumentList @('-NoProfile','-ExecutionPolicy','Bypass','-File',('"{0}"' -f $chk)) -WindowStyle Hidden} catch {L "Report could not open: $($_.Exception.Message)"}
    } else {Start-Process notepad.exe ('"{0}"' -f (Join-Path $PT.Root 'repair.log'))}
    if ($failed) {exit 1}
} finally {if ($held) {$mutex.ReleaseMutex()};$mutex.Dispose()}

