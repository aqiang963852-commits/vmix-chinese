// vMix 中文汉化 · 安装核心（GUI 与命令行共用）
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32;

internal static class SetupCore
{
    internal const string DllName = "ZhUiDataSource.dll";
    internal static readonly string[] DictNames = { "zh-ext.txt", "zh-override.txt", "zh-msg.txt" };
    internal const string LangName = "zh.txt";

    // 本工具（含旧版本、开发期版本）在 %APPDATA%\vMixZh 里放过的文件。
    // 卸载时只按名单删，名单外的一律当用户自己的东西留着 —— 光看「目录空不空」会把
    // 以前版本留下的 gtp-verify.exe / trace.flag 当成用户文件，永远删不掉。
    private static readonly string[] PluginOwnedFiles =
    {
        "zh-ext.txt", "zh-override.txt", "zh-msg.txt", "zh-official.txt",
        "pause.flag", "trace.flag", "no-hover.flag", "crash.log",
        "menu-zh.flag",         // 更早版本用的「菜单也汉化」开关，后来改名
        "gtp-verify.exe"        // 旧版补丁工具的副本
    };
    private static readonly string[] GtOwnedFiles =
    {
        "gt-installed.txt", "gt-src.txt", "GTZhPatch.exe"
    };

    private static Action<string> _log = delegate { };

    // ---------------- 对外 ----------------
    internal static string FindVmix(string hint)
    {
        if (!string.IsNullOrEmpty(hint) && IsVmixDir(hint)) return hint.TrimEnd('\\');

        string[] roots =
        {
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
            @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"
        };
        foreach (string root in roots)
        {
            try
            {
                using (RegistryKey k = Registry.LocalMachine.OpenSubKey(root))
                {
                    if (k == null) continue;
                    foreach (string sub in k.GetSubKeyNames())
                    {
                        try
                        {
                            using (RegistryKey sk = k.OpenSubKey(sub))
                            {
                                if (sk == null) continue;
                                string dn = sk.GetValue("DisplayName") as string;
                                if (dn == null || !dn.Trim().Equals("vMix", StringComparison.OrdinalIgnoreCase)) continue;
                                string loc = sk.GetValue("InstallLocation") as string;
                                if (IsVmixDir(loc)) return loc.TrimEnd('\\');
                            }
                        }
                        catch { }
                    }
                }
            }
            catch { }
        }

        string[] guess =
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "vMix"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "vMix")
        };
        foreach (string g in guess) if (IsVmixDir(g)) return g.TrimEnd('\\');
        foreach (string d in Directory.GetLogicalDrives())
        {
            foreach (string g in new string[]
            {
                Path.Combine(d, "vMix"),
                Path.Combine(d, "Program Files", "vMix"),
                Path.Combine(d, "Program Files (x86)", "vMix")
            })
            {
                if (IsVmixDir(g)) return g.TrimEnd('\\');
            }
        }
        return null;
    }

    /// <summary>vMix 已卸载、但本插件文件还留在它的目录里：返回那个目录，没有残留返回 null。</summary>
    internal static string FindLeftovers(string hint)
    {
        if (!string.IsNullOrEmpty(hint) && CountLeftovers(hint) > 0) return hint;
        foreach (string d in GuessDirs())
        {
            if (CountLeftovers(d) > 0) return d;
        }
        return null;
    }

    /// <summary>数一下某个目录里还留着几个本插件的文件（dll / 三份词表 / zh.txt 备份）。</summary>
    internal static int CountLeftovers(string dir)
    {
        int n = 0;
        try
        {
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return 0;
            if (File.Exists(Path.Combine(dir, "datasources", DllName))) n++;
            foreach (string f in DictNames)
            {
                if (File.Exists(Path.Combine(dir, "languages", f))) n++;
            }
            string langDir = Path.Combine(dir, "languages");
            if (Directory.Exists(langDir))
            {
                try { n += Directory.GetFiles(langDir, LangName + ".bak-*").Length; } catch { }
            }
        }
        catch { }
        return n;
    }

    private static IEnumerable<string> GuessDirs()
    {
        yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "vMix");
        yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "vMix");
        foreach (string d in Directory.GetLogicalDrives())
        {
            yield return Path.Combine(d, "vMix");
            yield return Path.Combine(d, "Program Files", "vMix");
            yield return Path.Combine(d, "Program Files (x86)", "vMix");
        }
    }

    internal static bool IsVmixDir(string dir)    {
        try
        {
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return false;
            bool exe = File.Exists(Path.Combine(dir, "vMix64.exe")) || File.Exists(Path.Combine(dir, "vMix.exe"));
            return exe && File.Exists(Path.Combine(dir, "DataSourceAPI.dll"));
        }
        catch { return false; }
    }

    // 两部分各自独立：用户想只装一半就只装一半，卸载也只卸那一半
    internal const int PartPlugin = 1;   // 本体汉化插件（datasources\ZhUiDataSource.dll + 中文词表 + zh.txt）
    internal const int PartGt = 2;       // GT 字幕设计器（GT\GTDesigner.exe + GT\GraphicsUI.dll 整文件覆盖）
    internal const int PartAll = 3;

    internal static bool Install(string vmix, Action<string> log, bool backupDict, int parts)
    {
        bool ok = true;
        if ((parts & PartPlugin) != 0) ok = InstallPlugin(vmix, log, backupDict) && ok;
        if ((parts & PartGt) != 0) ok = InstallGtOnly(vmix, log) && ok;
        return ok;
    }

    internal static bool Uninstall(string vmix, Action<string> log, int parts)
    {
        bool ok = true;
        if ((parts & PartPlugin) != 0) ok = UninstallPlugin(vmix, log, (parts & PartGt) != 0) && ok;
        if ((parts & PartGt) != 0) ok = UninstallGtOnly(vmix, log) && ok;
        return ok;
    }

    private static bool InstallGtOnly(string vmix, Action<string> log)
    {
        _log = log ?? delegate { };
        if (!HasGtPayload() && !HasGtPatcher())
        {
            Log("! 这一版既没内置 GT 汉化文件，也没带 GT 补丁工具，GT 部分不可用。");
            return false;
        }
        int fail = 0;
        InstallGt(vmix, DateTime.Now.ToString("yyyyMMdd-HHmmss"), ref fail);
        return fail == 0;
    }

    private static bool UninstallGtOnly(string vmix, Action<string> log)
    {
        _log = log ?? delegate { };
        if (!HasGtPayload() && !HasGtPatcher())
        {
            Log("! 这一版既没内置 GT 汉化文件也没补丁工具，没法核验/还原 GT 文件，跳过。");
            return false;
        }
        int fail = 0;
        if (!GtPresent(vmix)) Log("这个 vMix 没有 GT 目录，没有可卸载的 GT 汉化。");
        else UninstallGt(vmix, ref fail);
        return fail == 0;
    }

    /// <summary>返回 true 表示装好；false 表示有失败项。
    /// backupDict 现在不再决定"备不备"：只要目标文件内容与本程序内置的不同，就一律先备份（用户改过的词表不能丢）。</summary>
    private static bool InstallPlugin(string vmix, Action<string> log, bool backupDict)
    {
        _log = log ?? delegate { };
        int fail = 0;
        string dataDir = Path.Combine(vmix, "datasources");
        string langDir = Path.Combine(vmix, "languages");
        string userDir = UserDir();
        string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");

        if (!EnsureDir(dataDir)) fail++;
        if (!EnsureDir(langDir)) fail++;
        bool haveUser = EnsureDir(userDir);
        if (!haveUser) Log("提示：用户目录写不进去，已跳过（词表仍然装进 vMix\\languages）。");

        // dll 是本程序自己的文件：卸载直接删、从不还原备份，留 .bak 只是白堆
        Put(Path.Combine(dataDir, DllName), Payload("payload_dll"), stamp, false, ref fail);
        PruneBaks(dataDir, DllName + ".bak-*", 0);   // 顺手清掉旧版本已经堆下的 dll 备份
        foreach (string n in DictNames)
        {
            byte[] b = Payload(ResName(n));
            Put(Path.Combine(langDir, n), b, stamp, true, ref fail);
            if (haveUser) Put(Path.Combine(userDir, n), b, stamp, true, ref fail);
        }
        CleanShards(langDir, stamp);
        if (haveUser) CleanShards(userDir, stamp);

        byte[] zh = Payload("payload_zhtxt");
        string zhPath = Path.Combine(langDir, LangName);
        if (File.Exists(zhPath) && SameHash(zhPath, zh))
        {
            Log("languages\\zh.txt 已是最新，不用覆盖（" + zh.Length + " 字节）");
        }
        else
        {
            try
            {
                if (File.Exists(zhPath) && !SameHash(zhPath, zh)) EnsureZhAnchor(langDir, zhPath, stamp);
                if (File.Exists(zhPath)) Backup(zhPath, stamp);
                File.WriteAllBytes(zhPath, zh);
                Log("已更新 languages\\zh.txt（" + zh.Length + " 字节），重启 vMix 后生效");
            }
            catch (Exception ex) { Log("! 写入 zh.txt 失败：" + ex.Message); fail++; }
        }
        try
        {
            if (haveUser)
            {
                File.WriteAllBytes(Path.Combine(userDir, "zh-official.txt"), File.ReadAllBytes(zhPath));
                Log("已更新快照 %APPDATA%\\vMixZh\\zh-official.txt");
            }
        }
        catch (Exception ex) { Log("! 快照失败：" + ex.Message); fail++; }

        // 备份只留最近 3 份，免得越装越多
        foreach (string pat in new string[] { "zh.txt.bak-*", "zh-ext.txt.bak-*", "zh-override.txt.bak-*", "zh-msg.txt.bak-*" })
        {
            PruneBaks(langDir, pat, 3);
            if (haveUser) PruneBaks(userDir, pat, 3);
        }

        if (!RunConf("add")) fail++;
        return fail == 0;
    }

    private static bool UninstallPlugin(string vmix, Action<string> log, bool alsoGt)
    {
        _log = log ?? delegate { };
        int fail = 0;
        string dataDir = Path.Combine(vmix, "datasources");
        string langDir = Path.Combine(vmix, "languages");
        string userDir = UserDir();

        if (!RunConf("remove")) fail++;
        Kill(Path.Combine(dataDir, DllName), ref fail);
        // 旧版本的安装器每次升级都留一份 dll 备份，卸载从没清过 —— 一并扫掉
        foreach (string f in SafeFiles(dataDir, DllName + ".bak-*")) Kill(f, ref fail);
        string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        foreach (string n in DictNames)
        {
            // 用户按说明自己加过词的话，这份比内置的新 —— 删之前先另存，别让卸载变成丢数据
            byte[] mine = Payload(ResName(n));
            string lp = Path.Combine(langDir, n);
            string up = Path.Combine(userDir, n);
            // 备份失败就不删 —— 宁可留个文件，也不能把用户自己改过的词表弄丢
            bool lOk = BackupIfUserEdited(lp, mine, stamp);
            bool uOk = BackupIfUserEdited(up, mine, stamp);
            if (lOk) Kill(lp, ref fail);
            if (uOk) Kill(up, ref fail);
            // 卸载之后 languages 里的 .bak- 全是本程序自己放过的旧词表（含旧版本的），一律清掉；
            // 只留本次刚另存的那份「用户改过的词表」—— 那是用户的东西
            foreach (string f in SafeFiles(langDir, n + ".bak-*"))
                if (Path.GetFileName(f) != n + ".bak-" + stamp) Kill(f, ref fail);
            foreach (string f in SafeFiles(userDir, n + ".bak-*"))
                if (Path.GetFileName(f) != n + ".bak-" + stamp) Kill(f, ref fail);
        }
        Kill(Path.Combine(userDir, "zh-official.txt"), ref fail);
        // 按名单删本工具（含旧版本）放过的文件；名单外的一律不动
        string[] rest = CleanOwnedUserDir(userDir, true, alsoGt, stamp, ref fail);
        CleanPluginLogs(ref fail);
        if (alsoGt) CleanGtTemp(ref fail);
        string[] others = NotOurs(rest, alsoGt);
        try
        {
            if (others.Length == 0)
            {
                if (Directory.Exists(userDir) && Directory.GetFileSystemEntries(userDir).Length == 0)
                {
                    Directory.Delete(userDir, false);
                    Log("已删除空目录：" + userDir);
                }
                else if (Directory.Exists(userDir) && !alsoGt)
                {
                    Log("保留 " + userDir + "：GT 字幕设计器那部分还在用它。");
                }
            }
            else
            {
                Log("本工具的文件已删干净；" + userDir + " 里还留着 " + others.Length + " 个不是本工具放的文件，没动：" + string.Join("、", others) + "。看着眼熟可以自己删。");
            }
        }
        catch { }
        bool vmixGone = !File.Exists(Path.Combine(vmix, "vMix64.exe")) && !File.Exists(Path.Combine(vmix, "vMix.exe"));
        if (vmixGone)
        {
            // vMix 自己已经被卸载/移走了：这里的 zh.txt 是本插件装的，没有程序会再读它，一起清掉
            Kill(Path.Combine(langDir, LangName), ref fail);
            try
            {
                foreach (string f in Directory.GetFiles(langDir, LangName + ".bak-*")) Kill(f, ref fail);
            }
            catch { }
            Log("vMix 已不在这个目录：连 languages\\zh.txt 和本插件的备份一起清掉。");
            foreach (string d in new string[] { dataDir, langDir, vmix })
            {
                try
                {
                    if (Directory.Exists(d) && Directory.GetFileSystemEntries(d).Length == 0)
                    {
                        Directory.Delete(d, false);
                        Log("已删除空目录：" + d);
                    }
                }
                catch { }
            }
        }
        else
        {
            Log("languages\\zh.txt 保留不动（已是精修版）。要还原官方机翻版：优先用 languages\\zh.txt.orig-*（每机一份的原版锚点），没有再用 zh.txt.bak-* 覆盖回去。");
        }
        return fail == 0;
    }

    /// <summary>装没装：dll 在 + 哈希与本程序内嵌的一致。</summary>
    internal static bool IsInstalled(string vmix)
    {
        try
        {
            string p = Path.Combine(vmix, "datasources", DllName);
            return File.Exists(p) && SameHash(p, Payload("payload_dll"));
        }
        catch { return false; }
    }

    // ---------------- GT 字幕设计器（vMix 从 v20 起自带，在 <vMix>\GT\） ----------------
    // 载荷只有两个文件，装法是整文件覆盖，没有注册表/服务/运行时开关。
    internal static readonly string[] GtFiles = { "GTDesigner.exe", "GraphicsUI.dll" };
    internal const string GtVersion = "6.0.0.3";

    internal static string GtDir(string vmix) { return Path.Combine(vmix, "GT"); }

    /// <summary>GT 目录与 GTDesigner.exe 都在 → 可以做 GT 部分；旧版 vMix 没有 GT，返回 false。</summary>
    internal static bool GtPresent(string vmix)
    {
        try
        {
            string d = GtDir(vmix);
            return Directory.Exists(d) && File.Exists(Path.Combine(d, "GTDesigner.exe"));
        }
        catch { return false; }
    }

    /// <summary>补丁后的哈希不写死在代码里：由补丁工具自己报（##SHA256），存到
    /// %APPDATA%\vMixZh\gt-installed.txt。这样 GT 侧更新译文时，本程序不用重编。</summary>
    private static string GtMarkPath() { return Path.Combine(AppData(), "gt-installed.txt"); }

    private static Dictionary<string, string> ReadGtMark()
    {
        Dictionary<string, string> d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            string p = GtMarkPath();
            if (!File.Exists(p)) return d;
            foreach (string line in File.ReadAllLines(p, Encoding.UTF8))
            {
                int i = line.IndexOf('=');
                if (i > 0) d[line.Substring(0, i).Trim()] = line.Substring(i + 1).Trim();
            }
        }
        catch { }
        return d;
    }

    private static void SaveGtMark(Dictionary<string, string> d)
    {
        try
        {
            EnsureDir(AppData());
            StringBuilder sb = new StringBuilder();
            foreach (string n in GtFiles)
            {
                string h;
                if (d.TryGetValue(n, out h) && !string.IsNullOrEmpty(h))
                    sb.Append(n).Append('=').Append(h).Append("\r\n");
            }
            File.WriteAllText(GtMarkPath(), sb.ToString(), new UTF8Encoding(false));
        }
        catch { }
    }

    private static void DropGtMark()
    {
        try { if (File.Exists(GtMarkPath())) File.Delete(GtMarkPath()); } catch { }
    }

    /// <summary>两个文件的哈希都对得上才算已汉化：内置/自备文件比文件，补丁模式比补丁后的哈希。</summary>
    internal static bool GtInstalled(string vmix)
    {
        try
        {
            if (!GtPresent(vmix)) return false;
            bool payload = HasGtPayload();
            if (!payload && !HasGtPatcher()) return false;
            foreach (string n in GtFiles)
            {
                string p = Path.Combine(GtDir(vmix), n);
                if (payload) { if (!SameHash(p, GtPayload(n))) return false; }
                else { if (!SameHashHex(p, GtHash(n))) return false; }
            }
            return true;
        }
        catch { return false; }
    }

    private static string GtHash(string name)
    {
        string h;
        return ReadGtMark().TryGetValue(name, out h) ? h : null;
    }

    /// <summary>这个 GT 文件是不是本工具放的（内置覆盖或就地补丁都算）。</summary>
    private static bool IsOurGt(string path, string name)
    {
        try
        {
            if (HasGtPayload()) return SameHash(path, GtPayload(name));
            return SameHashHex(path, GtHash(name));
        }
        catch { return false; }
    }

    private static string HashHex(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            using (SHA256 sha = SHA256.Create())
            using (FileStream fs = File.OpenRead(path))
            {
                byte[] h = sha.ComputeHash(fs);
                StringBuilder sb = new StringBuilder(h.Length * 2);
                for (int i = 0; i < h.Length; i++) sb.Append(h[i].ToString("X2"));
                return sb.ToString();
            }
        }
        catch { return null; }
    }

    private static bool SameHashHex(string path, string hex)
    {
        if (string.IsNullOrEmpty(hex)) return false;
        string h = HashHex(path);
        return h != null && string.Equals(h, hex, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>GT 设计器自己的文件版本（读不到返回 null）。</summary>
    internal static string GtFileVersion(string vmix)
    {
        try
        {
            string p = Path.Combine(GtDir(vmix), "GTDesigner.exe");
            if (!File.Exists(p)) return null;
            return FileVersionInfo.GetVersionInfo(p).FileVersion;
        }
        catch { return null; }
    }

    // GT 两个文件来自 vMix 原厂文件修改，不能随安装包分发：内置没有时，由用户指定一个
    // 自己用补丁工具生成的目录，运行时从这里取。
    private static string _gtSrc;

    internal static bool HasEmbeddedGt()
    {
        try { Payload("payload_gtexe"); return true; }
        catch { return false; }
    }

    /// <summary>GT 目录（用户自备或内置）里两个文件都在。</summary>
    internal static bool GtSrcOk(string dir)
    {
        try
        {
            if (string.IsNullOrEmpty(dir)) return false;
            return File.Exists(Path.Combine(dir, "GTDesigner.exe"))
                && File.Exists(Path.Combine(dir, "GraphicsUI.dll"));
        }
        catch { return false; }
    }

    /// <summary>传 null 清掉。</summary>
    internal static void SetGtSource(string dir)
    {
        _gtSrc = string.IsNullOrEmpty(dir) ? null : dir.TrimEnd('\\');
    }

    internal static string GtSource() { return _gtSrc; }

    /// <summary>手选之后记下来，下次开程序自动用。</summary>
    internal static void SaveGtSource(string dir)
    {
        try
        {
            if (string.IsNullOrEmpty(dir)) return;
            Directory.CreateDirectory(AppData());
            File.WriteAllText(Path.Combine(AppData(), "gt-src.txt"), dir, Encoding.UTF8);
        }
        catch { }
    }

    /// <summary>按顺序挑第一个「两个文件都在」的目录（不存在的跳过）。</summary>
    internal static string FirstOkGt(string[] dirs)
    {
        if (dirs == null) return null;
        foreach (string d in dirs) if (GtSrcOk(d)) return d;
        return null;
    }

    private static string AppData() { return UserDir(); }

    /// <summary>%APPDATA%\vMixZh。自检会把它指到 out\_test 下 —— 测试绝不能碰用户真正的词表目录。</summary>
    internal static string _testUserDir = null;   // 只有自检会赋值；正式构建里恒为 null
    internal static string UserDir()
    {
        if (_testUserDir != null) return _testUserDir;
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "vMixZh");
    }

    /// <summary>%LOCALAPPDATA%\vMixZh（插件日志与 vMix 设置备份在这儿）。自检同样重定向到 out\_test 下。</summary>
    internal static string _testLocalDir = null;
    internal static string LocalDir()
    {
        if (_testLocalDir != null) return _testLocalDir;
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "vMixZh");
    }

    /// <summary>上次手选的目录（记在 %APPDATA%\vMixZh\gt-src.txt）。</summary>
    private static string SavedGtSource()
    {
        try
        {
            string p = Path.Combine(AppData(), "gt-src.txt");
            return File.Exists(p) ? File.ReadAllText(p).Trim() : null;
        }
        catch { return null; }
    }

    /// <summary>不用点按钮也能找到 GT 文件：上次选的、程序旁的 GT\、程序旁、%APPDATA%\vMixZh\GT。</summary>
    internal static string AutoGtSource()
    {
        try
        {
            string exeDir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
            return FirstOkGt(new string[] {
                SavedGtSource(),
                Path.Combine(exeDir, "GT"),
                exeDir,
                Path.Combine(AppData(), "GT")
            });
        }
        catch { return null; }
    }

    /// <summary>这一版现在能不能干 GT 这一半。</summary>
    internal static bool HasGtPayload()
    {
        if (_gtSrc != null) return GtSrcOk(_gtSrc);
        return HasEmbeddedGt();
    }

    private static byte[] GtPayload(string file)
    {
        if (_gtSrc != null) return File.ReadAllBytes(Path.Combine(_gtSrc, file));
        return Payload(file == "GTDesigner.exe" ? "payload_gtexe" : "payload_gtui");
    }

    // ---- 补丁模式：安装包不带 vMix 原厂文件，只带「打补丁的工具」----
    // GTZhPatch.exe 里只有译文和 IL 改写逻辑，改的是用户自己机器上的文件，所以可以随包分发。
    private static string _gtPatchExe;   // 自检/调试用：指向一个自备的 GTZhPatch.exe

    internal static void SetGtPatchExe(string path) { _gtPatchExe = path; }

    internal static bool HasGtPatcher()
    {
        if (_gtPatchExe != null) return File.Exists(_gtPatchExe);
        try { Payload("payload_gtpatch"); return true; }
        catch { return false; }
    }

    /// <summary>内置补丁工具解到 %APPDATA%\vMixZh\GTZhPatch.exe（按哈希缓存），返回它的路径。</summary>
    internal static string GtPatchPath()
    {
        if (_gtPatchExe != null) return _gtPatchExe;
        byte[] b = Payload("payload_gtpatch");
        string p = Path.Combine(AppData(), "GTZhPatch.exe");
        if (!File.Exists(p) || !SameHash(p, b))
        {
            EnsureDir(AppData());
            return PlacePatchExe(p, b);
        }
        return p;
    }

    /// <summary>把补丁工具落到 p。上一次的补丁工具进程可能还没完全退出（单文件 exe 会短暂占着自己），
    /// 删/换名都会失败 —— 重试 3 秒，还不行就换个文件名用，不能因为这一下把整次安装打断。</summary>
    private static string PlacePatchExe(string p, byte[] b)
    {
        for (int i = 0; i < 20; i++)
        {
            string tmp = p + ".tmp-" + Guid.NewGuid().ToString("N").Substring(0, 6);
            try
            {
                File.WriteAllBytes(tmp, b);
                try { if (File.Exists(p)) File.Delete(p); } catch { }
                try { File.Move(tmp, p); return p; } catch { }
                try { File.Delete(tmp); } catch { }
            }
            catch { try { File.Delete(tmp); } catch { } }
            System.Threading.Thread.Sleep(150);
        }
        string alt = Path.Combine(Path.GetDirectoryName(p),
            Path.GetFileNameWithoutExtension(p) + "-alt-" + Guid.NewGuid().ToString("N").Substring(0, 6) + ".exe");
        File.WriteAllBytes(alt, b);
        return alt;
    }

    /// <summary>补丁工具的日志是写给命令行用户的：临时目录没删干净、提权账户那两条带 %TEMP% 路径与内部说法，
    /// 转进本程序日志时换成用户能看懂的话；其它行（含 ##STATE）原样透传。</summary>
    internal static string FriendlyGtLine(string line)
    {
        if (line.StartsWith("提示：临时目录没删干净", StringComparison.Ordinal))
            return "提示：补丁工具的临时文件没能自己删掉（不影响汉化），本程序正在替你清理。";
        if (line.StartsWith("提示：有", StringComparison.Ordinal) && line.IndexOf("旧的临时目录删不掉", StringComparison.Ordinal) > 0)
        {
            int i = line.LastIndexOf('：');
            return "提示：以前留下的临时文件没删掉（权限不足，不影响使用）。想清理可以用管理员身份删掉"
                + (i >= 0 ? " " + line.Substring(i + 1).Trim() : "。");
        }
        return line;
    }
    /// <summary>调补丁工具（--check / --apply），返回退出码；它写的日志行转进本工具日志。</summary>
    private static int RunGtPatch(string verb, string gtDir, Action<string> log)
    {
        string exe;
        try { exe = GtPatchPath(); }
        catch (Exception ex) { log("! 解不开内置的 GT 补丁工具：" + ex.Message); return -1; }

        // 它是单文件 exe，运行时要先解到临时目录：给它一个我们自己的、确定可写的
        string tmpDir = Path.Combine(AppData(), "patch-tmp");
        try { Directory.CreateDirectory(tmpDir); } catch { }
        string logFile = Path.Combine(tmpDir, "patch-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff") + ".log");

        ProcessStartInfo ps = new ProcessStartInfo(exe);
        ps.Arguments = verb + " --gt \"" + gtDir + "\" --log \"" + logFile + "\"";
        ps.UseShellExecute = false;
        ps.CreateNoWindow = true;
        try
        {
            ps.EnvironmentVariables["TEMP"] = tmpDir;
            ps.EnvironmentVariables["TMP"] = tmpDir;
        }
        catch { }

        int code = -1;
        try
        {
            using (Process p = Process.Start(ps))
            {
                if (p == null) { log("! 没能启动 GT 补丁工具。"); return -1; }
                if (!p.WaitForExit(180000))
                {
                    try { p.Kill(); } catch { }
                    log("! GT 补丁工具 3 分钟没结束，已中止。");
                    return -1;
                }
                code = p.ExitCode;
            }
        }
        catch (Exception ex)
        {
            log("! 启动 GT 补丁工具失败：" + ex.Message);
            return -1;
        }

        try
        {
            if (File.Exists(logFile))
                foreach (string line in File.ReadAllLines(logFile, Encoding.UTF8))
                    if (line.Trim().Length > 0) log("  " + FriendlyGtLine(line.Trim()));
        }
        catch { }

        CleanPatchTmp(tmpDir, log);
        return code;
    }

    /// <summary>收尾：清掉 patch-tmp（单文件 exe 的 _MEIxxxx、gtzh-* 工作目录、patch-*.log）。
    /// 必须由本进程做 —— 安装器是提权跑的，那个目录的 ACL 普通用户动不了（删不掉、甚至列不出）；
    /// 补丁工具自己 finally 里的 rmtree 也删不掉刚被 CLR 加载过的 step2.exe，
    /// 只有子进程退出、句柄释放之后由父进程删才干净。</summary>
    private static void CleanPatchTmp(string tmpDir, Action<string> log)
    {
        try
        {
            if (!Directory.Exists(tmpDir)) return;
            foreach (string d in Directory.GetDirectories(tmpDir))
            {
                try { Directory.Delete(d, true); }
                catch (Exception)
                {
                    // 权限或占用：把 ACL 重置回继承，再删一次
                    try
                    {
                        ProcessStartInfo ci = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "icacls.exe"), "\"" + d + "\" /reset /t /c /q");
                        ci.UseShellExecute = false;
                        ci.CreateNoWindow = true;
                        using (Process cp = Process.Start(ci)) { if (cp != null) cp.WaitForExit(20000); }
                        Directory.Delete(d, true);
                    }
                    catch
                    {
                        log("  提示：有几个临时文件没删掉（权限不够，不影响使用）。想清理可以用管理员身份删掉 " + d);
                    }
                }
            }
            foreach (string f in Directory.GetFiles(tmpDir, "patch-*.log")) { try { File.Delete(f); } catch { } }
            try { if (Directory.GetFileSystemEntries(tmpDir).Length == 0) Directory.Delete(tmpDir, false); } catch { }
        }
        catch { }
    }

    /// <summary>就地给用户自己的 GT 打补丁：先备份 → 调补丁工具 → 核对哈希，对不上就退回原版。</summary>
    private static bool PatchGtInPlace(string vmix, string stamp, Action<string> log)
    {
        string dir = GtDir(vmix);
        if (GtInstalled(vmix)) { log("GT 已经是汉化版，不用再打补丁。"); return true; }
        foreach (string n in GtFiles)
        {
            string p = Path.Combine(dir, n);
            if (!File.Exists(p)) { log("! GT 目录里缺 " + n + "，没法打补丁。"); return false; }
        }
        try
        {
            foreach (string n in GtFiles) KeepGtRestore(dir, n, stamp, log);
        }
        catch (Exception ex)
        {
            log("! 备份 GT 文件失败，没敢动手：" + ex.Message);
            return false;
        }

        string beforeExe = HashHex(Path.Combine(dir, GtFiles[0]));
        string beforeUi = HashHex(Path.Combine(dir, GtFiles[1]));

        // 记下补丁工具自己报的状态：patched 说明「本来就是汉化版」，跟「没改成」要分开处理
        string[] reported = new string[1];
        Action<string> tap = delegate(string s)
        {
            string t = s.Trim();
            if (t.StartsWith("##STATE ", StringComparison.Ordinal)) reported[0] = t.Substring(8).Trim();
            log(s);
        };
        int code = RunGtPatch("--apply", dir, tap);
        if (code != 0)
        {
            log("! GT 打补丁没成功（退出码 " + code + "）：文件没被改，GT 还是英文。");
            return false;
        }

        // 记下打完的哈希（不写死在代码里：GT 侧更新译文后本程序不用重编）
        Dictionary<string, string> mark = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string n in GtFiles)
        {
            string hex = HashHex(Path.Combine(dir, n));
            if (!string.IsNullOrEmpty(hex)) mark[n] = hex;
        }
        bool sameAsBefore = mark.Count == GtFiles.Length
            && string.Equals(mark[GtFiles[0]], beforeExe, StringComparison.OrdinalIgnoreCase)
            && string.Equals(mark[GtFiles[1]], beforeUi, StringComparison.OrdinalIgnoreCase);
        if (sameAsBefore && mark.Count == GtFiles.Length && reported[0] == "patched")
        {
            // 文件本来就带着补丁（比如以前用脚本打过、记录丢了）：认下来，别把它退回英文
            SaveGtMark(mark);
            log("GT 本来就是汉化版（不是本工具打的）—— 已记下这两个文件，以后「卸载」能正常还原。");
            return true;
        }
        if (mark.Count != GtFiles.Length || sameAsBefore)
        {
            log("! 打完的文件跟原来一模一样（补丁工具没真改），正在退回英文原版…");
            DropGtMark();
            foreach (string n in GtFiles)
            {
                string p = Path.Combine(dir, n);
                string bak = p + ".bak-" + stamp;
                if (!File.Exists(bak)) bak = p + ".bak";   // 没留时间戳副本时退回英文原版
                try { if (File.Exists(bak)) File.Copy(bak, p, true); } catch { }
            }
            log("! 已退回英文原版。把 vMix 里 GT 目录的文件版本发给我们看看。");
            return false;
        }
        SaveGtMark(mark);
        if (!GtInstalled(vmix))
        {
            log("! 记录下来的哈希核验不过（磁盘文件变了？），退回英文原版。");
            DropGtMark();
            foreach (string n in GtFiles)
            {
                string p = Path.Combine(dir, n);
                string bak = p + ".bak-" + stamp;
                if (!File.Exists(bak)) bak = p + ".bak";   // 没留时间戳副本时退回英文原版
                try { if (File.Exists(bak)) File.Copy(bak, p, true); } catch { }
            }
            return false;
        }
        foreach (string n in GtFiles) PruneBaks(dir, n + ".bak-*", 3);
        log("GT 字幕设计器已汉化（在你自己的 GT 文件上就地打的补丁）。");
        return true;
    }

    private static void InstallGt(string vmix, string stamp, ref int fail)
    {
        if (!GtPresent(vmix))
        {
            Log("! GT 目录不存在，跳过 GT 汉化（旧版 vMix 没有 GT），vMix 插件部分照装。");
            return;
        }
        if (!HasGtPayload())
        {
            if (!HasGtPatcher())
            {
                Log("! 这一版既没内置 GT 汉化文件，也没带 GT 补丁工具，GT 部分装不了。");
                fail++;
                return;
            }
            if (!PatchGtInPlace(vmix, stamp, _log)) fail++;
            return;
        }
        string dir = GtDir(vmix);
        try
        {
            string v = FileVersionInfo.GetVersionInfo(Path.Combine(dir, "GTDesigner.exe")).FileVersion;
            if (!string.IsNullOrEmpty(v) && v.IndexOf(GtVersion, StringComparison.Ordinal) < 0)
                Log("! GT 版本 " + v + "，汉化是按 " + GtVersion + " 做的 —— 照装，个别界面文字可能对不上。");
        }
        catch { }

        foreach (string n in GtFiles)
        {
            string p = Path.Combine(dir, n);
            byte[] b = GtPayload(n);
            try
            {
                if (File.Exists(p) && SameHash(p, b)) { Log("已是最新（same）：" + p); continue; }
                // 英文原版只留一份 .bak（<文件名>.bak）；当前已是汉化版就不再备份一份汉化版
                if (File.Exists(p)) KeepGtRestore(dir, n, stamp, Log);
                // 先写临时文件再替换，避免留下半截的 exe/dll
                string tmp = p + ".tmp-" + Guid.NewGuid().ToString("N").Substring(0, 6);
                File.WriteAllBytes(tmp, b);
                if (File.Exists(p)) File.Replace(tmp, p, null);
                else File.Move(tmp, p);
                Log("已写入：" + p + "（" + b.Length + " 字节）");
            }
            catch (Exception ex)
            {
                Log("! 写不进去 " + p + "：" + ex.Message);
                fail++;
            }
        }
        foreach (string n in GtFiles) PruneBaks(dir, n + ".bak-*", 3);
    }

    private static void UninstallGt(string vmix, ref int fail)
    {
        if (!GtPresent(vmix)) return;
        string dir = GtDir(vmix);
        foreach (string n in GtFiles)
        {
            string p = Path.Combine(dir, n);
            try
            {
                if (!File.Exists(p))
                {
                    DropGtCopies(dir, n, ref fail);   // 文件都没了，旁边的备份留着也没用
                    continue;
                }
                // 当前文件不是本程序放的（比如 vMix 升级把新版装回来了）→ 别拿旧备份把它降级
                if (!IsOurGt(p, n))
                {
                    Log("跳过 " + n + "：现在这个文件不是本工具装的（多半已随 vMix 升级更新），不动它。");
                    if (HasGtCopies(dir, n))
                        Log("  旁边的旧备份也没动（没确认是我们的补丁，不敢拿来覆盖）。");
                    continue;
                }
                // 优先用「英文原版」那份：.bak 只在第一次动手前留，内容一定没被补丁污染；
                // .bak-时间戳 可能是打补丁之后又备份的汉化版，拿它还原等于没还原。
                string src = null;
                if (File.Exists(p + ".bak")) src = p + ".bak";
                if (src == null) src = NewestOf(dir, n + ".bak-*");
                // 旧版本（开发期的替换脚本 / 更早的补丁工具）留下的还原副本，也认
                if (src == null) src = NewestOf(dir, n + ".orig");
                if (src == null) src = NewestOf(dir, n + ".ilprev-*");
                if (src != null)
                {
                    File.Copy(src, p, true);
                    Log("已还原（英文原版）：" + p + "  ← " + Path.GetFileName(src));
                }
                else
                {
                    File.Delete(p);
                    Log("已删除：" + p + "（没找到英文原版备份）");
                }
                // 还原完，这个文件旁边本工具（含旧版本）留的副本一并清掉，别把 862 KB 的备份留在 vMix 里
                DropGtCopies(dir, n, ref fail);
            }
            catch (Exception ex)
            {
                Log("! 还原 " + p + " 失败：" + ex.Message);
                fail++;
            }
        }
        DropGtMark();   // 已还原成英文原版，「已打补丁」的记录不再成立
        Log("GT 目录里的其它文件（Textures / Styles / x64 / .config）一律没动。");
        // 单卸 GT 时也要把用户目录里 GT 的东西收走（缓存里的 GTZhPatch.exe 有 8 MB）
        string gtUserDir = UserDir();
        if (Directory.Exists(gtUserDir))
        {
            string[] left = CleanOwnedUserDir(gtUserDir, false, true, null, ref fail);
            if (left.Length == 0)
            {
                try { if (Directory.GetFileSystemEntries(gtUserDir).Length == 0) Directory.Delete(gtUserDir); }
                catch { }
            }
        }
    }

    /// <summary>提权子进程的「无窗口」执行：干完把日志写进 logPath，最后一行是 ##RESULT ok|fail。
    /// 这样用户点安装只看到 UAC 和本窗口的日志，不会再多弹一个程序界面。</summary>
    internal static void RunQuiet(string verb, string hint, string launcherUser, string logPath, bool restoreZh)
    {
        StringBuilder sb = new StringBuilder();
        Action<string> log = delegate(string s) { sb.Append(s).Append("\r\n"); };
        bool install = verb.StartsWith("install", StringComparison.Ordinal);
        int parts = verb.EndsWith("-plugin", StringComparison.Ordinal) ? PartPlugin
            : verb.EndsWith("-gt", StringComparison.Ordinal) ? PartGt : PartAll;
        bool ok = false;
        try
        {
            string dir = FindVmix(hint);
            if (dir == null && HintIsLeftover(hint)) dir = hint;
            if (dir == null) dir = FindLeftovers(null);
            if (dir == null)
            {
                log("! 没找到 vMix 安装目录。请把本程序放进 vMix 目录再运行，或用 --dir 指定。");
            }
            else
            {
                log("=== " + (install ? "安装" : "卸载") + "（" + (parts == PartPlugin ? "vMix 主界面汉化" : parts == PartGt ? "GT 字幕设计器" : "两部分") + "） ===");
                log("vMix 目录：" + dir);
                // 有 vMix / GT 设计器在跑就一律不动文件：提权前已经拦过，这里再拦一次防手动调用
                string[] run = RunningNames();
                if (run.Length > 0 && IsVmixDir(dir))
                {
                    log("! 检测到 " + RunningHint(run) + " 正在运行，没有改动任何文件。");
                    log("  请先关掉它（正在直播就先停播）再执行；本工具不会替你关。");
                }
                else
                {
                    ok = install ? Install(dir, log, true, parts) : Uninstall(dir, log, parts);
                    // 还原 zh.txt 也要管理员权限，趁这一趟提权顺手做掉。
                    // 不挂在 ok 上：数据源登记失败（比如配置只读）跟"要不要把界面换回英文"是两件事，
                    // 前面某步失败不该让用户的界面永远停在中文。
                    if (!install && restoreZh) RestoreOfficialZh(dir, log);
                }
                if (install && ok && (parts & PartPlugin) != 0)
                {
                    string warn = ProfileMismatch(launcherUser, _selfUser);
                    if (warn != null) log("! " + warn);
                }
            }
        }
        catch (Exception ex) { log("! 异常：" + ex.Message); }
        log("##RESULT " + (ok ? "ok" : "fail"));
        try { File.WriteAllText(logPath, sb.ToString(), new UTF8Encoding(false)); }
        catch { }
    }

    private static string _selfUser
    {
        get
        {
            try
            {
                using (System.Security.Principal.WindowsIdentity id = System.Security.Principal.WindowsIdentity.GetCurrent())
                    return id == null ? null : id.Name;
            }
            catch { return null; }
        }
    }

    internal static string ReadmeText()
    {
        // 只给用户看 pack\readme.txt。插件 ABI 声明是内部技术契约（给插件与打包用），
        // 不进使用说明窗口：用户不需要看「给打包工具的用法」这类话。
        try { return Encoding.UTF8.GetString(Payload("payload_readme")); }
        catch { return "使用说明读取失败。"; }
    }

    // vMix 本体（64/32 位）与 GT 设计器都会占用要覆盖的文件
    private static readonly string[] ProcNames = { "vMix64", "vMix", "GTDesigner" };

    /// <summary>--dir / 本工具所在目录是不是「vMix 已经不在了、只剩本插件文件」。
    /// 关键：目录里还有 vMix 时不算残留 —— 否则刚装完就被自己装进去的文件误判成残留。</summary>
    internal static bool HintIsLeftover(string hint)
    {
        return !string.IsNullOrEmpty(hint) && CountLeftovers(hint) > 0 && !IsVmixDir(hint);
    }

    internal static bool ProcsRunning() { return RunningNames().Length > 0; }

    /// <summary>正在跑的 vMix / GT 设计器进程名（空数组＝都没跑）。
    /// 工具绝不替用户关 vMix：直播或录制中关掉就是断流，宁可让用户自己关。</summary>
    internal static string[] RunningNames()
    {
        List<string> list = new List<string>();
        foreach (string s in ProcNames)
        {
            try { if (Process.GetProcessesByName(s).Length > 0) list.Add(s + ".exe"); }
            catch { }
        }
        return list.ToArray();
    }

    internal static string RunningHint(string[] names)
    {
        StringBuilder sb = new StringBuilder();
        for (int i = 0; i < names.Length; i++)
        {
            if (i > 0) sb.Append(" / ");
            sb.Append(names[i]);
        }
        return sb.ToString();
    }

    // ---------------- 内部 ----------------
    private static void Log(string s) { try { _log(s); } catch { } }

    private static byte[] Payload(string name)
    {
        Assembly a = Assembly.GetExecutingAssembly();
        using (Stream s = a.GetManifestResourceStream(name))
        {
            if (s == null) throw new InvalidOperationException("资源缺失：" + name);
            using (MemoryStream ms = new MemoryStream())
            {
                byte[] buf = new byte[81920];
                int n;
                while ((n = s.Read(buf, 0, buf.Length)) > 0) ms.Write(buf, 0, n);
                return ms.ToArray();
            }
        }
    }

    private static string ResName(string file)
    {
        if (file == "zh-ext.txt") return "payload_zhext";
        if (file == "zh-override.txt") return "payload_zhoverride";
        return "payload_zhmsg";
    }

    private static bool EnsureDir(string dir)
    {
        try
        {
            if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
            return true;
        }
        catch (Exception ex)
        {
            Log("! 这个目录写不进去 " + dir + "：" + ex.Message);
            return false;
        }
    }

    private static void Put(string path, byte[] bytes, string stamp, bool keepBackup, ref int fail)
    {
        try
        {
            if (File.Exists(path) && SameHash(path, bytes))
            {
                Log("已是最新：" + path);
                return;
            }
            if (File.Exists(path) && keepBackup) Backup(path, stamp);
            // 先写临时文件再原子替换：断电或被占用时不会留下半截 dll（vMix 下次启动会加载失败）
            string tmp = path + ".tmp-" + Guid.NewGuid().ToString("N").Substring(0, 6);
            File.WriteAllBytes(tmp, bytes);
            if (File.Exists(path)) File.Replace(tmp, path, null);
            else File.Move(tmp, path);
            Log("已写入：" + path + "（" + bytes.Length + " 字节）");
        }
        catch (Exception ex)
        {
            Log("! 写不进去 " + path + "：" + ex.Message);
            fail++;
        }
    }

    /// <summary>文件存在且内容不是本程序内置那份 → 另存为 .bak-时间戳。</summary>
    private static bool BackupIfUserEdited(string path, byte[] mine, string stamp)
    {
        try
        {
            if (!File.Exists(path)) return true;
            if (mine != null && SameHash(path, mine)) return true;
            string b = path + ".bak-" + stamp;
            File.Copy(path, b, true);
            Log("用户改过的词表已另存：" + b);
            return true;
        }
        catch (Exception ex) { Log("! 备份 " + path + " 失败：" + ex.Message + "（这份先不删）"); return false; }
    }

    /// <summary>GT 动手前的还原源：.bak 只记英文原版。当前文件已确认是本工具的汉化版时不再复制一份
    /// —— 备份汉化版没有还原价值，只会让 GT 目录越装越多。</summary>
    private static void KeepGtRestore(string dir, string n, string stamp, Action<string> log)
    {
        string p = Path.Combine(dir, n);
        string orig = p + ".bak";
        if (!File.Exists(orig))
        {
            File.Copy(p, orig);
            log("已留英文原版：" + n + ".bak");
            return;
        }
        if (IsOurGt(p, n))
        {
            log("跳过备份：" + n + "（当前已是汉化版，还原用 .bak）");
            return;
        }
        if (SameFile(p, orig))
        {
            log("跳过备份：" + n + "（.bak 已经是同一份英文原版）");
            return;
        }
        File.Copy(p, p + ".bak-" + stamp, true);
        log("已备份：" + n + ".bak-" + stamp);
    }

    private static void Backup(string path, string stamp)
    {
        try
        {
            string b = path + ".bak-" + stamp;
            File.Copy(path, b, true);
            Log("已备份：" + Path.GetFileName(b));
        }
        catch (Exception ex) { Log("! 备份失败 " + Path.GetFileName(path) + "：" + ex.Message); }
    }

    // 旧版分卷的文件名（V2026-11-19 之前）。只认这些名字，别人自己加的 zh-ext-*.txt 不动。
    private static readonly string[] OldShards = BuildOldShards();

    private static string[] BuildOldShards()
    {
        List<string> a = new List<string>();
        a.Add("zh-ext-common.txt");
        a.Add("zh-ext-func.txt");
        a.Add("zh-ext-more.txt");
        for (int i = 2; i <= 15; i++) a.Add("zh-ext-ui" + i + ".txt");
        return a.ToArray();
    }

    private static void CleanShards(string dir, string stamp)
    {
        try
        {
            foreach (string name in OldShards)
            {
                string f = Path.Combine(dir, name);
                if (!File.Exists(f)) continue;
                try
                {
                    File.Move(f, f + ".obsolete-" + stamp);
                    Log("旧词表已停用（改名保留）：" + name);
                }
                catch { }
            }
        }
        catch { }
    }

    /// <summary>删掉用户目录里本工具（含旧版本）放过的文件，连它们的 .bak- / .orig- 备份一起。
    /// 返回删完之后还剩什么（文件名与子目录名）—— 空数组表示整个目录都是本工具的东西。</summary>
    internal static string[] CleanOwnedUserDir(string dir, bool plugin, bool gt, string keepStamp, ref int fail)
    {
        if (!Directory.Exists(dir)) return new string[0];
        try
        {
            foreach (string f in Directory.GetFiles(dir))
            {
                string n = Path.GetFileName(f);
                if (IsOwnedName(n, plugin, gt)) { Kill(f, ref fail); continue; }
                // 备份文件（xxx.bak-时间戳）：这次卸载前刚另存的那份要留（可能是用户改过的词表），
                // 以前版本攒下的历史备份一律清掉 —— 它们要么是旧版载荷、要么早被新备份取代
                string owner = OwnerOfBackup(n, plugin, gt);
                if (owner == null) continue;
                if (keepStamp != null && n.EndsWith(".bak-" + keepStamp, StringComparison.OrdinalIgnoreCase))
                {
                    Log("留着这次卸载前另存的备份：" + n);
                    continue;
                }
                Kill(f, ref fail);
            }
            return NamesOf(Directory.GetFileSystemEntries(dir));
        }
        catch (Exception ex)
        {
            Log("! 清理 " + dir + " 时出错：" + ex.Message);
            return new string[] { "（这个目录读不出来）" };
        }
    }

    /// <summary>名字是不是本工具放过的：名单里的，或名单里某个文件的 .bak-时间戳 / .orig-时间戳 备份。</summary>
    private static bool IsOwnedName(string name, bool plugin, bool gt)
    {
        string[] lists = plugin && gt ? BothOwned()
            : plugin ? PluginOwnedFiles
            : gt ? GtOwnedFiles
            : new string[0];
        foreach (string n in lists)
        {
            if (string.Equals(name, n, StringComparison.OrdinalIgnoreCase)) return true;
            if (name.StartsWith(n + ".bak-", StringComparison.OrdinalIgnoreCase)) return true;
            if (name.StartsWith(n + ".orig-", StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    private static string[] BothOwned()
    {
        string[] r = new string[PluginOwnedFiles.Length + GtOwnedFiles.Length];
        PluginOwnedFiles.CopyTo(r, 0);
        GtOwnedFiles.CopyTo(r, PluginOwnedFiles.Length);
        return r;
    }

    private static bool IsGtOwnedName(string name)
    {
        foreach (string n in GtOwnedFiles)
        {
            if (string.Equals(name, n, StringComparison.OrdinalIgnoreCase)) return true;
            if (name.StartsWith(n + ".bak-", StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    /// <summary>剩下这些里面哪些该在日志里点名（= 不是本工具的东西）。只卸插件时，GT 那部分还在用的文件不算。</summary>
    private static string[] NotOurs(string[] rest, bool alsoGt)
    {
        List<string> r = new List<string>();
        foreach (string n in rest)
        {
            if (!IsOwnedName(n, true, true)) r.Add(n);          // 名单外的：用户的
            else if (!alsoGt && IsGtOwnedName(n)) continue;      // GT 还在用：不点名
            else r.Add(n);                                      // 名单里却没删掉：得让用户知道
        }
        return r.ToArray();
    }

    private static string[] NamesOf(string[] paths)
    {
        string[] r = new string[paths.Length];
        for (int i = 0; i < paths.Length; i++) r[i] = Path.GetFileName(paths[i]);
        return r;
    }

    /// <summary>插件运行期在 %LOCALAPPDATA%\vMixZh\logs 写的排障日志（heartbeat / msg-rules / menu-dump /
    /// missing-ui / msg-dump / trace / last-error）。这些是本插件自己写的，卸载时一起清掉。
    /// 同目录的 conf-backup 是用户 vMix 配置的备份，留着不动。</summary>
    private static void CleanPluginLogs(ref int fail)
    {
        string dir = Path.Combine(LocalDir(), "logs");
        if (!Directory.Exists(dir)) return;
        try
        {
            int n = 0;
            foreach (string f in Directory.GetFiles(dir))
            {
                string nm = Path.GetFileName(f);
                bool ours = nm.EndsWith(".log", StringComparison.OrdinalIgnoreCase)
                         || nm.IndexOf(".log.", StringComparison.OrdinalIgnoreCase) >= 0
                         || string.Equals(nm, "last-error.txt", StringComparison.OrdinalIgnoreCase);
                if (!ours) continue;
                try { File.Delete(f); n++; }
                catch (Exception ex) { Log("! 删不掉 " + f + "：" + ex.Message); fail++; }
            }
            if (Directory.GetFileSystemEntries(dir).Length == 0)
            {
                Directory.Delete(dir, false);
                Log("已删除插件日志目录：" + dir);
            }
            else if (n > 0) Log("已清掉 " + n + " 个插件日志：" + dir);
        }
        catch { }
    }

    /// <summary>GT 目录里属于某个文件的还原副本：.bak / .bak-时间戳 / .orig / .zhprev / .ilprev-时间戳。</summary>
    private static void DropGtCopies(string dir, string n, ref int fail)
    {
        string p = Path.Combine(dir, n);
        Kill(p + ".bak", ref fail);
        Kill(p + ".orig", ref fail);
        Kill(p + ".zhprev", ref fail);
        foreach (string f in SafeFiles(dir, n + ".bak-*")) Kill(f, ref fail);
        foreach (string f in SafeFiles(dir, n + ".ilprev-*")) Kill(f, ref fail);
    }

    private static bool HasGtCopies(string dir, string n)
    {
        string p = Path.Combine(dir, n);
        if (File.Exists(p + ".bak") || File.Exists(p + ".orig") || File.Exists(p + ".zhprev")) return true;
        return SafeFiles(dir, n + ".bak-*").Length > 0 || SafeFiles(dir, n + ".ilprev-*").Length > 0;
    }

    /// <summary>GT 补丁工具和配置工具在 %TEMP% 下留的临时目录/副本（提权运行时建的，普通权限删不掉会攒着）。</summary>
    private static void CleanGtTemp(ref int fail)
    {
        string tmp = Path.GetTempPath();
        foreach (string d in SafeDirs(tmp, "gtzh-*"))
        {
            try { Directory.Delete(d, true); Log("已清理临时目录：" + d); }
            catch { Log("提示：临时目录删不掉（权限不足，不影响使用）：" + d); }
        }
        foreach (string f in SafeFiles(tmp, "vmixzh-conf-*.exe")) Kill(f, ref fail);
        foreach (string f in SafeFiles(tmp, "gtp-verify*.exe")) Kill(f, ref fail);
    }

    private static string[] SafeDirs(string dir, string pattern)
    {
        try { return Directory.GetDirectories(dir, pattern); } catch { return new string[0]; }
    }

    /// <summary>名字是某个名单文件的备份时，返回原文件名；不是备份返回 null。</summary>
    private static string OwnerOfBackup(string name, bool plugin, bool gt)
    {
        string[] lists = plugin && gt ? BothOwned()
            : plugin ? PluginOwnedFiles
            : gt ? GtOwnedFiles
            : new string[0];
        foreach (string n in lists)
        {
            if (name.StartsWith(n + ".bak-", StringComparison.OrdinalIgnoreCase)) return n;
            if (name.StartsWith(n + ".orig-", StringComparison.OrdinalIgnoreCase)) return n;
        }
        return null;
    }

    /// <summary>目录里最新的一份匹配文件；没有返回 null。</summary>
    private static string NewestOf(string dir, string pattern)
    {
        try
        {
            string[] a = Directory.GetFiles(dir, pattern);
            if (a.Length == 0) return null;
            Array.Sort(a, StringComparer.OrdinalIgnoreCase);
            return a[a.Length - 1];
        }
        catch { return null; }
    }

    /// <summary>取文件列表，读不到就当空的（目录不存在 / 没权限都不该让卸载崩掉）。</summary>
    private static string[] SafeFiles(string dir, string pattern)
    {
        try { return Directory.GetFiles(dir, pattern); } catch { return new string[0]; }
    }

    /// <summary>两个文件内容是否一模一样。</summary>
    private static bool SameFile(string a, string b)
    {
        try
        {
            if (!File.Exists(a) || !File.Exists(b)) return false;
            if (new FileInfo(a).Length != new FileInfo(b).Length) return false;
            return SameHash(a, File.ReadAllBytes(b));
        }
        catch { return false; }
    }

    private static void PruneBaks(string dir, string pattern, int keep)
    {
        try
        {
            string[] a = Directory.GetFiles(dir, pattern);
            if (a.Length <= keep) return;
            Array.Sort(a, StringComparer.OrdinalIgnoreCase);   // 名字里带时间戳，字典序就是时间序
            Array.Reverse(a);                                  // 新的在前
            for (int i = keep; i < a.Length; i++)
            {
                try { File.Delete(a[i]); Log("清理旧备份：" + Path.GetFileName(a[i])); } catch { }
            }
        }
        catch { }
    }

    /// <summary>第一次动手前把「这台机器上的原版 zh.txt」另存成 zh.txt.orig-&lt;时间戳&gt;。
    /// 每机一份、不参与 3 份上限 —— 否则反复装卸会把机器原版挤出 .bak- 队列，还原时就退回上一版汉化版了。</summary>
    private static void EnsureZhAnchor(string langDir, string zhPath, string stamp)
    {
        try
        {
            if (Directory.GetFiles(langDir, LangName + ".orig-*").Length > 0) return;
            File.Copy(zhPath, zhPath + ".orig-" + stamp, true);
            Log("已记下这台机器的原版 zh.txt：" + LangName + ".orig-" + stamp);
        }
        catch (Exception ex) { Log("! 记原版锚点失败（不影响安装）：" + ex.Message); }
    }

    private static bool SameHash(string path, byte[] bytes)
    {
        try
        {
            using (SHA256 sha = SHA256.Create())
            {
                byte[] a = sha.ComputeHash(File.ReadAllBytes(path));
                byte[] b = sha.ComputeHash(bytes);
                if (a.Length != b.Length) return false;
                for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
                return true;
            }
        }
        catch { return false; }
    }

    private static void Kill(string path, ref int fail)
    {
        try
        {
            if (File.Exists(path)) { File.Delete(path); Log("已删除：" + path); }
        }
        catch (Exception ex) { Log("! 删不掉 " + path + "：" + ex.Message); fail++; }
    }

    /// <summary>登记/撤销数据源。返回 true 当配置工具退出码为 0，或退出码 3 但回读确认已生效。</summary>
    private static bool RunConf(string verb)
    {
        return RunConfVerb(verb, true) != null;
    }

    /// <summary>跑一次内置配置工具，成功（退出码 0）返回它的输出，失败返回 null。verbose 时逐行写日志并给补救提示。</summary>
    private static string RunConfVerb(string verb, bool verbose)
    {
        string tmp = null;
        try
        {
            tmp = Path.Combine(Path.GetTempPath(), "vmixzh-conf-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".exe");
            File.WriteAllBytes(tmp, Payload("payload_conf"));
            ProcessStartInfo psi = new ProcessStartInfo(tmp, verb);
            psi.UseShellExecute = false;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            psi.CreateNoWindow = true;
            using (Process pr = Process.Start(psi))
            {
                // 两个管道必须同时读：先 ReadToEnd(stdout) 再 ReadToEnd(stderr) 时，
                // 子进程一旦把 stderr 的 4KB 管道写满，双方互等，WaitForExit 永远轮不到。
                System.Threading.Tasks.Task<string> tOut = pr.StandardOutput.ReadToEndAsync();
                System.Threading.Tasks.Task<string> tErr = pr.StandardError.ReadToEndAsync();
                bool done = pr.WaitForExit(30000);
                string o = (tOut.Result ?? "") + (tErr.Result ?? "");
                if (verbose)
                {
                    foreach (string line in o.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                        Log("数据源登记：" + line);
                }
                if (!done)
                {
                    // 不杀就会留一个孤儿进程继续改 user.config，还会和下一次安装抢同一个文件
                    try { pr.Kill(); pr.WaitForExit(2000); } catch { }
                    if (verbose)
                    {
                        Log("! 数据源登记工具 30 秒没结束，已放弃 —— 数据源可能没登记上。");
                        ConfHint(verb);
                    }
                    return null;
                }
                if (pr.ExitCode != 0)
                {
                    // 本体插件侧已确认：conf 备份目录不可写时它会抛异常、退出码 3，
                    // 但配置其实已经写进去了。所以 3 这个码不能直接当失败 ——
                    // 回读一次实际状态：add 后查到条目、remove 后查不到，就算成功。
                    if (pr.ExitCode == 3)
                    {
                        bool? now = IsRegistered();
                        if (now != null && now.Value == (verb == "add"))
                        {
                            if (verbose)
                                Log(" 数据源登记工具收尾时报了异常（退出码 3），但配置已经写进去了 —— 按成功处理。");
                            return o;
                        }
                    }
                    if (verbose)
                    {
                        Log("! 数据源登记工具报错（退出码 " + pr.ExitCode + "）—— 没登记成功。");
                        ConfHint(verb);
                    }
                    return null;
                }
                return o;
            }
        }
        catch (Exception ex)
        {
            if (verbose)
            {
                Log("! 数据源登记失败：" + ex.Message);
                ConfHint(verb);
            }
            return null;
        }
        finally
        {
            try { if (tmp != null && File.Exists(tmp)) File.Delete(tmp); } catch { }
        }
    }

    /// <summary>登记条目的显示名，跟配置工具里写进去的一致。</summary>
    private const string ConfFriendlyName = "vMix \u4e2d\u6587\u754c\u9762\uff08\u8fd0\u884c\u65f6\u6ce8\u5165\uff09";

    /// <summary>查数据源有没有登记上：true 有 / false 没有 / null 查不出来（还没跑过 vMix、配置读不到）。
    /// 直接读 vMix 的 user.config —— 不再去 %TEMP% 放一个临时 exe 跑子进程（那一步被杀软拦或写不进 %TEMP% 时，
    /// 界面就只能显示「登记状态未知」）。</summary>
    internal static bool? IsRegistered()
    {
        string cfg = NewestUserConfig();
        if (cfg == null) return null;
        string text;
        try
        {
            // vMix 正开着的时候会把这个文件握在手里：用 FileShare.ReadWrite 打开，别因为共享冲突就当「未知」
            using (FileStream fs = new FileStream(cfg, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (StreamReader sr = new StreamReader(fs, Encoding.UTF8))
                text = sr.ReadToEnd();
        }
        catch { return null; }
        return text.IndexOf(ConfFriendlyName, StringComparison.Ordinal) >= 0
            || text.IndexOf("localhost/vmix-zh", StringComparison.OrdinalIgnoreCase) >= 0;
    }

    /// <summary>vMix 最近写过的那个 user.config（%LOCALAPPDATA%\StudioCoast_Pty_Ltd\vMix*_Url_*\*\user.config）。找不到返回 null。</summary>
    internal static string NewestUserConfig()
    {
        string local = Environment.GetEnvironmentVariable("LOCALAPPDATA");
        if (string.IsNullOrEmpty(local)) local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrEmpty(local)) return null;
        string root = Path.Combine(local, "StudioCoast_Pty_Ltd");
        string best = null;
        DateTime bestTime = DateTime.MinValue;
        try
        {
            if (!Directory.Exists(root)) return null;
            foreach (string sub in Directory.GetDirectories(root))
            {
                string name = Path.GetFileName(sub);
                if (name.IndexOf("vMix", StringComparison.OrdinalIgnoreCase) != 0) continue;
                if (name.IndexOf("_Url_", StringComparison.OrdinalIgnoreCase) < 0) continue;
                foreach (string ver in Directory.GetDirectories(sub))
                {
                    string cfg = Path.Combine(ver, "user.config");
                    if (!File.Exists(cfg)) continue;
                    DateTime t = File.GetLastWriteTimeUtc(cfg);
                    if (t > bestTime) { bestTime = t; best = cfg; }
                }
            }
        }
        catch { return null; }
        return best;
    }

    /// <summary>提权前后账户是否一致：不一致时词表落到了那个账户的 %APPDATA%，vMix 读不到。返回说明，一致 / 不知道返回 null。</summary>
    internal static string ProfileMismatch(string launcherUser, string currentUser)
    {
        if (string.IsNullOrEmpty(launcherUser) || string.IsNullOrEmpty(currentUser)) return null;
        if (string.Equals(launcherUser, currentUser, StringComparison.OrdinalIgnoreCase)) return null;
        return "管理员账户（" + currentUser + "）跟启动本程序的账户（" + launcherUser + "）不是同一个，"
            + "中文词表写进了 " + currentUser + " 的用户目录 —— vMix 在你自己账户里通常读不到它，汉化可能只剩 languages\\zh.txt 那一层。";
    }

    /// <summary>最新的一份官方 zh.txt 备份（没装过 / 已清掉时返回 null）。</summary>
    internal static string NewestZhBackup(string vmix)
    {
        try
        {
            string[] a = Directory.GetFiles(Path.Combine(vmix, "languages"), LangName + ".orig-*");
            if (a.Length == 0) a = Directory.GetFiles(Path.Combine(vmix, "languages"), LangName + ".bak-*");
            if (a.Length == 0) return null;
            Array.Sort(a, StringComparer.OrdinalIgnoreCase);   // 名字里带时间戳，字典序就是时间序
            return a[a.Length - 1];
        }
        catch { return null; }
    }

    /// <summary>把 languages\zh.txt 换回官方机翻原版（用安装时留的备份）。</summary>
    internal static bool RestoreOfficialZh(string vmix, Action<string> log)
    {
        _log = log ?? delegate { };
        string bak = NewestZhBackup(vmix);
        if (bak == null)
        {
            Log("没找到 languages\\zh.txt.bak-*，还原不了官方机翻版。");
            return false;
        }
        try
        {
            string zh = Path.Combine(Path.Combine(vmix, "languages"), LangName);
            File.Copy(bak, zh, true);
            Log("已用 " + Path.GetFileName(bak) + " 把 languages\\zh.txt 还原成官方机翻版。");
            DropZhBackups(vmix, zh);   // 备份此刻和 zh.txt 一字不差，留着只是重复文件
            return true;
        }
        catch (Exception ex)
        {
            Log("! 还原 zh.txt 失败：" + ex.Message);
            Log("  改 vMix 目录里的文件要管理员权限。可以右键本程序 →「以管理员身份运行」再试，"
                + "或自己把 languages 里最新的 " + LangName + ".bak-* 复制成 " + LangName + "。");
            return false;
        }
    }

    /// <summary>还原完 zh.txt 后，把它旁边内容已经一模一样的备份删掉，vMix 目录里不留重复文件。</summary>
    private static void DropZhBackups(string vmix, string zhPath)
    {
        string dir = Path.Combine(vmix, "languages");
        foreach (string pat in new string[] { LangName + ".bak-*", LangName + ".orig-*" })
        {
            foreach (string f in SafeFiles(dir, pat))
            {
                try
                {
                    if (!SameFile(f, zhPath)) continue;
                    File.Delete(f);
                    Log("已删掉重复的备份：" + Path.GetFileName(f));
                }
                catch (Exception ex) { Log("! 删不掉 " + Path.GetFileName(f) + "：" + ex.Message); }
            }
        }
    }

    private static void ConfHint(string verb)
    {
        if (verb == "add")
        {
            Log("  后果：插件文件已就位，但 vMix 不会加载它 —— 汉化不会生效（只剩 languages\\zh.txt 那一层）。");
            Log("  补救：设置 → 系统选项 → 勾选「在全局设置中保存数据源」，");
            Log("          数据源 → + → 选「vMix 中文界面（运行时注入）」，然后重启 vMix。");
        }
        else
        {
            Log("  后果：文件已删，但 vMix 配置里可能还留着一条失效的数据源条目。");
            Log("  补救：数据源管理器里删掉「vMix 中文界面（运行时注入）」。");
        }
    }
    // ---------- 检查更新：只在用户点按钮时联网，启动不联网 ----------

    internal const string RepoApi = "https://api.github.com/repos/aqiang963852-commits/vmix-chinese/releases/latest";
    internal const string HomePage = "https://github.com/aqiang963852-commits/vmix-chinese/releases";

    /// <summary>本程序自己的版本号，形如 V2026-12-10.1。</summary>
    internal static string ProductVersion()
    {
        try
        {
            AssemblyInformationalVersionAttribute a = (AssemblyInformationalVersionAttribute)
                Attribute.GetCustomAttribute(Assembly.GetExecutingAssembly(), typeof(AssemblyInformationalVersionAttribute));
            if (a != null && a.InformationalVersion.Length > 0) return a.InformationalVersion;
        }
        catch { }
        return "V0";
    }

    /// <summary>查最新的正式版。查到返回 tag（如 V2026-12-10.1）；查不到返回 null，原因写在 err 里、下载页在 page 里。</summary>
    internal static string LatestRelease(out string page, out string err)
    {
        page = HomePage; err = null;
        try
        {
            // .NET 4.0 默认只到 TLS 1.0，GitHub 只收 1.2 —— 少了这一行会直接握手失败
            try { ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072; } catch { }
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(RepoApi);
            req.UserAgent = "vmix-chinese";              // GitHub API 不带 UA 会回 403
            req.Timeout = 8000;                          // 默认 100 秒太长：连不上就别让按钮一直"检查中"
            req.ReadWriteTimeout = 8000;
            req.AutomaticDecompression = DecompressionMethods.GZip;
            string json;
            using (WebResponse resp = req.GetResponse())
            using (Stream st = resp.GetResponseStream())
            using (StreamReader sr = new StreamReader(st, Encoding.UTF8))
                json = sr.ReadToEnd();
            Match tag = Regex.Match(json, "\"tag_name\"\\s*:\\s*\"([^\"]+)\"");
            if (!tag.Success) { err = "返回内容里没有版本号"; return null; }
            Match url = Regex.Match(json, "\"html_url\"\\s*:\\s*\"([^\"]+)\"");
            if (url.Success) page = url.Groups[1].Value.Replace("\\/", "/");
            return tag.Groups[1].Value;
        }
        catch (WebException we)
        {
            HttpWebResponse r = we.Response as HttpWebResponse;
            if (r != null && (int)r.StatusCode == 404) err = "线上还没有发布过版本";
            else if (r != null) err = "GitHub 返回 " + (int)r.StatusCode + "（问得太频繁了，过一会儿再试）";
            else if (we.Status == WebExceptionStatus.Timeout) err = "连不上 GitHub（超时），可能是网络被挡了";
            else err = we.Message;
            return null;
        }
        catch (Exception ex) { err = ex.Message; return null; }
    }

    /// <summary>比版本号：a 更新返回正数，一样 0，更旧负数。只按数字逐段比（9.10 比 10.1 旧，按字符串比会错）。</summary>
    internal static int CompareVer(string a, string b)
    {
        int[] x = VerParts(a), y = VerParts(b);
        int n = Math.Max(x.Length, y.Length);
        for (int i = 0; i < n; i++)
        {
            int p = i < x.Length ? x[i] : 0, q = i < y.Length ? y[i] : 0;
            if (p != q) return p > q ? 1 : -1;
        }
        return 0;
    }

    private static int[] VerParts(string v)
    {
        List<int> parts = new List<int>();
        if (v == null) return parts.ToArray();
        int cur = 0; bool has = false;
        for (int i = 0; i < v.Length; i++)
        {
            char c = v[i];
            if (c >= '0' && c <= '9') { cur = cur * 10 + (c - '0'); has = true; }
            else if (has) { parts.Add(cur); cur = 0; has = false; }
        }
        if (has) parts.Add(cur);
        return parts.ToArray();
    }
}
