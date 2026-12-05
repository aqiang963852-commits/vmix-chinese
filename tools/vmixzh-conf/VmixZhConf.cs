// vmixzh-conf.exe — 在 vMix 的 user.config 里登记/移除「vMix 中文界面（运行时注入）」数据源。
// 用法：
//   vmixzh-conf.exe status [--config <user.config 路径>]...
//   vmixzh-conf.exe add    [--config <user.config 路径>]...
//   vmixzh-conf.exe remove [--config <user.config 路径>]...
// 不传 --config 时自动扫描 %LOCALAPPDATA%\StudioCoast_Pty_Ltd\vMix64.exe_Url_*\*\user.config
//
// 设计要点：
// 1) 只做文本手术（正则定位那两个 <setting>），不用 XmlDocument 回写，避免把用户其它设置重排。
// 2) add 时把「原始值」记进清单，remove 时按原始值精确还原 —— 不改动其它任何设置。
// 3) 全部输出为 ASCII，中文只以 \u 转义出现在源码里，避免编译器按 ANSI 读源文件导致乱码。
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

internal static class VmixZhConf
{
    // 「vMix 中文界面（运行时注入）」
    private const string FriendlyName = "vMix \u4e2d\u6587\u754c\u9762\uff08\u8fd0\u884c\u65f6\u6ce8\u5165\uff09";

    // 属性值的引号：我们写的时候用 &quot;，但 vMix 自己保存时会写成裸引号（"），
    // 所以匹配两边都要认 —— 否则会出现「status 说有、remove 说没有」这种自相矛盾。
    private const string Quote = "(?:&quot;|\u0022)";

    private const string EntryTemplate =
        "&lt;datasource friendlyName=&quot;" + FriendlyName + "&quot;&gt;" +
        "&lt;instance id=&quot;{0}&quot; title=&quot;&quot;&gt;" +
        "&lt;tables /&gt;" +
        "&lt;state&gt;&lt;xml&gt;&lt;url&gt;http://localhost/vmix-zh&lt;/url&gt;&lt;/xml&gt;&lt;/state&gt;" +
        "&lt;timer&gt;400&lt;/timer&gt;&lt;paused&gt;False&lt;/paused&gt;" +
        "&lt;/instance&gt;&lt;/datasource&gt;";

    private static int Main(string[] args)
    {
        try
        {
            if (args.Length == 0)
            {
                Usage();
                return 1;
            }

            string cmd = args[0].ToLowerInvariant();
            List<string> explicitConfigs = new List<string>();
            for (int i = 1; i < args.Length; i++)
            {
                if (string.Equals(args[i], "--config", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                {
                    explicitConfigs.Add(args[++i]);
                }
            }

            List<string> configs = explicitConfigs.Count > 0 ? explicitConfigs : FindConfigs();
            if (configs.Count == 0)
            {
                Console.WriteLine("RESULT: NO_USER_CONFIG_FOUND");
                return 2;
            }

            switch (cmd)
            {
                case "status":
                    return Status(configs);
                case "add":
                    return Add(configs);
                case "remove":
                    return Remove(configs);
                default:
                    Usage();
                    return 1;
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine("RESULT: ERROR " + ex.GetType().Name + ": " + ex.Message);
            Console.WriteLine(ex.StackTrace);
            return 3;
        }
    }

    private static void Usage()
    {
        Console.WriteLine("usage: vmixzh-conf.exe status|add|remove [--config <path>]...");
    }

    // ---------- 定位 user.config ----------
    // 只取「最近写入的那一个」：同一台机器上可能留有多个版本/多个 Url_ 目录的历史配置，
    // 只有当前正在用的那份会被 vMix 读写，往旧的里面写没有意义还会误导排错。
    //
    // 注意：优先用环境变量 LOCALAPPDATA/APPDATA，其次才回落到 SpecialFolder ——
    // SpecialFolder 走的是 Shell API，不受父进程环境变量影响，测试时无法重定向。
    private static string LocalAppDataDir()
    {
        string env = Environment.GetEnvironmentVariable("LOCALAPPDATA");
        if (!string.IsNullOrEmpty(env) && Directory.Exists(env))
            return env;
        return Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    }

    private static List<string> FindConfigs()
    {
        List<string> found = new List<string>();
        string root = Path.Combine(LocalAppDataDir(), "StudioCoast_Pty_Ltd");
        if (!Directory.Exists(root))
            return found;

        string newest = null;
        DateTime newestStamp = DateTime.MinValue;
        foreach (string exeDir in Directory.GetDirectories(root, "vMix64.exe_Url_*"))
        {
            foreach (string verDir in Directory.GetDirectories(exeDir))
            {
                string cfg = Path.Combine(verDir, "user.config");
                if (!File.Exists(cfg))
                    continue;
                DateTime stamp = File.GetLastWriteTimeUtc(cfg);
                if (newest == null || stamp > newestStamp)
                {
                    newest = cfg;
                    newestStamp = stamp;
                }
            }
        }
        if (newest != null)
            found.Add(newest);
        return found;
    }

    private static string ManifestPath()
    {
        return Path.Combine(Path.Combine(LocalAppDataDir(), "vMixZh"), "conf-backup", "manifest.tsv");
    }

    // ---------- 文本手术 ----------
    private static string GetSetting(string text, string name)
    {
        Match m = Regex.Match(
            text,
            "<setting name=\"" + Regex.Escape(name) + "\"[^>]*>\\s*<value(?:\\s*/>|>(.*?)</value>)",
            RegexOptions.Singleline);
        if (!m.Success)
            return null;
        // 自闭合 <value /> 是 .NET 对空字符串的正常序列化，不是“设置不存在”。
        return m.Groups[1].Success ? m.Groups[1].Value : string.Empty;
    }

    private static string SetSetting(string text, string name, string escapedValue)
    {
        Regex re = new Regex(
            "(<setting name=\"" + Regex.Escape(name) + "\"[^>]*>\\s*)<value(?:\\s*/>|>(.*?)</value>)",
            RegexOptions.Singleline);
        if (!re.IsMatch(text))
            return text;
        // 只改第一处；重复 setting 属于损坏配置，不应被静默批量改写。
        return re.Replace(text, delegate(Match m)
        {
            return m.Groups[1].Value + "<value>" + escapedValue + "</value>";
        }, 1);
    }

    private static string ReadText(string path)
    {
        return File.ReadAllText(path, new UTF8Encoding(false));
    }

    private static void WriteText(string path, string text)
    {
        // 2026-11-16 修复：写 user.config 之前先留一份原文件的**逐字节副本**。
        // manifest.tsv 只记录了 DataSourcesXML / DataSourcesGlobal 两项的原始值，
        // 万一写坏别的东西（BOM、行尾、其它 setting），没有原文件就没法回滚。
        try
        {
            string bakDir = Path.Combine(Path.Combine(LocalAppDataDir(), "vMixZh"), "conf-backup");
            Directory.CreateDirectory(bakDir);
            string name = Path.GetFileName(path) + "." + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ".bak";
            File.Copy(path, Path.Combine(bakDir, name), true);
            PruneBaks(bakDir);
        }
        catch (Exception ex)
        {
            // 没有完整备份就禁止写入，避免配置工具本身成为配置丢失源。
            throw new IOException("Backup failed; config was not modified: " + path, ex);
        }
        File.WriteAllText(path, text, new UTF8Encoding(false));
    }

    // user.config 里可能有推流地址，全量历史既占盘又扩大暴露面：只留最近 5 份，旧的不报错地删。
    // ponytail: 5 写死；要留更久的历史再说。
    private static void PruneBaks(string bakDir)
    {
        try
        {
            string[] files = Directory.GetFiles(bakDir, "*.bak");
            if (files.Length <= 5) return;
            Array.Sort(files, StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < files.Length - 5; i++)
            {
                try { File.Delete(files[i]); } catch { }
            }
        }
        catch { }
    }

    // manifest v2：值使用 Base64，避免原始 XML 中的制表符/换行破坏 TSV 行结构。
    private static string EncodeManifestValue(string value)
    {
        return Convert.ToBase64String(Encoding.UTF8.GetBytes(value ?? string.Empty));
    }

    private static string DecodeManifestValue(string value)
    {
        return Encoding.UTF8.GetString(Convert.FromBase64String(value));
    }

    private static bool TryParseManifestLine(string line, out string cfg, out string globalValue, out string xmlValue)
    {
        cfg = null;
        globalValue = null;
        xmlValue = null;
        if (string.IsNullOrEmpty(line))
            return false;
        string[] parts = line.Split('\t');
        if (parts.Length >= 4 && parts[1] == "B64")
        {
            cfg = parts[0];
            globalValue = DecodeManifestValue(parts[2]);
            xmlValue = DecodeManifestValue(parts[3]);
            return true;
        }
        // 兼容旧版三列清单。
        if (parts.Length >= 3)
        {
            cfg = parts[0];
            globalValue = parts[1];
            xmlValue = parts[2];
            return true;
        }
        return false;
    }

    private static string ManifestConfigPath(string line)
    {
        int tab = line == null ? -1 : line.IndexOf('\t');
        return tab > 0 ? line.Substring(0, tab) : string.Empty;
    }

    // 把「我们的数据源条目」从 XML 片段里抠掉（条目自身不含嵌套 <datasource>，非贪婪即可）
    // 返回的串若已是空的 <datasources></datasources> / <datasources />，统一成 &lt;datasources /&gt;
    private static string ScrubEntry(string escapedSourcesXml)
    {
        if (escapedSourcesXml == null)
            return null;

        string pattern =
            "&lt;datasource friendlyName=" + Quote + Regex.Escape(FriendlyName) + Quote + "&gt;.*?&lt;/datasource&gt;";
        string scrubbed = Regex.Replace(escapedSourcesXml, pattern, string.Empty, RegexOptions.Singleline);

        string t = scrubbed.Trim();
        if (t.Length == 0)
            return "&lt;datasources /&gt;";
        if (t == "&lt;datasources&gt;&lt;/datasources&gt;" || t == "&lt;datasources&gt; &lt;/datasources&gt;")
            return "&lt;datasources /&gt;";
        return scrubbed;
    }

    private static bool IsEmptyDatasources(string escapedSourcesXml)
    {
        string t = (escapedSourcesXml ?? string.Empty).Trim();
        return t.Length == 0 || t == "&lt;datasources /&gt;" || t == "&lt;datasources/&gt;"
            || t == "&lt;datasources&gt;&lt;/datasources&gt;";
    }

    private static string MergeEntry(string escapedSourcesXml, out bool changed)
    {
        changed = false;
        if (escapedSourcesXml == null)
            return null;
        if (escapedSourcesXml.IndexOf(FriendlyName, StringComparison.Ordinal) >= 0)
            return escapedSourcesXml;

        string entry = string.Format(CultureInfo.InvariantCulture, EntryTemplate, Guid.NewGuid().ToString("D"));
        changed = true;

        // 空值 / <datasources /> → 直接给一份完整的
        string trimmed = escapedSourcesXml.Trim();
        if (trimmed.Length == 0 || trimmed == "&lt;datasources /&gt;" || trimmed == "&lt;datasources/&gt;")
            return "&lt;datasources&gt;" + entry + "&lt;/datasources&gt;";

        int close = escapedSourcesXml.LastIndexOf("&lt;/datasources&gt;", StringComparison.Ordinal);
        if (close >= 0)
            return escapedSourcesXml.Substring(0, close) + entry + escapedSourcesXml.Substring(close);

        // 认不出的结构：不动它
        changed = false;
        return escapedSourcesXml;
    }

    // ---------- 三个动作 ----------
    private static int Status(List<string> configs)
    {
        foreach (string cfg in configs)
        {
            string text = ReadText(cfg);
            string xml = GetSetting(text, "DataSourcesXML");
            string global = GetSetting(text, "DataSourcesGlobal");
            bool has = xml != null && xml.IndexOf(FriendlyName, StringComparison.Ordinal) >= 0;
            Console.WriteLine("CONFIG " + cfg);
            Console.WriteLine("  DataSourcesGlobal = " + (global ?? "(missing)"));
            Console.WriteLine("  entry present     = " + has);
        }
        Console.WriteLine("RESULT: OK");
        return 0;
    }

    private static int Add(List<string> configs)
    {
        string manifest = ManifestPath();
        Directory.CreateDirectory(Path.GetDirectoryName(manifest));

        List<string> manifestLines = new List<string>();
        if (File.Exists(manifest))
            manifestLines.AddRange(File.ReadAllLines(manifest, Encoding.UTF8));

        int touched = 0;
        int failed = 0;
        foreach (string cfg in configs)
        {
            string text = ReadText(cfg);
            string origXml = GetSetting(text, "DataSourcesXML");
            string origGlobal = GetSetting(text, "DataSourcesGlobal");
            if (origXml == null || origGlobal == null)
            {
                Console.WriteLine("ERROR (settings not found): " + cfg);
                failed++;
                continue;
            }

            bool changed;
            string merged = MergeEntry(origXml, out changed);
            bool alreadyPresent = origXml.IndexOf(FriendlyName, StringComparison.Ordinal) >= 0;
            if (merged == null || (!changed && !alreadyPresent))
            {
                // 认不出结构时绝不写 Global=True 或虚报成功。
                Console.WriteLine("ERROR (unrecognized DataSourcesXML; file not modified): " + cfg);
                failed++;
                continue;
            }

            string updated = SetSetting(text, "DataSourcesXML", merged);
            updated = SetSetting(updated, "DataSourcesGlobal", "True");
            string verifyXml = GetSetting(updated, "DataSourcesXML");
            string verifyGlobal = GetSetting(updated, "DataSourcesGlobal");
            if (verifyXml == null || verifyXml.IndexOf(FriendlyName, StringComparison.Ordinal) < 0 || verifyGlobal != "True")
            {
                Console.WriteLine("ERROR (could not update both settings; file not modified): " + cfg);
                failed++;
                continue;
            }

            // 首次接触这个文件时记录原始值，供卸载还原。
            bool recorded = false;
            foreach (string line in manifestLines)
            {
                if (line.StartsWith(cfg + "\t", StringComparison.OrdinalIgnoreCase))
                {
                    recorded = true;
                    break;
                }
            }
            if (!recorded)
            {
                string cleanXml = alreadyPresent ? ScrubEntry(origXml) : origXml;
                string cleanGlobal = (alreadyPresent && IsEmptyDatasources(cleanXml)) ? "False" : origGlobal;
                manifestLines.Add(cfg + "\tB64\t" + EncodeManifestValue(cleanGlobal) + "\t" + EncodeManifestValue(cleanXml));
            }

            if (!string.Equals(updated, text, StringComparison.Ordinal))
            {
                WriteText(cfg, updated);
                touched++;
            }
            Console.WriteLine((changed ? "ADDED  " : "OK     ") + cfg);
        }

        File.WriteAllLines(manifest, manifestLines.ToArray(), new UTF8Encoding(false));
        Console.WriteLine("BACKUP " + manifest);
        Console.WriteLine((failed == 0 ? "RESULT: OK" : "RESULT: ERROR") + " touched=" + touched + " failed=" + failed);
        return failed == 0 ? 0 : 4;
    }

    private static int Remove(List<string> configs)
    {
        // 无论有没有清单，都要先「把我们的条目抠掉」——
        // 清单只是用来把 DataSourcesGlobal 还原成安装前的值，不是"还原"的唯一依据。
        // 否则一旦清单里的原始值本身就带着我们的条目（之前手工加过），卸载就等于没卸。
        string manifest = ManifestPath();
        Dictionary<string, string[]> originals = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        List<string> oldManifestLines = new List<string>();
        if (File.Exists(manifest))
        {
            oldManifestLines.AddRange(File.ReadAllLines(manifest, Encoding.UTF8));
            foreach (string line in oldManifestLines)
            {
                string cfg;
                string globalValue;
                string xmlValue;
                if (TryParseManifestLine(line, out cfg, out globalValue, out xmlValue))
                    originals[cfg] = new string[] { globalValue, xmlValue };
            }
        }

        int restored = 0;
        HashSet<string> processed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string cfg in configs)
        {
            if (!File.Exists(cfg))
                continue;
            string text = ReadText(cfg);
            string curXml = GetSetting(text, "DataSourcesXML");
            string curGlobal = GetSetting(text, "DataSourcesGlobal");
            if (curXml == null)
            {
                Console.WriteLine("SKIP (no DataSourcesXML): " + cfg);
                continue;
            }

            string scrubbed = ScrubEntry(curXml);
            string newGlobal = curGlobal;

            string[] orig;
            bool haveOrig = originals.TryGetValue(cfg, out orig);
            bool canRestoreExact = haveOrig && orig[1].IndexOf(FriendlyName, StringComparison.Ordinal) < 0;
            if (canRestoreExact)
            {
                // 清单里的原始值本来就是干净的 → 两个设置都精确还原
                newGlobal = orig[0];
            }
            else if (IsEmptyDatasources(scrubbed))
            {
                // 抠完什么数据源都不剩 → 关掉"在全局设置中保存数据源"，回到默认
                newGlobal = "False";
            }

            string updated = SetSetting(text, "DataSourcesXML", canRestoreExact ? orig[1] : scrubbed);
            if (newGlobal != null)
                updated = SetSetting(updated, "DataSourcesGlobal", newGlobal);

            if (!string.Equals(updated, text, StringComparison.Ordinal))
            {
                WriteText(cfg, updated);
                restored++;
                Console.WriteLine("SCRUBBED " + cfg + "  global -> " + (newGlobal ?? "(unchanged)"));
            }
            else
            {
                Console.WriteLine("CLEAN    " + cfg + "  (no entry found)");
            }
            processed.Add(cfg);
        }

        // 只删除本次实际处理过的配置条目；未选择或不存在的配置仍保留原始值备份。
        List<string> remaining = new List<string>();
        foreach (string line in oldManifestLines)
        {
            string cfg = ManifestConfigPath(line);
            if (cfg.Length == 0 || !processed.Contains(cfg))
                remaining.Add(line);
        }
        try
        {
            if (remaining.Count > 0)
                File.WriteAllLines(manifest, remaining.ToArray(), new UTF8Encoding(false));
            else
            {
                File.Delete(manifest);
                string dir = Path.GetDirectoryName(manifest);
                if (Directory.Exists(dir) && Directory.GetFileSystemEntries(dir).Length == 0)
                    Directory.Delete(dir);
            }
        }
        catch
        {
        }

        Console.WriteLine("RESULT: OK restored=" + restored);
        return 0;
    }
}
