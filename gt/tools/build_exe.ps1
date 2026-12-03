# 重新打包 GTZhPatch.exe（GT 升级或改了 patch_gt_il.py 之后用）
# 用法: powershell -ExecutionPolicy Bypass -File tools\build_exe.ps1
# 前置: pip install pyinstaller pythonnet
param(
    [string]$Python = 'python',
    [string]$OutDir = (Join-Path $PSScriptRoot '..\dist')
)
$repo = Split-Path $PSScriptRoot -Parent
& $Python -m PyInstaller --noconfirm --clean --onefile --name GTZhPatch `
    --distpath $OutDir --workpath (Join-Path $env:TEMP 'gtzh-build') --specpath $env:TEMP `
    --paths (Join-Path $repo 'tools') `
    --add-data "$repo\tools\lib\Mono.Cecil.dll;lib" `
    --add-data "$repo\tools\lib\Mono.Cecil.Rocks.dll;lib" `
    --hidden-import clr --hidden-import _cecil --hidden-import patch_gt_il --hidden-import patch_gui `
    --hidden-import mod_align --hidden-import mod_dock `
    --collect-all pythonnet `
    (Join-Path $repo 'tools\gtzh_patch.py')
