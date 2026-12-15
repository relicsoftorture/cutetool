# CuteTool Advanced Uninstaller
# Runs registered uninstallers first, then offers reviewable cleanup of app-specific leftovers.
$ErrorActionPreference = 'SilentlyContinue'
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing

function Get-InstalledApps {
    $roots = @('HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*','HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\*','HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*')
    $items = @()
    foreach ($root in $roots) {
        foreach ($p in @(Get-ItemProperty $root)) {
            if (-not $p.DisplayName -or $p.SystemComponent -eq 1 -or $p.ParentKeyName) { continue }
            $items += [pscustomobject]@{ Name=[string]$p.DisplayName; Version=[string]$p.DisplayVersion; Publisher=[string]$p.Publisher; InstallLocation=[string]$p.InstallLocation; UninstallString=[string]$p.UninstallString; QuietUninstallString=[string]$p.QuietUninstallString; Key=[string]$p.PSPath }
        }
    }
    @($items | Sort-Object Name,Version -Unique)
}

function Invoke-AppUninstall($app) {
    $line = $app.QuietUninstallString
    if ([string]::IsNullOrWhiteSpace($line)) { $line = $app.UninstallString }
    if ([string]::IsNullOrWhiteSpace($line)) {
        [System.Windows.Forms.MessageBox]::Show("Windows has no registered uninstall command for $($app.Name).",'CuteTool Uninstaller','OK','Warning') | Out-Null
        return $false
    }
    $line = [Environment]::ExpandEnvironmentVariables($line.Trim())
    if ($line -match '^\s*"([^"]+)"\s*(.*)$') { $exe=$matches[1]; $args=$matches[2] }
    elseif ($line -match '^\s*(\S+)\s*(.*)$') { $exe=$matches[1]; $args=$matches[2] }
    else { return $false }
    if ($exe -match '^(?i)msiexec(\.exe)?$' -and $args -match '(?i)/I\s*(\{[0-9A-F-]+\})') { $args=$args -replace '(?i)/I','/X' }
    if ([System.Windows.Forms.MessageBox]::Show("Run the registered uninstaller for $($app.Name)?"+[Environment]::NewLine+[Environment]::NewLine+$exe+' '+$args,'Uninstall application','YesNo','Warning') -ne 'Yes') { return $false }
    try {
        $proc=Start-Process -FilePath $exe -ArgumentList $args -PassThru -Wait -ErrorAction Stop
        return ($proc.ExitCode -eq 0 -or $proc.ExitCode -eq 3010 -or $proc.ExitCode -eq 1641)
    } catch {
        [System.Windows.Forms.MessageBox]::Show("Could not start the uninstaller: "+$_.Exception.Message,'CuteTool Uninstaller','OK','Error') | Out-Null
        return $false
    }
}

function Find-AppLeftovers($app) {
    $name=$app.Name.Trim()
    $normalized=($name -replace '[^A-Za-z0-9]','').ToLowerInvariant()
    $found=New-Object System.Collections.Generic.List[object]
    $seen=@{}
    function Add-Candidate($kind,$target,$description) {
        if ([string]::IsNullOrWhiteSpace($target)) { return }
        $key=("$kind|$target").ToLowerInvariant()
        if ($script:seen.ContainsKey($key)) { return }
        $script:seen[$key]=$true
        $script:found.Add([pscustomobject]@{Kind=$kind;Target=$target;Description=$description})
    }
    $script:found=$found; $script:seen=$seen
    $roots=@($env:ProgramFiles,[Environment]::GetEnvironmentVariable('ProgramFiles(x86)'),$env:ProgramData,$env:APPDATA,$env:LOCALAPPDATA,(Join-Path $env:LOCALAPPDATA 'Programs')) | Where-Object { $_ -and (Test-Path $_) } | Select-Object -Unique
    foreach ($root in $roots) {
        foreach ($dir in @(Get-ChildItem -LiteralPath $root -Directory -Force)) {
            $leafNormalized=($dir.Name -replace '[^A-Za-z0-9]','').ToLowerInvariant()
            if ($leafNormalized -eq $normalized) { Add-Candidate 'Folder' $dir.FullName 'Exact app-name folder candidate' }
        }
    }
    if ($app.InstallLocation -and (Test-Path -LiteralPath $app.InstallLocation)) {
        $leaf=Split-Path $app.InstallLocation -Leaf
        if ($leaf -ieq $name) { Add-Candidate 'Folder' $app.InstallLocation 'Registered installation directory' }
    }
    foreach ($root in @('HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall','HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall','HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall')) {
        foreach ($key in @(Get-ChildItem -LiteralPath $root)) {
            $p=Get-ItemProperty -LiteralPath $key.PSPath
            if ($p.DisplayName -and $p.DisplayName -ieq $name) { Add-Candidate 'Registry' $key.PSPath 'Application uninstall registration' }
        }
    }
    foreach ($svc in @(Get-CimInstance Win32_Service)) {
        $svcName=([string]$svc.Name -replace '[^A-Za-z0-9]','').ToLowerInvariant()
        $svcDisplay=([string]$svc.DisplayName -replace '[^A-Za-z0-9]','').ToLowerInvariant()
        if (($svcName -eq $normalized -or $svcDisplay -eq $normalized) -and $normalized.Length -ge 5) { Add-Candidate 'Service' $svc.Name ("Service: "+$svc.DisplayName) }
    }
    $runRoots=@('HKCU:\Software\Microsoft\Windows\CurrentVersion\Run','HKLM:\Software\Microsoft\Windows\CurrentVersion\Run','HKLM:\Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run')
    foreach ($runRoot in $runRoots) {
        $run=Get-ItemProperty -LiteralPath $runRoot
        if ($run) { foreach ($prop in $run.PSObject.Properties) {
            if ($prop.Name -in 'PSPath','PSParentPath','PSChildName','PSDrive','PSProvider' -or -not ($prop.Value -is [string])) { continue }
            $command=([string]$prop.Value -replace '[^A-Za-z0-9]','').ToLowerInvariant()
            if ($normalized.Length -ge 5 -and $command.Contains($normalized)) { Add-Candidate 'RunValue' ($runRoot+'|'+$prop.Name) 'Application startup registry value' }
        } }
    }
    $startupRoots=@((Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs\Startup'),(Join-Path $env:ProgramData 'Microsoft\Windows\Start Menu\Programs\Startup'))
    foreach ($startupRoot in $startupRoots) {
        if (Test-Path $startupRoot) { foreach ($file in @(Get-ChildItem -LiteralPath $startupRoot -File)) {
            $fileName=($file.BaseName -replace '[^A-Za-z0-9]','').ToLowerInvariant()
            if ($fileName -eq $normalized) { Add-Candidate 'StartupFile' $file.FullName 'Application startup shortcut/file' }
        } }
    }
    foreach ($task in @(Get-ScheduledTask)) {
        $taskName=([string]$task.TaskName -replace '[^A-Za-z0-9]','').ToLowerInvariant()
        if ($taskName -eq $normalized -and $normalized.Length -ge 5) { Add-Candidate 'Task' ($task.TaskPath+$task.TaskName) 'Scheduled task candidate' }
    }
    @($found)
}

function Show-Cleanup($app) {
    $candidates=@(Find-AppLeftovers $app)
    if ($candidates.Count -eq 0) {
        [System.Windows.Forms.MessageBox]::Show("No obvious app-specific leftovers were found for $($app.Name).",'Cleanup complete','OK','Information') | Out-Null
        return
    }
    $form=New-Object System.Windows.Forms.Form
    $form.Text="Review leftovers - $($app.Name)"; $form.Size=New-Object System.Drawing.Size(900,550); $form.StartPosition='CenterScreen'
    $form.BackColor=[System.Drawing.Color]::FromArgb(24,18,34); $form.ForeColor=[System.Drawing.Color]::White
    $hint=New-Object System.Windows.Forms.Label; $hint.Text='Review each item. Only checked candidates are removed; shared components are not automatically targeted.'
    $hint.SetBounds(14,12,850,38); $form.Controls.Add($hint)
    $list=New-Object System.Windows.Forms.ListView; $list.View='Details'; $list.CheckBoxes=$true; $list.FullRowSelect=$true; $list.GridLines=$true
    $list.SetBounds(14,58,850,400); $list.BackColor=[System.Drawing.Color]::FromArgb(34,27,46); $list.ForeColor=[System.Drawing.Color]::White
    [void]$list.Columns.Add('Type',100); [void]$list.Columns.Add('Candidate',710)
    foreach ($item in $candidates) { $row=New-Object System.Windows.Forms.ListViewItem($item.Kind); [void]$row.SubItems.Add($item.Target); $row.Tag=$item; [void]$list.Items.Add($row) }
    $form.Controls.Add($list)
    $remove=New-Object System.Windows.Forms.Button; $remove.Text='Remove selected'; $remove.SetBounds(590,470,140,34)
    $close=New-Object System.Windows.Forms.Button; $close.Text='Close'; $close.SetBounds(740,470,124,34)
    $remove.Add_Click({
        $selected=@($list.CheckedItems | ForEach-Object { $_.Tag })
        if ($selected.Count -eq 0) { return }
        if ([System.Windows.Forms.MessageBox]::Show("Permanently remove $($selected.Count) selected candidate(s)? This cannot be undone.",'Confirm cleanup','YesNo','Warning') -ne 'Yes') { return }
        foreach ($item in $selected) {
            try {
                switch ($item.Kind) {
                    'Folder' { if (Test-Path -LiteralPath $item.Target) { Remove-Item -LiteralPath $item.Target -Recurse -Force -ErrorAction Stop } }
                    'Registry' { if (Test-Path -LiteralPath $item.Target) { Remove-Item -LiteralPath $item.Target -Recurse -Force -ErrorAction Stop } }
                    'Service' { Stop-Service -Name $item.Target -Force -ErrorAction SilentlyContinue; & sc.exe delete $item.Target | Out-Null }
                    'RunValue' { $parts=$item.Target -split '\|',2; if ($parts.Count -eq 2) { Remove-ItemProperty -LiteralPath $parts[0] -Name $parts[1] -ErrorAction Stop } }
                    'StartupFile' { if (Test-Path -LiteralPath $item.Target) { Remove-Item -LiteralPath $item.Target -Force -ErrorAction Stop } }
                    'Task' { $taskName=Split-Path $item.Target -Leaf; $taskPath=Split-Path $item.Target -Parent; if (-not $taskPath.EndsWith('\')) { $taskPath+='\' }; Unregister-ScheduledTask -TaskName $taskName -TaskPath $taskPath -Confirm:$false -ErrorAction Stop }
                }
                $row=@($list.Items | Where-Object { $_.Tag.Target -eq $item.Target -and $_.Tag.Kind -eq $item.Kind }) | Select-Object -First 1
                if ($row) { $row.Remove() }
            } catch { [System.Windows.Forms.MessageBox]::Show("Could not remove $($item.Target): "+$_.Exception.Message,'Cleanup item skipped','OK','Warning') | Out-Null }
        }
    })
    $close.Add_Click({$form.Close()}); $form.Controls.Add($remove); $form.Controls.Add($close)
    [void]$form.ShowDialog()
}

$script:apps=@(Get-InstalledApps)
$form=New-Object System.Windows.Forms.Form; $form.Text='CuteTool Advanced Uninstaller'; $form.Size=New-Object System.Drawing.Size(940,620)
$form.StartPosition='CenterScreen'; $form.BackColor=[System.Drawing.Color]::FromArgb(24,18,34); $form.ForeColor=[System.Drawing.Color]::White
$search=New-Object System.Windows.Forms.TextBox; $search.SetBounds(14,14,890,30); $search.Font=New-Object System.Drawing.Font('Segoe UI',10); $form.Controls.Add($search)
$list=New-Object System.Windows.Forms.ListView; $list.View='Details'; $list.FullRowSelect=$true; $list.GridLines=$true
$list.SetBounds(14,56,890,455); $list.BackColor=[System.Drawing.Color]::FromArgb(34,27,46); $list.ForeColor=[System.Drawing.Color]::White
[void]$list.Columns.Add('Application',390); [void]$list.Columns.Add('Version',120); [void]$list.Columns.Add('Publisher',340); $form.Controls.Add($list)
$status=New-Object System.Windows.Forms.Label; $status.Text="$($script:apps.Count) installed applications."; $status.SetBounds(14,520,560,28); $form.Controls.Add($status)
$uninstall=New-Object System.Windows.Forms.Button; $uninstall.Text='Uninstall'; $uninstall.SetBounds(650,518,120,36)
$refresh=New-Object System.Windows.Forms.Button; $refresh.Text='Refresh'; $refresh.SetBounds(780,518,124,36)
function Fill-AppList($filter) {
    $list.Items.Clear()
    foreach ($app in $script:apps) {
        if ($filter -and $app.Name.IndexOf($filter,[StringComparison]::OrdinalIgnoreCase) -lt 0 -and $app.Publisher.IndexOf($filter,[StringComparison]::OrdinalIgnoreCase) -lt 0) { continue }
        $row=New-Object System.Windows.Forms.ListViewItem($app.Name); [void]$row.SubItems.Add($app.Version); [void]$row.SubItems.Add($app.Publisher); $row.Tag=$app; [void]$list.Items.Add($row)
    }
}
$search.Add_TextChanged({Fill-AppList $search.Text})
$refresh.Add_Click({$script:apps=@(Get-InstalledApps); Fill-AppList $search.Text; $status.Text="$($script:apps.Count) installed applications."})
$uninstall.Add_Click({
    if ($list.SelectedItems.Count -eq 0) { return }
    $app=$list.SelectedItems[0].Tag; $status.Text="Running uninstaller for $($app.Name)..."; $form.Refresh()
    if (Invoke-AppUninstall $app) { $status.Text='Uninstaller finished. Reviewing possible leftovers...'; $form.Hide(); Show-Cleanup $app; $form.Close() }
    else { $status.Text='Uninstall cancelled, failed, or returned a non-success exit code.' }
})
$form.Controls.Add($uninstall); $form.Controls.Add($refresh); Fill-AppList ''
[void]$form.ShowDialog()
