// FsStable.cs - fullscreen position lock + open/close fade for the Widget Paketi desktop widgets.
// Shared by AgWidget, SistemWidget, GuvenlikWidget, WindyWidget, HizliBaslatici (and EkranCeviri card fade).
//
// 1) Fullscreen lock
//    While a fullscreen app/game is in front, the widget window keeps its exact screen position:
//    any position change that is not a user drag is cancelled in WM_WINDOWPOSCHANGING (SWP_NOMOVE),
//    and the saved position is restored once fullscreen ends if something still slipped through.
//    The "placement area" (monitor bounds, bottom = top of the taskbar) used for clamping is cached and is
//    only recomputed when the monitor itself changes (resolution / monitor count) while no fullscreen app is
//    in front. Work-area changes caused by fullscreen are ignored.
// 2) Fade
//    Open/close/show/hide/restart use an opacity fade of the web content (no window move, no resize, no
//    WS_EX_LAYERED), so the per-pixel transparency and soft edges stay as they are.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

static class FsStable
{
    // ---------------- fade constants (single place) ----------------
    public const int FadeInMs = 220;    // opening / showing: ease-out
    public const int FadeOutMs = 180;   // closing / hiding
    public const string FadeEase = "ease-out";

    // ---------------- win32 ----------------
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int L, T, R, B; public Rectangle ToRect() { return Rectangle.FromLTRB(L, T, R, B); } }
    [StructLayout(LayoutKind.Sequential)] struct MONITORINFO { public int cb; public RECT rcMonitor; public RECT rcWork; public uint flags; }
    [StructLayout(LayoutKind.Sequential)] struct APPBARDATA { public uint cbSize; public IntPtr hWnd; public uint uCallbackMessage; public uint uEdge; public RECT rc; public IntPtr lParam; }
    [StructLayout(LayoutKind.Sequential)] struct WINDOWPOS { public IntPtr hwnd, hwndInsertAfter; public int x, y, cx, cy; public uint flags; }

    [DllImport("shell32.dll")] static extern int SHQueryUserNotificationState(out int state);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr h, uint flags);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromRect(ref RECT r, uint flags);
    [DllImport("user32.dll")] static extern bool GetMonitorInfo(IntPtr m, ref MONITORINFO mi);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder sb, int n);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);
    [DllImport("shell32.dll")] static extern UIntPtr SHAppBarMessage(uint msg, ref APPBARDATA d);

    const int WM_WINDOWPOSCHANGING = 0x0046, WM_SHOWWINDOW = 0x0018, WM_CLOSE = 0x0010, WM_SETTINGCHANGE = 0x001A;
    const uint SWP_NOMOVE = 0x0002, SWP_HIDEWINDOW = 0x0080, SWP_SHOWWINDOW = 0x0040;
    const uint MONITOR_DEFAULTTONEAREST = 2, ABM_GETTASKBARPOS = 5;

    // ---------------- fullscreen detection ----------------
    static long fsCheckedAt; static bool fsLast;
    public static bool FullscreenActive()
    {
        long now = DateTime.UtcNow.Ticks / 10000;
        if (now - fsCheckedAt < 150) return fsLast;
        fsCheckedAt = now;
        fsLast = DetectFullscreen();
        return fsLast;
    }

    static bool DetectFullscreen()
    {
        try
        {
            int st;
            // 2 = QUNS_BUSY (fullscreen app), 3 = QUNS_RUNNING_D3D_FULL_SCREEN, 4 = QUNS_PRESENTATION_MODE
            if (SHQueryUserNotificationState(out st) == 0 && (st == 2 || st == 3 || st == 4)) return true;
        }
        catch { }
        try
        {
            IntPtr fg = GetForegroundWindow();
            if (fg == IntPtr.Zero) return false;
            uint pid; GetWindowThreadProcessId(fg, out pid);
            if (pid == (uint)System.Diagnostics.Process.GetCurrentProcess().Id) return false;
            StringBuilder cls = new StringBuilder(64); GetClassName(fg, cls, 64);
            string c = cls.ToString();
            if (c == "Progman" || c == "WorkerW" || c == "Shell_TrayWnd" || c == "Shell_SecondaryTrayWnd") return false;
            RECT r; if (!GetWindowRect(fg, out r)) return false;
            IntPtr mon = MonitorFromWindow(fg, MONITOR_DEFAULTTONEAREST);
            MONITORINFO mi = new MONITORINFO(); mi.cb = Marshal.SizeOf(typeof(MONITORINFO));
            if (!GetMonitorInfo(mon, ref mi)) return false;
            // covers the whole monitor including the taskbar strip => fullscreen (a maximized window stops at the taskbar)
            return r.L <= mi.rcMonitor.L + 1 && r.T <= mi.rcMonitor.T + 1 && r.R >= mi.rcMonitor.R - 1 && r.B >= mi.rcMonitor.B - 1;
        }
        catch { return false; }
    }

    // ---------------- stable placement area ----------------
    static string monSig = "";
    static readonly Dictionary<string, Rectangle> stableAreas = new Dictionary<string, Rectangle>();

    static string MonitorSig()
    {
        StringBuilder sb = new StringBuilder();
        foreach (Screen s in Screen.AllScreens) sb.Append(s.DeviceName).Append(':').Append(s.Bounds.X).Append(',').Append(s.Bounds.Y).Append(',').Append(s.Bounds.Width).Append('x').Append(s.Bounds.Height).Append(';');
        return sb.ToString();
    }

    static Rectangle MonitorBoundsOf(Rectangle hint)
    {
        try
        {
            RECT r = new RECT { L = hint.X, T = hint.Y, R = hint.X + Math.Max(1, hint.Width), B = hint.Y + Math.Max(1, hint.Height) };
            IntPtr mon = MonitorFromRect(ref r, MONITOR_DEFAULTTONEAREST);
            MONITORINFO mi = new MONITORINFO(); mi.cb = Marshal.SizeOf(typeof(MONITORINFO));
            if (GetMonitorInfo(mon, ref mi)) return mi.rcMonitor.ToRect();
        }
        catch { }
        return Screen.PrimaryScreen.Bounds;
    }

    static Rectangle ComputeArea(Rectangle mon)
    {
        // start from the monitor, cut off the taskbar (appbar position is not changed by fullscreen apps)
        try
        {
            APPBARDATA abd = new APPBARDATA();
            abd.cbSize = (uint)Marshal.SizeOf(typeof(APPBARDATA));
            SHAppBarMessage(ABM_GETTASKBARPOS, ref abd);
            Rectangle tb = abd.rc.ToRect();
            if (tb.Width > 0 && tb.Height > 0 && mon.IntersectsWith(tb) && tb.Width < mon.Width * 2)
            {
                Rectangle cut = mon;
                if (abd.uEdge == 3 && tb.Top > mon.Top && tb.Top <= mon.Bottom) cut = Rectangle.FromLTRB(mon.Left, mon.Top, mon.Right, tb.Top);
                else if (abd.uEdge == 1 && tb.Bottom >= mon.Top && tb.Bottom < mon.Bottom) cut = Rectangle.FromLTRB(mon.Left, tb.Bottom, mon.Right, mon.Bottom);
                else if (abd.uEdge == 0 && tb.Right >= mon.Left && tb.Right < mon.Right) cut = Rectangle.FromLTRB(tb.Right, mon.Top, mon.Right, mon.Bottom);
                else if (abd.uEdge == 2 && tb.Left > mon.Left && tb.Left <= mon.Right) cut = Rectangle.FromLTRB(mon.Left, mon.Top, tb.Left, mon.Bottom);
                if (cut.Width > 200 && cut.Height > 200) return cut;
            }
        }
        catch { }
        try
        {
            Rectangle wa = Rectangle.Intersect(Screen.FromRectangle(mon).WorkingArea, mon);
            if (wa.Width > 200 && wa.Height > 200) return wa;
        }
        catch { }
        return mon;
    }

    // Monitor bounds with the taskbar excluded. Cached; recomputed only when the monitor configuration
    // (resolution / count / arrangement) changes and no fullscreen app is in front.
    public static Rectangle PlacementArea(Rectangle hint)
    {
        try
        {
            string sig = MonitorSig();
            bool fs = FullscreenActive();
            if (sig != monSig && !fs) { stableAreas.Clear(); monSig = sig; }
            Rectangle mon = MonitorBoundsOf(hint);
            string key = mon.ToString();
            Rectangle a;
            if (stableAreas.TryGetValue(key, out a)) return a;
            if (fs && stableAreas.Count > 0)
            {
                // monitor unknown while fullscreen: use any cached area rather than a fullscreen-distorted work area
                foreach (Rectangle v in stableAreas.Values) return v;
            }
            a = ComputeArea(mon);
            if (!fs || stableAreas.Count == 0) stableAreas[key] = a;
            return a;
        }
        catch { try { return Screen.PrimaryScreen.WorkingArea; } catch { return new Rectangle(0, 0, 1920, 1032); } }
    }

    // ---------------- per-window position lock ----------------
    class St
    {
        public Point Saved = new Point(int.MinValue, int.MinValue);
        public bool WasFs;
        public Form Form;
        public bool FadeReady;       // web content ready for fading
        public bool FadeShown;       // content currently faded in
        public bool AllowHide;       // let the next hide through (after fade-out)
        public bool AllowClose;      // let the next close through (after fade-out)
        public bool FadingOut;
    }

    static readonly Dictionary<IntPtr, St> states = new Dictionary<IntPtr, St>();
    static St S(Form f)
    {
        IntPtr h = f.Handle;
        St s;
        if (!states.TryGetValue(h, out s)) { s = new St(); s.Form = f; states[h] = s; }
        return s;
    }

    static bool MouseHeld() { return (GetAsyncKeyState(1) & 0x8000) != 0; }

    // Call from the widget's WndProc BEFORE its own WM_WINDOWPOSCHANGING handling and before base.WndProc.
    // userBusy: the widget is being dragged/resized by the user (grab timer, edit mode) -> never interfere.
    // returns true if the message must not be passed on (close delayed for the fade-out)
    public static bool WndProc(Form f, ref Message m, bool userBusy)
    {
        bool swallow = false;
        try
        {
            if (f == null || !f.IsHandleCreated) return false;
            int msg = m.Msg;
            if (msg == WM_WINDOWPOSCHANGING && m.LParam != IntPtr.Zero)
            {
                St s = S(f);
                WINDOWPOS wp = (WINDOWPOS)Marshal.PtrToStructure(m.LParam, typeof(WINDOWPOS));
                bool fs = FullscreenActive();
                if ((wp.flags & SWP_HIDEWINDOW) != 0 && !s.AllowHide && s.FadeReady && f.Visible)
                {
                    // tray "hide": fade out first, then hide for real
                    wp.flags &= ~SWP_HIDEWINDOW;
                    wp.flags |= SWP_NOMOVE;
                    Marshal.StructureToPtr(wp, m.LParam, false);
                    BeginFadeOutThen(f, delegate { s.AllowHide = true; try { ShowWindow(f.Handle, 0); } catch { } s.AllowHide = false; });
                    return false;
                }
                if (fs && !userBusy && !MouseHeld() && (wp.flags & SWP_NOMOVE) == 0 && IsWindowVisible(f.Handle))
                {
                    RECT cur; GetWindowRect(f.Handle, out cur);
                    if (wp.x != cur.L || wp.y != cur.T)
                    {
                        wp.flags |= SWP_NOMOVE;
                        Marshal.StructureToPtr(wp, m.LParam, false);
                    }
                }
            }
            else if (msg == WM_SHOWWINDOW)
            {
                St s = S(f);
                if (m.WParam != IntPtr.Zero && s.FadeReady && !f.Visible)
                {
                    // tray "show": content starts at opacity 0 and fades in (window position untouched)
                    SetContentOpacity(f, 0, 0);
                    FadeIn(f);
                }
            }
            else if (msg == WM_CLOSE)
            {
                St s = S(f);
                if (!s.AllowClose && s.FadeReady && f.Visible)
                {
                    m.Result = IntPtr.Zero;
                    BeginFadeOutThen(f, delegate { s.AllowClose = true; try { f.Close(); } catch { } });
                    swallow = true;
                }
            }
            else if (msg == WM_SETTINGCHANGE)
            {
                // SPI_SETWORKAREA (0x002F) and similar work-area announcements must not move the window.
                // Placement uses the taskbar appbar (cached), never Screen.WorkingArea.
                // Restore the saved position after the message and again after the layout timer (300 ms),
                // even if exclusive fullscreen is not detected. Do not call Tick: when not fullscreen
                // Tick would adopt a jumped position as the new Saved home.
                St s = S(f);
                if (!userBusy && !MouseHeld() && IsWindowVisible(f.Handle) && s.Saved.X != int.MinValue)
                {
                    Action restore = delegate
                    {
                        try
                        {
                            if (f.IsDisposed || !f.IsHandleCreated) return;
                            RECT r; GetWindowRect(f.Handle, out r);
                            Point cur = new Point(r.L, r.T);
                            if (cur != s.Saved && IsWindowVisible(f.Handle))
                                SetWindowPos(f.Handle, IntPtr.Zero, s.Saved.X, s.Saved.Y, 0, 0, 0x0001 | 0x0004 | 0x0010);
                        }
                        catch { }
                    };
                    restore();
                    foreach (int ms in new int[] { 1, 50, 400 })
                    {
                        System.Windows.Forms.Timer t = new System.Windows.Forms.Timer(); t.Interval = ms;
                        t.Tick += delegate { t.Stop(); t.Dispose(); restore(); };
                        t.Start();
                    }
                }
            }
        }
        catch { }
        return swallow;
    }

    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);

    // Call after base.WndProc for WM_WINDOWPOSCHANGED / from a small timer: track the stable position and
    // restore it when fullscreen ends if the window was moved while fullscreen.
    public static void AfterMessage(Form f, ref Message m, bool userBusy)
    {
        try
        {
            if (m.Msg != 0x0047) return;   // WM_WINDOWPOSCHANGED
            Tick(f, userBusy);
        }
        catch { }
    }

    public static void Tick(Form f, bool userBusy)
    {
        try
        {
            if (f == null || !f.IsHandleCreated || f.IsDisposed) return;
            St s = S(f);
            bool fs = FullscreenActive();
            RECT r; GetWindowRect(f.Handle, out r);
            Point cur = new Point(r.L, r.T);
            if (userBusy || MouseHeld()) { if (!fs) s.Saved = cur; return; }
            if (fs)
            {
                if (!s.WasFs) { if (s.Saved.X == int.MinValue) s.Saved = cur; s.WasFs = true; }
                if (s.Saved.X != int.MinValue && cur != s.Saved && IsWindowVisible(f.Handle))
                    SetWindowPos(f.Handle, IntPtr.Zero, s.Saved.X, s.Saved.Y, 0, 0, 0x0001 | 0x0004 | 0x0010); // NOSIZE|NOZORDER|NOACTIVATE
                return;
            }
            if (s.WasFs)
            {
                s.WasFs = false;
                if (s.Saved.X != int.MinValue && cur != s.Saved && IsWindowVisible(f.Handle))
                    SetWindowPos(f.Handle, IntPtr.Zero, s.Saved.X, s.Saved.Y, 0, 0, 0x0001 | 0x0004 | 0x0010);
                return;
            }
            s.Saved = cur;
        }
        catch { }
    }

    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint f);

    // ---------------- fade ----------------
    static readonly Dictionary<IntPtr, Action<string>> scripts = new Dictionary<IntPtr, Action<string>>();

    // exec: runs JavaScript in the widget's web content. Call once the web content is loaded.
    public static void AttachFade(Form f, Action<string> exec)
    {
        try
        {
            St s = S(f);
            scripts[f.Handle] = exec;
            s.FadeReady = exec != null;
            // startup: content starts invisible and fades in
            SetContentOpacity(f, 0, 0);
            FadeIn(f);
        }
        catch { }
    }

    static string Js(double opacity, int ms)
    {
        string o = opacity.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return "(function(){try{var b=document.body;if(!b)return;b.style.transition='opacity " + ms + "ms " + FadeEase + "';b.style.opacity='" + o + "';}catch(e){}})();";
    }

    static void SetContentOpacity(Form f, double opacity, int ms)
    {
        Action<string> ex;
        if (scripts.TryGetValue(f.Handle, out ex) && ex != null) { try { ex(Js(opacity, ms)); } catch { } }
    }

    public static void FadeIn(Form f)
    {
        try
        {
            St s = S(f);
            if (!s.FadeReady) return;
            s.FadeShown = true;
            // next frame so the 0 -> 1 transition runs
            Timer t = new Timer(); t.Interval = 16;
            t.Tick += delegate { t.Stop(); t.Dispose(); SetContentOpacity(f, 1, FadeInMs); };
            t.Start();
        }
        catch { }
    }

    static void BeginFadeOutThen(Form f, Action then)
    {
        St s = S(f);
        if (s.FadingOut) return;
        s.FadingOut = true;
        SetContentOpacity(f, 0, FadeOutMs);
        Timer t = new Timer(); t.Interval = FadeOutMs + 20;
        t.Tick += delegate { t.Stop(); t.Dispose(); s.FadingOut = false; try { then(); } catch { } };
        t.Start();
    }

    // ---------------- fixed-corner anchoring (grow-fix) ----------------
    // home = user's compact glass rect. cur = current visible glass rect (same size as it is drawn now).
    // Returns cur moved so that the widget's fixed point coincides with home's fixed point.
    public const int EdgeMargin = 16;   // designer layout: 16 px from screen edges / taskbar
    // CSS shadow pad must paint as this many *screen* pixels. When WebView ZoomFactor != 1,
    // the page uses CssPad(zoom) so left/bottom 8 screen px stay exact (Sistem was 1 px off).
    public const int ShadowPadPx = 8;
    public static double CssPad(double zoom)
    {
        if (zoom < 0.05) zoom = 1;
        return ShadowPadPx / zoom;
    }
    public static Rectangle AnchorOpen(string id, Rectangle home, Rectangle cur)
    {
        int x = cur.X, y = cur.Y;
        if (id == "ag") { x = home.X; y = home.Y; }                                   // top-left
        else if (id == "hb") { x = home.X + home.Width / 2 - cur.Width / 2; y = home.Y; } // top-centre
        else if (id == "wi") { x = home.Right - cur.Width; y = home.Y; }              // top-right
        else if (id == "si") { x = home.X; y = home.Bottom - cur.Height; }            // bottom-left
        else if (id == "gw") { x = home.Right - cur.Width; y = home.Bottom - cur.Height; } // bottom-right
        return new Rectangle(x, y, cur.Width, cur.Height);
    }

    // Designer layout: compact glass rect for a widget, computed from the stable placement area.
    public static Rectangle DesignerHome(string id, Rectangle area, Size compactGlass)
    {
        int m = EdgeMargin, w = compactGlass.Width, h = compactGlass.Height;
        if (id == "ag") return new Rectangle(area.Left + m, area.Top + m, w, h);
        if (id == "hb") return new Rectangle(area.Left + (area.Width - w) / 2, area.Top + m, w, h);
        if (id == "wi") return new Rectangle(area.Right - m - w, area.Top + m, w, h);
        if (id == "si") return new Rectangle(area.Left + m, area.Bottom - m - h, w, h);
        if (id == "gw") return new Rectangle(area.Right - m - w, area.Bottom - m - h, w, h);
        if (id == "ek") return new Rectangle(area.Left + (area.Width - w) / 2, area.Bottom - m - h, w, h);
        return new Rectangle(area.Left + m, area.Top + m, w, h);
    }

    // ---------------- click-through region for the envelope window (grow-fix) ----------------
    [DllImport("gdi32.dll")] static extern IntPtr CreateRectRgn(int l, int t, int r, int b);
    [DllImport("user32.dll")] static extern int SetWindowRgn(IntPtr h, IntPtr rgn, bool redraw);
    static readonly Dictionary<IntPtr, Rectangle> lastRegion = new Dictionary<IntPtr, Rectangle>();
    // r = visible card rect in client pixels (already includes the shadow margin if wanted). Empty => whole window.
    [DllImport("user32.dll")] static extern bool EnumWindows(PopEnumProc p, IntPtr l);
    delegate bool PopEnumProc(IntPtr h, IntPtr l);
    static readonly Dictionary<IntPtr, Form> hitForms = new Dictionary<IntPtr, Form>();
    static readonly Dictionary<IntPtr, IntPtr> popOf = new Dictionary<IntPtr, IntPtr>();
    static readonly Dictionary<IntPtr, string> popKey = new Dictionary<IntPtr, string>();
    static System.Windows.Forms.Timer popTimer;
    // fix 2026-12-12: in visual-hosting mode WebView2 keeps a separate top-level Chromium popup (Chrome_WidgetWin_1) over the
    // form's rectangle. The form's window region does not clip it, so its transparent area sat on top of neighbouring widgets
    // and swallowed their clicks / drags / wheel (e.g. the Windy map under the Sistem envelope). Give the popup the same region.
    static bool PopMatches(IntPtr h, RECT fr, uint me)
    {
        if (h == IntPtr.Zero || !IsWindowVisible(h)) return false;
        uint pid; GetWindowThreadProcessId(h, out pid); if (pid == me) return false;
        RECT wr; if (!GetWindowRect(h, out wr)) return false;
        if (Math.Abs(wr.L - fr.L) > 2 || Math.Abs(wr.T - fr.T) > 2 || Math.Abs(wr.R - fr.R) > 2 || Math.Abs(wr.B - fr.B) > 2) return false;
        StringBuilder sb = new StringBuilder(64); GetClassName(h, sb, 64);
        return sb.ToString() == "Chrome_WidgetWin_1";
    }
    static void SyncPopupRegion(Form f, Rectangle r)
    {
        try
        {
            if (f == null || f.IsDisposed || !f.IsHandleCreated) return;
            RECT fr; if (!GetWindowRect(f.Handle, out fr)) return;
            uint me = (uint)System.Diagnostics.Process.GetCurrentProcess().Id;
            IntPtr pop; popOf.TryGetValue(f.Handle, out pop);
            if (!PopMatches(pop, fr, me))
            {
                pop = IntPtr.Zero; IntPtr found = IntPtr.Zero;
                EnumWindows(delegate (IntPtr h, IntPtr l) { if (PopMatches(h, fr, me)) { found = h; return false; } return true; }, IntPtr.Zero);
                pop = found; popOf[f.Handle] = pop;
            }
            if (pop == IntPtr.Zero) return;
            string key = pop.ToInt64() + "|" + fr.L + "," + fr.T + "," + fr.R + "," + fr.B + "|" + r.Left + "," + r.Top + "," + r.Right + "," + r.Bottom;
            string old; if (popKey.TryGetValue(f.Handle, out old) && old == key) return;
            popKey[f.Handle] = key;
            if (r.Width <= 0 || r.Height <= 0) SetWindowRgn(pop, IntPtr.Zero, true);
            else SetWindowRgn(pop, CreateRectRgn(r.Left, r.Top, r.Right, r.Bottom), true);
        }
        catch { }
    }
    public static void SetHitRegion(Form f, Rectangle r)
    {
        try
        {
            if (f == null || !f.IsHandleCreated) return;
            Rectangle prev;
            if (!(lastRegion.TryGetValue(f.Handle, out prev) && prev == r))
            {
                lastRegion[f.Handle] = r;
                if (r.Width <= 0 || r.Height <= 0) SetWindowRgn(f.Handle, IntPtr.Zero, true);
                else SetWindowRgn(f.Handle, CreateRectRgn(r.Left, r.Top, r.Right, r.Bottom), true);   // system owns rgn
            }
            hitForms[f.Handle] = f;
            SyncPopupRegion(f, r);
            if (popTimer == null)
            {
                popTimer = new System.Windows.Forms.Timer(); popTimer.Interval = 1000;
                popTimer.Tick += delegate
                {
                    try { foreach (KeyValuePair<IntPtr, Form> kv in new List<KeyValuePair<IntPtr, Form>>(hitForms)) { Rectangle rr; if (lastRegion.TryGetValue(kv.Key, out rr)) SyncPopupRegion(kv.Value, rr); } }
                    catch { }
                };
                popTimer.Start();
            }
        }
        catch { }
    }
    // While a game / fullscreen app is in front an alert must not raise or open the widget: show only a short
    // click-through, no-activate toast card that fades away by itself. Returns true when the toast replaced the alert.
    public static bool AlertGate(string title, string text)
    {
        try { if (!FullscreenActive()) return false; FsToast.Show(title, text); return true; }
        catch { return true; }
    }
    // css px -> client px: WebView ZoomFactor (x DPI scale) is what maps the page's css px to window pixels.
    // Without this the region of a zoomed widget (Sistem/Ag: zoom ~0.915) was in css px and cut the top off bottom-anchored cards.
    static System.Reflection.FieldInfo glassFld; static bool glassFldTried;
    public static double CssToClient(Form f)
    {
        try
        {
            if (!glassFldTried) { glassFldTried = true; glassFld = f.GetType().GetField("glass", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public); }
            if (glassFld == null) return f.DeviceDpi / 96.0;   // fix 2026-12-11: Windy (no GlassComp): css px x DPI scale
            object g = glassFld.GetValue(f); if (g == null) return 1.0;
            System.Reflection.PropertyInfo zp = g.GetType().GetProperty("ZoomFactor"); if (zp == null) return 1.0;
            double z = Convert.ToDouble(zp.GetValue(g, null)); if (z < 0.2 || z > 5) return 1.0;
            return z * (f.DeviceDpi / 96.0);
        }
        catch { return 1.0; }
    }
    // parse "vr:l,t,r,b" (css px in the page viewport) and apply with the shadow pad added around the card
    public static bool HandleVisibleRect(Form f, string msg, int pad)
    {
        try
        {
            if (msg == null || !msg.StartsWith("vr:")) return false;
            string[] p = msg.Substring(3).Split(',');
            if (p.Length < 4) return true;
            var ci = System.Globalization.CultureInfo.InvariantCulture;
            double k = CssToClient(f);
            int l = (int)Math.Floor(double.Parse(p[0], ci) * k), t = (int)Math.Floor(double.Parse(p[1], ci) * k);
            int r = (int)Math.Ceiling(double.Parse(p[2], ci) * k), b = (int)Math.Ceiling(double.Parse(p[3], ci) * k);
            WidgetGeo.SetVisible(f, Rectangle.FromLTRB(l, t, r, b));   // posfix: the one css->screen conversion, reused for layout / drop / anchor
            SetHitRegion(f, Rectangle.FromLTRB(Math.Max(0, l - pad), Math.Max(0, t - pad), r + pad, b + pad));
            return true;
        }
        catch { return true; }
    }
}

// Small dark notification card (320x64, top-right) for alerts that arrive while a fullscreen app is in front.
// WS_EX_NOACTIVATE + WS_EX_TRANSPARENT (click-through) + SW_SHOWNOACTIVATE: never takes focus or mouse. 160 ms in, 4 s hold, 200 ms out.
static class FsToast
{
    const string Cap = "FsToastCard";
    static ToastForm cur;
    public static void Show(string title, string text)
    {
        try
        {
            if (cur != null && !cur.IsDisposed) { try { cur.Close(); } catch { } cur = null; }
            ToastForm f = new ToastForm(title, text);
            cur = f; f.ShowNoActivate();
        }
        catch { }
    }

    class ToastForm : Form
    {
        [StructLayout(LayoutKind.Sequential)] struct PT { public int x, y; }
        [StructLayout(LayoutKind.Sequential)] struct SZ { public int cx, cy; }
        [StructLayout(LayoutKind.Sequential, Pack = 1)] struct BLEND { public byte Op, Flags, Alpha, Format; }
        [StructLayout(LayoutKind.Sequential)] struct RC { public int L, T, R, B; }
        delegate bool EnumProc(IntPtr h, IntPtr l);
        [DllImport("user32.dll")] static extern bool UpdateLayeredWindow(IntPtr h, IntPtr hdcDst, ref PT pDst, ref SZ sz, IntPtr hdcSrc, ref PT pSrc, int key, ref BLEND b, int flags);
        [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr h);
        [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr h, IntPtr dc);
        [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint f);
        [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc p, IntPtr l);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RC r);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder sb, int n);
        [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr o);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr o);
        [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);

        readonly string title, text; Bitmap bmp; int W, H, X, Y; System.Windows.Forms.Timer tm; DateTime t0;
        const int InMs = 160, HoldMs = 4000, OutMs = 200;

        public ToastForm(string t, string x)
        {
            title = t ?? ""; text = x ?? "";
            FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; StartPosition = FormStartPosition.Manual; Text = Cap;
            double sc = 1.0; try { using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) sc = g.DpiX / 96.0; } catch { }
            W = (int)Math.Round(320 * sc); H = (int)Math.Round(64 * sc);
            Rectangle mon = Screen.PrimaryScreen.Bounds; int m = (int)Math.Round(16 * sc);
            X = mon.Right - m - W; Y = mon.Top + m;
            // stack below toasts that are already showing (other widget processes)
            try
            {
                var rects = new List<RC>();
                EnumWindows(delegate (IntPtr h, IntPtr l)
                {
                    if (!IsWindowVisible(h)) return true;
                    StringBuilder sb = new StringBuilder(32); GetWindowText(h, sb, 32);
                    if (sb.ToString() == Cap) { RC r; if (GetWindowRect(h, out r)) rects.Add(r); }
                    return true;
                }, IntPtr.Zero);
                rects.Sort(delegate (RC a, RC b) { return a.T.CompareTo(b.T); });
                foreach (RC r in rects) if (r.T < Y + H && r.B > Y && r.L < X + W && r.R > X) Y = r.B + (int)Math.Round(8 * sc);
            }
            catch { }
            Render(sc);
            tm = new System.Windows.Forms.Timer(); tm.Interval = 16; tm.Tick += delegate { Step(); };
        }
        protected override bool ShowWithoutActivation { get { return true; } }
        protected override CreateParams CreateParams
        {
            get { CreateParams cp = base.CreateParams; cp.ExStyle |= 0x00080000 | 0x20 | 0x08000000 | 0x80 | 0x8; cp.Style = unchecked((int)0x80000000); return cp; }   // LAYERED | TRANSPARENT | NOACTIVATE | TOOLWINDOW | TOPMOST
        }
        public void ShowNoActivate()
        {
            CreateControl(); IntPtr h = Handle;
            SetWindowPos(h, new IntPtr(-1), X, Y, W, H, 0x10 | 0x40);   // TOPMOST, NOACTIVATE, SHOWWINDOW
            ShowWindow(h, 4);                                           // SW_SHOWNOACTIVATE
            t0 = DateTime.UtcNow; Push(0); tm.Start();
        }
        void Step()
        {
            double ms = (DateTime.UtcNow - t0).TotalMilliseconds, a;
            if (ms < InMs) a = ms / InMs; else if (ms < InMs + HoldMs) a = 1; else if (ms < InMs + HoldMs + OutMs) a = 1 - (ms - InMs - HoldMs) / OutMs; else { tm.Stop(); try { Close(); } catch { } return; }
            Push(a);
        }
        void Push(double a)
        {
            IntPtr scr = GetDC(IntPtr.Zero), mem = CreateCompatibleDC(scr), hb = IntPtr.Zero, old = IntPtr.Zero;
            try
            {
                hb = bmp.GetHbitmap(Color.FromArgb(0)); old = SelectObject(mem, hb);
                SZ sz = new SZ { cx = W, cy = H }; PT src = new PT(), dst = new PT { x = X, y = Y };
                BLEND bl = new BLEND { Op = 0, Flags = 0, Alpha = (byte)Math.Max(0, Math.Min(255, (int)Math.Round(a * 255))), Format = 1 };
                UpdateLayeredWindow(Handle, scr, ref dst, ref sz, mem, ref src, 0, ref bl, 2);
            }
            catch { }
            finally { if (old != IntPtr.Zero) SelectObject(mem, old); if (hb != IntPtr.Zero) DeleteObject(hb); DeleteDC(mem); ReleaseDC(IntPtr.Zero, scr); }
        }
        static System.Drawing.Drawing2D.GraphicsPath Round(RectangleF r, float rad)
        {
            var p = new System.Drawing.Drawing2D.GraphicsPath(); float d = rad * 2;
            p.AddArc(r.X, r.Y, d, d, 180, 90); p.AddArc(r.Right - d, r.Y, d, d, 270, 90); p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.X, r.Bottom - d, d, d, 90, 90); p.CloseFigure(); return p;
        }
        void Render(double sc)
        {
            bmp = new Bitmap(W, H, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias; g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit; g.Clear(Color.Transparent);
                RectangleF r = new RectangleF(0.5f, 0.5f, W - 1, H - 1);
                using (var p = Round(r, (float)(14 * sc)))
                {
                    using (var b = new SolidBrush(Color.FromArgb(250, 8, 22, 39))) g.FillPath(b, p);
                    using (var pen = new Pen(Color.FromArgb(60, 160, 220, 255), 1f)) g.DrawPath(pen, p);
                }
                float ic = (float)(30 * sc), ix = (float)(14 * sc), iy = (H - ic) / 2;
                using (var b = new SolidBrush(Color.FromArgb(46, 240, 160, 48))) g.FillEllipse(b, ix, iy, ic, ic);
                using (var f = new Font("Segoe UI", (float)(13 * sc * 0.75), FontStyle.Bold, GraphicsUnit.Point))
                using (var b = new SolidBrush(Color.FromArgb(240, 160, 48)))
                { StringFormat sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center }; g.DrawString("!", f, b, new RectangleF(ix, iy, ic, ic), sf); }
                float tx = ix + ic + (float)(12 * sc), tw = W - tx - (float)(14 * sc);
                StringFormat ell = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
                using (var f = new Font("Segoe UI", (float)(12.5 * 0.75), FontStyle.Bold, GraphicsUnit.Point))
                using (var b = new SolidBrush(Color.FromArgb(255, 235, 245, 255)))
                    g.DrawString(title, f, b, new RectangleF(tx, (float)(13 * sc), tw, (float)(20 * sc)), ell);
                using (var f = new Font("Segoe UI", (float)(11 * 0.75), FontStyle.Regular, GraphicsUnit.Point))
                using (var b = new SolidBrush(Color.FromArgb(190, 235, 245, 255)))
                    g.DrawString(text, f, b, new RectangleF(tx, (float)(34 * sc), tw, (float)(18 * sc)), ell);
            }
        }
        protected override void Dispose(bool d) { try { if (tm != null) tm.Stop(); if (bmp != null) bmp.Dispose(); } catch { } base.Dispose(d); }
    }
}
