// vMix 插件式汉化 · 绿色版（本体：插件式汉化 / GT：字幕设计器汉化，各自独立安装、卸载）
using System;
using System.Diagnostics;
using System.Drawing;
using System.Security.Principal;
using System.Threading;
using System.Windows.Forms;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        string auto = null;
        string hint = null;
        bool backup = false;
        bool fromUac = false;
        string launcher = null;   // 提权前那一边的账户名，用来发现「提权到了别人的账户」
        string logPath = null;    // 提权子进程把日志写到这个文件，交回给父窗口
        bool quiet = false;       // 提权子进程办事时不开窗口
        bool restoreZh = false;   // 提权子进程卸载完，要不要连 zh.txt 一起还原
        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i].ToLowerInvariant();
            if ((a == "--elevated" || a == "/elevated") && i + 1 < args.Length) { auto = args[i + 1].ToLowerInvariant(); fromUac = true; }
            else if ((a == "--dir" || a == "/dir") && i + 1 < args.Length) hint = args[++i];
            else if (a == "--backup-dict" || a == "/backup-dict") backup = true;
            else if ((a == "--user" || a == "/user") && i + 1 < args.Length) launcher = args[++i];
            else if ((a == "--log" || a == "/log") && i + 1 < args.Length) logPath = args[++i];
            else if (a == "--quiet" || a == "/quiet") quiet = true;
            else if (a == "--restore-zh" || a == "/restore-zh") restoreZh = true;
            else if ((a == "--gt-src" || a == "/gt-src") && i + 1 < args.Length) SetupCore.SetGtSource(args[++i]);
            else if (a == "install" || a == "uninstall"
                || a == "install-plugin" || a == "uninstall-plugin"
                || a == "install-gt" || a == "uninstall-gt") auto = a;
            else if (a == "clean" || a == "--clean" || a == "/clean") auto = "uninstall";
        }
        if (quiet && auto != null && !string.IsNullOrEmpty(logPath))
        {
            // 提权子进程：只干活，不开窗口
            SetupCore.RunQuiet(auto, hint, launcher, logPath, restoreZh);
            return;
        }
        // 单实例锁只罩 GUI 主窗口：提权子进程走上面的 --quiet 分支，不能挡（挡了 UAC 流程就断）。
        bool createdNew;
        using (Mutex single = new Mutex(true, "vMixHanhuaSetupGui", out createdNew))
        {
            if (!createdNew)
            {
                MessageBox.Show("本程序已经在运行，请先关掉那个窗口。", "vMix 汉化",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm(auto, hint, backup, fromUac, launcher));
        }
    }
}

internal sealed class MainForm : Form
{
    private readonly string _auto;
    private readonly string _hint;
    private readonly bool _backup;
    private readonly bool _fromUac;
    private readonly string _launcherUser;
    private readonly CheckBox _chkPause = new CheckBox();
    private readonly CheckBox _chkNoHover = new CheckBox();
    private bool _loading;
    private readonly Label _pathLabel = new Label();
    private readonly Label _stateLabel = new Label();
    private readonly Label _hintLabel = new Label();
    private readonly Label _gtLabel = new Label();
    private readonly Label _toggleNote = new Label();
    private readonly Button _btnPluginOn = new Button();
    private readonly Button _btnPluginOff = new Button();
    private readonly Button _btnGtOn = new Button();
    private readonly Button _btnGtOff = new Button();
    private readonly Button _btnGtSrc = new Button();   // 没内置 GT 载荷时：让用户指一个自己打好的 GT 目录
    private readonly Button _btnReadme = new Button();
    private readonly Button _btnSave = new Button();
    private readonly Button _btnUpdate = new Button();   // 检查更新：点了才联网
    private readonly TextBox _log = new TextBox();
    private string _vmix;
    private float _s = 1f;          // 本机 DPI 缩放系数（96 DPI = 1）
    private bool _restoreZh;        // 这次卸载要不要连 languages\zh.txt 一起还原（提权前问过用户）
    private bool _pluginInstalled;  // 这次跑的是「装本体」——结束时核对账户有没有串
    private string _childUser;      // 提权进程实际用的账户（提权一侧回报）

    internal MainForm(string auto, string hint, bool backup, bool fromUac)
        : this(auto, hint, backup, fromUac, null) { }

    internal MainForm(string auto, string hint, bool backup, bool fromUac, string launcherUser)
    {
        _auto = auto;
        _hint = hint;
        _backup = backup;
        _fromUac = fromUac;
        _launcherUser = launcherUser;
        Text = "vMix 插件式汉化 V2026-12-10.1 · deepseek / A Qiang";
        StartPosition = FormStartPosition.CenterScreen;
        MaximizeBox = false;
        Font = new Font("Microsoft YaHei UI", 10f);
        AutoScaleMode = AutoScaleMode.None;   // 布局自己按 DPI 放大（AutoScaleMode 会同时缩放字体，反而乱）
        try
        {
            using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) _s = g.DpiX / 96f;
        }
        catch { _s = 1f; }
        if (_s < 1f) _s = 1f;   // 100% 以下不缩，别让窗口比字还小

        int lh = TextRenderer.MeasureText("汉", Font).Height;   // 真实行高（DPI 变了它跟着变）
        int pad = S(22), w = S(740), btnW = S(104), gap = S(10);
        int y = 12;

        Label title = new Label();
        title.Text = "vMix 插件式汉化";
        title.Font = new Font("Microsoft YaHei UI", 15f, FontStyle.Bold);
        title.SetBounds(pad, y, w, lh + 20);
        Controls.Add(title);
        y += lh + 26;

        // 名字里带不下的「怎么汉化的」，一行讲清：本体是插件、GT 是换文件
        Label way = new Label();
        way.Text = "仅支持 vMix 28.x　主界面用插件加载中文　GT 字幕设计器换文件";
        way.ForeColor = Color.FromArgb(110, 110, 110);
        way.SetBounds(pad, y, w, lh + 6);
        Controls.Add(way);
        y += lh + 14;

        _pathLabel.SetBounds(pad, y, w, lh + 4);
        _pathLabel.ForeColor = Color.FromArgb(70, 70, 70);
        _pathLabel.AutoEllipsis = true;
        Controls.Add(_pathLabel);
        y += lh + 6;

        _stateLabel.SetBounds(pad, y, w, lh + 4);
        Controls.Add(_stateLabel);
        y += lh + 6;

        // 只在「写不了用户目录」这类需要用户动手的情况下出现，平时不占视觉
        _hintLabel.SetBounds(pad, y, w, lh * 3 + 10);
        _hintLabel.ForeColor = Color.Firebrick;
        _hintLabel.Visible = false;
        Controls.Add(_hintLabel);
        y += lh * 3 + 16;

        int btnH = lh + S(22);
        int labelW = w - (btnW * 2 + gap);

        // 第一组：本体汉化插件
        Label pluginLabel = RowLabel("vMix 主界面汉化（插件方式）", pad, y, labelW, lh);
        Controls.Add(pluginLabel);
        _btnPluginOn.Text = "安装";
        _btnPluginOn.Font = new Font("Microsoft YaHei UI", 10f, FontStyle.Bold);
        _btnPluginOn.SetBounds(pad + labelW, y, btnW, btnH);
        _btnPluginOn.Click += delegate { OnInstall(SetupCore.PartPlugin); };
        Controls.Add(_btnPluginOn);
        _btnPluginOff.Text = "卸载";
        _btnPluginOff.SetBounds(pad + labelW + btnW + gap, y, btnW, btnH);
        _btnPluginOff.Click += delegate { OnUninstall(SetupCore.PartPlugin); };
        Controls.Add(_btnPluginOff);
        y += btnH + 8;

        // 第二组：GT 字幕设计器
        _gtLabel.Text = "GT 字幕设计器（整套替换文件）";
        _gtLabel.SetBounds(pad, y + (btnH - lh) / 2, labelW, lh + 4);
        Controls.Add(_gtLabel);
        _btnGtOn.Text = "安装";
        _btnGtOn.Font = new Font("Microsoft YaHei UI", 10f, FontStyle.Bold);
        _btnGtOn.SetBounds(pad + labelW, y, btnW, btnH);
        _btnGtOn.Click += delegate { OnInstall(SetupCore.PartGt); };
        Controls.Add(_btnGtOn);
        _btnGtOff.Text = "卸载";
        _btnGtOff.SetBounds(pad + labelW + btnW + gap, y, btnW, btnH);
        _btnGtOff.Click += delegate { OnUninstall(SetupCore.PartGt); };
        Controls.Add(_btnGtOff);
        y += btnH + 10;

        // 本版没内置 GT 文件（版权）：让用户指一个用补丁工具打好的目录
        // 只有「既没内置文件、也没带补丁工具」时才需要用户自己指目录
        if (!SetupCore.HasEmbeddedGt() && !SetupCore.HasGtPatcher())
        {
            _btnGtSrc.Text = "选择 GT 汉化文件目录…";
            _btnGtSrc.SetBounds(pad, y, S(280), btnH);
            _btnGtSrc.Click += delegate { OnPickGtSrc(); };
            Controls.Add(_btnGtSrc);
            y += btnH + 10;
        }

        _btnReadme.Text = "使用说明";
        _btnReadme.SetBounds(pad, y, S(150), btnH);
        _btnReadme.Click += delegate { OnReadme(); };
        Controls.Add(_btnReadme);

        _btnSave.Text = "另存日志";
        _btnSave.SetBounds(pad + S(158), y, S(120), btnH);
        _btnSave.Click += delegate { SaveLog(); };
        Controls.Add(_btnSave);
        _btnUpdate.Text = "检查更新";
        _btnUpdate.SetBounds(pad + S(286), y, S(110), btnH);
        _btnUpdate.Click += delegate { OnCheckUpdate(); };
        Controls.Add(_btnUpdate);
        y += btnH + 12;

        Label tip = new Label();
        tip.Text = "安装 / 卸载都要管理员权限（弹一次 UAC）；两部分互不影响，只想装一个也点各自的按钮。\r\n被覆盖的词表会自动备份成 .bak-时间日期，卸载时也不会丢你改过的词。";
        tip.SetBounds(pad, y, w, lh * 2 + 6);
        tip.ForeColor = Color.FromArgb(70, 70, 70);
        Controls.Add(tip);
        y += lh * 2 + 14;

        _chkPause.Text = "暂停汉化：约 5 秒后还原成英文（不用重启）";
        _chkPause.SetBounds(pad, y, w, lh + 6);
        _chkPause.CheckedChanged += delegate
        {
            if (_loading) return;
            SetFlag("pause.flag", _chkPause.Checked,
                "已暂停汉化。约 5 秒后 vMix 里会变回英文。\r\n  说明：vMix 自带语言文件（languages\\zh.txt）提供的那部分仍是中文，表格表头也不还原。\r\n  要全部英文：卸载，或按使用说明里的办法还原 zh.txt。",
                "已恢复汉化。约 5 秒后新打开的窗口继续显示中文。");
        };
        Controls.Add(_chkPause);
        y += lh + 10;

        _chkNoHover.Text = "关闭中文悬停提示（鼠标停上去不再弹中文）";
        _chkNoHover.SetBounds(pad, y, w, lh + 6);
        _chkNoHover.CheckedChanged += delegate
        {
            if (_loading) return;
            SetFlag("no-hover.flag", _chkNoHover.Checked,
                "已关闭悬停提示，约 5 秒生效。",
                "已恢复悬停提示，约 5 秒生效。");
        };
        Controls.Add(_chkNoHover);
        y += lh + 6;

        _toggleNote.ForeColor = Color.FromArgb(110, 110, 110);
        _toggleNote.SetBounds(pad + lh, y, w - lh, lh + 6);
        _toggleNote.AutoEllipsis = true;
        Controls.Add(_toggleNote);
        y += lh + 16;

        // 矮屏 / 高缩放：先把日志框压小，再不行让整窗可滚动，别让按钮和免责声明跑到屏幕外
        int maxH = 900;
        try { maxH = Screen.PrimaryScreen.WorkingArea.Height - 40; } catch { }
        int logH = S(240);
        int estH = y + logH + 12 + (lh * 2 + 6) + pad;
        if (estH > maxH) logH = Math.Max(S(120), logH - (estH - maxH));
        _log.SetBounds(pad, y, w, logH);
        _log.Multiline = true;
        _log.ReadOnly = true;
        _log.ScrollBars = ScrollBars.Vertical;
        _log.BackColor = Color.White;
        _log.BorderStyle = BorderStyle.FixedSingle;
        _log.Font = new Font("Microsoft YaHei UI", 10.5f);
        Controls.Add(_log);
        y += logH + 12;

        Label disc = new Label();
        disc.Text = "免责声明：本插件仅供学习与研究使用；正式直播或录制前请自行充分测试，不对播出结果作任何保证。";
        disc.ForeColor = Color.FromArgb(110, 110, 110);
        disc.SetBounds(pad, y, w, lh * 2 + 6);
        Controls.Add(disc);
        y += lh * 2 + 6 + pad;

        // 排完再定窗口高度；比屏幕还高就封顶 + 滚动条兜底
        int h = y;
        if (h > maxH) { AutoScroll = true; h = maxH; }
        ClientSize = new Size(pad * 2 + w, h);

        Load += delegate { RefreshState(); LoadToggles(); };
        Shown += delegate { if (_auto != null) BeginInvoke((MethodInvoker)delegate { RunVerb(_auto); }); };
    }

    private int S(int v) { return (int)Math.Round(v * _s); }

    private static Label RowLabel(string text, int x, int y, int width, int lh)
    {
        Label l = new Label();
        l.Text = text;
        l.SetBounds(x, y + (lh + 22 - lh) / 2, width, lh + 4);
        return l;
    }

    private static string CurrentUserName()
    {
        try
        {
            using (WindowsIdentity id = WindowsIdentity.GetCurrent())
                return id == null ? null : id.Name;
        }
        catch { return null; }
    }

    private static bool IsAdmin()
    {
        try
        {
            using (WindowsIdentity id = WindowsIdentity.GetCurrent())
                return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch { return false; }
    }

    private void Log(string s)
    {
        if (InvokeRequired) { BeginInvoke((MethodInvoker)delegate { Log(s); }); return; }
        _log.AppendText(s + "\r\n");
    }

    private void RefreshState()
    {
        // 不内置 GT 文件时自己找：上次选的、程序旁的 GT\、%APPDATA%\vMixZh\GT
        if (SetupCore.GtSource() == null && !SetupCore.HasEmbeddedGt() && !SetupCore.HasGtPatcher())
        {
            string auto = SetupCore.AutoGtSource();
            if (auto != null) SetupCore.SetGtSource(auto);
        }
        // 明确指到残留目录（--dir 或把本工具放进残留目录）时，按残留处理，不再去注册表找 vMix
        bool hintHasLeft = SetupCore.HintIsLeftover(_hint);
        _vmix = hintHasLeft ? null : SetupCore.FindVmix(_hint);
        if (_vmix == null)
        {
            // vMix 被卸载了，但本插件写进它目录的文件还在（vMix 的卸载程序不认识这些文件）
            string left = hintHasLeft ? _hint : SetupCore.FindLeftovers(Application.StartupPath);
            if (left != null)
            {
                int n = SetupCore.CountLeftovers(left);
                _vmix = left;
                _pathLabel.Text = "vMix 目录：未找到（vMix 已卸载或已移走）";
                _stateLabel.Text = "状态：发现本插件残留 " + n + " 个文件，点「清理残留」可删掉";
                _stateLabel.ForeColor = Color.Firebrick;
                _btnPluginOn.Enabled = false;
                _btnPluginOff.Text = "清理残留";
                _btnPluginOff.Enabled = true;
                _btnGtOn.Enabled = false;
                _btnGtOff.Enabled = false;
                _gtLabel.Text = "GT 字幕设计器（这个目录里已经没有 vMix）";
                SetTogglesEnabled(false);
                _toggleNote.Text = "↑ 没有 vMix，开关不可用。";
                _hintLabel.Text = "残留位置：" + left + "  —— 只删本插件自己的文件，别的文件一律不动。";
                _hintLabel.Visible = true;
                Log("没找到 vMix，但在 " + left + " 发现本插件残留 " + n + " 个文件。");
                Log("点「清理残留」只删本工具装进去的文件：datasources\\ZhUiDataSource.dll、languages\\zh-ext.txt / zh-override.txt / zh-msg.txt 与它们的备份、%APPDATA%\\vMixZh 里本工具放过的文件（含旧版本留下的），以及 %LOCALAPPDATA%\\vMixZh\\logs 里的插件日志。你自己放进这些目录的文件一律不动。");
                return;
            }
            _pathLabel.Text = "vMix 目录：未找到（请确认已安装 vMix，或把本工具放进 vMix 目录再运行）";
            _stateLabel.Text = "状态：无法判断";
            _stateLabel.ForeColor = Color.Firebrick;
            _btnPluginOn.Enabled = false;
            _btnPluginOff.Text = "卸载";
            _btnPluginOff.Enabled = false;
            _btnGtOn.Enabled = false;
            _btnGtOff.Enabled = false;
            SetTogglesEnabled(false);
            _toggleNote.Text = "↑ 没有 vMix，开关不可用。";
            return;
        }
        _btnPluginOff.Text = "卸载";
        _pathLabel.Text = "vMix 目录：" + _vmix;
        bool on = SetupCore.IsInstalled(_vmix);
        bool gtPayload = SetupCore.HasGtPayload();
        bool gtPatcher = SetupCore.HasGtPatcher();
        bool gtUsable = gtPayload || gtPatcher;
        bool gtHere = SetupCore.GtPresent(_vmix) && gtUsable;
        bool gtOn = gtHere && SetupCore.GtInstalled(_vmix);
        string gtText = !gtUsable
                ? "这一版没带 GT 汉化"
            : gtHere ? (gtOn ? (gtPayload ? "已汉化" : "已汉化（就地补丁）") : "未汉化（非本工具所改）")
            : "这台 vMix 没有 GT 目录";
        // 「文件装着」和「vMix 真会用上它」是两件事：dll 在、数据源没登记，界面照样是英文
        bool regBad = false;
        string pluginText;
        if (!on)
        {
            pluginText = "未安装 / 版本不一致";
        }
        else
        {
            bool? reg = SetupCore.IsRegistered();
            if (reg == false)
            {
                pluginText = "文件已装，但数据源没登记（界面不会变中文）";
                regBad = true;
            }
            else if (reg == null)
            {
                pluginText = "已安装（登记状态未知）";
            }
            else
            {
                pluginText = "已安装";
            }
        }
        _stateLabel.Text = "主界面：" + pluginText + "　　GT 字幕：" + gtText;
        _stateLabel.ForeColor = regBad ? Color.Firebrick
            : (on && (!gtHere || gtOn)) ? Color.SeaGreen : Color.DarkOrange;

        // 装/卸各自独立：已经装着的就只亮「卸载」，没装的只亮「安装」
        _btnPluginOn.Enabled = !on;
        _btnPluginOff.Enabled = on;
        _btnGtOn.Enabled = gtHere && !gtOn;
        _btnGtOff.Enabled = gtOn;
        _gtLabel.Text = !gtUsable ? "GT 字幕设计器（这一版没带 GT 汉化）"
            : gtHere ? (gtPayload ? "GT 字幕设计器（整套替换文件）" : "GT 字幕设计器（安装时就地打补丁）")
            : "GT 字幕设计器（这台 vMix 没有 GT）";

        // 两个开关改的是插件的运行时行为：插件没装就没有东西可暂停
        SetTogglesEnabled(on);
        _toggleNote.Text = on
            ? "↑ 开关只管 vMix 插件；GT 想回英文点它的「卸载」。"
            : "↑ 先用「本体汉化插件 → 安装」，这两个开关才可用。";

        if (!CanWriteFlagDir())
        {
            // 非管理员进程在这台机器上写不了用户目录：两个开关会失败，提前讲清楚怎么弄
            _hintLabel.Text = "提示：两个开关需要管理员权限。关掉本窗口 → 右键本程序 →「以管理员身份运行」。";
            _hintLabel.Visible = true;
            if (on)
            {
                Log("提示：当前权限写不了 %APPDATA%\\vMixZh，所以下面两个开关会失败（安装 / 卸载不受影响）。");
                Log("  做法：关掉本窗口 → 右键本程序 →「以管理员身份运行」。");
            }
        }
        else if (regBad)
        {
            _hintLabel.Text = "插件文件装好了，但数据源还没登记 —— 界面不会变中文。\r\n"
                + "补救：vMix「设置」→「系统选项」勾上「在全局设置中保存数据源」→ 确定；\r\n"
                + "再在数据源列表点「+」加「vMix 中文界面（运行时注入）」→ 重启 vMix";
            _hintLabel.Visible = true;
            Log("提示：插件 dll 在，但数据源没登记上。上面这段补救步骤做完还不行，点一次「卸载」再「安装」重试登记。");
        }
        else
        {
            _hintLabel.Visible = false;
        }
    }

    private void SetTogglesEnabled(bool on)
    {
        _chkPause.Enabled = on;
        _chkNoHover.Enabled = on;
    }

    private static bool CanWriteFlagDir()
    {
        try
        {
            // 只探能不能在用户目录里写文件，不建目录（还没装插件时不该留下空目录）
            string dir = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string probe = System.IO.Path.Combine(dir, ".wtest-" + Guid.NewGuid().ToString("N"));
            System.IO.File.WriteAllText(probe, "x");
            System.IO.File.Delete(probe);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static string FlagPath(string name)
    {
        string dir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "vMixZh");
        return System.IO.Path.Combine(dir, name);
    }

    private void LoadToggles()
    {
        _loading = true;
        try
        {
            _chkPause.Checked = System.IO.File.Exists(FlagPath("pause.flag"));
            _chkNoHover.Checked = System.IO.File.Exists(FlagPath("no-hover.flag"));
        }
        catch { }
        _loading = false;
    }

    private void SetFlag(string name, bool on, string onMsg, string offMsg)
    {
        try
        {
            string p = FlagPath(name);
            if (on)
            {
                System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(p));
                System.IO.File.WriteAllText(p, "");
                Log(onMsg);
            }
            else
            {
                if (System.IO.File.Exists(p)) System.IO.File.Delete(p);
                Log(offMsg);
            }
        }
        catch (Exception ex)
        {
            Log("! 开关没写成：" + ex.Message);
            if (ex is UnauthorizedAccessException)
            {
                Log("  原因：当前权限不够。这台电脑上，非管理员的程序不能写用户目录。");
                Log("  做法：关掉本窗口 → 右键本程序 →「以管理员身份运行」，再勾一次。");
                _hintLabel.Text = "提示：两个开关需要管理员权限。关掉本窗口 → 右键本程序 →「以管理员身份运行」。";
                _hintLabel.Visible = true;
            }
            _loading = true;
            try
            {
                _chkPause.Checked = System.IO.File.Exists(FlagPath("pause.flag"));
                _chkNoHover.Checked = System.IO.File.Exists(FlagPath("no-hover.flag"));
            }
            catch { }
            _loading = false;
        }
    }

    private static string NameOf(int parts)
    {
        if (parts == SetupCore.PartPlugin) return "本体汉化插件";
        if (parts == SetupCore.PartGt) return "GT 字幕汉化";
        return "本体汉化插件 + GT 字幕汉化";
    }

    private static int PartsOf(string verb)
    {
        if (verb.EndsWith("-plugin", StringComparison.Ordinal)) return SetupCore.PartPlugin;
        if (verb.EndsWith("-gt", StringComparison.Ordinal)) return SetupCore.PartGt;
        return SetupCore.PartAll;
    }

    private static bool IsInstallVerb(string verb)
    {
        return verb.StartsWith("install", StringComparison.Ordinal);
    }

    private void OnInstall(int parts)
    {
        if (_vmix == null) { RefreshState(); return; }
        if (!EnsureNoVmix()) return;
        _restoreZh = false;
        string verb = parts == SetupCore.PartGt ? "install-gt" : parts == SetupCore.PartPlugin ? "install-plugin" : "install";
        if (!ConfirmGtVersion(parts)) { Log("已取消 GT 字幕汉化安装（GT 版本与本汉化的不一致）。"); return; }
        if (!IsAdmin() && !CanWrite()) { Elevate(verb, parts, true); return; }
        RunVerb(verb);
    }

    private void OnUninstall(int parts)
    {
        if (_vmix == null) { RefreshState(); return; }
        bool leftover = !SetupCore.IsVmixDir(_vmix);
        string ask;
        string cap;
        if (leftover)
        {
            ask = "清理残留：只删本插件的文件（含 languages\\zh.txt 与备份，因为 vMix 已不在这个目录）。继续？";
            cap = "确认清理残留";
        }
        else if (parts == SetupCore.PartPlugin)
        {
            ask = "卸载 vMix 主界面汉化：删掉插件与中文词表，保留 languages\\zh.txt 与备份。继续？";
            cap = "卸载 vMix 主界面汉化";
        }
        else if (parts == SetupCore.PartGt)
        {
            ask = "卸载 GT 字幕汉化：把 GT 目录里的两个文件换回英文原版（用 .bak 备份）。继续？";
            cap = "卸载 GT 字幕汉化";
        }
        else
        {
            ask = "卸载只删除本插件装进去的文件，并还原 GT 英文原版。继续？";
            cap = "确认卸载";
        }
        if (MessageBox.Show(ask, cap, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        // 还原 zh.txt 要写 vMix 目录，必须让提权那一侧去做，所以先问清楚、把答案带过去
        _restoreZh = false;
        if (!leftover && (parts & SetupCore.PartPlugin) != 0 && SetupCore.IsVmixDir(_vmix)
            && SetupCore.NewestZhBackup(_vmix) != null)
        {
            _restoreZh = MessageBox.Show("vMix 自带的 languages\\zh.txt 现在是精修中文版（比官方机翻好用，菜单和提示仍是中文）。\n"
                + "这次卸载要连它一起还原成官方机翻原版吗？\n\n"
                + "是 = 还原成官方机翻　　否 = 保留精修版（推荐）", "languages\\zh.txt 要一起还原吗",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes;
        }
        string verb = leftover ? "uninstall"
            : parts == SetupCore.PartGt ? "uninstall-gt"
            : parts == SetupCore.PartPlugin ? "uninstall-plugin" : "uninstall";
        if (!IsAdmin() && !CanWrite()) { Elevate(verb, parts, false); return; }
        RunVerb(verb);
    }

    private bool CanWrite()
    {
        try
        {
            string dir = System.IO.Path.Combine(_vmix, "datasources");
            if (!System.IO.Directory.Exists(dir)) dir = _vmix;
            string probe = System.IO.Path.Combine(dir, ".wtest-" + Guid.NewGuid().ToString("N"));
            System.IO.File.WriteAllText(probe, "x");
            System.IO.File.Delete(probe);
            return true;
        }
        catch { return false; }
    }

    /// <summary>GT 版本对不上时先问一句：整文件替换，装错了 GT 会打不开。</summary>
    private bool ConfirmGtVersion(int parts)
    {
        if ((parts & SetupCore.PartGt) == 0) return true;
        if (!SetupCore.GtPresent(_vmix) || SetupCore.GtInstalled(_vmix)) return true;
        string v = SetupCore.GtFileVersion(_vmix);
        if (string.IsNullOrEmpty(v) || v.StartsWith(SetupCore.GtVersion, StringComparison.Ordinal)) return true;
        return MessageBox.Show(
            "这台机器的 GT 设计器是 " + v + "，本汉化是按 " + SetupCore.GtVersion + " 做的。\r\n"
            + "版本对不上时整文件替换有可能让 GT 打不开（随时可以用本窗口的「卸载」换回英文原版）。\r\n\r\n"
            + "仍然安装 GT 字幕汉化吗？", "GT 版本不一致",
            MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes;
    }

    private void SaveLog()
    {
        if (_log.TextLength == 0)
        {
            MessageBox.Show("还没有日志。先点一次安装或卸载。", "另存日志", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        SaveFileDialog d = new SaveFileDialog();
        try
        {
            d.Filter = "文本文件 (*.txt)|*.txt";
            d.FileName = "vMix汉化-日志-" + DateTime.Now.ToString("yyyyMMdd-HHmm") + ".txt";
            if (d.ShowDialog(this) != DialogResult.OK) return;
            System.IO.File.WriteAllText(d.FileName,
                "vMix 插件式汉化 · 运行日志\r\n" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")
                + "\r\nvMix 目录：" + _vmix + "\r\n\r\n" + _log.Text,
                System.Text.Encoding.UTF8);
            Log("日志已另存：" + d.FileName);
        }
        catch (Exception ex)
        {
            MessageBox.Show("保存失败：" + ex.Message, "另存日志", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally { d.Dispose(); }
    }
    // 检查更新：只有点这个按钮才联网；查到新版只提示并打开下载页，不自动下载、不自动替换
    private void OnCheckUpdate()
    {
        if (_btnUpdate.Tag != null) return;         // 上一次还没查完
        _btnUpdate.Tag = "busy";
        _btnUpdate.Enabled = false;
        _btnUpdate.Text = "检查中…";
        Log("检查更新：查询 GitHub 最新版本…");
        string cur = SetupCore.ProductVersion();
        ThreadPool.QueueUserWorkItem(delegate
        {
            string page, err;
            string tag = SetupCore.LatestRelease(out page, out err);
            try
            {
                BeginInvoke((MethodInvoker)delegate
                {
                    _btnUpdate.Tag = null;
                    _btnUpdate.Enabled = true;
                    _btnUpdate.Text = "检查更新";
                    if (tag == null)
                    {
                        Log("! 检查更新失败：" + (err == null ? "未知原因" : err));
                        MessageBox.Show(this, "没能查到最新版本：" + (err == null ? "未知原因" : err)
                            + "\r\n\r\n不影响汉化。想手动看可以打开：\r\n" + SetupCore.HomePage,
                            "检查更新", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        return;
                    }
                    Log("检查更新：线上最新 " + tag + "，本机 " + cur);
                    if (SetupCore.CompareVer(tag, cur) <= 0)
                    {
                        MessageBox.Show(this, "已经是最新版（" + cur + "）。", "检查更新",
                            MessageBoxButtons.OK, MessageBoxIcon.Information);
                        return;
                    }
                    if (MessageBox.Show(this, "有新版本 " + tag + "，当前是 " + cur + "。\r\n\r\n"
                            + "打开下载页自己下吗？下载后直接用它替换现在这个 exe 就行，\r\n"
                            + "已经装过的汉化不用重装、也不用先卸载。", "发现新版本",
                            MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes)
                    {
                        try { Process.Start(page); Log("已打开下载页：" + page); }
                        catch (Exception ex)
                        {
                            Log("! 打不开浏览器：" + ex.Message);
                            MessageBox.Show(this, "打不开浏览器，请自己复制这个地址：\r\n" + page,
                                "检查更新", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        }
                    }
                });
            }
            catch (Exception) { }
        });
    }

    private void OnReadme()
    {
        Form f = new Form();
        f.Text = "使用说明";
        f.ClientSize = new Size(780, 640);
        f.StartPosition = FormStartPosition.CenterParent;
        f.Font = Font;
        TextBox tb = new TextBox();
        tb.Multiline = true;
        tb.ReadOnly = true;
        tb.ScrollBars = ScrollBars.Vertical;
        tb.WordWrap = true;
        tb.Dock = DockStyle.Fill;
        tb.Font = new Font("Microsoft YaHei UI", 10f);
        f.AutoScaleMode = AutoScaleMode.Dpi;
        f.AutoScaleDimensions = new SizeF(96F, 96F);
        // 只认 LF 的文本在 TextBox 里会全挤成一行：先统一成 CRLF
        tb.Text = SetupCore.ReadmeText().Replace("\r\n", "\n").Replace("\n", "\r\n");
        f.Controls.Add(tb);
        f.ShowDialog(this);
    }

    private void OnPickGtSrc()
    {
        using (FolderBrowserDialog d = new FolderBrowserDialog())
        {
            d.Description = "选你打好的 GT 文件夹（里面要有 GTDesigner.exe 和 GraphicsUI.dll）";
            if (d.ShowDialog(this) != DialogResult.OK) return;
            if (!SetupCore.GtSrcOk(d.SelectedPath))
            {
                Log("! 这个目录里没有 GTDesigner.exe 和 GraphicsUI.dll，换一个。");
                return;
            }
            SetupCore.SetGtSource(d.SelectedPath);
            SetupCore.SaveGtSource(d.SelectedPath);   // 记下来，下次开程序自己用
            Log("GT 汉化文件取自：" + d.SelectedPath);
            RefreshState();
        }
    }

    private void Elevate(string verb, int parts, bool install)
    {
        // vMix 在跑就不提权、不动文件（提权那一侧不开窗口，问不了）
        if (!EnsureNoVmix()) return;
        try
        {
            string logPath = System.IO.Path.Combine(System.IO.Path.GetTempPath(),
                "vmixzh-run-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".log");
            // --quiet：提权那一侧不开窗口，只干活，日志写进 logPath
            string args = "--elevated " + verb + " --quiet --log \"" + logPath + "\"";
            if (!string.IsNullOrEmpty(_vmix)) args += " --dir \"" + _vmix + "\"";
            string me = CurrentUserName();
            if (!string.IsNullOrEmpty(me)) args += " --user \"" + me + "\"";   // 让提权后的进程知道自己装到谁头上
            if (SetupCore.GtSource() != null) args += " --gt-src \"" + SetupCore.GtSource() + "\"";
            if (_restoreZh) args += " --restore-zh";
            _btnPluginOn.Enabled = false;
            _btnPluginOff.Enabled = false;
            _btnGtOn.Enabled = false;
            _btnGtOff.Enabled = false;
            _log.Clear();
            ProcessStartInfo psi = new ProcessStartInfo(Application.ExecutablePath, args);
            psi.UseShellExecute = true;
            psi.Verb = "runas";
            Process pr = Process.Start(psi);
            Log("已请求管理员权限，请在 UAC 窗口点「是」。");
            Log("（" + NameOf(parts) + (install ? " 安装" : " 卸载") + "会在后台完成，结果直接显示在这个窗口里）");
            if (pr == null) return;
            try
            {
                pr.EnableRaisingEvents = true;
                pr.Exited += delegate
                {
                    try
                    {
                        BeginInvoke((MethodInvoker)delegate { CollectElevated(logPath, parts, install); });
                    }
                    catch { }
                };
            }
            catch { }
        }
        catch (Exception ex)
        {
            _btnPluginOn.Enabled = true;
            _btnPluginOff.Enabled = true;
            _btnGtOn.Enabled = true;
            _btnGtOff.Enabled = true;
            Log("! 提权失败：" + ex.Message);
            Log("  可以右键本程序 →「以管理员身份运行」，再点按钮。");
        }
    }

    /// <summary>提权进程结束后，把它写的日志接回本窗口，并走和普通安装一样的收尾。</summary>
    private void CollectElevated(string logPath, int parts, bool install)
    {
        string text = null;
        try { text = System.IO.File.ReadAllText(logPath, System.Text.Encoding.UTF8); } catch { }
        try { System.IO.File.Delete(logPath); } catch { }
        bool ok = false;
        bool hasResult = false;
        string account = null;
        if (text == null)
        {
            Log("! 没能取回管理员那一侧的日志（多半是 UAC 里用了别的账户）。");
            Log("  可以右键本程序 →「以管理员身份运行」，再点按钮。");
        }
        else
        {
            foreach (string raw in text.Split(new string[] { "\r\n", "\n" }, StringSplitOptions.None))
            {
                string line = raw;
                if (line.StartsWith("##RESULT ", StringComparison.Ordinal))
                {
                    hasResult = true;
                    ok = line.Substring(9).Trim() == "ok";
                }
                else if (line.StartsWith("##ACCOUNT ", StringComparison.Ordinal))
                {
                    account = line.Substring(10).Trim();
                }
                else if (line.Length > 0) Log(line);
            }
            if (!hasResult) Log("! 管理员进程异常结束，没给出结果。");
        }
        _childUser = account;
        _pluginInstalled = install && (parts & SetupCore.PartPlugin) != 0;
        _btnPluginOn.Enabled = true;
        _btnPluginOff.Enabled = true;
        _btnGtOn.Enabled = true;
        _btnGtOff.Enabled = true;
        RefreshState();
        AfterOk(ok);
    }

    /// <summary>装完 / 卸完的公共收尾：账户串了要提醒，卸了本体问一句 zh.txt。</summary>
    private void AfterOk(bool ok)
    {
        if (ok && _pluginInstalled)
        {
            string warn = SetupCore.ProfileMismatch(_launcherUser, _childUser ?? CurrentUserName());
            if (warn != null)
            {
                Log("! " + warn);
                MessageBox.Show(warn + "\r\n\r\n改法：关掉本窗口，右键本程序 →「以管理员身份运行」，"
                    + "UAC 里用你自己的账户（不要输入别的管理员账户），再点一次安装。",
                    "账户不一致", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                _childUser = null;
            }
        }
    }

    /// <summary>vMix 在跑就一律不往下走：本工具不替用户关 vMix（直播/录制中关掉就是断流）。</summary>
    private bool EnsureNoVmix()
    {
        if (!SetupCore.IsVmixDir(_vmix)) return true;   // 清残留时 vMix 早就没了
        string[] run = SetupCore.RunningNames();
        if (run.Length == 0) return true;
        string names = SetupCore.RunningHint(run);
        Log("! " + names + " 正在运行，已停止，什么都没改。");
        MessageBox.Show("检测到 " + names + " 正在运行。\r\n\r\n"
            + "换文件必须先关掉它；正在直播或录制时关掉就等于断流，所以这一步留给你自己：\r\n"
            + "先停播 / 停止录制 → 保存节目单 → 关掉 vMix。\r\n\r\n"
            + "本工具不会替你关 vMix。关好之后再点这个按钮。", "请先关掉 vMix",
            MessageBoxButtons.OK, MessageBoxIcon.Warning);
        return false;
    }

    private void RunVerb(string verb)
    {
        _btnPluginOn.Enabled = false;
        _btnPluginOff.Enabled = false;
        _btnGtOn.Enabled = false;
        _btnGtOff.Enabled = false;
        _log.Clear();
        bool install = IsInstallVerb(verb);
        int parts = PartsOf(verb);
        _pluginInstalled = install && (parts & SetupCore.PartPlugin) != 0;
        Log("=== 开始" + (install ? "安装" : "卸载") + "（" + NameOf(parts) + "） ===");
        Log("vMix 目录：" + _vmix);

        ThreadPool.QueueUserWorkItem(delegate
        {
            bool ok = false;
            try
            {
                // 只有目标目录里真有 vMix 时才需要关它；清残留时 vMix 通常已经不在了，别去动别处的 vMix
                if (SetupCore.IsVmixDir(_vmix))
                {
                    string[] run = SetupCore.RunningNames();
                    if (run.Length > 0)
                    {
                        Log("! " + SetupCore.RunningHint(run) + " 正在运行，没有改动任何文件。请先关掉它再试。");
                        Finish(false);
                        return;
                    }
                }
                ok = install
                    ? SetupCore.Install(_vmix, Log, _backup, parts)
                    : SetupCore.Uninstall(_vmix, Log, parts);
                if (ok && !install && _restoreZh) SetupCore.RestoreOfficialZh(_vmix, Log);
            }
            catch (Exception ex)
            {
                Log("! 异常：" + ex.Message);
            }
            if (!ok)
                Log("=== 没全部成功：请看上面以 ! 开头的行 ===");
            else if (!install)
                Log(parts == SetupCore.PartGt ? "=== 完成：GT 设计器已换回英文原版 ==="
                    : parts == SetupCore.PartPlugin ? "=== 完成：本体汉化插件已卸载 ==="
                    : "=== 完成：插件已卸载，GT 已恢复英文原版 ===");
            else
                Log(parts == SetupCore.PartGt ? "=== 完成：vMix 里 GT Title 打开的设计器是中文了 ==="
                    : parts == SetupCore.PartPlugin ? "=== 完成：启动 vMix 就是中文界面；想装 GT 再点上面那行 ==="
                    : "=== 完成：启动 vMix 是中文界面，GT 设计器也是中文 ===");
            Finish(ok);
        });
    }

    private void Finish(bool ok)
    {
        if (InvokeRequired) { BeginInvoke((MethodInvoker)delegate { Finish(ok); }); return; }
        // 一起置回可用，再由 RefreshState 按实际状态逐个纠正
        _btnPluginOn.Enabled = true;
        _btnPluginOff.Enabled = true;
        _btnGtOn.Enabled = true;
        _btnGtOff.Enabled = true;
        RefreshState();
        if (_auto != null && ok && !_fromUac)
        {
            // 命令行 / 静默调用：干完就退出
            Thread.Sleep(600);
            Close();
            return;
        }
        if (_auto == null) AfterOk(ok);   // 账户提醒 / 还原 zh.txt 这些收尾只在有窗口时做
        if (_fromUac)
        {
            Log("（全部完成，可以关闭这个窗口了）");
        }
    }
}
