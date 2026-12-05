using System;
using System.Collections.Generic;
using System.Data;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using DataSourceAPI;

// ---------------------------------------------------------------------------
// 署名（写在程序集元数据里，Windows「文件属性 → 详细信息」可直接看到）：
//   汉化制作：deepseek      人类反馈：阿强
// ---------------------------------------------------------------------------
[assembly: AssemblyTitle("vMix 插件式汉化（运行期界面注入）")]
[assembly: AssemblyDescription("汉化制作：deepseek    人类反馈：阿强")]
[assembly: AssemblyProduct("VMIX插件式汉化_V2026-11-09")]
[assembly: AssemblyCompany("汉化制作：deepseek / 人类反馈：阿强")]
[assembly: AssemblyCopyright("汉化制作：deepseek    人类反馈：阿强")]
[assembly: AssemblyVersion("2026.11.9.0")]
[assembly: AssemblyFileVersion("2026.11.9.0")]

namespace VmixZhHook
{
    /// <summary>
    /// 运行期界面汉化注入器（vMix 官方“数据源插件”形式，不修改本体）。
    /// 部署：本 DLL 放进 vMix\datasources\ 后，vMix 启动时由 ht 型枚举加载；
    /// 在“数据源”中添加上一次即写入设置，此后每次启动自动实例化。
    /// 映射表：vMix\languages\zh-ext.txt，每行“英文原文<TAB>中文”。
    /// </summary>
    [DataSource("vMix 中文界面（运行时注入）", false)]
    public class ZhUiDataSource : DataSourceBase
    {
        private static readonly string[] EmptyNames = new string[0];
        private static Dictionary<string, string> _dict;
        private static List<KeyValuePair<string, string>> _prefixes;
        private static List<MsgRule> _dictWild;
        private static DateTime _dictStamp = DateTime.MinValue;
        private static System.Threading.Timer _timer;
        private static bool _idleHooked;
        private static DateTime _lastIdleSweep = DateTime.MinValue;

        public ZhUiDataSource() : base(400)
        {
            try
            {
                // vMix 的「编辑数据源」对话框要求 URL 非空（frmEditDataSource 用 new Uri(text) 校验，
                // 空串会弹 "URL is invalid: 无效的 URI: 此 URI 为空。"）。本插件不读 URL，
                // 但必须给一个合法的默认值，用户才能直接点 OK。
                try { Configure(new System.Uri("http://localhost/vmix-zh")); }
                catch { }

                // 崩溃取证：vMix 自己的错误窗只显示 "Unhandled" 而没有堆栈，
                // 这里挂一份自己的处理器，把完整堆栈写到 %APPDATA%\vMixZh\crash.log。
                if (!_crashHooked)
                {
                    try
                    {
                        AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;
                        // 故意不订阅 Application.ThreadException：那会吃掉 vMix 自己的
                        // 未处理异常对话框，让带病的进程继续跑（保存设置就写坏配置）。
                        _crashHooked = true;
                    }
                    catch
                    {
                    }
                }
                ReloadDictionary();
                StartHeartbeat();                     // 卡死时靠它定位最后一个被处理的控件
                if (_timer == null)
                {
                    _timer = new System.Threading.Timer(OnTimer, null, 500, 400);
                }
                // 关键：定时器最快也要 400ms 才轮到一次，用户会先看到英文再看到中文。
                // 挂 Application.Idle（WinForms 消息队列空闲即触发），窗体 Show 之后的
                // 下一帧就能扫到，视觉上基本无闪动。
                if (!_idleHooked)
                {
                    try
                    {
                        Application.Idle += OnIdle;
                        _idleHooked = true;
                    }
                    catch
                    {
                    }
                }
            }
            catch
            {
                // 绝不让异常冒到 vMix
            }
        }

        // ---------- IDataSource 抽象成员 ----------
        public override string[] GetTableNames()
        {
            return EmptyNames;
        }

        public override DataTable GetTable(string tableName)
        {
            return null;
        }

        // ---------- 定时驱动 ----------
        // 事件驱动回译：vMix 在运行期会重写控件文字（切转场时把 Cut 改回英文等）。
        // 只要在同一个消息里把 Text 改回中文，控件还没重绘，用户就看不到英文，
        // 这比任何轮询都快（轮询最快也要等下一次 Idle/Timer）。
        private static void HookEvents(Control c)
        {
            try
            {
                // 先减后加：保证同一个控件只挂一份处理器
                c.TextChanged -= OnControlTextChanged;
                c.TextChanged += OnControlTextChanged;
                Form f = c as Form;
                if (f != null)
                {
                    f.Shown -= OnFormShown;
                    f.Shown += OnFormShown;
                    f.VisibleChanged -= OnFormVisibleChanged;
                    f.VisibleChanged += OnFormVisibleChanged;
                }
            }
            catch
            {
            }
        }

        // 防"拉锯"：只有确实需要我方回改中文时才计数；每个控件独立统计 1 秒窗口。
        // ConditionalWeakTable 不阻止控件被 GC，避免长期运行时保留已销毁控件。
        private sealed class RepeatState
        {
            public int Count;
            public DateTime WindowStart = DateTime.MinValue;
        }
        private static readonly ConditionalWeakTable<Control, RepeatState> _repeatCount = new ConditionalWeakTable<Control, RepeatState>();
        private static readonly ConditionalWeakTable<Control, object> _frozenCtl = new ConditionalWeakTable<Control, object>();
        private static readonly object FrozenMarker = new object();
        private static bool _textFixBusy;

        private static void OnControlTextChanged(object sender, EventArgs e)
        {
            try
            {
                Control c = sender as Control;
                object frozen;
                // 暂停时一个控件都不碰（含「vMix 自己把文字写回来」这条路径，
                // 否则暂停后窗口里还会冒出中文，应急开关等于失效）。
                if (c == null || IsInputControl(c) || _reverting || _textFixBusy || IsPaused() || _frozenCtl.TryGetValue(c, out frozen))
                    return;

                string zh = Translate(c.Text);
                if (zh == null || string.Equals(zh, c.Text, StringComparison.Ordinal))
                    return;

                DateTime now = DateTime.UtcNow;
                RepeatState state = _repeatCount.GetOrCreateValue(c);
                if (state.Count > 0 && (now - state.WindowStart).TotalSeconds > 1)
                    state.Count = 0;
                if (state.Count == 0)
                    state.WindowStart = now;
                state.Count++;

                if (state.Count > 4)
                {
                    _frozenCtl.Add(c, FrozenMarker);
                    Trace("freeze-ctl", SafeName(c), c.Name, "n=" + state.Count);
                    return;
                }
                _textFixBusy = true;
                try
                {
                    RecordOriginal(c);   // 此刻 c.Text 还是 vMix 刚写回来的英文，正好当原文
                    c.Text = zh;
                }
                finally { _textFixBusy = false; }
            }
            catch
            {
            }
        }

        // 窗体刚显示时立刻扫一遍；随后 1.2 秒内每 25ms 再扫一遍。
        // 原因：vMix 有些窗口（如"选择功能"）是 Show 之后才把列表条目填进去的，
        // 只扫一次会扫到空列表，等下一轮 Idle 才补上 —— 用户就看到"先英文后中文"。
        private static void OnFormShown(object sender, EventArgs e)
        {
            try
            {
                Control c = sender as Control;
                if (c == null)
                    return;
                if (IsPaused())
                    return;
                SweepFormWithBudget(c);
                StartBurst();
            }
            catch (Exception ex)
            {
                NoteFailure(ex);
            }
        }

        private static System.Windows.Forms.Timer _burst;
        private static int _burstTicks;

        /// <summary>2026-11-16 修复：窗体事件路径也必须带时间预算。
        /// 之前 800ms 预算只在 SweepAll 里生效，而"窗体刚显示"这一次恰恰是最重的首次扫描，
        /// 等于最危险的一次没有保护。</summary>
        private static void SweepFormWithBudget(Control c)
        {
            bool owner = false;
            if (_sweepWatch == null)
            {
                _sweepWatch = Stopwatch.StartNew();
                owner = true;
            }
            try
            {
                SweepControl(c, 0);
            }
            finally
            {
                if (owner)
                    _sweepWatch = null;
            }
        }
        // VisibleChanged 比 Shown 更早：窗口还没真正画出来就先扫一遍
        private static void OnFormVisibleChanged(object sender, EventArgs e)
        {
            try
            {
                Control c = sender as Control;
                if (c == null || !c.Visible)
                    return;
                Form vf = c as Form;
                Trace("visible", vf != null ? vf.Name : c.Name, c.GetType().Name, "text=" + c.Text);
                SweepFormWithBudget(c);
                StartBurst();
            }
            catch (Exception ex)
            {
                NoteFailure(ex);
            }
        }

        private static void StartBurst()
        {
            try
            {
                if (_burst == null)
                {
                    _burst = new System.Windows.Forms.Timer();
                    _burst.Interval = 25;
                    _burst.Tick += OnBurstTick;
                }
                _burstTicks = 0;
                if (!_burst.Enabled)
                    _burst.Start();
            }
            catch
            {
            }
        }

        private static void OnBurstTick(object sender, EventArgs e)
        {
            try
            {
                _burstTicks++;
                Pump();
                if (_burstTicks > 48)                 // 25ms × 48 ≈ 1.2 秒
                    _burst.Stop();
            }
            catch
            {
            }
        }

        // 消息队列空闲时立刻扫描（UI 线程内直接调用，无需 Invoke）。
        // 80ms 节流：既能在窗体 Show 后第一帧生效，又不会把 CPU 吃掉。
        private static void OnIdle(object sender, EventArgs e)
        {
            try
            {
                if ((DateTime.UtcNow - _lastIdleSweep).TotalMilliseconds < 80)
                    return;
                _lastIdleSweep = DateTime.UtcNow;
                Pump();
            }
            catch
            {
            }
        }

        // 合并标志：上一轮还排在 UI 队列里（或正在跑）就丢掉本轮 tick。
        // vMix 卡顿时 BeginInvoke 只会越排越多，越卡越积，这里保证队列里最多一份。
        // 与 _pumping 分工：_timerQueued 管"还没进 UI 线程"，_pumping 管"已进 UI 线程的嵌套重入"。
        private static int _timerQueued;
        private static long _timerQueuedTicks;   // 入队时刻（UTC ticks）：丢包自愈用

        private static void OnTimer(object state)
        {
            if (System.Threading.Interlocked.CompareExchange(ref _timerQueued, 1, 0) != 0)
            {
                // 自愈：BeginInvoke 排进去的委托可能被丢弃（窗体重建、消息泵停转），
                // 标志就会永远停在 1，整轮扫描静默停摆。超过 5 秒没回来就强制解锁，
                // 最坏结果是多跑一轮扫描（幂等）。
                long at = System.Threading.Interlocked.Read(ref _timerQueuedTicks);
                if (at != 0 && (DateTime.UtcNow.Ticks - at) > 5 * TimeSpan.TicksPerSecond)
                {
                    System.Threading.Interlocked.Exchange(ref _timerQueued, 0);
                    System.Threading.Interlocked.Exchange(ref _timerQueuedTicks, 0);
                }
                else
                {
                    return;
                }
            }
            System.Threading.Interlocked.Exchange(ref _timerQueuedTicks, DateTime.UtcNow.Ticks);
            try
            {
                FormCollection forms = Application.OpenForms;
                if (forms == null || forms.Count == 0)
                {
                    System.Threading.Interlocked.Exchange(ref _timerQueued, 0);
                    System.Threading.Interlocked.Exchange(ref _timerQueuedTicks, 0);
                    return;
                }
                Form main = forms[0];
                if (main == null || !main.IsHandleCreated)
                {
                    System.Threading.Interlocked.Exchange(ref _timerQueued, 0);
                    System.Threading.Interlocked.Exchange(ref _timerQueuedTicks, 0);
                    return;
                }
                // 定时器回调在 ThreadPool 线程上，一律回 UI 线程再碰控件。
                main.BeginInvoke((MethodInvoker)delegate
                {
                    try
                    {
                        Pump();
                    }
                    catch
                    {
                    }
                    finally
                    {
                        System.Threading.Interlocked.Exchange(ref _timerQueued, 0);
                        System.Threading.Interlocked.Exchange(ref _timerQueuedTicks, 0);
                    }
                });
            }
            catch
            {
                System.Threading.Interlocked.Exchange(ref _timerQueued, 0);
            }
        }

        // 防重入：vMix 的控件在设置 Text 时会跑嵌套消息循环（DoEvents 之类），
        // 嵌套回来又触发 Application.Idle → Pump → SweepAll …，深度一涨就是 USER32 栈溢出
        // （事件日志里 0xc00000fd / USER32.dll 的那几次崩溃就是这么来的）。
        private static bool _pumping;

        // 兜底（2026-11-29）：插件跑在 vMix 进程里，异常绝不能外溢。
        // 连续失败 5 次就本次运行彻底停手，并写 last-error.txt 供用户回传。
        private static int _failStreak;
        private static bool _selfDisabled;
        private static bool _versionChecked;
        private static bool _versionOk = true;
        private static string _versionWhy = "";

        private static void Pump()
        {
            if (_pumping || _selfDisabled)
                return;
            _pumping = true;
            try
            {
                if (!VersionOk())
                    return;
                EnsureMenuClickFilter();   // 必须在 UI 线程装（Pump 只会在 UI 线程跑）
                if (DateTime.UtcNow - _dictStamp > TimeSpan.FromSeconds(5))
                    ReloadDictionary();
                if (_dict == null || _dict.Count == 0)
                    return;
                bool paused = IsPaused();
                if (paused != _pausedSeen)
                {
                    _pausedSeen = paused;
                    // 勾上「暂停汉化」：把插件改过的文字还原成原文（英文），不用重启。
                    if (paused)
                        RevertAll();
                }
                if (paused)
                    return;
                Stopwatch sw = Stopwatch.StartNew();
                SweepAll();
                sw.Stop();
                _failStreak = 0;
                if (sw.ElapsedMilliseconds > 300)
                    Trace("sweep-slow", "", "", "ms=" + sw.ElapsedMilliseconds);
            }
            catch (Exception ex)
            {
                NoteFailure(ex);
            }
            finally
            {
                _pumping = false;
            }
        }

        /// <summary>记一次失败；连续 5 次就本次运行彻底停手。</summary>
        internal static void NoteFailure(Exception ex)
        {
            try
            {
                _failStreak++;
                string msg = ex == null ? "" : ex.GetType().Name + ":" + ex.Message;
                Trace("fail", "", "", "streak=" + _failStreak + " " + msg);
                if (_failStreak < 5)
                    return;
                _selfDisabled = true;
                WriteLastError("连续 " + _failStreak + " 次注入失败，本次运行已自停用（界面保持英文）。重启 vMix 可恢复；若反复出现，请把本文件回传。", ex);
            }
            catch
            {
            }
        }

        /// <summary>自停用状态：true 表示本次运行不再碰任何界面。</summary>
        internal static bool SelfDisabled()
        {
            return _selfDisabled;
        }

        /// <summary>只给测试用：清掉失败计数与自停用标记。</summary>
        internal static void ResetFailureStateForTest()
        {
            _failStreak = 0;
            _selfDisabled = false;
        }

        /// <summary>版本闸门说明（写进日志/测试输出）。</summary>
        internal static string VersionGateReason()
        {
            return _versionWhy;
        }

        /// <summary>2026-11-29：本汉化只承诺 vMix 28。
        /// 别的版本一律不动界面 —— 控件类名、消息循环漂移时，改文字反而可能触发异常。
        /// 设 VMIXZH_SKIP_VERSION_GATE=1 可跳过（测试用）。</summary>
        internal static bool VersionOk()
        {
            if (_versionChecked)
                return _versionOk;
            _versionChecked = true;
            try
            {
                if (Environment.GetEnvironmentVariable("VMIXZH_SKIP_VERSION_GATE") == "1")
                {
                    _versionWhy = "gate skipped by env";
                    return _versionOk;
                }
                string exePath = Application.ExecutablePath;
                string name = Path.GetFileNameWithoutExtension(exePath) ?? "";
                // 测试探针（asmtest/hoverprobe）不是 vMix，照常放行
                if (name.IndexOf("vmix", StringComparison.OrdinalIgnoreCase) < 0)
                {
                    _versionWhy = "host=" + name;
                    return _versionOk;
                }
                Version v = new Version(0, 0);
                try
                {
                    FileVersionInfo fi = FileVersionInfo.GetVersionInfo(exePath);
                    if (!string.IsNullOrEmpty(fi.FileVersion))
                        v = new Version(fi.FileVersion);
                }
                catch
                {
                }
                _versionWhy = "vMix " + v;
                if (v.Major != 28)
                {
                    _versionOk = false;
                    _selfDisabled = true;
                    WriteLastError("宿主 vMix 版本 " + v + " 不受支持（本汉化只做 28.x），本次运行不注入。", null);
                    Trace("version-gate", "off", v.ToString(), "只支持 28");
                }
            }
            catch
            {
            }
            return _versionOk;
        }

        /// <summary>把致命错误落到 %LOCALAPPDATA%\vMixZh\logs\last-error.txt，供用户回传。</summary>
        private static void WriteLastError(string what, Exception ex)
        {
            try
            {
                string dir = LogDirectory();
                if (!Directory.Exists(dir))
                    Directory.CreateDirectory(dir);
                StringBuilder sb = new StringBuilder();
                sb.AppendLine(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + what);
                sb.AppendLine("宿主：" + Path.GetFileName(Application.ExecutablePath));   // 只留文件名，不写完整路径（含用户名）
                sb.AppendLine("版本门：" + _versionWhy);
                if (ex != null)
                {
                    sb.AppendLine("异常：" + ex.GetType().FullName + "：" + MaskPaths(ex.Message));
                    sb.AppendLine(MaskPaths(ex.StackTrace));
                }
                File.WriteAllText(Path.Combine(dir, "last-error.txt"), sb.ToString());
            }
            catch
            {
            }
        }

        /// <summary>把堆栈/消息里的绝对路径裁成文件名。last-error.txt 是给用户回传的，
        /// 原文里的 "C:\Users\&lt;用户名&gt;\..." 属于本机隐私，不该出现在共享日志里。</summary>
        private static string MaskPaths(string s)
        {
            if (string.IsNullOrEmpty(s))
                return s;
            try
            {
                string[] lines = s.Split('\n');
                StringBuilder sb = new StringBuilder();
                for (int i = 0; i < lines.Length; i++)
                {
                    string ln = lines[i].TrimEnd('\r');
                    int drive = ln.IndexOf(":\\", StringComparison.Ordinal);
                    if (drive >= 0)
                    {
                        int slash = ln.LastIndexOf('\\');
                        if (slash > drive)
                            ln = ln.Substring(0, Math.Max(0, drive - 1)) + ln.Substring(slash + 1);
                    }
                    sb.Append(ln);
                    if (i < lines.Length - 1)
                        sb.Append('\n');
                }
                return sb.ToString();
            }
            catch
            {
                return s;
            }
        }

        private static bool _pausedCache;
        private static DateTime _pausedStamp = DateTime.MinValue;

        /// <summary>紧急停止开关：只要 %APPDATA%\vMixZh\pause.flag 存在，插件就完全不碰界面。
        /// 1 秒缓存：这个判定现在也被 TextChanged / FormShown 这些高频路径调用，
        /// 每次都 File.Exists 会变成每秒几百次磁盘探测（杀软实时扫描下更明显）。</summary>
        private static bool IsPaused()
        {
            if ((DateTime.UtcNow - _pausedStamp).TotalMilliseconds < 1000)
                return _pausedCache;
            bool v = false;
            try
            {
                string ad = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                if (!string.IsNullOrEmpty(ad))
                    v = File.Exists(Path.Combine(Path.Combine(ad, "vMixZh"), "pause.flag"));
            }
            catch
            {
                v = false;
            }
            _pausedCache = v;
            _pausedStamp = DateTime.UtcNow;
            return v;
        }

        // ---------- 词典 ----------
        private static string VmixDirectory()
        {
            // 优先用宿主 exe 的目录（= vMix 安装根，languages\ 就在它下面）。
            // 不能直接用 Assembly.Location：本插件位于 datasources\ 子目录，
            // 那样会去 datasources\languages\ 找词典而永远找不到。
            try
            {
                string sp = Application.StartupPath;
                if (!string.IsNullOrEmpty(sp) && Directory.Exists(sp))
                    return sp;
            }
            catch
            {
            }
            try
            {
                string loc = Assembly.GetExecutingAssembly().Location;
                if (!string.IsNullOrEmpty(loc))
                {
                    string d = Path.GetDirectoryName(loc);
                    if (!string.IsNullOrEmpty(d))
                    {
                        string parent = Path.GetDirectoryName(d);
                        if (!string.IsNullOrEmpty(parent) && Directory.Exists(parent))
                            return parent;
                        return d;
                    }
                }
            }
            catch
            {
            }
            try
            {
                return Environment.CurrentDirectory;
            }
            catch
            {
                return ".";
            }
        }

        /// <summary>
        /// 词典查找目录，按优先级排列：
        /// 1) %APPDATA%\vMixZh            —— 用户目录，**不需要管理员即可更新**（推荐）
        /// 2) &lt;vMix 根&gt;\languages        —— 安装目录（需管理员）
        /// 3) &lt;vMix 根&gt;                 —— 兜底
        /// 每个目录里加载 zh-ext.txt 与所有 zh-ext-*.txt；先加载的键优先。
        /// </summary>
        private static List<string> DictionaryDirectories()
        {
            List<string> dirs = new List<string>();
            try
            {
                // 测试/自定义部署：VMIXZH_DICT_DIR 指定的目录排在最前（离线烟测靠它摆脱对机器状态的依赖）
                string env = Environment.GetEnvironmentVariable("VMIXZH_DICT_DIR");
                if (!string.IsNullOrEmpty(env) && Directory.Exists(env))
                    dirs.Add(env);
            }
            catch
            {
            }
            try
            {
                string roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                if (!string.IsNullOrEmpty(roaming))
                {
                    string ad = Path.Combine(roaming, "vMixZh");
                    if (Directory.Exists(ad))
                        dirs.Add(ad);
                }
            }
            catch
            {
            }
            try
            {
                string root = VmixDirectory();
                if (!string.IsNullOrEmpty(root))
                {
                    string langs = Path.Combine(root, "languages");
                    if (Directory.Exists(langs))
                        dirs.Add(langs);
                    if (Directory.Exists(root))
                        dirs.Add(root);
                }
            }
            catch
            {
            }
            return dirs;
        }

        private static string DictionaryPath()
        {
            // 兼容旧调用 / 烟测：返回第一个存在的 zh-ext.txt
            List<string> dirs = DictionaryDirectories();
            for (int i = 0; i < dirs.Count; i++)
            {
                string p = Path.Combine(dirs[i], "zh-ext.txt");
                if (File.Exists(p))
                    return p;
            }
            string fallback = Path.Combine(
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "vMixZh"),
                "zh-ext.txt");
            if (File.Exists(fallback))
                return fallback;
            if (dirs.Count > 0)
                return Path.Combine(dirs[0], "zh-ext.txt");
            return Path.Combine(Path.Combine(VmixDirectory(), "languages"), "zh-ext.txt");
        }

        // 术语覆盖表：优先级高于官方 zh.txt，用来纠正个别不合习惯的译法。
        // 文件放在词典目录里，名为 zh-override.txt，格式与其它词表相同：英文<TAB>中文。
        private static void LoadOverrideTable(Dictionary<string, string> d)
        {
            try
            {
                List<string> dirs = DictionaryDirectories();
                int added = 0;
                for (int i = 0; i < dirs.Count; i++)
                {
                    string path = Path.Combine(dirs[i], "zh-override.txt");
                    if (!File.Exists(path))
                        continue;
                    string[] lines = File.ReadAllLines(path, Encoding.UTF8);
                    for (int k = 0; k < lines.Length; k++)
                    {
                        string line = lines[k];
                        if (line.Length == 0 || line[0] == '#')
                            continue;
                        int tab = line.IndexOf('\t');
                        if (tab <= 0 || tab >= line.Length - 1)
                            continue;
                        string en = line.Substring(0, tab).Trim();
                        string zh = line.Substring(tab + 1);
                        if (en.Length == 0 || zh.Trim().Length == 0)
                            continue;
                        if (!d.ContainsKey(en))
                        {
                            d[en] = zh;
                            added++;
                        }
                    }
                }
                if (added > 0)
                    Trace("override-table", "", "zh-override.txt", "added=" + added);
            }
            catch
            {
            }
        }

        // 读取官方语言表 languages\zh.txt，把它当作第一优先词典。
        // 文件是三列制表符分隔：key \t English \t 译文。键是 "窗体.控件"，
        // 对运行期匹配没用；有用的是「English 列 -> 译文列」这一对照，
        // 正好等于「这串英文用户在官方通道里已经翻成什么」。
        private static void LoadOfficialTable(Dictionary<string, string> d)
        {
            try
            {
                string path = null;
                // ① 优先用外挂目录里的 zh-official.txt（用户自己精修的官方词表副本，
                //    因为 vMix 重装/修复会把它自带的机翻版塞回 languages\zh.txt）
                List<string> dirs = DictionaryDirectories();
                if (dirs != null)
                {
                    for (int i = 0; i < dirs.Count; i++)
                    {
                        string cand = Path.Combine(dirs[i], "zh-official.txt");
                        if (File.Exists(cand))
                        {
                            path = cand;
                            break;
                        }
                    }
                }
                if (path == null)
                {
                    string root = VmixDirectory();
                    if (string.IsNullOrEmpty(root))
                        return;
                    path = Path.Combine(Path.Combine(root, "languages"), "zh.txt");
                }
                if (!File.Exists(path))
                    return;
                string[] lines = File.ReadAllLines(path, Encoding.UTF8);
                int added = 0;
                for (int i = 0; i < lines.Length; i++)
                {
                    string line = lines[i];
                    if (line.Length == 0 || line[0] == '#')
                        continue;
                    string[] parts = line.Split('\t');
                    if (parts.Length < 3)
                        continue;
                    string en = parts[1].Trim();
                    string zh = parts[2];
                    if (en.Length == 0 || zh.Trim().Length == 0)
                        continue;
                    if (string.Equals(en, zh, StringComparison.Ordinal))
                        continue; // 官方表里没翻的（如 REC / SRT / dBFS），不制造假词条
                    zh = zh.Replace("{newline}", "\r\n");
                    if (!d.ContainsKey(en))
                    {
                        d[en] = zh;
                        added++;
                    }
                }
                Trace("official-table", "", "zh.txt", "added=" + added + " total=" + d.Count);
            }
            catch
            {
            }
        }

        private static string _dictSig;

        // 词表文件清单（外挂 zh-ext*.txt）：加载与变更检测共用一份逻辑。
        private static List<string> DictionaryFileList()
        {
            List<string> files = new List<string>();
            try
            {
                List<string> dirs = DictionaryDirectories();
                for (int i = 0; i < dirs.Count; i++)
                {
                    string dir = dirs[i];
                    string primary = Path.Combine(dir, "zh-ext.txt");
                    if (File.Exists(primary) && !files.Contains(primary))
                        files.Add(primary);
                    // 允许拆分成多个词表：zh-ext.txt + zh-ext-func.txt + zh-ext-*.txt
                    string[] extra = Directory.GetFiles(dir, "zh-ext-*.txt");
                    Array.Sort(extra, StringComparer.OrdinalIgnoreCase);
                    for (int k = 0; k < extra.Length; k++)
                    {
                        if (!files.Contains(extra[k]))
                            files.Add(extra[k]);
                    }
                }
            }
            catch
            {
            }
            return files;
        }

        // 只看元数据（LastWriteTime + Length），不读内容：文件被改过、被增删都会让签名变。
        private static void AppendStat(StringBuilder sb, string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path))
                    return;
                FileInfo fi = new FileInfo(path);
                if (!fi.Exists)
                {
                    sb.Append(path).Append("|0\n");
                    return;
                }
                sb.Append(path).Append('|').Append(fi.LastWriteTimeUtc.Ticks)
                  .Append('|').Append(fi.Length).Append('\n');
            }
            catch
            {
            }
        }

        // 覆盖 ReloadDictionary 会读的全部文件：zh-override / zh-official / languages\zh.txt /
        // zh-ext*.txt / zh-msg.txt（两处候选位置）。
        private static string DictionarySignature()
        {
            StringBuilder sb = new StringBuilder();
            try
            {
                List<string> dirs = DictionaryDirectories();
                for (int i = 0; i < dirs.Count; i++)
                {
                    AppendStat(sb, Path.Combine(dirs[i], "zh-override.txt"));
                    AppendStat(sb, Path.Combine(dirs[i], "zh-official.txt"));
                }
                string root = VmixDirectory();
                if (!string.IsNullOrEmpty(root))
                    AppendStat(sb, Path.Combine(Path.Combine(root, "languages"), "zh.txt"));
                List<string> files = DictionaryFileList();
                for (int i = 0; i < files.Count; i++)
                    AppendStat(sb, files[i]);
                try
                {
                    string ad = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                    if (!string.IsNullOrEmpty(ad))
                        AppendStat(sb, Path.Combine(Path.Combine(ad, "vMixZh"), "zh-msg.txt"));
                }
                catch
                {
                }
                try
                {
                    string loc = Assembly.GetExecutingAssembly().Location;
                    if (!string.IsNullOrEmpty(loc))
                        AppendStat(sb, Path.Combine(Path.GetDirectoryName(loc), "zh-msg.txt"));
                }
                catch
                {
                }
            }
            catch
            {
            }
            return sb.ToString();
        }

        private static void ReloadDictionary()
        {
            _dictStamp = DateTime.UtcNow;
            // 只在词表文件真的变了时才重读：原来每 5 秒无条件 ReadAllLines 约 160KB，
            // 全压在 UI 线程上（3-10ms）。文件读不到/被删时签名同样变化，回退行为不变。
            string sig = DictionarySignature();
            if (_dict != null && string.Equals(sig, _dictSig, StringComparison.Ordinal))
                return;
            Dictionary<string, string> d = new Dictionary<string, string>(StringComparer.Ordinal);

            // 第零优先：术语覆盖表 zh-override.txt。
            // 官方 zh.txt 里个别译法不合中文习惯（例如 Source 译成"资源"），
            // 又不能去改用户的语言文件，就用这张小表定点覆盖，优先级最高。
            LoadOverrideTable(d);

            // 第一优先：官方语言表 languages\zh.txt（三列：key / English / 译文）。
            // 这张表里的译文是人工逐条核对过的、术语也统一，直接拿来用；表里没有的串
            // 才落到下面的外挂词典（zh-ext*.txt）去补。加载顺序 = 优先级（先到先得）。
            LoadOfficialTable(d);

            List<string> files = DictionaryFileList();

            for (int f = 0; f < files.Count; f++)
            {
                try
                {
                    string[] lines = File.ReadAllLines(files[f], Encoding.UTF8);
                    for (int i = 0; i < lines.Length; i++)
                    {
                        string line = lines[i];
                        if (line.Length == 0 || line[0] == '#')
                            continue;
                        int tab = line.IndexOf('\t');
                        if (tab <= 0 || tab >= line.Length - 1)
                            continue;
                        string en = line.Substring(0, tab).Trim();
                        string zh = line.Substring(tab + 1);
                        if (en.Length == 0)
                            continue;
                        if (zh.Trim().Length == 0)
                            continue;
                        if (!d.ContainsKey(en))
                            d[en] = zh;
                    }
                }
                catch
                {
                }
            }
            _dict = d;

            // 前缀表：处理 "Input: 2 Blank" / "Audio Settings - 主输出" 这类「固定前缀 + 动态尾巴」的拼接串。
            // 只认以分隔符结尾的词条（": " / ": " / " - "），否则会误伤普通词。
            List<KeyValuePair<string, string>> pref = new List<KeyValuePair<string, string>>();
            foreach (KeyValuePair<string, string> kv in d)
            {
                string k = kv.Key;
                if (k.Length < 4 || k.Length > 40 || kv.Value.Length == 0)
                    continue;
                if (!(k.EndsWith(":", StringComparison.Ordinal) || k.EndsWith(" - ", StringComparison.Ordinal) || k.EndsWith(" -", StringComparison.Ordinal)))
                    continue;
                pref.Add(kv);
            }
            pref.Sort(delegate(KeyValuePair<string, string> a, KeyValuePair<string, string> b)
            {
                return b.Key.Length.CompareTo(a.Key.Length);
            });
            if (pref.Count > 200)
                pref.RemoveRange(200, pref.Count - 200);
            _prefixes = pref;

            // 通配表：词条里带 '*' 的（如 "Close Input *?" → "关闭输入 {1}？"），用来翻译
            // 「固定句式 + 动态名字」的运行期拼接串——关闭输入的确认条 "Close Input 3 Preview?"
            // 就是这样拼出来的，精确表按整串比永远匹配不上。按字面总长降序试，越具体越先命中。
            List<MsgRule> wild = new List<MsgRule>();
            foreach (KeyValuePair<string, string> kv in d)
            {
                string k = kv.Key;
                if (k.Length < 4 || k.IndexOf('*') < 0 || kv.Value.Length == 0)
                    continue;
                string[] parts = k.Split('*');
                if (parts.Length < 2)
                    continue;
                MsgRule r = new MsgRule();
                r.Parts = parts;
                r.Out = kv.Value;
                r.LitLen = k.Replace("*", "").Length;
                r.Order = wild.Count;
                wild.Add(r);
            }
            wild.Sort(delegate(MsgRule a, MsgRule b)
            {
                int c = b.LitLen.CompareTo(a.LitLen);
                return c != 0 ? c : a.Order.CompareTo(b.Order);
            });
            _dictWild = wild;

            // 原生对话框规则表跟着同一套「5 秒热重载」节奏走：改 zh-msg.txt 不用重装。
            try
            {
                ReloadMessageTable();
            }
            catch
            {
            }
            // 只在真读到东西时记账：词表被临时锁住/半写会得到空表，下个 5 秒还得再试。
            if (d.Count > 0) _dictSig = sig;
        }

        // 前缀命中：把 "Input: 2 Blank" 译成 "输入: 2 Blank"，尾巴（用户数据）保持原样。
        private static string TranslateByPrefix(string text, out bool hit)
        {
            hit = false;
            List<KeyValuePair<string, string>> pref = _prefixes;
            if (pref == null || pref.Count == 0 || text.Length < 5)
                return text;
            for (int i = 0; i < pref.Count; i++)
            {
                string k = pref[i].Key;
                if (text.Length <= k.Length)
                    continue;
                if (!text.StartsWith(k, StringComparison.Ordinal))
                    continue;
                hit = true;
                string v = pref[i].Value;
                string rest = text.Substring(k.Length);
                // 词条与尾巴都以空格开头/结尾时收敛成一个空格，避免"音频设置 -  Bus A"
                if ((v.EndsWith(" ") || v.EndsWith("　")) && rest.StartsWith(" "))
                    rest = rest.TrimStart(' ');
                return v + rest;
            }
            return text;
        }

        private static string Translate(string text)
        {
            Dictionary<string, string> d = _dict;
            if (d == null || d.Count == 0 || string.IsNullOrEmpty(text))
                return text;
            string zh;
            if (d.TryGetValue(text, out zh))
                return zh;

            // 去掉首尾空白（大量 vMix 字面量是 " 剩余" 这样的拼接片段）
            string t = text.Trim();
            if (t.Length != text.Length && t.Length != 0 && d.TryGetValue(t, out zh))
                return MatchSpacing(text, t, zh);

            // 数字拼接："3 Participants" / "Display 12" / "12 ms"，译中间部分、保留数字
            if (t.Length != 0)
            {
                string composed;
                if (TryComposeNumeric(d, t, out composed))
                    return composed;
            }

            // 前缀拼接："Input: 2 Blank" → "输入: 2 Blank"
            bool hitPrefix;
            string byPrefix = TranslateByPrefix(text, out hitPrefix);
            if (hitPrefix)
                return byPrefix;

            // 通配拼接："Close Input 3 Preview?" → "关闭输入 3 Preview？"
            string byWild;
            if (TranslateByWildcard(t, out byWild))
                return byWild;

            return text;
        }

        // 通配命中：词条含 '*'，按「字面段 + 捕获段」匹配，译文用 {1}..{n} 回填。
        private static bool TranslateByWildcard(string text, out string result)
        {
            result = null;
            List<MsgRule> rules = _dictWild;
            if (rules == null || rules.Count == 0 || text == null || text.Length < 4)
                return false;
            for (int i = 0; i < rules.Count; i++)
            {
                string s;
                if (TryMatchMsgRule(rules[i], text, out s) && !string.IsNullOrEmpty(s))
                {
                    result = s;
                    return true;
                }
            }
            return false;
        }

        // 处理「数字 + 文字」/「文字 + 数字」的计数与状态串，数字原样保留。
        private static bool TryComposeNumeric(Dictionary<string, string> d, string t, out string result)
        {
            result = null;

            // 前缀数字：3 Participants / 12 ms
            int i = 0;
            while (i < t.Length && (char.IsDigit(t[i]) || t[i] == '.' || t[i] == ',' || t[i] == ':'))
                i++;
            if (i > 0 && i < t.Length)
            {
                string number = t.Substring(0, i);
                bool spaced = char.IsWhiteSpace(t[i]);
                string rest = t.Substring(i).Trim();
                string zh;
                if (rest.Length != 0 && d.TryGetValue(rest, out zh))
                {
                    result = number + (spaced ? " " : "") + zh;
                    return true;
                }
            }

            // 尾随数字：Display 12 / Output 3
            int j = t.Length;
            while (j > 0 && (char.IsDigit(t[j - 1]) || t[j - 1] == '.' || t[j - 1] == ','))
                j--;
            if (j > 0 && j < t.Length)
            {
                string number = t.Substring(j);
                bool spaced = char.IsWhiteSpace(t[j - 1]);
                string head = t.Substring(0, j).Trim();
                string zh;
                if (head.Length != 0 && d.TryGetValue(head, out zh))
                {
                    result = zh + (spaced ? " " : "") + number;
                    return true;
                }
            }

            return false;
        }

        // 原串若带前导/尾随空白（拼接片段），保留空白以免破坏排版
        private static string MatchSpacing(string original, string trimmed, string zh)
        {
            if (original.Length == trimmed.Length)
                return zh;
            int lead = 0;
            while (lead < original.Length && char.IsWhiteSpace(original[lead]))
                lead++;
            bool trail = original.Length > 0 && char.IsWhiteSpace(original[original.Length - 1]);
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < lead; i++)
                sb.Append(original[i]);
            sb.Append(zh);
            if (trail && lead < original.Length)
                sb.Append(' ');
            return sb.ToString();
        }

        // ---------- 遍历 ----------
        // 弹出菜单（ToolStripDropDownMenu / 右键菜单 / 工具菜单）是独立顶层窗口，
        // 不在窗体的 Controls 树里，也不在 Application.OpenForms 里。
        // 只能按本线程枚举窗口句柄，再用 Control.FromHandle 拿回控件实例。
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool EnumThreadWindows(int dwThreadId, EnumThreadProc lpfn, IntPtr lParam);
        private delegate bool EnumThreadProc(IntPtr hWnd, IntPtr lParam);
        [System.Runtime.InteropServices.DllImport("kernel32.dll")]
        private static extern int GetCurrentThreadId();

        private static void SweepPopups()
        {
            try
            {
                List<IntPtr> handles = new List<IntPtr>();
                EnumThreadWindows(GetCurrentThreadId(),
                    delegate(IntPtr h, IntPtr l) { handles.Add(h); return true; }, IntPtr.Zero);
                for (int i = 0; i < handles.Count; i++)
                {
                    try
                    {
                        Control c = Control.FromHandle(handles[i]);
                        if (c == null)
                            continue;
                        ToolStrip ts = c as ToolStrip;
                        if (ts != null)
                        {
                            if (IsBlacklistedForm(ts.FindForm()))
                                continue;   // 黑名单窗体的菜单同样一个字都不碰
                            SweepMenu(ts.Items);
                            // 下拉菜单每次展开都是同一实例改了内容，展开瞬间再扫一遍
                            ToolStripDropDown dd = ts as ToolStripDropDown;
                            if (dd != null)
                            {
                                dd.Opened -= OnDropDownOpened;
                                dd.Opened += OnDropDownOpened;
                            }
                            continue;
                        }
                        ToolStripDropDownMenu dropMenu = c as ToolStripDropDownMenu;
                        if (dropMenu != null)
                            SweepMenu(dropMenu.Items);
                    }
                    catch
                    {
                    }
                }
            }
            catch
            {
            }
        }

        /// <summary>整窗不碰的窗体（安全阀）。vMix 在这些窗口里会用"列表选中项文字"做内部匹配，
        /// 或自带复杂重建逻辑，任何改写都可能让它卡死/崩溃；宁可这几处保持英文。</summary>
        private static readonly string[] FormBlacklist = new string[]
        {
            "frmShortcutFunction"
        };

        /// <summary>允许翻译 ListView 单元格（明细行）的窗体白名单。
        /// 2026-11-16 新增：ListBox/菜单项已因"文字=身份"被保护，
        /// ListView 单元格同理有风险 —— 其中"功能"列就是事件/功能名字符串，vMix 保存触发器、
        /// 快捷键时是按这些名字写盘和回读的。因此只放行确定是纯展示的表（快捷键一览表），
        /// 其余表格（触发器表、输入设置里的表格等）只译列头、不译单元格。</summary>
        private static readonly string[] ListViewCellWhitelist = new string[]
        {
            "frmShortcuts"
        };

        private static bool IsListViewCellTranslatable(ListView lv)
        {
            try
            {
                Form f = lv == null ? null : lv.FindForm();
                if (f == null)
                    return false;
                for (int i = 0; i < ListViewCellWhitelist.Length; i++)
                {
                    if (string.Equals(f.Name, ListViewCellWhitelist[i], StringComparison.OrdinalIgnoreCase))
                        return true;
                }
                return false;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>只挂悬停提示，不改任何文字；用于黑名单窗体（如「选择功能」）。</summary>
        private static void AttachHoverTree(Control c, int depth)
        {
            if (c == null || depth > 80 || depth < 0)
                return;
            try
            {
                if (c is ListBox || c is ComboBox || c is ListView)
                    AttachHoverTip(c);
                Control.ControlCollection kids = c.Controls;
                if (kids == null)
                    return;
                for (int i = 0; i < kids.Count; i++)
                {
                    try
                    {
                        AttachHoverTree(kids[i], depth + 1);
                    }
                    catch
                    {
                    }
                }
            }
            catch
            {
            }
        }

        // ── 安全悬停（2026-11-19 第十轮）────────────────────────────────────────────
        // 背景：「选择功能」列表（frmShortcutFunction）自 2026-11-16 起整窗进黑名单，
        //       连悬停提示一起被禁掉，用户看到的只有英文功能名。
        // 约束：这个窗体历史上出过 ToolTip 重入导致的 USER32 栈溢出（0xc00000fd），
        //       所以绝不能在列表的鼠标消息里同步 ToolTip.Show。
        // 做法：MouseMove 只记录「候选条目 + 坐标」，用 450 ms 单次定时器延迟弹出；
        //       定时器跑在消息循环里，列表当时不在处理消息，不会形成嵌套重入。
        //       文字仍然一个字都不改（黑名单语义不变），只是多一层只读提示。
        private static readonly string[] SafeHoverOnlyForms = new string[]
        {
            "frmShortcutFunction"
        };

        private static bool IsSafeHoverForm(Form f)
        {
            try
            {
                string n = f == null ? null : f.Name;
                if (string.IsNullOrEmpty(n))
                    return false;
                for (int i = 0; i < SafeHoverOnlyForms.Length; i++)
                {
                    if (string.Equals(n, SafeHoverOnlyForms[i], StringComparison.OrdinalIgnoreCase))
                        return true;
                }
            }
            catch
            {
            }
            return false;
        }

        private static readonly ConditionalWeakTable<Control, object> _safeHoverHooked =
            new ConditionalWeakTable<Control, object>();
        private static System.Windows.Forms.Timer _safeHoverTimer;
        private static Control _safeHoverCtl;
        private static string _safeHoverText;
        private static Point _safeHoverPos;
        private static bool _safeHoverBusy;
        // 首屏延迟：鼠标进入控件后等这么久再弹提示（短一点手感才跟手）。
        private const int SafeHoverDelayMs = 180;
        private const int SafeHoverSwitchMs = 40;
        // 提示已经弹出：之后在同一控件里换条目就直接换字，不再重等延迟。
        private static bool _safeHoverShown;
        private static IntPtr _safeHoverShownHandle;

        /// <summary>只挂悬停、不改文字；用于黑名单窗体里"文字=身份"的列表。</summary>
        private static void AttachSafeHoverTree(Control c, int depth)
        {
            if (c == null || depth < 0 || depth > 80)
                return;
            try
            {
                if (c is ListBox || c is ComboBox)
                    AttachSafeHoverTip(c);
                Control.ControlCollection kids = c.Controls;
                if (kids == null)
                    return;
                for (int i = 0; i < kids.Count; i++)
                {
                    try
                    {
                        AttachSafeHoverTree(kids[i], depth + 1);
                    }
                    catch
                    {
                    }
                }
            }
            catch
            {
            }
        }

        private static void AttachSafeHoverTip(Control c)
        {
            try
            {
                if (c == null || !HoverEnabled())
                    return;
                // 只做尺寸闸门（超大列表连提示也不挂），不看黑名单窗体。
                ListBox lb = c as ListBox;
                if (lb != null && lb.Items != null)
                {
                    int n = lb.Items.Count;
                    if (n > 3000)
                        return;
                    if (n > 150 && lb.DrawMode != DrawMode.Normal)
                        return;
                }
                ComboBox cb = c as ComboBox;
                if (cb != null && cb.Items != null && cb.Items.Count > 150)
                    return;
                object done;
                if (_safeHoverHooked.TryGetValue(c, out done))
                    return;
                _safeHoverHooked.Add(c, HoverMarker);
                c.MouseMove += OnSafeHoverMove;
                c.MouseLeave += OnSafeHoverLeave;
                c.Disposed += OnSafeHoverDisposed;
            }
            catch
            {
            }
        }

        /// <summary>取鼠标下的条目原文（条目可能不是 string，而是 vMix 的 LanguageString 之类）。</summary>
        private static string HoverItemText(Control c, Point p)
        {
            try
            {
                ListBox lb = c as ListBox;
                if (lb != null)
                {
                    int i = lb.IndexFromPoint(p);
                    if (i < 0 || i >= lb.Items.Count)
                        return null;
                    object o = lb.Items[i];
                    if (o == null)
                        return null;
                    string s = o as string;
                    return s ?? o.ToString();
                }
                ComboBox cb = c as ComboBox;
                if (cb != null)
                {
                    if (cb.DroppedDown)
                        return null;
                    return cb.Text;
                }
            }
            catch
            {
            }
            return null;
        }

        private static void OnSafeHoverMove(object sender, MouseEventArgs e)
        {
            if (!HoverEnabled()) return;
            try
            {
                Control c = sender as Control;
                if (c == null)
                    return;
                string raw = HoverItemText(c, e.Location);
                if (string.IsNullOrEmpty(raw))
                {
                    CancelSafeHover();
                    return;
                }
                string zh = Translate(raw);
                if (string.IsNullOrEmpty(zh) || string.Equals(zh, raw, StringComparison.Ordinal))
                {
                    CancelSafeHover();
                    return;
                }
                bool sameItem = ReferenceEquals(_safeHoverCtl, c) && string.Equals(_safeHoverText, zh, StringComparison.Ordinal);
                _safeHoverCtl = c;
                _safeHoverText = zh;
                _safeHoverPos = e.Location;
                if (sameItem)
                    return;   // 同一个条目：不用重排
                if (_safeHoverTimer == null)
                {
                    _safeHoverTimer = new System.Windows.Forms.Timer();
                    _safeHoverTimer.Interval = SafeHoverDelayMs;
                    _safeHoverTimer.Tick += OnSafeHoverTick;
                }
                // 提示已经在这个控件上弹着了（正在往下扫条目）→ 只等一个极短的间隔就换字，
                // 手感接近即时；但**仍然走定时器**，绝不在鼠标消息里同步 Show
                // （在 WM_MOUSEMOVE 里直接 Show 会让 WinForms 的 ToolTip 把自己 Hide 掉，
                //   实测窗口位置会跟着动、但 IsWindowVisible 一直是 False，屏幕上什么都看不到）。
                _safeHoverTimer.Interval = (_safeHoverShown && _safeHoverShownHandle == c.Handle)
                    ? SafeHoverSwitchMs
                    : SafeHoverDelayMs;
                _safeHoverTimer.Stop();
                _safeHoverTimer.Start();
            }
            catch
            {
            }
        }

        private static void OnSafeHoverTick(object sender, EventArgs e)
        {
            try
            {
                if (_safeHoverTimer != null)
                    _safeHoverTimer.Stop();
                ShowSafeHoverNow();
            }
            catch
            {
            }
        }

        /// <summary>真正把提示弹出来（必须在消息循环里被定时器调用，不在鼠标消息里同步执行）。</summary>
        private static void ShowSafeHoverNow()
        {
            try
            {
                Control c = _safeHoverCtl;
                string zh = _safeHoverText;
                if (c == null || string.IsNullOrEmpty(zh) || _safeHoverBusy)
                    return;
                if (!c.IsHandleCreated || !c.Visible)
                    return;
                _safeHoverBusy = true;
                try
                {
                    EnsureTip();
                    _hoverTip.Show(zh, c, _safeHoverPos.X + 18, _safeHoverPos.Y + 22, 12000);
                    _safeHoverShown = true;
                    _safeHoverShownHandle = c.Handle;
                }
                catch
                {
                }
                finally
                {
                    _safeHoverBusy = false;
                }
            }
            catch
            {
            }
        }

        private static void OnSafeHoverLeave(object sender, EventArgs e)
        {
            try
            {
                CancelSafeHover();
                if (_hoverTip != null)
                    _hoverTip.Hide(sender as Control);
            }
            catch
            {
            }
        }

        private static void OnSafeHoverDisposed(object sender, EventArgs e)
        {
            try
            {
                if (_safeHoverCtl == sender)
                    CancelSafeHover();
            }
            catch
            {
            }
        }

        private static void CancelSafeHover()
        {
            try
            {
                if (_safeHoverTimer != null)
                    _safeHoverTimer.Stop();
                _safeHoverCtl = null;
                _safeHoverText = null;
                _safeHoverShown = false;
                _safeHoverShownHandle = IntPtr.Zero;
            }
            catch
            {
            }
        }

        private static readonly Dictionary<string, bool> _autoSkip = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        private static bool IsBlacklistedForm(Form f)
        {
            try
            {
                string n = f == null ? null : f.Name;
                if (string.IsNullOrEmpty(n))
                    return false;
                if (_autoSkip.ContainsKey(n))
                    return true;
                for (int i = 0; i < FormBlacklist.Length; i++)
                {
                    if (string.Equals(n, FormBlacklist[i], StringComparison.OrdinalIgnoreCase))
                        return true;
                }
            }
            catch
            {
            }
            return false;
        }

        private static void SweepAll()
        {
            // 只有最外层扫描拥有这只看门狗；嵌套调用别把别人的预算清掉。
            bool owner = _sweepWatch == null;
            if (owner)
                _sweepWatch = Stopwatch.StartNew();
            try
            {
                SweepPopups();
                FormCollection forms = Application.OpenForms;
                if (forms == null)
                    return;
                for (int i = 0; i < forms.Count; i++)
                {
                    Form f = forms[i];
                    if (f == null)
                        continue;
                    if (IsBlacklistedForm(f))
                    {
                        // 黑名单 = 这个窗体我们一个字都不碰。
                        // 2026-11-16 修复：此前这里给黑名单窗体挂了 AttachHoverTree，
                        // 等于把"安全阀"绕过去了——而 frmShortcutFunction 正是历史上 ToolTip 重入
                        // 造成 USER32 栈溢出的那个窗体。
                        // 2026-11-19 第十轮：改用「延迟 + 独立定时器」的安全悬停（AttachSafeHoverTree），
                        // 提示不在列表的鼠标消息里同步弹出，避开重入；文字仍然一个字都不改。
                        if (IsSafeHoverForm(f))
                        {
                            AttachSafeHoverTree(f, 0);
                            Trace("form-skip", f.Name, "hover-only", "");
                        }
                        else
                        {
                            Trace("form-skip", f.Name, "no-touch", "");
                        }
                        continue;
                    }
                    try
                    {
                        Stopwatch w = Stopwatch.StartNew();
                        SweepControl(f, 0);
                        w.Stop();
                        // 自适应保护：某个窗体单次扫描超过 1.2 秒，就把它加入运行时黑名单，
                        // 以后不再碰它。宁可这个窗口不翻译，也不能拖住 UI 线程。
                        if (w.ElapsedMilliseconds > 1200)
                        {
                            _autoSkip[f.Name] = true;
                            Trace("form-auto-skip", f.Name, "", "ms=" + w.ElapsedMilliseconds);
                        }
                    }
                    catch
                    {
                    }
                }
            }
            finally
            {
                if (owner)
                    _sweepWatch = null;
            }
        }

        private static Stopwatch _sweepWatch;
        private static volatile string _curCtl = "";
        private static System.Threading.Timer _hbTimer;
        private static string _hbLastKey = "";
        private static DateTime _hbLastWrite = DateTime.MinValue;

        private static string SafeName(Control c)
        {
            try
            {
                if (c == null)
                    return "";
                Form f = null;
                try
                {
                    f = c.FindForm();
                }
                catch
                {
                }
                return (f == null ? "?" : f.Name) + "." + c.Name + "(" + c.GetType().Name + ")";
            }
            catch
            {
                return "?";
            }
        }

        /// <summary>心跳：每 3 秒把"当前正在处理的控件"写一行。
        /// 如果 vMix 卡死，心跳停止时最后那一行就是嫌疑控件（比猜快得多）。</summary>
        private static void StartHeartbeat()
        {
            try
            {
                // 原生对话框通道：100ms 扫描（与心跳的 3s 节奏无关，各自独立的定时器）
                StartMsgTimer();
                if (_hbTimer != null)
                    return;
                _hbTimer = new System.Threading.Timer(OnHeartbeat, null, 3000, 3000);
            }
            catch
            {
            }
        }

        private static void OnHeartbeat(object state)
        {
            try
            {
                string dir = LogDirectory();
                if (string.IsNullOrEmpty(dir))
                    return;
                // 原来每 3 秒无条件写一行（一天 28800 行）。现在只在「窗体+控件」变了时写，
                // 另外最多每 60 秒补一次心跳：卡死时仍能看出最后处理到哪个控件，写盘量降两个数量级。
                string cur = _curCtl == null ? "" : _curCtl;
                bool changed = !string.Equals(cur, _hbLastKey, StringComparison.Ordinal);
                if (!changed && (DateTime.UtcNow - _hbLastWrite).TotalSeconds < 60)
                    return;
                string line = DateTime.Now.ToString("HH:mm:ss.fff") + "\tcur=" + cur
                    + "\tforms=" + Application.OpenForms.Count + Environment.NewLine;
                AppendCapped(Path.Combine(dir, "heartbeat.log"), line);
                _hbLastKey = cur;
                _hbLastWrite = DateTime.UtcNow;
            }
            catch
            {
            }
        }

        private static void SweepControl(Control c, int depth)
        {
            if (c == null || depth > 40)
                return;
            // 时间预算：单次扫描最多 800ms。宁可这一轮少翻几个控件，也不能长时间占住 UI 线程
            // （「选择功能」那种一次灌 700 多项、vMix 自己就要 400ms 的窗口尤其危险）。
            if (_sweepWatch != null && _sweepWatch.ElapsedMilliseconds > 800)
                return;
            _curCtl = SafeName(c);

            // 图标字体硬保护：cmdMoveUp/cmdMoveDown 的 Text 是 "5"/"6"，靠 Webdings 画成上下箭头；
            // Tally 图标按钮的 i/l/M/S/Z/ON 同理 —— 这些"文字"是图形，翻成中文就成了乱码方块。
            try
            {
                if (c.Font != null && IsSymbolFont(c.Font.Name))
                    return;
            }
            catch
            {
            }

            // 只改"显示用"的文本。输入类控件的 Text 是用户数据/数值，绝不动。
            if (!IsInputControl(c))
            {
                string src = c.Text;
                string zh = Translate(src);
                if (string.Equals(zh, src, StringComparison.Ordinal))
                    LogMiss(src, c);
                else
                    SetSafe(c, zh);
            }

            // 挂"改动即刻回译"的钩子：vMix 在运行中会自己重写某些控件的 Text
            // （例如切转场时把 Cut 按钮文字重设成英文），只靠轮询会先露出英文。
            HookEvents(c);

            try
            {
                ContextMenuStrip cms = c.ContextMenuStrip;
                if (cms != null)
                    SweepMenu(cms.Items);
            }
            catch
            {
            }

            DataGridView dgv = c as DataGridView;
            if (dgv != null)
            {
                try
                {
                    for (int i = 0; i < dgv.Columns.Count; i++)
                    {
                        DataGridViewColumn col = dgv.Columns[i];
                        if (col != null)
                        {
                            string t = Translate(col.HeaderText);
                            if (!ReferenceEquals(t, col.HeaderText))
                                col.HeaderText = t;
                        }
                    }
                }
                catch
                {
                }
            }

            ListView lv = c as ListView;
            if (lv != null)
            {
                bool lvChanged = false;
                try
                {
                    for (int i = 0; i < lv.Columns.Count; i++)
                    {
                        ColumnHeader h = lv.Columns[i];
                        if (h != null)
                        {
                            string t = Translate(h.Text);
                            if (!ReferenceEquals(t, h.Text))
                            {
                                h.Text = t;
                                lvChanged = true;
                            }
                        }
                    }
                    // 明细行（快捷键表、触发器表等）：单元格文本不在 Controls 树里。
                    // 2026-11-16 修订：只对"纯展示"的表格翻译单元格。
                    // 触发器表、快捷键编辑表可能被 vMix 在保存/执行路径上按文字读回，
                    // 一旦被翻成中文就会出现"触发器设了却不执行"。列头始终安全，照译。
                    bool allowCells = IsListViewCellTranslatable(lv);
                    for (int i = 0; allowCells && i < lv.Items.Count; i++)
                    {
                        ListViewItem it = lv.Items[i];
                        if (it == null)
                            continue;
                        string t0 = Translate(it.Text);
                        if (!ReferenceEquals(t0, it.Text))
                        {
                            it.Text = t0;
                            lvChanged = true;
                        }
                        for (int j = 1; j < it.SubItems.Count; j++)
                        {
                            ListViewItem.ListViewSubItem sub = it.SubItems[j];
                            if (sub == null)
                                continue;
                            string t = Translate(sub.Text);
                            if (!ReferenceEquals(t, sub.Text))
                            {
                                sub.Text = t;
                                lvChanged = true;
                            }
                        }
                    }
                    if (lvChanged)
                        lv.Invalidate();
                }
                catch
                {
                }
            }

            ToolStrip ts = c as ToolStrip;
            if (ts != null)
            {
                try
                {
                    SweepMenu(ts.Items);
                }
                catch
                {
                }
            }

            // 下拉框 / 列表框的条目（功能下拉、转场名、分类名等）
            // 策略（2026-11-08 修订）：只要能走「显示层」，就绝不改数据本身。
            //   · 标准绘制（DrawMode.Normal）的列表：改用 ListControl.Format 事件，仅仅替换屏幕上画出来的字，
            //     Items 里仍是原始英文。这样 vMix 内部按文本查找功能名/事件名时永远找得到，
            //     「触发器选了却不执行」这类问题从根上不会发生。
            //   · 自绘列表（vMix.UIVerticalMenu 等，条目是 vMix.LanguageString 对象）：Format 不生效，
            //     只能改写对象自身的 Text 属性（不替换对象，保持点击逻辑）。
            // 列表条目一律不改写（条目文字就是"值"：功能名/事件名/源名，改了就按名查找失败）。
            // 只有数据绑定的列表用 Format 事件换显示层文字，Items 里永远是原始英文。
            ListBox lb = c as ListBox;
            if (lb != null)
            {
                try
                {
                    Trace("list-mode", lb.FindForm() == null ? "?" : lb.FindForm().Name, lb.Name,
                        "draw=" + lb.DrawMode + " bound=" + (lb.DataSource != null) + " n=" + lb.Items.Count);
                    AttachHoverTip(lb);
                    if (lb.DataSource != null)
                    {
                        lb.Format -= OnListFormat;
                        lb.Format += OnListFormat;
                    }
                }
                catch
                {
                }
            }

            // 下拉框条目同样一律不改写（vMix 会按条目文字回写 user.config，改成中文就切不回去）。
            // 设置页的取值下拉框连显示层也不碰；其余数据绑定的只换显示。
            ComboBox cb = c as ComboBox;
            if (cb != null)
            {
                try
                {
                    Trace("combo-mode", cb.FindForm() == null ? "?" : cb.FindForm().Name, cb.Name,
                        "draw=" + cb.DrawMode + " bound=" + (cb.DataSource != null) + " n=" + cb.Items.Count);
                    AttachHoverTip(cb);
                    Form ownerF = cb.FindForm();
                    bool inSettings = ownerF != null && string.Equals(ownerF.Name, "frmSettings", StringComparison.OrdinalIgnoreCase);
                    if (cb.DataSource != null && !inSettings)
                    {
                        cb.Format -= OnListFormat;
                        cb.Format += OnListFormat;
                    }
                }
                catch
                {
                }
            }

            // 表格（ListView 明细）：单元格文字一律不改 —— 触发器表、快捷键表的「功能」列就是
            // 功能名/事件名，vMix 存盘回读都靠它。这里只挂悬停提示（2026-11-25 第十九轮）。
            ListView lv2 = c as ListView;
            if (lv2 != null)
            {
                try
                {
                    Trace("listview-mode", lv2.FindForm() == null ? "?" : lv2.FindForm().Name, lv2.Name,
                        "view=" + lv2.View + " n=" + lv2.Items.Count + " ownerdraw=" + lv2.OwnerDraw);
                    AttachHoverTip(lv2);
                }
                catch
                {
                }
            }

            Control.ControlCollection kids = null;
            try
            {
                kids = c.Controls;
            }
            catch
            {
            }
            if (kids == null)
                return;
            for (int i = 0; i < kids.Count; i++)
            {
                try
                {
                    SweepControl(kids[i], depth + 1);
                }
                catch
                {
                }
            }
        }

        // 自定义对象条目（vMix.LanguageString 等）：反射改写其 Text 属性，
        // 不替换对象本身，避免破坏点击处理/选中逻辑。
        /// <summary>
        /// 数据绑定的列表（「选择功能」右侧两三百个功能名就是这种）只改显示、不改数据。
        /// 用 ListControl.Format 事件替换 e.Value，选中项仍是原始功能名，触发器照常工作。
        /// </summary>
        // 我们接管绘制的未绑定列表（Items 保持英文，画面显示中文）
        private static readonly object Marker = new object();




        /// <summary>值驱动列表的中文提示：鼠标停在哪一项，就在旁边显示该项的中文。
        /// 纯显示层，绝不改动条目本身，所以不会影响 vMix 按名查找（触发器照常执行）。</summary>
        private static readonly object HoverMarker = new object();
        private static readonly ConditionalWeakTable<Control, object> _hoverHooked = new ConditionalWeakTable<Control, object>();
        private static ToolTip _hoverTip;
        private static readonly ConditionalWeakTable<ToolStripItem, object> _itemHoverHooked = new ConditionalWeakTable<ToolStripItem, object>();
        private static string _lastMenuTip;
        private static string _hoverKey;

        // 悬停提示：默认开启（V2026-11-09 用户要求；与《使用说明》一致）。
        // 紧急禁用：%APPDATA%\vMixZh\no-hover.flag（优先级最高，立刻生效）。
        // 历史教训：ToolTip.Show 会在 vMix 自绘列表里形成嵌套消息循环，11-08 曾引发
        // USER32 栈溢出（0xc00000fd）→ 因此保留四道闸门：黑名单窗体不挂、自绘大列表不挂、
        // 超大列表（>3000 条）不挂、Show 期间防重入 + 250ms 限速。
        private static bool _hoverBusy;      // 防重入：Show/Hide 期间不再响应鼠标移动
        private static DateTime _hoverStamp = DateTime.MinValue;

        private static bool _hoverOn = true;
        private static DateTime _hoverOnStamp = DateTime.MinValue;

        private static bool HoverEnabled()
        {
            // 1 秒缓存：每个控件每一轮都会问一次，没必要每次都去查文件。
            // （2026-11-29：原来是 5 秒，勾上/取消「关闭悬停提示」后要等 5 秒才生效，用户以为没反应。）
            if ((DateTime.UtcNow - _hoverOnStamp).TotalSeconds < 1)
                return _hoverOn;
            _hoverOn = true;
            try
            {
                string ad = Environment.GetEnvironmentVariable("APPDATA");
                if (string.IsNullOrEmpty(ad))
                    ad = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                string dir = System.IO.Path.Combine(ad, "vMixZh");
                if (System.IO.File.Exists(System.IO.Path.Combine(dir, "no-hover.flag")))
                    _hoverOn = false;
                // 默认开启：不再要求 hover.flag（2026-11-19 修：此前的“需显式建 flag”与
                // 使用说明里“默认开启、no-hover.flag 关闭”的说法相反，导致升级后提示全没了）。
                // hover.flag 仍然认，只是不再必要，保留兼容旧装法。
            }
            catch
            {
                _hoverOn = false;
            }
            _hoverOnStamp = DateTime.UtcNow;
            return _hoverOn;
        }

        /// <summary>悬停是否允许挂在某个控件上（黑名单窗体 + 超大列表一律不挂）。</summary>
        private static bool HoverAllowedFor(Control c)
        {
            try
            {
                if (c == null || !HoverEnabled())
                    return false;
                Form f = null;
                try { f = c.FindForm(); }
                catch { }
                if (f != null && IsBlacklistedForm(f))
                    return false;
                ListBox lb = c as ListBox;
                if (lb != null && lb.Items != null)
                {
                    int n = lb.Items.Count;
                    // 硬上限：超大列表一律不挂（防嵌套消息循环把栈吃光）。
                    if (n > 3000)
                        return false;
                    // 自绘（owner-draw）大列表仍按老规矩 150 条封顶——11-08 的栈溢出就出在这类列表上。
                    // 普通 ListBox（触发器/快捷键的“选择功能”列表就是普通 ListBox，几百条）
                    // 逐条走 IndexFromPoint + ToolTip，实测安全，因此放宽。
                    if (n > 150 && lb.DrawMode != DrawMode.Normal)
                        return false;
                }
                ComboBox cb = c as ComboBox;
                if (cb != null && cb.Items != null && cb.Items.Count > 150)
                    return false;
                ListView lv = c as ListView;
                if (lv != null && lv.Items != null)
                {
                    int n = lv.Items.Count;
                    if (n > 3000)
                        return false;
                    // 自绘表格（vMix 的音频总线矩阵之类）一律不挂，避免重入。
                    if (n > 150 && lv.OwnerDraw)
                        return false;
                }
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static void AttachHoverTip(Control c)
        {
            try
            {
                if (c == null || !HoverAllowedFor(c))
                    return;
                object done;
                if (_hoverHooked.TryGetValue(c, out done))
                    return;
                _hoverHooked.Add(c, HoverMarker);
                c.MouseMove += OnHoverMove;
                c.MouseLeave += OnHoverLeave;
                ComboBox cb = c as ComboBox;
                if (cb != null)
                {
                    // 下拉展开时鼠标在“下拉窗口(ComboLBox)”里，ComboBox 自己收不到 MouseMove，
                    // 所以必须把那个弹出窗口单独挂上，否则提示只在选完之后才出现（对用户没意义）。
                    cb.DropDown += OnComboDropDown;
                    cb.DropDownClosed += OnComboDropDownClosed;
                }
            }
            catch
            {
            }
        }

        private static void OnHoverLeave(object sender, EventArgs e)
        {
            try
            {
                Control c = sender as Control;
                if (c != null && _hoverTip != null)
                    _hoverTip.Hide(c);
                _hoverKey = null;
            }
            catch
            {
            }
        }

        private static void OnHoverMove(object sender, MouseEventArgs e)
        {
            if (!HoverEnabled()) return;
            try
            {
                Control c = sender as Control;
                if (c == null)
                    return;
                string raw = null;
                ListBox lb = c as ListBox;
                ComboBox cb = c as ComboBox;
                ListView lv = c as ListView;
                if (lb != null)
                {
                    int i = lb.IndexFromPoint(e.Location);
                    if (i >= 0 && i < lb.Items.Count)
                        raw = lb.Items[i] as string;
                }
                else if (cb != null)
                {
                    // 已展开时由弹出窗口自己的钩子负责（OnComboPopupMove）；这里只在“未展开”时
                    // 显示当前选中项的中文，且不作为主要用法。
                    if (cb.DroppedDown)
                        return;
                    raw = cb.Text;
                }
                else if (lv != null)
                {
                    // 表格：取鼠标下那个单元格的文字（功能列 = OverlayInput1Out 之类）。
                    ListViewHitTestInfo hit = lv.HitTest(e.Location);
                    if (hit.Item == null)
                    {
                        if (_hoverTip != null)
                            _hoverTip.Hide(c);
                        _hoverKey = null;
                        return;
                    }
                    raw = hit.SubItem != null ? hit.SubItem.Text : hit.Item.Text;
                }
                if (raw == null)
                    return;
                string zh = Translate(raw);
                if (zh == null || zh == raw)
                {
                    if (_hoverTip != null)
                        _hoverTip.Hide(c);
                    _hoverKey = null;
                    return;
                }
                string key = c.Handle.ToString() + "|" + zh;
                if (key == _hoverKey)
                    return;
                _hoverKey = key;
                // 防重入 + 限速：ToolTip.Show 会跑嵌套消息循环，重入几次就会把栈吃光。
                // 限速只做"最小间隔"，从 250 ms 收到 80 ms：在列表/下拉里逐条移动时不再卡顿。
                if (_hoverBusy)
                    return;
                if ((DateTime.UtcNow - _hoverStamp).TotalMilliseconds < 80)
                    return;
                _hoverBusy = true;
                try
                {
                    EnsureTip();
                    _hoverTip.Show(zh, c, e.X + 18, e.Y + 22, 12000);
                }
                finally
                {
                    _hoverStamp = DateTime.UtcNow;
                    _hoverBusy = false;
                }
            }
            catch
            {
            }
        }

        // ---------- 原生对话框通道：规则表 ----------
        // vMix 的确认框/警告框是原生 #32770 窗口，正文在 Static 子控件里，
        // 既不在 Controls 树里也不在 Application.OpenForms 里，WinForms 这一套完全看不见。
        // 这里只做"原文 → 译文"的纯函数部分（可离线测试，见 plugin\test\TestMain.cs）；
        // 真正去改窗口文字的是下面的"扫描"区段。
        //
        // 规则行语法（UTF-8，'#' 开头或空行忽略）：
        //   Are you sure you want to delete the PlayList? => 确定要删除播放列表吗？
        //   Are you sure you want to delete the * PlayList? => 确定要删除播放列表“{1}”吗？
        // 每个 '*' 捕获一段（按出现顺序编号 {1}…{n}）；精确规则优先于通配规则。
        private sealed class MsgRule
        {
            public string[] Parts;   // 按 '*' 切开的字面段
            public string Out;       // 译文（含 {1} 占位）
            public int LitLen;       // 字面段总长，用来排优先级（越长越具体）
            public int Order;        // 文件出现顺序（长度相同时的稳定次序）
        }

        private static readonly object _msgLock = new object();
        private static readonly List<MsgRule> _msgRules = new List<MsgRule>();
        private static readonly Dictionary<string, string> _msgExact = new Dictionary<string, string>(StringComparer.Ordinal);

        internal static int MessageRuleCount
        {
            get
            {
                try
                {
                    lock (_msgLock)
                    {
                        return _msgExact.Count + _msgRules.Count;
                    }
                }
                catch
                {
                    return 0;
                }
            }
        }

        /// <summary>解析规则文件；返回成功载入的条数，失败返回 0（绝不抛异常）。</summary>
        internal static int LoadMessageRulesFrom(string path)
        {
            int added = 0;
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path))
                    return 0;
                string[] lines = File.ReadAllLines(path, Encoding.UTF8);
                List<MsgRule> newRules = new List<MsgRule>();
                List<KeyValuePair<string, string>> newExact = new List<KeyValuePair<string, string>>();
                for (int i = 0; i < lines.Length; i++)
                {
                    try
                    {
                        string line = lines[i];
                        if (line == null)
                            continue;
                        line = line.Trim();
                        if (line.Length == 0 || line[0] == '#')
                            continue;
                        // 只切第一次出现的 "=>"：译文里再出现 "=>" 属于译文正文
                        int sep = line.IndexOf("=>", StringComparison.Ordinal);
                        if (sep <= 0 || sep + 2 >= line.Length)
                            continue;
                        string en = line.Substring(0, sep).Trim();
                        string zh = line.Substring(sep + 2).Trim();
                        if (en.Length == 0 || zh.Length == 0)
                            continue;
                        // 转义：原生弹框正文常常本身含 CRLF（"xxx。\r\n要继续吗？"），单行规则写不出来，
                        // 所以在左值里支持字面量 \r \n \t（右值同样支持，译文需要真换行时用 \n）。
                        // 不含反斜杠的行解析结果与以前完全一致。
                        en = UnescapeRuleText(en);
                        zh = UnescapeRuleText(zh);
                        if (en.Length == 0 || zh.Length == 0)
                            continue;
                        if (en.IndexOf('*') >= 0)
                        {
                            MsgRule r = new MsgRule();
                            r.Parts = en.Split('*');
                            r.Out = zh;
                            r.LitLen = en.Replace("*", "").Length;
                            r.Order = added;
                            if (r.Parts.Length >= 2)
                            {
                                newRules.Add(r);
                                added++;
                            }
                            continue;
                        }
                        newExact.Add(new KeyValuePair<string, string>(en, zh));
                        added++;
                    }
                    catch
                    {
                    }
                }
                lock (_msgLock)
                {
                    for (int i = 0; i < newExact.Count; i++)
                    {
                        if (!_msgExact.ContainsKey(newExact[i].Key))
                            _msgExact[newExact[i].Key] = newExact[i].Value;
                    }
                    for (int i = 0; i < newRules.Count; i++)
                    {
                        newRules[i].Order = _msgRules.Count + i;
                        _msgRules.Add(newRules[i]);
                    }
                    // 字面段总长降序（越具体越先试），同长按文件顺序 —— 保证结果稳定
                    _msgRules.Sort(delegate(MsgRule a, MsgRule b)
                    {
                        int c = b.LitLen.CompareTo(a.LitLen);
                        return c != 0 ? c : a.Order.CompareTo(b.Order);
                    });
                }
                return added;
            }
            catch
            {
                return 0;
            }
        }

        // 规则文本里的转义：\r → CR、\n → LF、\t → TAB、\\ → 反斜杠自身。
        // 只认这四个，其它 "\x" 原样保留（不误伤原文里本来就有反斜杠的行）。
        private static string UnescapeRuleText(string s)
        {
            try
            {
                if (s == null || s.IndexOf('\\') < 0)
                    return s;
                StringBuilder sb = new StringBuilder(s.Length);
                for (int i = 0; i < s.Length; i++)
                {
                    char ch = s[i];
                    if (ch == '\\' && i + 1 < s.Length)
                    {
                        char nx = s[i + 1];
                        if (nx == 'r') { sb.Append('\r'); i++; continue; }
                        if (nx == 'n') { sb.Append('\n'); i++; continue; }
                        if (nx == 't') { sb.Append('\t'); i++; continue; }
                        if (nx == '\\') { sb.Append('\\'); i++; continue; }
                    }
                    sb.Append(ch);
                }
                return sb.ToString();
            }
            catch
            {
                return s;
            }
        }

        /// <summary>从 %APPDATA%\vMixZh\zh-msg.txt（没有则 dll 同目录）重新载入规则表。</summary>
        internal static void ReloadMessageTable()
        {
            try
            {
                lock (_msgLock)
                {
                    _msgExact.Clear();
                    _msgRules.Clear();
                }
                string path = null;
                try
                {
                    string ad = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                    if (!string.IsNullOrEmpty(ad))
                    {
                        string p = Path.Combine(Path.Combine(ad, "vMixZh"), "zh-msg.txt");
                        if (File.Exists(p))
                            path = p;
                    }
                }
                catch
                {
                }
                if (path == null)
                {
                    try
                    {
                        string loc = Assembly.GetExecutingAssembly().Location;
                        if (!string.IsNullOrEmpty(loc))
                        {
                            string d = Path.GetDirectoryName(loc);
                            if (!string.IsNullOrEmpty(d))
                            {
                                string p = Path.Combine(d, "zh-msg.txt");
                                if (File.Exists(p))
                                    path = p;
                            }
                        }
                    }
                    catch
                    {
                    }
                }
                if (path == null)
                    return;
                int n = LoadMessageRulesFrom(path);
                AppendCapped(Path.Combine(LogDirectory(), "msg-rules.log"),
                    DateTime.Now.ToString("HH:mm:ss.fff") + "\tload\t" + Path.GetFileName(path) + "\trules=" + n + Environment.NewLine);
            }
            catch
            {
            }
        }

        /// <summary>对话框原文 → 中文。未命中/异常一律原样返回（绝不能把原文改成空）。</summary>
        internal static string TranslateDialogText(string raw)
        {
            if (raw == null || raw.Length == 0)
                return raw;
            try
            {
                lock (_msgLock)
                {
                    string zh;
                    if (_msgExact.TryGetValue(raw, out zh))
                        return zh;
                    for (int i = 0; i < _msgRules.Count; i++)
                    {
                        string s;
                        if (TryMatchMsgRule(_msgRules[i], raw, out s))
                            return s;
                    }
                }
            }
            catch
            {
            }
            return raw;
        }

        private static bool TryMatchMsgRule(MsgRule r, string raw, out string result)
        {
            result = null;
            try
            {
                string[] parts = r.Parts;
                if (parts == null || parts.Length < 2)
                    return false;

                string head = parts[0];
                string tail = parts[parts.Length - 1];
                if (!raw.StartsWith(head, StringComparison.Ordinal))
                    return false;
                if (!raw.EndsWith(tail, StringComparison.Ordinal))
                    return false;

                int cursor = head.Length;
                int endLimit = raw.Length - tail.Length;
                if (endLimit < cursor)
                    return false;

                string[] caps = new string[parts.Length - 1];
                for (int i = 1; i < parts.Length - 1; i++)
                {
                    string seg = parts[i];
                    if (seg.Length == 0)
                        return false;   // "**" 这种连写没有意义
                    int at = raw.IndexOf(seg, cursor, StringComparison.Ordinal);
                    if (at < 0 || at + seg.Length > endLimit)
                        return false;
                    caps[i - 1] = raw.Substring(cursor, at - cursor);
                    cursor = at + seg.Length;
                }
                if (cursor > endLimit)
                    return false;
                caps[parts.Length - 2] = raw.Substring(cursor, endLimit - cursor);

                result = FillMsgTemplate(r.Out, caps);
                return true;
            }
            catch
            {
                result = null;
                return false;
            }
        }

        // 把 {1}..{n} 换成捕获片段；未知编号原样保留（宁可露出占位符也不丢字）
        private static string FillMsgTemplate(string tpl, string[] caps)
        {
            StringBuilder sb = new StringBuilder(tpl.Length + 32);
            for (int i = 0; i < tpl.Length; i++)
            {
                char ch = tpl[i];
                if (ch == '{')
                {
                    int j = i + 1;
                    int num = 0;
                    int digits = 0;
                    while (j < tpl.Length && tpl[j] >= '0' && tpl[j] <= '9' && digits < 3)
                    {
                        num = num * 10 + (tpl[j] - '0');
                        j++;
                        digits++;
                    }
                    if (digits > 0 && j < tpl.Length && tpl[j] == '}'
                        && num >= 1 && num <= caps.Length && caps[num - 1] != null)
                    {
                        sb.Append(caps[num - 1]);
                        i = j;
                        continue;
                    }
                }
                sb.Append(ch);
            }
            return sb.ToString();
        }

        // 图标字体：这些字体的"文字"其实是图标（cmdMoveUp 的 Text="5" 画成向上箭头），
        // 改它的 Text 等于把图标换成乱码，必须整类跳过。
        private static readonly string[] SymbolFontNames = new string[]
        {
            "Webdings", "Wingdings", "Marlett", "Segoe MDL2 Assets", "Segoe UI Symbol",
            "Segoe Fluent Icons", "Font Awesome", "Material Icons", "Symbol"
        };

        internal static bool IsSymbolFont(string fontFamily)
        {
            try
            {
                if (string.IsNullOrEmpty(fontFamily))
                    return false;
                string f = fontFamily.Trim();
                if (f.Length == 0)
                    return false;
                for (int i = 0; i < SymbolFontNames.Length; i++)
                {
                    if (f.StartsWith(SymbolFontNames[i], StringComparison.OrdinalIgnoreCase))
                        return true;
                }
                return false;
            }
            catch
            {
                return false;
            }
        }

        // ---------- 原生对话框通道：扫描 ----------
        // 每 100ms 扫一遍本进程的顶层窗口，挑出 #32770（原生 MessageBox 的窗口类），
        // 再枚举它的子窗口，只改 class == "Static" 且能被规则表命中的那些。
        // 不做子类化、不碰 WM_PAINT、不碰按钮文字（按钮是 OS 自己的语言）。
        // 注意：本插件跑在 vMix 的数据源线程上，不是 UI 线程，所以必须用 EnumWindows
        //   + GetWindowThreadProcessId 过滤本进程，EnumThreadWindows(GetCurrentThreadId())
        //   在这里看不到 UI 线程的对话框。
        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);
        [DllImport("user32.dll")]
        private static extern bool EnumChildWindows(IntPtr hWndParent, EnumWindowsProc lpEnumFunc, IntPtr lParam);
        [DllImport("user32.dll")]
        private static extern int GetWindowThreadProcessId(IntPtr hWnd, out int lpdwProcessId);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassNameW(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowTextW(IntPtr hWnd, StringBuilder lpString, int nMaxCount);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowTextLengthW(IntPtr hWnd);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool SetWindowTextW(IntPtr hWnd, string lpString);
        [DllImport("user32.dll")]
        private static extern bool IsWindow(IntPtr hWnd);

        private const string DialogClass = "#32770";
        private const string StaticClass = "Static";

        private static readonly Dictionary<IntPtr, string> _msgPatched = new Dictionary<IntPtr, string>();
        private static readonly HashSet<string> _msgDumped = new HashSet<string>(StringComparer.Ordinal);
        private static int _msgSweeping;   // 0/1，Interlocked 互斥（100ms 定时器可能重入）
        private static System.Threading.Timer _msgTimer;
        private static bool _msgTimerStarted;

        /// <summary>100ms 扫描定时器（幂等，只建一次）。</summary>
        private static void StartMsgTimer()
        {
            try
            {
                if (_msgTimerStarted && _msgTimer != null)
                    return;
                _msgTimerStarted = true;
                _msgTimer = new System.Threading.Timer(OnMsgTimer, null, 100, 100);
            }
            catch
            {
            }
        }

        private static void OnMsgTimer(object state)
        {
            try
            {
                SweepMessageBoxes();
            }
            catch
            {
            }
        }

        private static void SweepMessageBoxes()
        {
            if (System.Threading.Interlocked.Exchange(ref _msgSweeping, 1) != 0)
                return;
            try
            {
                // 暂停开关：连扫描都不做
                if (IsPaused())
                    return;
                if (MessageRuleCount == 0)
                    return;

                int myPid;
                try
                {
                    myPid = Process.GetCurrentProcess().Id;
                }
                catch
                {
                    return;
                }

                List<IntPtr> wins = new List<IntPtr>();
                try
                {
                    EnumWindows(delegate(IntPtr h, IntPtr p)
                    {
                        try
                        {
                            wins.Add(h);
                        }
                        catch
                        {
                        }
                        return true;
                    }, IntPtr.Zero);
                }
                catch
                {
                }

                for (int i = 0; i < wins.Count; i++)
                {
                    try
                    {
                        IntPtr h = wins[i];
                        int pid;
                        GetWindowThreadProcessId(h, out pid);
                        if (pid != myPid)
                            continue;
                        if (!string.Equals(WindowClassOf(h), DialogClass, StringComparison.Ordinal))
                            continue;
                        SweepDialogChildren(h);
                    }
                    catch
                    {
                    }
                }

                DropDeadPatched();
            }
            catch
            {
            }
            finally
            {
                System.Threading.Interlocked.Exchange(ref _msgSweeping, 0);
            }
        }

        // 只改 #32770 里的 Static；取不到文本、规则不命中、写失败都原样不动。
        private static void SweepDialogChildren(IntPtr dlg)
        {
            List<IntPtr> kids = new List<IntPtr>();
            try
            {
                EnumChildWindows(dlg, delegate(IntPtr h, IntPtr p)
                {
                    try
                    {
                        kids.Add(h);
                    }
                    catch
                    {
                    }
                    return true;
                }, IntPtr.Zero);
            }
            catch
            {
            }

            for (int i = 0; i < kids.Count; i++)
            {
                try
                {
                    IntPtr h = kids[i];
                    if (!string.Equals(WindowClassOf(h), StaticClass, StringComparison.Ordinal))
                        continue;
                    string raw = WindowTextOf(h);
                    if (string.IsNullOrEmpty(raw))
                        continue;
                    // 同一窗口 + 同一原文只写一次：避免每 100ms 反复 SetWindowText 造成闪烁/丢焦点
                    string done;
                    if (_msgPatched.TryGetValue(h, out done) && string.Equals(done, raw, StringComparison.Ordinal))
                        continue;
                    string zh = TranslateDialogText(raw);
                    if (zh == null || string.Equals(zh, raw, StringComparison.Ordinal))
                        continue;   // 不命中一律跳过 —— 绝不能把原文改成空
                    if (SetWindowTextW(h, zh))
                    {
                        _msgPatched[h] = raw;
                        LogMsgHit(raw, zh);
                    }
                }
                catch
                {
                }
            }
        }

        private static void DropDeadPatched()
        {
            try
            {
                if (_msgPatched.Count == 0)
                    return;
                List<IntPtr> dead = null;
                foreach (IntPtr k in _msgPatched.Keys)
                {
                    bool alive;
                    try
                    {
                        alive = IsWindow(k);
                    }
                    catch
                    {
                        alive = false;
                    }
                    if (alive)
                        continue;
                    if (dead == null)
                        dead = new List<IntPtr>();
                    dead.Add(k);
                }
                if (dead == null)
                    return;
                for (int i = 0; i < dead.Count; i++)
                    _msgPatched.Remove(dead[i]);
            }
            catch
            {
            }
        }

        private static string WindowClassOf(IntPtr h)
        {
            try
            {
                StringBuilder sb = new StringBuilder(256);
                int n = GetClassNameW(h, sb, sb.Capacity);
                return n > 0 ? sb.ToString() : "";
            }
            catch
            {
                return "";
            }
        }

        private static string WindowTextOf(IntPtr h)
        {
            try
            {
                int len = GetWindowTextLengthW(h);
                if (len <= 0 || len > 8192)
                    return null;
                StringBuilder sb = new StringBuilder(len + 2);
                int got = GetWindowTextW(h, sb, sb.Capacity);
                return got > 0 ? sb.ToString() : null;
            }
            catch
            {
                return null;
            }
        }

        // 命中记录：同一条原文+译文只记一次，免得 100ms 扫描把日志刷爆
        private static void LogMsgHit(string raw, string zh)
        {
            try
            {
                string key = raw + "\u0001" + zh;
                // 弹框正文里常带用户自己的工程名/输入名（"确定要删除播放列表“某某项目”吗？"），
                // 与 menu-dump 同一条规矩：只有 trace.flag 打开时才落盘。
                if (!TraceEnabled())
                    return;
                if (!_msgDumped.Add(key))
                    return;
                if (_msgDumped.Count > 2000)
                    _msgDumped.Clear();
                AppendCapped(Path.Combine(LogDirectory(), "msg-dump.log"),
                    DateTime.Now.ToString("HH:mm:ss.fff") + "\t" + raw + " => " + zh + Environment.NewLine);
            }
            catch
            {
            }
        }

        // ---------- ComboBox 弹出列表的中文悬停提示（只读） ----------
        private static readonly Dictionary<IntPtr, ComboHover> _comboHovers = new Dictionary<IntPtr, ComboHover>();

        private static void OnComboDropDown(object sender, EventArgs e)
        {
            try
            {
                ComboBox cb = sender as ComboBox;
                if (cb == null || !cb.IsHandleCreated)
                    return;
                COMBOBOXINFO info = new COMBOBOXINFO();
                info.cbSize = Marshal.SizeOf(typeof(COMBOBOXINFO));
                if (!GetComboBoxInfo(cb.Handle, ref info) || info.hwndList == IntPtr.Zero)
                    return;
                ComboHover h;
                if (!_comboHovers.TryGetValue(info.hwndList, out h))
                {
                    h = new ComboHover();
                    h.Host = cb;
                    h.ListHandle = info.hwndList;
                    _comboHovers[info.hwndList] = h;
                    // 下拉框被销毁时把登记表里的项清掉（展开中被关闭时 DropDownClosed 不会来）。
                    ComboHover hh = h;
                    IntPtr lh = info.hwndList;
                    cb.Disposed += delegate
                    {
                        try
                        {
                            hh.Detach();
                            _comboHovers.Remove(lh);
                        }
                        catch
                        {
                        }
                    };
                }
                h.Host = cb;
                h.Attach();
                Trace("combo-hover-attach", SafeName(cb), "", "list=" + info.hwndList.ToString("X"));
            }
            catch
            {
            }
        }

        private static void OnComboDropDownClosed(object sender, EventArgs e)
        {
            try
            {
                ComboBox cb = sender as ComboBox;
                if (cb == null || !cb.IsHandleCreated)
                    return;
                COMBOBOXINFO info = new COMBOBOXINFO();
                info.cbSize = Marshal.SizeOf(typeof(COMBOBOXINFO));
                if (!GetComboBoxInfo(cb.Handle, ref info))
                    return;
                ComboHover h;
                if (_comboHovers.TryGetValue(info.hwndList, out h))
                    h.Detach();
                HideTip(cb);
            }
            catch
            {
            }
        }

        /// <summary>挂在 ComboBox 的下拉列表窗口上，只处理 WM_MOUSEMOVE，其它消息原样传递。</summary>
        private sealed class ComboHover : NativeWindow
        {
            public ComboBox Host;
            public IntPtr ListHandle;
            private bool _on;

            public void Attach()
            {
                if (_on || ListHandle == IntPtr.Zero)
                    return;
                try
                {
                    AssignHandle(ListHandle);
                    _on = true;
                }
                catch
                {
                }
            }

            public void Detach()
            {
                if (!_on)
                    return;
                try
                {
                    ReleaseHandle();
                }
                catch
                {
                }
                _on = false;
            }

            protected override void WndProc(ref Message m)
            {
                try
                {
                    if (m.Msg == 0x0200) // WM_MOUSEMOVE：lParam 就是弹出窗口的客户坐标
                        ShowTipForPoint(Host, ListHandle, (int)(long)m.LParam);
                }
                catch
                {
                }
                base.WndProc(ref m);
            }
        }

        private static void ShowTipForPoint(ComboBox cb, IntPtr list, int lp)
        {
            if (!HoverEnabled()) { HideTip(cb); return; }
            try
            {
                if (cb == null || list == IntPtr.Zero || cb.Items.Count == 0)
                    return;
                long r = (long)SendMessage(list, 0x01A9 /*LB_ITEMFROMPOINT*/, IntPtr.Zero, (IntPtr)lp);
                int idx = (int)(r & 0xFFFF);
                bool outside = ((r >> 16) & 1) != 0;
                if (outside || idx < 0 || idx >= cb.Items.Count)
                {
                    HideTip(cb);
                    return;
                }
                string raw = cb.GetItemText(cb.Items[idx]);
                string zh = Translate(raw);
                if (string.IsNullOrEmpty(zh) || zh == raw)
                {
                    HideTip(cb);
                    return;
                }
                string key = "popup|" + list.ToString() + "|" + idx + "|" + zh;
                if (key == _hoverKey)
                    return;
                _hoverKey = key;

                // 提示框放在该行右侧，避免挡住正在看的那一条
                RECT rc = new RECT();
                if (SendMessage(list, 0x0198 /*LB_GETITEMRECT*/, (IntPtr)idx, ref rc) == IntPtr.Zero)
                    return;
                CbPoint p1 = new CbPoint();
                p1.X = rc.Right;
                p1.Y = rc.Top;
                ClientToScreen(list, ref p1);
                Point local = cb.PointToClient(new Point(p1.X + 6, p1.Y - 2));

                EnsureTip();
                if (_hoverBusy)
                    return;
                if ((DateTime.UtcNow - _hoverStamp).TotalMilliseconds < 80)
                    return;
                _hoverBusy = true;
                try
                {
                    _hoverTip.Show(zh, cb, local.X, local.Y, 15000);
                }
                finally
                {
                    _hoverStamp = DateTime.UtcNow;
                    _hoverBusy = false;
                }
            }
            catch
            {
            }
        }

        private static void EnsureTip()
        {
            if (_hoverTip == null)
            {
                _hoverTip = new ToolTip();
                _hoverTip.InitialDelay = 60;
                _hoverTip.ReshowDelay = 30;
                _hoverTip.AutoPopDelay = 15000;
                _hoverTip.ShowAlways = true;
                _hoverTip.UseFading = false;
                _hoverTip.UseAnimation = false;
            }
        }

        // 菜单项悬停：只读显示中文，不改动条目文字（值驱动菜单项保持英文以防点击失效）。
        private static void OnMenuItemHover(object sender, EventArgs e)
        {
            if (!HoverEnabled()) return;
            try
            {
                ToolStripItem it = sender as ToolStripItem;
                if (it == null || string.IsNullOrEmpty(it.Text))
                    return;
                string zh = Translate(it.Text);
                if (zh == it.Text)
                {
                    if (_hoverTip != null)
                        _hoverTip.Hide(it.Owner);
                    return;
                }
                if (_lastMenuTip == zh)
                    return;
                // 与控件悬停共用同一道防重入闸门：菜单项的 MouseHover 也跑在消息循环里，
                // 不设闸门时 ToolTip.Show 的嵌套消息会再触发一次 Hover（11-08 栈溢出的配方）。
                if (_hoverBusy)
                    return;
                if ((DateTime.UtcNow - _hoverStamp).TotalMilliseconds < 80)
                    return;
                _hoverBusy = true;
                try
                {
                    EnsureTip();
                    _lastMenuTip = zh;
                    _hoverTip.Show(zh, it.Owner, new Point(Cursor.Position.X - it.Owner.PointToScreen(Point.Empty).X + 16, Cursor.Position.Y - it.Owner.PointToScreen(Point.Empty).Y + 26), 2000);
                    _hoverStamp = DateTime.UtcNow;
                }
                finally
                {
                    _hoverBusy = false;
                }
            }
            catch
            {
            }
        }

        // 鼠标离开菜单项就收起提示：否则提示会滞留 2 秒，遮住旁边刚点开的菜单（用户实测反馈）。
        private static void OnMenuItemLeave(object sender, EventArgs e)
        {
            try
            {
                ToolStripItem it = sender as ToolStripItem;
                if (it != null && _hoverTip != null)
                    _hoverTip.Hide(it.Owner);
                _lastMenuTip = null;
            }
            catch
            {
            }
        }
        private static void HideTip(Control c)
        {
            try
            {
                if (_hoverTip != null && c != null)
                    _hoverTip.Hide(c);
                _hoverKey = null;
            }
            catch
            {
            }
        }





        private static void OnListFormat(object sender, ListControlConvertEventArgs e)
        {            try
            {
                string s = e.Value as string;
                if (s == null)
                    s = ReadTextProperty(e.ListItem);
                // 数据绑定的下拉框（如"输出→资源"那几列）里装的是枚举/对象，
                // 既不是 string 也没有 Text 属性，只能退到 ToString() 拿英文名。
                // 这里只改显示，绑定值本身不动。
                if (s == null && e.Value != null)
                    s = e.Value.ToString();
                if (s == null || s.Length == 0)
                    return;
                string zh = Translate(s);
                if (zh != null && zh != s)
                    e.Value = zh;
                // 注意：Format 事件在绘制时逐项触发，这里绝不写日志（磁盘 I/O 会造成可见卡顿/闪烁）
            }
            catch
            {
            }
        }

        /// <summary>
        /// 按 Text/Caption/Title 顺序找只读字符串属性并取值（不改写）。</summary>
        private static string ReadTextProperty(object item)
        {
            if (item == null)
                return null;
            string[] names = new string[] { "Text", "Caption", "Title" };
            Type type = item.GetType();
            for (int i = 0; i < names.Length; i++)
            {
                try
                {
                    PropertyInfo p = type.GetProperty(names[i], BindingFlags.Public | BindingFlags.Instance);
                    if (p == null || !p.CanRead || p.PropertyType != typeof(string))
                        continue;
                    string v = p.GetValue(item, null) as string;
                    if (v != null)
                        return v;
                }
                catch
                {
                }
            }
            return null;
        }





        [StructLayout(LayoutKind.Sequential)]
        private struct CbRect
        {
            public int left;
            public int top;
            public int right;
            public int bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct COMBOBOXINFO
        {
            public int cbSize;
            public CbRect rcItem;
            public CbRect rcButton;
            public int stateButton;
            public IntPtr hwndCombo;
            public IntPtr hwndItem;
            public IntPtr hwndList;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct CbPoint
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [DllImport("user32.dll")]
        private static extern bool GetComboBoxInfo(IntPtr hwnd, ref COMBOBOXINFO pcbi);

        [DllImport("user32.dll")]
        private static extern bool ScreenToClient(IntPtr hWnd, ref CbPoint pt);

        [DllImport("user32.dll")]
        private static extern bool ClientToScreen(IntPtr hWnd, ref CbPoint pt);

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, ref RECT lParam);









        /// <summary>
        /// 抢在控件处理之前动手：鼠标按下/抬起、回车/空格时先把菜单文字还原成英文。
        /// 方向键不处理，否则上下移动时文字会来回跳。
        /// </summary>
        private sealed class MenuClickRestoreFilter : IMessageFilter
        {
            private const int WM_LBUTTONDOWN = 0x0201;
            private const int WM_LBUTTONUP = 0x0202;
            private const int WM_KEYDOWN = 0x0100;

            private static int _msgLog;
            public bool PreFilterMessage(ref Message m)
            {
                try
                {
                    if (_msgLog < 80)
                    {
                        _msgLog++;
                        Trace("filter-msg", "", "", "msg=" + m.Msg + " hwnd=" + m.HWnd.ToInt64());
                    }
                    if (m.Msg != WM_LBUTTONDOWN && m.Msg != WM_LBUTTONUP && m.Msg != WM_KEYDOWN)
                        return false;
                    if (m.Msg == WM_KEYDOWN)
                    {
                        int vk = m.WParam.ToInt32();
                        if (vk != 0x0D && vk != 0x20)
                            return false;
                    }
                    Control hit = Control.FromHandle(m.HWnd);
                    ToolStrip ts = hit as ToolStrip;
                    if (ts != null)
                        RestoreMenuForClick(ts);
                }
                catch
                {
                }
                return false;
            }
        }

        private static bool _filterAdded;
        private static void EnsureMenuClickFilter()
        {
            if (_filterAdded)
                return;
            try
            {
                Application.AddMessageFilter(new MenuClickRestoreFilter());
                _filterAdded = true;   // 装成功才算数，否则下次 Pump 重试
            }
            catch
            {
            }
        }

        // 菜单项（ToolStripItem）的显示文字也可能被 vMix 当作"点了哪一项"的依据，
        // 因此点之前那一刻要把它改回英文；300ms 后再翻回中文。
        /// <summary>true = 连菜单项文字一起翻（有"点了没反应"风险）；false = 只挂中文提示。</summary>
        private static bool TranslateMenuText { get { return File.Exists(Path.Combine(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "vMixZh"), "menu-zh.flag")); } }

        private static DateTime _paintZhStamp = DateTime.MinValue;
        private static readonly Dictionary<ToolStripItem, string> _origItemText = new Dictionary<ToolStripItem, string>();
        // 控件原文：勾「暂停汉化」时用它把文字还原成英文（不用重启 vMix）。
        // 用 ConditionalWeakTable，控件销毁后自动回收，不会长期占着已关掉的窗体。
        private static readonly ConditionalWeakTable<Control, string> _origCtlText = new ConditionalWeakTable<Control, string>();
        private static bool _reverting;
        private static bool _pausedSeen;
        private static readonly Dictionary<ToolStrip, DateTime> _menuRestoreStamp = new Dictionary<ToolStrip, DateTime>();

        private static void RestoreMenuForClick(ToolStrip ts)
        {
            if (ts == null)
                return;
            // 2026-11-16 修复：TickCount 开机 49.7 天后会回绕成负数，
            // 差值判断会失真并误抑制点击前还原英文。改用墙钟时间。
            DateTime now = DateTime.UtcNow;
            DateTime last;
            if (_menuRestoreStamp.TryGetValue(ts, out last) && (now - last).TotalMilliseconds < 300)
                return;
            _menuRestoreStamp[ts] = now;
            int n = 0;
            Trace("menu-restore-begin", ts.Name, ts.GetType().Name, "items=" + ts.Items.Count);
            try
            {
                _textFixBusy = true;   // 别让 OnItemTextChanged 立刻把它翻回中文
                // 快照：还原过程中 TextChanged 钩子可能往 _origItemText 里加键，
                // 直接遍历原字典会抛「集合已修改」，异常被吞掉后还原只做一半。
                foreach (KeyValuePair<ToolStripItem, string> kv in new List<KeyValuePair<ToolStripItem, string>>(_origItemText))
                {
                    try
                    {
                        if (kv.Key.Owner == ts && kv.Key.Text != kv.Value)
                        {
                            kv.Key.Text = kv.Value;
                            n++;
                        }
                    }
                    catch
                    {
                    }
                }
            }
            catch
            {
            }
            finally
            {
                _textFixBusy = false;
            }
            Trace("restore-menu", SafeName(ts), ts.Name, "n=" + n);
        }





        private static readonly HashSet<string> _menuDumped = new HashSet<string>();

        /// <summary>诊断：把菜单的原始条目（英文原文、是否可用、子项数）落盘，用来判断点击失效是否与翻译有关。
        /// 只在 trace 开关（%APPDATA%\vMixZh\trace.flag）打开时才落盘：「最近打开」类菜单里
        /// 是用户工程的完整路径，默认写盘等于把用户名/网络共享泄进日志。</summary>
        private static void DumpMenu(ToolStripItemCollection items, string key)
        {
            try
            {
                if (items == null || _menuDumped.Contains(key) || !TraceEnabled())
                    return;
                _menuDumped.Add(key);
                StringBuilder sb = new StringBuilder();
                sb.AppendLine("== " + key + "  items=" + items.Count + "  " + DateTime.Now.ToString("HH:mm:ss"));
                for (int i = 0; i < items.Count; i++)
                {
                    ToolStripItem it = items[i];
                    if (it == null)
                        continue;
                    ToolStripMenuItem mi = it as ToolStripMenuItem;
                    int sub = mi != null && mi.DropDownItems != null ? mi.DropDownItems.Count : 0;
                    sb.AppendLine(i + "\t[" + it.Text + "]\tenabled=" + it.Enabled + "\tvisible=" + it.Available
                        + "\ttype=" + it.GetType().Name + "\tsub=" + sub + "\tname=" + it.Name);
                }
                AppendCapped(Path.Combine(LogDirectory(), "menu-dump.log"), sb.ToString());
                Trace("menu-dump", key, "", "items=" + items.Count);
            }
            catch
            {
            }
        }

        // 叶子菜单项允许直译的菜单白名单（必须逐个实测确认"点了能生效"）。
        // cmDataSources = 主窗口右下角工具菜单（数据源管理器/触发器管理器/…），已实测可点。
        private static readonly string[] LeafTranslatableMenus = new string[] { "cmDataSources" };

        private static bool IsLeafTranslatableMenu(string menuName)
        {
            if (string.IsNullOrEmpty(menuName))
                return false;
            for (int i = 0; i < LeafTranslatableMenus.Length; i++)
            {
                if (string.Equals(menuName, LeafTranslatableMenus[i], StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        private static void SweepMenu(ToolStripItemCollection items)        {
            if (items == null)
                return;
            try
            {
                if (items.Count > 0 && items[0] != null && items[0].Owner != null)
                    DumpMenu(items, items[0].Owner.Name);
            }
            catch
            {
            }
            // 自带 ToolTipText 提示与 MouseHover 提示会叠成两层（实测截图两张提示框重叠），
            // 因此显式关闭自带的 ShowItemToolTips，只保留 MouseHover 一路。
            try
            {
                ToolStrip ownTip = (items.Count > 0 && items[0] != null) ? items[0].Owner : null;
                if (ownTip != null && ownTip.ShowItemToolTips)
                    ownTip.ShowItemToolTips = false;
            }
            catch
            {
            }
            // 逐条挂 MouseHover：vMix 的 ContextMenuStrip 上 ToolStripItem.ToolTipText 实测不弹
            // （即使 ShowItemToolTips=true），因此自己接管悬停提示。
            try
            {
                for (int k = 0; k < items.Count; k++)
                {
                    ToolStripItem itk = items[k];
                    if (itk == null)
                        continue;
                    object dummy2;
                    if (!_itemHoverHooked.TryGetValue(itk, out dummy2))
                    {
                        _itemHoverHooked.Add(itk, Marker);
                        itk.MouseHover += OnMenuItemHover;
                        itk.MouseLeave += OnMenuItemLeave;
                    }
                }
            }
            catch
            {
            }
            bool changed = false;
            for (int i = 0; ; i++)
            {
                ToolStripItem it;
                try
                {
                    if (i >= items.Count)
                        break;
                    it = items[i];
                }
                catch
                {
                    // 菜单集合在遍历途中有可能被重建（ToolStrip 的集合不是线程/重入安全的），
                    // 越界只能立刻退出，绝不能把 ArgumentOutOfRangeException 抛到 UI 线程。
                    break;
                }
                if (it == null)
                    continue;
                try
                {
                    string t = Translate(it.Text);
                    if (t != null && t != it.Text)
                    {
                        // 三类分别处理（依据多轮实测）：
                        // 1) ToolStripStatusLabel / ToolStripLabel：纯显示文字，不参与派发 → 安全直译
                        // 2) 有子菜单的 ToolStripMenuItem：展开时只看索引 → 安全直译（用户实测可点）
                        // 3) 叶子菜单项：vMix 按文字找功能 → 翻译即失效 → 只翻白名单菜单，其余英文+悬停
                        ToolStripMenuItem mi = it as ToolStripMenuItem;
                        bool hasSub = mi != null && mi.DropDownItems != null && mi.DropDownItems.Count > 0;
                        if (it is ToolStripStatusLabel || it is ToolStripLabel)
                        {
                            it.Text = t;
                            changed = true;
                        }
                        else if (mi != null && hasSub)
                        {
                            if (!_origItemText.ContainsKey(it))
                                _origItemText[it] = it.Text;
                            it.Text = t;
                            changed = true;
                        }
                        else if (mi != null)
                        {
                            ToolStrip own = it.Owner;
                            bool allowLeaf = own != null && IsLeafTranslatableMenu(own.Name);
                            if (allowLeaf)
                            {
                                if (!_origItemText.ContainsKey(it))
                                    _origItemText[it] = it.Text;
                                it.Text = t;
                                changed = true;
                            }
                            else if (false)
                            { }
                        }
                        else if (false)
                        { }
                    }
                    else
                        LogMiss(it.Text, null);
                }
                catch
                {
                }
                ToolStripDropDownItem ddi = it as ToolStripDropDownItem;
                // 事件驱动：菜单项文字被 vMix 改写（快捷键提示、动态状态）时立刻回译
                try
                {
                    it.TextChanged -= OnItemTextChanged;
                    it.TextChanged += OnItemTextChanged;
                }
                catch
                {
                }
                if (ddi != null)
                {
                    try
                    {
                        SweepMenu(ddi.DropDownItems);
                    }
                    catch
                    {
                    }
                }
            }
            if (changed)
            {
                try
                {
                    for (int i = 0; i < items.Count; i++)
                    {
                        ToolStripItem any = items[i];
                        if (any != null && any.Owner != null)
                        {
                            any.Owner.Invalidate();
                            break;
                        }
                    }
                }
                catch
                {
                }
            }
        }

        private static void OnItemTextChanged(object sender, EventArgs e)
        {
            try
            {
                ToolStripItem it = sender as ToolStripItem;
                if (it == null)
                    return;
                // 点击前还原英文（RestoreMenuForClick）与暂停还原期间不要回译，
                // 否则刚改回英文就被这里立刻翻回中文，还原等于没做。
                if (_reverting || _textFixBusy)
                    return;
                // 2026-11-16 修复：这里必须复用 SweepMenu 的三分类判断。
                // 之前无条件回译，等于绕过"叶子菜单项保持英文"的保护：vMix 一动态改写菜单文字
                // （状态/快捷键提示刷新），被保护的叶子项就会被翻成中文，于是"按文字派发"的
                // 菜单项重新变成"点了没反应"。
                string zh = Translate(it.Text);
                if (zh == null || string.Equals(zh, it.Text, StringComparison.Ordinal))
                    return;

                ToolStripMenuItem mi = it as ToolStripMenuItem;
                bool hasSub = mi != null && mi.DropDownItems != null && mi.DropDownItems.Count > 0;
                bool isLabel = it is ToolStripStatusLabel || it is ToolStripLabel;
                ToolStrip own = it.Owner;
                bool allowLeaf = mi != null && own != null && IsLeafTranslatableMenu(own.Name);

                if (isLabel || (mi != null && hasSub) || allowLeaf)
                {
                    if (!_origItemText.ContainsKey(it))
                        _origItemText[it] = it.Text;
                    it.Text = zh;
                }
                else if (false)
                {
                    // 不能改文字的菜单项：用悬停提示补上中文
                    { }
                }
            }
            catch
            {
            }
        }

        private static void OnDropDownOpened(object sender, EventArgs e)
        {
            try
            {
                ToolStripDropDown dd = sender as ToolStripDropDown;
                if (dd == null)
                    return;
                SweepMenu(dd.Items);
                StartBurst();
            }
            catch
            {
            }
        }

        /// <summary>记下控件被翻译前的原文。只记「能翻译的」（英文）那一版：
        /// 已经是中文的说明早就改过，不能拿它当原文。</summary>
        private static void RecordOriginal(Control c)
        {
            if (c == null || _reverting)
                return;
            try
            {
                string ignored;
                if (_origCtlText.TryGetValue(c, out ignored))
                    return;
                string cur = c.Text;
                if (cur == null || cur.Length == 0)
                    return;
                if (string.Equals(Translate(cur), cur, StringComparison.Ordinal))
                    return;   // 翻不动 = 已经是中文/非英文，别记
                _origCtlText.Add(c, cur);
            }
            catch
            {
            }
        }

        private static void SetSafe(Control c, string text)
        {
            // 值相同就不赋值：避免每次轮询都触发 TextChanged，把 vMix 的事件处理刷爆
            if (text == null || text == c.Text)
                return;
            try
            {
                RecordOriginal(c);
                c.Text = text;
            }
            catch
            {
            }
        }

        /// <summary>把插件改过的文字还原成原文（菜单用现成的原文表，控件用 _origCtlText）。
        /// 只还原我们改过的，不动 vMix 自己的 zh.txt 层；表格列头与单元格不在此列（最小版）。</summary>
        private static void RevertAll()
        {
            int menus = 0;
            try
            {
                foreach (KeyValuePair<ToolStripItem, string> kv in new List<KeyValuePair<ToolStripItem, string>>(_origItemText))
                {
                    try
                    {
                        if (kv.Key != null && kv.Value != null && kv.Key.Text != kv.Value)
                        {
                            kv.Key.Text = kv.Value;
                            menus++;
                        }
                    }
                    catch
                    {
                    }
                }
            }
            catch
            {
            }

            int ctrls = 0;
            try
            {
                FormCollection forms = Application.OpenForms;
                if (forms != null)
                {
                    for (int i = 0; i < forms.Count; i++)
                    {
                        Form f = forms[i];
                        if (f == null || IsBlacklistedForm(f))
                            continue;
                        try { ctrls += RevertControl(f, 0); }
                        catch { }
                    }
                }
            }
            catch
            {
            }
            Trace("revert-all", "", "", "menus=" + menus + " ctrls=" + ctrls);
        }

        private static int RevertControl(Control c, int depth)
        {
            if (c == null || depth > 40)
                return 0;
            int n = 0;
            try
            {
                string orig;
                if (_origCtlText.TryGetValue(c, out orig) && !string.IsNullOrEmpty(orig) && c.Text != orig)
                {
                    _reverting = true;
                    _textFixBusy = true;   // 别让 TextChanged 钩子立刻又翻回中文
                    try { c.Text = orig; n++; }
                    catch { }
                    finally { _textFixBusy = false; _reverting = false; }
                }
            }
            catch
            {
            }
            try
            {
                for (int i = 0; i < c.Controls.Count; i++)
                    n += RevertControl(c.Controls[i], depth + 1);
            }
            catch
            {
            }
            return n;
        }

        // ---------- 日志目录与写入（2026-11-09：迁到 %LOCALAPPDATA%，卸载不再连现场一起删掉）----------
        private const long LogMaxBytes = 524288; // 单文件 512 KB，超出自动轮转一份 .1

        private static string LogDirectory()
        {
            try
            {
                string lad = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (!string.IsNullOrEmpty(lad))
                {
                    string dir = Path.Combine(Path.Combine(lad, "vMixZh"), "logs");
                    try { Directory.CreateDirectory(dir); }
                    catch { }
                    if (Directory.Exists(dir))
                        return dir;
                }
            }
            catch
            {
            }
            try
            {
                List<string> dirs = DictionaryDirectories();
                if (dirs != null && dirs.Count > 0)
                    return dirs[0];
            }
            catch
            {
            }
            return null;
        }

        // 追加一行并限长：超过上限就滚成 .1，避免长期运行把磁盘写满。
        internal static void AppendCapped(string file, string line)
        {
            if (string.IsNullOrEmpty(file))
                return;
            try
            {
                FileInfo fi = new FileInfo(file);
                if (fi.Exists && fi.Length > LogMaxBytes)
                {
                    string old = file + ".1";
                    try { if (File.Exists(old)) File.Delete(old); }
                    catch { }
                    try { File.Move(file, old); }
                    catch { }
                }
                File.AppendAllText(file, line, new UTF8Encoding(false));
            }
            catch
            {
            }
        }

        // ---------- 未命中记录：把界面上仍是英文的文字写进 missing-ui.log ----------
        private static readonly HashSet<string> _miss = new HashSet<string>(StringComparer.Ordinal);
        private static string _missFile;

        private static void LogMiss(string text, Control c)
        {
            if (text == null)
                return;
            string t = text.Trim();
            if (!LooksLikeUiEnglish(t))
                return;
            if (_miss.Count >= 5000)
                return;
            if (!_miss.Add(t))
                return;
            try
            {
                if (_missFile == null)
                {
                    string dir = LogDirectory();
                    if (string.IsNullOrEmpty(dir))
                        return;
                    _missFile = Path.Combine(dir, "missing-ui.log");
                }
                string form = "?";
                string type = "?";
                string name = "?";
                try
                {
                    Form f = c == null ? null : c.FindForm();
                    if (f != null)
                        form = f.Name;
                    if (c != null)
                    {
                        type = c.GetType().Name;
                        name = c.Name;
                    }
                }
                catch { }
                AppendCapped(_missFile, form + "\t" + type + "\t" + name + "\t" + t + Environment.NewLine);
            }
            catch
            {
            }
        }


        // ---------- 崩溃取证 ----------
        private static bool _crashHooked;

        private static void OnUnhandledException(object sender, UnhandledExceptionEventArgs e)
        {
            WriteCrash("AppDomain.UnhandledException", e.ExceptionObject as Exception);
        }

        private static void WriteCrash(string tag, Exception ex)
        {
            try
            {
                string dir = LogDirectory();
                if (string.IsNullOrEmpty(dir))
                    return;
                string file = Path.Combine(dir, "crash.log");
                string body = ex == null ? "(null)" : ex.ToString();
                string line = "==== " + tag + " @ " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + Environment.NewLine + body + Environment.NewLine;
                AppendCapped(file, line);
            }
            catch
            {
            }
        }

        // ---------- 计时探针：用来回答"到底是翻译晚了，还是画早了" ----------
        private static readonly Stopwatch _sw = Stopwatch.StartNew();
        private static readonly HashSet<string> _traceKeys = new HashSet<string>(StringComparer.Ordinal);

        private static void Trace(string tag, string form, string ctl, string extra)
        {
            try
            {
                if (!TraceEnabled())
                    return;
                string key = tag + "|" + form + "|" + ctl + "|" + extra;
                if (!_traceKeys.Add(key))
                    return;
                string dir = LogDirectory();
                if (string.IsNullOrEmpty(dir))
                    return;
                string file = Path.Combine(dir, "trace.log");
                string line = _sw.ElapsedMilliseconds.ToString() + "ms\t" + tag + "\t" + form + "\t" + ctl + "\t" + extra;
                AppendCapped(file, line + Environment.NewLine);
            }
            catch
            {
            }
        }

        // trace 默认关闭：需要排障时在 %APPDATA%\vMixZh\ 里放一个 trace.flag（内容随意），5 秒内自动生效。
        private static bool _traceFlagCache;
        private static DateTime _traceFlagStamp = DateTime.MinValue;

        private static bool TraceEnabled()
        {
            try
            {
                if ((DateTime.UtcNow - _traceFlagStamp).TotalSeconds < 5)
                    return _traceFlagCache;
                _traceFlagStamp = DateTime.UtcNow;
                string ad = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                bool on = !string.IsNullOrEmpty(ad) && File.Exists(Path.Combine(Path.Combine(ad, "vMixZh"), "trace.flag"));
                _traceFlagCache = on;
                return on;
            }
            catch
            {
                return false;
            }
        }


        // 判断是否"像界面英文"：含字母、长度合理、不是路径/URL/格式串/纯数字缩写
        private static bool LooksLikeUiEnglish(string t)
        {
            if (t == null)
                return false;
            if (t.Length < 2 || t.Length > 120)
                return false;
            if (t.IndexOf("://", StringComparison.Ordinal) >= 0)
                return false;
            if (t.IndexOf('\\') >= 0 || t.IndexOf('/') >= 0)
                return false;
            int letters = 0;
            int spaces = 0;
            for (int i = 0; i < t.Length; i++)
            {
                char ch = t[i];
                if ((ch >= 'a' && ch <= 'z') || (ch >= 'A' && ch <= 'Z'))
                    letters++;
                else if (ch == ' ')
                    spaces++;
                else if (ch == '#' || ch == '%' || ch == '{' || ch == '}' || ch == '\0')
                    return false;
            }
            if (letters < 2)
                return false;
            // 全是单字母缩写（如 EX / CPU）不算
            if (letters <= 4 && spaces == 0)
                return false;
            return true;
        }

        // 输入类控件：其 Text 是数据（用户输入、数值、路径），不是标签文字
        private static bool IsInputControl(Control c)
        {
            if (c is TextBoxBase)      // TextBox / RichTextBox / MaskedTextBox
                return true;
            if (c is UpDownBase)       // NumericUpDown / DomainUpDown
                return true;
            if (c is ComboBox)         // 可编辑下拉的 Text 与选中项联动（Items 由 SweepComboItems 负责）
                return true;
            // ListBox（含 vMix.UIVerticalMenu）的 Text 就是"当前选中项"，不是界面文字：
            // 翻译它既没意义，又会和 vMix 自己 ph.b 的中文互相对改，形成拉锯 → USER32 栈溢出。
            if (c is ListBox)
                return true;
            // TabPage（标签页）的 Text 可能是程序内部的"分类键"：
            // 实测「输入选择 → 动态字幕」用标签页文字与模板目录名比对来筛选模板，
            // 翻成中文后比对失败 → 模板列表变空（用户反馈"找不到任何内置字幕"）。
            if (c is TabPage)
                return true;
            return false;
        }
    }
}
