# Exercise the current NVIDIA helper without loading a real NVIDIA driver or profile.
param([Parameter(Mandatory=$true)][string]$ToolsScript)
$ErrorActionPreference='Stop'
$scriptPath=Join-Path (Split-Path (Resolve-Path $ToolsScript).Path -Parent) 'PUPPYTOOL-NvidiaProfile.ps1'
$tokens=$null; $errors=$null
$ast=[System.Management.Automation.Language.Parser]::ParseFile($scriptPath,[ref]$tokens,[ref]$errors)
if ($errors.Count) {throw ($errors|Out-String)}
foreach ($name in 'Read-Nip','Invoke-Inspector') {
    $helper=$ast.Find({param($n) $n -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -eq $name},$true)
    if (!$helper) {throw "Current NVIDIA helper missing: $name"}
    . ([scriptblock]::Create($helper.Extent.Text))
}
$dir=Join-Path $env:TEMP ('CuteTool NPI test '+[guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $dir | Out-Null
try {
    $exePath=Join-Path $dir 'FakeNvpi.exe'
    Add-Type -TypeDefinition @'
using System;
using System.IO;
using System.Threading;
public static class FakeNvpi {
    public static int Main(string[] args) {
        if (args.Length != 3 || args[0] != "-silentImport" || args[1] != "-mergeImport" || !File.Exists(args[2])) return 91;
        if (Directory.GetCurrentDirectory() != Path.GetDirectoryName(args[2])) return 92;
        Thread.Sleep(500);
        File.WriteAllText(args[2]+".done","completed");
        return Path.GetFileName(args[2]).StartsWith("fail") ? 17 : 0;
    }
}
'@ -OutputAssembly $exePath -OutputType WindowsApplication
    $exe=Get-Item -LiteralPath $exePath
    $Silent=$true
    $ok=Join-Path $dir 'good profile.nip'
    $bad=Join-Path $dir 'fail profile.nip'
    $xml='<ArrayOfProfile><Profile><ProfileName>Base Profile</ProfileName></Profile></ArrayOfProfile>'
    Set-Content -LiteralPath $ok -Value $xml
    Set-Content -LiteralPath $bad -Value $xml
    $global:LASTEXITCODE=77
    [void](Read-Nip $ok)
    $export=Join-Path $dir 'before.nip'
    $name='Game '+[char]0x017E+[char]0x65E5
    $data='<?xml version="1.0" encoding="utf-16"?>'+$xml.Replace('Base Profile',$name)
    foreach ($enc in @([Text.UTF8Encoding]::new($false),[Text.Encoding]::UTF8,[Text.Encoding]::Unicode,[Text.Encoding]::BigEndianUnicode,[Text.UnicodeEncoding]::new($false,$false))) {
        [IO.File]::WriteAllText($export,$data,$enc)
        $hash=(Get-FileHash -LiteralPath $export).Hash
        $parsed=Read-Nip $export
        if ($parsed.SelectSingleNode('//ProfileName').InnerText -cne $name) {throw 'Profile name corrupted'}
        $outPath=Join-Path $dir 'roundtrip.nip'
        $parsed.Save($outPath)
        $roundtrip=[Xml.XmlDocument]::new()
        $roundtrip.Load($outPath)
        if ($roundtrip.SelectSingleNode('//ProfileName').InnerText -cne $name -or (Get-FileHash -LiteralPath $export).Hash -ne $hash) {throw 'Export roundtrip failed'}
    }
    [IO.File]::WriteAllBytes($export,[byte[]](60,255,62))
    $rejected=$false
    try {[void](Read-Nip $export)} catch {$rejected=$true}
    if (!$rejected) {throw 'Invalid bytes accepted'}
    Write-Host 'NIP UTF-8/UTF-16 mismatch, Unicode names and backup integrity passed.'
    Invoke-Inspector @('-silentImport','-mergeImport',('"{0}"' -f $ok))
    if (!(Test-Path -LiteralPath "$ok.done")) {throw 'Importer returned before GUI process completed'}
    $failed=$false
    try {Invoke-Inspector @('-silentImport','-mergeImport',('"{0}"' -f $bad))} catch {if ($_.Exception.Message -notmatch 'exit 17') {throw};$failed=$true}
    if (!$failed -or !(Test-Path -LiteralPath "$bad.done")) {throw 'Nonzero GUI exit code was not handled'}
    $invalid=Join-Path $dir 'invalid.nip'
    Set-Content -LiteralPath $invalid -Value '<wrong/>'
    $failed=$false
    try {[void](Read-Nip $invalid)} catch {if ($_.Exception.Message -notmatch 'Invalid profile export') {throw};$failed=$true}
    if (!$failed) {throw 'Invalid profile accepted'}
    Write-Host 'GUI process wait, quoted NIP path, exit status, and XML validation passed.'
} finally {Remove-Item -LiteralPath $dir -Recurse -Force -ErrorAction SilentlyContinue}
exit 0
