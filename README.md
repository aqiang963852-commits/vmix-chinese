# vMix 中文汉化（免安装）

给 **vMix 28** 用的中文界面汉化：双击一个 exe，点「安装」，界面就变中文。**免费**。

## 为什么做这个

vMix 自带的机翻汉化翻得不全，GT 字幕设计器的个别功能用起来也不顺手。为了让 vMix 真正好用，做了这套汉化：主界面用插件方式加载中文，GT 字幕设计器单独汉化。两部分互不影响，也可以只装一部分。

## 界面预览

![vMix 插件式汉化](docs/images/01-cover.png)

**主界面：官方机翻 vs 本汉化**

![主界面对比](docs/images/02-main-ui.png)

**GT 字幕设计器：全英文 → 中文**

![GT 字幕设计器对比](docs/images/03-gt-designer.png)

**推流质量**

![推流质量对比](docs/images/04-stream.png)

**数据源选择**

![数据源选择对比](docs/images/05-datasource.png)

**哪些英文是故意不翻的**

![有意保留的英文](docs/images/06-kept-english.png)

**原理与边界**

![原理与边界](docs/images/07-how-it-works.png)

**安装只要三步**

![安装](docs/images/08-install.png)
## 支持版本

| | |
|---|---|
| ✅ vMix **28.x** | 实测 vMix Pro 28.0.0.42 x64 |
| ❌ vMix 29 及以上 | 插件会读版本，主版本不是 28 就整轮不动界面，并写日志说明原因 |
| GT 汉化 | 只认 GT 6.0.0.3 的两个文件，对不上一个字节都不写 |
| 系统 | Windows 10 / 11 64 位（vMix 28 本身的要求），不需要装 .NET 或运行库 |

## 下载与安装

1. 到 [Releases](https://github.com/aqiang963852-commits/vmix-chinese/releases/latest) 下载 `vMix-Chinese-V<版本>.exe`（取最新那一版即可）
2. **先停播、停止录制，退出 vMix 和 GT 字幕设计器**（必须你自己关：工具不会替你关，正在直播时关掉就是断流）
3. 双击 exe → 点要装的那一行「安装」→ UAC 点「是」→ 重启 vMix

装了什么：vMix 目录里多一个数据源插件和几份中文词表；GT 的两个文件被就地打补丁，原版先备份成 `.bak`。**vMix 的 exe、dll、数字签名一个字节都不改**，不写注册表、不装服务、不设开机启动。想临时回英文，勾「暂停汉化」，约 5 秒生效，不用重启。

## 卸载 / 还原英文

同一个 exe → 点「卸载」：GT 换回 `.bak` 英文原版，插件和词表删掉，重启 vMix 就是英文。卸载即复原，不留尾巴。

## 常见问题

- **提示「Windows 已保护你的电脑」**：本程序没有数字签名，每个新版本第一次运行都会被系统拦一次。点「更多信息 → 仍要运行」，或右键 exe → 属性 → 勾「解除锁定」→ 确定，之后不再问
- **找不到 vMix**：`vMix-Chinese-V<版本>.exe --dir "D:\...\vMix"`（把本程序放进 vMix 目录里跑也行）
- **极少数下拉框还是英文**：那些选项值要留给 vMix 用，翻了会写坏配置；鼠标停上去有中文提示
- **GT 那一行是灰的**：你的 vMix 没有 `GT\` 目录（v20 以前），跳过它，本体照样能装
- **装完没变化**：重启 vMix；还不行就看 `%LOCALAPPDATA%\vMixZh\logs\` 下的日志
- **怎么知道有没有新版**：窗口里点「检查更新」——只有点了才联网，查到只提示并给出下载页，不自动下载、不改任何文件
- **报错要反馈**：附上 vMix 版本、Windows 版本和日志，开 issue

## 版本历史

各版本改了什么见 [CHANGELOG.md](CHANGELOG.md)；当前最新版是 **V2026-12-11.1**。

## 声明

- **免费使用**，以 **GPL-3.0** 发布（见 [LICENSE](LICENSE)）：可自由使用、修改、再分发；衍生分发必须同样以 GPL-3.0 开源，并保留原作者与仓库地址。
- **非官方**汉化，与 StudioCoast Pty Ltd 无关，未获其背书；需自备正版 vMix。
- **只改界面显示文字**：不涉及功能、授权与激活校验，不绕过任何正版验证。
- 本仓库**不含 vMix 任何原厂二进制**。GT 的两个文件是 vMix 自带文件改的，版权属 StudioCoast，因此不分发；改为安装时由补丁工具在**你自己的机器上**就地打补丁。
- 「vMix 插件式汉化」这一名称与图标归本项目作者，他人不得以其名义发布修改版。
- 汉化制作：**deepseek**、**A Qiang**。

## 给开发者

<details>
<summary>源码结构、构建方式、设计要点</summary>

| 路径 | 内容 |
|---|---|
| `src/` | 安装器源码（C#，.NET Framework 4.0，`csc` 直接编译） |
| `pack/vmix/` | 数据源插件 `ZhUiDataSource.dll`、中文词表 `languages/*.txt`、登记工具 `vmixzh-conf.exe`；`plugin-abi.txt` 是插件的兼容范围与兜底说明 |
| `plugin/` | 数据源插件源码（C#）：`ZhUiDataSource.cs` + 构建说明 `BUILD.md`。源码就在 `plugin/`，要改就改这里 |
| `tools/vmixzh-conf/` | 数据源登记工具源码（C#）：`VmixZhConf.cs` |
| `pack/gtpatch/GTZhPatch.exe` | GT 就地打补丁工具，源码在本仓 [gt/](gt/)（GPL-3.0；Python + Mono.Cecil，只改 `ldstr` 字符串，不动控制流）。源码就在 `gt/`，要改就改这里 |
| `gt/` | GT 补丁工具源码（Python + Mono.Cecil）：`gt/tools/` 构建脚本与补丁器、`gt/docs/词条对照表.tsv`（翻了哪些词条）、`gt/tools/test_*.py` / `test_*.ps1` 自检。clone 后需自备 GT 原厂文件才能构建 |
| `pack/readme.txt` | 程序里「使用说明」按钮的正文 |
| `tests/` | 回归自检（假 vMix 目录跑安装/卸载/边界场景） |
| `build.ps1` | 一条命令出 exe + selftest |

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File build.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File build.ps1 -Out D:\somewhere\vMixzh.exe
```

产物：`dist/vMix插件式汉化.exe`（单文件，asInvoker，打开不弹 UAC）+ `out/selftest.exe`（跑到 `ALL PASS` 即通过）。环境只需 Windows 自带的 `csc.exe`，不用装 SDK。

设计要点：

- **本体**：往 vMix 目录放数据源插件 + 词表，vMix 启动时自己加载；vMix 的 exe/dll/签名不动，升级、卸载、杀软检查都不受影响。
- **GT**：没有插件接口，只能整文件替换；替换前备份，卸载前用 SHA256 核验「这份文件确实是我们装的」，避免把 vMix 升级后的新版降级成旧备份。
- **直播安全**：检测到 vMix / GT 设计器在运行就拒绝操作，本工具从不替你关进程。
- **不抢权限**：主程序 `asInvoker`，只有点「安装/卸载」时才提权一次。
- 第三方组件：GTZhPatch.exe 内含 Mono.Cecil（MIT），由 PyInstaller 打包。
</details>
