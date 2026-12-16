#requires -Version 5.1
[CmdletBinding()]
param([switch]$Undo,[switch]$ValidateProfiles,[switch]$SelfTest)
# Native EDID/DisplayID profile manager. Raw binary stays byte-for-byte; no CRU conversion.
$ErrorActionPreference='Stop'
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing
$script:DataRoot=Join-Path $env:ProgramData 'CuteOS\DisplayManager'
$script:PendingPath=Join-Path $script:DataRoot 'pending.json'
$script:LastPath=Join-Path $script:DataRoot 'last-backup.json'
New-Item -ItemType Directory -Path $script:DataRoot -Force | Out-Null

function Write-Log([string]$m) {
    Add-Content -LiteralPath (Join-Path $script:DataRoot 'display-manager.log') -Value ('{0}  {1}' -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'),$m)
}
function Get-ProfileFolders {
    $p=@(
        (Join-Path $env:PUBLIC 'Desktop\CuteOS Manual\CRU'),
        (Join-Path $env:PUBLIC 'Desktop\PUPPYOS Manual\CRU'),
        (Join-Path $env:ProgramData 'CuteOS\CRU'),
        (Join-Path $env:ProgramData 'PUPPYOS\CRU'),
        (Join-Path $PSScriptRoot '..\CRU'),
        (Join-Path $PSScriptRoot '..\Manual\CRU'),
        (Join-Path $PSScriptRoot '..\..\Executables\Manual\CRU'),
        (Join-Path $PSScriptRoot '..\..\Manual\CRU')
    )
    @($p | ForEach-Object {[IO.Path]::GetFullPath($_)} | Select-Object -Unique | Where-Object {Test-Path -LiteralPath $_})
}
function Get-Monitors {
    $a=@()
    try {$a=@(Get-PnpDevice -Class Monitor -PresentOnly -ErrorAction Stop | Where-Object {$_.InstanceId -like 'DISPLAY\*'})}
    catch {$a=@(Get-CimInstance Win32_PnPEntity -Filter "PNPClass='Monitor'" -ErrorAction SilentlyContinue | Where-Object {$_.Present -and $_.PNPDeviceID -like 'DISPLAY\*'} | ForEach-Object {[pscustomobject]@{FriendlyName=$_.Name;InstanceId=$_.PNPDeviceID;Status=$_.Status}})}
    @($a | ForEach-Object {[pscustomobject]@{Name=$(if($_.FriendlyName){[string]$_.FriendlyName}else{[string]$_.InstanceId});InstanceId=[string]$_.InstanceId;Status=[string]$_.Status}})
}
function Convert-InfToBytes([string]$p) {
    $raw=Get-Content -LiteralPath $p -Raw
    $raw=[regex]::Replace($raw,'\\\s*\r?\n\s*','')
    $lines=[regex]::Matches($raw,'(?im)^\s*HKR\s*,\s*EDID_OVERRIDE\s*,\s*\d+\s*,\s*(?:\d+|0x[0-9a-f]+)\s*,\s*([^\r\n;]+)')
    $list=New-Object 'System.Collections.Generic.List[byte]'
    foreach($line in $lines){foreach($m in [regex]::Matches($line.Groups[1].Value,'(?i)(?<![0-9a-f])(?:0x)?([0-9a-f]{2})(?![0-9a-f])')){$list.Add([Convert]::ToByte($m.Groups[1].Value,16))}}
    if($list.Count -eq 0){throw 'No HKR,EDID_OVERRIDE byte data found in this INF.'}
    return ,$list.ToArray()
}
function Convert-TextToBytes([string]$p) {
    $raw=Get-Content -LiteralPath $p -Raw
    $tokens=[regex]::Matches($raw,'(?i)(?<![0-9a-f])(?:0x)?([0-9a-f]{2})(?![0-9a-f])')
    $hex=(($tokens | ForEach-Object {$_.Groups[1].Value}) -join '')
    if($hex.Length -lt 256){
        $runs=[regex]::Matches($raw,'(?i)(?<![0-9a-f])([0-9a-f]{256,})(?![0-9a-f])')
        if($runs.Count -gt 0){$hex=$runs[0].Groups[1].Value}
    }
    if($hex.Length -lt 256 -or ($hex.Length % 2)){throw 'TXT/CSV must contain a complete hexadecimal EDID byte sequence.'}
    $b=New-Object byte[] ($hex.Length/2)
    for($i=0;$i -lt $b.Length;$i++){$b[$i]=[Convert]::ToByte($hex.Substring($i*2,2),16)}
    return ,$b
}
function Get-TimingSummary([byte[]]$b) {
    $out=New-Object 'System.Collections.Generic.List[string]'
    function Add-Dtd([byte[]]$data,[int]$o,[string]$source) {
        $clock=[int]$data[$o]+([int]$data[$o+1]*256)
        if($clock -le 0){return}
        $ha=[int]$data[$o+2]+((([int]$data[$o+4] -shr 4)-band 15)*256)
        $hb=[int]$data[$o+3]+((([int]$data[$o+4])-band 15)*256)
        $va=[int]$data[$o+5]+((([int]$data[$o+7] -shr 4)-band 15)*256)
        $vb=[int]$data[$o+6]+((([int]$data[$o+7])-band 15)*256)
        if($ha -gt 0 -and $va -gt 0 -and ($ha+$hb) -gt 0 -and ($va+$vb) -gt 0){
            $hz=($clock*10000.0)/(($ha+$hb)*($va+$vb))
            $out.Add(("{0}: {1}x{2} @ {3:N3} Hz · total {4}x{5} · pixel clock {6:N2} MHz" -f $source,$ha,$va,$hz,($ha+$hb),($va+$vb),($clock/100.0)))
        }
    }
    for($o=54;$o -le 108;$o+=18){Add-Dtd $b $o 'Base EDID'}
    for($n=1;$n -lt ($b.Length/128);$n++){
        $base=$n*128;$tag=[int]$b[$base]
        if($tag -eq 0x02){
            $out.Add(("Extension block {0}: CTA-861" -f $n))
            $start=[int]$b[$base+2]
            if($start -ge 4 -and $start -le 109){for($o=$start;$o -le 109;$o+=18){if(($o+17) -lt 127){Add-Dtd $b ($base+$o) 'CTA DTD'}}}
        }elseif($tag -eq 0x70){
            $out.Add(("Extension block {0}: DisplayID (revision 0x{1:X2})" -f $n,$b[$base+1]))
            $end=[Math]::Min(127,5+[int]$b[$base+2]);$pos=5
            while(($pos+2) -lt $end){
                $type=[int]$b[$base+$pos];$len=[int]$b[$base+$pos+2]
                if($len -le 0 -or ($pos+3+$len) -gt $end){break}
                if($type -eq 0x03 -or $type -eq 0x22){
                    $typeName=if($type -eq 0x22){'Type VII'}else{'Type I'}
                    $clockUnit=if($type -eq 0x22){1}else{10}
                    $out.Add(("  DisplayID {0} detailed timings: {1}" -f $typeName,[int]($len/20)))
                    for($d=0;$d+19 -lt $len;$d+=20){
                        $q=$base+$pos+3+$d
                        $clock=$clockUnit*(1+[int]$b[$q]+([int]$b[$q+1]*256)+([int]$b[$q+2]*65536))
                        $ha=1+[int]$b[$q+4]+([int]$b[$q+5]*256);$hb=1+[int]$b[$q+6]+([int]$b[$q+7]*256)
                        $hf=1+[int]$b[$q+8]+(([int]$b[$q+9] -band 127)*256);$hs=1+[int]$b[$q+10]+([int]$b[$q+11]*256);$hback=$hb-$hf-$hs
                        $va=1+[int]$b[$q+12]+([int]$b[$q+13]*256);$vb=1+[int]$b[$q+14]+([int]$b[$q+15]*256)
                        $vf=1+[int]$b[$q+16]+(([int]$b[$q+17] -band 127)*256);$vs=1+[int]$b[$q+18]+([int]$b[$q+19]*256);$vback=$vb-$vf-$vs
                        if(($ha+$hb) -gt 0 -and ($va+$vb) -gt 0){
                            $hz=($clock*1000.0)/(($ha+$hb)*($va+$vb))
                            $out.Add(("  {0}x{1} @ {2:N3} Hz · total {3}x{4} · pixel clock {5:N3} MHz" -f $ha,$va,$hz,($ha+$hb),($va+$vb),($clock/1000.0)))
                            $out.Add(("    H front/sync/back: {0}/{1}/{2} px · V front/sync/back: {3}/{4}/{5} lines" -f $hf,$hs,$hback,$vf,$vs,$vback))
                        }
                    }
                }
                $pos+=3+$len
            }
        }else{$out.Add(("Extension block {0}: tag 0x{1:X2}" -f $n,$tag))}
    }
    if($out.Count -eq 0){$out.Add('No detailed timing descriptors found in supported EDID blocks.')}
    return ,$out.ToArray()
}
function Read-Profile([string]$p) {
    switch([IO.Path]::GetExtension($p).ToLowerInvariant()){
        '.bin' {$b=[IO.File]::ReadAllBytes($p)}
        '.dat' {$b=[IO.File]::ReadAllBytes($p)}
        '.inf' {$b=Convert-InfToBytes $p}
        '.txt' {$b=Convert-TextToBytes $p}
        '.csv' {$b=Convert-TextToBytes $p}
        default {throw 'Unsupported profile format.'}
    }
    if($b.Length -lt 128 -or ($b.Length % 128)){throw 'EDID must contain complete 128-byte blocks.'}
    $header=[byte[]](0,255,255,255,255,255,255,0)
    for($i=0;$i -lt 8;$i++){if($b[$i] -ne $header[$i]){throw 'Invalid EDID header.'}}
    $blocks=[int]$b[126]+1
    if($blocks -ne ($b.Length/128)){throw "Extension count expects $blocks blocks; file contains $($b.Length/128)."}
    for($n=0;$n -lt $blocks;$n++){$sum=0;for($i=0;$i -lt 128;$i++){$sum=($sum+[int]$b[$n*128+$i])%256};if($sum){throw "Block $n checksum is invalid."}}
    $m=[string]([char](64+(($b[8] -shr 2) -band 31)))+[string]([char](64+((($b[8] -band 3) -shl 3)-bor (($b[9] -shr 5)-band 7))))+[string]([char](64+($b[9]-band 31)))
    [pscustomobject]@{Path=$p;Name=[IO.Path]::GetFileName($p);Bytes=$b;Blocks=$blocks;Manufacturer=$m;Product=[BitConverter]::ToUInt16($b,10);Length=$b.Length;Timings=(Get-TimingSummary $b)}
}
function Get-Profiles {
    $seen=@{}
    foreach($folder in Get-ProfileFolders){
        foreach($f in Get-ChildItem -LiteralPath $folder -File -ErrorAction SilentlyContinue | Where-Object {$_.Extension -match '^\.(bin|dat|inf|txt|csv)$'}){
            try{
                $hash=(Get-FileHash -LiteralPath $f.FullName -Algorithm SHA256).Hash
                if(-not $seen.ContainsKey($hash)){$seen[$hash]=$true;Read-Profile $f.FullName}
            }catch{Write-Log ("Skipped {0}: {1}" -f $f.Name,$_.Exception.Message)}
        }
    }
}
function Get-ProfileMismatch($monitor,$profile) {
    $id=[regex]::Match($monitor.InstanceId,'(?i)^DISPLAY\\([A-Z0-9]{3})([A-Z0-9]{4})\\')
    if(-not $id.Success){return ''}
    $vendor=$id.Groups[1].Value.ToUpperInvariant()
    $product=[Convert]::ToInt32($id.Groups[2].Value,16)
    if($vendor -ne $profile.Manufacturer -or $product -ne $profile.Product){
        return ("This profile identifies {0}/{1:X4}, but the selected monitor reports {2}/{3:X4}. Applying it may make the display unusable. Continue only if this profile is intended for that monitor." -f $profile.Manufacturer,$profile.Product,$vendor,$product)
    }
    return ''
}
function Get-RegPath([string]$id) {"HKLM:\SYSTEM\CurrentControlSet\Enum\$id\Device Parameters\EDID_OVERRIDE"}
function Get-RegNative([string]$id) {"HKLM\SYSTEM\CurrentControlSet\Enum\$id\Device Parameters\EDID_OVERRIDE"}
function Save-Previous([string]$id) {
    $key=Get-RegPath $id;$safe=($id -replace '[^A-Za-z0-9_-]','_');$stamp=Get-Date -Format 'yyyyMMdd-HHmmss-fff'
    $file=Join-Path $script:DataRoot "$safe-$stamp.reg";$none=Join-Path $script:DataRoot "$safe-$stamp.none"
    if(Test-Path -LiteralPath $key){
        & reg.exe export (Get-RegNative $id) $file /y | Out-Null
        if($LASTEXITCODE -ne 0 -or -not(Test-Path $file)){throw 'Could not back up the existing override; nothing was changed.'}
        $s=[pscustomobject]@{InstanceId=$id;Backup=$file;HadOverride=$true}
    }else{Set-Content -LiteralPath $none -Value 'No previous override.' -Encoding ASCII;$s=[pscustomobject]@{InstanceId=$id;Backup=$none;HadOverride=$false}}
    $s | ConvertTo-Json | Set-Content -LiteralPath $script:LastPath -Encoding UTF8
    return $s
}
function Restore-Backup($s) {
    $key=Get-RegPath $s.InstanceId
    if(Test-Path -LiteralPath $key){Remove-Item -LiteralPath $key -Recurse -Force}
    if($s.HadOverride -and (Test-Path -LiteralPath $s.Backup)){
        & reg.exe import $s.Backup | Out-Null
        if($LASTEXITCODE -ne 0){throw 'Registry backup import failed.'}
    }
    Write-Log "Restored previous EDID override for $($s.InstanceId)"
}
function Restart-Monitor([string]$id) {
    $pn=Join-Path $env:SystemRoot 'System32\pnputil.exe'
    if(Test-Path $pn){$o=& $pn /restart-device "$id" 2>&1;if($LASTEXITCODE -eq 0){Write-Log "PnP restarted $id";return $true};Write-Log ("PnP restart failed: "+($o -join ' '))}
    try{Disable-PnpDevice -InstanceId $id -Confirm:$false -ErrorAction Stop;Start-Sleep -Milliseconds 700;Enable-PnpDevice -InstanceId $id -Confirm:$false -ErrorAction Stop;Write-Log "PowerShell PnP restarted $id";return $true}catch{Write-Log "Monitor restart unavailable: $($_.Exception.Message)";return $false}
}
function Invoke-Undo {
    $path=if(Test-Path $script:PendingPath){$script:PendingPath}elseif(Test-Path $script:LastPath){$script:LastPath}else{$null}
    if(-not $path){[System.Windows.Forms.MessageBox]::Show('No saved display backup is available.','Display Manager','OK','Information')|Out-Null;return}
    $s=Get-Content -LiteralPath $path -Raw | ConvertFrom-Json
    Restore-Backup $s
    [void](Restart-Monitor $s.InstanceId)
    Remove-Item $script:PendingPath,$script:LastPath -Force -ErrorAction SilentlyContinue
    [System.Windows.Forms.MessageBox]::Show('The saved monitor configuration has been restored.','Display Manager','OK','Information')|Out-Null
}
function Show-KeepDialog([string]$name) {
    $f=New-Object System.Windows.Forms.Form;$f.Text='Confirm display mode';$f.StartPosition='CenterScreen';$f.TopMost=$true;$f.FormBorderStyle='FixedDialog';$f.MaximizeBox=$false;$f.MinimizeBox=$false;$f.ClientSize=New-Object System.Drawing.Size(470,190);$f.BackColor=[System.Drawing.Color]::FromArgb(24,18,34);$f.ForeColor=[System.Drawing.Color]::White
    $l=New-Object System.Windows.Forms.Label;$l.SetBounds(18,16,430,86);$l.Font=New-Object System.Drawing.Font('Segoe UI',10);$f.Controls.Add($l)
    $k=New-Object System.Windows.Forms.Button;$k.Text='Keep changes';$k.SetBounds(220,135,112,34);$r=New-Object System.Windows.Forms.Button;$r.Text='Revert now';$r.SetBounds(342,135,108,34)
    foreach($b in @($k,$r)){$b.FlatStyle='Flat';$b.BackColor=[System.Drawing.Color]::FromArgb(63,39,92);$b.ForeColor=[System.Drawing.Color]::White;$f.Controls.Add($b)}
    $script:Keep=$false;$script:Left=20;$script:ClosingByAction=$false
    $k.Add_Click({$script:Keep=$true;$script:ClosingByAction=$true;$f.Close()});$r.Add_Click({$script:ClosingByAction=$true;$f.Close()})
    $t=New-Object System.Windows.Forms.Timer;$t.Interval=1000
    $update={$l.Text=("Applied {0}.{1}If the picture is correct, keep the changes. Otherwise they will revert automatically.{1}Automatic rollback in {2} seconds." -f $name,[Environment]::NewLine,$script:Left)}
    & $update;$t.Add_Tick({$script:Left--;& $update;if($script:Left -le 0){$script:ClosingByAction=$true;$f.Close()}})
    $f.Add_FormClosing({if(-not $script:ClosingByAction){$script:Keep=$false}})
    $t.Start();[void]$f.ShowDialog();$t.Stop();$t.Dispose()
    if($script:Keep){Remove-Item $script:PendingPath -Force -ErrorAction SilentlyContinue;Write-Log "User kept $name"}
    else{$s=Get-Content -LiteralPath $script:PendingPath -Raw|ConvertFrom-Json;Restore-Backup $s;[void](Restart-Monitor $s.InstanceId);Remove-Item $script:PendingPath,$script:LastPath -Force -ErrorAction SilentlyContinue;[System.Windows.Forms.MessageBox]::Show('Previous display configuration restored.','Display Manager','OK','Information')|Out-Null}
}
function Apply-Profile($monitor,$profile) {
    $s=Save-Previous $monitor.InstanceId
    $s | Add-Member NoteProperty Profile $profile.Name -Force
    $s | ConvertTo-Json | Set-Content -LiteralPath $script:PendingPath -Encoding UTF8
    try{
        $key=Get-RegPath $monitor.InstanceId;if(Test-Path $key){Remove-Item $key -Recurse -Force};New-Item -Path $key -Force|Out-Null
        for($n=0;$n -lt $profile.Blocks;$n++){[byte[]]$blk=$profile.Bytes[($n*128)..($n*128+127)];New-ItemProperty -LiteralPath $key -Name ([string]$n) -PropertyType Binary -Value $blk -Force|Out-Null}
        Write-Log "Applied $($profile.Name) ($($profile.Blocks) blocks) to $($monitor.InstanceId)"
        if(-not(Restart-Monitor $monitor.InstanceId)){[System.Windows.Forms.MessageBox]::Show('The override was written, but Windows could not restart this monitor automatically. Reboot to apply it; the saved backup is retained.','Display Manager','OK','Warning')|Out-Null}
        Show-KeepDialog $profile.Name
    }catch{try{Restore-Backup $s}catch{Write-Log "Emergency restore failed: $($_.Exception.Message)"};Remove-Item $script:PendingPath,$script:LastPath -Force -ErrorAction SilentlyContinue;throw}
}
if($ValidateProfiles){
    $valid=@(Get-Profiles)
    if($valid.Count -lt 4){throw "Expected the four bundled XG270 profiles; found $($valid.Count)."}
    foreach($profile in $valid){if($profile.Manufacturer -ne 'VSC' -or $profile.Product -ne 0xF638){throw ("Unexpected monitor identity in {0}: {1}/{2:X4}." -f $profile.Name,$profile.Manufacturer,$profile.Product)}}
    $hyyote=$valid | Where-Object {$_.Name -like '*hyyote*'} | Select-Object -First 1
    if(-not $hyyote){throw 'The Hyyote DisplayID profile was not discovered.'}
    if(-not ($hyyote.Timings -match '1920x1080 @ 240\.000 Hz')){throw 'The Hyyote profile did not decode to 1920x1080 at exactly 240.000 Hz.'}
    if(-not ($hyyote.Timings -match 'DisplayID Type VII')){throw 'The Hyyote DisplayID Type VII extension was not decoded.'}
    $same=[pscustomobject]@{InstanceId='DISPLAY\VSCF638\00000000'}
    $other=[pscustomobject]@{InstanceId='DISPLAY\DEL1234\00000000'}
    if(Get-ProfileMismatch $same $hyyote){throw 'Monitor identity matching rejected the matching XG270 profile.'}
    if(-not (Get-ProfileMismatch $other $hyyote)){throw 'Monitor identity matching failed to flag a different monitor.'}
    $testDir=Join-Path $env:TEMP ('CuteDisplayManager-' + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $testDir -Force | Out-Null
    try {
        $hex=@($hyyote.Bytes | ForEach-Object {$_.ToString('X2')})
        $txt=Join-Path $testDir 'profile.txt';$csv=Join-Path $testDir 'profile.csv'
        $inf=Join-Path $testDir 'profile.inf';$dat=Join-Path $testDir 'profile.dat'
        [IO.File]::WriteAllText($txt,($hex -join ' '))
        [IO.File]::WriteAllText($csv,($hex -join ','))
        [IO.File]::WriteAllBytes($dat,$hyyote.Bytes)
        $half=[int][Math]::Floor($hex.Count/2)
        $first=($hex[0..($half-1)] -join ',');$second=($hex[$half..($hex.Count-1)] -join ',')
        $infText='[Version]'+[Environment]::NewLine+'[Device]'+[Environment]::NewLine+
            'HKR,EDID_OVERRIDE,0,0x00000001,'+$first+','+[char]92+[Environment]::NewLine+'  '+$second
        [IO.File]::WriteAllText($inf,$infText)
        foreach($testPath in @($txt,$csv,$inf,$dat)){
            $parsed=Read-Profile $testPath
            if($parsed.Length -ne $hyyote.Length -or (Compare-Object $hyyote.Bytes $parsed.Bytes).Count -gt 0){
                throw ("Profile parser did not preserve the bytes for {0}." -f [IO.Path]::GetExtension($testPath))
            }
        }
    } finally { Remove-Item $testDir -Recurse -Force -ErrorAction SilentlyContinue }
    foreach($p in $valid){Write-Output ("VALID {0}: {1} block(s), {2} byte(s)" -f $p.Name,$p.Blocks,$p.Length);$p.Timings | ForEach-Object {Write-Output $_}}
    exit 0
}
$principal=New-Object System.Security.Principal.WindowsPrincipal([System.Security.Principal.WindowsIdentity]::GetCurrent())
if(-not $SelfTest -and -not $principal.IsInRole([System.Security.Principal.WindowsBuiltInRole]::Administrator)){
    $elevatedArgs='-NoProfile -ExecutionPolicy Bypass -File "'+$PSCommandPath+'"'
    if($Undo){$elevatedArgs+=' -Undo'}
    Start-Process powershell.exe -Verb RunAs -ArgumentList $elevatedArgs
    exit 0
}
if($Undo){Invoke-Undo;exit 0}
if(-not $SelfTest -and (Test-Path $script:PendingPath)){$p=Get-Content $script:PendingPath -Raw|ConvertFrom-Json;if([System.Windows.Forms.MessageBox]::Show("An unconfirmed change for $($p.InstanceId) is pending. Restore it now?",'Pending rollback','YesNo','Warning') -eq 'Yes'){Invoke-Undo}}
$script:Profiles=@(Get-Profiles);$script:Monitors=@(Get-Monitors)
$form=New-Object System.Windows.Forms.Form;$form.Text='CuteTool Native Display Manager';$form.StartPosition='CenterScreen';$form.Size=New-Object System.Drawing.Size(760,520);$form.MinimumSize=New-Object System.Drawing.Size(680,460);$form.BackColor=[System.Drawing.Color]::FromArgb(24,18,34);$form.ForeColor=[System.Drawing.Color]::White
$head=New-Object System.Windows.Forms.Label;$head.Text='DISPLAY PROFILES';$head.Font=New-Object System.Drawing.Font('Segoe UI',15,[System.Drawing.FontStyle]::Bold);$head.SetBounds(20,16,700,34);$form.Controls.Add($head)
$hint=New-Object System.Windows.Forms.Label;$hint.Text='Import EDID / DisplayID profiles directly. Every apply backs up the current monitor override and automatically reverts unless confirmed.';$hint.SetBounds(22,54,700,42);$form.Controls.Add($hint)
$ml=New-Object System.Windows.Forms.Label;$ml.Text='Monitor';$ml.SetBounds(22,112,120,22);$form.Controls.Add($ml)
$mb=New-Object System.Windows.Forms.ComboBox;$mb.DropDownStyle='DropDownList';$mb.SetBounds(22,136,700,30);$mb.Anchor='Top,Left,Right';$form.Controls.Add($mb)
$pl=New-Object System.Windows.Forms.Label;$pl.Text='Profile';$pl.SetBounds(22,184,120,22);$form.Controls.Add($pl)
$pb=New-Object System.Windows.Forms.ComboBox;$pb.DropDownStyle='DropDownList';$pb.SetBounds(22,208,700,30);$pb.Anchor='Top,Left,Right';$form.Controls.Add($pb)
$details=New-Object System.Windows.Forms.TextBox;$details.Multiline=$true;$details.ReadOnly=$true;$details.ScrollBars='Vertical';$details.SetBounds(22,254,700,130);$details.Anchor='Top,Bottom,Left,Right';$details.BackColor=[System.Drawing.Color]::FromArgb(36,29,48);$details.ForeColor=[System.Drawing.Color]::White;$form.Controls.Add($details)
$status=New-Object System.Windows.Forms.Label;$status.SetBounds(22,394,700,26);$status.Anchor='Bottom,Left,Right';$form.Controls.Add($status)
$refresh=New-Object System.Windows.Forms.Button;$refresh.Text='Refresh';$refresh.SetBounds(22,430,100,34);$refresh.Anchor='Bottom,Left';$form.Controls.Add($refresh)
$undoBtn=New-Object System.Windows.Forms.Button;$undoBtn.Text='Restore backup';$undoBtn.SetBounds(132,430,140,34);$undoBtn.Anchor='Bottom,Left';$form.Controls.Add($undoBtn)
$openFolder=New-Object System.Windows.Forms.Button;$openFolder.Text='Open profile folder';$openFolder.SetBounds(282,430,150,34);$openFolder.Anchor='Bottom,Left';$form.Controls.Add($openFolder)
$apply=New-Object System.Windows.Forms.Button;$apply.Text='Apply profile';$apply.SetBounds(592,430,130,34);$apply.Anchor='Bottom,Right';$form.Controls.Add($apply)
function Fill-Lists {
    $mb.Items.Clear();foreach($m in $script:Monitors){[void]$mb.Items.Add(("{0} [{1}]" -f $m.Name,$m.InstanceId))};if($mb.Items.Count){$mb.SelectedIndex=0}
    $pb.Items.Clear();foreach($p in $script:Profiles){[void]$pb.Items.Add(("{0} ({1} blocks, {2} bytes)" -f $p.Name,$p.Blocks,$p.Length))};if($pb.Items.Count){$pb.SelectedIndex=0}
    $status.Text=("{0} monitor(s) · {1} valid profile(s)." -f $script:Monitors.Count,$script:Profiles.Count)
    if(-not $script:Profiles.Count){$details.Text="No valid profiles found. Searched:"+[Environment]::NewLine+((Get-ProfileFolders)-join [Environment]::NewLine)}
}
$pb.Add_SelectedIndexChanged({if($pb.SelectedIndex -ge 0){$p=$script:Profiles[$pb.SelectedIndex];$details.Text=[string]::Join([Environment]::NewLine,@("File: $($p.Path)","Blocks: $($p.Blocks) including CTA / DisplayID extensions","Manufacturer: $($p.Manufacturer)","Product code: $($p.Product)","Size: $($p.Length) bytes","Timing modes:") + @($p.Timings) + @("All block checksums and extension counts passed."))}})
$refresh.Add_Click({$script:Profiles=@(Get-Profiles);$script:Monitors=@(Get-Monitors);Fill-Lists})
$undoBtn.Add_Click({Invoke-Undo})
$openFolder.Add_Click({$folders=@(Get-ProfileFolders);if($folders.Count -gt 0){Start-Process explorer.exe -ArgumentList ('"{0}"' -f $folders[0])}else{$p=Join-Path $env:PUBLIC 'Desktop\CuteOS Manual\CRU';New-Item -ItemType Directory -Path $p -Force|Out-Null;Start-Process explorer.exe -ArgumentList ('"{0}"' -f $p)}})
$apply.Add_Click({
    if($mb.SelectedIndex -lt 0){[System.Windows.Forms.MessageBox]::Show('Connect or enable a monitor first.','No monitor','OK','Warning')|Out-Null;return}
    if($pb.SelectedIndex -lt 0){[System.Windows.Forms.MessageBox]::Show('Place profiles in CuteOS Manual\CRU first.','No profile','OK','Warning')|Out-Null;return}
    $m=$script:Monitors[$mb.SelectedIndex];$p=$script:Profiles[$pb.SelectedIndex]
    $mismatch=Get-ProfileMismatch $m $p
    if($mismatch -and [System.Windows.Forms.MessageBox]::Show($mismatch,'Monitor/profile mismatch','YesNo','Warning') -ne 'Yes'){return}
    if([System.Windows.Forms.MessageBox]::Show(("Apply {0} to {1}?{2}{2}Your current override will be backed up. If the picture is wrong, it reverts after 20 seconds." -f $p.Name,$m.Name,[Environment]::NewLine),'Apply display profile','YesNo','Warning') -ne 'Yes'){return}
    try{$apply.Enabled=$false;Apply-Profile $m $p;$status.Text='Profile operation finished.'}catch{[System.Windows.Forms.MessageBox]::Show($_.Exception.Message,'Display Manager error','OK','Error')|Out-Null}finally{$apply.Enabled=$true}
})
Fill-Lists
if($SelfTest){
    # CI: the window must be fully built (every control created and filled) without being shown
    if($form.Controls.Count -lt 1){throw 'Display Manager built an empty window.'}
    if($script:Profiles.Count -lt 4){throw ("Display Manager found {0} profile(s); expected the four bundled XG270 profiles." -f $script:Profiles.Count)}
    Write-Output ("SELFTEST OK: {0} control(s), {1} monitor(s), {2} profile(s)" -f $form.Controls.Count,$script:Monitors.Count,$script:Profiles.Count)
    $form.Dispose();exit 0
}
[void]$form.ShowDialog()
