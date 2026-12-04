param([int]$x,[int]$y,[switch]$ctrl,[switch]$right)
Add-Type -Namespace W -Name U -MemberDefinition @'
[DllImport("user32.dll")] public static extern bool SetCursorPos(int X, int Y);
[DllImport("user32.dll")] public static extern void mouse_event(uint dwFlags, uint dx, uint dy, uint dwData, System.IntPtr dwExtraInfo);
[DllImport("user32.dll")] public static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, System.IntPtr dwExtraInfo);
'@
[W.U]::SetCursorPos($x,$y) | Out-Null
Start-Sleep -Milliseconds 150
if ($ctrl) { [W.U]::keybd_event(0x11,0,0,[System.IntPtr]::Zero); Start-Sleep -Milliseconds 80 }
if ($right) { [W.U]::mouse_event(0x0008,0,0,0,[System.IntPtr]::Zero); Start-Sleep -Milliseconds 80; [W.U]::mouse_event(0x0010,0,0,0,[System.IntPtr]::Zero) }
else { [W.U]::mouse_event(0x0002,0,0,0,[System.IntPtr]::Zero); Start-Sleep -Milliseconds 80; [W.U]::mouse_event(0x0004,0,0,0,[System.IntPtr]::Zero) }
if ($ctrl) { Start-Sleep -Milliseconds 80; [W.U]::keybd_event(0x11,0,2,[System.IntPtr]::Zero) }
Write-Output ("click " + $x + "," + $y + " ctrl=" + $ctrl + " right=" + $right)
