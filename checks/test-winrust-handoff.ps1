# Isolated simulated handoff: the native process must refuse both pending and active ownership
# before registering its keyboard hook or creating any Start overlay.
param([Parameter(Mandatory=$true)][string]$Shell)
$ErrorActionPreference='Stop'
$exe=(Resolve-Path $Shell).Path
$original=$env:ProgramData
$test=Join-Path $env:TEMP ('CuteShell-Handoff-'+[guid]::NewGuid().ToString('N'))
$owner=Join-Path $test 'PUPPYOS'
New-Item -ItemType Directory -Path $owner | Out-Null
$env:ProgramData=$test
try {
    foreach ($state in 'pending','active') {
        Set-Content -LiteralPath (Join-Path $owner 'winrust-desktop.active') -Value $state -Encoding ASCII
        foreach ($command in @('agent','start','inject')) {
            $p=Start-Process -FilePath $exe -ArgumentList $command -PassThru
            if (!$p.WaitForExit(7000)) {
                Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue
                throw "CuteShell $command stayed alive during $state WinRust ownership"
            }
            if ($p.ExitCode -ne 0) {throw "CuteShell $command exited $($p.ExitCode) during $state WinRust ownership"}
        }
    }
    Write-Host 'Native CuteShell blocked agent, Start and injection for pending/active WinRust handoff.'
} finally {
    $env:ProgramData=$original
    Remove-Item -LiteralPath $test -Recurse -Force -ErrorAction SilentlyContinue
}
