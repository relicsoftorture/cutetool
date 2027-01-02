param([Parameter(Mandatory=$true)][string]$NicLib)
$ErrorActionPreference='Stop'
. (Resolve-Path $NicLib).Path
# Construct a minimal PE header and one raw-backed import section. Nothing is loaded or executed.
function New-ImportFixture([bool]$x64,[string[]]$names) {
    $b=New-Object byte[] 2048
    function Word($offset,[uint16]$v) { [Array]::Copy([BitConverter]::GetBytes($v),0,$b,$offset,2) }
    function Dword($offset,[uint32]$v) { [Array]::Copy([BitConverter]::GetBytes($v),0,$b,$offset,4) }
    Word 0 0x5A4D; Dword 60 128; Dword 128 0x4550; Word 134 1
    $opt=152
    $size=if ($x64) {240} else {224}
    Word 148 $size
    if ($x64) {Word $opt 0x20B; $dir=112} else {Word $opt 0x10B; $dir=96}
    Dword ($opt+60) 512
    Dword ($opt+$dir-4) 16
    Dword ($opt+$dir+8) 4096
    Dword ($opt+$dir+12) (20*($names.Count+1))
    $section=$opt+$size
    Dword ($section+12) 4096; Dword ($section+16) 1024; Dword ($section+20) 512
    for ($i=0;$i -lt $names.Count;$i++) {
        $raw=768+64*$i
        Dword (512+20*$i+12) (4096+$raw-512)
        $ascii=[Text.Encoding]::ASCII.GetBytes($names[$i])
        [Array]::Copy($ascii,0,$b,$raw,$ascii.Length)
    }
    return ,$b
}
foreach ($x64 in @($true,$false)) {
    $data=New-ImportFixture $x64 @('NDIS.SYS','NetAdapterCx.sys')
    $names=@(Get-NicPeImports $data)
    if ($names.Count -ne 2 -or $names[0] -ne 'ndis.sys' -or $names[1] -ne 'netadaptercx.sys') {throw "PE import fixture failed x64=$x64 : $names"}
}
if (@(Get-NicPeImports ([byte[]](0..127))).Count) {throw 'Malformed/short file returned imports'}
Write-Host 'NIC PE32 and PE32+ import checks passed.'

$binary = @{Values=@('0','1')}
$aliases = @{EEE=$binary;UltraLowPowerMode=$binary;SipsEnabled=$binary}
if ((@(Get-CuteWiredPowerAliases $aliases @('EEE','UltraLowPowerMode','SipsEnabled')) -join ',') -ne 'EEE,UltraLowPowerMode,SipsEnabled') {throw 'Missing driver alias'}
if (@(Get-CuteWiredPowerAliases $aliases @('*EEE','EEE','ULPMode','UltraLowPowerMode')).Count) {throw 'Duplicate driver setting'}
if (@(Get-CuteWiredPowerAliases @{} @('EEE')).Count) {throw 'Unsupported setting'}
$aliases.EEE.Values=@('0','1','2')
if (@(Get-CuteWiredPowerAliases $aliases @('EEE')).Count) {throw 'Unexpected driver enum'}
Write-Host 'Ethernet power alias checks passed'
