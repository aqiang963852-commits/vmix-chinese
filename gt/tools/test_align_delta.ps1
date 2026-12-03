$ErrorActionPreference='Stop'
$dir='C:\Program Files (x86)\vMix\GT'
foreach($f in Get-ChildItem $dir -Filter *.dll){
  try { [void][System.Reflection.Assembly]::Load([System.IO.File]::ReadAllBytes($f.FullName)) } catch { }
}
$asm=[System.Reflection.Assembly]::Load([System.IO.File]::ReadAllBytes((Join-Path $dir 'GTDesigner.exe')))
$t=$asm.GetType('GTDesigner.UIArrangeManager')
if(-not $t){ Write-Output 'TYPE NOT FOUND'; exit 1 }
$m=$t.GetMethod('GtAlignDelta',[System.Reflection.BindingFlags]'NonPublic,Static')
if(-not $m){ Write-Output 'METHOD NOT FOUND'; $t.GetMethods([System.Reflection.BindingFlags]'NonPublic,Static') | ForEach-Object { Write-Output ('  ' + $_.Name) }; exit 1 }
Write-Output ('sig: ' + $m.ToString())
function T([int]$mode,[single]$rx,[single]$ry,[single]$rw,[single]$rh,[single]$bx,[single]$by,[single]$bw,[single]$bh){
  $args=@([object]$mode,[object]$rx,[object]$ry,[object]$rw,[object]$rh,[object]$bx,[object]$by,[object]$bw,[object]$bh,[object][single]0,[object][single]0)
  [void]$m.Invoke($null,$args)
  Write-Output ('mode={0} dx={1} dy={2}' -f $mode,$args[9],$args[10])
}
# ref rect 100,100 400x400 ; obj 150,200 50x50
T 1 100 100 400 400 150 200 50 50
T 2 100 100 400 400 150 200 50 50
T 3 100 100 400 400 150 200 50 50
T 4 100 100 400 400 150 200 50 50
T 5 100 100 400 400 150 200 50 50
T 6 100 100 400 400 150 200 50 50
T 9 100 100 400 400 150 200 50 50
