// 回归自检：假 vMix 目录跑 安装 → 再安装 → 卸载（插件 + GT 两半）
// 只用 assert 式打印，不引框架。跑法：out\selftest.exe
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

internal static class SelfTest
{
    private static int fail = 0;
    private static readonly List<string> Logs = new List<string>();

    private static void Check(bool ok, string what)
    {
        Console.WriteLine((ok ? "ok   " : "FAIL ") + what);
        if (!ok) fail++;
    }

    private static byte[] Bytes(string s) { return Encoding.UTF8.GetBytes(s); }

    // 配置工具认的 friendlyName（中文字面量，别改）
    private const string FriendlyProbe = "vMix \u4e2d\u6587\u754c\u9762\uff08\u8fd0\u884c\u65f6\u6ce8\u5165\uff09";

    private static void Put(string dir, string rel, byte[] b)
    {
        string p = Path.Combine(dir, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(p));
        File.WriteAllBytes(p, b);
    }

    private static bool IsSame(string p, byte[] b)
    {
        if (!File.Exists(p)) return false;
        byte[] a = File.ReadAllBytes(p);
        if (a.Length != b.Length) return false;
        for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
        return true;
    }

    private static string Sha256Hex(string p)
    {
        using (FileStream f = File.OpenRead(p))
        using (System.Security.Cryptography.SHA256 h = System.Security.Cryptography.SHA256.Create())
        {
            byte[] d = h.ComputeHash(f);
            StringBuilder sb = new StringBuilder();
            foreach (byte x in d) sb.Append(x.ToString("x2"));
            return sb.ToString();
        }
    }

    // 载荷清单由 tools\pack-collect.ps1 生成：仓库根 pack\vmix\manifest.txt
    private static string FindManifest(string baseDir)
    {
        string[] cand = new string[] {
            Environment.GetEnvironmentVariable("VMIXZH_CONTRACT_MANIFEST"),
            Path.Combine(baseDir, "..\\pack\\vmix\\manifest.txt"),
            Path.Combine(baseDir, "pack\\vmix\\manifest.txt"),
            Path.Combine(Environment.CurrentDirectory, "pack\\vmix\\manifest.txt")
        };
        foreach (string c in cand)
            if (!string.IsNullOrEmpty(c) && File.Exists(c)) return Path.GetFullPath(c);
        return null;
    }

    private static bool IsHex12(string s)
    {
        if (s == null || s.Length != 12) return false;
        foreach (char ch in s)
            if (!((ch >= '0' && ch <= '9') || (ch >= 'a' && ch <= 'f') || (ch >= 'A' && ch <= 'F'))) return false;
        return true;
    }

    private static int Main(string[] args)
    {
        try { Console.OutputEncoding = Encoding.UTF8; } catch { }
        // 卸载会删「用户词表目录」里本插件的文件 —— 真机上那就是用户正在用的词表。
        // 所以整个自检把那个目录重定向到 out\_test\appdata 下，真实 %APPDATA% 一个字节都不碰。
        string baseDir = AppDomain.CurrentDomain.BaseDirectory;
        string appData = Path.Combine(baseDir, "_test\\appdata\\vMixZh");
        try
        {
            if (Directory.Exists(appData)) Directory.Delete(appData, true);
            Directory.CreateDirectory(appData);
            SetupCore._testUserDir = appData;
            // 插件日志目录同样重定向，否则卸载会去删真机 %LOCALAPPDATA%\vMixZh\logs
            string localData = Path.Combine(baseDir, "_test\\localappdata\\vMixZh");
            if (Directory.Exists(localData)) Directory.Delete(localData, true);
            Directory.CreateDirectory(localData);
            SetupCore._testLocalDir = localData;
        }
        catch (Exception ex) { Console.WriteLine("! 自检目录建不出来：" + ex.Message); }

        int rc = 2;
        try { rc = Run(args); }
        catch (Exception ex) { Console.WriteLine("CRASH " + ex.GetType().Name + ": " + ex.Message); }
        return rc;
    }

    private static int Run(string[] args)
    {
        string baseDir = AppDomain.CurrentDomain.BaseDirectory;
        string dir = args.Length > 0 ? args[0] : Path.Combine(baseDir, "_test\\fakevmix-collection");
        if (Directory.Exists(dir)) Directory.Delete(dir, true);

        byte[] enExe = Bytes("ENGLISH-ORIGINAL-GTDesigner.exe");
        byte[] enUi  = Bytes("ENGLISH-ORIGINAL-GraphicsUI.dll");
        Put(dir, "vMix64.exe", Bytes("fake"));
        Put(dir, "DataSourceAPI.dll", Bytes("fake"));
        Put(dir, "languages\\zh.txt", Bytes("old-zh"));
        // 旧版本留下的 dll 和 dll 备份：装新 dll 时不该再生成备份，旧备份也该被清掉
        Put(dir, "datasources\\ZhUiDataSource.dll", Bytes("stale-dll"));
        Put(dir, "datasources\\ZhUiDataSource.dll.bak-20250101-000000", Bytes("legacy-dll-bak"));
        Put(dir, "GT\\GTDesigner.exe", enExe);
        Put(dir, "GT\\GraphicsUI.dll", enUi);
        Put(dir, "GT\\GraphicsEngine.dll", Bytes("engine-untouched"));

        Action<string> log = delegate(string s) { Logs.Add(s); Console.WriteLine("   | " + s); };
        Func<List<string>, bool> has = delegate(List<string> l)
        {
            foreach (string s in l) if (s.IndexOf("GT 目录不存在", StringComparison.Ordinal) >= 0) return true;
            return false;
        };

        Check(SetupCore.IsVmixDir(dir), "假目录被认成 vMix 目录");
        Check(SetupCore.GtPresent(dir), "GT 目录被认出来");

        // ---- 第一次安装 ----
        Console.WriteLine("install#1 -> " + SetupCore.Install(dir, log, false, SetupCore.PartAll));
        Check(SetupCore.IsInstalled(dir), "插件 dll 已写入且哈希与内置一致");
        Check(Directory.GetFiles(Path.Combine(dir, "datasources"), "ZhUiDataSource.dll.bak-*").Length == 0, "dll 不留时间戳备份，旧 dll 备份也被清掉");
        bool gt = SetupCore.HasGtPayload();
        if (!gt) Console.WriteLine("   ! 这一版不含 GT 载荷：GT 相关断言按跳过处理");
        Check(!gt || SetupCore.GtInstalled(dir), "GT 两个文件已替换成内置载荷");
        Check(!gt || IsSame(Path.Combine(dir, "GT\\GTDesigner.exe.bak"), enExe), "GTDesigner.exe.bak 留的是英文原版");
        Check(!gt || IsSame(Path.Combine(dir, "GT\\GraphicsUI.dll.bak"), enUi), "GraphicsUI.dll.bak 留的是英文原版");
        Check(!gt || Directory.GetFiles(Path.Combine(dir, "GT"), "GTDesigner.exe.bak-*").Length == 0, "GT 首次安装只留 .bak，不另外堆时间戳备份");
        Check(IsSame(Path.Combine(dir, "GT\\GraphicsEngine.dll"), Bytes("engine-untouched")), "GT 其它文件没动");

        // ---- 第二次安装：幂等 ----
        Logs.Clear();
        Console.WriteLine("install#2 -> " + SetupCore.Install(dir, log, false, SetupCore.PartAll));
        Check(!gt || SetupCore.GtInstalled(dir), "二次安装后 GT 仍是内置载荷");
        Check(!gt || Directory.GetFiles(Path.Combine(dir, "GT"), "GTDesigner.exe.bak-*").Length == 0, "二次安装也没堆时间戳备份");
        Check(Directory.GetFiles(Path.Combine(dir, "languages"), "zh.txt.bak-*").Length == 1, "二次安装没重复备份 zh.txt");
        Check(!gt || Logs.Exists(delegate(string s) { return s.IndexOf("same", StringComparison.Ordinal) >= 0; }), "二次安装日志里有 same");
        Check(Logs.Exists(delegate(string s) { return s.IndexOf("GT 版本", StringComparison.Ordinal) < 0; }), "假文件读不到版本时不乱报版本警告");

        // ---- 卸载 ----
        Logs.Clear();
        Console.WriteLine("uninstall -> " + SetupCore.Uninstall(dir, log, SetupCore.PartAll));
        Check(!File.Exists(Path.Combine(dir, "datasources\\ZhUiDataSource.dll")), "插件 dll 已删除");
        Check(!File.Exists(Path.Combine(dir, "languages\\zh-ext.txt")), "插件词表已删除");
        Check(File.Exists(Path.Combine(dir, "languages\\zh.txt")), "vMix 还在：languages\\zh.txt 保留");
        Check(IsSame(Path.Combine(dir, "GT\\GTDesigner.exe"), enExe), "卸载后 GTDesigner.exe 恢复英文原版");
        Check(IsSame(Path.Combine(dir, "GT\\GraphicsUI.dll"), enUi), "卸载后 GraphicsUI.dll 恢复英文原版");
        Check(IsSame(Path.Combine(dir, "GT\\GraphicsEngine.dll"), Bytes("engine-untouched")), "卸载后 GT 其它文件仍没动");

        // ---- 分开装：只装本体 / 只装 GT，两半互不影响 ----
        string split = Path.Combine(baseDir, "_test\\fakevmix-split");
        if (Directory.Exists(split)) Directory.Delete(split, true);
        Put(split, "vMix64.exe", Bytes("fake"));
        Put(split, "DataSourceAPI.dll", Bytes("fake"));
        Put(split, "languages\\zh.txt", Bytes("old-zh"));
        Put(split, "GT\\GTDesigner.exe", enExe);
        Put(split, "GT\\GraphicsUI.dll", enUi);
        Put(split, "GT\\GraphicsEngine.dll", Bytes("engine-untouched"));

        Logs.Clear();
        Console.WriteLine("install-plugin -> " + SetupCore.Install(split, log, false, SetupCore.PartPlugin));
        Check(SetupCore.IsInstalled(split), "只装本体：插件已装");
        Check(!SetupCore.GtInstalled(split), "只装本体：GT 没被汉化");
        Check(IsSame(Path.Combine(split, "GT\\GTDesigner.exe"), enExe), "只装本体：GTDesigner.exe 原样");
        Check(Directory.GetFiles(Path.Combine(split, "GT")).Length == 3, "只装本体：GT 目录没多出文件");

        Logs.Clear();
        Console.WriteLine("install-gt -> " + SetupCore.Install(split, log, false, SetupCore.PartGt));
        Check(!gt || SetupCore.GtInstalled(split), "再装 GT：两个文件已替换");
        Check(SetupCore.IsInstalled(split), "再装 GT：插件仍在");

        Logs.Clear();
        Console.WriteLine("uninstall-gt -> " + SetupCore.Uninstall(split, log, SetupCore.PartGt));
        Check(!SetupCore.GtInstalled(split), "只卸 GT：GT 文件不再是内置载荷");
        Check(IsSame(Path.Combine(split, "GT\\GTDesigner.exe"), enExe), "只卸 GT：GTDesigner.exe 恢复英文原版");
        Check(SetupCore.IsInstalled(split), "只卸 GT：插件没被碰");
        Check(File.Exists(Path.Combine(split, "languages\\zh-ext.txt")), "只卸 GT：插件词表还在");

        SetupCore.Install(split, log, false, SetupCore.PartGt);
        Logs.Clear();
        Console.WriteLine("uninstall-plugin -> " + SetupCore.Uninstall(split, log, SetupCore.PartPlugin));
        Check(!File.Exists(Path.Combine(split, "datasources\\ZhUiDataSource.dll")), "只卸本体：dll 已删");
        Check(!File.Exists(Path.Combine(split, "languages\\zh-ext.txt")), "只卸本体：词表已删");
        Check(!gt || SetupCore.GtInstalled(split), "只卸本体：GT 仍保持汉化");

        // ---- 没有 GT 目录的老版 vMix ----
        string old = Path.Combine(baseDir, "_test\\fakevmix-nogt");
        if (Directory.Exists(old)) Directory.Delete(old, true);
        Put(old, "vMix64.exe", Bytes("fake"));
        Put(old, "DataSourceAPI.dll", Bytes("fake"));
        Put(old, "languages\\zh.txt", Bytes("old-zh"));
        Logs.Clear();
        Console.WriteLine("install (no GT) -> " + SetupCore.Install(old, log, false, SetupCore.PartAll));
        Check(SetupCore.IsInstalled(old), "没有 GT 目录时插件照装");
        Check(!gt || has(Logs), "日志里有「GT 目录不存在，跳过」");

        // ---- vMix 升级过：卸载不许把新版 GT 降级回旧备份 ----
        byte[] v601 = Bytes("NEW-GTDesigner-from-vMix-update");
        File.WriteAllBytes(Path.Combine(split, "GT\\GTDesigner.exe"), v601);
        Logs.Clear();
        Console.WriteLine("uninstall-gt after vMix update -> " + SetupCore.Uninstall(split, log, SetupCore.PartGt));
        Check(IsSame(Path.Combine(split, "GT\\GTDesigner.exe"), v601), "GT 已升级时卸载不动它（不降级）");
        Check(!gt || Logs.Exists(delegate(string s) { return s.IndexOf("不是本工具装的", StringComparison.Ordinal) >= 0; }), "日志写明跳过原因");
        Check(IsSame(Path.Combine(split, "GT\\GraphicsUI.dll"), enUi), "同一次卸载里仍是载荷的那个照常还原");

        // ---- 补丁版 GT：不内置二进制，用用户自己打好的目录 ----
        string gtsrc = Path.Combine(baseDir, "_test\\gtsrc");
        if (Directory.Exists(gtsrc)) Directory.Delete(gtsrc, true);
        Put(gtsrc, "GTDesigner.exe", Bytes("PATCHED-GTDesigner"));
        Put(gtsrc, "GraphicsUI.dll", Bytes("PATCHED-GraphicsUI"));
        Check(SetupCore.GtSrcOk(gtsrc), "自备目录里两个文件齐 -> 认得");
        Check(!SetupCore.GtSrcOk(Path.Combine(baseDir, "_test")), "自备目录里缺文件 -> 不认");
        Check(SetupCore.FirstOkGt(new string[] { null, Path.Combine(baseDir, "_test"), gtsrc }) == gtsrc,
            "自动找 GT：跳过空的和不合格的目录，命中带文件的那个");
        Check(SetupCore.FirstOkGt(new string[] { null, Path.Combine(baseDir, "_test") }) == null, "自动找 GT：一个都不合格就返回 null");
        SetupCore.SetGtSource(gtsrc);
        Check(SetupCore.HasGtPayload(), "选了自备目录后 GT 这一半可用");
        string pat = Path.Combine(baseDir, "_test\\fakevmix-patchgt");
        if (Directory.Exists(pat)) Directory.Delete(pat, true);
        Put(pat, "vMix64.exe", Bytes("fake"));
        Put(pat, "GT\\GTDesigner.exe", enExe);
        Put(pat, "GT\\GraphicsUI.dll", enUi);
        Logs.Clear();
        Console.WriteLine("install-gt (patch src) -> " + SetupCore.Install(pat, log, false, SetupCore.PartGt));
        Check(SetupCore.GtInstalled(pat), "用自备文件装的 GT 算「已汉化」");
        Check(IsSame(Path.Combine(pat, "GT\\GTDesigner.exe"), Bytes("PATCHED-GTDesigner")), "装进去的就是自备目录里的文件");
        Console.WriteLine("uninstall-gt (patch src) -> " + SetupCore.Uninstall(pat, log, SetupCore.PartGt));
        Check(IsSame(Path.Combine(pat, "GT\\GTDesigner.exe"), enExe), "自备文件装的 GT 也能还原英文原版");
        SetupCore.SetGtSource(null);

        // ---- 补丁模式：没内置 GT 文件时，用 GTZhPatch 就地改用户自己的 GT ----
        string gtOrigDir = Environment.GetEnvironmentVariable("GT_ORIG_DIR");
        if (string.IsNullOrEmpty(gtOrigDir)) gtOrigDir = Path.Combine(baseDir, "_test\\gt-orig");
        string gtOrigExe = Path.Combine(gtOrigDir, "GTDesigner.exe.orig");
        string gtOrigUi = Path.Combine(gtOrigDir, "GraphicsUI.dll.orig");
        if (!SetupCore.HasGtPatcher())
            Console.WriteLine("skip 补丁模式：这一版没带 GTZhPatch");
        else if (!File.Exists(gtOrigExe) || !File.Exists(gtOrigUi))
            Console.WriteLine("skip 补丁模式：本机没有 GT 英文原版样本（把 GTDesigner.exe.orig 与 GraphicsUI.dll.orig 放进 " + gtOrigDir + "，或用环境变量 GT_ORIG_DIR 指目录）");
        else
        {
            string pdir = Path.Combine(baseDir, "_test\\fakevmix-gtpatch");
            if (Directory.Exists(pdir)) Directory.Delete(pdir, true);
            Put(pdir, "vMix64.exe", Bytes("fake"));
            Directory.CreateDirectory(Path.Combine(pdir, "GT"));
            byte[] origExe = File.ReadAllBytes(gtOrigExe);
            byte[] origUi = File.ReadAllBytes(gtOrigUi);
            File.WriteAllBytes(Path.Combine(pdir, "GT\\GTDesigner.exe"), origExe);
            File.WriteAllBytes(Path.Combine(pdir, "GT\\GraphicsUI.dll"), origUi);

            Check(!SetupCore.GtInstalled(pdir), "补丁模式：原版 GT 不算已汉化");
            Logs.Clear();
            Console.WriteLine("install-gt (in-place) -> " + SetupCore.Install(pdir, log, false, SetupCore.PartGt));
            Check(SetupCore.GtInstalled(pdir), "补丁模式：装完 GT 变成汉化版");
            Check(IsSame(Path.Combine(pdir, "GT\\GTDesigner.exe.bak"), origExe), "补丁模式：动手前留了英文原版 .bak");
            Check(IsSame(Path.Combine(pdir, "GT\\GraphicsUI.dll.bak"), origUi), "补丁模式：GraphicsUI.dll 也留了原版");

            Logs.Clear();
            Console.WriteLine("install-gt (in-place, again) -> " + SetupCore.Install(pdir, log, false, SetupCore.PartGt));
            Check(Logs.Exists(delegate(string s) { return s.IndexOf("已经是汉化版", StringComparison.Ordinal) >= 0; }),
                "补丁模式：已经汉化过就不重复打补丁");

            // 记录丢了但文件还是汉化版（比如以前用脚本打的）：安装要认下来，不能把它退回英文
            string markFile = Path.Combine(SetupCore.UserDir(), "gt-installed.txt");
            if (File.Exists(markFile)) File.Delete(markFile);
            Logs.Clear();
            Console.WriteLine("install-gt (mark lost) -> " + SetupCore.Install(pdir, log, false, SetupCore.PartGt));
            Check(SetupCore.GtInstalled(pdir), "补丁模式：记录丢了也认得出「本来就是汉化版」并重新记上");
            Check(!IsSame(Path.Combine(pdir, "GT\\GTDesigner.exe"), origExe), "补丁模式：记录丢了也不会把汉化版退回英文");

            Logs.Clear();
            Console.WriteLine("uninstall-gt (in-place) -> " + SetupCore.Uninstall(pdir, log, SetupCore.PartGt));
            Check(IsSame(Path.Combine(pdir, "GT\\GTDesigner.exe"), origExe), "补丁模式：卸载还原英文原版");
            Check(!SetupCore.GtInstalled(pdir), "补丁模式：卸载后不再是汉化版");
            Check(!File.Exists(Path.Combine(SetupCore.UserDir(), "gt-installed.txt")),
                "补丁模式：卸载后清掉了「已打补丁」的记录");
        }

        // ---- 用户自己改过词表：卸载前要另存 ----
        Console.WriteLine("install-plugin (again) -> " + SetupCore.Install(split, log, false, SetupCore.PartPlugin));
        byte[] mine = Bytes("my-own-translation-line");
        string edited = Path.Combine(split, "languages\\zh-ext.txt");
        File.WriteAllBytes(edited, mine);
        // 反复装 / 卸攒下一堆旧备份：卸载时也要限额（留最新 3 份）
        for (int i = 1; i <= 5; i++)
            Put(split, "languages\\zh-ext.txt.bak-2025010" + i + "-000000", Bytes("old-" + i));
        Logs.Clear();
        Console.WriteLine("uninstall-plugin (user edited) -> " + SetupCore.Uninstall(split, log, SetupCore.PartPlugin));
        string[] baks = Directory.GetFiles(Path.Combine(split, "languages"), "zh-ext.txt.bak-*");
        Check(baks.Length <= 3, "卸载后旧备份不超过 3 份（实测 " + baks.Length + "）");
        Check(baks.Length >= 1, "卸载前把用户改过的词表另存了");
        Check(baks.Length >= 1 && IsSame(baks[baks.Length - 1], mine), "另存的内容就是用户改过的那份");
        Check(!File.Exists(edited), "词表本身仍被删掉（卸载的意义）");

        // ---- 数据源登记状态：直接喂 status 的典型输出（真跑配置工具要写 %TEMP%，沙箱环境里写不进去） ----
        string stYes = "CONFIG C:\\x\\user.config\r\n  DataSourcesGlobal = True\r\n  entry present     = True\r\nRESULT: OK\r\n";
        string stNo = stYes.Replace("entry present     = True", "entry present     = False");
        Check(SetupCore.ParseEntryPresent(stYes) == true, "status 说 entry present = True -> 认成已登记");
        Check(SetupCore.ParseEntryPresent(stNo) == false, "status 说 entry present = False -> 认成没登记（界面该红字）");
        Check(SetupCore.ParseEntryPresent("RESULT: NO_USER_CONFIG_FOUND\r\n") == null, "没有那一行 -> 状态未知，不瞎报");
        Check(SetupCore.ParseEntryPresent(null) == null, "工具没跑起来 -> 状态未知");

        // ---- 数据源登记状态（端到端）：%LOCALAPPDATA% 指到假目录，看 status 认不认得 ----
        string fakeLocal = Path.Combine(baseDir, "_test\\fakelocal");
        if (Directory.Exists(fakeLocal)) Directory.Delete(fakeLocal, true);
        string verDir = Path.Combine(fakeLocal, "StudioCoast_Pty_Ltd\\vMix64.exe_Url_abc\\28.0.0.42");
        Directory.CreateDirectory(verDir);
        string cfg = Path.Combine(verDir, "user.config");
        string entry = "&lt;datasources&gt;&lt;datasource friendlyName=\"" + FriendlyProbe + "\"&gt;&lt;/datasource&gt;&lt;/datasources&gt;";
        string withEntry = "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<configuration>\n  <userSettings>\n"
            + "    <setting name=\"DataSourcesXML\" serializeAs=\"String\">\n      <value>" + entry + "</value>\n    </setting>\n"
            + "    <setting name=\"DataSourcesGlobal\" serializeAs=\"String\">\n      <value>True</value>\n    </setting>\n"
            + "  </userSettings>\n</configuration>\n";
        File.WriteAllText(cfg, withEntry, new UTF8Encoding(false));
        string oldLocal = Environment.GetEnvironmentVariable("LOCALAPPDATA");
        Environment.SetEnvironmentVariable("LOCALAPPDATA", fakeLocal);
        string e2e;
        try
        {
            bool? r1 = SetupCore.IsRegistered();
            e2e = r1 == true ? "已登记" : (r1 == false ? "没登记" : "跑不起来（这台机器上写不了 %TEMP%，跳过端到端）");
            if (r1 == null)
                Console.WriteLine("skip 端到端登记检查：" + e2e);
            else
                Check(r1 == true, "user.config 里有本插件的数据源条目 -> 认成已登记");
        }
        finally { Environment.SetEnvironmentVariable("LOCALAPPDATA", oldLocal); }

        // ---- 卸载后问「要不要还原 zh.txt」用到的两个 helper ----
        string rdir = Path.Combine(baseDir, "_test\\fakevmix-restore");
        if (Directory.Exists(rdir)) Directory.Delete(rdir, true);
        Put(rdir, "languages\\zh.txt", Bytes("precise-zh"));
        Put(rdir, "languages\\zh.txt.bak-20250101-000000", Bytes("official-old"));
        Put(rdir, "languages\\zh.txt.bak-20260202-000000", Bytes("official-new"));
        string newest = SetupCore.NewestZhBackup(rdir);
        Check(newest != null && newest.EndsWith("20260202-000000", StringComparison.Ordinal), "找的是最新的那份 zh.txt 备份");
        Check(SetupCore.RestoreOfficialZh(rdir, log), "还原官方 zh.txt 报成功");
        Check(IsSame(Path.Combine(rdir, "languages\\zh.txt"), Bytes("official-new")), "zh.txt 内容变成最新备份（官方机翻）");
        Check(SetupCore.NewestZhBackup(Path.Combine(baseDir, "_test\\fakevmix-nobak")) == null, "没有备份时返回 null（界面上就不问）");

        // ---- 残留判定：真 vMix 目录哪怕刚装进本插件文件，也绝不能算「只剩残留」 ----
        {
            string real = Path.Combine(baseDir, "_test\\fakevmix-hasleft");
            Directory.CreateDirectory(real);
            Put(real, "vMix64.exe", Bytes("MZ"));
            Put(real, "DataSourceAPI.dll", Bytes("api"));
            Check(!SetupCore.HintIsLeftover(real), "有 vMix 的目录不算残留（哪怕里面已经有本插件的文件）");
            Check(SetupCore.IsVmixDir(real), "有 vMix64.exe + DataSourceAPI.dll 就是 vMix 目录");
            Directory.Delete(real, true);
            string gone = Path.Combine(baseDir, "_test\\fakevmix-gone");
            Put(gone, "languages\\zh-ext.txt", Bytes("x"));
            Check(SetupCore.HintIsLeftover(gone), "vMix 不在了、只剩词表 -> 算残留");
            Directory.Delete(gone, true);
        }

        // ---- 提权子进程的静默执行：不开窗口、把日志写成文件、最后一行给结果 ----
        {
            string qdir = Path.Combine(baseDir, "_test\\fakevmix-quiet");
            Directory.CreateDirectory(qdir);
            Put(qdir, "vMix64.exe", Bytes("MZ"));
            Put(qdir, "DataSourceAPI.dll", Bytes("api"));
            Put(qdir, "datasources\\placeholder.txt", Bytes("keep"));
            Put(qdir, "languages\\zh.txt", Bytes("official"));
            string qlog = Path.Combine(baseDir, "_test\\quiet-install.log");
            SetupCore.RunQuiet("install-plugin", qdir, null, qlog, false);
            string q1 = File.Exists(qlog) ? File.ReadAllText(qlog) : "";
            Check(q1.Contains("##RESULT "), "静默安装：日志文件最后给出 ##RESULT 结果行");
            if (SetupCore.ProcsRunning())
            {
                Console.WriteLine("skip 静默安装落地：这台机器上真的有 vMix/GT 在跑，按设计会被拦住（见下面「vMix 在跑时」三条）");
            }
            else
            {
                Check(File.Exists(Path.Combine(qdir, "datasources\\ZhUiDataSource.dll")), "静默安装：dll 真的落地了");
            }
            Check(q1.Contains("vMix 目录：" + qdir), "静默安装：日志里写清装了哪个目录");
            File.Delete(qlog);
            SetupCore.RunQuiet("uninstall-plugin", qdir, null, qlog, true);
            string q2 = File.Exists(qlog) ? File.ReadAllText(qlog) : "";
            Check(q2.Contains("##RESULT "), "静默卸载：日志文件最后给出 ##RESULT 结果行");
            Check(!File.Exists(Path.Combine(qdir, "datasources\\ZhUiDataSource.dll")), "静默卸载：dll 已删");
            string ztxt = Path.Combine(qdir, "languages\\zh.txt");
            Check(File.Exists(ztxt) && File.ReadAllText(ztxt) == "official", "静默卸载：--restore-zh 会把 zh.txt 换回官方机翻");
            // 注意：Windows 的通配符 zh.txt.* 会把 zh.txt 自己也算进来，这里按名字前缀数
            int zleft = 0;
            foreach (string zf in Directory.GetFiles(Path.Combine(qdir, "languages")))
            {
                string zn = Path.GetFileName(zf);
                if (zn.StartsWith("zh.txt.bak-") || zn.StartsWith("zh.txt.orig-")) zleft++;
            }
            Check(zleft == 0, "静默卸载：还原 zh.txt 后不留重复备份");
            Directory.Delete(qdir, true);
        }

        // ---- 检查更新：版本号比较（纯逻辑，不联网） ----
        Check(SetupCore.CompareVer("V2026-12-10.1", "V2026-12-04.1") > 0
              && SetupCore.CompareVer("V2026-12-10.1", "V2026-12-10.1") == 0
              && SetupCore.CompareVer("V2026-11-24.1", "V2026-12-04.1") < 0
              && SetupCore.CompareVer("V2026-12-10.2", "V2026-12-10.1") > 0
              && SetupCore.CompareVer("V2026-12-9.10", "V2026-12-10.1") < 0
              && SetupCore.CompareVer("V2026-12-10.1", "V2026-12-10.1-extra") == 0,
              "版本号比较：按数字逐段比，不按字符串（9.10 比 10.1 旧）");
        // 自检的程序本身没挂 InformationalVersion，只验它不会给空串（GUI 那版取的是自己的版本）
        Check(!string.IsNullOrEmpty(SetupCore.ProductVersion()), "ProductVersion() 不会返回空");

        // ---- 使用说明：TextBox 只认 CRLF，LF 会让整篇挤成一行 ----
        {
            string rm = SetupCore.ReadmeText();
            Check(rm.Contains("\r\n"), "使用说明用 CRLF 换行（否则说明窗口里全挤成一行）");
            Check(rm.Contains("必须你自己关"), "使用说明写清不替用户关 vMix");
        }

        // ---- vMix 在跑就一个文件都不许动（工具不再替用户关 vMix：直播/录制中关掉＝断流） ----
        {
            string vdir = Path.Combine(baseDir, "_test\\fakevmix-busy");
            Directory.CreateDirectory(vdir);
            Put(vdir, "vMix64.exe", Bytes("MZ"));           // 只用来让 IsVmixDir 成立
            Put(vdir, "DataSourceAPI.dll", Bytes("api"));
            string fake = Path.Combine(baseDir, "_test\\busy\\vMix64.exe");   // 进程名必须正好是 vMix64
            Directory.CreateDirectory(Path.GetDirectoryName(fake));
            File.Copy(Path.Combine(Environment.SystemDirectory, "ping.exe"), fake, true);
            System.Diagnostics.Process ping = System.Diagnostics.Process.Start(
                new System.Diagnostics.ProcessStartInfo(fake, "-n 60 127.0.0.1")
                { UseShellExecute = false, CreateNoWindow = true,
                  RedirectStandardOutput = true, RedirectStandardError = true });
            try
            {
                System.Threading.Thread.Sleep(400);
                bool seen = false;
                foreach (string n2 in SetupCore.RunningNames()) if (n2 == "vMix64.exe") seen = true;
                Check(seen, "能认出正在运行的 vMix64.exe");
                string blog = Path.Combine(baseDir, "_test\\busy.log");
                SetupCore.RunQuiet("install-plugin", vdir, null, blog, false);
                string bt = File.Exists(blog) ? File.ReadAllText(blog) : "";
                Check(bt.Contains("正在运行"), "vMix 在跑时静默安装会停下并说明原因");
                Check(bt.Contains("##RESULT fail"), "vMix 在跑时结果为失败（不改任何文件）");
                Check(!File.Exists(Path.Combine(vdir, "datasources\\ZhUiDataSource.dll")), "vMix 在跑时 dll 没被写进去");
                File.Delete(blog);
            }
            finally
            {
                try { if (ping != null && !ping.HasExited) ping.Kill(); } catch { }
                try { ping.Dispose(); } catch { }
                try { Directory.Delete(vdir, true); } catch { }
                try { File.Delete(fake); } catch { }
            }
        }

        // ---- 提权到别的管理员账户：要认出来（否则词表进了别人的 profile） ----
        Check(SetupCore.ProfileMismatch("PC\\alice", "PC\\alice") == null, "同一个账户 -> 不报警");
        Check(SetupCore.ProfileMismatch("PC\\alice", "PC\\bob") != null, "提权到别的账户 -> 报警");
        Check(SetupCore.ProfileMismatch(null, "PC\\bob") == null, "不知道启动账户（命令行直接跑）-> 不乱报");

        // ---- 共用 %APPDATA%\vMixZh：GT 补丁工具的东西一律不动；机器原版锚点不被当备份清掉 ----
        {
            string u = SetupCore.UserDir();
            Directory.CreateDirectory(u);
            string gtExe = Path.Combine(u, "GTZhPatch.exe");
            string gtMark = Path.Combine(u, "gt-installed.txt");
            string gtTmp = Path.Combine(u, "patch-tmp");
            File.WriteAllBytes(gtExe, Bytes("GT-PATCHER"));
            File.WriteAllText(gtMark, "GTDesigner.exe=abc");
            Directory.CreateDirectory(gtTmp);
            File.WriteAllBytes(Path.Combine(gtTmp, "keep.txt"), Bytes("mei"));

            List<string> slog = new List<string>();
            Action<string> sl = delegate(string s) { slog.Add(s); };

            string sdir = Path.Combine(baseDir, "_test\\fakevmix-shared");
            if (Directory.Exists(sdir)) Directory.Delete(sdir, true);
            Put(sdir, "vMix64.exe", Bytes("MZ"));
            Put(sdir, "DataSourceAPI.dll", Bytes("api"));
            Put(sdir, "languages\\zh.txt", Bytes("machine-official-zh"));
            string anchor = Path.Combine(sdir, "languages\\zh.txt.orig-20261201-101500");
            File.WriteAllBytes(anchor, Bytes("machine-official-zh"));

            // 用户自己放的文件 + 旧版本 / 开发期留下的残留
            string mineTxt = Path.Combine(u, "我的笔记.txt");
            string legacy = Path.Combine(u, "gtp-verify.exe");
            string flag = Path.Combine(u, "trace.flag");
            string oldFlag = Path.Combine(u, "menu-zh.flag");   // 更早版本的开关名
            string legacyBak = Path.Combine(u, "zh-ext.txt.bak-20250101-000000");
            File.WriteAllText(mineTxt, "user");
            File.WriteAllBytes(legacy, Bytes("old-verify"));
            File.WriteAllText(flag, "");
            File.WriteAllText(oldFlag, "");
            File.WriteAllText(legacyBak, "old-dict");

            SetupCore.Install(sdir, sl, false, SetupCore.PartPlugin);
            SetupCore.Uninstall(sdir, sl, SetupCore.PartPlugin);

            Check(File.Exists(gtExe) && File.Exists(gtMark) && File.Exists(Path.Combine(gtTmp, "keep.txt")),
                  "卸载本体插件：GTZhPatch.exe / gt-installed.txt / patch-tmp 原样还在（GT 那部分还在用）");
            Check(!File.Exists(legacy) && !File.Exists(flag) && !File.Exists(oldFlag) && !File.Exists(legacyBak),
                  "卸载本体插件：旧版本留下的 gtp-verify.exe / trace.flag / menu-zh.flag / 旧词表备份一起清掉");
            bool said = false;
            foreach (string s in slog) if (s.IndexOf("我的笔记.txt", StringComparison.Ordinal) >= 0) said = true;
            Check(File.Exists(mineTxt) && Directory.Exists(u) && said,
                  "卸载本体插件：用户自己的文件保留，并在日志里点名说明");
            Check(File.Exists(anchor), "卸载本体插件：原版锚点 zh.txt.orig-* 没被当备份清掉");
            Check(SetupCore.NewestZhBackup(sdir) == anchor, "还原官方版优先用 .orig- 锚点，而不是会滚动的 .bak-*");
            Check(!SetupCore.ReadmeText().Contains("ABI"), "使用说明里没有 ABI 这类内部技术声明");

            // 全部卸载：插件日志目录清掉、vMix 设置备份留着、GT 自己的文件也清掉，用户文件还是不动
            {
                string logs = Path.Combine(SetupCore.LocalDir(), "logs");
                string conf = Path.Combine(SetupCore.LocalDir(), "conf-backup");
                Directory.CreateDirectory(logs);
                Directory.CreateDirectory(conf);
                File.WriteAllText(Path.Combine(logs, "heartbeat.log"), "x");
                File.WriteAllText(Path.Combine(logs, "msg-rules.log.1"), "x");
                File.WriteAllText(Path.Combine(logs, "last-error.txt"), "x");
                string confBak = Path.Combine(conf, "user.config.20261203-232649.bak");
                File.WriteAllText(confBak, "x");

                string fdir = Path.Combine(baseDir, "_test\\fakevmix-all");
                if (Directory.Exists(fdir)) Directory.Delete(fdir, true);
                Put(fdir, "vMix64.exe", Bytes("MZ"));
                Put(fdir, "DataSourceAPI.dll", Bytes("api"));
                Put(fdir, "languages\\zh.txt", Bytes("machine-official-zh"));
                string gttmp = Path.Combine(Path.GetTempPath(), "gtzh-selftest-" + Guid.NewGuid().ToString("N").Substring(0, 6));
                Directory.CreateDirectory(gttmp);
                File.WriteAllText(Path.Combine(gttmp, "x"), "x");
                SetupCore.Install(fdir, sl, false, SetupCore.PartAll);
                SetupCore.Uninstall(fdir, sl, SetupCore.PartAll);
                Check(!Directory.Exists(gttmp), "全部卸载：补丁工具在 %TEMP% 留的 gtzh-* 临时目录也清掉");

                Check(!Directory.Exists(logs), "全部卸载：插件日志目录清掉");
                Check(File.Exists(confBak), "全部卸载：vMix 设置备份 conf-backup 留着");
                Check(!File.Exists(gtExe) && !File.Exists(gtMark), "全部卸载：GTZhPatch.exe / gt-installed.txt 也清掉");
                Check(File.Exists(mineTxt), "全部卸载：用户自己的文件还是没动");
                File.Delete(mineTxt);
                Directory.Delete(fdir, true);
            }
            Directory.Delete(sdir, true);

            // ---- 旧版本（开发期的替换脚本 / 更早的补丁工具）在 GT 目录留的副本：卸载要一并清掉 ----
            {
                string ldir = Path.Combine(baseDir, "_test\\fakevmix-legacy-gt");
                if (Directory.Exists(ldir)) Directory.Delete(ldir, true);
                byte[] oldEn = Bytes("ENGLISH-ORIGINAL-GTDesigner.exe");
                byte[] oldUi = Bytes("ENGLISH-ORIGINAL-GraphicsUI.dll");
                Put(ldir, "vMix64.exe", Bytes("MZ"));
                Put(ldir, "DataSourceAPI.dll", Bytes("api"));
                Put(ldir, "languages\\zh.txt", Bytes("old-zh"));
                Put(ldir, "GT\\GTDesigner.exe", oldEn);
                Put(ldir, "GT\\GraphicsUI.dll", oldUi);
                List<string> glog = new List<string>();
                Action<string> gl = delegate(string s) { glog.Add(s); };
                SetupCore.SetGtSource(gtsrc);                                   // 用自备文件装，不碰真补丁工具
                SetupCore.Install(ldir, gl, false, SetupCore.PartGt);
                // 再堆上旧版本 / 开发期脚本会留下的东西
                Put(ldir, "GT\\GTDesigner.exe.orig", oldEn);
                Put(ldir, "GT\\GraphicsUI.dll.orig", oldUi);
                Put(ldir, "GT\\GTDesigner.exe.ilprev-0101-010101", oldEn);
                Put(ldir, "GT\\GTDesigner.exe.bak-20251101-010101", oldEn);
                Put(ldir, "GT\\GTDesigner.exe.zhprev", oldEn);

                SetupCore.Uninstall(ldir, gl, SetupCore.PartGt);
                SetupCore.SetGtSource(null);

                Check(IsSame(Path.Combine(ldir, "GT\\GTDesigner.exe"), oldEn),
                      "旧版残留：卸载后 GTDesigner.exe 回到英文原版");
                Check(Directory.GetFiles(Path.Combine(ldir, "GT"), "*.bak*").Length == 0
                      && Directory.GetFiles(Path.Combine(ldir, "GT"), "*.orig").Length == 0
                      && Directory.GetFiles(Path.Combine(ldir, "GT"), "*.ilprev-*").Length == 0
                      && Directory.GetFiles(Path.Combine(ldir, "GT"), "*.zhprev").Length == 0,
                      "旧版残留：.bak / .bak-* / .orig / .zhprev / .ilprev-* 全清掉，不留副本");
                Check(Directory.GetFiles(Path.Combine(ldir, "GT")).Length == 2,
                      "旧版残留：GT 目录只剩两个程序文件（备份副本都清了）");
                Directory.Delete(ldir, true);
            }

            // ---- 卸载插件：languages 里本程序堆下的旧 .bak-* 要清掉，用户改过的词表另存的留着 ----
            {
                string bdir = Path.Combine(baseDir, "_test\\fakevmix-dictbak");
                if (Directory.Exists(bdir)) Directory.Delete(bdir, true);
                Put(bdir, "vMix64.exe", Bytes("MZ"));
                Put(bdir, "DataSourceAPI.dll", Bytes("api"));
                Put(bdir, "languages\\zh.txt", Bytes("machine-official-zh"));
                Put(bdir, "languages\\zh-ext.txt.bak-20200101-000000", Bytes("old-payload-ext"));
                Put(bdir, "languages\\zh-msg.txt.bak-20200101-000000", Bytes("old-payload-msg"));
                SetupCore.Install(bdir, sl, false, SetupCore.PartPlugin);
                Put(bdir, "languages\\zh-ext.txt", Bytes("user-edited-terms"));   // 装完用户自己改过
                SetupCore.Uninstall(bdir, sl, SetupCore.PartPlugin);
                string[] extB = Directory.GetFiles(Path.Combine(bdir, "languages"), "zh-ext.txt.bak-*");
                Check(extB.Length == 1 && IsSame(extB[0], Bytes("user-edited-terms")),
                      "卸载插件：本程序堆下的旧 .bak-* 清掉，只留刚另存的用户改过的词表");
                Check(Directory.GetFiles(Path.Combine(bdir, "languages"), "zh-msg.txt.bak-*").Length == 0,
                      "卸载插件：卸载后 languages 里不留本程序的 .bak-*");
                Directory.Delete(bdir, true);
            }

            // ---- 装 → 卸 → 再装：.bak 已经是同一份英文原版，不该再堆一份 .bak-时间戳 ----
            {
                string bkdir = Path.Combine(baseDir, "_test\\fakevmix-rebak");
                if (Directory.Exists(bkdir)) Directory.Delete(bkdir, true);
                byte[] enExe2 = Bytes("ENGLISH-ORIGINAL-GTDesigner.exe");
                Put(bkdir, "vMix64.exe", Bytes("MZ"));
                Put(bkdir, "DataSourceAPI.dll", Bytes("api"));
                Put(bkdir, "languages\\zh.txt", Bytes("old-zh"));
                Put(bkdir, "GT\\GTDesigner.exe", enExe2);
                Put(bkdir, "GT\\GraphicsUI.dll", Bytes("ENGLISH-ORIGINAL-GraphicsUI.dll"));
                List<string> rlog = new List<string>();
                Action<string> rl = delegate(string s) { rlog.Add(s); };
                SetupCore.SetGtSource(gtsrc);                         // 假文件打不了真补丁，用自备文件装
                SetupCore.Install(bkdir, rl, false, SetupCore.PartGt);
                SetupCore.Uninstall(bkdir, rl, SetupCore.PartGt);
                Check(Directory.GetFiles(Path.Combine(bkdir, "GT"), "*.bak*").Length == 0,
                      "卸载 GT：还原用的 .bak 也一起清掉（不留 862 KB 副本）");
                SetupCore.Install(bkdir, rl, false, SetupCore.PartGt);
                Check(Directory.GetFiles(Path.Combine(bkdir, "GT"), "*.bak-*").Length == 0,
                      "装 → 卸 → 再装：不再堆一份和 .bak 内容相同的 .bak-时间戳");
                Check(IsSame(Path.Combine(bkdir, "GT\\GTDesigner.exe.bak"), enExe2), ".bak 仍是英文原版");
                SetupCore.SetGtSource(null);
                Directory.Delete(bkdir, true);
            }

            // 锚点：第一次装就留一份机器原版，反复装也不会被 3 份上限挤掉
            string adir = Path.Combine(baseDir, "_test\\fakevmix-anchor");
            if (Directory.Exists(adir)) Directory.Delete(adir, true);
            Put(adir, "vMix64.exe", Bytes("MZ"));
            Put(adir, "DataSourceAPI.dll", Bytes("api"));
            Put(adir, "languages\\zh.txt", Bytes("machine-official-zh"));
            SetupCore.Install(adir, sl, false, SetupCore.PartPlugin);
            string[] ors = Directory.GetFiles(Path.Combine(adir, "languages"), "zh.txt.orig-*");
            Check(ors.Length == 1 && IsSame(ors[0], Bytes("machine-official-zh")),
                  "第一次安装就把机器原版另存成 zh.txt.orig-<时间戳>");
            SetupCore.Install(adir, sl, false, SetupCore.PartPlugin);
            SetupCore.Install(adir, sl, false, SetupCore.PartPlugin);
            Check(Directory.GetFiles(Path.Combine(adir, "languages"), "zh.txt.orig-*").Length == 1,
                  "连装 3 次 zh.txt.orig-* 仍只有 1 份");
            Check(SetupCore.RestoreOfficialZh(adir, sl)
                  && IsSame(Path.Combine(adir, "languages\\zh.txt"), Bytes("machine-official-zh")),
                  "连装 3 次后还原能退回机器原版（锚点没被挤出）");
            Directory.Delete(adir, true);

            try { File.Delete(gtExe); File.Delete(gtMark); Directory.Delete(gtTmp, true); } catch { }
        }

        // ---- 分层断言：载荷层是两侧约好的契约（字节数 + SHA256 前 12），meta 层（readme/abi）允许随文档变 ----
        {
            string cdir = Path.Combine(baseDir, "_test\\fakevmix-contract");
            if (Directory.Exists(cdir)) Directory.Delete(cdir, true);
            Put(cdir, "vMix64.exe", Bytes("MZ"));
            Put(cdir, "DataSourceAPI.dll", Bytes("api"));
            Put(cdir, "languages\\zh.txt", Bytes("old-official"));
            List<string> clog = new List<string>();
            Action<string> cl = delegate(string s) { clog.Add(s); };
            SetupCore.Install(cdir, cl, false, SetupCore.PartPlugin);

            // 清单不写死在代码里：读 tools\pack-collect.ps1 生成的那份（唯一权威）
            string man = FindManifest(baseDir);
            if (man == null)
            {
                Console.WriteLine("skip 找不到 pack\\vmix\\manifest.txt（载荷清单），载荷比对跳过");
            }
            else
            {
                string packRoot = Path.GetDirectoryName(man);
                List<string[]> rows = new List<string[]>();
                bool shape = true;
                foreach (string raw in File.ReadAllLines(man, Encoding.UTF8))
                {
                    string line = raw.Trim();
                    if (line.Length == 0 || line.StartsWith("#")) continue;
                    string[] f = line.Split('\t');
                    long n = 0;
                    if (f.Length != 4 || !long.TryParse(f[2].Trim(), out n) || !IsHex12(f[3].Trim()))
                    { shape = false; continue; }
                    rows.Add(new string[] { f[0].Trim(), f[1].Trim(), f[2].Trim(), f[3].Trim() });
                }
                Check(rows.Count >= 10 && shape,
                      "载荷清单形状正确（组 / 路径 / 字节 / 12 位十六进制），共 " + rows.Count + " 行");

                // ① 仓库里的 pack\vmix 与清单一致（清单里 doc\readme.txt 是说明文件，我们没有，缺了就跳过）
                List<string> bad = new List<string>();
                int seen = 0;
                foreach (string[] f in rows)
                {
                    string p = Path.Combine(packRoot, f[1]);
                    if (!File.Exists(p)) continue;
                    seen++;
                    long len = new FileInfo(p).Length;
                    string hx = Sha256Hex(p);
                    if (len.ToString() != f[2] || !hx.StartsWith(f[3], StringComparison.OrdinalIgnoreCase))
                        bad.Add(f[1] + "=" + len + "/" + hx.Substring(0, 12) + "，清单 " + f[2] + "/" + f[3]);
                }
                Check(bad.Count == 0 && seen >= 7,
                      "仓库里的 pack\\vmix 与清单一致（比对 " + seen + " 个文件）"
                      + (bad.Count == 0 ? "" : "：" + string.Concat(bad.ToArray())));

                // ② 装进 vMix 目录的那几个载荷，与清单里的 vmix 组一致
                List<string> bad2 = new List<string>();
                int vmixRows = 0;
                foreach (string[] f in rows)
                {
                    if (f[0] != "vmix") continue;
                    vmixRows++;
                    string p = Path.Combine(cdir, f[1]);
                    if (!File.Exists(p)) { bad2.Add(f[1] + " 没落地"); continue; }
                    long len = new FileInfo(p).Length;
                    string hx = Sha256Hex(p);
                    if (len.ToString() != f[2] || !hx.StartsWith(f[3], StringComparison.OrdinalIgnoreCase))
                        bad2.Add(f[1] + "=" + len + "/" + hx.Substring(0, 12) + "，清单 " + f[2] + "/" + f[3]);
                }
                Check(bad2.Count == 0 && vmixRows >= 5,
                      "装进 vMix 的 " + vmixRows + " 个载荷与清单一致"
                      + (bad2.Count == 0 ? "" : "：" + string.Concat(bad2.ToArray())));
            }

            string rd = SetupCore.ReadmeText();
            int rdB = Encoding.UTF8.GetByteCount(rd);   // 中文一个字 3 字节，比字符数才有意义
            // 面向用户的使用说明：不许出现内部话术（打包/ABI/侧/契约/清单/词表管理之类）
            string[] jargon = { "打包", "ABI", "契约", "本体侧", "清单", "补丁工具", "plugin-abi" };
            string dirty = "";
            foreach (string w in jargon) if (rd.IndexOf(w, StringComparison.Ordinal) >= 0) dirty = dirty + w + " ";
            Check(rdB > 800 && rd.IndexOf("vMix 28", StringComparison.Ordinal) >= 0 && dirty.Length == 0,
                  "使用说明在包里、写明只支持 vMix 28、且不含内部话术" + (dirty.Length == 0 ? "" : "（发现：" + dirty + "）"));

            string[] anchors = Directory.GetFiles(Path.Combine(cdir, "languages"), "zh.txt.orig-*");
            Check(anchors.Length == 1, "装完留下了机器原版锚点 zh.txt.orig-*");
            SetupCore.Uninstall(cdir, delegate(string s) { }, SetupCore.PartPlugin);
            Directory.Delete(cdir, true);

            // 一个只剩锚点的目录：卸载后不该被当成「vMix 卸载了、插件文件还在」
            string odir = Path.Combine(baseDir, "_test\\fakevmix-anchor");
            if (Directory.Exists(odir)) Directory.Delete(odir, true);

            // 补丁工具的原始日志带 %TEMP% 路径与「提权账户」说法：转进本程序日志时要换成用户能看懂的话
            string g1 = SetupCore.FriendlyGtLine("提示：临时目录没删干净（%TEMP%\\gtzh-hhmk8qbs）。它可能属于提权运行时用的管理员账户，请用管理员权限删除，或直接用安装器（安装器会在提权进程里收尾）。");
            Check(g1.IndexOf("管理员账户") < 0 && g1.IndexOf("临时文件") >= 0, "补丁工具的临时目录提示换成了用户能看懂的话");
            string g2 = SetupCore.FriendlyGtLine("提示：有 2 个旧的临时目录删不掉（权限不足），可用管理员身份删除：%TEMP%\\gtzh-a");
            Check(g2.IndexOf("旧的临时目录删不掉") < 0 && g2.IndexOf("管理员身份删掉") >= 0, "旧临时目录的提示也换过话");
            Check(SetupCore.FriendlyGtLine("##STATE patched") == "##STATE patched", "不认识的日志行原样透传（##STATE 还要用）");
            Put(odir, "vMix64.exe", Bytes("MZ"));
            Put(odir, "languages\\zh.txt.orig-20261201-000000", Bytes("machine-official"));
            Check(SetupCore.CountLeftovers(odir) == 0,
                  "只有原版锚点 zh.txt.orig-* 的目录不算残留（残留数 0）");
            Directory.Delete(odir, true);
        }

        Console.WriteLine(fail == 0 ? "ALL PASS" : ("FAILURES: " + fail));
        return fail == 0 ? 0 : 1;
    }
}
