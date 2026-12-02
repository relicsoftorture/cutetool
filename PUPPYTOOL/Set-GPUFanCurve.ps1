<#
    Set-GPUFanCurve.ps1 - PUPPYOS
    Writes the PUPPYOS GPU fan curve into MSI Afterburner and turns its software fan control on.
    Tuned for an older card that hasn't been repasted and idles at 50-60 C (P-states off):
        30C 35% | 45C 45% | 55C 55% | 62C 65% | 68C 75% | 74C 88% | 78C 100%
    Afterburner is closed while the file is edited and started again with profile 1.
    Backup of the old file: MSIAfterburner.cfg.puppyos-bak   Log: C:\ProgramData\PUPPYOS\gpu-fan.log
#>
$ErrorActionPreference = 'Continue'
$log = Join-Path $env:ProgramData 'PUPPYOS\gpu-fan.log'
function L($m) { $l = '{0}  {1}' -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'), $m; Write-Host $l; Add-Content -LiteralPath $log -Value $l -ErrorAction SilentlyContinue }
$ab = Join-Path ${env:ProgramFiles(x86)} 'MSI Afterburner'
$cfg = Join-Path $ab 'Profiles\MSIAfterburner.cfg'
if (-not (Test-Path (Join-Path $ab 'MSIAfterburner.exe'))) { L 'Afterburner not installed'; exit 0 }

$points = @(@(30, 35), @(45, 45), @(55, 55), @(62, 65), @(68, 75), @(74, 88), @(78, 100))
# Afterburner's curve format: version 0x00010000, point count, then (temperature, fan %) as 32-bit floats, little-endian
$bytes = New-Object System.Collections.Generic.List[byte]
$bytes.AddRange([BitConverter]::GetBytes([uint32]0x00010000))
$bytes.AddRange([BitConverter]::GetBytes([uint32]$points.Count))
foreach ($p in $points) { $bytes.AddRange([BitConverter]::GetBytes([single]$p[0])); $bytes.AddRange([BitConverter]::GetBytes([single]$p[1])) }
$hex = -join ($bytes | ForEach-Object { $_.ToString('X2') })

$wasRunning = [bool](Get-Process MSIAfterburner -ErrorAction SilentlyContinue)
Get-Process MSIAfterburner -ErrorAction SilentlyContinue | ForEach-Object { $_.CloseMainWindow() | Out-Null }
Start-Sleep -Seconds 2
Get-Process MSIAfterburner -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 500

New-Item -ItemType Directory -Path (Split-Path $cfg) -Force | Out-Null
$lines = @(); if (Test-Path $cfg) { Copy-Item $cfg ($cfg + '.puppyos-bak') -Force; $lines = @(Get-Content $cfg) }
$want = [ordered]@{ SwAutoFanControl = '1'; SwAutoFanControlCurve = $hex; SwAutoFanControlCurve2 = $hex }
$out = New-Object System.Collections.Generic.List[string]
$inSettings = $false; $seen = @{}; $hadSettings = $false
foreach ($l in $lines) {
    if ($l -match '^\s*\[(.+)\]\s*$') {
        if ($inSettings) { foreach ($k in $want.Keys) { if (-not $seen[$k]) { $out.Add("$k=$($want[$k])") } } }
        $inSettings = ($Matches[1] -eq 'Settings'); if ($inSettings) { $hadSettings = $true }
        $out.Add($l); continue
    }
    if ($inSettings -and $l -match '^\s*([^=]+?)\s*=') {
        $k = $Matches[1]
        if ($want.Contains($k)) { $out.Add("$k=$($want[$k])"); $seen[$k] = $true; continue }
    }
    $out.Add($l)
}
if ($inSettings) { foreach ($k in $want.Keys) { if (-not $seen[$k]) { $out.Add("$k=$($want[$k])") } } }
if (-not $hadSettings) { $out.Add('[Settings]'); foreach ($k in $want.Keys) { $out.Add("$k=$($want[$k])") } }
Set-Content -LiteralPath $cfg -Value $out -Encoding Default
L ("fan curve written: " + (($points | ForEach-Object { "$($_[0])C $($_[1])%" }) -join ' | '))
Start-Process (Join-Path $ab 'MSIAfterburner.exe') -ArgumentList '-Profile1'
L 'Afterburner started with profile 1'
New-Item -ItemType File -Path (Join-Path $env:ProgramData 'PUPPYOS\gpu-fancurve-v2.done') -Force | Out-Null
