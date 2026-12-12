// WidgetLayout.cs - cross-widget coordinator for the Widget Paketi desktop widgets (posfix 2026-12-05).
// - each widget publishes its VISIBLE card rect (screen px, from the page's own report, zoom/DPI already converted),
//   open/compact state and window handle in %LOCALAPPDATA%\WidgetLayout\layout.txt
// - the layout NEVER moves a widget by itself any more. (Before: compact widgets were "nudged" into free space and an
//   opening widget was moved to its stored "home" - a stale home made widgets jump on expand and settle somewhere else
//   than where they were dropped.) Placement is decided only by the user's drop (WidgetGeo.Drop) and by the anchor corner.
// - two OPEN cards that cover each other: the older-opened one goes back to compact (existing rule).
// - an open card that covers a compact neighbour is kept just above that neighbour until it closes (KeepAbove);
//   neither of them moves.
// - a monitor change that leaves a card off-screen moves it back inside (only then, never while fullscreen).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

class WidgetLayout
{
    public const string AG = "ag", SI = "si", GW = "gw", WI = "wi", HB = "hb";
    static readonly string[] Order = { HB, AG, SI, WI, GW };

    public class Peer
    {
        public string Id; public int Pid; public long Seen; public int Open; public long OpenSeq; public int Gen;
        public Rectangle Cur; public Rectangle Home; public long Hwnd;
    }

    readonly string id;
    static readonly string file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WidgetLayout", "layout.txt");
    static Mutex mtx;
    System.Windows.Forms.Timer timer;
    Func<Rectangle> getGlass;
    Func<int> openState;       // 0 compact, 1 open, 2 auxiliary (small popover)
    Func<bool> busy;
    Action collapse;
    Action<Rectangle> moveGlass;   // put the COMPACT card at this screen rect (used only after a monitor change)
    Form owner;
    int lastOpen; bool inited;
    long openSeq;
    int gen;
    int pad;
    public int Pad { get { return pad; } set { pad = Math.Max(0, value); } }

    public WidgetLayout(string widgetId)
    {
        id = widgetId;
        if (mtx == null) { bool created; mtx = new Mutex(false, "Local\\WidgetPaketiLayoutFile", out created); }
    }

    public void Start(Control owner, Func<Rectangle> getGlass, Func<int> openState, Action collapse, Action<Rectangle> moveGlass, Func<bool> busy)
    {
        this.owner = owner as Form;
        this.getGlass = getGlass; this.openState = openState; this.collapse = collapse; this.moveGlass = moveGlass; this.busy = busy;
        timer = new System.Windows.Forms.Timer(); timer.Interval = 300;
        timer.Tick += delegate { try { Tick(); } catch (Exception ex) { Harden.Log("layout", ex); } Form fs = owner as Form; if (fs != null) FsStable.Tick(fs, false); };   // fsfix: fullscreen position lock watchdog
        timer.Start();
        owner.Disposed += delegate { try { timer.Stop(); Remove(); } catch { } };
    }

    // ---------------- shared file ----------------
    static int I(string s) { int v; int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out v); return v; }
    static long L(string s) { long v; long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out v); return v; }
    static long Now() { return DateTime.UtcNow.Ticks / TimeSpan.TicksPerMillisecond; }

    static Dictionary<string, Peer> ReadAll()
    {
        var d = new Dictionary<string, Peer>();
        try
        {
            if (!File.Exists(file)) return d;
            string txt;
            using (var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var sr = new StreamReader(fs, Encoding.UTF8)) txt = sr.ReadToEnd();
            foreach (string ln in txt.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string[] p = ln.Split('|');
                if (p.Length < 14 || p[0].StartsWith("#")) continue;
                var q = new Peer();
                q.Id = p[0]; q.Pid = I(p[1]); q.Seen = L(p[2]); q.Open = I(p[3]); q.OpenSeq = L(p[4]);
                q.Cur = new Rectangle(I(p[5]), I(p[6]), I(p[7]), I(p[8]));
                q.Home = new Rectangle(I(p[9]), I(p[10]), I(p[11]), I(p[12]));
                q.Gen = I(p[13]);
                if (p.Length > 14) q.Hwnd = L(p[14]);
                d[q.Id] = q;
            }
        }
        catch { }
        return d;
    }
    void WriteAll(Dictionary<string, Peer> d)
    {
        var sb = new StringBuilder();
        foreach (var q in d.Values)
            sb.Append(q.Id).Append('|').Append(q.Pid).Append('|').Append(q.Seen).Append('|').Append(q.Open).Append('|').Append(q.OpenSeq)
              .Append('|').Append(q.Cur.X).Append('|').Append(q.Cur.Y).Append('|').Append(q.Cur.Width).Append('|').Append(q.Cur.Height)
              .Append('|').Append(q.Home.X).Append('|').Append(q.Home.Y).Append('|').Append(q.Home.Width).Append('|').Append(q.Home.Height)
              .Append('|').Append(q.Gen).Append('|').Append(q.Hwnd).Append("\r\n");
        try { Directory.CreateDirectory(Path.GetDirectoryName(file)); } catch { }
        string tmp = file + "." + id + ".tmp";
        File.WriteAllText(tmp, sb.ToString(), Encoding.UTF8);
        try { if (File.Exists(file)) File.Replace(tmp, file, null); else File.Move(tmp, file); }
        catch { try { File.Copy(tmp, file, true); File.Delete(tmp); } catch { } }
    }
    static bool Lock() { try { return mtx.WaitOne(500); } catch (AbandonedMutexException) { return true; } catch { return false; } }
    static void Unlock() { try { mtx.ReleaseMutex(); } catch { } }
    static bool Alive(Peer p)
    {
        if (Now() - p.Seen > 20000) return false;
        try { var pr = Process.GetProcessById(p.Pid); return !pr.HasExited; } catch { return false; }
    }
    void Remove()
    {
        if (!Lock()) return;
        try { var d = ReadAll(); if (d.Remove(id)) WriteAll(d); } finally { Unlock(); }
    }

    // Visible cards of the OTHER live widgets (screen px). Used by WidgetGeo.Drop for the no-overlap rule.
    public static List<Rectangle> PeerCards(string selfId)
    {
        var l = new List<Rectangle>();
        if (mtx == null) { bool created; mtx = new Mutex(false, "Local\\WidgetPaketiLayoutFile", out created); }
        bool locked = Lock();
        try
        {
            foreach (var p in ReadAll().Values)
                if (p.Id != selfId && p.Cur.Width > 4 && p.Cur.Height > 4 && Alive(p)) l.Add(p.Cur);
        }
        finally { if (locked) Unlock(); }
        return l;
    }

    // ---------------- geometry ----------------
    public static Rectangle WorkFor(Rectangle r) { return FsStable.PlacementArea(r); }
    public static Rectangle Clamp(Rectangle r, Rectangle wa) { return WidgetGeo.Inside(r, wa); }

    // posfix: the user's place is whatever the widget itself saved after the user's drop. The layout no longer keeps a
    // separate "home" (a stale home was written back into settings.json and made widgets jump on restart / expand).
    public bool TryGetHome(out Rectangle home) { home = Rectangle.Empty; return false; }

    static int ScreenGen()
    {
        unchecked
        {
            int g = 17;
            foreach (Screen s in Screen.AllScreens) { g = g * 31 + s.Bounds.GetHashCode(); }
            return g;
        }
    }

    // ---------------- tick ----------------

    void Tick()
    {
        if (getGlass == null) return;
        Rectangle glass = getGlass();
        int open = openState();
        if (!inited) { inited = true; lastOpen = open; if (open == 1) openSeq = Now(); gen = ScreenGen(); }
        if (open == 1 && lastOpen != 1) openSeq = Now();
        lastOpen = open;
        int g = ScreenGen(); bool displayChanged = g != gen; gen = g;

        bool doCollapse = false; bool keepAbove = false; var above = new List<IntPtr>();
        if (!Lock()) return;
        try
        {
            var all = ReadAll();
            var dead = new List<string>();
            foreach (var p in all.Values) if (p.Id != id && !Alive(p)) dead.Add(p.Id);
            foreach (string k in dead) all.Remove(k);
            Peer me;
            if (!all.TryGetValue(id, out me)) { me = new Peer(); me.Id = id; all[id] = me; }
            me.Pid = Process.GetCurrentProcess().Id; me.Seen = Now(); me.Gen = g;
            me.Open = open; me.OpenSeq = open == 1 ? openSeq : 0;
            me.Cur = glass;
            if (open != 1) me.Home = glass;
            try { me.Hwnd = owner != null && owner.IsHandleCreated ? owner.Handle.ToInt64() : 0; } catch { }
            all[id] = me;
            if (open == 1)
            {
                foreach (var p in all.Values)
                {
                    if (p.Id == id || !p.Cur.IntersectsWith(glass)) continue;
                    // two open cards cover each other: the older-opened one goes compact (never the newest)
                    if (p.Open == 1 && p.OpenSeq > openSeq) doCollapse = true;
                    else { keepAbove = true; if (p.Hwnd != 0) above.Add(new IntPtr(p.Hwnd)); }
                }
            }
            WriteAll(all);
        }
        finally { Unlock(); }

        ZGuard.KeepAbove = keepAbove && !doCollapse;
        if (busy != null && busy()) return;
        if (doCollapse && open == 1 && !FsStable.FullscreenActive())
        {
            Harden.Log("layout: back to compact - a newer open widget covers this one");
            ZGuard.KeepAbove = false;
            collapse();
            return;
        }
        if (ZGuard.KeepAbove && owner != null && !FsStable.FullscreenActive()) foreach (IntPtr h in above) ZGuard.RaiseAbove(owner.Handle, h);
        if (displayChanged && open != 1 && moveGlass != null && !FsStable.FullscreenActive())
        {
            Rectangle wa = WorkFor(glass);
            Rectangle inside = WidgetGeo.Inside(glass, wa);
            if (inside.Location != glass.Location) { Harden.Log("layout: monitor change, card back inside " + WidgetGeo.Fmt(inside)); moveGlass(inside); }
        }
    }
}

// Z-order guard: every widget periodically pushes itself to HWND_BOTTOM. Two overlapping widgets then take
// turns being on top (flicker that looks like closing/opening). Only go to the bottom when a foreign
// (non-widget, non-desktop) window sits below us; otherwise keep the current order.
static class ZGuard
{
    // posfix: while this widget's OPEN card covers a compact neighbour it stays just above it (no push to the bottom)
    public static bool KeepAbove;
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint f);
    // put `self` directly above `other` in the z-order (no move, no size, no activation) if it is currently below it
    public static void RaiseAbove(IntPtr self, IntPtr other)
    {
        try
        {
            if (self == IntPtr.Zero || other == IntPtr.Zero || self == other || !IsWindowVisible(other)) return;
            // is `self` below `other`? walk down from other
            IntPtr h = GetWindow(other, 2); int guard = 0; bool below = false;
            while (h != IntPtr.Zero && guard++ < 2000) { if (h == self) { below = true; break; } h = GetWindow(h, 2); }
            if (!below) return;
            IntPtr prev = GetWindow(other, 3);   // GW_HWNDPREV: window just above `other`
            SetWindowPos(self, prev, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);   // NOSIZE | NOMOVE | NOACTIVATE (prev == 0 => HWND_TOP)
        }
        catch { }
    }
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, uint cmd);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder sb, int n);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int L, T, R, B; }

    static HashSet<uint> widgetPids; static long pidsAt;
    static HashSet<uint> WidgetPids()
    {
        long now = DateTime.UtcNow.Ticks / TimeSpan.TicksPerMillisecond;
        if (widgetPids != null && now - pidsAt < 5000) return widgetPids;
        var s = new HashSet<uint>();
        foreach (string n in new string[] { "AgWidget", "SistemWidget", "GuvenlikWidget", "WindyWidget", "HizliBaslatici", "EkranCeviri" })
        {
            try { foreach (var p in Process.GetProcessesByName(n)) { s.Add((uint)p.Id); p.Dispose(); } } catch { }
        }
        widgetPids = s; pidsAt = now;
        return s;
    }

    public static bool NeedBottom(IntPtr self)
    {
        if (KeepAbove) return false;
        try
        {
            var wp = WidgetPids();
            IntPtr h = GetWindow(self, 2); // GW_HWNDNEXT: next window below
            int guard = 0;
            while (h != IntPtr.Zero && guard++ < 400)
            {
                if (IsWindowVisible(h))
                {
                    var sb = new StringBuilder(64); GetClassName(h, sb, 64);
                    string cls = sb.ToString();
                    if (cls == "Progman" || cls == "WorkerW") return false;  // reached the desktop: nothing foreign below
                    uint pid; GetWindowThreadProcessId(h, out pid);
                    if (!wp.Contains(pid))
                    {
                        RECT r; GetWindowRect(h, out r);
                        if (r.R - r.L > 0 && r.B - r.T > 0 && r.L > -10000) return true; // a foreign window below us
                    }
                }
                h = GetWindow(h, 2);
            }
        }
        catch { return true; }
        return false;
    }
}
