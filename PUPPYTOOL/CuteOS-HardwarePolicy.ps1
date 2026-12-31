# Hardware-aware storage and portable compatibility; only proven device classification.
$ErrorActionPreference='Stop'
$root=Join-Path $env:ProgramData 'PUPPYOS'
New-Item -ItemType Directory -Path $root -Force | Out-Null
function Log($msg) { Write-Host $msg; Add-Content -LiteralPath (Join-Path $root 'hardware-policy.log') -Value ("{0:s} {1}" -f (Get-Date),$msg) }
try {
    $partition=Get-Partition -DriveLetter ($env:SystemDrive.TrimEnd(':')) -ErrorAction Stop
    $disk=Get-Disk -Number $partition.DiskNumber -ErrorAction Stop
    $physical=@(Get-PhysicalDisk -ErrorAction SilentlyContinue | Where-Object { $_.UniqueId -and $disk.UniqueId -and $_.UniqueId.Trim() -eq $disk.UniqueId.Trim() })
    $media=if ($physical.Count -eq 1) {"$($physical[0].MediaType)"} else {'Unknown'}
    Log "Windows disk $($disk.Number): bus=$($disk.BusType), media=$media"
    if ($media -eq 'HDD') {
        $prefetch='HKLM:\SYSTEM\CurrentControlSet\Control\Session Manager\Memory Management\PrefetchParameters'
        $ready='HKLM:\SYSTEM\CurrentControlSet\Control\WMI\Autologger\ReadyBoot'
        $snapshot=Join-Path $root 'hdd-policy-before.json'
        if (!(Test-Path $snapshot)) {
            $before=@{SysMain=(Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Services\SysMain' -Name Start).Start; Prefetch=(Get-ItemProperty $prefetch -ErrorAction SilentlyContinue); ReadyBoot=(Get-ItemProperty $ready -ErrorAction SilentlyContinue)}
            $before | ConvertTo-Json -Depth 3 | Set-Content -LiteralPath $snapshot -Encoding UTF8
        }
        Set-Service SysMain -StartupType Automatic
        if (!(Test-Path -LiteralPath $prefetch)) { New-Item -Path $prefetch -Force | Out-Null }
        foreach ($name in 'EnablePrefetcher','EnableSuperfetch') { New-ItemProperty -Path $prefetch -Name $name -PropertyType DWord -Value 3 -Force | Out-Null }
        if (Test-Path $ready) { New-ItemProperty -Path $ready -Name Start -PropertyType DWord -Value 1 -Force | Out-Null }
        foreach ($name in 'ResPriStaticDbSync','WsSwapAssessmentTask') { if (Get-ScheduledTask -TaskPath '\Microsoft\Windows\SysMain\' -TaskName $name -ErrorAction SilentlyContinue) { Enable-ScheduledTask -TaskPath '\Microsoft\Windows\SysMain\' -TaskName $name | Out-Null } }
        Log 'HDD boot support restored (SysMain and prefetch); no write-cache override'
    } else { Log 'No confirmed HDD; preserve storage defaults and flush guarantees' }
} catch { Log "Storage detection skipped or incomplete: $_" }
