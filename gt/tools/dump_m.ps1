
param([string]$Asm,[string]$TypeName,[string]$Method)
# 别用 C:\Windows\Temp 下的副本：提权会话里从任何可写目录加载 DLL 都是劫持面
Add-Type -Path (Join-Path $PSScriptRoot 'lib\Mono.Cecil.dll')
$asm = [Mono.Cecil.AssemblyDefinition]::ReadAssembly($Asm)
$global:ALL = New-Object System.Collections.ArrayList
function Add-T($t) {
  [void]$global:ALL.Add($t)
  foreach ($n in $t.NestedTypes) { Add-T $n }
}
foreach ($t in $asm.MainModule.Types) { Add-T $t }
$ty = $global:ALL | Where-Object { $_.Name -eq $TypeName } | Select-Object -First 1
if (-not $ty) { Write-Output "no type; have:"; $global:ALL | Where-Object { $_.Name -like "*Arrange*" } | ForEach-Object { Write-Output ("  " + $_.FullName) }; exit 1 }
Write-Output ("TYPE " + $ty.FullName)
$ms = @($ty.Methods | Where-Object { $_.Name -like $Method })
foreach ($m in $ms) {
  Write-Output ("### " + $m.Name + " (" + $m.Body.Instructions.Count + " ins)")
  foreach ($i in $m.Body.Instructions) { Write-Output ("  [" + $i.Offset.ToString('X4') + "] " + $i.OpCode + " " + $i.Operand) }
}
