<#
    CuteOS system check
    Read-only. Shows in plain words which CuteOS components are active. Changes nothing.
    Started by "Check PUPPYOS.bat" on the desktop. Also saved to C:\ProgramData\PUPPYOS\check.txt
#>
$ErrorActionPreference = 'SilentlyContinue'
trap { Write-Host ('check error: ' + $_); continue }
$out = New-Object System.Collections.Generic.List[string]
function Row([string]$what, [bool]$ok, [string]$detail) {
    $tag = if ($ok) { '[ OK ]' } else { '[ -- ]' }
    $out.Add(('{0} {1,-30} {2}' -f $tag, $what, $detail))
}
function Reg($path, $name) { (Get-ItemProperty -Path $path -Name $name -ErrorAction SilentlyContinue).$name }
$PD = Join-Path $env:ProgramData 'PUPPYOS'

# Administrator access: report the actual caller token, not just group membership.
$uacPath = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System'
$uac = Reg $uacPath 'EnableLUA'
$consent = Reg $uacPath 'ConsentPromptBehaviorAdmin'
$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
$elevated = ([Security.Principal.WindowsPrincipal]$identity).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
Row 'Administrator token' $elevated $(if ($elevated) { 'full administrator token' } else { 'not elevated; run this check as administrator' })
Row 'UAC policy' ($null -ne $uac -and $uac -eq 0) ("EnableLUA={0}; ConsentPromptBehaviorAdmin={1}; reboot needed after policy changes" -f $uac, $consent)
$ptTask = Get-ScheduledTask -TaskName 'PUPPYTOOL' -ErrorAction SilentlyContinue
if ($ptTask) {
    $groupId = [string]$ptTask.Principal.GroupId
    $groupSid = $groupId
    if ($groupId -and $groupId -notmatch '^S-1-') {
        try { $groupSid = ([Security.Principal.NTAccount]$groupId).Translate([Security.Principal.SecurityIdentifier]).Value } catch {}
    }
    Row 'CuteTool logon elevation' ($groupSid -eq 'S-1-5-32-544' -and [string]$ptTask.Principal.RunLevel -eq 'Highest') ("group={0}; level={1}" -f $groupId, $ptTask.Principal.RunLevel)
} else { Row 'CuteTool logon elevation' $false 'logon task not found' }

# wallpaper
$wp = Reg 'HKCU:\Control Panel\Desktop' 'Wallpaper'
Row 'Wallpaper' ($wp -like '*CuteOS*') "$wp"

# manual folder
$man = Join-Path $env:PUBLIC 'Desktop\CuteOS Manual'
# CuteOS look (CuteTool palette) + CuteShell
$curs = Reg 'HKCU:\Control Panel\Cursors' '(default)'
Row 'Cursors: CuteOS (minimal)' ($curs -eq 'CuteOS') $(if ($curs) { $curs } else { 'Windows default - CuteTool > Tools > Cute look' })
$acc = Reg 'HKCU:\Software\Microsoft\Windows\DWM' 'AccentColor'
Row 'Accent: CuteTool #BEA9C7' ($null -ne $acc -and ((([int64]$acc) + 4294967296) % 4294967296) -eq 4291275198) $(if ($null -ne $acc) { '0x{0:X8}' -f ((([int64]$acc) + 4294967296) % 4294967296) } else { 'not set' })
$tr = Reg 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize' 'EnableTransparency'
Row 'Transparency effects' ($tr -eq 1) $(if ($tr -eq 1) { 'on' } else { 'off - CuteTool > Tools > Cute look' })
$th = Get-Service Themes -ErrorAction SilentlyContinue
Row 'Themes service' ([bool]$th -and $th.Status -eq 'Running') $(if ($th) { '{0} / {1}' -f $th.Status, $th.StartType } else { 'not found' })
$cs = Get-Process cuteshell -ErrorAction SilentlyContinue
$tapPid = Get-Content (Join-Path $env:LOCALAPPDATA 'CuteOS\cuteshell-tap.pid') -ErrorAction SilentlyContinue
$exp = (Get-Process explorer -ErrorAction SilentlyContinue | Select-Object -First 1).Id
Row 'CuteShell (Start menu + taskbar look)' ([bool]$cs) $(if ($cs) { 'running; taskbar module ' + $(if ($tapPid -and [int]$tapPid -eq $exp) { 'loaded' } else { 'not loaded (Look = Windows, or Explorer just restarted)' }) } else { 'not running - starts with CuteTool' })
Row 'Manual folder on desktop' (Test-Path (Join-Path $man 'CRU')) $man

# NIC driver
$nic = Get-PnpDevice -Class Net | Where-Object { $_.InstanceId -like 'PCI\VEN_10EC&DEV_8125*' } | Select-Object -First 1
if ($nic) {
    $v = (Get-PnpDeviceProperty -InstanceId $nic.InstanceId -KeyName 'DEVPKEY_Device_DriverVersion').Data
    $ok = $false; try { $ok = ([version]$v) -eq ([version]'1125.31.50.603') } catch { }
    Row 'NIC driver (yours = 1125.31.50.603)' $ok ("{0} | status {1}" -f $v, $nic.Status)
} else { Row 'NIC driver' $false 'Realtek 2.5GbE not found' }

# network tweaks
$nl = Join-Path $PD 'network.log'
$applied = (Test-Path $nl) -and (Select-String -Path $nl -Pattern 'network settings applied' -Quiet)
$pending = [bool](Reg 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\RunOnce' 'CuteOS Network')
Row 'Network settings (CuteOS-Network.ps1)' $applied $(if ($applied) { 'applied' } elseif ($pending) { 'waiting - runs at next sign-in' } else { 'not applied' })

# IMOD (xHCIImodDisable.exe, its own log per user)
$tl = Join-Path $env:LOCALAPPDATA 'xHCI IMOD\Log.txt'
$last = if (Test-Path $tl) { @(Select-String -Path $tl -Pattern 'run complete' | Select-Object -Last 1) } else { @() }
$imodOk = $last.Count -and ($last[0].Line -match 'run complete: (\d+) of (\d+)') -and ($Matches[1] -eq $Matches[2]) -and ([int]$Matches[2] -gt 0)
Row 'USB IMOD disabled' $imodOk $(if ($last.Count) { ($last[0].Line -replace '^.*run complete: ', '') } else { 'no run logged yet - see ' + $tl })
$bl = Reg 'HKLM:\SYSTEM\CurrentControlSet\Control\CI\Config' 'VulnerableDriverBlocklistEnable'
Row 'Vulnerable driver blocklist' $true $(if ($bl -eq 0) { 'OFF' } else { 'ON (blocks WinRing0/InpOut -> IMOD cannot run)' })
$vgk = Get-Service vgk
Row 'Vanguard (Valorant) installed' $true $(if ($vgk) { 'yes - may also block the IMOD drivers' } else { 'no' })

# Fortnite tournament requirements (Epic: Secure Boot, TPM and IOMMU must be on) - read-only
$sb = $null; try { $sb = Confirm-SecureBootUEFI -ErrorAction Stop } catch { }
Row 'Secure Boot (tournaments)' ($sb -eq $true) $(if ($sb -eq $true) { 'on' } elseif ($sb -eq $false) { 'OFF - turn it on in the BIOS before a tournament' } else { 'could not be read (legacy BIOS or no access)' })
$tpmInfo = $null; try { $tpmInfo = Get-Tpm -ErrorAction Stop } catch { }
Row 'TPM (tournaments)' ([bool]($tpmInfo -and $tpmInfo.TpmPresent)) $(if ($tpmInfo -and $tpmInfo.TpmPresent) { 'present' } elseif ($tpmInfo) { 'not present - enable it (fTPM / PTT) in the BIOS' } else { 'could not be read' })
Row 'IOMMU / VT-d (tournaments)' $true 'not checked here - Epic wants it on: BIOS > VT-d. If Fortnite says "IOMMU is required to play", that is the setting'

# misc
# MMCSS: ThreadBoost asks DWM to participate with DwmEnableMMCSS; games must register their own time-sensitive worker threads.
$mmcssService = Get-Service -Name 'MMCSS' -ErrorAction SilentlyContinue
$mmcssStart = Reg 'HKLM:\SYSTEM\CurrentControlSet\Services\MMCSS' 'Start'
Row 'MMCSS service' ([bool]$mmcssService -and $mmcssService.Status -eq 'Running' -and $mmcssStart -ne 4) $(if ($mmcssService) { "{0}; Start={1}" -f $mmcssService.Status, $mmcssStart } else { 'service not found' })
$mmcssResponsiveness = Reg 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile' 'SystemResponsiveness'
$mmcssValid = $null -ne $mmcssResponsiveness -and [int]$mmcssResponsiveness -ge 10 -and [int]$mmcssResponsiveness -lt 100
Row 'MMCSS low-priority reserve' $mmcssValid $(if ($null -ne $mmcssResponsiveness) { ('{0}% reserved for low-priority work (100 disables MMCSS)' -f $mmcssResponsiveness) } else { 'Windows default / value not set' })
$mmcssTasks = 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile\Tasks'
$gamesCategory = (Get-ItemProperty -Path (Join-Path $mmcssTasks 'Games') -Name 'Scheduling Category' -ErrorAction SilentlyContinue).'Scheduling Category'
$wmCategory = (Get-ItemProperty -Path (Join-Path $mmcssTasks 'Window Manager') -Name 'Scheduling Category' -ErrorAction SilentlyContinue).'Scheduling Category'
Row 'MMCSS task profiles' ($null -ne $gamesCategory -and $null -ne $wmCategory) ("Games={0}; Window Manager={1}" -f $gamesCategory, $wmCategory)
$dwmm = @(Select-String -Path (Join-Path $PD 'puppytool.log') -Pattern 'DWM MMCSS scheduling|DwmEnableMMCSS' -ErrorAction SilentlyContinue | Select-Object -Last 1)
Row 'DWM MMCSS (last ThreadBoost event)' $true $(if ($dwmm.Count) { ($dwmm[0].Line -replace '^\S+\s+\S+\s+', '') } else { 'not logged yet - activate ThreadBoost during a game' })

Row 'Auto sign-in' ((Reg 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon' 'AutoAdminLogon') -eq '1') 'set up at the first sign-in after the install'
Row 'UAC off (EnableLUA=0)' ((Reg 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System' 'EnableLUA') -eq 0) ''
Row 'NUL device present' ((Reg 'HKLM:\SYSTEM\CurrentControlSet\Services\Null' 'Start') -ne 4) 'must be OK, apps break otherwise'
$cru = @(Get-PnpDevice -Class Monitor -PresentOnly -ErrorAction SilentlyContinue | Where-Object { $_.InstanceId -like 'DISPLAY\VSCF638\*' })
$cruOk = $false; foreach ($m in $cru) { if (Get-ItemProperty -Path ("HKLM:\SYSTEM\CurrentControlSet\Enum\" + $m.InstanceId + '\Device Parameters\EDID_OVERRIDE') -Name '0' -ErrorAction SilentlyContinue) { $cruOk = $true } }
Row 'CRU fastscan profile (XG270)' $cruOk $(if (-not $cru.Count) { 'XG270 not connected' } elseif ($cruOk) { 'EDID override active' } else { 'not applied - CuteTool > Tools > CRU' })
$pt = Get-Process -Name 'PUPPYTOOL' -ErrorAction SilentlyContinue
Row 'Taskbar bars (CuteTool Tray customization)' ([bool]$pt) $(if ($pt) { 'media bar / sensors / batteries run inside CuteTool' } else { 'CuteTool is not running' })
Row 'PawnIO (CPU temperature)' ((Test-Path (Join-Path $env:ProgramFiles 'PawnIO\PawnIOLib.dll'))) 'CuteTool > Tray customization > Sensors > Install PawnIO'
Row 'Checklist tweaks applied' (Test-Path (Join-Path $PD 'checklist.log')) 'see checklist.log'
Row 'Memory compression off' (-not (Get-Process -Name 'Memory Compression' -ErrorAction SilentlyContinue)) 'off because CuteOS disables SysMain'
Row 'Everything search' (Test-Path (Join-Path $env:ProgramFiles 'Everything\Everything.exe')) ''
Row 'Raw Accel' (Test-Path (Join-Path $env:ProgramFiles 'RawAccel\writer.exe')) ''
$ral = Join-Path $PD 'rawaccel-apply.log'
$raLast = if (Test-Path $ral) { (Get-Content $ral -Tail 1) } else { '' }
Row 'Raw Accel applies at logon' ([bool](Get-ScheduledTask -TaskName 'CuteOS Raw Accel') -and $raLast -match 'writer exit 0') $(if ($raLast) { ($raLast -replace '^\S+\s+\S+\s+', '') } elseif ((Get-Service rawaccel).Status -eq 'Running') { 'driver running, not applied yet - sign out/in' } else { 'driver NOT running - reboot once' })
if (Test-Path (Join-Path $env:ProgramFiles 'EqualizerAPO\Configurator.exe')) {
    $eqs = Join-Path $PD 'music-eq-status.txt'
    $eqLine = if (Test-Path $eqs) { (Get-Content $eqs -TotalCount 1) } else { '' }
    Row 'Music EQ (Equalizer APO) after boot' ([bool](Get-ScheduledTask -TaskName 'CuteOS Music EQ' -ErrorAction SilentlyContinue) -and $eqLine -like 'OK*') $(if ($eqLine) { $eqLine } else { 'boot task not run yet - update CuteTool, then reboot' })
}
$abt = Get-ScheduledTask -TaskName 'CuteOS Afterburner'
Row 'Afterburner at logon (profile 1)' ([bool]$abt) $(if (Test-Path (Join-Path ${env:ProgramFiles(x86)} 'MSI Afterburner\MSIAfterburner.exe')) { 'installed' } else { 'not installed' })
$ps = (Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Control\PriorityControl').Win32PrioritySeparation
Row 'Win32PrioritySeparation' $true ('0x{0:X}' -f $ps)
Row 'Spotify (SpotX)' (Test-Path (Join-Path $env:APPDATA 'Spotify\Spotify.exe')) ''
Row '.NET Framework 3.5' ("$((Get-WindowsOptionalFeature -Online -FeatureName NetFx3 -ErrorAction SilentlyContinue).State)" -eq 'Enabled') ''
$nv = @(Get-ChildItem 'HKLM:\SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}' -ErrorAction SilentlyContinue | ForEach-Object { Get-ItemProperty $_.PSPath -ErrorAction SilentlyContinue } | Where-Object { $_.ProviderName -match 'NVIDIA' })
Row 'NVIDIA dynamic P-states off' (@($nv | Where-Object { $_.DisableDynamicPstate -eq 1 }).Count -gt 0) $(if ($nv.Count) { '' } else { 'no NVIDIA driver installed yet' })
Row 'Device Cleanup' (Test-Path (Join-Path $env:ProgramFiles 'DeviceCleanup')) ''
$ptp = @(Get-Process PUPPYTOOL -ErrorAction SilentlyContinue) + @(Get-CimInstance Win32_Process -Filter "Name='powershell.exe'" | Where-Object { $_.CommandLine -match '[\\/]PUPPYTOOL\.ps1' })
$ptp = @($ptp | Where-Object { $_ })
Row 'CuteTool (tray)' ([bool]$ptp.Count) $(if ($ptp.Count) { 'running - right-click the P icon in the tray' } elseif (Get-ScheduledTask -TaskName 'PUPPYTOOL') { 'not running - starts at sign-in, or Start menu > CuteTool' } else { 'not installed' })
Row 'CuteOS Low Latency plan' ([bool]((powercfg /list) -match '77777777-7777-7777-7777-777777777777')) 'used while a game runs'
Row 'CuteOS Desktop plan' ([bool]((powercfg /list) -match '77777777-7777-7777-7777-777777777778')) 'default plan outside games'
$cl = Join-Path $PD 'puppytool-clean.json'
$clj = $null; try { $clj = Get-Content $cl -Raw | ConvertFrom-Json } catch { }
Row 'Startup cleaner' ([bool]$clj) $(if ($clj) { "last run $($clj.last), $($clj.freedMB) MB freed" } else { 'not run yet - runs 90 s after sign-in' })
$ptc = $null; try { $ptc = Get-Content (Join-Path $PD 'puppytool.json') -Raw | ConvertFrom-Json } catch { }
$tbOn = -not ($ptc -and $ptc.threadBoost -eq $false)
$tbLast = @(Select-String -Path (Join-Path $PD 'puppytool.log') -Pattern 'thread boost' -ErrorAction SilentlyContinue | Select-Object -Last 1)
Row 'Thread boost (game mode)' $tbOn $(if (-not $tbOn) { 'off - CuteTool > Thread boost' } elseif ($tbLast.Count) { ($tbLast[0].Line -replace '^\S+\s+\S+\s+', '') } else { 'on - starts with the next game' })
Row 'Timer resolution (games)' $true $(if (-not ($ptc -and $ptc.timerTested)) { 'not tested - CuteTool > Timer res' } elseif ([int]$ptc.timerRes -le 0) { 'tested: no gain over 1 ms, off' } else { '{0} ms, {1}' -f ([int]$ptc.timerRes / 10000).ToString('0.000', [Globalization.CultureInfo]::InvariantCulture), $(if ($ptc.timerOn) { 'on while gaming' } else { 'off' }) })
$rcs = (Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Control\Session Manager\kernel' -Name ReservedCpuSets -ErrorAction SilentlyContinue).ReservedCpuSets
$core0 = $rcs -and $rcs.Length -gt 0 -and ($rcs[0] -band 1)
$gpuPin = 'not pinned'
foreach ($d in @(Get-PnpDevice -Class Display -Status OK -ErrorAction SilentlyContinue | Where-Object { $_.InstanceId -like 'PCI\*' })) {
    $o = Get-ItemProperty "HKLM:\SYSTEM\CurrentControlSet\Enum\$($d.InstanceId)\Device Parameters\Interrupt Management\Affinity Policy" -ErrorAction SilentlyContinue
    if ($o -and $o.DevicePolicy -eq 4 -and $o.AssignmentSetOverride) {
        $m = [BitConverter]::ToUInt64([byte[]]($o.AssignmentSetOverride + (,[byte]0 * 8))[0..7], 0)
        $gpuPin = 'CPU ' + (@(0..63 | Where-Object { $m -band ([uint64]1 -shl $_) }) -join ',')
    }
}
# 3.48.0: not reserving core 0 is the normal state - ThreadBoost avoids it only while interrupts keep it busy
Row 'Core 0 (ThreadBoost)' $true $(if ($core0) { "reserved for Windows all the time - GPU interrupts: $gpuPin" } else { "free for games, avoided while busy - GPU interrupts: $gpuPin" })
Row 'Stay on 23H2 (no forced upgrade)' ((Reg 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate' 'TargetReleaseVersionInfo') -eq '23H2') ''
$ifeo = 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options'
$low = @('Discord.exe','steam.exe','steamwebhelper.exe','Spotify.exe' | Where-Object { (Reg "$ifeo\$_\PerfOptions" 'CpuPriorityClass') -eq 5 })
Row 'Below-normal priority apps' ($low.Count -eq 4) ("{0} of 4 set: {1}" -f $low.Count, ($low -join ', '))
$live = @(Get-Process -Name 'Discord', 'steam', 'steamwebhelper', 'Spotify' -ErrorAction SilentlyContinue | Group-Object Name | ForEach-Object { '{0}={1}' -f $_.Name, (($_.Group | ForEach-Object { "$($_.PriorityClass)" } | Sort-Object -Unique) -join '/') })
Row '  ...running right now' (-not ($live -match '(=|/)(Normal|AboveNormal|High|RealTime)(/|$)') -or -not $live.Count) $(if ($live.Count) { $live -join ', ' } else { 'none of them running - start Discord/Spotify and run the check again' })
$ml = Join-Path $PD 'mtu.log'
$mtuLine = if (Test-Path $ml) { @(Select-String -Path $ml -Pattern '-> MTU \d+|not changed' | Select-Object -Last 1) } else { @() }
Row 'Auto MTU' ([bool]$mtuLine.Count) $(if ($mtuLine.Count) { ($mtuLine[0].Line -replace '^\S+\s+\S+\s+', '') } else { 'not run yet - runs once at first sign-in' })

$filesPkg = $null
foreach ($n in 'Files', 'FilesStable', '49306atecsolution.FilesUWP') { if (-not $filesPkg) { $filesPkg = Get-AppxPackage -Name $n -ErrorAction SilentlyContinue | Select-Object -First 1 } }
$filesDef = ([string](Get-ItemProperty 'HKCU:\SOFTWARE\Classes\Folder\shell\open\command' -ErrorAction SilentlyContinue).'(default)') -like '*Files.App.Launcher.exe*'
Row 'Files file manager' ([bool]($filesPkg -and $filesDef)) $(if (-not $filesPkg) { 'not installed - CuteTool > Appearance > Files app' } elseif (-not $filesDef) { "installed ($($filesPkg.Version)), File Explorer is still the default" } else { "installed ($($filesPkg.Version)), set as the default file manager" })

$hdr = "CuteOS check - {0}`r`n[ OK ] = applied   [ -- ] = not applied`r`n" -f (Get-Date)
$text = $hdr + ($out -join "`r`n")
Write-Host $text
# Save and open the result in Notepad, so it never just flashes and closes - whether started from
# the desktop .bat or by double-clicking this .ps1.
$file = Join-Path $PD 'check.txt'
try { Set-Content -LiteralPath $file -Value $text -Encoding UTF8 -ErrorAction Stop }
catch { $file = Join-Path ([Environment]::GetFolderPath('Desktop')) 'CuteOS-check.txt'; Set-Content -LiteralPath $file -Value $text -Encoding UTF8 }
$opened = $false
try { Start-Process notepad.exe -ArgumentList ('"' + $file + '"') -ErrorAction Stop; $opened = $true } catch { }
if (-not $opened) { Write-Host ''; Write-Host "Saved to $file"; Read-Host 'Press Enter to close' | Out-Null }
