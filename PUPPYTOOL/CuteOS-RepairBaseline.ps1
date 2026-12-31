# Typed, journaled replay of the reviewed playbook manifest. No arbitrary commands.
[CmdletBinding()]
param([ValidateSet('Apply','Plan','Undo','SelfTest')][string]$Action='Apply',[switch]$PerformanceMigration,[switch]$PermissionMigration)
if ($PerformanceMigration -and $PermissionMigration) { throw "Select one migration." }
$ErrorActionPreference='Stop'
$root=Join-Path $env:ProgramData 'PUPPYOS'
$catalog=Get-Content -LiteralPath (Join-Path $PSScriptRoot 'CuteOS-RepairBaseline.json') -Raw | ConvertFrom-Json
if ($catalog.schema -ne 1 -or !$catalog.entries.Count) { throw 'Invalid repair catalog.' }
function Desired($row) {
    if ($row.operation -eq 'delete') { return [pscustomobject]@{Kind='none';Data=$null} }
    switch ($row.type) {
        REG_DWORD {
            $number=if ($row.data -match '^0x') {[Convert]::ToUInt32($row.data.Substring(2),16)} else {[uint32]$row.data}
            return [pscustomobject]@{Kind='DWord';Data=[BitConverter]::ToInt32([BitConverter]::GetBytes($number),0)}
        }
        REG_SZ { return [pscustomobject]@{Kind='String';Data=[string]$row.data} }
        REG_EXPAND_SZ { return [pscustomobject]@{Kind='ExpandString';Data=[string]$row.data} }
        REG_BINARY {
            $bytes=[byte[]]@(for($i=0;$i -lt $row.data.Length;$i+=2){[Convert]::ToByte($row.data.Substring($i,2),16)})
            return [pscustomobject]@{Kind='Binary';Data=[Convert]::ToBase64String($bytes)}
        }
        default { throw "Unsupported registry type $($row.type)" }
    }
}
function Same($a,$b) { return ($a.Kind -ceq $b.Kind -and (ConvertTo-Json -InputObject $a.Data -Compress) -ceq (ConvertTo-Json -InputObject $b.Data -Compress)) }
function Open-Base([string]$path) {
    if ($path -match '^HKLM\\') { $hive=[Microsoft.Win32.RegistryHive]::LocalMachine }
    elseif ($path -match '^HKCU\\') { $hive=[Microsoft.Win32.RegistryHive]::CurrentUser }
    else { throw "Refusing registry hive: $path" }
    return [Microsoft.Win32.RegistryKey]::OpenBaseKey($hive,[Microsoft.Win32.RegistryView]::Registry64)
}
function Read-Reg($path,$name) {
    $b=Open-Base $path
    try {
        $k=$b.OpenSubKey($path.Substring(5))
        if (!$k) { return [pscustomobject]@{Kind='none';Data=$null} }
        try {
            if ($k.GetValueNames() -notcontains $name) { return [pscustomobject]@{Kind='none';Data=$null} }
            $kind=$k.GetValueKind($name).ToString()
            $data=$k.GetValue($name,$null,[Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames)
            if ($kind -eq 'Binary') { $data=[Convert]::ToBase64String([byte[]]$data) }
            if ($kind -notin @('DWord','QWord','String','ExpandString','MultiString','Binary')) { throw "Unsupported original value type: $kind" }
            return [pscustomobject]@{Kind=$kind;Data=$data}
        } finally { $k.Dispose() }
    } finally { $b.Dispose() }
}
function Write-Reg($path,$name,$state) {
    $b=Open-Base $path
    try {
        if ($state.Kind -eq 'none') {
            $k=$b.OpenSubKey($path.Substring(5),$true)
            if ($k) { try {$k.DeleteValue($name,$false)} finally {$k.Dispose()} }
            return
        }
        $k=$b.CreateSubKey($path.Substring(5))
        try {
            $data=switch ($state.Kind) {
                Binary { ,([Convert]::FromBase64String([string]$state.Data)) }
                DWord { [int]$state.Data }
                QWord { [long]$state.Data }
                MultiString { ,([string[]]$state.Data) }
                default { [string]$state.Data }
            }
            $k.SetValue($name,$data,[Microsoft.Win32.RegistryValueKind]$state.Kind)
        } finally {$k.Dispose()}
    } finally {$b.Dispose()}
}
function Test-Build($row,[int]$build) {
    if (!$row.builds) {return $true}
    foreach ($rule in $row.builds) {
        if ($rule -match '^>=(\d+)$') {if ($build -ge [int]$Matches[1]) {return $true}}
        elseif ($rule -match '^\d+$') {if ($build -eq [int]$rule) {return $true}}
    }
    return $false
}
function Read-State($row) {
    switch ($row.kind) {
        registry { Read-Reg $row.path $row.name }
        service { Read-Reg ("HKLM\SYSTEM\CurrentControlSet\Services\"+$row.name) 'Start' }
        task {
            $i=$row.path.LastIndexOf('\')
            $t=Get-ScheduledTask -TaskPath $row.path.Substring(0,$i+1) -TaskName $row.path.Substring($i+1) -ErrorAction SilentlyContinue
            if (!$t) {return [pscustomobject]@{Kind='none';Data=$null}}
            return [pscustomobject]@{Kind='Task';Data=($t.State -ne 'Disabled')}
        }
        default {throw "Unknown action: $($row.kind)"}
    }
}
function Write-State($row,$state) {
    switch ($row.kind) {
        registry { Write-Reg $row.path $row.name $state }
        service {
            $mode=switch ([int]$state.Data) {2{'Automatic'} 3{'Manual'} 4{'Disabled'} default{throw 'Unsupported service start mode'}}
            Set-Service -Name $row.name -StartupType $mode -ErrorAction Stop
        }
        task {
            $i=$row.path.LastIndexOf('\'); $args2=@{TaskPath=$row.path.Substring(0,$i+1);TaskName=$row.path.Substring($i+1);ErrorAction='Stop'}
            if ($state.Data) {Enable-ScheduledTask @args2 | Out-Null} else {Disable-ScheduledTask @args2 | Out-Null}
        }
    }
}
function Restore-Entry($entry) {
    $now=Read-State $entry.Row
    if (!(Same $now $entry.After)) {return $false}
    Write-State $entry.Row $entry.Before
    return (Same (Read-State $entry.Row) $entry.Before)
}
if ($Action -eq 'SelfTest') {
    # Real isolated HKCU fixture plus DWORD signed conversion, binary and build gates.
    $path='HKCU\Software\CuteOS\RepairFixture-'+[guid]::NewGuid().ToString('N')
    try {
        $row=[pscustomobject]@{kind='registry';path=$path;name='test';type='REG_DWORD';data='4294967295';operation='set'}
        $before=Read-State $row; $after=Desired $row
        if ($after.Data -ne -1) {throw 'Unsigned DWORD conversion failed'}
        Write-State $row $after
        if (!(Same (Read-State $row) $after)) {throw 'Typed registry write failed'}
        $entry=[pscustomobject]@{Row=$row;Before=$before;After=$after}
        if (!(Restore-Entry $entry)) {throw 'Undo failed'}
        $row.type='REG_BINARY';$row.data='00ff80';$after=Desired $row
        Write-State $row $after
        if (!(Same (Read-State $row) $after)) {throw 'Binary write failed'}
        $entry.After=$after
        Write-Reg $path 'test' ([pscustomobject]@{Kind='String';Data='external'})
        if (Restore-Entry $entry) {throw 'Undo overwrote external changes'}
        if ((Test-Build ([pscustomobject]@{builds=@('>=26100')}) 22631) -or !(Test-Build ([pscustomobject]@{builds=@('>=26100')}) 26100)) {throw 'Build gate failed'}
        Write-Host 'Repair baseline fixture passed'
    } finally {Remove-Item -LiteralPath ($path -replace '^HKCU\\','HKCU:\') -Recurse -Force -ErrorAction SilentlyContinue}
    return
}
foreach ($row in $catalog.entries) {
    if ($row.kind -eq 'registry') { $null=Desired $row; if ($row.path -notmatch '^HK(LM|CU)\\') {throw 'Unsupported hive in catalog'} }
    elseif ($row.kind -notin @('task','service')) {throw 'Unknown catalog action'}
}
if ($Action -eq 'Plan') {
    [pscustomobject]@{Registry=@($catalog.entries|Where-Object kind -eq 'registry').Count;Services=@($catalog.entries|Where-Object kind -eq 'service').Count;Tasks=@($catalog.entries|Where-Object kind -eq 'task').Count;Excluded=$catalog.excluded;DestructiveSetup=$false} | ConvertTo-Json -Depth 4
    return
}
$principal=[Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())
if (!$principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {throw 'Repair requires elevated CuteTool.'}
New-Item -ItemType Directory -Path $root -Force | Out-Null
$mutex=[Threading.Mutex]::new($false,'Global\CuteOSRepairBaseline')
$held=$false
$journal=Join-Path $root $(if ($PermissionMigration) {'permission-migration-'+[Security.Principal.WindowsIdentity]::GetCurrent().User.Value+'-last.jsonl'} elseif ($PerformanceMigration) {'performance-migration-last.jsonl'} else {'repair-baseline-last.jsonl'})
$log=Join-Path $root 'repair-baseline.log'
function L($m) {Write-Host $m; Add-Content -LiteralPath $log -Value ("$(Get-Date -Format s) $m") -Encoding UTF8}
try {
    try {$held=$mutex.WaitOne(0)} catch [Threading.AbandonedMutexException] {$held=$true}
    if (!$held) {throw 'Another baseline repair is already running.'}
    if ($Action -eq 'Undo') {
        if (!(Test-Path -LiteralPath $journal)) {throw 'No repair journal found.'}
        $entries=@(Get-Content -LiteralPath $journal | Where-Object {$_} | ForEach-Object {$_ | ConvertFrom-Json})
        $errors=0
        for ($i=$entries.Count-1;$i -ge 0;$i--) {
            try {if (Restore-Entry $entries[$i]) {L "Restored $($entries[$i].Row.path) $($entries[$i].Row.name)"} else {L "Skipped changed value $($entries[$i].Row.path) $($entries[$i].Row.name)"}}
            catch {$errors++;L "Undo failed: $($_.Exception.Message)"}
        }
        if ($errors) {throw "$errors undo operations failed; journal retained."}
        return
    }
    $build=[int](Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion' -Name CurrentBuildNumber).CurrentBuildNumber
    if ($build -lt 22000) {throw 'This baseline is for Windows 11 only.'}
    $hist=@{}
    $history=Join-Path $root 'tweak-history.tsv'
    if (Test-Path -LiteralPath $history) {
        foreach ($line in (Get-Content -LiteralPath $history -Encoding UTF8)) {
            $f=$line -split "`t"
            if ($f.Count -ge 12) {$hist[($f[5]+'\'+$f[6]+'|'+$f[7])] = $true}
        }
    }
    # Keep prior journal before a new repair; every change written before mutation.
    if (Test-Path -LiteralPath $journal) {Move-Item -LiteralPath $journal -Destination (Join-Path $root ('repair-baseline-'+[guid]::NewGuid().ToString('N')+'.jsonl'))}
    New-Item -ItemType File -Path $journal -Force | Out-Null
    $changed=0;$same=0;$skipped=0;$failed=0
    $nvidia=[bool](Get-CimInstance Win32_VideoController -ErrorAction SilentlyContinue | Where-Object Name -Match 'NVIDIA')
    foreach ($row in $catalog.entries) {
        if ($PermissionMigration -and !$row.permissionPolicy) { continue }
        if ($PerformanceMigration -and ($row.kind -ne 'registry' -or $row.name -notin @('SystemResponsiveness','IdleDetectionCycles','GameDVR_DSEBehavior','GameDVR_FSEBehavior','GameDVR_FSEBehaviorMode','GameDVR_HonorUserFSEBehaviorMode'))) { continue }
        try {
            if ($row.kind -eq 'registry') {
                if (!(Test-Build $row $build) -or $hist.ContainsKey(($row.path+'|'+$row.name))) {$skipped++;L "Preserved user choice/build gate: $($row.path) $($row.name)";continue}
                if ($row.path -match 'NVIDIA Corporation|nvlddmkm|GraphicsDrivers' -and !$nvidia) {$skipped++;continue}
                # Never manufacture a driver or service key on unsupported hardware.
                if ($row.path -match '\\Services\\' -and !(Test-Path -LiteralPath ($row.path -replace '^HKLM\\','HKLM:\'))) {$skipped++;continue}
                $want=Desired $row
            } elseif ($row.kind -eq 'service') {
                if (!(Get-Service -Name $row.name -ErrorAction SilentlyContinue)) {$skipped++;continue}
                $want=[pscustomobject]@{Kind='DWord';Data=[int]$row.data}
            } else {$want=[pscustomobject]@{Kind='Task';Data=$false}}
            $old=Read-State $row
            # Existing explicit camera/microphone denials must not be silently loosened.
            if ($row.permissionPolicy -and $want.Data -ceq 'Allow' -and $old.Data -ceq 'Deny') {$skipped++;L "Preserved explicit privacy denial: $($row.path)";continue}
            if ($row.kind -ne 'registry' -and ($old.Kind -eq 'none' -or ($row.kind -eq 'service' -and $old.Data -notin @(2,3,4)))) {$skipped++;continue}
            if (Same $old $want) {$same++;continue}
            $entry=[pscustomobject]@{Row=$row;Before=$old;After=$want}
            Add-Content -LiteralPath $journal -Value (ConvertTo-Json -InputObject $entry -Depth 8 -Compress) -Encoding UTF8
            Write-State $row $want
            if (!(Same (Read-State $row) $want)) {throw 'Readback did not match'}
            $changed++;L "Restored $($row.kind) $($row.path) $($row.name)"
        } catch {$failed++;L "Failed $($row.kind) $($row.path) $($row.name): $($_.Exception.Message)"}
    }
    L "Baseline: $changed restored, $same already correct, $skipped skipped, $failed failed. Journal: $journal"
    if ($failed) {throw "$failed baseline operations failed; see repair-baseline.log."}
} finally {if ($held) {$mutex.ReleaseMutex()};$mutex.Dispose()}
