// WidgetPaketi.cs - "Widget Paketi": single tray controller (system tray / hidden icons) for the six Widget Paketi widgets.
// Takes over the watchdog role of WidgetStarter.ps1. C# 5 / .NET Framework 4.x (csc).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

static class Nat
{
    public delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc cb, IntPtr l);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, int msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindow(string cls, string title);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int RegisterWindowMessage(string s);
    [DllImport("user32.dll")] public static extern bool DestroyIcon(IntPtr h);
    [DllImport("user32.dll")] public static extern IntPtr GetWindow(IntPtr h, uint cmd);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool IsHungAppWindow(IntPtr h);
    public const int SW_HIDE = 0, SW_SHOWNOACTIVATE = 4, WM_CLOSE = 0x0010;
}

class WDef
{
    public string Id, Name, Title;
    public bool IsTool;   // EkranCeviri: no desktop window, Kapat = süreç sonlanır
    public WDef(string id, string name, string title, bool tool) { Id = id; Name = name; Title = title; IsTool = tool; }
    public string Dir { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Id); } }
    public string Exe { get { return Path.Combine(Dir, Id + ".exe"); } }
}

static class Log
{
    static readonly object lk = new object();
    public static string Path_ { get { return Path.Combine(PaketState.Dir, "WidgetPaketi.log"); } }
    public static void W(string m)
    {
        lock (lk)
        {
            try
            {
                Directory.CreateDirectory(PaketState.Dir);
                FileInfo fi = new FileInfo(Path_);
                if (fi.Exists && fi.Length > 300 * 1024) { string o = Path_ + ".1"; if (File.Exists(o)) File.Delete(o); File.Move(Path_, o); }
                File.AppendAllText(Path_, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " " + m + "\r\n", new UTF8Encoding(false));
            }
            catch { }
        }
    }
}

class Controller : ApplicationContext
{
    public static readonly WDef[] Defs = {
        new WDef("HizliBaslatici", "Hızlı Başlatıcı", "Hızlı Başlatıcı", false),
        new WDef("WindyWidget", "Windy", "Windy Widget", false),
        new WDef("GuvenlikWidget", "Güvenlik ve Depolama", "Guvenlik Widget", false),
        new WDef("SistemWidget", "Sistem", "Sistem Widget", false),
        new WDef("AgWidget", "Ağ", "Ag Widget", false),
        new WDef("EkranCeviri", "Ekran Çevirisi", "", true),
    };

    NotifyIcon ni; ContextMenuStrip menu; System.Windows.Forms.Timer timer;
    PaketState st;
    EventWaitHandle showSignal;
    DateTime started = DateTime.Now;
    int lastHourKey = -1;          // yyyyMMddHH of last hourly tick
    public int TestTickSeconds = 0; // test hook: shortened "hourly" interval
    DateTime lastTestTick = DateTime.Now;
    Dictionary<string, DateTime> startedAt = new Dictionary<string, DateTime>();
    Dictionary<string, List<DateTime>> restarts = new Dictionary<string, List<DateTime>>();
    Dictionary<string, IntPtr> hiddenWnd = new Dictionary<string, IntPtr>();
    bool exiting = false;

    public Controller(string[] args)
    {
        st = PaketState.Load();
        foreach (string a in args)
        {
            if (a.StartsWith("--test-tick=")) { int s; if (int.TryParse(a.Substring(12), out s) && s >= 5) TestTickSeconds = s; }
        }
        BuildTray();
        // single state at startup: schedule first (startup semantics), then reconcile processes
        st = PaketState.Load();
        st.ApplySchedule(DateTime.Now, true, Log.W);
        st.Save();
        ReconcileStartup();
        lastHourKey = HourKey(DateTime.Now);
        timer = new System.Windows.Forms.Timer(); timer.Interval = 2000; timer.Tick += delegate { OnTick(); }; timer.Start();
        StartSignalListener();
        Log.W("controller started pid=" + Process.GetCurrentProcess().Id + (TestTickSeconds > 0 ? " TEST tick=" + TestTickSeconds + "s" : ""));
    }

    static int HourKey(DateTime t) { return t.Year * 1000000 + t.Month * 10000 + t.Day * 100 + t.Hour; }

    // ---------------- tray ----------------
    static Icon MakeIcon()
    {
        try { return new Icon(typeof(Controller).Assembly.GetManifestResourceStream("paket.ico"), SystemInformation.SmallIconSize); } catch { }
        using (Bitmap b = new Bitmap(32, 32))
        {
            using (Graphics g = Graphics.FromImage(b))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (GraphicsPath p = Rounded(new RectangleF(1, 1, 30, 30), 7))
                using (LinearGradientBrush br = new LinearGradientBrush(new Rectangle(0, 0, 32, 32), Color.FromArgb(95, 227, 208), Color.FromArgb(20, 92, 150), 90f)) g.FillPath(br, p);
                using (Pen pen = new Pen(Color.White, 2.4f)) { g.DrawCurve(pen, new PointF[] { new PointF(5, 17), new PointF(11, 14), new PointF(17, 18), new PointF(23, 15), new PointF(28, 17) }); g.DrawCurve(pen, new PointF[] { new PointF(5, 24), new PointF(11, 21), new PointF(17, 25), new PointF(23, 22), new PointF(28, 24) }); }
            }
            IntPtr h = b.GetHicon(); Icon ic = (Icon)Icon.FromHandle(h).Clone(); Nat.DestroyIcon(h); return ic;
        }
    }
    static GraphicsPath Rounded(RectangleF r, float rad)
    {
        GraphicsPath p = new GraphicsPath(); float d = rad * 2;
        p.AddArc(r.X, r.Y, d, d, 180, 90); p.AddArc(r.Right - d, r.Y, d, d, 270, 90); p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.X, r.Bottom - d, d, d, 90, 90); p.CloseFigure(); return p;
    }

    void BuildTray()
    {
        menu = new ContextMenuStrip(); menu.Font = new Font("Segoe UI", 9f);
        menu.Opening += delegate { st = PaketState.Load(); RebuildMenu(); };
        ni = new NotifyIcon(); ni.Icon = MakeIcon(); ni.Text = "Lumetra Akıllı Widget'lar"; ni.ContextMenuStrip = menu; ni.Visible = true;
        ni.MouseUp += delegate (object s, MouseEventArgs e) { if (e.Button == MouseButtons.Left) { st = PaketState.Load(); RebuildMenu(); ShowMenuAtCursor(); } };
    }

    // left click: show the same menu (NotifyIcon only opens ContextMenuStrip on right click by default)
    void ShowMenuAtCursor()
    {
        try
        {
            System.Reflection.MethodInfo mi = typeof(NotifyIcon).GetMethod("ShowContextMenu", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            if (mi != null) mi.Invoke(ni, null); else menu.Show(Cursor.Position);
        }
        catch { menu.Show(Cursor.Position); }
    }

    static Bitmap Dot(Color c, bool filled)
    {
        Bitmap b = new Bitmap(16, 16);
        using (Graphics g = Graphics.FromImage(b))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            if (filled) using (Brush br = new SolidBrush(c)) g.FillEllipse(br, 4, 4, 8, 8);
            else using (Pen p = new Pen(c, 1.6f)) g.DrawEllipse(p, 4, 4, 8, 8);
        }
        return b;
    }
    static readonly Bitmap DotOpen = Dot(Color.FromArgb(20, 160, 140), true);
    static readonly Bitmap DotClosed = Dot(Color.FromArgb(150, 160, 170), false);
    static readonly Bitmap DotExited = Dot(Color.FromArgb(220, 110, 90), false);

    void RebuildMenu()
    {
        menu.Items.Clear();
        ToolStripMenuItem head = new ToolStripMenuItem("Lumetra Akıllı Widget'lar"); head.Enabled = false; head.Font = new Font(menu.Font, FontStyle.Bold);
        menu.Items.Add(head);
        foreach (WDef d in Defs)
        {
            WDef dd = d; WState w = st.widgets[d.Id];
            bool running = IsRunning(d.Id);
            bool visible = d.IsTool ? running : IsVisible(d);
            string status;
            if (w.mode == "exited") status = "çıkış yapıldı";
            else if (w.mode == "closed") status = running ? (visible ? "kapalı" : "gizli") : "kapalı";
            else status = running ? (visible ? "açık" : "gizli") : "çalışmıyor";
            if (!File.Exists(d.Exe)) status = "kurulu değil";
            ToolStripMenuItem sub = new ToolStripMenuItem(d.Name + "   ·  " + status);
            sub.Image = w.mode == "open" && running && visible ? DotOpen : (w.mode == "exited" ? DotExited : DotClosed);
            ToolStripMenuItem ac = new ToolStripMenuItem("Aç"); ac.Click += delegate { UserOpen(dd); };
            ToolStripMenuItem kp = new ToolStripMenuItem("Kapat"); kp.Click += delegate { UserClose(dd); };
            ToolStripMenuItem rs = new ToolStripMenuItem("Yeniden başlat"); rs.Click += delegate { UserRestart(dd); };
            ToolStripMenuItem ck = new ToolStripMenuItem("Çıkış"); ck.Click += delegate { UserExit(dd); };
            ac.Enabled = File.Exists(d.Exe);
            sub.DropDownItems.AddRange(new ToolStripItem[] { ac, kp, rs, ck });
            if (w.sched)
            {
                ToolStripMenuItem sc = new ToolStripMenuItem("Zamanlama: " + w.from.ToString("00") + ":00 – " + w.to.ToString("00") + ":00"); sc.Enabled = false;
                sub.DropDownItems.Add(new ToolStripSeparator()); sub.DropDownItems.Add(sc);
            }
            if (d.IsTool)
            {
                sub.DropDownItems.Add(new ToolStripSeparator());
                ToolStripMenuItem t1 = new ToolStripMenuItem("Alan seç ve çevir"); t1.Click += delegate { EnsureToolRunning(dd); EkranCmd(1); };
                ToolStripMenuItem t2 = new ToolStripMenuItem("Alan seç, sadece kopyala"); t2.Click += delegate { EnsureToolRunning(dd); EkranCmd(2); };
                ToolStripMenuItem t3 = new ToolStripMenuItem("Ekran Çevirisi menüsü (geçmiş, diller, kısayol)…"); t3.Click += delegate { EnsureToolRunning(dd); EkranCmd(3); };
                sub.DropDownItems.AddRange(new ToolStripItem[] { t1, t2, t3 });
            }
            menu.Items.Add(sub);
        }
        menu.Items.Add(new ToolStripSeparator());
        ToolStripMenuItem allr = new ToolStripMenuItem("Tümünü yeniden başlat"); allr.Font = new Font(menu.Font, FontStyle.Bold); allr.Click += delegate { RestartAll(); };
        ToolStripMenuItem all1 = new ToolStripMenuItem("Tümünü aç"); all1.Click += delegate { foreach (WDef d in Defs) UserOpen(d, true); Log.W("Tümünü aç"); };
        ToolStripMenuItem all0 = new ToolStripMenuItem("Tümünü kapat"); all0.Click += delegate { foreach (WDef d in Defs) UserClose(d, true); Log.W("Tümünü kapat"); };
        ToolStripMenuItem zs = new ToolStripMenuItem("Zamanlama…"); zs.Click += delegate { OpenSchedule(); };
        ToolStripMenuItem gv = new ToolStripMenuItem("Görünüm ayarları…"); gv.Click += delegate { AppearanceForm.ShowSingle(); };
        ToolStripMenuItem su = new ToolStripMenuItem("Windows açılışında başlat"); su.Checked = IsStartupOn(); su.Click += delegate { SetStartup(!IsStartupOn()); };
        ToolStripMenuItem quit = new ToolStripMenuItem("Widget Paketi'nden çık"); quit.Click += delegate { ExitAll(); };
        menu.Items.AddRange(new ToolStripItem[] { allr, all1, all0, zs, gv, su, new ToolStripSeparator(), quit });
    }

    // ---------------- process / window helpers ----------------
    public static bool IsRunning(string id) { try { return Process.GetProcessesByName(id).Length > 0; } catch { return false; } }

    static List<IntPtr> WindowsOf(string id, bool onlyTitled)
    {
        List<IntPtr> res = new List<IntPtr>();
        HashSet<uint> pids = new HashSet<uint>();
        try { foreach (Process p in Process.GetProcessesByName(id)) pids.Add((uint)p.Id); } catch { }
        if (pids.Count == 0) return res;
        Nat.EnumWindows(delegate (IntPtr h, IntPtr l)
        {
            uint pid; Nat.GetWindowThreadProcessId(h, out pid);
            if (!pids.Contains(pid)) return true;
            StringBuilder c = new StringBuilder(128); Nat.GetClassName(h, c, 128);
            if (!c.ToString().StartsWith("WindowsForms10.Window")) return true;
            StringBuilder t = new StringBuilder(256); Nat.GetWindowText(h, t, 256);
            if (onlyTitled && t.Length == 0) return true;
            res.Add(h); return true;
        }, IntPtr.Zero);
        return res;
    }

    IntPtr MainWindow(WDef d)
    {
        IntPtr hid; if (hiddenWnd.TryGetValue(d.Id, out hid) && hid != IntPtr.Zero) { try { if (WindowsOf(d.Id, false).Contains(hid)) return hid; } catch { } }
        List<IntPtr> ws = WindowsOf(d.Id, true);
        foreach (IntPtr h in ws) { StringBuilder t = new StringBuilder(256); Nat.GetWindowText(h, t, 256); if (t.ToString() == d.Title) return h; }
        foreach (IntPtr h in ws) if (Nat.IsWindowVisible(h)) return h;
        return ws.Count > 0 ? ws[0] : IntPtr.Zero;
    }

    bool IsVisible(WDef d) { IntPtr h = MainWindow(d); return h != IntPtr.Zero && Nat.IsWindowVisible(h); }

    void HideWidget(WDef d)
    {
        IntPtr h = MainWindow(d);
        if (h != IntPtr.Zero) { Nat.ShowWindow(h, Nat.SW_HIDE); hiddenWnd[d.Id] = h; Log.W("gizlendi " + d.Id); }
    }
    void ShowWidget(WDef d)
    {
        IntPtr h = MainWindow(d);
        if (h != IntPtr.Zero && !Nat.IsWindowVisible(h)) { Nat.ShowWindow(h, Nat.SW_SHOWNOACTIVATE); Log.W("gösterildi " + d.Id); }
        hiddenWnd.Remove(d.Id);
    }

    void StartWidget(WDef d, string why)
    {
        if (!File.Exists(d.Exe)) { Log.W("başlatılamadı, exe yok: " + d.Exe); return; }
        if (File.Exists(Path.Combine(d.Dir, "disabled"))) { Log.W("disabled dosyası var, başlatılmadı: " + d.Id); return; }
        if (IsRunning(d.Id)) return;
        try
        {
            ProcessStartInfo psi = new ProcessStartInfo(d.Exe); psi.WorkingDirectory = d.Dir; psi.UseShellExecute = false;
            if (d.IsTool) psi.Arguments = "--no-tray";
            Process.Start(psi);
            startedAt[d.Id] = DateTime.Now;
            Log.W("başlatıldı " + d.Id + " (" + why + ")");
        }
        catch (Exception ex) { Log.W("başlatma hatası " + d.Id + ": " + ex.Message); }
    }

    // graceful close only: WM_CLOSE to its windows / EkranCeviri command. Never force-kills.
    bool CloseProcessGraceful(WDef d, int waitMs)
    {
        if (!IsRunning(d.Id)) return true;
        if (d.IsTool) EkranCmd(4);
        List<IntPtr> ws = WindowsOf(d.Id, false);
        foreach (IntPtr h in ws) Nat.PostMessage(h, Nat.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
        DateTime t0 = DateTime.Now;
        while ((DateTime.Now - t0).TotalMilliseconds < waitMs) { if (!IsRunning(d.Id)) { hiddenWnd.Remove(d.Id); Log.W("kapatıldı (nazik) " + d.Id); return true; } Thread.Sleep(150); Application.DoEvents(); }
        Log.W("nazik kapatma zaman aşımı, süreç çalışıyor bırakıldı: " + d.Id);
        return !IsRunning(d.Id);
    }

    public static void EkranCmd(int c)
    {
        try
        {
            IntPtr h = Nat.FindWindow(null, "EkranCeviri.HotWin");
            int msg = Nat.RegisterWindowMessage("WidgetPaketi.EkranCeviri.Cmd");
            if (h != IntPtr.Zero && msg != 0) Nat.PostMessage(h, msg, (IntPtr)c, IntPtr.Zero);
            else Log.W("EkranCeviri komut penceresi bulunamadı (eski sürüm?) cmd=" + c);
        }
        catch (Exception ex) { Log.W("EkranCmd: " + ex.Message); }
    }

    void EnsureToolRunning(WDef d)
    {
        if (!IsRunning(d.Id))
        {
            st.widgets[d.Id].mode = "open"; st.Save();
            StartWidget(d, "menü komutu");
            DateTime t0 = DateTime.Now; while ((DateTime.Now - t0).TotalSeconds < 6 && Nat.FindWindow(null, "EkranCeviri.HotWin") == IntPtr.Zero) { Thread.Sleep(150); Application.DoEvents(); }
            Thread.Sleep(300);
        }
    }

    // ---------------- user actions ----------------
    void UserOpen(WDef d) { UserOpen(d, false); }
    void UserOpen(WDef d, bool bulk)
    {
        st = PaketState.Load();
        st.widgets[d.Id].mode = "open"; st.widgets[d.Id].changed = DateTime.Now.ToString("s"); st.Save();
        if (!IsRunning(d.Id)) StartWidget(d, "Aç");
        else if (!d.IsTool) ShowWidget(d);
        Log.W("Aç " + d.Id + (bulk ? " (tümü)" : ""));
    }

    void UserClose(WDef d) { UserClose(d, false); }
    void UserClose(WDef d, bool bulk)
    {
        st = PaketState.Load();
        st.widgets[d.Id].mode = "closed"; st.widgets[d.Id].changed = DateTime.Now.ToString("s"); st.Save();
        if (d.IsTool) CloseProcessGraceful(d, 6000);
        else if (IsRunning(d.Id)) HideWidget(d);
        Log.W("Kapat " + d.Id + (bulk ? " (tümü)" : ""));
    }

    void UserExit(WDef d)
    {
        st = PaketState.Load();
        st.widgets[d.Id].mode = "exited"; st.widgets[d.Id].changed = DateTime.Now.ToString("s"); st.Save();
        CloseProcessGraceful(d, 8000);
        Log.W("Çıkış " + d.Id);
    }

    void ExitAll()
    {
        exiting = true;
        Log.W("Widget Paketi'nden çık");
        foreach (WDef d in Defs) CloseProcessGraceful(d, 6000);
        ni.Visible = false; ni.Dispose();
        ExitThread();
    }

    void OpenSchedule()
    {
        using (ScheduleForm f = new ScheduleForm(PaketState.Load()))
        {
            if (f.ShowDialog() == DialogResult.OK)
            {
                st = PaketState.Load();
                foreach (WDef d in Defs) { st.widgets[d.Id].sched = f.Result.widgets[d.Id].sched; st.widgets[d.Id].from = f.Result.widgets[d.Id].from; st.widgets[d.Id].to = f.Result.widgets[d.Id].to; }
                st.schedInside.Clear();
                st.ApplySchedule(DateTime.Now, true, Log.W);
                st.Save();
                Log.W("zamanlama kaydedildi");
                ApplyModes("zamanlama kaydı");
            }
        }
    }

    // ---------------- startup (HKCU Run) ----------------
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public static bool IsStartupOn()
    {
        try { using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey)) { if (k == null) return false; string v = k.GetValue("WidgetPaketi") as string; return !string.IsNullOrEmpty(v); } } catch { return false; }
    }
    public static void SetStartup(bool on)
    {
        try
        {
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (on) k.SetValue("WidgetPaketi", "\"" + Application.ExecutablePath + "\"", RegistryValueKind.String);
                else k.DeleteValue("WidgetPaketi", false);
            }
            Log.W("Windows açılışında başlat = " + on);
        }
        catch (Exception ex) { Log.W("startup: " + ex.Message); }
    }

    // ---------------- reconcile / watchdog ----------------
    void ReconcileStartup()
    {
        bool early = true;
        foreach (WDef d in Defs)
        {
            WState w = st.widgets[d.Id];
            bool running = IsRunning(d.Id);
            if (w.mode == "open") { if (!running) StartWidget(d, early ? "açılış" : ""); else if (!d.IsTool) ShowWidget(d); }
            else if (w.mode == "closed") { if (running && !d.IsTool) HideWidget(d); if (running && d.IsTool) CloseProcessGraceful(d, 5000); }
            else if (w.mode == "exited") { if (running) CloseProcessGraceful(d, 5000); }
        }
    }

    // Make processes/visibility match the modes (after schedule changes).
    void ApplyModes(string why)
    {
        foreach (WDef d in Defs)
        {
            WState w = st.widgets[d.Id];
            bool running = IsRunning(d.Id);
            if (w.mode == "open") { if (!running) StartWidget(d, why); else if (!d.IsTool && !IsVisible(d)) ShowWidget(d); }
            else if (w.mode == "closed") { if (running && !d.IsTool && IsVisible(d)) HideWidget(d); if (running && d.IsTool) CloseProcessGraceful(d, 5000); }
            else if (w.mode == "exited") { if (running) CloseProcessGraceful(d, 5000); }
        }
    }

    bool CrashEvidence(WDef d, DateTime now)
    {
        try { FileInfo ci = new FileInfo(Path.Combine(d.Dir, "crash.log")); if (ci.Exists && (now - ci.LastWriteTime).TotalSeconds < 180) return true; } catch { }
        try
        {
            EventLog el = new EventLog("Application");
            for (int i = el.Entries.Count - 1, n = 0; i >= 0 && n < 60; i--, n++)
            {
                EventLogEntry e = el.Entries[i];
                if ((now - e.TimeGenerated).TotalSeconds > 240) break;
                if ((e.Source == "Application Error" || e.Source == ".NET Runtime") && e.Message.IndexOf(d.Id + ".exe", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            }
        }
        catch { }
        return false;
    }

    void OnTick()
    {
        if (exiting) return;
        try
        {
            DateTime now = DateTime.Now;
            StopOldWatchdog();
            ProcessCommandFile();
            st = PaketState.Load();
            bool hourly = false;
            int hk = HourKey(now);
            if (TestTickSeconds > 0) { if ((now - lastTestTick).TotalSeconds >= TestTickSeconds) { hourly = true; lastTestTick = now; } }
            else if (hk != lastHourKey) hourly = true;
            lastHourKey = hk;
            if (hourly)
            {
                Log.W("saatlik kontrol" + (TestTickSeconds > 0 ? " (test aralığı)" : ""));
                if (st.ApplySchedule(now, false, Log.W)) st.Save();
                ApplyModes("zamanlama");
            }
            Watchdog(now, hourly);
        }
        catch (Exception ex) { Log.W("tick hata: " + ex.Message); }
    }

    // ---------------- restart (menu + automatic) ----------------
    // Automatic: a widget whose mode is "open" (user did not Kapat/Çıkış) is restarted when
    //  - its process is gone, or its main window is not visible (~30 s), or
    //  - its window does not respond (IsHungAppWindow) for ~60 s.
    // Backoff between attempts: 2 s, 5 s, 15 s; after 3 failed attempts -> tray notification, no more auto attempts
    // until the widget is healthy again or the user chooses Yeniden başlat / Aç.
    static readonly int[] Backoff = { 2, 5, 15 };
    Dictionary<string, DateTime> missingSince = new Dictionary<string, DateTime>();
    Dictionary<string, DateTime> hungSince = new Dictionary<string, DateTime>();
    Dictionary<string, int> attempts = new Dictionary<string, int>();
    Dictionary<string, DateTime> nextAttempt = new Dictionary<string, DateTime>();
    HashSet<string> gaveUp = new HashSet<string>();

    void ResetAuto(string id) { missingSince.Remove(id); hungSince.Remove(id); attempts.Remove(id); nextAttempt.Remove(id); gaveUp.Remove(id); }

    // stop the widget's own exe (never WebView2 processes): WM_CLOSE first, Kill only if it stays unresponsive
    bool StopWidgetExe(WDef d, int gracefulMs)
    {
        if (CloseProcessGraceful(d, gracefulMs)) return true;
        foreach (Process p in Process.GetProcessesByName(d.Id))
        {
            try
            {
                if (!string.Equals(p.ProcessName, d.Id, StringComparison.OrdinalIgnoreCase)) continue;
                p.Kill(); Log.W("yanıt vermeyen " + d.Id + " süreci sonlandırıldı pid=" + p.Id);
            }
            catch (Exception ex) { Log.W("sonlandırma hatası " + d.Id + ": " + ex.Message); }
        }
        DateTime t0 = DateTime.Now; while ((DateTime.Now - t0).TotalSeconds < 5 && IsRunning(d.Id)) Thread.Sleep(150);
        return !IsRunning(d.Id);
    }

    bool RestartWidget(WDef d, string why)
    {
        bool stopped = StopWidgetExe(d, 5000);
        hiddenWnd.Remove(d.Id);
        if (!stopped) { Log.W("yeniden başlatılamadı, eski süreç kapanmadı: " + d.Id); return false; }
        Thread.Sleep(400);
        StartWidget(d, "yeniden başlat: " + why);
        return true;
    }

    void UserRestart(WDef d)
    {
        st = PaketState.Load();
        st.widgets[d.Id].mode = "open"; st.widgets[d.Id].changed = DateTime.Now.ToString("s"); st.Save();
        ResetAuto(d.Id);
        RestartWidget(d, "menü");
        Log.W("Yeniden başlat " + d.Id);
    }

    void RestartAll()
    {
        st = PaketState.Load();
        foreach (WDef d in Defs)
        {
            if (!File.Exists(d.Exe)) continue;
            st.widgets[d.Id].mode = "open"; st.widgets[d.Id].changed = DateTime.Now.ToString("s");
        }
        st.Save();
        foreach (WDef d in Defs) { if (!File.Exists(d.Exe)) continue; ResetAuto(d.Id); RestartWidget(d, "tümünü yeniden başlat"); }
        Log.W("Tümünü yeniden başlat");
    }

    bool IsHung(WDef d)
    {
        if (d.IsTool) return false;
        IntPtr h = MainWindow(d);
        try { return h != IntPtr.Zero && Nat.IsHungAppWindow(h); } catch { return false; }
    }

    void Watchdog(DateTime now, bool hourly)
    {
        foreach (WDef d in Defs)
        {
            WState w = st.widgets[d.Id];
            if (w.mode != "open") { ResetAuto(d.Id); continue; }   // kullanıcı kapattı/çıkış yaptı -> dokunma
            bool running = IsRunning(d.Id);
            DateTime sa; bool justStarted = startedAt.TryGetValue(d.Id, out sa) && (now - sa).TotalSeconds < 15;
            string problem = null;
            if (!running)
            {
                if (justStarted) continue;
                DateTime ms; if (!missingSince.TryGetValue(d.Id, out ms)) { missingSince[d.Id] = now; ms = now; }
                // confirm quickly; restart within ~30 s
                if ((now - ms).TotalSeconds >= 3) problem = "süreç yok";
            }
            else
            {
                missingSince.Remove(d.Id);
                bool visible = d.IsTool || IsVisible(d);
                bool hung = IsHung(d);
                if (!visible && !justStarted)
                {
                    DateTime ms; if (!missingSince.TryGetValue(d.Id + "#v", out ms)) { missingSince[d.Id + "#v"] = now; ms = now; }
                    if ((now - ms).TotalSeconds >= 25) problem = "pencere görünmüyor";
                }
                else missingSince.Remove(d.Id + "#v");
                if (hung)
                {
                    DateTime hs; if (!hungSince.TryGetValue(d.Id, out hs)) { hungSince[d.Id] = now; hs = now; }
                    if ((now - hs).TotalSeconds >= 60) problem = "yanıt vermiyor (60 sn)";
                }
                else hungSince.Remove(d.Id);
            }
            if (problem == null)
            {
                // healthy: clear attempt counters once it has been fine for a while
                if (running && (d.IsTool || IsVisible(d)) && !justStarted && attempts.ContainsKey(d.Id))
                {
                    DateTime sa2; if (startedAt.TryGetValue(d.Id, out sa2) && (now - sa2).TotalSeconds > 60) { attempts.Remove(d.Id); gaveUp.Remove(d.Id); nextAttempt.Remove(d.Id); }
                }
                continue;
            }
            if (gaveUp.Contains(d.Id)) continue;
            DateTime nx; if (nextAttempt.TryGetValue(d.Id, out nx) && now < nx) continue;
            int n; attempts.TryGetValue(d.Id, out n);
            if (n >= 3)
            {
                gaveUp.Add(d.Id);
                Log.W(d.Id + ": 3 denemede düzelmedi (" + problem + ") -> otomatik deneme durduruldu");
                try { ni.ShowBalloonTip(10000, "Lumetra Akıllı Widget'lar", d.Name + " yeniden başlatılamadı (" + problem + "). Tepsi menüsünden 'Yeniden başlat' ile deneyebilirsiniz.", ToolTipIcon.Warning); } catch { }
                continue;
            }
            attempts[d.Id] = n + 1;
            int delay = Backoff[Math.Min(n, Backoff.Length - 1)];
            Log.W(d.Id + ": " + problem + " -> otomatik yeniden başlatma denemesi " + (n + 1) + "/3");
            if (problem == "pencere görünmüyor")
            {
                // first try to just show the existing window before restarting the process
                if (n == 0) { ShowWidget(d); nextAttempt[d.Id] = now.AddSeconds(delay); continue; }
            }
            RestartWidget(d, problem);
            nextAttempt[d.Id] = DateTime.Now.AddSeconds(delay);
            missingSince.Remove(d.Id); missingSince.Remove(d.Id + "#v"); hungSince.Remove(d.Id);
        }
    }

    DateTime lastOldCheck = DateTime.MinValue;
    void StopOldWatchdog()
    {
        if ((DateTime.Now - lastOldCheck).TotalSeconds < 60) return;
        lastOldCheck = DateTime.Now;
        try
        {
            foreach (Process p in Process.GetProcessesByName("powershell"))
            {
                try
                {
                    string cmd = CmdLine(p.Id);
                    if (cmd != null && cmd.IndexOf("WidgetStarter.ps1", StringComparison.OrdinalIgnoreCase) >= 0) { p.Kill(); Log.W("eski WidgetStarter.ps1 bekçisi durduruldu pid=" + p.Id); }
                }
                catch { }
            }
        }
        catch { }
    }
    static string CmdLine(int pid)
    {
        try
        {
            using (var s = new System.Management.ManagementObjectSearcher("SELECT CommandLine FROM Win32_Process WHERE ProcessId=" + pid))
                foreach (System.Management.ManagementObject o in s.Get()) return Convert.ToString(o["CommandLine"]);
        }
        catch { }
        return null;
    }

    // Test / automation hook: write lines to %LOCALAPPDATA%\WidgetPaketi\command.txt
    //   ac <id> | kapat <id> | cikis <id> | tumunu-ac | tumunu-kapat | saatlik | durum
    void ProcessCommandFile()
    {
        string cf = Path.Combine(PaketState.Dir, "command.txt");
        if (!File.Exists(cf)) return;
        string[] lines;
        try { lines = File.ReadAllLines(cf, Encoding.UTF8); File.Delete(cf); } catch { return; }
        foreach (string raw in lines)
        {
            string line = raw.Trim(); if (line.Length == 0) continue;
            string[] p = line.Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            string cmd = p[0].ToLowerInvariant(); string id = p.Length > 1 ? p[1] : "";
            WDef d = null; foreach (WDef x in Defs) if (string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase)) d = x;
            Log.W("komut: " + line);
            if (cmd == "ac" && d != null) UserOpen(d);
            else if (cmd == "kapat" && d != null) UserClose(d);
            else if (cmd == "cikis" && d != null) UserExit(d);
            else if (cmd == "tumunu-ac") foreach (WDef x in Defs) UserOpen(x, true);
            else if (cmd == "tumunu-kapat") foreach (WDef x in Defs) UserClose(x, true);
            else if (cmd == "saatlik") { st = PaketState.Load(); Log.W("saatlik kontrol (komut)"); if (st.ApplySchedule(DateTime.Now, false, Log.W)) st.Save(); ApplyModes("zamanlama"); Watchdog(DateTime.Now, true); }
            else if (cmd == "yeniden" && d != null) UserRestart(d);
            else if (cmd == "tumunu-yeniden") RestartAll();
            else if (cmd == "durum") WriteStatus();
        }
    }

    void WriteStatus()
    {
        st = PaketState.Load();
        StringBuilder sb = new StringBuilder();
        foreach (WDef d in Defs)
        {
            WState w = st.widgets[d.Id];
            bool running = IsRunning(d.Id);
            bool vis = d.IsTool ? running : (running && IsVisible(d));
            sb.AppendLine(d.Id + " mode=" + w.mode + " running=" + running + " visible=" + vis + " sched=" + w.sched + " " + w.from + "-" + w.to);
        }
        try { File.WriteAllText(Path.Combine(PaketState.Dir, "status.txt"), DateTime.Now.ToString("s") + "\r\n" + sb.ToString(), new UTF8Encoding(false)); } catch { }
    }

    // second instance -> show menu
    void StartSignalListener()
    {
        try
        {
            showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, "Local\\WidgetPaketi_ShowMenu");
            Thread t = new Thread(delegate ()
            {
                while (true)
                {
                    showSignal.WaitOne();
                    try { menu.BeginInvoke((MethodInvoker)delegate { st = PaketState.Load(); RebuildMenu(); ShowMenuAtCursor(); }); } catch { }
                }
            });
            t.IsBackground = true; t.Start();
        }
        catch { }
    }
}

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        try { Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException); } catch { }
        Harden.Install("WidgetPaketi", args);
        Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
        // command-line helpers (used for tests / installer)
        if (args.Length > 0 && args[0] == "--export")
        {
            // --export <hedef.exe>  (no UI)
            string dst = args.Length > 1 ? args[1] : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Desktop), "WidgetPaketi-Kurulum-Ayarlarim.exe");
            string err; bool ok = Exporter.Export(dst, PaketState.Load(), null, out err);
            Log.W("export(cli) " + dst + " ok=" + ok + " " + err);
            Environment.Exit(ok ? 0 : 2);
        }
        bool created;
        using (Mutex m = new Mutex(true, "Local\\WidgetPaketi_Controller_SingleInstance", out created))
        {
            if (!created)
            {
                try { EventWaitHandle ev = EventWaitHandle.OpenExisting("Local\\WidgetPaketi_ShowMenu"); ev.Set(); } catch { }
                return;
            }
            Application.ThreadException += delegate (object s, ThreadExceptionEventArgs e) { Log.W("ui exception: " + e.Exception); };
            Application.Run(new Controller(args));
        }
    }
}
