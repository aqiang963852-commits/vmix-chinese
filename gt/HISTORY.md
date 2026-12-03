# GT 补丁工具开发历史（存档）

本目录（`gt/`）的源码原本在一个独立仓库 `gt-designer-zh` 里开发，2026-12-03 并入本仓库，
原仓库随后关闭。下面是原仓库关闭前的完整提交记录（21 条，只记标题，不含代码差异），
供日后追溯「某个改动是什么时候、为什么做的」。

| 提交 | 日期 | 说明 |
|---|---|---|
| `81a694e` | 2026-11-30 | GT Designer 界面汉化补丁 v15：IL 重写 + 三段自检 + 部署脚本 |
| `ce2f00a` | 2026-11-30 | 补: Cecil 加载兜底（0x80131515）、deploy 支持 -Dir、README 排错 |
| `e7a8168` | 2026-12-01 | add GTZhPatch CLI wrapper + build script + installer interface doc |
| `c27fc23` | 2026-12-01 | GTZhPatch v1.1：补上对齐/停靠改进 + 修复补丁模式从未跑起来 |
| `6ead5fe` | 2026-12-01 | 运行时改用系统自带的 .NET Framework 4.8（与 vMix 28 一致） |
| `0aa56e4` | 2026-12-01 | 仓库不再收录 vMix 的二进制产物（GT/GTDesigner.exe.zhprev 只是本地测试样本） |
| `b661ff3` | 2026-12-01 | README: 补 Mono.Cecil 等第三方组件的 MIT 许可声明 |
| `215f6a8` | 2026-12-01 | docs: 第三十节（仓库卫生/许可边界/测试可脱样本）+ README 事实边界 |
| `8bef0b8` | 2026-12-01 | docs: 开发说明节号重排为连续的一～二十八，正文「第X节」引用同步 |
| `caa4d20` | 2026-12-01 | fix: 补丁临时目录不清理（prune_stale_workdirs）；文档记录打包环境与产物指纹 |
| `c9c9425` | 2026-12-01 | docs: 增加 %APPDATA%\\vMixZh 共享目录约定（谁都不整目录删） |
| `e1cbaf8` | 2026-12-01 | fix: 不静默吞临时目录、删不掉时报给用户；安装器侧提权收尾清理 patch-tmp |
| `821fed4` | 2026-12-01 | docs: 共享目录约定补两条例外（CleanShards 改名 / PruneBaks 留 3 份） |
| `0b6d544` | 2026-12-01 | docs: 记录 v2026.12.1.5 重打结果与 patch-tmp 收尾验证 |
| `5220e90` | 2026-12-01 | docs: 标记 Release V2026-12-01.4 已发布（安装器 8,636,416 / 6B924F06…，内嵌 GTZhPatch 未变） |
| `ff25cb5` | 2026-12-01 | docs: 安装器更新为 v2026.12.1.7 / V2026-12-01.5（8,636,928 / 2CF87501…，GTZhPatch 载荷未变） |
| `ca674f6` | 2026-12-02 | GT 侧接管落库：install_file 原子写入（先留 .bak 再 os.replace）+ deploy_gt 只请求关窗不强杀；新增 test_install_file.py |
| `2c241f6` | 2026-12-02 | security: harden installer write path, log handling and semi-installed recovery; add audit report |
| `dec25ea` | 2026-12-02 | docs: 记录 V2026-12-02.2 安装器（8642560/DFED1B47, 内嵌 GTZhPatch 8333552/6DD5DB58） |
| `9d2dfab` | 2026-12-03 | license: 改用 GPL-3.0（与 vMix 侧一致），README 补授权与声明，工具 --help 加署名 |
| `86af4db` | 2026-12-03 | docs: 公开前脱敏，清除文档中的开发机用户名 |

并入时对应的原仓库最后一个提交是 `6abfe24`（= 原 `main`，与 `master` 树相同）。
并入后的提交记录见本仓库 git log（`gt/` 路径）。
