<#
    PUPPYTOOL-PresentMon.ps1 - downloads Intel PresentMon (console, open source, signed by Intel) for
    PUPPYTOOL's optional match report. Only used when "Match report" is switched on in PUPPYTOOL.
    Goes to C:\ProgramData\PUPPYOS\PUPPYTOOL\PresentMon\PresentMon.exe   Log: puppytool.log
#>
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'PUPPYTOOL-Common.ps1')
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
$ProgressPreference = 'SilentlyContinue'
$dir = Join-Path $PT.Dir 'PresentMon'; New-Item -ItemType Directory -Path $dir -Force | Out-Null
$dst = Join-Path $dir 'PresentMon.exe'
$mutex = [Threading.Mutex]::new($false,'Global\CuteToolPresentMonSetup')
$held = $false
$tmp = $null
try {
    try { $held = $mutex.WaitOne(0) } catch [Threading.AbandonedMutexException] { $held = $true }
    if (!$held) { exit 1 }
    if (Test-Path -LiteralPath $dst) {
        $sig = Get-AuthenticodeSignature -LiteralPath $dst
        if ($sig.Status -eq 'Valid' -and $sig.SignerCertificate.Subject -match 'Intel') { exit 0 }
    }
    $r = Invoke-RestMethod 'https://api.github.com/repos/GameTechDev/PresentMon/releases/latest' -TimeoutSec 60 -UserAgent 'PUPPYTOOL'
    $a = $r.assets | Where-Object { $_.name -match '^PresentMon-[\d.]+-x64\.exe$' } | Select-Object -First 1
    if (-not $a) { $a = $r.assets | Where-Object { $_.name -match 'PresentMon.*x64.*\.exe$' -and $_.name -notmatch 'Installer|\.msi' } | Select-Object -First 1 }
    if (-not $a) { PT-Log 'puppytool.log' ('PresentMon: no console exe in release ' + $r.tag_name + ': ' + (($r.assets | ForEach-Object name) -join ', ')); exit 1 }
    $tmp = Join-Path $dir ('PresentMon-' + [guid]::NewGuid().ToString('N') + '.exe')
    for ($i=1; $i -le 3; $i++) {
        try {
            Remove-Item -LiteralPath $tmp -Force -ErrorAction SilentlyContinue
            Invoke-WebRequest $a.browser_download_url -OutFile $tmp -UseBasicParsing -TimeoutSec 90
            break
        } catch {
            if ($i -eq 3) { throw }
            Start-Sleep -Seconds (2*$i)
        }
    }
    $sig = Get-AuthenticodeSignature $tmp
    if ($sig.Status -ne 'Valid' -or $sig.SignerCertificate.Subject -notmatch 'Intel') { PT-Log 'puppytool.log' ("PresentMon signature not as expected ($($sig.Status)) - not installed"); Remove-Item $tmp -Force; exit 1 }
    Move-Item $tmp $dst -Force
    PT-Log 'puppytool.log' ("PresentMon {0} installed ({1})" -f $r.tag_name, $a.name)
} catch { PT-Log 'puppytool.log' ('PresentMon download failed: ' + $_.Exception.Message); exit 1 }
finally { if ($tmp) { Remove-Item -LiteralPath $tmp -Force -ErrorAction SilentlyContinue }; if ($held) { $mutex.ReleaseMutex() }; $mutex.Dispose() }
