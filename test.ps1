# Checks the DPI table and night light encoding; does not touch the mouse or Windows settings.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName WindowsBase
[void][Reflection.Assembly]::Load([IO.File]::ReadAllBytes("$PSScriptRoot\OCP.exe"))
function Assert-Equal($actual, $expected) { if ("$actual" -ne "$expected") { throw "beklenen: $expected`ngelen:    $actual" } }

# Real capture from the protocol document: ids 2,0,1 = 3200,800,1600 with id 1 active.
[byte[]]$table = 1,3, 2,0x80,0x0C,0x80,0x0C,0,0, 0,0x20,3,0x20,3,0,0, 1,0x40,6,0x40,6,0,3
Assert-Equal ([RazerMouse]::ActiveDpi($table)) 1600
$out = [RazerMouse]::WithActiveDpi($table, 2000)
Assert-Equal $out.Length 38
Assert-Equal ([RazerMouse]::ActiveDpi($out)) 2000
Assert-Equal ($out[0..15] -join ',') ($table[0..15] -join ',')
Assert-Equal ((0..4 | ForEach-Object { $out[2 + $_ * 7] }) -join ',') '2,0,1,3,4'

foreach ($bad in @(@(1,3,2), @(9,1,1,0x20,3,0x20,3,0,0), @(1,6))) {
    $threw = $false
    try { [void][RazerMouse]::WithActiveDpi([byte[]]$bad, 800) } catch { $threw = $true }
    Assert-Equal $threw $true
}
Assert-Equal ((2000, 2410, 5, 99999 | ForEach-Object { [RazerMouse]::new().RoundDpi($_) }) -join ',') '2000,2400,100,14000'

# SteelSeries: codes and layout as in docs/protokoller.md; the chosen value joins the ones on the buttons.
Assert-Equal ([SteelSeriesMouse]::Command(800) -join ',') '45,4,0,9,18,23,38'
Assert-Equal ([SteelSeriesMouse]::Command(1600) -join ',') '45,4,1,9,18,23,38'
Assert-Equal ([SteelSeriesMouse]::Command(100) -join ',') '45,5,0,0,9,18,23,38'
Assert-Equal ([SteelSeriesMouse]::Command(300) -join ',') '45,5,0,3,9,18,23,38'
Assert-Equal ([SteelSeriesMouse]::Command(18000) -join ',') '45,5,4,9,18,23,38,214'
Assert-Equal ([SteelSeriesMouse]::new().RoundDpi(99999)) 18000
foreach ($bad in 0, 850, 18100) {
    $threw = $false
    try { [void][SteelSeriesMouse]::Command($bad) } catch { $threw = $true }
    Assert-Equal $threw $true
}

# Night light data captured from Windows 11 (switched off, strength never changed).
function Hex($text) { ,[byte[]]($text -split ' ' | ForEach-Object { [Convert]::ToByte($_, 16) }) }
$state = Hex '43 42 01 00 0A 02 01 00 2A 06 81 A9 C9 D5 06 2A 2B 0E 13 43 42 01 00 D0 0A 02 C6 14 D5 BA 97 C6 AD CF D2 EE 01 00 00 00 00'
$body = [NightLight]::Body($state)
Assert-Equal ([NightLight]::Wrap($body, 1790071937) -join ',') ($state -join ',')
Assert-Equal ([NightLight]::IsOn($body)) $false
$on = [NightLight]::WithOn($body, $true)
Assert-Equal ([NightLight]::IsOn($on)) $true
Assert-Equal ([NightLight]::Wrap($on, 0)[18]) 0x15
Assert-Equal ([NightLight]::WithOn($on, $false) -join ',') ($body -join ',')

$settings = [NightLight]::Body((Hex '43 42 01 00 0A 02 01 00 2A 06 BC A1 C2 B1 06 2A 2B 0E 15 43 42 01 00 CA 14 0E 15 00 CA 1E 0E 07 00 CA 32 00 CA 3C 00 00 00 00 00'))
Assert-Equal ([NightLight]::StrengthOf($settings)) 48
foreach ($percent in 0, 1, 50, 99, 100) {
    $changed = [NightLight]::WithStrength([NightLight]::WithStrength($settings, 30), $percent)
    Assert-Equal ([NightLight]::StrengthOf($changed)) $percent
    Assert-Equal $changed.Length ($settings.Length + 4)
}
# The preview flag goes last and does not stay behind; the time moves on even within one second.
$preview = [NightLight]::WithPreview($changed)
Assert-Equal (($preview | Select-Object -Last 4) -join ',') '194,70,1,0'
Assert-Equal ([NightLight]::WithStrength($preview, 100) -join ',') ($changed -join ',')
Assert-Equal ([NightLight]::TimeOf($state)) 1790071937
Assert-Equal ([NightLight]::Next(100, 100)) 101
Assert-Equal ([NightLight]::Next(100, 200)) 200
$threw = $false
try { [void][NightLight]::Body([byte[]](1..41)) } catch { $threw = $true }
Assert-Equal $threw $true

# Shortcuts: what a typed target opens, and which keys may be taken.
foreach ($pair in @('youtube.com','https://youtube.com'), @(' example.com:8080/a?b=1 ','https://example.com:8080/a?b=1'), @('localhost:3000','http://localhost:3000'),
    @('https://a.b','https://a.b'), @('notepad','notepad'), @('notepad.exe','notepad.exe'), @('ms-settings:sound','ms-settings:sound'), @('"C:\Program Files"','C:\Program Files')) {
    Assert-Equal ([Shortcuts]::Target($pair[0])) $pair[1]
}
$script = [Shortcuts]::Command("$PSScriptRoot\test.ps1")
Assert-Equal (Split-Path $script.FileName -Leaf) 'powershell.exe'
Assert-Equal (Test-Path $script.FileName) $true
Assert-Equal $script.Arguments "-ExecutionPolicy Bypass -File `"$PSScriptRoot\test.ps1`""
Assert-Equal $script.WorkingDirectory $PSScriptRoot
foreach ($plain in 'https://a.b/x.ps1', 'C:\yok.ps1', 'C:\Windows') { Assert-Equal ([Shortcuts]::Command($plain).FileName) $plain }
foreach ($free in @(0,0x70), @(0,0xAD), @(2,0x59), @(3,0x78), @(0,5)) { Assert-Equal ([Shortcuts]::Problem($free[0], $free[1])) '' }
foreach ($needed in @(0,0x41), @(4,0x41), @(0,0x0D), @(0,0x20), @(4,0x25)) { Assert-Equal ([bool][Shortcuts]::Problem($needed[0], $needed[1])) $true }
Assert-Equal ([Shortcuts]::Name(6, 0x70)) 'Ctrl + Shift + F1'

# Updates: the address that GitHub's "latest" page points to.
$page = 'https://github.com/Hssn2/OCP/releases'
foreach ($pair in @('/tag/v1.0.1','1.0.1'), @('/tag/v1.10.0','1.10.0'), @('/tag/v1.0.0',''), @('/tag/v0.9.9',''), @('/tag/v2-beta',''), @('','')) {
    Assert-Equal ([Update]::Newer($page + $pair[0], '1.0.0.0')) $pair[1]
}

# Modules: a saved layout survives, junk and unknown modules do not, new modules come last.
function Layout($saved) { ,[Modules]::Read($saved, [Modules]::Defaults()) }
Assert-Equal ([Modules]::Write((Layout ''))) 'Mouse:0:2:1;Keyboard:0:2:1;Shortcut:0:2:1;Screen:2:2:1;Sound:2:2:1;System:0:2:1;Network:2:2:1;Video:2:2:1;Chat:2:2:0'
Assert-Equal ([Modules]::Write((Layout 'Sound:0:4:0;Mouse:3:1:1;Sound:0:1:1;Eski:0:1:1;Screen:9:1:1;System:3:3:1;Shortcut:1:1:1;Network:0:5:1;Keyboard'))) 'Sound:0:4:0;Mouse:3:1:1;System:1:3:1;Shortcut:1:2:1;Keyboard:0:2:1;Screen:2:2:1;Network:2:2:1;Video:2:2:1;Chat:2:2:0'
# From before 1.6: two columns are four now, left and right stay where they were and 2 was both.
Assert-Equal ([Modules]::Write((Layout 'System:2:1;Chat:0:1;Shortcut:0:1;Mouse:1:1;Keyboard:1:1;Screen:1:1;Sound:1:1;Network:1:0;Video:0:1'))) 'System:0:4:1;Chat:0:2:1;Shortcut:0:2:1;Mouse:2:2:1;Keyboard:2:2:1;Screen:2:2:1;Sound:2:2:1;Network:2:2:0;Video:0:2:1'

# Dropping: Mouse and Keyboard on the left at 20 and 60, Screen on the right at 20.
function Drop($id, $column, $y) {
    $all = Layout ''
    $middles = New-Object 'Collections.Generic.Dictionary[Module,double]'
    foreach ($m in $all) { if ($m.Id -ne $id -and $m.Id -in 'Mouse','Keyboard','Screen') { $middles[$m] = $(if ($m.Id -eq 'Keyboard') { 60 } else { 20 }) } }
    ([Modules]::Move($all, $all.Find({ param($m) $m.Id -eq $id }), $column, $y, $middles, 4) | Where-Object { $_.Id -in 'Mouse','Keyboard','Screen','Sound' } | ForEach-Object { "$($_.Id)$($_.Column)" }) -join ' '
}
Assert-Equal (Drop 'Sound' 0 5) 'Sound0 Mouse0 Keyboard0 Screen2'
Assert-Equal (Drop 'Sound' 0 40) 'Mouse0 Sound0 Keyboard0 Screen2'
Assert-Equal (Drop 'Sound' 2 5) 'Mouse0 Keyboard0 Sound2 Screen2'
Assert-Equal (Drop 'Mouse' 2 90) 'Keyboard0 Screen2 Sound2 Mouse2'
Assert-Equal (Drop 'Sound' 1 5) 'Sound1 Mouse0 Keyboard0 Screen2' # over both halves

# Tiles: fills from the top, and a part that is too wide or too far right for the panel still fits.
function Place($columns) { ([Tiles]::Positions([Tuple[int,int][]]@([Tuple]::Create(0,2), [Tuple]::Create(2,1), [Tuple]::Create(1,2), [Tuple]::Create(3,1), [Tuple]::Create(0,4)), $columns, [Tiles]::WidthOf($columns), [Func[int,double,double]]{ param($i, $w) (30,50,20,10,5)[$i] }) | ForEach-Object { "$($_.X),$($_.Y),$($_.Width)" }) -join ' ' }
Assert-Equal (Place 4) '0,0,326 332,0,160 166,50,326 498,0,160 0,70,658'
Assert-Equal (Place 2) '0,0,326 166,30,160 0,80,326 166,100,160 0,110,326'

# Graphics card: processes on one engine add up, the busiest engine counts, a card without counters is unknown.
function Engines($values) { $list = New-Object 'Collections.Generic.List[Collections.Generic.KeyValuePair[string,double]]'; foreach ($k in $values.Keys) { $list.Add((New-Object 'Collections.Generic.KeyValuePair[string,double]' $k, $values[$k])) }; ,$list }
Assert-Equal ([SystemLoad]::Busiest((Engines @{ 'pid_1_luid_A_eng_0_engtype_3D' = 20; 'pid_2_luid_A_eng_0_engtype_3D' = 15; 'pid_1_luid_A_eng_2_engtype_VideoDecode' = 30 }))) 35
Assert-Equal ([double]::IsNaN([SystemLoad]::Busiest((Engines @{})))) $true

# Network: units, and only a real address is taken from the answer.
[Threading.Thread]::CurrentThread.CurrentCulture = [Globalization.CultureInfo]::InvariantCulture
Assert-Equal ((0, 51200, 1048576, 13002342 | ForEach-Object { [NetworkLoad]::Speed($_) }) -join ',') '0 KB/sn,50 KB/sn,1.0 MB/sn,12.4 MB/sn'
Assert-Equal ([NetworkLoad]::Amount(5GB)) '5.0 GB'
Assert-Equal ([NetworkLoad]::Amount(2TB)) '2.0 TB'
Assert-Equal ([NetworkLoad]::IpIn("fl=1`nip=203.0.113.7`nts=1")) '203.0.113.7'
foreach ($bad in '', "ip=<html>", "xip=1.2.3.4") {
    $threw = $false
    try { [void][NetworkLoad]::IpIn($bad) } catch { $threw = $true }
    Assert-Equal $threw $true
}
# Languages: every text of the panel is there, in all of them, with the same places to fill in.
$lines = [Lang]::Lines()
$known = @{}
foreach ($line in $lines) {
    Assert-Equal "$($line[0]): $($line.Count) $(@($line | Where-Object { $_ -eq '' }).Count) $($known.ContainsKey($line[0]))" "$($line[0]): $([Lang]::Codes.Count) 0 False"
    $known[$line[0]] = $true
    $places = $line | ForEach-Object { ([regex]::Matches($_, '\{\d\}') | ForEach-Object { $_.Value } | Sort-Object) -join '' }
    Assert-Equal "$($line[0]): $(@($places | Select-Object -Unique).Count)" "$($line[0]): 1"
}
$used = @([Modules]::Defaults() | ForEach-Object { $_.Name; $_.Items | ForEach-Object { $_.Name } })
foreach ($file in Get-ChildItem "$PSScriptRoot\*.cs") {
    $used += [regex]::Matches([IO.File]::ReadAllText($file.FullName), 'Lang\.T\("((?:[^"\\]|\\.)*)"') | ForEach-Object { [regex]::Unescape($_.Groups[1].Value) }
}
foreach ($file in 'Popup.xaml', 'Settings.xaml') {
    $used += [Lang]::InXaml.Matches([IO.File]::ReadAllText("$PSScriptRoot\$file")) | ForEach-Object { [Lang]::Plain($_.Groups[2].Value) } | Where-Object { $_ -match '\p{L}{2}' }
}
Assert-Equal (($used | Where-Object { -not $known.ContainsKey($_) }) -join ' / ') ''
Assert-Equal (($known.Keys | Where-Object { $used -cnotcontains $_ }) -join ' / ') ''
foreach ($pair in @('','tr','tr'), @('','fr','en'), @('ru','tr','ru'), @('xx','de','de')) { Assert-Equal ([Lang]::For($pair[0], $pair[1])) $pair[2] }

# Themes: the user's own colours stay as they were picked, the ones in between follow.
$own = [Theme]::Mixed([Modules]::Parse('101820'), [Modules]::Parse('000000'), [Modules]::Parse('FFFFFF'), [Modules]::Parse('FFCC00'))
Assert-Equal ('Back','Card','Text','Accent','OnAccent','Muted' | ForEach-Object { [Theme]::Hex($own[$_]) } | Out-String).Trim().Replace("`r`n", ' ') '101820 000000 FFFFFF FFCC00 000000 A5A5A5'

# Flying video: keeps its shape, stays inside the screen, grows from the nearest corner.
$screen = [Windows.Int32Rect]::new(-1920, 0, 1920, 1000)
Assert-Equal ([FlyingVideo]::Resized([Windows.Int32Rect]::new(-1908, 12, 320, 180), $screen, 50)) '-1908,12,960,540'
Assert-Equal ([FlyingVideo]::Resized([Windows.Int32Rect]::new(-332, 808, 320, 180), $screen, 50)) '-972,448,960,540'
Assert-Equal ([FlyingVideo]::Resized([Windows.Int32Rect]::new(-1908, 12, 180, 320), $screen, 80).Height) 1000
Assert-Equal ((0..3 | ForEach-Object { [FlyingVideo]::Cornered([Windows.Int32Rect]::new(5, 5, 320, 180), $screen, $_) }) -join ' ') '-1908,12,320,180 -332,12,320,180 -1908,808,320,180 -332,808,320,180'

# Local network: names from outside, the code, the broadcast address, then real connections between three computers.
Assert-Equal ('..\..\a.txt', 'C:/x/b.txt', 'CON.txt', 'a:b?.txt. ', '..' | ForEach-Object { [Lan]::SafeName($_) }) 'a.txt b.txt _CON.txt ab.txt dosya'
Assert-Equal ([Lan]::SafeName("fatura$([char]0x202E)fdp.exe")) 'faturafdp.exe'
Assert-Equal ([Lan]::SafeName('a' * 300 + '.pdf')).Length 104
Assert-Equal ([Lan]::Broadcast('192.168.10.7', '255.255.254.0')) '192.168.11.255'
[byte[]]$one = ,1 * 32; [byte[]]$two = ,2 * 32
Assert-Equal ([Lan]::Code('A', 'B', $one, $two) -match '^\d{3} \d{3}$') $true
Assert-Equal ([Lan]::Code('A', 'B', $one, $two) -eq [Lan]::Code('A', 'C', $one, $two)) $false
Assert-Equal ((' 192.168.1.20 ', '10.0.0.7:5000', '1', '300.1.1.1', '10.0.0.7:99999', 'ev-pc', '' | ForEach-Object { "$([Chat]::Address($_))" }) -join ',') '192.168.1.20:47815,10.0.0.7:5000,,,,,'
Assert-Equal ([Lan]::Short('7F3A91C24B0E' + 'A' * 52)) '7F3A-91C2-4B0E'
Assert-Equal (([Lan]::Neighbours('192.168.1.2', '255.255.255.252')) -join ' ') '192.168.1.1'
$around = [Lan]::Neighbours('10.1.2.3', '255.255.0.0')
Assert-Equal "$($around.Count) $($around[0]) $($around[252])" '253 10.1.2.1 10.1.2.254'
$own = "Software\OCP test $PID"
try {
    $pin = New-Object Pin "HKEY_CURRENT_USER\$own"
    Assert-Equal (('1234', '12345678', '123', '123456789', '12a4', '0000', '' | ForEach-Object { [Pin]::Good($_) }) -join ' ') 'True True False False False False False'
    Assert-Equal $pin.Exists $false
    $pin.Set('4821')
    Assert-Equal "$($pin.Exists) $($pin.Is('4821')) $($pin.Is('4822')) $($pin.Wait)" 'True True False 0'
    foreach ($i in 1..4) { [void]$pin.Is('0000') }
    Assert-Equal ($pin.Wait -gt 20 -and $pin.Wait -le 30) $true
    $pin.Remove()
    Assert-Equal "$($pin.Exists) $($pin.Wait)" 'False 0'
} finally { [Microsoft.Win32.Registry]::CurrentUser.DeleteSubKeyTree($own, $false) }
$loaded = [Lan].Assembly
[AppDomain]::CurrentDomain.add_AssemblyResolve([ResolveEventHandler] { param($s, $e) if ($e.Name -like 'OCP,*') { $loaded } })
$options = New-Object CodeDom.Compiler.CompilerParameters (,[string[]]("$PSScriptRoot\OCP.exe", 'System.dll', 'System.Core.dll')) # Add-Type does not take an exe
$options.GenerateInMemory = $true
$built = (New-Object Microsoft.CSharp.CSharpCodeProvider).CompileAssemblyFromFile($options, [string[]]("$PSScriptRoot\tests\lan.cs", "$PSScriptRoot\tests\logitech.cs"))
if ($built.Errors.HasErrors) { throw ($built.Errors -join "`n") }
[void]$built.CompiledAssembly
[LogitechTest]::Run()
$folder = Join-Path ([IO.Path]::GetTempPath()) "OCP test $PID"
try { [LanTest]::Run($folder) } finally { if (Test-Path $folder) { Remove-Item $folder -Recurse } }
'Tamam'

