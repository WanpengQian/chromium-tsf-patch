// The window, the tray icon and the patch loop of ChromiumTsfPatch.
// Nothing is installed: the program patches while it runs, and closing the window keeps it in the tray.
// The patching itself is in ChromiumTsfPatch.cs.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

// UI text in the Windows display language: Japanese, Chinese, otherwise English.
static class L
{
    public enum K
    {
        Title, Status, StatusText, Processes, Open, Exit, About,
        ColApp, ColModule, ColState, Patched, NotPatched, Failed, None, TrayTip, AboutText
    }

    static readonly string[] EN = {
        "Chromium TSF patch", "Status", "patching while this program runs (closing the window keeps it in the notification area)",
        "Chromium processes", "Open", "Exit", "About",
        "Program", "Module", "State", "patched", "not patched", "failed: ",
        "none found yet (a program shows up about half a minute after it starts)",
        "Still running here. Right-click the icon to exit.",
        "What it fixes:\n" +
        "  After a Remote Desktop connection or session switch, Chrome, VS Code and other\n" +
        "  Chromium / Electron programs stop accepting keyboard and mouse input while a\n" +
        "  Chinese, Japanese or Korean IME is active.\n\n" +
        "Cause:\n" +
        "  TSFTextStore::RequestLock in Chromium rejects the input service's lock request\n" +
        "  when no text field has focus (issues.chromium.org/issues/328859185).\n\n" +
        "What it does:\n" +
        "  Changes that one check in the memory of running programs only. No file on disk\n" +
        "  is modified and nothing is installed. A program started later is patched as long\n" +
        "  as this program is running. Programs running as administrator are not touched."
    };

    static readonly string[] JA = {
        "Chromium TSF パッチ", "状態", "このプログラムの実行中はパッチを適用します（ウィンドウを閉じても通知領域に常駐します）",
        "Chromium のプロセス", "開く", "終了", "バージョン情報",
        "プログラム", "モジュール", "状態", "パッチ済み", "未パッチ", "失敗: ",
        "まだ見つかりません（起動から約 30 秒後に表示されます）",
        "ここで実行を続けています。終了するにはアイコンを右クリックしてください。",
        "解決する問題:\n" +
        "  リモート デスクトップ接続やセッション切り替えの後、中国語・日本語・韓国語の IME が\n" +
        "  有効な状態で、Chrome、VS Code などの Chromium / Electron プログラムが\n" +
        "  キーボードとマウスの入力を受け付けなくなる。\n\n" +
        "原因:\n" +
        "  Chromium の TSFTextStore::RequestLock が、テキスト欄にフォーカスがないときに\n" +
        "  入力サービスのロック要求を拒否する（issues.chromium.org/issues/328859185）。\n\n" +
        "動作:\n" +
        "  実行中のプログラムのメモリ上でその判定だけを変更します。ディスク上のファイルは\n" +
        "  変更せず、インストールもしません。後から起動したプログラムは、このプログラムが\n" +
        "  実行中であればパッチされます。管理者として実行中のプログラムには触れません。"
    };

    static readonly string[] ZH = {
        "Chromium TSF 补丁", "状态", "本程序运行期间持续修补（关闭窗口后留在通知区域常驻）",
        "Chromium 进程", "打开", "退出", "关于",
        "程序", "模块", "状态", "已修补", "未修补", "失败：",
        "还没有找到（程序启动约半分钟后才会出现）",
        "仍在这里运行。要退出请右键点击图标。",
        "解决的问题：\n" +
        "  远程桌面连接或会话切换之后，在中文、日文、韩文输入法下，Chrome、VS Code 等\n" +
        "  Chromium / Electron 程序不再接受键盘和鼠标输入。\n\n" +
        "原因：\n" +
        "  Chromium 的 TSFTextStore::RequestLock 在没有输入框有焦点时，拒绝了系统输入服务的\n" +
        "  锁请求（issues.chromium.org/issues/328859185）。\n\n" +
        "做法：\n" +
        "  只修改正在运行的程序内存里的那一个判断，不改动磁盘上的任何文件，也不安装任何东西。\n" +
        "  之后启动的程序，只要本程序还在运行就会被修补。以管理员身份运行的程序不处理。"
    };

    static readonly string[] cur = Pick();

    static string[] Pick()
    {
        string lang = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
        return lang == "ja" ? JA : lang == "zh" ? ZH : EN;
    }

    public static string T(K k) { return cur[(int)k]; }
}

// The patch loop (one background thread) and what it found, for the window to show.
static class Watcher
{
    public const string APP = "ChromiumTsfPatch";
    public const string VERSION = "1.1.0";
    const int WATCH_INTERVAL_MS = 5000;
    const int LOG_MAX_CHARS = 20000;

    static readonly object gate = new object();
    static readonly StringBuilder log = new StringBuilder();
    static List<Target> targets = new List<Target>();
    static int logVersion;

    public static void Log(string line)
    {
        lock (gate)
        {
            log.Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")).Append(' ').Append(line).Append(Environment.NewLine);
            if (log.Length > LOG_MAX_CHARS) log.Remove(0, log.Length - LOG_MAX_CHARS);
            logVersion++;
        }
    }

    public static string LogText(out int version) { lock (gate) { version = logVersion; return log.ToString(); } }
    public static int LogVersion { get { lock (gate) return logVersion; } }
    public static List<Target> Targets { get { lock (gate) return targets; } }

    public static void StartThread()
    {
        Thread t = new Thread(Loop);
        t.IsBackground = true;
        t.Start();
    }

    static void Loop()
    {
        Log("started (version " + VERSION + ", pid " + Process.GetCurrentProcess().Id + ")");
        HashSet<int> reported = new HashSet<int>();
        while (true)
        {
            try
            {
                List<Target> found = Scanner.Scan(true);
                foreach (Target t in found)
                {
                    if (t.State == PatchState.Patched)
                    {
                        Log(t.Name + " pid " + t.Pid + " (" + t.Module + "): patched");
                        reported.Add(t.Pid);
                    }
                    else if (t.State == PatchState.Error && reported.Add(t.Pid))
                        Log(t.Name + " pid " + t.Pid + " (" + t.Module + "): " + t.Message);
                }
                lock (gate) targets = found;
            }
            catch (Exception e) { Log("scan failed: " + e.Message); }
            Thread.Sleep(WATCH_INTERVAL_MS);
        }
    }
}

// Version 1.0.0 installed a copy with a logon entry. This version does not install; remove what 1.0.0 left.
static class OldInstall
{
    const string RUN_KEY = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string UNINSTALL_KEY = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\" + Watcher.APP;
    const string OLD_STOP_EVENT = @"Local\ChromiumTsfPatch.Stop";

    public static void Remove()
    {
        try
        {
            EventWaitHandle stop;
            if (EventWaitHandle.TryOpenExisting(OLD_STOP_EVENT, out stop)) { stop.Set(); stop.Dispose(); Thread.Sleep(1000); }

            bool found = false;
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RUN_KEY, true))
                if (k != null && k.GetValue(Watcher.APP) != null) { k.DeleteValue(Watcher.APP, false); found = true; }
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(UNINSTALL_KEY))
                if (k != null) found = true;
            Registry.CurrentUser.DeleteSubKeyTree(UNINSTALL_KEY, false);

            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Watcher.APP);
            string self = Path.GetFullPath(Application.ExecutablePath);
            bool runningFromThere = self.StartsWith(Path.GetFullPath(dir) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
            if (Directory.Exists(dir) && !runningFromThere && File.Exists(Path.Combine(dir, Watcher.APP + ".exe")))
            {
                Directory.Delete(dir, true);
                found = true;
            }
            if (found) Watcher.Log("removed the installation left by version 1.0.0 (logon entry and installed copy)");
        }
        catch (Exception e) { Watcher.Log("could not remove the 1.0.0 installation: " + e.Message); }
    }
}

// Status line, process list, log, and a tray icon that keeps the program running when the window is closed.
class MainForm : Form
{
    const int REFRESH_MS = 1000;
    readonly Label statusLine = new Label(), procLine = new Label();
    readonly ListView list = new ListView();
    readonly TextBox log = new TextBox();
    readonly Button exitBtn = new Button(), aboutBtn = new Button();
    readonly NotifyIcon tray = new NotifyIcon();
    readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
    readonly bool startHidden;
    int shownLogVersion = -1;
    bool exiting, tipShown;

    public MainForm(bool startHidden)
    {
        this.startHidden = startHidden;
        Text = L.T(L.K.Title) + " " + Watcher.VERSION;
        Font = SystemFonts.MessageBoxFont;
        ClientSize = new Size(700, 448);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        Icon = SystemIcons.Shield;

        statusLine.SetBounds(14, 12, 672, 20);
        statusLine.Text = L.T(L.K.Status) + ":  " + L.T(L.K.StatusText);
        procLine.SetBounds(14, 34, 672, 20);

        list.SetBounds(14, 58, 672, 150);
        list.View = View.Details;
        list.FullRowSelect = true;
        list.HeaderStyle = ColumnHeaderStyle.Nonclickable;
        list.Columns.Add(L.T(L.K.ColApp), 170);
        list.Columns.Add("PID", 70);
        list.Columns.Add(L.T(L.K.ColModule), 150);
        list.Columns.Add(L.T(L.K.ColState), 250);

        log.SetBounds(14, 216, 672, 176);
        log.Multiline = true;
        log.ReadOnly = true;
        log.ScrollBars = ScrollBars.Vertical;
        log.WordWrap = false;
        log.Font = new Font("Consolas", 9f);
        log.BackColor = SystemColors.Window;

        aboutBtn.Text = L.T(L.K.About);
        aboutBtn.SetBounds(14, 402, 120, 32);
        exitBtn.Text = L.T(L.K.Exit);
        exitBtn.SetBounds(566, 402, 120, 32);
        aboutBtn.Click += delegate
        {
            MessageBox.Show(this, L.T(L.K.Title) + " " + Watcher.VERSION + "\n\n" + L.T(L.K.AboutText), L.T(L.K.About), MessageBoxButtons.OK, MessageBoxIcon.Information);
        };
        exitBtn.Click += delegate { ExitApp(); };

        ContextMenuStrip menu = new ContextMenuStrip();
        menu.Items.Add(L.T(L.K.Open), null, delegate { ShowWindow(); });
        menu.Items.Add(L.T(L.K.Exit), null, delegate { ExitApp(); });
        tray.Icon = SystemIcons.Shield;
        tray.Text = L.T(L.K.Title);
        tray.ContextMenuStrip = menu;
        tray.MouseClick += delegate(object s, MouseEventArgs e) { if (e.Button == MouseButtons.Left) ShowWindow(); };
        tray.Visible = true;

        Controls.AddRange(new Control[] { statusLine, procLine, list, log, aboutBtn, exitBtn });
        timer.Interval = REFRESH_MS;
        timer.Tick += delegate { RefreshView(); };
        timer.Start();
        Shown += delegate { RefreshView(); };
    }

    // Started with /hidden: stay in the tray without ever flashing the window.
    protected override void SetVisibleCore(bool value)
    {
        if (startHidden && !IsHandleCreated) { CreateHandle(); value = false; }
        base.SetVisibleCore(value);
    }

    public void ShowWindow()
    {
        Show();
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
    }

    void ExitApp()
    {
        exiting = true;
        tray.Visible = false;
        Close();
    }

    // Closing the window only hides it; the program goes on patching from the tray.
    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!exiting && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            Hide();
            if (!tipShown)
            {
                tipShown = true;
                tray.ShowBalloonTip(4000, L.T(L.K.Title), L.T(L.K.TrayTip), ToolTipIcon.Info);
            }
            return;
        }
        tray.Visible = false;
        base.OnFormClosing(e);
    }

    static string Describe(Target t)
    {
        if (t.State == PatchState.Patched || t.State == PatchState.AlreadyPatched) return L.T(L.K.Patched);
        if (t.State == PatchState.NotPatched) return L.T(L.K.NotPatched);
        return L.T(L.K.Failed) + t.Message;
    }

    void RefreshView()
    {
        if (!Visible) return;
        List<Target> targets = Watcher.Targets;
        procLine.Text = L.T(L.K.Processes) + ":  " + (targets.Count == 0 ? L.T(L.K.None) : targets.Count.ToString());

        // Rebuild the list only when it changed, so selection and scroll position survive the 1 s refresh.
        string signature = "";
        foreach (Target t in targets) signature += t.Pid + ":" + Describe(t) + "|";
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

        if (Watcher.LogVersion != shownLogVersion)
        {
            log.Text = Watcher.LogText(out shownLogVersion);
            log.SelectionStart = log.TextLength;
            log.ScrollToCaret();
        }
    }
}

static class Program
{
    const string INSTANCE_MUTEX = @"Local\ChromiumTsfPatch.Watcher";   // same name as the 1.0.0 watcher, so the two never run together
    const string SHOW_EVENT = @"Local\ChromiumTsfPatch.Show";
    const int OLD_WATCHER_WAIT_MS = 8000;

    [STAThread]
    static int Main(string[] args)
    {
        string mode = args.Length > 0 ? args[0].ToLowerInvariant().Replace("--", "/") : "";
        bool hidden = mode == "/hidden";

        OldInstall.Remove();

        using (EventWaitHandle show = new EventWaitHandle(false, EventResetMode.AutoReset, SHOW_EVENT))
        {
            Mutex mutex = null;
            bool created = false;
            for (int waited = 0; waited <= OLD_WATCHER_WAIT_MS; waited += 250)
            {
                mutex = new Mutex(true, INSTANCE_MUTEX, out created);
                if (created) break;
                mutex.Dispose();
                if (waited == 0 && !hidden) show.Set();   // already running: bring its window up
                if (waited >= 1000) return 0;             // a 1.1 instance keeps the mutex; a stopping 1.0.0 watcher lets go within a second
                Thread.Sleep(250);
            }
            if (!created) return 0;
            show.Reset();

            Native.SetProcessDPIAware();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            MainForm form = new MainForm(hidden);
            IntPtr handle = form.Handle;   // create the handle now so BeginInvoke works while hidden

            Thread waiter = new Thread(delegate()
            {
                while (true)
                {
                    show.WaitOne();
                    try { form.BeginInvoke((Action)form.ShowWindow); } catch (InvalidOperationException) { return; }
                }
            });
            waiter.IsBackground = true;
            waiter.Start();

            Watcher.StartThread();
            Application.Run(form);
            GC.KeepAlive(mutex);
            GC.KeepAlive(handle);
            return 0;
        }
    }
}
