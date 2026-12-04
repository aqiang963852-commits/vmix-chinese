# 验证 GTZhPatch.exe：原版 -> 本版产物；旧版 v1.0 -> 自动升级；幂等
param([string]$Exe = (Join-Path (Split-Path $PSScriptRoot -Parent) 'dist\GTZhPatch.exe'))
$ErrorActionPreference='Stop'
$repo = Split-Path $PSScriptRoot -Parent
$ORIG_EXE='C31F044F3F657D2D2E1621BFD83A2A7D822FD6D8943465908E9FA290F9AD8FF1'
$ORIG_DLL='5711817E0C13F888A35A0FC8B347C9AA0C374984C455002B19DFA7FDAB4AA798'
$NEW_EXE ='079EF4F0EB8095880BAA47206BE94D4C27317B9F4FFA4CAEA3E21DA6C0B3527A'
$NEW_DLL ='50896C1F050B858A8E9073E23FB523B3912F53A7C68292D2B4CC4F7374D8353D'
$fail = 0
function Get-Sha($p){ (Get-FileHash $p -Algorithm SHA256).Hash }
function Case($name,$dir,$expect){
  $o = & $Exe --check --gt $dir
  $c = ($o | Where-Object { $_ -like '##STATE *' }) -replace '##STATE ',''
  Write-Output ("[{0}] {1}: check STATE={2} (expect {3})" -f ($(if($c -eq $expect){'OK'}else{'FAIL'})), $name, $c, $expect)
  if($c -ne $expect){ $script:fail++ }
}
function Fresh($name){
  $d = Join-Path $env:TEMP ('gtzh-test-' + $name)
  # 不在这里删目录：开发期删除一律走共享 _trash（见 docs\开发说明.md 第三十三节）。
  # 同一 CASE 重跑时 Copy-Item 会直接覆盖旧文件，残留的只可能是本测试自己建的两个文件，
  # 名称用 gtzh- 前缀，产品自带的 prune_stale_workdirs() 会在超期后回收。
  New-Item -ItemType Directory $d | Out-Null
  Copy-Item (Join-Path $repo 'GT\GTDesigner.exe.orig') (Join-Path $d 'GTDesigner.exe')
  Copy-Item (Join-Path $repo 'GT\GraphicsUI.dll.orig') (Join-Path $d 'GraphicsUI.dll')
  return $d
}

Write-Output '--- 1. 原版目录：check=original，apply 后应为 v1.1 产物 ---'
$a = Fresh 'orig'
Case '原版' $a 'original'
$out = & $Exe --apply --gt $a
Write-Output ($out | Select-Object -Last 6)
$ha = Get-Sha (Join-Path $a 'GTDesigner.exe'); $hd = Get-Sha (Join-Path $a 'GraphicsUI.dll')
Write-Output ("[{0}] apply 产物 exe={1}" -f ($(if($ha -eq $NEW_EXE){'OK'}else{'FAIL'})), $ha)
Write-Output ("[{0}] apply 产物 dll={1}" -f ($(if($hd -eq $NEW_DLL){'OK'}else{'FAIL'})), $hd)
if($ha -ne $NEW_EXE -or $hd -ne $NEW_DLL){ $fail++ }

Write-Output '--- 2. 幂等：再 apply 一次应跳过、字节不变 ---'
$out2 = & $Exe --apply --gt $a
Write-Output ($out2 | Select-Object -Last 4)
Case '已打补丁' $a 'patched'
if((Get-Sha (Join-Path $a 'GTDesigner.exe')) -ne $NEW_EXE){ Write-Output '[FAIL] 二次 apply 改了文件'; $fail++ }

Write-Output '--- 3. 旧版 v1.0 + .bak：check=legacy，apply 升级到 v1.1 ---'
if(-not (Test-Path (Join-Path $repo 'GT\GTDesigner.exe.zhprev'))){
  Write-Output '[SKIP] 仓库不含 vMix 的任何二进制；缺 GT\GTDesigner.exe.zhprev（v1.0 产物），跳过旧版升级用例'
}else{
$b = Fresh 'legacy'
Copy-Item (Join-Path $b 'GTDesigner.exe') (Join-Path $b 'GTDesigner.exe.bak')
Copy-Item (Join-Path $b 'GraphicsUI.dll') (Join-Path $b 'GraphicsUI.dll.bak')
Copy-Item (Join-Path $repo 'GT\GTDesigner.exe.zhprev') (Join-Path $b 'GTDesigner.exe')
Copy-Item (Join-Path $repo 'GT\GraphicsUI.dll') (Join-Path $b 'GraphicsUI.dll')
if((Get-Sha (Join-Path $b 'GTDesigner.exe')) -notlike '38B2C125*'){ Write-Output '[FAIL] 旧版样本不是 v1.0'; $fail++ }
Case '旧版 v1.0' $b 'legacy'
$out3 = & $Exe --apply --gt $b
Write-Output ($out3 | Select-Object -Last 6)
$hb = Get-Sha (Join-Path $b 'GTDesigner.exe')
Write-Output ("[{0}] 升级后 exe={1}" -f ($(if($hb -eq $NEW_EXE){'OK'}else{'FAIL'})), $hb)
if($hb -ne $NEW_EXE){ $fail++ }

Write-Output '--- 4. 旧版但无备份：应 exit 3 且不改文件 ---'
$c = Fresh 'legacy-nobak'
Copy-Item (Join-Path $repo 'GT\GTDesigner.exe.zhprev') (Join-Path $c 'GTDesigner.exe')
Copy-Item (Join-Path $repo 'GT\GraphicsUI.dll') (Join-Path $c 'GraphicsUI.dll')
& $Exe --apply --gt $c | Out-Null
$code = $LASTEXITCODE
Write-Output ("[{0}] exit={1} (expect 3)" -f ($(if($code -eq 3){'OK'}else{'FAIL'})), $code)
if($code -ne 3){ $fail++ }
if((Get-Sha (Join-Path $c 'GTDesigner.exe')) -notlike '38B2C125*'){ Write-Output '[FAIL] 无备份时改了文件'; $fail++ }
}

Write-Output ''
if($fail -eq 0){ Write-Output '[OK] GTZhPatch 全部用例通过' } else { Write-Output ("[FAIL] " + $fail + ' 个用例失败') }
exit $fail
