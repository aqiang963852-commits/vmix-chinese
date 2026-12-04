param([int]$x1,[int]$y1,[int]$x2,[int]$y2,[int]$steps=24,[int]$ms=20)
Add-Type -Namespace W -Name U -MemberDefinition @'
[DllImport("user32.dll")] public static extern bool SetCursorPos(int X, int Y);
[DllImport("user32.dll")] public static extern void mouse_event(uint dwFlags, uint dx, uint dy, uint dwData, System.IntPtr dwExtraInfo);
'@
[W.U]::SetCursorPos($x1,$y1) | Out-Null
Start-Sleep -Milliseconds 150
[W.U]::mouse_event(0x0002,0,0,0,[System.IntPtr]::Zero)
Start-Sleep -Milliseconds 120
for ($i=1; $i -le $steps; $i++) {
  $t = $i / $steps
  [W.U]::SetCursorPos([int]($x1 + ($x2-$x1)*$t), [int]($y1 + ($y2-$y1)*$t)) | Out-Null
  Start-Sleep -Milliseconds $ms
}
Start-Sleep -Milliseconds 150
[W.U]::mouse_event(0x0004,0,0,0,[System.IntPtr]::Zero)
Write-Output ("drag " + $x1 + "," + $y1 + " -> " + $x2 + "," + $y2)
