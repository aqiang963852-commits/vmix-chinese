> **目录说明**：本目录是 GT 补丁工具（`GTZhPatch.exe`）的源码，改这里即可。
>
> **构建前先自备原版**：把安装目录的 `GTDesigner.exe`、`GraphicsUI.dll` 复制成 `GT\GTDesigner.exe.orig`、`GT\GraphicsUI.dll.orig`（`GT\` 目录不存在就先建），本仓库不含任何 vMix 二进制。
>
> 本文及 `docs/` 里出现的 `GITHUB版\...`、`default-workspace\gt-designer-zh` 是早期开发时的兄弟目录写法，现在对应本仓 `gt/` 与安装器侧的 `src/`、`pack/`，属历史记录，不再逐行改。

# GT Designer 界面汉化（vMix）

给 vMix 附带的 **GT Designer**（`GTDesigner.exe`）做界面汉化：功能区标签、分组名、按钮、提示、对话框标签与下拉值都翻成中文，界面字体换成微软雅黑。

改的是 IL 里的 `ldstr` 字符串，不动控制流：程序逻辑、跳转、调用目标、常量全部保持原样（`verify_il.py` 逐方法对比原件可复现这一点）。**只改界面文字，不涉及功能、授权与激活校验。**

![界面截图](docs/img/界面截图.png)

## 它做了什么

- **238 条词条 / 343 处**字符串替换 + **33 处字体**（Segoe UI → 微软雅黑）
- 只有「仅用于显示」的字符串会被替换：`ldstr` 后面跟的是 `set_Text` / `set_ToolTipText` / `set_Label` 之类
- 被程序当查表键或身份用的字符串一律不动（`GetProperty("Anchor")`、`CallByName(obj,"Text")`、`Me.Controls("Location")` 这些改了会静默失效或抛异常），`NEVER` / `IDENTITY_SINKS` 两张表就是干这个的，构建时会打印跳过了哪些
- 下拉框只翻**显示文本**：`FillComboFromEnum` 处插一条「中文→枚举名」的映射，`GetEnumFromCombo` 处再换回英文枚举名，所以选择结果和原件完全一致
- 左侧工具按钮的 `ToolTipText` 保持英文身份串，`set_CreateObject` 收到的仍是原英文类型名

## 用法

需要：Windows、Python 3.8+、`pythonnet`（`pip install pythonnet`）、.NET Framework 4.x、正版 vMix。

```powershell
# 1. 自备原版文件（本仓库不包含 vMix 的任何二进制；GT\ 不存在就先建）
mkdir GT
copy "C:\Program Files (x86)\vMix\GT\GTDesigner.exe" GT\GTDesigner.exe.orig
copy "C:\Program Files (x86)\vMix\GT\GraphicsUI.dll" GT\GraphicsUI.dll.orig

# 2. 生成汉化版 → GT\GTDesigner.exe、GT\GraphicsUI.dll
python tools\build_zh.py        # 一条命令跑完全部步骤（对齐魔改 + 停靠魔改 + 汉化）
# 也可以分步：python tools\patch_gt_il.py && python tools\patch_gui.py

# 3. 自检（逐条比对 ldstr / 逐方法比对 IL 结构 / PE 头一致性）
python tools\verify_zh.py
python tools\verify_il.py
python tools\verify_pe.py

# 4. 部署到 vMix（管理员，自动留 .bak 备份）
Start-Process powershell -Verb RunAs -ArgumentList '-NoProfile','-ExecutionPolicy','Bypass','-File','tools\deploy_gt.ps1' -Wait
```

回滚：

```powershell
Copy-Item "C:\Program Files (x86)\vMix\GT\GTDesigner.exe.bak" "C:\Program Files (x86)\vMix\GT\GTDesigner.exe" -Force
Copy-Item "C:\Program Files (x86)\vMix\GT\GraphicsUI.dll.bak"  "C:\Program Files (x86)\vMix\GT\GraphicsUI.dll"  -Force
```

## 已验证 / 已知边界

- 实测版本：GT Designer 6.0.0.3（vMix 27）。其它版本需要自己跑自检，`verify_zh.py` 会报出对不上的地方
- 保存 `.gtzip`、在 vMix 里打开、位图/渐变对话框下拉值，均实测正常
- 仍然显示英文的部分：C1 Ribbon 组件自带的对话框、运行时拼出来的文字（状态栏数值、图层名、字体名）、图标位图里的字母
- `PrintWindow` 抓不到 Direct2D 画布，截图会是黑块 —— 是抓图工具的局限，不是渲染问题（见 `docs/开发说明.md`）
- vMix 升级或修复安装会覆盖回英文版，重跑第 4 步即可

## 安全与隐私

- 不联网、不写注册表、不加自启、不装服务、不自我提权：脚本与 `dist/GTZhPatch.exe` 里没有任何网络 / 注册表 / 子进程调用。
- 产物不含本机信息：构建机的用户目录、仓库路径、主机名在产物二进制里 0 命中（ASCII 与 UTF-16LE 都查过）；原厂 `RSDS`（PDB 路径）也一并抹掉。
- 只写 `vMix\GT\GTDesigner.exe` 与 `vMix\GT\GraphicsUI.dll` 两个文件，且目标必须本来就是 GT 的二进制（指纹不符直接退出 3）→ 不会覆盖无关文件；`vMix` 本体与 `vMix\GraphicsUI.dll` 不动。
- 写文件是「留校验过的 `.bak` → 写 tmp → fsync → 原子替换」，断电或被占用不会留半截；半装状态可续装（旧版会永久锁死）。
- `--log` 拒绝符号链接并原子写；日志里的本机路径脱敏（`~ `、`%TEMP%`）。
- 完整审查（含级别、行号、处置状态）：`docs/审查报告-2026-12-02.md`。

## 常见问题

- `RuntimeError: Failed to initialize Python.Runtime.dll ... 拒绝访问` —— pythonnet 启动时要枚举系统进程，受限沙箱/权限令牌下会失败。用普通用户会话直接跑，别套在受限沙箱里。
- `System.IO.FileLoadException ... 0x80131515`（从网络位置加载程序集）—— 脚本已经自愈：优先 `LoadFrom`，被挡就改从内存加载（见 `tools/_cecil.py`）。仍失败就删掉 `tools/lib` 重新解压或执行 `Get-ChildItem tools\lib\*.dll | Unblock-File`。
- 补丁跑完 `GT/GTDesigner.exe` 还是原大小 —— 说明没命中任何字符串，多半是 `GT/GTDesigner.exe.orig` 不是 6.0.0.3 的原件。

## 免责

非官方补丁，与 vMix 及其作者无任何关联，仅供个人学习与自用。仓库里不含 vMix 的任何文件；请自备正版授权。

本补丁只重写界面文本与其显示字体，不改动任何功能逻辑、不修改或绕过任何授权与激活检查、
不随包分发 vMix 的任何文件，仅在用户已持有的正版副本上本地生效。

## 授权与声明

本仓库以 **GNU GPL-3.0** 发布（见 `LICENSE`，GPL-3.0 全文 35,149 字节，未做任何修改）：可自由使用、修改、再分发；但**衍生分发必须同样以 GPL-3.0 开源，并保留原作者署名与本仓库地址**。

- 闭源改名再分发不符合本许可：可依 GPL-3.0 第 8 / 11 条要求对方开源，或向代码托管平台提交侵权下架申请。
- 本项目为**非官方**汉化补丁，与 Grass Valley（原 NewTek）、vMix 及其作者无任何关联，未获其授权或背书。
- 仓库**不含任何 GT 原厂二进制**：`GTDesigner.exe`、`GraphicsUI.dll` 均不入库（见 `.gitignore`），由使用者在自己的正版副本上用 `GTZhPatch.exe` 就地打补丁，本仓库只分发译文与改写逻辑。
- 「GT Designer 界面汉化（vMix）」这一名称、文档与图标归本项目作者所有，他人不得以其名义发布修改版。
- 补丁只重写界面字符串与显示字体，不改功能逻辑、不修改或绕过任何授权与激活检查。

作者署名与仓库地址：<https://github.com/aqiang963852-commits/vmix-chinese>（分发修改版时请原样保留本行）。

## 第三方组件

- `tools/lib/Mono.Cecil.dll`、`tools/lib/Mono.Cecil.Rocks.dll` —— Mono.Cecil 0.11.x，MIT License，
  版权归 Jb Evain / Unity Technologies 及其贡献者所有（https://github.com/jbevain/cecil）。
  仅作为本地 IL 读写库随本仓库分发，未做修改。
- 运行时依赖 `pythonnet`（MIT）、`clr_loader`（MIT），用 pip 安装，不随本仓库分发。