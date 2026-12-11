<#
    CuteOS-Copilot.ps1 - removes Copilot completely and keeps it from coming back.
    Copilot app, Microsoft 365 Copilot (Office hub), the Copilot provider package: removed for every
    user and de-provisioned (new users and feature updates don't bring them back); Start menu
    shortcuts and leftover "installed apps" entries removed; Copilot policies set (also the correct
    WindowsCopilot key - an older CuteOS line wrote it to the WindowsAI key).
    Runs on every CuteTool install / update (cheap) because Windows Update can push Copilot again.
    Log: C:\ProgramData\PUPPYOS\copilot-removal.log
#>
$ErrorActionPreference = 'Continue'
$root = Join-Path $env:ProgramData 'PUPPYOS'
New-Item -ItemType Directory -Path $root -Force | Out-Null
function L($m) {
    $line = '{0}  {1}' -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'), $m
    Write-Host $line
    try { Add-Content -LiteralPath (Join-Path $root 'copilot-removal.log') -Value $line -Encoding UTF8 } catch { }
}
$patterns = @('*Microsoft.Copilot*', 'Microsoft.MicrosoftOfficeHub*', '*Windows.Ai.Copilot*', '*Client.CoPilot*', '*Microsoft.M365Copilot*', '*CopilotNudges*')

# 1. installed packages, every user
foreach ($p in $patterns) {
    foreach ($pkg in @(Get-AppxPackage -AllUsers -Name $p -ErrorAction SilentlyContinue)) {
        try { Remove-AppxPackage -Package $pkg.PackageFullName -AllUsers -ErrorAction Stop; L ('removed ' + $pkg.PackageFullName) }
        catch {
            try { Remove-AppxPackage -Package $pkg.PackageFullName -ErrorAction Stop; L ('removed (current user) ' + $pkg.PackageFullName) }
            catch { L ('could not remove ' + $pkg.PackageFullName + ': ' + $_.Exception.Message) }
        }
        # de-provision: Windows won't reinstall this family on new users / feature updates
        try { New-Item -Path ('HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Appx\AppxAllUserStore\Deprovisioned\' + $pkg.PackageFamilyName) -Force | Out-Null } catch { }
    }
}
# 2. provisioned copies (what new user profiles get)
foreach ($prov in @(Get-AppxProvisionedPackage -Online -ErrorAction SilentlyContinue)) {
    foreach ($p in $patterns) {
        if ($prov.DisplayName -like $p) {
            try { Remove-AppxProvisionedPackage -Online -PackageName $prov.PackageName -ErrorAction Stop | Out-Null; L ('de-provisioned ' + $prov.DisplayName) } catch { L ('de-provision failed ' + $prov.DisplayName) }
        }
    }
}
# well-known families, de-provisioned even if not installed right now
foreach ($fam in 'Microsoft.Copilot_8wekyb3d8bbwe', 'Microsoft.MicrosoftOfficeHub_8wekyb3d8bbwe', 'Microsoft.Windows.Ai.Copilot.Provider_8wekyb3d8bbwe') {
    try { New-Item -Path ('HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Appx\AppxAllUserStore\Deprovisioned\' + $fam) -Force | Out-Null } catch { }
}
# 3. Start menu shortcuts (web-app and leftover Copilot links)
$starts = @((Join-Path $env:ProgramData 'Microsoft\Windows\Start Menu\Programs'))
foreach ($u in @(Get-ChildItem 'C:\Users' -Directory -ErrorAction SilentlyContinue)) { $starts += (Join-Path $u.FullName 'AppData\Roaming\Microsoft\Windows\Start Menu\Programs') }
foreach ($s in $starts) {
    if (-not (Test-Path $s)) { continue }
    foreach ($lnk in @(Get-ChildItem $s -Recurse -Filter '*Copilot*.lnk' -ErrorAction SilentlyContinue)) { Remove-Item $lnk.FullName -Force -ErrorAction SilentlyContinue; L ('removed shortcut ' + $lnk.FullName) }
}
# 4. leftover "Installed apps" entries (web apps / installers that are gone)
foreach ($hive in 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall', 'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall', 'HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall') {
    foreach ($k in @(Get-ChildItem $hive -ErrorAction SilentlyContinue)) {
        $p = Get-ItemProperty $k.PSPath -ErrorAction SilentlyContinue
        if (-not $p -or "$($p.DisplayName)" -notmatch '(^|\s)Copilot(\s|$)') { continue }
        $u = "$($p.QuietUninstallString)"   # only silent uninstallers, and never wait more than 60 s
        if ($u) { try { $pr = Start-Process cmd.exe -ArgumentList ('/c ' + $u) -WindowStyle Hidden -PassThru -ErrorAction Stop; if (-not $pr.WaitForExit(60000)) { try { $pr.Kill() } catch { } }; L ('ran silent uninstaller for ' + $p.DisplayName) } catch { } }
        if (Test-Path $k.PSPath) { Remove-Item $k.PSPath -Recurse -Force -ErrorAction SilentlyContinue; L ('removed installed-apps entry ' + $p.DisplayName) }
    }
}
# 5. policies (the correct keys) + taskbar button off
foreach ($h in 'HKLM:', 'HKCU:') {
    foreach ($k in "$h\SOFTWARE\Policies\Microsoft\Windows\WindowsCopilot", "$h\SOFTWARE\Policies\Microsoft\Windows\WindowsAI") {
        New-Item -Path $k -Force -ErrorAction SilentlyContinue | Out-Null
    }
    New-ItemProperty -Path "$h\SOFTWARE\Policies\Microsoft\Windows\WindowsCopilot" -Name 'TurnOffWindowsCopilot' -Value 1 -PropertyType DWord -Force -ErrorAction SilentlyContinue | Out-Null
    New-ItemProperty -Path "$h\SOFTWARE\Policies\Microsoft\Windows\WindowsAI" -Name 'RemoveMicrosoftCopilotApp' -Value 1 -PropertyType DWord -Force -ErrorAction SilentlyContinue | Out-Null
}
New-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced' -Name 'ShowCopilotButton' -Value 0 -PropertyType DWord -Force -ErrorAction SilentlyContinue | Out-Null
L 'Copilot removal done'
