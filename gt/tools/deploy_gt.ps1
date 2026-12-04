# deploy_gt.ps1 - copy the patched GTDesigner.exe / GraphicsUI.dll into vMix's GT folder
# run elevated:  Start-Process powershell -Verb RunAs -ArgumentList '-NoProfile','-ExecutionPolicy','Bypass','-File','<path>\tools\deploy_gt.ps1' -Wait
# rollback: copy *.bak back (see 说明.md section 19)
param([string]$Dir = 'C:\Program Files (x86)\vMix\GT')
$ErrorActionPreference = 'Stop'
$src = Join-Path (Split-Path $PSScriptRoot -Parent) 'GT'
$dir = $Dir
# 日志别写 %TEMP%：提权进程往用户可写的固定名写文件 = 预放 junction 就能截断任意文件。
# ProgramData\vMixZh 只有管理员能建，名字也不可预测到具体文件。
$logDir = Join-Path $env:ProgramData 'vMixZh'
if (-not (Test-Path -LiteralPath $logDir)) { New-Item -ItemType Directory -Path $logDir -Force | Out-Null }
$log = Join-Path $logDir 'deploy_gt.log'
if ([System.IO.File]::Exists($log) -and ([System.IO.File]::GetAttributes($log) -band [System.IO.FileAttributes]::ReparsePoint)) {
  throw "日志路径是重解析点，拒绝写入：$log"
}
Set-Content -Path $log -Value ('deploy ' + (Get-Date -Format 'yyyy-MM-dd HH:mm:ss')) -Encoding UTF8
# 盲拷贝保护：只认真正的 GT 目录
if (-not (Test-Path -LiteralPath (Join-Path $dir 'GraphicsEngine.dll'))) { throw "不是 GT 目录（缺 GraphicsEngine.dll）：$dir" }
# 约定：只请求关闭窗口，不 kill —— 强杀 GT 会丢掉用户没保存的字幕。
# 关不掉就让用户自己关，超时直接失败退出，不做任何强制结束。
$procs = @(Get-Process GTDesigner -ErrorAction SilentlyContinue)
foreach ($p in $procs) { if ($p.MainWindowHandle -ne 0) { [void]$p.CloseMainWindow() } }
if ($procs.Count -gt 0) {
  $deadline = (Get-Date).AddSeconds(10)
  while ((Get-Date) -lt $deadline -and @(Get-Process GTDesigner -ErrorAction SilentlyContinue).Count -gt 0) {
    Start-Sleep -Milliseconds 300
  }
  if (@(Get-Process GTDesigner -ErrorAction SilentlyContinue).Count -gt 0) {
    Add-Content -Path $log -Value 'ERROR GTDesigner 仍在运行（已请求关闭并等待 10 秒），请手动关闭后重试；本次未写入任何文件' -Encoding UTF8
    Get-Content -Path $log
    exit 1
  }
}
foreach ($p in @(@('GTDesigner.exe','GTDesigner.exe'), @('GraphicsUI.dll','GraphicsUI.dll'))) {
  $s = Join-Path $src $p[0]
  $d = Join-Path $dir $p[1]
  $bak = $d + '.bak'
  if (-not (Test-Path -LiteralPath $bak)) { Copy-Item -LiteralPath $d -Destination $bak }
  Copy-Item -LiteralPath $s -Destination $d -Force
  $len = (Get-Item -LiteralPath $d).Length
  $hash = (Get-FileHash -LiteralPath $d -Algorithm MD5).Hash
  Add-Content -Path $log -Value ($p[1] + ' ' + $len + ' ' + $hash) -Encoding UTF8
}
Add-Content -Path $log -Value 'done' -Encoding UTF8
Get-Content -Path $log
