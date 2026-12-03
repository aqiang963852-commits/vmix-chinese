# GTZhPatch.exe 接口（给安装器调用）

适配 GT 版本：**6.0.0.3**（vMix 自带 GT Designer）

## 命令

```
GTZhPatch.exe --check --gt "<vMix目录>\GT" [--log <日志>]
GTZhPatch.exe --apply --gt "<vMix目录>\GT" [--log <日志>]
GTZhPatch.exe --apply --exe <GTDesigner.exe> --dll <GraphicsUI.dll> [--log <日志>]   # 任意路径，便于对拍
```

`--check` 不写、也不删任何文件（包括不清理临时目录）。`--apply` 就地改写这两个文件：先留 `<文件>.bak`（只在目标确实是英文原版时建；已存在且指纹正确就不动，是半截的会重建），再写同目录 `*.tmp-*`、`fsync` 落盘后 `os.replace` 原子替换（断电或被占用不会留半截）。不写注册表、不联网、不设自启、不自己提权。

## 退出码

| 码 | 含义 |
|----|------|
| 0 | 成功（--apply 已打好；--check 结论为可打或已打过） |
| 1 | 其它错误 |
| 2 | 需要管理员权限（没有写权限）；文件被占用（WinError 32）也报 2，但日志会明确说「被占用」而不是「没权限」 |
| 3 | 版本不认识 —— 拒绝改写，一个字节都没写 |
| 4 | 找不到 GT 目录或缺少文件 |

## 安全与隐私（2026-12-02 加固）

- `--log` **拒绝符号链接/junction**：目标本身是链接时直接回落 stdout，绝不跟随写。原因是安装器会在提权进程里调用本工具，而日志常落在用户可写的 `%TEMP%` —— 同用户低权限进程预放一个链接就能借管理员的写权限截断任意文件。
- `--log` 先写同目录 `*.tmp-*` 再 `os.replace`，不直接截断目标。
- 日志里的本机路径脱敏：用户目录换成 `~`、临时目录换成 `%TEMP%`（`say()` 内 `_scrub()`）。错误信息里的 Program Files 路径保留，便于定位。
- 临时目录清理：只认 `gtzh-*`、只删 1 小时前的、**跳过目录 junction/符号链接**（`FILE_ATTRIBUTE_REPARSE_POINT`）。
- 半装状态可续装：两个文件里只要有一个还是原版、另一个已是本版产物，仍判为「可以继续装」（以前会 `exit 3` 永久锁死，只能手工还原）。
- 全流程零网络、零注册表、零子进程、零 `ctypes`；补丁本身只读原文件元数据、改 IL 字符串、写回。

## 日志（UTF-8，末尾固定几行）

```
##RESULT ok | ##RESULT fail: <一句话原因>
##STATE patched|original|unknown
##SHA256 GTDesigner.exe=<hex>        # 仅 --apply 成功时
##SHA256 GraphicsUI.dll=<hex>
```

## 指纹（只认这两对，其余一律 exit 3）

| 文件 | 原版 | 本版产物（v1.1） | 旧版产物（v1.0，可升级） |
|------|------|--------|--------|
| GTDesigner.exe | C31F044F…F9AD8FF1 | 079EF4F0…C0B3527A | 38B2C125…44C4E618 |
| GraphicsUI.dll | 5711817E…DAB4AA798 | 50896C1F…74D8353D | 50896C1F…74D8353D |

v1.1 的产物 = 汉化 + 两项改进（对齐改为选中对象彼此对齐、停靠贴边不再拉伸变形）。
v1.0 的产物只有汉化，对齐/停靠仍是原版行为 —— 遇到这种文件，--apply 会改用同目录的
GTDesigner.exe.bak / GraphicsUI.dll.bak（指纹须等于原版）重新生成；找不到备份则 exit 3。

完整 SHA256 见 `tools/gtzh_patch.py` 里的 `ORIG` / `PATCHED`。

## 幂等

已打过本版补丁再跑 `--apply`：直接返回 0 + `##STATE patched`，不二次改写。
装的是旧版 v1.0 时返回 `##STATE legacy`，`--apply` 会自动从备份升级。

## 运行环境注意

- GT Designer 正在运行时会锁定 exe，`--apply` 会返回 2；请先关闭 GT（安装器调用前关掉即可）。
- 单文件 exe，首次运行会把运行时解到 `%TEMP%\_MEIxxxx`，需要临时目录可写（普通用户环境默认即可）。
- 若临时目录不可写，或程序放在 OneDrive/网络位置导致 CLR 加载失败，会返回 1 并在日志里给出提示。
- **只用系统自带的 .NET Framework 4.8**（Win10/11 自带，与 vMix 28 同一运行时，目标机零额外安装）。
  工具链是 Python 3.8 + pythonnet 3.0.5 走 netfx；`patch_pair()` 开头显式
  `os.environ.setdefault('PYTHONNET_RUNTIME', 'netfx')`，否则装了 .NET 6/8 的机器上 clr_loader 会改走 coreclr。
- 无需预装 Python，也不再需要 .NET 6/8 运行时（v1.2 起）。安装包体积不变（仍 ~8.6MB）。
- .NET Framework 会把「网络位置」（UNC、被判定为远程的目录）上的程序集拒载，报 0x80131515；
  本仓库所在的 `Documents\deepseek-harness` 在本机就被判成远程，所以**构建与测试一律在 `C:\gtbuild` 下做**。

## 重新打包 GTZhPatch.exe（改了 patch_*.py / mod_*.py 之后必做）

```
# 工具链：C:\gtbuild\py38 = Python 3.8.10 便携 + pythonnet 3.0.5 + pyinstaller 6.22.3（netfx 通道）
C:\gtbuild\py38\python.exe -m PyInstaller --onefile --name GTZhPatch ^
  --paths tools --add-data "tools\lib\Mono.Cecil.dll;lib" ^
  --add-data "tools\lib\Mono.Cecil.Rocks.dll;lib" ^
  --hidden-import clr --hidden-import _cecil --hidden-import patch_gt_il ^
  --hidden-import patch_gui --hidden-import mod_align --hidden-import mod_dock ^
  --collect-all pythonnet tools\gtzh_patch.py
# 打包本身可以在仓库里跑（12-01 实测：--distpath 指到仓库 dist、--workpath 指到 %TEMP% 即可）
# 但**运行/测试产物**必须换到非远程路径：复制到 C:\gtbuild\dist2 再跑，否则 .NET 拒载报 0x80131515
# 4 个端到端用例，必须全绿
powershell -ExecutionPolicy Bypass -File tools\test_gtzh_patch.ps1 -Exe C:\gtbuild\dist2\GTZhPatch.exe
# 改过 install_file() 必跑（16 条断言，纯 stdlib，不需要 GT 样本）
C:\gtbuild\py38\python.exe tools\test_install_file.py
```

当前产物指纹：GTZhPatch.exe = 8,333,552 字节 / sha256 `6DD5DB58B23BEE6BB18F66DE1DEE2E428D539A0CF3A57CBDDCB1FAD7DB2A6D9C`
（2026-12-02 安全加固轮重建。**产物指纹、`--check` 结论、退出码语义都没变**，只有写文件与日志更严：
`.bak` 校验后原子建/重建、`os.replace` 前 `fsync`、`--log` 拒绝符号链接并原子写、日志脱敏、
`prune` 跳过目录 junction、半装状态可续装 —— 详见 `docs/审查报告-2026-12-02.md`。
上一版 8,333,334 / E8D75FB7…（先留 `.bak` + 原子替换），更早 8,333,056 / E4BB3D32…。
v1.2 起改用 py3.8+netfx，比 py3.13 版的 11,378,497 / 418062CB… 小 3MB）。

内嵌进安装包的是 v2026.12.2.2 / Release **V2026-12-02.2**（`GITHUB版\dist\vMix插件式汉化.exe` 8,642,560 / `DFED1B47A5C17E27C5C8CBEEB927F5CA4112F364537290EE5739A2A868D03AD9`，内嵌 `gtpatch\GTZhPatch.exe` = 8,333,552 / `6DD5DB58…`，自检 `out\st3.txt` 末行 ALL PASS：101 条断言 100 ok / 0 FAIL、exit 0，安装器仓库 commit `fc513b3`；上一版 v2026.12.2.1 / V2026-12-02.1 = 8,641,536 / `52A4BFDE…`，再上一版 v2026.12.1.7 / V2026-12-01.5 = 8,637,440 / `C36C0108…`）。

**已发布**：Release V2026-12-01.4 内嵌旧 exe 8,333,056 / `E4BB3D32…`；V2026-12-02.1 内嵌 8,333,334 / `E8D75FB7…`；**V2026-12-02.2 起内嵌本轮加固后的 8,333,552 / `6DD5DB58…`**（2026-12-02 22:31 打包侧实测复核：`--check` → `##STATE original`、`--apply` 产物 079EF4F0…/50896C1F…、二次 `--apply` 幂等，`.bak` 均在）。

上游变更（v2026.12.1.5 → .1.6）：安装器二进制变了（本体侧分层断言补跑自检 + 修一个真机偶发问题），载荷哈希一个没变，与补丁工具无关。
上游变更（v2026.12.1.7 → 2026.12.2.1）：本体侧 5 处改造（定时器合并、词表签名、心跳降频、DumpMenu 闸门、宿主路径脱敏）+ 安装侧 2 处加固，载荷 dll/conf 变了，GT 侧无关。
上游变更（2026.12.2.1 → 2026.12.2.2）：内嵌的 GTZhPatch 换成加固版（`.bak` 校验后原子建、`os.replace` 前 `fsync`、`--log` 拒符号链接、日志脱敏、半装可续装）；GT 两文件指纹不变，本侧无代码改动。

exe 自己的哈希变动**不影响指纹判定** —— 判定只看被补的 GT 两文件（上表）；但安装器内嵌哪一版 exe 决定的是**写文件方式**：新 exe 先留 `.bak` 再 `os.replace` 原子替换，旧 exe 直接 `shutil.copy2` 覆盖、不建备份。

打包/测试都要在沙箱外跑（danger-full-access）：沙箱只允许在已存在的目录里建文件，pip 和
PyInstaller 会在新建的临时子目录里写盘，直接 PermissionError；把 TMP/TEMP 指到工作区即可。
但该办法只适用于 pip/PyInstaller **构建**：**运行** onefile 产物必须换到沙箱外（bootloader 新建的 `_MEI*` 解包目录连 PowerShell 都写不进，报 `Failed to extract VCRUNTIME140.dll`）。
另有一处 12-02 实测的机器特性：同一份 exe 放在 `C:\Users\<用户>\Documents\...` 下运行会报 `[PYI-…] Could not create temporary directory!`，复制到 `%APPDATA%\vMixZh\` 或 `C:\gtbuild\` 下则 4 组端到端用例全过 —— 从仓库 dist 直接双击测试会误判成 exe 坏了。
`test_gtzh_patch.ps1` 是含中文的 PS 脚本，必须存 **UTF-8 with BOM**（PS 5.1 按 GBK 读会把引号吃掉）。

**必须用 `tools\build_exe.ps1`**：它显式带 `--hidden-import mod_align --hidden-import mod_dock`。
v1.0 的发布包就是踩了这个坑 —— 用旧的 `_gt\GTZhPatch.spec`（hiddenimports 只有
`clr/_cecil/patch_gt_il/patch_gui`）打的包，运行时 `import mod_align` 直接失败，
补丁产物退回成「只汉化」的 v1.0，于是装完对齐/停靠还是原版行为。

打完包自检指纹：产物 `--apply` 到原版上必须得到 GTDesigner.exe = 079EF4F0…C0B3527A、
GraphicsUI.dll = 50896C1F…74D8353D；不是这两个值说明 mod_align/mod_dock 又没进包。