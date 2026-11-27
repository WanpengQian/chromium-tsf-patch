// Install / uninstall, the background watcher and the management window of ChromiumTsfPatch.
// The patching itself is in ChromiumTsfPatch.cs.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

// UI text in the Windows display language: Japanese, Chinese, otherwise English.
static class L
{
    public enum K
    {
        Title, Watcher, AutoStart, Processes, NotInstalled, Stopped, Running, Yes, No,
        Install, Uninstall, Start, Stop, LogFolder, About,
        ColApp, ColModule, ColState, Patched, NotPatched, Failed, None, ConfirmUninstall, FailedPrefix, AboutText
    }

    static readonly string[] EN = {
        "Chromium TSF patch", "Background watcher", "Starts at logon", "Chromium processes", "not installed", "stopped", "running", "yes", "no",
        "Install / update", "Uninstall", "Start", "Stop", "Log folder", "About",
        "Program", "Module", "State", "patched", "not patched", "failed: ",
        "none found yet (a program shows up about half a minute after it starts)",
        "Uninstall the Chromium TSF patch? Programs that are already patched stay patched until they restart.",
        "Failed: ",
        "What it fixes:\n" +
        "  After a Remote Desktop connection or session switch, Chrome, VS Code and other\n" +
        "  Chromium / Electron programs stop accepting keyboard and mouse input while a\n" +
        "  Chinese, Japanese or Korean IME is active.\n\n" +
        "Cause:\n" +
        "  TSFTextStore::RequestLock in Chromium rejects the input service's lock request\n" +
        "  when no text field has focus (issues.chromium.org/issues/328859185).\n\n" +
        "What it does:\n" +
        "  Changes that one check in the memory of running programs only. No file on disk\n" +
        "  is modified; a restarted program is patched again by the background watcher.\n" +
        "  Programs running as administrator are not touched."
    };

    static readonly string[] JA = {
        "Chromium TSF パッチ", "バックグラウンド監視", "サインイン時に開始", "Chromium のプロセス", "未インストール", "停止中", "実行中", "はい", "いいえ",
        "インストール / 更新", "アンインストール", "開始", "停止", "ログ フォルダー", "バージョン情報",
        "プログラム", "モジュール", "状態", "パッチ済み", "未パッチ", "失敗: ",
        "まだ見つかりません（起動から約 30 秒後に表示されます）",
        "Chromium TSF パッチをアンインストールしますか？ パッチ済みのプログラムは再起動するまでそのままです。",
        "失敗しました: ",
        "解決する問題:\n" +
        "  リモート デスクトップ接続やセッション切り替えの後、中国語・日本語・韓国語の IME が\n" +
        "  有効な状態で、Chrome、VS Code などの Chromium / Electron プログラムが\n" +
        "  キーボードとマウスの入力を受け付けなくなる。\n\n" +
        "原因:\n" +
        "  Chromium の TSFTextStore::RequestLock が、テキスト欄にフォーカスがないときに\n" +
        "  入力サービスのロック要求を拒否する（issues.chromium.org/issues/328859185）。\n\n" +
        "動作:\n" +
        "  実行中のプログラムのメモリ上でその判定だけを変更します。ディスク上のファイルは\n" +
        "  変更しません。再起動したプログラムはバックグラウンド監視が再度パッチします。\n" +
        "  管理者として実行中のプログラムには触れません。"
    };

    static readonly string[] ZH = {
        "Chromium TSF 补丁", "后台常驻", "登录后自动启动", "Chromium 进程", "未安装", "已停止", "运行中", "是", "否",
        "安装 / 更新", "卸载", "启动", "停止", "日志文件夹", "关于",
        "程序", "模块", "状态", "已修补", "未修补", "失败：",
        "还没有找到（程序启动约半分钟后才会出现）",
        "卸载 Chromium TSF 补丁？已经修补的程序在重启之前保持修补状态。",
        "失败：",
        "解决的问题：\n" +
        "  远程桌面连接或会话切换之后，在中文、日文、韩文输入法下，Chrome、VS Code 等\n" +
        "  Chromium / Electron 程序不再接受键盘和鼠标输入。\n\n" +
        "原因：\n" +
        "  Chromium 的 TSFTextStore::RequestLock 在没有输入框有焦点时，拒绝了系统输入服务的\n" +
        "  锁请求（issues.chromium.org/issues/328859185）。\n\n" +
        "做法：\n" +
        "  只修改正在运行的程序内存里的那一个判断，不改动磁盘上的任何文件；程序重启后\n" +
        "  由后台常驻再次修补。以管理员身份运行的程序不处理。"
    };

    static readonly string[] cur = Pick();

    static string[] Pick()
    {
        string lang = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
        return lang == "ja" ? JA : lang == "zh" ? ZH : EN;
    }

    public static string T(K k) { return cur[(int)k]; }
}

static class Setup
{
    public const string APP = "ChromiumTsfPatch";
    public const string VERSION = "1.0.0";
    const string RUN_KEY = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string UNINSTALL_KEY = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\" + APP;   // "Settings > Apps", per user
    const string WATCHER_MUTEX = @"Local\ChromiumTsfPatch.Watcher";
    const string STOP_EVENT = @"Local\ChromiumTsfPatch.Stop";
    const int WATCH_INTERVAL_MS = 5000;
    const int STOP_WAIT_MS = 8000;

    public static string InstallDir { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), APP); } }
    public static string InstalledExe { get { return Path.Combine(InstallDir, APP + ".exe"); } }
    public static string LogFile { get { return Path.Combine(InstallDir, "patch.log"); } }

    static bool RunningInstalled
    {
        get { return string.Equals(Path.GetFullPath(Application.ExecutablePath), Path.GetFullPath(InstalledExe), StringComparison.OrdinalIgnoreCase); }
    }

    public static void Log(string line)
    {
        try
        {
            Directory.CreateDirectory(InstallDir);
            File.AppendAllText(LogFile, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " " + line + Environment.NewLine);
        }
        catch (Exception) { }
    }

    public static bool IsInstalled()
    {
        using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RUN_KEY))
            return k != null && k.GetValue(APP) != null && File.Exists(InstalledExe);
    }

    public static bool IsWatcherRunning()
    {
        Mutex m;
        if (!Mutex.TryOpenExisting(WATCHER_MUTEX, out m)) return false;
        m.Dispose();
        return true;
    }

    public static void Start()
    {
        if (IsWatcherRunning()) return;
        Process.Start(File.Exists(InstalledExe) ? InstalledExe : Application.ExecutablePath, "/run");
    }

    public static void Stop()
    {
        EventWaitHandle stop;
        if (EventWaitHandle.TryOpenExisting(STOP_EVENT, out stop)) { stop.Set(); stop.Dispose(); }
        for (int waited = 0; waited < STOP_WAIT_MS && IsWatcherRunning(); waited += 200) Thread.Sleep(200);
        if (IsWatcherRunning()) throw new InvalidOperationException("the background watcher did not stop");
    }

    public static void Install()
    {
        Stop();
        Directory.CreateDirectory(InstallDir);
        if (!RunningInstalled) File.Copy(Application.ExecutablePath, InstalledExe, true);
        using (RegistryKey k = Registry.CurrentUser.CreateSubKey(RUN_KEY))
            k.SetValue(APP, "\"" + InstalledExe + "\" /run");
        using (RegistryKey k = Registry.CurrentUser.CreateSubKey(UNINSTALL_KEY))
        {
            k.SetValue("DisplayName", "Chromium TSF patch");
            k.SetValue("DisplayVersion", VERSION);
            k.SetValue("InstallLocation", InstallDir);
            k.SetValue("DisplayIcon", InstalledExe);
            k.SetValue("UninstallString", "\"" + InstalledExe + "\" /uninstall");
            k.SetValue("NoModify", 1, RegistryValueKind.DWord);
            k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        }
        Log("installed version " + VERSION);
        Start();
    }

    public static void Uninstall()
    {
        Stop();
        using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RUN_KEY, true))
            if (k != null) k.DeleteValue(APP, false);
        Registry.CurrentUser.DeleteSubKeyTree(UNINSTALL_KEY, false);
        if (!RunningInstalled)
        {
            try { Directory.Delete(InstallDir, true); } catch (Exception) { }
            return;
        }
        // Running from the install folder: it can only be removed after this process has exited.
        ProcessStartInfo cleanup = new ProcessStartInfo("cmd.exe", "/c ping -n 3 127.0.0.1 >nul & rd /s /q \"" + InstallDir + "\"");
        cleanup.CreateNoWindow = true;
        cleanup.UseShellExecute = false;
        Process.Start(cleanup);
    }

    // Background mode: patch new Chromium processes as they appear, until asked to stop.
    public static void RunWatcher()
    {
        bool created;
        using (Mutex mutex = new Mutex(true, WATCHER_MUTEX, out created))
        {
            if (!created) return;
            using (EventWaitHandle stop = new EventWaitHandle(false, EventResetMode.ManualReset, STOP_EVENT))
            {
                Log("watcher started (version " + VERSION + ", pid " + Process.GetCurrentProcess().Id + ")");
                HashSet<int> reported = new HashSet<int>();
                do
                {
                    try
                    {
                        foreach (Target t in Scanner.Scan(true))
                        {
                            if (t.State == PatchState.Patched)
                            {
                                Log(t.Name + " pid " + t.Pid + " (" + t.Module + "): patched");
                                reported.Add(t.Pid);
                            }
                            else if (t.State == PatchState.Error && reported.Add(t.Pid))
                                Log(t.Name + " pid " + t.Pid + " (" + t.Module + "): " + t.Message);
                        }
                    }
                    catch (Exception e) { Log("scan failed: " + e.Message); }
                } while (!stop.WaitOne(WATCH_INTERVAL_MS));
                Log("watcher stopped");
            }
        }
    }
}

// Management window, laid out like keelagent's: status lines, process list, log tail, one row of buttons.
class MainForm : Form
{
    const int REFRESH_MS = 1000;
    const int LOG_TAIL_BYTES = 6000;
    readonly Label watcherLine = new Label(), autoLine = new Label(), procLine = new Label();
    readonly ListView list = new ListView();
    readonly TextBox log = new TextBox();
    readonly Button installBtn = new Button(), uninstallBtn = new Button(), startBtn = new Button(), stopBtn = new Button(), folderBtn = new Button(), aboutBtn = new Button();
    readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
    long shownLogLength = -1;
    bool scanning;

    public MainForm()
    {
        Text = L.T(L.K.Title) + " " + Setup.VERSION;
        Font = SystemFonts.MessageBoxFont;
        ClientSize = new Size(700, 470);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;

        watcherLine.SetBounds(14, 12, 672, 20);
        autoLine.SetBounds(14, 34, 672, 20);
        procLine.SetBounds(14, 56, 672, 20);

        list.SetBounds(14, 80, 672, 150);
        list.View = View.Details;
        list.FullRowSelect = true;
        list.HeaderStyle = ColumnHeaderStyle.Nonclickable;
        list.Columns.Add(L.T(L.K.ColApp), 170);
        list.Columns.Add("PID", 70);
        list.Columns.Add(L.T(L.K.ColModule), 150);
        list.Columns.Add(L.T(L.K.ColState), 250);

        log.SetBounds(14, 238, 672, 176);
        log.Multiline = true;
        log.ReadOnly = true;
        log.ScrollBars = ScrollBars.Vertical;
        log.WordWrap = false;
        log.Font = new Font("Consolas", 9f);
        log.BackColor = SystemColors.Window;

        Button[] buttons = { installBtn, uninstallBtn, startBtn, stopBtn, folderBtn, aboutBtn };
        string[] captions = { L.T(L.K.Install), L.T(L.K.Uninstall), L.T(L.K.Start), L.T(L.K.Stop), L.T(L.K.LogFolder), L.T(L.K.About) };
        int[] widths = { 136, 124, 76, 76, 124, 106 };
        int x = 14;
        for (int i = 0; i < buttons.Length; i++)
        {
            buttons[i].Text = captions[i];
            buttons[i].SetBounds(x, 424, widths[i], 32);
            x += widths[i] + 6;
        }
        installBtn.Click += delegate { Run(Setup.Install); };
        uninstallBtn.Click += delegate
        {
            if (MessageBox.Show(this, L.T(L.K.ConfirmUninstall), Text, MessageBoxButtons.OKCancel, MessageBoxIcon.Question) == DialogResult.OK)
                Run(Setup.Uninstall);
        };
        startBtn.Click += delegate { Run(Setup.Start); };
        stopBtn.Click += delegate { Run(Setup.Stop); };
        folderBtn.Click += delegate
        {
            Directory.CreateDirectory(Setup.InstallDir);
            Process.Start("explorer.exe", "\"" + Setup.InstallDir + "\"");
        };
        aboutBtn.Click += delegate
        {
            MessageBox.Show(this, L.T(L.K.Title) + " " + Setup.VERSION + "\n\n" + L.T(L.K.AboutText), L.T(L.K.About), MessageBoxButtons.OK, MessageBoxIcon.Information);
        };

        Controls.AddRange(new Control[] { watcherLine, autoLine, procLine, list, log });
        Controls.AddRange(buttons);
        timer.Interval = REFRESH_MS;
        timer.Tick += delegate { RefreshView(); };
        timer.Start();
        Shown += delegate { RefreshView(); };
    }

    void Run(Action action)
    {
        try
        {
            Cursor = Cursors.WaitCursor;
            action();
            Thread.Sleep(300);
        }
        catch (Exception e)
        {
            MessageBox.Show(this, L.T(L.K.FailedPrefix) + e.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            Cursor = Cursors.Default;
            RefreshView();
        }
    }

    static string Describe(Target t)
    {
        if (t.State == PatchState.Patched || t.State == PatchState.AlreadyPatched) return L.T(L.K.Patched);
        if (t.State == PatchState.NotPatched) return L.T(L.K.NotPatched);
        return L.T(L.K.Failed) + t.Message;
    }

    void RefreshView()
    {
        bool installed = Setup.IsInstalled(), running = Setup.IsWatcherRunning();
        watcherLine.Text = L.T(L.K.Watcher) + ":  " + (running ? L.T(L.K.Running) : installed ? L.T(L.K.Stopped) : L.T(L.K.NotInstalled));
        autoLine.Text = L.T(L.K.AutoStart) + ":  " + (installed ? L.T(L.K.Yes) : L.T(L.K.No));
        uninstallBtn.Enabled = installed;
        startBtn.Enabled = !running;
        stopBtn.Enabled = running;

        // The first scan reads a few large program files; keep that off the UI thread.
        if (!scanning)
        {
            scanning = true;
            ThreadPool.QueueUserWorkItem(delegate
            {
                List<Target> found;
                try { found = Scanner.Scan(false); }
                catch (Exception) { found = new List<Target>(); }
                try { BeginInvoke((Action)delegate { scanning = false; ShowTargets(found); }); }
                catch (InvalidOperationException) { }   // window already closed
            });
        }
        ShowLog();
    }

    void ShowTargets(List<Target> targets)
    {
        procLine.Text = L.T(L.K.Processes) + ":  " + (targets.Count == 0 ? L.T(L.K.None) : targets.Count.ToString());

        // Rebuild the list only when it changed, so selection and scroll position survive the 1 s refresh.
        string signature = "";
        foreach (Target t in targets) signature += t.Pid + ":" + t.State + ":" + t.Message + "|";
        if ((string)list.Tag != signature)
        {
            list.Tag = signature;
            list.BeginUpdate();
            list.Items.Clear();
            foreach (Target t in targets)
            {
                ListViewItem item = new ListViewItem(new string[] { t.Name, t.Pid.ToString(), t.Module, Describe(t) });
                item.ForeColor = t.State == PatchState.NotPatched ? Color.DarkOrange : t.State == PatchState.Error ? Color.Firebrick : Color.ForestGreen;
                list.Items.Add(item);
            }
            list.EndUpdate();
        }
    }

    void ShowLog()
    {
        try
        {
            FileInfo fi = new FileInfo(Setup.LogFile);
            long length = fi.Exists ? fi.Length : 0;
            if (length == shownLogLength) return;
            shownLogLength = length;
            string text = "";
            if (fi.Exists)
            {
                using (FileStream fs = new FileStream(Setup.LogFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    fs.Seek(Math.Max(0, length - LOG_TAIL_BYTES), SeekOrigin.Begin);
                    using (StreamReader r = new StreamReader(fs)) text = r.ReadToEnd();
                }
            }
            log.Text = text;
            log.SelectionStart = log.TextLength;
            log.ScrollToCaret();
        }
        catch (Exception) { }
    }
}

static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        string mode = args.Length > 0 ? args[0].ToLowerInvariant().Replace("--", "/") : "";
        try
        {
            if (mode == "/run") { Setup.RunWatcher(); return 0; }
            if (mode == "/install") { Setup.Install(); return 0; }
            if (mode == "/uninstall") { Setup.Uninstall(); return 0; }
            if (mode == "/start") { Setup.Start(); return 0; }
            if (mode == "/stop") { Setup.Stop(); return 0; }
        }
        catch (Exception e)
        {
            Setup.Log(mode + " failed: " + e.Message);
            return 1;
        }
        Native.SetProcessDPIAware();
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new MainForm());
        return 0;
    }
}
