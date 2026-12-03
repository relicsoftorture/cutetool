<#
    PUPPYOS-Update-3.32.ps1 - brings an installed PUPPYOS up to the 3.32.0 playbook without reinstalling:
    the ticked "PUPPYOS tweak checklist" items (same values as Configuration\puppyos\25-checklist.yml) and the
    3.32.0 kernel changes (ThreadDpcEnable and PowerThrottlingOff back to the Windows default).
    PUPPYTOOL runs it once, while no game runs. Log: C:\ProgramData\PUPPYOS\os-update.log
    Some parts (services, VBS, boot logo, HDCP) take effect after a reboot.
#>
$ErrorActionPreference = 'Continue'
$root = Join-Path $env:ProgramData 'PUPPYOS'
New-Item -ItemType Directory -Path $root -Force | Out-Null
$log = Join-Path $root 'os-update.log'
function L($m) { ('{0} {1}' -f (Get-Date -Format 's'), $m) | Add-Content -Path $log }
L '===== PUPPYOS 3.32.0 update ====='
$ok = 0; $bad = 0

# ---- registry values
$values = @(
    @('HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced', 'ShowCopilotButton', 'DWord', '0'),
    @('HKCU:\Software\Microsoft\Windows\Shell\Copilot\BingChat', 'IsUserEligible', 'DWord', '0'),
    @('HKCU:\SOFTWARE\Policies\Microsoft\Windows\WindowsAI', 'DisableAIDataAnalysis', 'DWord', '1'),
    @('HKCU:\SOFTWARE\Policies\Microsoft\Windows\WindowsAI', 'DisableClickToDo', 'DWord', '1'),
    @('HKCU:\SOFTWARE\Policies\Microsoft\Windows\WindowsAI', 'RemoveMicrosoftCopilotApp', 'DWord', '1'),
    @('HKCU:\SOFTWARE\Policies\Microsoft\Windows\WindowsAI', 'TurnOffWindowsCopilot', 'DWord', '1'),
    @('HKLM:\SOFTWARE\Microsoft\PolicyManager\current\device\Stickers', 'EnableStickers', 'DWord', '0'),
    @('HKLM:\SOFTWARE\Policies\Microsoft\Windows\WindowsAI', 'AllowRecallEnablement', 'DWord', '0'),
    @('HKLM:\SOFTWARE\Policies\Microsoft\Windows\WindowsAI', 'DisableClickToDo', 'DWord', '1'),
    @('HKLM:\SOFTWARE\Policies\Microsoft\Windows\WindowsAI', 'TurnOffWindowsCopilot', 'DWord', '1'),
    @('HKLM:\SOFTWARE\Policies\Microsoft\Windows\Explorer', 'NoNewAppAlert', 'DWord', '1'),
    @('HKLM:\SOFTWARE\Policies\Microsoft\Windows\Explorer', 'NoUseStoreOpenWith', 'DWord', '1'),
    @('HKLM:\SOFTWARE\NVIDIA Corporation\NvContainer', 'DisableGameOverlay', 'DWord', '1'),
    @('HKLM:\SYSTEM\CurrentControlSet\Services\nvlddmkm\Parameters', 'LogErrorEntries', 'DWord', '0'),
    @('HKLM:\SYSTEM\CurrentControlSet\Services\nvlddmkm\Parameters', 'LogWarningEntries', 'DWord', '0'),
    @('HKCU:\System\GameConfigStore', 'GameDVR_EFSEFeatureFlags', 'DWord', '0'),
    @('HKLM:\SOFTWARE\Classes\ms-gamebar', '', 'String', 'URL:ms-gamebar'),
    @('HKLM:\SOFTWARE\Classes\ms-gamebar', 'URL Protocol', 'String', ''),
    @('HKLM:\SOFTWARE\Classes\ms-gamebar\shell\open\command', '', 'ExpandString', '%SystemRoot%\System32\systray.exe'),
    @('HKLM:\SOFTWARE\Classes\ms-gamebarservices', '', 'String', 'URL:ms-gamebarservices'),
    @('HKLM:\SOFTWARE\Classes\ms-gamebarservices', 'URL Protocol', 'String', ''),
    @('HKLM:\SOFTWARE\Classes\ms-gamebarservices\shell\open\command', '', 'ExpandString', '%SystemRoot%\System32\systray.exe'),
    @('HKLM:\SOFTWARE\Classes\ms-gamingoverlay', '', 'String', 'URL:ms-gamingoverlay'),
    @('HKLM:\SOFTWARE\Classes\ms-gamingoverlay', 'URL Protocol', 'String', ''),
    @('HKLM:\SOFTWARE\Classes\ms-gamingoverlay\shell\open\command', '', 'ExpandString', '%SystemRoot%\System32\systray.exe'),
    @('HKCU:\Control Panel\Mouse', 'ActiveWindowTracking', 'DWord', '0'),
    @('HKCU:\Control Panel\Mouse', 'MouseHoverTime', 'String', '10'),
    @('HKCU:\Control Panel\Mouse', 'SnapToDefaultButton', 'String', '0'),
    @('HKCU:\Software\Microsoft\Input', 'IsInputAppPreloadEnabled', 'DWord', '0'),
    @('HKCU:\Software\Microsoft\Input\Settings', 'EnableHwkbTextPrediction', 'DWord', '0'),
    @('HKCU:\Software\Microsoft\Input\Settings', 'IsVoiceTypingKeyEnabled', 'DWord', '0'),
    @('HKCU:\Software\Microsoft\Input\Settings', 'MultilingualEnabled', 'DWord', '0'),
    @('HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System', 'EnableCursorSuppression', 'DWord', '0'),
    @('HKLM:\SOFTWARE\Policies\Microsoft\Windows NT\DNSClient', 'EnableMulticast', 'DWord', '0'),
    @('HKLM:\SOFTWARE\Policies\Microsoft\Windows\LanmanWorkstation', 'AllowInsecureGuestAuth', 'DWord', '0'),
    @('HKLM:\SYSTEM\CurrentControlSet\Services\NetBT\Parameters', 'NodeType', 'DWord', '2'),
    @('HKLM:\SYSTEM\CurrentControlSet\Services\NetBT\Parameters', 'NoNameReleaseOnDemand', 'DWord', '1'),
    @('HKLM:\SYSTEM\CurrentControlSet\Services\Tcpip6\Parameters', 'DisableIPSourceRouting', 'DWord', '2'),
    @('HKLM:\SYSTEM\CurrentControlSet\Services\Tcpip\Parameters', 'DisableIPSourceRouting', 'DWord', '2'),
    @('HKLM:\SYSTEM\CurrentControlSet\Services\Tcpip\Parameters', 'EnableICMPRedirect', 'DWord', '0'),
    @('HKLM:\SYSTEM\CurrentControlSet\Services\Tcpip\Parameters', 'PerformRouterDiscovery', 'DWord', '0'),
    @('HKCU:\Software\Microsoft\InputMethod\Settings\CHS', 'Enable Cloud Candidate', 'DWord', '0'),
    @('HKCU:\Software\Microsoft\InputMethod\Settings\CHS', 'EnableExtendedDictionary', 'DWord', '0'),
    @('HKCU:\Software\Microsoft\InputPersonalization', 'RestrictImplicitInkCollection', 'DWord', '1'),
    @('HKCU:\Software\Microsoft\InputPersonalization', 'RestrictImplicitTextCollection', 'DWord', '1'),
    @('HKCU:\Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager', 'SubscribedContent-310091Enabled', 'DWord', '0'),
    @('HKCU:\Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager', 'SubscribedContent-310092Enabled', 'DWord', '0'),
    @('HKCU:\Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager', 'SubscribedContent-88000326Enabled', 'DWord', '0'),
    @('HKLM:\SOFTWARE\Microsoft\Speech_OneCore\Preferences', 'ModelDownloadAllowed', 'DWord', '0'),
    @('HKLM:\SOFTWARE\Policies\Microsoft\InputPersonalization', 'AllowInputPersonalization', 'DWord', '0'),
    @('HKLM:\SOFTWARE\Policies\Microsoft\Windows\DataCollection', 'AllowDeviceNameInTelemetry', 'DWord', '0'),
    @('HKLM:\SOFTWARE\Policies\Microsoft\Windows\DataCollection', 'DisableOneSettingsDownloads', 'DWord', '1'),
    @('HKLM:\SOFTWARE\Policies\Microsoft\Windows\DataCollection', 'DisableTelemetryOptInChangeNotification', 'DWord', '1'),
    @('HKLM:\SOFTWARE\Policies\Microsoft\Windows\DataCollection', 'DisableTelemetryOptInSettingsUx', 'DWord', '1'),
    @('HKLM:\SOFTWARE\Policies\Microsoft\Windows\OOBE', 'DisablePrivacyExperience', 'DWord', '1'),
    @('HKLM:\SOFTWARE\Wow6432Node\Microsoft\Windows\CurrentVersion\Policies\DataCollection', 'AllowTelemetry', 'DWord', '0'),
    @('HKLM:\SYSTEM\CurrentControlSet\Control\Session Manager\Environment', 'DOTNET_CLI_TELEMETRY_OPTOUT', 'String', '1'),
    @('HKLM:\SYSTEM\CurrentControlSet\Control\Session Manager\Environment', 'POWERSHELL_TELEMETRY_OPTOUT', 'String', '1'),
    @('HKLM:\SYSTEM\CurrentControlSet\Control\WMI\Autologger\AutoLogger-Diagtrack-Listener', 'Start', 'DWord', '0'),
    @('HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\ReserveManager', 'ShippedWithReserves', 'DWord', '0'),
    @('HKLM:\SYSTEM\CurrentControlSet\Control\FileSystem', 'LongPathsEnabled', 'DWord', '1'),
    @('HKLM:\SYSTEM\CurrentControlSet\Control\FileSystem', 'NtfsDisableLastAccessUpdate', 'DWord', '1'),
    @('HKCU:\Software\Microsoft\TabletTip\1.7', 'EnableAutocorrection', 'DWord', '0'),
    @('HKCU:\Software\Microsoft\TabletTip\1.7', 'EnableSpellchecking', 'DWord', '0'),
    @('HKCU:\Software\Microsoft\TabletTip\1.7', 'EnableTextPrediction', 'DWord', '0'),
    @('HKCU:\Software\Microsoft\Windows\CurrentVersion\CPSS\Store\InkingAndTypingPersonalization', 'Value', 'DWord', '0'),
    @('HKCU:\Software\Microsoft\Windows\CurrentVersion\Internet Settings', 'AutoDetect', 'DWord', '0'),
    @('HKCU:\SOFTWARE\Policies\Microsoft\Windows\Installer', 'AlwaysInstallElevated', 'DWord', '0'),
    @('HKLM:\SOFTWARE\Classes\CLSID\{018D5C66-4533-4307-9B53-224DE2ED1FE6}', 'System.IsPinnedToNameSpaceTree', 'DWord', '0'),
    @('HKLM:\SOFTWARE\Classes\Wow6432Node\CLSID\{018D5C66-4533-4307-9B53-224DE2ED1FE6}', 'System.IsPinnedToNameSpaceTree', 'DWord', '0'),
    @('HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Device Metadata', 'PreventDeviceMetadataFromNetwork', 'DWord', '1'),
    @('HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\Paint', 'DisableCocreator', 'DWord', '1'),
    @('HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\Paint', 'DisableGenerativeFill', 'DWord', '1'),
    @('HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\Paint', 'DisableImageCreator', 'DWord', '1'),
    @('HKLM:\SOFTWARE\Microsoft\Windows\Windows Error Reporting', 'Disabled', 'DWord', '1'),
    @('HKLM:\SOFTWARE\Microsoft\Windows\Windows Error Reporting', 'DontSendAdditionalData', 'DWord', '1'),
    @('HKLM:\SOFTWARE\Microsoft\Windows\Windows Error Reporting', 'DontShowUI', 'DWord', '1'),
    @('HKLM:\SOFTWARE\Policies\Microsoft\FVE', 'DisableExternalDMAUnderLock', 'DWord', '1'),
    @('HKLM:\SOFTWARE\Policies\Microsoft\PushToInstall', 'DisablePushToInstall', 'DWord', '1'),
    @('HKLM:\SOFTWARE\Policies\Microsoft\Windows NT\Terminal Services', 'fAllowToGetHelp', 'DWord', '0'),
    @('HKLM:\SOFTWARE\Policies\Microsoft\Windows NT\Terminal Services', 'fAllowUnsolicited', 'DWord', '0'),
    @('HKLM:\SOFTWARE\Policies\Microsoft\Windows\CredUI', 'DisablePasswordReveal', 'DWord', '1'),
    @('HKLM:\SOFTWARE\Policies\Microsoft\Windows\DeviceGuard', 'EnableVirtualizationBasedSecurity', 'DWord', '0'),
    @('HKLM:\SOFTWARE\Policies\Microsoft\Windows\DeviceInstall\Settings', 'DisableBalloonTips', 'DWord', '1'),
    @('HKLM:\SOFTWARE\Policies\Microsoft\Windows\HandwritingErrorReports', 'PreventHandwritingErrorReports', 'DWord', '1'),
    @('HKLM:\SOFTWARE\Policies\Microsoft\Windows\Installer', 'AlwaysInstallElevated', 'DWord', '0'),
    @('HKLM:\SOFTWARE\Policies\Microsoft\Windows\Maps', 'AllowUntriggeredNetworkTrafficOnSettingsPage', 'DWord', '0'),
    @('HKLM:\SOFTWARE\Policies\Microsoft\Windows\OneDrive', 'DisableFileSyncNGSC', 'DWord', '1'),
    @('HKLM:\SOFTWARE\Policies\Microsoft\Windows\ScriptedDiagnostics', 'EnableDiagnostics', 'DWord', '0'),
    @('HKLM:\SOFTWARE\Policies\Microsoft\Windows\ScriptedDiagnosticsProvider\Policy', 'EnableQueryRemoteServer', 'DWord', '0'),
    @('HKLM:\SOFTWARE\Policies\Microsoft\Windows\System', 'AllowCrossDeviceClipboard', 'DWord', '0'),
    @('HKLM:\SOFTWARE\Policies\Microsoft\Windows\System', 'EnableFontProviders', 'DWord', '0'),
    @('HKLM:\SOFTWARE\Policies\Microsoft\Windows\System', 'EnableMmx', 'DWord', '0'),
    @('HKLM:\SOFTWARE\Policies\Microsoft\Windows\TabletPC', 'PreventHandwritingDataSharing', 'DWord', '1'),
    @('HKLM:\SOFTWARE\Policies\Microsoft\Windows\Windows Error Reporting', 'AutoApproveOSDumps', 'DWord', '0'),
    @('HKLM:\SOFTWARE\Policies\Microsoft\Windows\Windows Error Reporting', 'DoReport', 'DWord', '0'),
    @('HKLM:\SOFTWARE\Policies\Microsoft\Windows\Windows Search', 'AllowCloudSearch', 'DWord', '0'),
    @('HKLM:\SOFTWARE\Policies\Microsoft\Windows\Windows Search', 'AllowIndexingEncryptedStoresOrItems', 'DWord', '0'),
    @('HKLM:\SOFTWARE\Policies\Microsoft\Windows\Windows Search', 'AlwaysUseAutoLangDetection', 'DWord', '0'),
    @('HKLM:\SOFTWARE\Policies\Microsoft\Windows\Windows Search', 'DisableRemovableDriveIndexing', 'DWord', '1'),
    @('HKLM:\SOFTWARE\Policies\Microsoft\Windows\WindowsAI', 'DisableSettingsAgent', 'DWord', '1'),
    @('HKLM:\SOFTWARE\Policies\Microsoft\Windows\WinRM\Client', 'AllowBasic', 'DWord', '0'),
    @('HKLM:\SOFTWARE\Policies\Microsoft\Windows\WorkplaceJoin', 'autoWorkplaceJoin', 'DWord', '0'),
    @('HKLM:\SOFTWARE\Policies\Microsoft\Windows\WorkplaceJoin', 'BlockAADWorkplaceJoin', 'DWord', '1'),
    @('HKLM:\SOFTWARE\Policies\Microsoft\WindowsMediaPlayer', 'PreventCDDVDMetadataRetrieval', 'DWord', '1'),
    @('HKLM:\SOFTWARE\Policies\Microsoft\WindowsMediaPlayer', 'PreventMusicFileMetadataRetrieval', 'DWord', '1'),
    @('HKLM:\SOFTWARE\Policies\WindowsNotepad', 'DisableAIFeatures', 'DWord', '1'),
    @('HKLM:\SYSTEM\CurrentControlSet\Control\Remote Assistance', 'fAllowFullControl', 'DWord', '0'),
    @('HKLM:\SYSTEM\CurrentControlSet\Control\Remote Assistance', 'fAllowToGetHelp', 'DWord', '0'),
    @('HKLM:\SYSTEM\CurrentControlSet\Control\Session Manager\Environment', 'DOTNET_NOLOGO', 'String', '1'),
    @('HKLM:\SYSTEM\CurrentControlSet\Services\pci\Parameters', 'D3ColdSupported', 'DWord', '0'),
    @('HKLM:\SYSTEM\CurrentControlSet\Services\usbccgp\Parameters', 'D3ColdSupported', 'DWord', '0'),
    @('HKLM:\SYSTEM\CurrentControlSet\Services\USBHUB3\Parameters', 'D3ColdSupported', 'DWord', '0'),
    @('HKLM:\SYSTEM\CurrentControlSet\Services\USBHUB3\Parameters', 'DisableLPM', 'DWord', '1'),
    @('HKLM:\SYSTEM\CurrentControlSet\Services\USBHUB3\Parameters', 'DisableSelectiveSuspendUI', 'DWord', '1'),
    @('HKCU:\Software\Valve\Steam', 'DWriteEnable', 'DWord', '0'),
    @('HKCU:\Software\Valve\Steam', 'SmoothScrollWebViews', 'DWord', '0'),
    @('HKLM:\SYSTEM\CurrentControlSet\Services\nvlddmkm\Global\NVTweak', 'DisplayPowerSaving', 'DWord', '0'),
    @('HKLM:\SOFTWARE\Microsoft\Windows\Dwm', 'DwmInputUsesIoCompletionPort', 'DWord', '1'),
    @('HKLM:\SOFTWARE\Microsoft\Windows\Dwm', 'UseDMAForScreenCapture', 'DWord', '0')
)
foreach ($v in $values) {
    try {
        if (-not (Test-Path $v[0])) { New-Item -Path $v[0] -Force | Out-Null }
        New-ItemProperty -Path $v[0] -Name $v[1] -PropertyType $v[2] -Value $v[3] -Force -ErrorAction Stop | Out-Null; $ok++
    } catch { $bad++; L ('reg ' + $v[0] + '\' + $v[1] + ': ' + $_.Exception.Message) }
}
$deletes = @(
    @('HKLM:\SOFTWARE\Microsoft\Windows\Dwm', 'OverlayTestMode'),
    @('HKLM:\Software\Microsoft\Windows\CurrentVersion\Run', 'NvBackend'),
    @('HKLM:\SYSTEM\CurrentControlSet\Control\Session Manager\kernel', 'ThreadDpcEnable'),
    @('HKLM:\SYSTEM\CurrentControlSet\Control\Power\PowerThrottling', 'PowerThrottlingOff')
)
foreach ($d in $deletes) { Remove-ItemProperty -Path $d[0] -Name $d[1] -ErrorAction SilentlyContinue }
foreach ($k in @('HKLM:\System\CurrentControlSet\Services\nvlddmkm\NvCamera')) { Remove-Item -Path $k -Recurse -Force -ErrorAction SilentlyContinue }
L ("registry: $ok values set, $bad failed; ThreadDpcEnable and PowerThrottlingOff back to the Windows default")

# ---- services (disabled; per-user service templates included)
foreach ($s in @('AarSvc', 'AJRouter', 'alg', 'AppVClient', 'autotimesvc', 'BcastDVRUserService', 'DialogBlockingService', 'DmEnrollmentSvc', 'dmwappushservice', 'embeddedmode', 'EntAppSvc', 'icssvc', 'lfsvc', 'lltdsvc', 'MessagingService', 'MixedRealityOpenXRSvc', 'MsKeyboardFilter', 'NetTcpPortSharing', 'p2pimsvc', 'p2psvc', 'PeerDistSvc', 'PenService', 'PimIndexMaintenanceSvc', 'PNRPAutoReg', 'PNRPsvc', 'PushToInstall', 'RemoteRegistry', 'RetailDemo', 'SCardSvr', 'ScDeviceEnum', 'SCPolicySvc', 'SDRSVC', 'SessionEnv', 'shpamsvc', 'SNMPTrap', 'ssh-agent', 'SstpSvc', 'TabletInputService', 'TieringEngineService', 'TrkWks', 'tzautoupdate', 'UevAgentService', 'WalletService', 'wbengine', 'WbioSrvc', 'WebClient', 'WEPHOSTSVC', 'WFDSConMgrSvc', 'WinRM', 'wmiApSrv', 'WMPNetworkSvc', 'workfolderssvc')) {
    $k = "HKLM:\SYSTEM\CurrentControlSet\Services\$s"
    if (-not (Test-Path $k)) { continue }
    try { Set-ItemProperty -Path $k -Name Start -Value 4 -Type DWord -ErrorAction Stop; Stop-Service -Name $s -Force -ErrorAction SilentlyContinue }
    catch { L ("service $s" + ': ' + $_.Exception.Message) }
}
L 'services disabled (active after a reboot)'

# ---- scheduled tasks
foreach ($t in @(
    '\Microsoft\Office\OfficeBackgroundTaskHandlerLogon',
    '\Microsoft\Office\OfficeBackgroundTaskHandlerRegistration',
    '\Microsoft\Office\OfficeTelemetryAgentFallBack',
    '\Microsoft\Office\OfficeTelemetryAgentLogOn',
    '\Microsoft\Windows\Application Experience\AitAgent',
    '\Microsoft\Windows\Application Experience\PcaWallpaperAppDetect',
    '\Microsoft\Windows\AppxDeploymentClient\Pre-staged app cleanup',
    '\Microsoft\Windows\Bluetooth\LEEnumerationTask',
    '\Microsoft\Windows\Bluetooth\UninstallDeviceTask',
    '\Microsoft\Windows\Chkdsk\Proxy',
    '\Microsoft\Windows\CloudExperienceHost\CreateUserTask',
    '\Microsoft\Windows\Customer Experience Improvement Program\BthSQM',
    '\Microsoft\Windows\Customer Experience Improvement Program\KernelCeipTask',
    '\Microsoft\Windows\Customer Experience Improvement Program\Uploader',
    '\Microsoft\Windows\Device Information\Device',
    '\Microsoft\Windows\Device Information\Device User',
    '\Microsoft\Windows\DeviceDirectoryClient\HandleCommand',
    '\Microsoft\Windows\DeviceDirectoryClient\HandleWnsCommand',
    '\Microsoft\Windows\DeviceDirectoryClient\IntegrityCheck',
    '\Microsoft\Windows\DeviceDirectoryClient\LocateCommandUserSession',
    '\Microsoft\Windows\DeviceDirectoryClient\RegisterDeviceAccountChange',
    '\Microsoft\Windows\DeviceDirectoryClient\RegisterDeviceLocationRightsChange',
    '\Microsoft\Windows\DeviceDirectoryClient\RegisterDevicePeriodic24',
    '\Microsoft\Windows\DeviceDirectoryClient\RegisterDevicePolicyChange',
    '\Microsoft\Windows\DeviceDirectoryClient\RegisterDeviceProtectionStateChange',
    '\Microsoft\Windows\DeviceDirectoryClient\RegisterDeviceSettingChange',
    '\Microsoft\Windows\DeviceDirectoryClient\RegisterUserDevice',
    '\Microsoft\Windows\Diagnosis\ProcessMemoryDiagnosticEvents',
    '\Microsoft\Windows\ErrorDetails\EnableErrorDetailsUpdate',
    '\Microsoft\Windows\Flighting\FeatureConfig\GovernedFeatureUsageProcessing',
    '\Microsoft\Windows\Flighting\FeatureConfig\ReconcileConfigs',
    '\Microsoft\Windows\HelloFace\FODCleanupTask',
    '\Microsoft\Windows\International\Synchronize Language Settings',
    '\Microsoft\Windows\LanguageComponentsInstaller\Installation',
    '\Microsoft\Windows\LanguageComponentsInstaller\ReconcileLanguageResources',
    '\Microsoft\Windows\Management\Provisioning\MdmDiagnosticsCleanup',
    '\Microsoft\Windows\Maps\MapsUpdateTask',
    '\Microsoft\Windows\Mobile Broadband Accounts\MNO Metadata Parser',
    '\Microsoft\Windows\MUI\LPRemove',
    '\Microsoft\Windows\Multimedia\SystemSoundsService',
    '\Microsoft\Windows\NetworkAccessProtection\NAPStatus UI',
    '\Microsoft\Windows\NetworkProfile\Notifications',
    '\Microsoft\Windows\NlaSvc\WiFiTask',
    '\Microsoft\Windows\Offline Files\Background Synchronization',
    '\Microsoft\Windows\Offline Files\Logon Synchronization',
    '\Microsoft\Windows\PenWorkspace\SecondaryLogon',
    '\Microsoft\Windows\PerfTrack\BackgroundConfigSurveyor',
    '\Microsoft\Windows\PLA\Server Manager Performance Monitor',
    '\Microsoft\Windows\Retail Demo\CleanupOfflineContent',
    '\Microsoft\Windows\Server Manager\CloudUsageMetrics',
    '\Microsoft\Windows\SharedPC\Account Cleanup',
    '\Microsoft\Windows\Shell\CreateObjectTask',
    '\Microsoft\Windows\Shell\FamilySafetyRefresh',
    '\Microsoft\Windows\Speech\HeadsetButtonPress',
    '\Microsoft\Windows\SyncCenter\SyncCenter Conflict Notification',
    '\Microsoft\Windows\Time Zone\SynchronizeTimeZone',
    '\Microsoft\Windows\UNP\RunCampaignManager',
    '\Microsoft\Windows\UNP\RunUpdateNotificationMgr',
    '\Microsoft\Windows\User Profile Service\HiveUploadTask',
    '\Microsoft\Windows\WCM\WiFiTask',
    '\Microsoft\Windows\WDI\NotificationTask',
    '\Microsoft\Windows\Windows Filtering Platform\BfeOnServiceStartTypeChange',
    '\Microsoft\Windows\Windows Media Sharing\UpdateLibrary',
    '\Microsoft\Windows\WindowsColorSystem\Calibration Loader',
    '\Microsoft\Windows\WOF\WIM-Hash-Management',
    '\Microsoft\Windows\WOF\WIM-Hash-Validation',
    '\Microsoft\Windows\Work Folders\Work Folders Logon Synchronization',
    '\Microsoft\Windows\Work Folders\Work Folders Maintenance Work',
    '\Microsoft\Windows\Workplace Join\Automatic-Device-Join',
    '\Microsoft\Windows\WwanSvc\NotificationTask',
    '\Microsoft\Windows\WwanSvc\OobeDiscovery',
    '\Microsoft\XblGameSave\XblGameSaveTask',
    '\Microsoft\XblGameSave\XblGameSaveTaskLogon'
)) {
    $path = $t.Substring(0, $t.LastIndexOf('\') + 1); $name = $t.Substring($t.LastIndexOf('\') + 1)
    $task = Get-ScheduledTask -TaskPath $path -TaskName $name -ErrorAction SilentlyContinue
    if ($task -and $task.State -ne 'Disabled') { try { Disable-ScheduledTask -InputObject $task -ErrorAction Stop | Out-Null } catch { L ("task $t" + ': ' + $_.Exception.Message) } }
}
L 'scheduled tasks disabled'

# ---- apps
foreach ($a in @('Microsoft.3DBuilder*', 'Microsoft.Bing*', '*CandyCrush*', 'Microsoft.CommsPhone*', 'Microsoft.549981C3F5F10*', 'Microsoft.Getstarted*', 'Microsoft.Messaging*', 'Microsoft.MicrosoftOfficeHub*', 'Microsoft.Office.OneNote*', 'Microsoft.People*', 'Microsoft.SkypeApp*', 'Microsoft.MicrosoftSolitaireCollection*', 'Microsoft.Office.Sway*', 'Microsoft.WindowsAlarms*', 'microsoft.windowscommunicationsapps*', 'Microsoft.WindowsPhone*', 'Microsoft.WindowsSoundRecorder*', 'Microsoft.YourPhone*', 'Microsoft.Zune*')) {
    Get-AppxPackage -AllUsers -Name $a -ErrorAction SilentlyContinue | ForEach-Object { try { Remove-AppxPackage -Package $_.PackageFullName -AllUsers -ErrorAction Stop; L ('app removed: ' + $_.Name) } catch { L ('app ' + $_.Name + ': ' + $_.Exception.Message) } }
    Get-AppxProvisionedPackage -Online -ErrorAction SilentlyContinue | Where-Object { $_.DisplayName -like $a } | ForEach-Object { Remove-AppxProvisionedPackage -Online -PackageName $_.PackageName -ErrorAction SilentlyContinue | Out-Null }
}

# ---- NIC keywords, netsh, NVIDIA HDCP key, memory compression, boot logo, non-Microsoft tasks
$cl = Join-Path $PSScriptRoot 'Apply-Checklist.ps1'
if (Test-Path $cl) { & $cl; L 'Apply-Checklist.ps1 done (checklist.log)' } else { L 'Apply-Checklist.ps1 missing' }

# ---- NVIDIA profile: the 7 ticked settings are in PUPPYOS-Base.nip - import it again
$npi = Join-Path $root 'nvidiaProfileInspector.exe'; $nip = Join-Path $PSScriptRoot 'PUPPYOS-Base.nip'
if ((Test-Path $npi) -and (Test-Path $nip)) {
    Copy-Item $nip (Join-Path $root 'PUPPYOS-Base.nip') -Force
    $p = Start-Process -FilePath $npi -ArgumentList @('-silentImport', ('"{0}"' -f (Join-Path $root 'PUPPYOS-Base.nip'))) -PassThru -WindowStyle Hidden
    if (-not $p.WaitForExit(60000)) { try { $p.Kill() } catch {} ; L 'NVIDIA profile import did not finish in 60 s' } else { L 'NVIDIA profile re-imported' }
}
Set-Content -Path (Join-Path $root 'os-update-3.32.done') -Value (Get-Date -Format 's')
L '===== done - reboot to finish ====='
