<#
    CuteOS-Network.ps1 - network extras on top of the playbook's 13-network.yml (only values it does not set).
    From the Nvrx review: NIC power management off for every adapter, connection-manager power management off,
    Energy Efficient Ethernet off where the driver exposes *EnergyEfficientEthernet, name-resolution order,
    TCP port range / TIME_WAIT. Takes full effect after a restart.
    -Once     skip if it already ran (CuteTool installer / updates)
    -Undo     put back the values saved in C:\ProgramData\PUPPYOS\network-extras-backup.json
    Log: C:\ProgramData\PUPPYOS\network-extras.log
#>
param([switch]$Once, [switch]$Undo)
$ErrorActionPreference = 'Continue'
$root = Join-Path $env:ProgramData 'PUPPYOS'
$marker = Join-Path $root 'network-extras-1.done'
$backup = Join-Path $root 'network-extras-backup.json'
New-Item -ItemType Directory -Path $root -Force | Out-Null
function L($m) {
    $line = '{0}  {1}' -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'), $m
    Write-Host $line
    try { Add-Content -LiteralPath (Join-Path $root 'network-extras.log') -Value $line -Encoding UTF8 } catch { }
}

if ($Undo) {
    if (-not (Test-Path $backup)) { L 'undo: no backup found'; exit 0 }
    foreach ($b in (Get-Content $backup -Raw | ConvertFrom-Json)) {
        if ($null -eq $b.Old) { Remove-ItemProperty -Path $b.Path -Name $b.Name -ErrorAction SilentlyContinue }
        else { Set-ItemProperty -Path $b.Path -Name $b.Name -Value $b.Old -ErrorAction SilentlyContinue }
        L ('undo: {0}\{1}' -f $b.Path, $b.Name)
    }
    Remove-Item $backup, $marker -Force -ErrorAction SilentlyContinue
    L 'undo finished - restart to finish'
    exit 0
}
if ($Once -and (Test-Path $marker)) { L 'already applied (-Once) - skipped'; exit 0 }

$saved = New-Object System.Collections.ArrayList
if (Test-Path $backup) { foreach ($b in (Get-Content $backup -Raw | ConvertFrom-Json)) { [void]$saved.Add($b) } }
function Set-Val([string]$path, [string]$name, $value, [string]$type) {
    if (-not (Test-Path $path)) { New-Item -Path $path -Force | Out-Null }
    $old = (Get-ItemProperty -Path $path -Name $name -ErrorAction SilentlyContinue).$name
    if (-not ($saved | Where-Object { $_.Path -eq $path -and $_.Name -eq $name })) { [void]$saved.Add([pscustomobject]@{ Path = $path; Name = $name; Old = $old }) }
    New-ItemProperty -Path $path -Name $name -Value $value -PropertyType $type -Force | Out-Null
    L ('{0}\{1} = {2}' -f $path, $name, $value)
}

$svc = 'HKLM:\SYSTEM\CurrentControlSet\Services'
# "Allow the computer to turn off this device to save power" off for every network adapter
Set-Val "$svc\NDIS\Parameters" 'DefaultPnPCapabilities' 24 DWord
# Windows connection manager: no power management of network connections
Set-Val 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\WcmSvc\Local' 'fDisablePowerManagement' 1 DWord
Set-Val 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\WcmSvc\GroupPolicy' 'fDisablePowerManagement' 1 DWord
# name resolution: local -> hosts file -> DNS -> NetBIOS (Windows default order, made explicit and quick)
Set-Val "$svc\Tcpip\ServiceProvider" 'LocalPriority' 4 DWord
Set-Val "$svc\Tcpip\ServiceProvider" 'HostsPriority' 5 DWord
Set-Val "$svc\Tcpip\ServiceProvider" 'DnsPriority' 6 DWord
Set-Val "$svc\Tcpip\ServiceProvider" 'NetbtPriority' 7 DWord
# full dynamic port range, shorter TIME_WAIT (many quick connections: launchers, browsers, downloads)
Set-Val "$svc\Tcpip\Parameters" 'MaxUserPort' 65534 DWord
Set-Val "$svc\Tcpip\Parameters" 'TcpTimedWaitDelay' 30 DWord
# Energy Efficient Ethernet: the playbook turns off *EEE / EEELinkAdvertisement / EeePhyEnable;
# some drivers (Intel, Killer) name it *EnergyEfficientEthernet instead
$cls = 'HKLM:\SYSTEM\CurrentControlSet\Control\Class\{4d36e972-e325-11ce-bfc1-08002be10318}'
Get-ChildItem $cls -ErrorAction SilentlyContinue | ForEach-Object {
    if ($null -ne (Get-ItemProperty -Path $_.PSPath -Name '*EnergyEfficientEthernet' -ErrorAction SilentlyContinue)) {
        Set-Val $_.PSPath.Replace('Microsoft.PowerShell.Core\Registry::HKEY_LOCAL_MACHINE', 'HKLM:') '*EnergyEfficientEthernet' '0' String
    }
}
$saved | ConvertTo-Json -Depth 3 | Set-Content -LiteralPath $backup -Encoding UTF8
Set-Content -LiteralPath $marker -Value (Get-Date -Format s)
L 'network extras applied - restart once to finish (adapter power settings)'
