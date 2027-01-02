param([Parameter(Mandatory=$true)][string]$ToolDir,[Parameter(Mandatory=$true)][string]$Mirror)
$ErrorActionPreference='Stop'
$base=Join-Path $ToolDir 'PUPPYOS-Base.nip'
if ((Get-FileHash $base).Hash -ne (Get-FileHash $Mirror).Hash) {throw 'Shared profile diverged'}
$temp=Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid().ToString())
New-Item -ItemType Directory $temp | Out-Null
try {
    $old=Join-Path $temp 'before.nip'
    $plan=Join-Path $temp 'plan.nip'
    @'
<ArrayOfProfile>
  <Profile><ProfileName>Base Profile</ProfileName><Executeables/><Settings><ProfileSetting><SettingID>277041154</SettingID><SettingValue>237</SettingValue><ValueType>Dword</ValueType></ProfileSetting></Settings></Profile>
  <Profile><ProfileName>Test game</ProfileName><Executeables><string>game.exe</string></Executeables><Settings>
    <ProfileSetting><SettingID>277041154</SettingID><SettingValue>237</SettingValue><ValueType>Dword</ValueType></ProfileSetting>
    <ProfileSetting><SettingID>277041157</SettingID><SettingValue>30</SettingValue><ValueType>Dword</ValueType></ProfileSetting>
    <ProfileSetting><SettingID>8102046</SettingID><SettingValue>1</SettingValue><ValueType>Dword</ValueType></ProfileSetting>
  </Settings></Profile>
  <Profile><ProfileName>Unrelated</ProfileName><Executeables/><Settings><ProfileSetting><SettingID>8102046</SettingID><SettingValue>1</SettingValue><ValueType>Dword</ValueType></ProfileSetting></Settings></Profile>
</ArrayOfProfile>
'@ | Set-Content -LiteralPath $old
    $helper=Join-Path $ToolDir 'PUPPYTOOL-NvidiaProfile.ps1'
    foreach ($profile in @($base,(Join-Path $ToolDir 'CuteOS-v2-3060Ti.nip'))) {
        & $helper -ProfilePath $profile -PlanFrom $old -PlanTo $plan
        [xml]$doc=Get-Content -LiteralPath $plan -Raw
        if ($profile -eq $base) {
            $rows=@($doc.SelectNodes('/ArrayOfProfile/Profile[ProfileName="Base Profile"]/Settings/ProfileSetting'))
            $seen=@{}
            foreach ($row in $rows) {
                $id=[uint32]$row.SettingID
                if ($seen.ContainsKey($id)) {throw "Duplicate NVIDIA setting $id"}
                $seen[$id]=[string]$row.SettingValue
            }
            # Noverse Minimal, with the upstream 30 FPS idle cap explicitly disabled.
            $expected=@{
                '277041174'='0' # Idle Application Max FPS Limit
                '277041152'='0' # FRL Low Latency
                '276757595'='1' # Antialiasing - Mode
                '282245910'='1' # Anisotropic filtering mode
                '11250721'='0' # Enable NIS 2.0
                '5867816'='0' # Sharpening Filter
                '14502139'='0' # Enable TrueHDR Feature
                '3066610'='0' # Texture filtering - Trilinear optimization
                '13510289'='20' # Texture filtering - Quality
                '274197361'='1' # Power management mode
            }
            foreach ($key in $expected.Keys) {
                if ($seen[[uint32]$key] -ne $expected[$key]) {throw "Unexpected Minimal setting $key"}
            }
        }
        $settings=@($doc.SelectNodes('/ArrayOfProfile/Profile[ProfileName="Test game"]/Settings/ProfileSetting'))
        if ($settings.Count -ne 2 -or @($settings | Where-Object SettingValue -ne '0').Count -ne 0) {throw 'App cap clearing failed'}
        if ($doc.SelectNodes('/ArrayOfProfile/Profile[ProfileName="Test game"]/Executeables/*').Count -ne 0 -or $doc.SelectNodes('/ArrayOfProfile/Profile[ProfileName="Unrelated"]').Count -ne 0) {throw 'Unrelated application changes'}
        if ($doc.SelectSingleNode('/ArrayOfProfile/Profile[ProfileName="Base Profile"]/Settings/ProfileSetting[SettingID="277041154"]').SettingValue -ne '0') {throw '237 cap retained'}
        if ($doc.SelectSingleNode('/ArrayOfProfile/Profile[ProfileName="Base Profile"]/Settings/ProfileSetting[SettingID="8102046"]').SettingValue -ne '1') {throw 'Queue depth changed'}
    }
    # Reject the old capped profile rather than importing a stale copy.
    [xml]$bad=Get-Content -LiteralPath $base -Raw
    $bad.SelectSingleNode('/ArrayOfProfile/Profile/Settings/ProfileSetting[SettingID="277041154"]/SettingValue').InnerText='237'
    $badPath=Join-Path $temp 'bad.nip'; $bad.Save($badPath)
    $rejected=$false
    try { & $helper -ProfilePath $badPath -PlanFrom $old -PlanTo $plan } catch { $rejected=$true }
    if (!$rejected) {throw 'Nonzero limiter passed validation'}
    foreach ($name in 'Install-PUPPYTOOL.ps1','PUPPYTOOL-Tools.ps1','PUPPYTOOL-Repair.ps1','PUPPYTOOL-NvidiaProfile.ps1') {
        $tokens=$null; $errors=$null
        [void][System.Management.Automation.Language.Parser]::ParseFile((Join-Path $ToolDir $name),[ref]$tokens,[ref]$errors)
        if ($errors.Count) {throw "$name parse errors: $errors"}
    }
    Write-Host 'NVIDIA profile regression checks passed: base/v2, mirror, stale profile rejection, 237 FPS app override, unchanged queue depth.'
} finally {Remove-Item -LiteralPath $temp -Force -Recurse}
