# Independent CuteOS maintenance and experiment helpers. No third-party source.
[CmdletBinding()]
param(
    [ValidateSet('Menu','Baseline','Snapshot','Compare','Stability','Drivers','DriverClean','SelfTest')]
    [string]$Action = 'Menu',
    [switch]$NoOpen
)
$ErrorActionPreference = 'Stop'
$Root = Join-Path $env:ProgramData 'PUPPYOS\Health'
$Specs = @(
    @{ Id='Quantum'; Path='HKLM:\SYSTEM\CurrentControlSet\Control\PriorityControl'; Name='Win32PrioritySeparation' }
    @{ Id='HAGS'; Path='HKLM:\SYSTEM\CurrentControlSet\Control\GraphicsDrivers'; Name='HwSchMode' }
    @{ Id='MPO'; Path='HKLM:\SOFTWARE\Microsoft\Windows\Dwm'; Name='OverlayTestMode' }
    @{ Id='NTFS'; Path='HKLM:\SYSTEM\CurrentControlSet\Control\FileSystem'; Name='NtfsMemoryUsage' }
    @{ Id='Capture'; Path='HKCU:\System\GameConfigStore'; Name='GameDVR_Enabled' }
    @{ Id='AppCapture'; Path='HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\GameDVR'; Name='AppCaptureEnabled' }
    @{ Id='FSO'; Path='HKCU:\System\GameConfigStore'; Name='GameDVR_FSEBehaviorMode' }
    @{ Id='DNS'; Path='HKLM:\SOFTWARE\Policies\Microsoft\Windows NT\DNSClient'; Name='MaxNegativeCacheTtl' }
)
function Stamp { (Get-Date).ToUniversalTime().ToString('yyyyMMdd-HHmmss-fff') + '-' + [guid]::NewGuid().ToString('N').Substring(0,8) }
function Ensure-Root { New-Item -ItemType Directory -Path $Root -Force | Out-Null }
function Save-Json($Path,$Object) {
    $tmp = "$Path.$([guid]::NewGuid().ToString('N')).tmp"
    try {
        $Object | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $tmp -Encoding UTF8
        Move-Item -LiteralPath $tmp -Destination $Path -Force
    } finally { if (Test-Path -LiteralPath $tmp) { Remove-Item -LiteralPath $tmp -Force } }
}
function Read-Reg($Spec) {
    if (-not (Test-Path -LiteralPath $Spec.Path -ErrorAction Stop)) { return [pscustomobject]@{ Present=$false; Kind=''; Value=$null } }
    $key = Get-Item -LiteralPath $Spec.Path -ErrorAction Stop
    try {
        if ($key.GetValueNames() -notcontains $Spec.Name) { return [pscustomobject]@{ Present=$false; Kind=''; Value=$null } }
        return [pscustomobject]@{ Present=$true; Kind=[string]$key.GetValueKind($Spec.Name); Value=$key.GetValue($Spec.Name) }
    } finally { $key.Close() }
}
function Read-Packet {
    $v = [string](Get-NetOffloadGlobalSetting -ErrorAction Stop).PacketCoalescingFilter
    if ($v -notin @('Enabled','Disabled')) { throw 'Packet coalescing state is unavailable on this build.' }
    return [pscustomobject]@{ Present=$true; Kind='NetOffload'; Value=$v }
}
function Read-Tune([string]$Id) {
    if ($Id -eq 'Packet') { return Read-Packet }
    $s = $Specs | Where-Object Id -eq $Id
    if (-not $s) { throw 'Unknown setting.' }
    Read-Reg $s
}
function Same-State($a,$b) { ($a.Present -eq $b.Present) -and ($a.Kind -eq $b.Kind) -and ([string]$a.Value -ceq [string]$b.Value) }
function Write-Tune([string]$Id,$State) {
    if ($Id -eq 'Packet') {
        if ($State.Kind -ne 'NetOffload' -or $State.Value -notin @('Enabled','Disabled')) { throw 'Invalid network state.' }
        Set-NetOffloadGlobalSetting -PacketCoalescingFilter $State.Value -ErrorAction Stop
        return
    }
    if ($Id -ne 'Quantum') { throw 'Only the scheduler and packet experiments are writable.' }
    $s = $Specs | Where-Object Id -eq $Id
    if ($State.Present) {
        if ($State.Kind -ne 'DWord' -or [long]$State.Value -lt -2147483648 -or [long]$State.Value -gt 2147483647) { throw 'Unexpected registry type or value.' }
        New-ItemProperty -LiteralPath $s.Path -Name $s.Name -PropertyType DWord -Value ([int]$State.Value) -Force -ErrorAction Stop | Out-Null
    } else {
        $current = Read-Reg $s
        if ($current.Present) { Remove-ItemProperty -LiteralPath $s.Path -Name $s.Name -ErrorAction Stop }
    }
}
function Require-Admin {
    $p = [Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())
    if (-not $p.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { throw 'Run CuteTool as administrator.' }
}
function Build-Number { [int](Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion').CurrentBuildNumber }
function Require-KnownBuild {
    Require-Admin
    $b = Build-Number
    if ($b -notin @(22631,26100,26200)) { throw "Windows build $b is not in this experiment's supported build list." }
}
function Change-Tune([string]$Id,$Next) {
    Require-KnownBuild
    Ensure-Root
    $old = Read-Tune $Id
    if ($Id -eq 'Quantum' -and $old.Present -and $old.Kind -ne 'DWord') { throw 'Unexpected scheduler value type; no change.' }
    if (Same-State $old $Next) { Write-Host 'Already set; nothing changed.'; return }
    $journal = Join-Path $Root ('experiment-' + (Stamp) + '.json')
    $record = [pscustomobject]@{ Format=1; Id=$Id; Build=(Build-Number); Before=$old; After=$Next; Status='pending' }
    Save-Json $journal $record
    try {
        Write-Tune $Id $Next
        if (-not (Same-State (Read-Tune $Id) $Next)) { throw 'Readback did not match.' }
        $record.Status='applied'; Save-Json $journal $record
        Write-Host "Verified. Journal: $journal. Restart before comparing identical workloads."
    } catch {
        try {
            $current = Read-Tune $Id
            if (Same-State $current $Next) { Write-Tune $Id $old }
            if (Same-State (Read-Tune $Id) $old) { $record.Status='rolledback'; Save-Json $journal $record }
        } catch { Write-Warning "Automatic rollback could not be verified; keep $journal." }
        throw
    }
}
function Restore-Tune {
    Require-KnownBuild
    $files = @(Get-ChildItem -LiteralPath $Root -Filter 'experiment-*.json' -File -ErrorAction SilentlyContinue | Sort-Object Name -Descending)
    foreach ($f in $files) {
        $j = Get-Content -LiteralPath $f.FullName -Raw | ConvertFrom-Json
        if ($j.Status -notin @('pending','applied')) { continue }
        if ($j.Format -ne 1 -or $j.Id -notin @('Quantum','Packet') -or $j.Build -ne (Build-Number)) { throw 'Latest experiment journal incompatible with this build.' }
        $cur = Read-Tune $j.Id
        if (-not (Same-State $cur $j.Before)) {
            if (-not (Same-State $cur $j.After)) { throw 'State changed outside CuteTool; refusing to overwrite it.' }
            Write-Tune $j.Id $j.Before
            if (-not (Same-State (Read-Tune $j.Id) $j.Before)) { throw 'Restore readback failed.' }
        }
        $j.Status='restored'; Save-Json $f.FullName $j
        Write-Host "Restored $($j.Id). Restart before benchmarking."
        return
    }
    Write-Host 'No outstanding experiment.'
}
function Snapshot-Data {
    $settings = [ordered]@{}
    foreach ($s in $Specs) { try { $settings[$s.Id] = Read-Reg $s } catch { $settings[$s.Id] = [pscustomobject]@{ Error='read failed' } } }
    try { $settings.Packet = Read-Packet } catch { $settings.Packet = [pscustomobject]@{ Error='unavailable' } }
    $services = @(Get-CimInstance Win32_Service | Sort-Object Name | Select-Object Name,StartMode)
    $tasks = @(Get-ScheduledTask | Where-Object TaskPath -like '\Microsoft\Windows\*' | Sort-Object TaskPath,TaskName | ForEach-Object { [pscustomobject]@{ Name=$_.TaskPath + $_.TaskName; Enabled=[bool]$_.Settings.Enabled } })
    $drivers = @(Get-CimInstance Win32_PnPSignedDriver | Select-Object DeviceClass,InfName,DriverVersion,DriverProviderName | Sort-Object DeviceClass,InfName,DriverVersion -Unique)
    $win = Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion'
    [pscustomobject]@{ Format=1; UTC=(Get-Date).ToUniversalTime().ToString('o'); Build="$($win.CurrentBuildNumber).$($win.UBR)"; Settings=$settings; Services=$services; Tasks=$tasks; Drivers=$drivers; Power=((& powercfg.exe /getactivescheme) -join ' ') }
}
function New-Snapshot([bool]$Baseline) {
    Ensure-Root
    $file = if ($Baseline) { Join-Path $Root 'install-baseline.json' } else { Join-Path $Root ('snapshot-' + (Stamp) + '.json') }
    if ($Baseline -and (Test-Path -LiteralPath $file)) { Write-Host 'Original install baseline retained.'; return }
    Save-Json $file (Snapshot-Data)
    Write-Host "Saved $file"
    if (-not $Baseline -and -not $NoOpen) { Start-Process notepad.exe -ArgumentList ('"' + $file + '"') }
}
function State-Text($Value) {
    if ($null -eq $Value) { return '<missing>' }
    if ($Value.PSObject.Properties['Error']) { return '<unavailable>' }
    if (-not $Value.Present) { return '<unset>' }
    [string]$Value.Value
}
function Save-Report([string]$Prefix,[string[]]$Lines) {
    Ensure-Root
    $p = Join-Path $Root ($Prefix + '-' + (Stamp) + '.txt')
    $Lines | Set-Content -LiteralPath $p -Encoding UTF8
    Write-Host "Report: $p"
    if (-not $NoOpen) { Start-Process notepad.exe -ArgumentList ('"' + $p + '"') }
    return $p
}
function Compare-Snapshot {
    $base = Join-Path $Root 'install-baseline.json'
    if (-not (Test-Path -LiteralPath $base)) {
        $old = Get-ChildItem -LiteralPath $Root -Filter 'snapshot-*.json' -File -ErrorAction SilentlyContinue | Sort-Object Name | Select-Object -First 1
        if (-not $old) { throw 'Take a snapshot first.' }; $base = $old.FullName
    }
    $a = Get-Content -LiteralPath $base -Raw | ConvertFrom-Json; $b = Snapshot-Data
    if ($a.Format -ne 1) { throw 'Unsupported snapshot format.' }
    $lines = @('CuteOS configuration comparison', "Baseline $($a.UTC) build $($a.Build)", "Current $($b.UTC) build $($b.Build)", 'Read-only; baseline is not necessarily stock Windows.', '')
    foreach ($p in $a.Settings.PSObject.Properties) {
        $old = State-Text $p.Value; $new = State-Text $b.Settings[$p.Name]
        if ($old -cne $new) { $lines += "$($p.Name): $old -> $new" }
    }
    foreach ($kind in @('Services','Tasks')) {
        $old=@{}; $now=@{}; $prop=if ($kind -eq 'Services') {'StartMode'} else {'Enabled'}
        foreach ($v in $a.$kind) { $old[$v.Name]=[string]$v.$prop }
        foreach ($v in $b.$kind) { $now[$v.Name]=[string]$v.$prop }
        $lines += ''; $lines += "$kind changes:"
        foreach ($k in @((@($old.Keys) + @($now.Keys)) | Sort-Object -Unique)) {
            if ($old[$k] -cne $now[$k]) { $lines += "$k : $($old[$k]) -> $($now[$k])" }
        }
    }
    $lines += ''; $lines += 'Driver package changes:'
    $oldDriver=@($a.Drivers | ForEach-Object { "$($_.DeviceClass) | $($_.InfName) | $($_.DriverVersion) | $($_.DriverProviderName)" } | Sort-Object -Unique)
    $newDriver=@($b.Drivers | ForEach-Object { "$($_.DeviceClass) | $($_.InfName) | $($_.DriverVersion) | $($_.DriverProviderName)" } | Sort-Object -Unique)
    foreach ($v in $oldDriver) { if ($newDriver -notcontains $v) { $lines += "- $v" } }
    foreach ($v in $newDriver) { if ($oldDriver -notcontains $v) { $lines += "+ $v" } }
    $lines += ''; $lines += "Power: $($a.Power) -> $($b.Power)" 
    [void](Save-Report 'comparison' $lines)
}
function Stability-Report {
    $win = Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion'
    $lines = @('CuteOS stability report (last 7 days)', "Windows build $($win.CurrentBuildNumber).$($win.UBR)", 'Private event messages, account names, machine names, paths and dumps are deliberately omitted.', '')
    foreach ($cpu in @(Get-CimInstance Win32_Processor)) { $lines += "CPU: $($cpu.Name), $($cpu.NumberOfCores) cores / $($cpu.NumberOfLogicalProcessors) logical" }
    foreach ($gpu in @(Get-CimInstance Win32_VideoController)) { $lines += "GPU: $($gpu.Name), driver $($gpu.DriverVersion)" }
    $lines += ''
    foreach ($log in @('System','Application')) {
        $lines += "${log}: recent critical/error events and WHEA warnings (up to 500 records)"
        try {
            $ev = @(Get-WinEvent -FilterHashtable @{LogName=$log; StartTime=(Get-Date).AddDays(-7); Level=1,2,3} -MaxEvents 500 -ErrorAction Stop | Where-Object { $_.Level -le 2 -or $_.ProviderName -eq 'Microsoft-Windows-WHEA-Logger' })
            foreach ($g in $ev | Group-Object ProviderName,Id | Sort-Object Count -Descending) { $lines += ('{0,4}  {1}' -f $g.Count,$g.Name) }
            $lines += 'Timeline (provider, ID, level, UTC):'
            foreach ($e in $ev) { $lines += "$($e.TimeCreated.ToUniversalTime().ToString('o'))  $($e.ProviderName)  $($e.Id)  $($e.Level)" }
        } catch {
            if ($_.FullyQualifiedErrorId -like 'NoMatchingEventsFound*') { $lines += 'No matching records.' }
            else { $lines += 'Event query failed; absence of evidence is not a clean bill of health.' }
        }
        $lines += ''
    }
    $report = Save-Report 'stability' $lines
    $zip = [IO.Path]::ChangeExtension($report,'.zip')
    Compress-Archive -LiteralPath $report -DestinationPath $zip -ErrorAction Stop
    Write-Host "Shareable summary (review first): $zip"
}
function Candidate-Drivers($packages,$bound) {
    $result = @()
    foreach ($p in $packages) {
        if ($p.Driver -notmatch '^oem\d+\.inf$' -or $p.BootCritical -ne $false -or $bound -contains $p.Driver) { continue }
        $inf = [IO.Path]::GetFileName($p.OriginalFileName)
        if (-not $inf -or -not $p.ProviderName -or -not $p.ClassName) { continue }
        try { $ver = [version]$p.Version } catch { continue }
        foreach ($q in $packages) {
            if ($q.Driver -eq $p.Driver -or [IO.Path]::GetFileName($q.OriginalFileName) -ne $inf -or $q.ProviderName -ne $p.ProviderName -or $q.ClassName -ne $p.ClassName) { continue }
            try { $newer = [version]$q.Version } catch { continue }
            if ($newer -gt $ver) { $result += $p; break }
        }
    }
    return $result
}
function Driver-Candidates {
    Require-Admin
    $pkgs = @(Get-WindowsDriver -Online | Where-Object Driver -match '^oem\d+\.inf$')
    $bound = @(Get-CimInstance Win32_PnPSignedDriver | Where-Object InfName | Select-Object -ExpandProperty InfName -Unique)
    if (-not $bound.Count) { throw 'No device binding information; candidates cannot be classified.' }
    [pscustomobject]@{ Count=$pkgs.Count; Candidates=@(Candidate-Drivers $pkgs $bound) }
}
function Driver-Audit {
    $scan = Driver-Candidates
    $c = $scan.Candidates
    $lines = @('Driver-store audit (read-only)', 'Candidates are older packages with matching provider/class/INF and no CIM-reported binding.', 'Disconnected devices may still need a package. Nothing is deleted automatically.', '', "Packages: $($scan.Count); candidates: $($c.Count)", '')
    foreach ($p in $c) { $lines += "$($p.Driver)  $([IO.Path]::GetFileName($p.OriginalFileName))  $($p.ProviderName)  $($p.ClassName)  $($p.Version)" }
    [void](Save-Report 'driver-audit' $lines)
}
function Ask-Health([string]$prompt) {
    if ($env:CUTETOOL_BACKGROUND -eq '1') {
        Add-Type -AssemblyName Microsoft.VisualBasic
        return [Microsoft.VisualBasic.Interaction]::InputBox($prompt,'CuteTool - advanced diagnostics','').Trim()
    }
    return (Read-Host $prompt)
}
function Driver-Clean {
    Require-KnownBuild
    Ensure-Root
    $scan = Driver-Candidates
    if (-not $scan.Candidates.Count) { Write-Host 'No candidates.'; return }
    $scan.Candidates | Select-Object Driver,ProviderName,ClassName,Version,OriginalFileName | Format-Table -AutoSize | Out-Host
    Write-Host 'Only remove an older package if you accept losing its immediate rollback option. Disconnected devices may still need it.'
    $candidateText = ($scan.Candidates | Select-Object Driver,ProviderName,Version | Format-Table -AutoSize | Out-String)
    $name = Ask-Health ("Older candidates (disconnected devices may still need them):`r`n" + $candidateText + "`r`nEnter one exact oem#.inf name, or cancel.")
    if (-not $name) { return }
    if ($name -notmatch '^oem\d+\.inf$' -or $scan.Candidates.Driver -notcontains $name) { throw 'Not a listed candidate.' }
    if ((Ask-Health "Export a backup, then remove $name without force or uninstall? Type YES") -cne 'YES') { return }
    $fresh = Driver-Candidates
    if ($fresh.Candidates.Driver -notcontains $name) { throw 'Candidate status changed; nothing removed.' }
    $backup = Join-Path $Root ('driver-backup-' + (Stamp))
    New-Item -ItemType Directory -Path $backup | Out-Null
    & pnputil.exe /export-driver $name $backup
    if ($LASTEXITCODE -ne 0 -or -not @(Get-ChildItem -LiteralPath $backup -Filter '*.inf' -Recurse -File).Count) { throw 'Driver export could not be verified. No removal.' }
    $fresh = Driver-Candidates
    if ($fresh.Candidates.Driver -notcontains $name) { throw 'Candidate status changed after export; nothing removed.' }
    & pnputil.exe /delete-driver $name
    if ($LASTEXITCODE -ne 0) { throw "Windows refused removal; backup remains at $backup." }
    if (@(Get-WindowsDriver -Online | Where-Object Driver -eq $name).Count) { throw "Package still present; no success claimed. Backup: $backup" }
    Write-Host "Removed $name. Backup: $backup"
    Write-Host 'To restore the store package, use an elevated pnputil /add-driver on the exported INF without /install.'
}
function Self-Test {
    function Assert($condition,[string]$message) { if (-not $condition) { throw $message } }
    $p = [pscustomobject]@{Driver='oem1.inf';OriginalFileName='C:\a\driver.inf';ProviderName='Vendor';ClassName='Display';Version='1.0';BootCritical=$false}
    $q = [pscustomobject]@{Driver='oem2.inf';OriginalFileName='C:\b\driver.inf';ProviderName='Vendor';ClassName='Display';Version='2.0';BootCritical=$false}
    Assert (@(Candidate-Drivers @($p,$q) @('oem2.inf')).Count -eq 1) 'Older unbound package must be identified.'
    Assert (@(Candidate-Drivers @($p,$q) @('oem1.inf')).Count -eq 0) 'Bound package must be excluded.'
    $p.BootCritical=$true
    Assert (@(Candidate-Drivers @($p,$q) @('oem2.inf')).Count -eq 0) 'Boot-critical package must be excluded.'
    $a=[pscustomobject]@{Present=$true;Kind='DWord';Value=38}; $b=[pscustomobject]@{Present=$true;Kind='DWord';Value=42}
    Assert (Same-State $a $a) 'Identical state must match.'
    Assert (-not (Same-State $a $b)) 'Different value must differ.'
    Assert ((State-Text ([pscustomobject]@{Present=$false;Kind='';Value=$null})) -eq '<unset>') 'Absent value must be distinct.'
    Write-Host 'Health helper self-test passed (no system changes).'
}
function Menu {
    Ensure-Root
    $mutex = [Threading.Mutex]::new($false,'Global\CuteOSHealthExperiments')
    $owned = $false
    try {
    try { $owned = $mutex.WaitOne(0) } catch [Threading.AbandonedMutexException] { $owned=$true }
    if (-not $owned) { throw 'Another experiment window is already open.' }
    do {
        Write-Host "`nCuteOS reversible experiments"
        Write-Host '1. Use 0x26 (38 decimal) variable scheduling quantum'
        Write-Host '2. Use 0x2A (42 decimal) fixed scheduling quantum'
        Write-Host '3. Disable global packet coalescing (network experiment)'
        Write-Host '4. Enable global packet coalescing (network experiment)'
        Write-Host '5. Restore the last experiment'
        Write-Host '0. Exit'
        $pick=Ask-Health "Choose: 1=0x26 quantum; 2=0x2A quantum; 3=Disable packet coalescing; 4=Enable packet coalescing; 5=Undo last experiment; 0=Exit"
        if (!$pick) { break }
        if ($pick -in @('1','2','3','4','5')) {
            if ((Ask-Health 'Close games and confirm change (type YES)') -cne 'YES') { continue }
            try {
                switch ($pick) {
                    '1' { Change-Tune Quantum ([pscustomobject]@{Present=$true;Kind='DWord';Value=38}) }
                    '2' { Change-Tune Quantum ([pscustomobject]@{Present=$true;Kind='DWord';Value=42}) }
                    '3' { Change-Tune Packet ([pscustomobject]@{Present=$true;Kind='NetOffload';Value='Disabled'}) }
                    '4' { Change-Tune Packet ([pscustomobject]@{Present=$true;Kind='NetOffload';Value='Enabled'}) }
                    '5' { Restore-Tune }
                }
            } catch { Write-Warning $_.Exception.Message }
        }
    } while ($pick -ne '0')
    } finally { if ($owned) { $mutex.ReleaseMutex() }; $mutex.Dispose() }
}
try {
    switch ($Action) {
        'SelfTest' { Self-Test }
        'Baseline' { New-Snapshot $true }
        'Snapshot' { New-Snapshot $false }
        'Compare' { Compare-Snapshot }
        'Stability' { Stability-Report }
        'Drivers' { Driver-Audit }
        'DriverClean' { Driver-Clean; if (-not $NoOpen -and $env:CUTETOOL_BACKGROUND -ne '1') { [void](Read-Host 'Press Enter to close') } }
        'Menu' { Menu }
    }
} catch { $failure=$_.Exception.Message; try { Ensure-Root; Add-Content -LiteralPath (Join-Path $Root 'errors.log') -Value ("{0} {1}: {2}" -f (Get-Date -Format o),$Action,$failure) -Encoding UTF8 } catch {}; Write-Error $failure -ErrorAction Continue; if ($Action -in @('Menu','DriverClean') -and -not $NoOpen -and $env:CUTETOOL_BACKGROUND -ne '1') { [void](Read-Host 'Press Enter to close') }; exit 1 }
