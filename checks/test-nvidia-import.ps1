# Exercises real GUI-subsystem process waiting/exit codes without an NVIDIA GPU.
param([Parameter(Mandatory=$true)][string]$ToolsScript)
$ErrorActionPreference = 'Stop'
$tokens = $null; $errors = $null
$ast = [System.Management.Automation.Language.Parser]::ParseFile((Resolve-Path $ToolsScript).Path, [ref]$tokens, [ref]$errors)
if ($errors.Count) { throw ($errors | Out-String) }
$helper = $ast.Find({param($n) $n -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -eq 'Invoke-NvidiaProfileImport'}, $true)
if (-not $helper) { throw 'Importer helper missing' }
. ([scriptblock]::Create($helper.Extent.Text))
$dir = Join-Path $env:TEMP ('CuteTool NPI test ' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $dir | Out-Null
try {
    $exe = Join-Path $dir 'FakeNvpi.exe'
    Add-Type -TypeDefinition @'
using System;
using System.IO;
using System.Threading;
public static class FakeNvpi {
    public static int Main(string[] args) {
        if (args.Length != 2 || args[0] != "-replaceImport" || !File.Exists(args[1])) return 91;
        if (Directory.GetCurrentDirectory() != Path.GetDirectoryName(args[1])) return 92;
        Thread.Sleep(500);
        File.WriteAllText(args[1] + ".done", "completed");
        return Path.GetFileName(args[1]).StartsWith("fail") ? 17 : 0;
    }
}
'@ -OutputAssembly $exe -OutputType WindowsApplication
    $ok = Join-Path $dir 'good profile.nip'
    $bad = Join-Path $dir 'fail profile.nip'
    $xml = '<ArrayOfProfile><Profile><ProfileName>Base Profile</ProfileName></Profile></ArrayOfProfile>'
    Set-Content -LiteralPath $ok -Value $xml
    Set-Content -LiteralPath $bad -Value $xml
    # Simulate the stale value that used to confuse the importer.
    $global:LASTEXITCODE = 77
    Invoke-NvidiaProfileImport $exe $ok
    if (!(Test-Path -LiteralPath "$ok.done")) { throw 'Importer returned before GUI process completed' }
    $failed = $false
    try { Invoke-NvidiaProfileImport $exe $bad } catch { if ($_.Exception.Message -notmatch 'code 17') { throw }; $failed = $true }
    if (!$failed -or !(Test-Path -LiteralPath "$bad.done")) { throw 'Nonzero GUI exit code was not handled' }
    $invalid = Join-Path $dir 'invalid.nip'
    Set-Content -LiteralPath $invalid -Value '<wrong/>'
    $failed = $false
    try { Invoke-NvidiaProfileImport $exe $invalid } catch { if ($_.Exception.Message -notmatch 'Invalid NVIDIA profile XML') { throw }; $failed = $true }
    if (!$failed -or (Test-Path -LiteralPath "$invalid.done")) { throw 'Invalid profile reached the GUI process' }
    Write-Host 'GUI process wait, quoted NIP path, exit status, and XML validation passed.'
} finally { Remove-Item -LiteralPath $dir -Recurse -Force -ErrorAction SilentlyContinue }

# Actions' PowerShell wrapper propagates LASTEXITCODE, including our deliberately stale fixture.
# Only reach this after every assertion succeeds.
exit 0
