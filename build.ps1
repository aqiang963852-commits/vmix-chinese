# 构建 vMix插件式汉化.exe（免安装、单文件）与回归自检 exe
# 用法：powershell -NoProfile -ExecutionPolicy Bypass -File build.ps1
# 载荷全部在 pack\ 下；本脚本纯 ASCII（中文文件名用 [char] 拼，避免存档编码问题）
param([string]$Out = "")
$ErrorActionPreference = 'Stop'
$here  = $PSScriptRoot
$pack  = Join-Path $here 'pack'
$stage = Join-Path $here 'out\stage'
$csc   = 'C:\Windows\Microsoft.NET\Framework\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) { throw "找不到 csc: $csc" }

# 'vMix' + 插件式汉化
$name = 'vMix' + [char]0x63D2 + [char]0x4EF6 + [char]0x5F0F + [char]0x6C49 + [char]0x5316 + '.exe'
if ([string]::IsNullOrEmpty($Out)) { $Out = Join-Path $here ('dist\' + $name) }
# csc 生成 Win32 资源时要在输出目录写临时文件：目录不存在会报 CS1567
$outDir = Split-Path $Out
if (-not (Test-Path $outDir)) { New-Item -ItemType Directory -Path $outDir -Force | Out-Null }

# csc /resource: 不吃非 ASCII 路径 —— 先拷到 out\stage\ 用 ASCII 文件名
if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
New-Item -ItemType Directory -Path $stage -Force | Out-Null

$map = @(
    @('vmix\datasources\ZhUiDataSource.dll', 'p.dll',        'payload_dll'),
    @('vmix\languages\zh-ext.txt',           'p-ext.txt',    'payload_zhext'),
    @('vmix\languages\zh-override.txt',      'p-ovr.txt',    'payload_zhoverride'),
    @('vmix\languages\zh-msg.txt',           'p-msg.txt',    'payload_zhmsg'),
    @('vmix\languages\zh.txt',               'p-zh.txt',     'payload_zhtxt'),
    @('vmix\bin\vmixzh-conf.exe',            'p-conf.exe',   'payload_conf'),
    @('vmix\plugin-abi.txt',                 'p-abi.txt',    'payload_abi'),
    @('readme.txt',                          'p-readme.txt', 'payload_readme'),
    @('gt\GT\GTDesigner.exe',                'p-gtexe.bin',  'payload_gtexe'),
    @('gt\GT\GraphicsUI.dll',                'p-gtui.dll',   'payload_gtui'),
    @('gtpatch\GTZhPatch.exe',               'p-gtpatch.exe','payload_gtpatch')
)

$gtPair = @('gt\GT\GTDesigner.exe', 'gt\GT\GraphicsUI.dll')
$gtHave = 0
foreach ($g in $gtPair) { if (Test-Path (Join-Path $pack $g)) { $gtHave++ } }
if ($gtHave -eq 1) { throw ("GT 载荷不完整：pack\gt\GT\ 下 GTDesigner.exe 与 GraphicsUI.dll 要同时存在，或同时不存在") }

$res = @()
$rows = New-Object System.Collections.ArrayList
[void]$rows.Add('# 本次构建内嵌的载荷（哈希现算，别手抄）')
foreach ($m in $map) {
    $s = Join-Path $pack $m[0]
    if (-not (Test-Path $s)) {
        # GT 两个文件来自 vMix 原厂文件修改，版权原因不入库：缺了就出「不含 GT」的版本
        if ($m[0].StartsWith('gt\')) { [void]$rows.Add(("{0,-34} {1}" -f $m[0], '(未提供，跳过)')); continue }
        throw ("缺少载荷：" + $m[0])
    }
    $d = Join-Path $stage $m[1]
    Copy-Item $s $d -Force
    $res += ("/resource:{0},{1}" -f $d, $m[2])
    [void]$rows.Add(("{0,-34} {1,8}  {2}" -f $m[0], (Get-Item $d).Length, (Get-FileHash $d -Algorithm SHA256).Hash.Substring(0, 12)))
}

$common = @('/nologo', '/platform:anycpu', '/optimize+',
            '/r:System.dll', '/r:System.Core.dll')
$sources = @((Join-Path $here 'src\SetupCore.cs'), (Join-Path $here 'src\GuiTool.cs'), (Join-Path $here 'src\Version.cs'))

& $csc (@('/target:winexe', "/win32manifest:$(Join-Path $here 'src\app.manifest')", "/out:$Out",
          '/r:System.Windows.Forms.dll', '/r:System.Drawing.dll') + $common + $res + $sources)
if ($LASTEXITCODE -ne 0) { throw "csc failed: $LASTEXITCODE" }

# 回归自检（假 vMix 目录跑 安装 → 再安装 → 卸载）
$test = Join-Path $here 'out\selftest.exe'
& $csc (@('/target:exe', "/out:$test") + $common + $res +
        @((Join-Path $here 'src\SetupCore.cs'), (Join-Path $here 'tests\SelfTest.cs')))
if ($LASTEXITCODE -ne 0) { throw "csc failed (selftest): $LASTEXITCODE" }

$fi = Get-Item $Out
$sha = (Get-FileHash $Out -Algorithm SHA256).Hash
[void]$rows.Add('')
[void]$rows.Add(("EXE {0}  bytes={1}  sha256={2}" -f $fi.Name, $fi.Length, $sha.Substring(0, 12)))
[IO.File]::WriteAllLines((Join-Path $here 'out\manifest.txt'), $rows, (New-Object Text.UTF8Encoding($false)))
Write-Host ''
Write-Host ("OUT  " + $fi.FullName)
Write-Host ("     {0} bytes  sha256={1}" -f $fi.Length, $sha.Substring(0, 12))
Write-Host  "TEST $test"
