using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Collections.Generic;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;

class WidgetForm : Form
{
    const int WM_WINDOWPOSCHANGING = 0x0046;
    const int WM_MOUSEACTIVATE = 0x0021;
    const int MA_NOACTIVATE = 3;
    const int VK_LBUTTON = 0x01;
    const int VK_RBUTTON = 0x02;
    const uint SWP_NOSIZE = 0x0001, SWP_NOMOVE = 0x0002, SWP_NOZORDER = 0x0004, SWP_NOACTIVATE = 0x0010;
    static readonly IntPtr HWND_BOTTOM = new IntPtr(1);
    static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
    static readonly IntPtr HWND_NOTOPMOST = new IntPtr(-2);

    const int CollapsedW = 300, CollapsedH = 104;
    const int ExpandedW = 365, ExpandedH = 456;
    const int MinExpW = 330, MinExpH = 420, MaxW = 1100, MaxH = 1200;

    [StructLayout(LayoutKind.Sequential)]
    struct WINDOWPOS { public IntPtr hwnd; public IntPtr hwndInsertAfter; public int x, y, cx, cy; public uint flags; }

    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint f);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vKey);
    [DllImport("user32.dll")] static extern bool ReleaseCapture();
    [DllImport("user32.dll")] static extern IntPtr SetCursor(IntPtr c);
    [DllImport("user32.dll")] static extern IntPtr LoadCursor(IntPtr inst, int id);
    [DllImport("user32.dll")] static extern bool TrackMouseEvent(ref TRACKMOUSEEVENT t);
    [DllImport("dcomp.dll")] static extern int DCompositionCreateDevice2(IntPtr renderingDevice, ref Guid iid, out IntPtr dev);
    [StructLayout(LayoutKind.Sequential)]
    struct TRACKMOUSEEVENT { public int cbSize; public int dwFlags; public IntPtr hwndTrack; public int dwHoverTime; }

    [ComImport, Guid("4D93059D-097B-4651-9A60-F0F25116E2F3"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDCompositionVisual { }
    [ComImport, Guid("EACDD04C-117E-4E17-88F4-D1B12B0E3D89"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDCompositionTarget { [PreserveSig] int SetRoot(IDCompositionVisual v); }
    [ComImport, Guid("C37EA93A-E7AA-450D-B16F-9746CB0407F3"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDCompositionDevice
    {
        [PreserveSig] int Commit();
        [PreserveSig] int WaitForCommitCompletion();
        [PreserveSig] int GetFrameStatistics(IntPtr stats);
        [PreserveSig] int CreateTargetForHwnd(IntPtr hwnd, [MarshalAs(UnmanagedType.Bool)] bool topmost, out IDCompositionTarget target);
        [PreserveSig] int CreateVisual(out IDCompositionVisual visual);
    }
    delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc cb, IntPtr l);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, System.Text.StringBuilder sb, int n);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsWindow(IntPtr h);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, int cmd);
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int L, T, R, B; }
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int val, int size);

    CoreWebView2CompositionController comp;
    CoreWebView2 core;
    IDCompositionDevice dcDevice;
    IDCompositionTarget dcTarget;
    IDCompositionVisual dcVisual;
    bool tracking;
    Point lastClientPt;
    string baseDir;
    CoreWebView2Frame mapFrame;
    bool editMode, expanded;
    int anchorR, anchorY, expW, expH;
    string anc = "";   // posfix: anchor corner (tl/tr/bl/br) from the user's drop; anchorR/anchorY = compact pill right/top
    string grabMode;
    Point grabStart;
    Rectangle grabBounds;
    System.Windows.Forms.Timer grabTimer, bottomTimer;
    string SettingsPath { get { return Path.Combine(baseDir, "settings.json"); } }

    public WidgetForm(string dir)
    {
        baseDir = dir;
        Text = "Windy Widget";
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        BackColor = Color.Black;
        SetStyle(ControlStyles.Opaque | ControlStyles.AllPaintingInWmPaint, true);
        LoadSettings();
        ApplyBounds();

        grabTimer = new System.Windows.Forms.Timer();
        grabTimer.Interval = 12;
        grabTimer.Tick += delegate { GrabTick(); };

        bottomTimer = new System.Windows.Forms.Timer();
        bottomTimer.Interval = 400;
        bottomTimer.Tick += delegate { if (!editMode) SendToBottom(); else PlacePopupBelow(); };
        bottomTimer.Start();

        Load += delegate { InitWeb(); };
        Shown += delegate { SendToBottom(); LayoutStart(); WinLoc.Start(); };
    }

    // ---- cross-widget layout (overlap fix) ----
    WidgetLayout layout;
    void LayoutStart()
    {
        layout = new WidgetLayout(WidgetLayout.WI);
        layout.Pad = Pad;   // slots / clamping use the WINDOW rect (glass is Pad px inside)
        layout.Start(this, delegate { int p = Pad; return WidgetGeo.ScreenCard(this, expanded ? new Rectangle(Left + p, Top + p, Width - 2 * p, Height - 2 * p) : CompactGlass()); }, delegate { return expanded ? 1 : 0; },   // posfix: the visible card
            delegate { if (expanded) SetExpanded(false); },
            delegate (Rectangle g) { SetCompactCard(g); SaveSettings(); },   // posfix: only after a monitor change
            delegate { return grabTimer.Enabled || editMode; });
    }

    protected override CreateParams CreateParams
    {
        get
        {
            CreateParams cp = base.CreateParams;
            cp.ExStyle |= 0x00000080 | 0x00200000; // TOOLWINDOW + NOREDIRECTIONBITMAP (DirectComposition alpha)
            cp.ExStyle &= ~0x00040000;
            return cp;
        }
    }

    protected override bool ShowWithoutActivation { get { return true; } }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        // No DWM rounding/border/shadow: shape and soft edges come from the page (per-pixel alpha).
        try { int noRound = 1; DwmSetWindowAttribute(Handle, 33, ref noRound, 4); } catch { }
        try { int noBorder = unchecked((int)0xFFFFFFFE); DwmSetWindowAttribute(Handle, 34, ref noBorder, 4); } catch { }
        try { int ncOff = 1; DwmSetWindowAttribute(Handle, 2, ref ncOff, 4); } catch { }
    }

    protected override void OnPaintBackground(PaintEventArgs e) { }
    protected override void OnPaint(PaintEventArgs e) { }

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        try { if (comp != null) comp.Bounds = new Rectangle(0, 0, ClientSize.Width, ClientSize.Height); } catch { }
    }

    protected override void OnLocationChanged(EventArgs e)
    {
        base.OnLocationChanged(e);
        try { if (comp != null) comp.NotifyParentWindowPositionChanged(); } catch { }
    }

    void SendMouse(CoreWebView2MouseEventKind kind, CoreWebView2MouseEventVirtualKeys vk, uint data, Point pt)
    {
        try { if (comp != null) comp.SendMouseInput(kind, vk, data, pt); } catch { }
    }

    bool ForwardMouse(ref Message m)
    {
        if (comp == null) return false;
        long wp = m.WParam.ToInt64(), lp = m.LParam.ToInt64();
        int lx = (short)(lp & 0xFFFF), ly = (short)((lp >> 16) & 0xFFFF);
        Point pt;
        uint data = 0;
        if (m.Msg == 0x020A || m.Msg == 0x020E)
        {
            pt = PointToClient(new Point(lx, ly));
            data = (uint)(int)(short)((wp >> 16) & 0xFFFF);
        }
        else
        {
            pt = new Point(lx, ly);
            if (m.Msg == 0x020B || m.Msg == 0x020C || m.Msg == 0x020D) data = (uint)((wp >> 16) & 0xFFFF);
        }
        CoreWebView2MouseEventVirtualKeys vk = (CoreWebView2MouseEventVirtualKeys)(int)(wp & 0xFFFF);
        lastClientPt = pt;
        if (m.Msg == 0x0200 && !tracking)
        {
            TRACKMOUSEEVENT t = new TRACKMOUSEEVENT();
            t.cbSize = Marshal.SizeOf(typeof(TRACKMOUSEEVENT)); t.dwFlags = 2; t.hwndTrack = Handle;
            if (TrackMouseEvent(ref t)) tracking = true;
        }
        if (m.Msg == 0x0201 || m.Msg == 0x0204 || m.Msg == 0x0207) Capture = true;
        SendMouse((CoreWebView2MouseEventKind)m.Msg, vk, data, pt);
        if ((m.Msg == 0x0202 || m.Msg == 0x0205 || m.Msg == 0x0208) && (wp & 0x13) == 0) Capture = false;
        return true;
    }

    static bool MouseHeld()
    {
        return (GetAsyncKeyState(VK_LBUTTON) & 0x8000) != 0
            || (GetAsyncKeyState(VK_RBUTTON) & 0x8000) != 0;
    }

    void SendToBottom()
    {
        if (!IsHandleCreated || MouseHeld()) return;
        if (ZGuard.NeedBottom(Handle)) SetWindowPos(Handle, HWND_BOTTOM, 0, 0, 0, 0, SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE);
        PlacePopupBelow();
    }

    // In visual-hosting mode WebView2 keeps a top-level Chromium popup (Chrome_WidgetWin_1) over this
    // window's rectangle. If it sits ABOVE the form it swallows every click. Keep it directly BELOW the
    // form: it still shows the page, but the form (transparent, per-pixel alpha) gets the mouse and
    // forwards it with SendMouseInput.
    IntPtr popupWnd;

    static readonly uint myPid = (uint)Process.GetCurrentProcess().Id;

    bool IsPopupCandidate(IntPtr h, bool checkRect)
    {
        if (h == IntPtr.Zero || !IsWindow(h)) return false;
        uint pid; GetWindowThreadProcessId(h, out pid);
        if (pid == myPid) return false;
        System.Text.StringBuilder sb = new System.Text.StringBuilder(64);
        GetClassName(h, sb, 64);
        if (sb.ToString() != "Chrome_WidgetWin_1" || !IsWindowVisible(h)) return false;
        if (!checkRect) return true;
        RECT r; if (!GetWindowRect(h, out r)) return false;
        Rectangle b = Bounds;
        return Math.Abs(r.L - b.Left) <= 2 && Math.Abs(r.T - b.Top) <= 2 && Math.Abs((r.R - r.L) - b.Width) <= 2 && Math.Abs((r.B - r.T) - b.Height) <= 2;
    }

    void PlacePopupBelow()
    {
        try
        {
            if (!IsHandleCreated) return;
            if (!IsPopupCandidate(popupWnd, false))
            {
                popupWnd = IntPtr.Zero;
                EnumWindows(delegate (IntPtr h, IntPtr l)
                {
                    if (IsPopupCandidate(h, true)) { popupWnd = h; return false; }
                    return true;
                }, IntPtr.Zero);
            }
            if (popupWnd == IntPtr.Zero) return;
            if (GetWindow(Handle, 2) == popupWnd) return; // GW_HWNDNEXT: already directly below
            SetWindowPos(popupWnd, Handle, 0, 0, 0, 0, SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE);
        }
        catch { }
    }

    // Leave is forwarded to the page 300 ms late; cancelled if the mouse comes back within 300 ms.
    System.Windows.Forms.Timer leaveDelay;
    void DelayedLeave()
    {
        tracking = false;
        if (leaveDelay == null)
        {
            leaveDelay = new System.Windows.Forms.Timer(); leaveDelay.Interval = 300;
            leaveDelay.Tick += delegate { leaveDelay.Stop(); SendMouse(CoreWebView2MouseEventKind.Leave, CoreWebView2MouseEventVirtualKeys.None, 0, Point.Empty); };
        }
        leaveDelay.Stop(); leaveDelay.Start();
    }
    void CancelLeave() { if (leaveDelay != null) leaveDelay.Stop(); }

    protected override void WndProc(ref Message m)
    {
        if (FsStable.WndProc(this, ref m, editMode || (grabTimer != null && grabTimer.Enabled))) return;   // fsfix: fullscreen position lock + fade on hide/close
        if (m.Msg == WM_MOUSEACTIVATE)
        {
            m.Result = (IntPtr)MA_NOACTIVATE;
            return;
        }
        if (m.Msg == 0x0200) CancelLeave();
        if ((m.Msg >= 0x0200 && m.Msg <= 0x020E) && ForwardMouse(ref m)) { m.Result = IntPtr.Zero; return; }
        if (m.Msg == 0x02A3) { DelayedLeave(); return; }

        if (m.Msg == 0x0020 && comp != null && (m.LParam.ToInt64() & 0xFFFF) == 1)
        {
            IntPtr c = IntPtr.Zero;
            try { c = comp.Cursor; } catch { }
            SetCursor(c != IntPtr.Zero ? c : LoadCursor(IntPtr.Zero, 32512));
            m.Result = (IntPtr)1;
            return;
        }
        if (m.Msg == WM_WINDOWPOSCHANGING && m.LParam != IntPtr.Zero && !editMode && !MouseHeld() && ZGuard.NeedBottom(Handle))
        {
            WINDOWPOS wp = (WINDOWPOS)Marshal.PtrToStructure(m.LParam, typeof(WINDOWPOS));
            if ((wp.flags & SWP_NOZORDER) == 0)
            {
                wp.hwndInsertAfter = HWND_BOTTOM;
                Marshal.StructureToPtr(wp, m.LParam, false);
            }
        }
        base.WndProc(ref m);
        FsStable.AfterMessage(this, ref m, editMode || (grabTimer != null && grabTimer.Enabled));
    }

    // Map click-to-set: a one-time hook inside the Windy frame stores the last clicked lat/lon; polled every 700 ms and forwarded to the page.
    // It only observes clicks: it never moves, locks or re-centers the map (panning/zooming stay Windy's own).
    const string ClickHookJsDefault = "(function(){try{if(window.__wpHook||!(window.W&&W.map))return 0;var mm=W.map.map||W.map;if(!mm.on)return 0;window.__wpHook=1;" +
        "var dn=null;mm.on('mousedown',function(e){dn=e.originalEvent?[e.originalEvent.clientX,e.originalEvent.clientY]:null;});" +
        "mm.on('click',function(e){try{var o=e.originalEvent;if(dn&&o&&(Math.abs(o.clientX-dn[0])>4||Math.abs(o.clientY-dn[1])>4))return;window.__wpClick={lat:e.latlng.lat,lon:e.latlng.lng};}catch(x){}});return 1;}catch(x){return 0;}})()";
    // the hook script lives in web\maphook.js (so it can be adjusted without rebuilding); the built-in copy is the fallback
    string hookCache; DateTime hookStamp = DateTime.MinValue;
    string HookJs()
    {
        try
        {
            string p = Path.Combine(baseDir, "web", "maphook.js");
            if (File.Exists(p)) { DateTime t = File.GetLastWriteTimeUtc(p); if (t != hookStamp) { hookStamp = t; hookCache = File.ReadAllText(p); } if (!string.IsNullOrEmpty(hookCache)) return hookCache; }
        }
        catch { }
        return ClickHookJsDefault;
    }
    System.Windows.Forms.Timer clickTimer;
    void HookMapClick(CoreWebView2Frame f)
    {
        try
        {
            if (clickTimer != null) return;
            clickTimer = new System.Windows.Forms.Timer(); clickTimer.Interval = 700;
            clickTimer.Tick += async delegate
            {
                try
                {
                    if (mapFrame == null) return;
                    string r = await mapFrame.ExecuteScriptAsync("(function(){try{if(!window.__wpHook){" + HookJs() + "}var c=window.__wpClick;window.__wpClick=null;var v=null;try{var m=W.map.map||W.map;var q=m.getCenter();v={lat:q.lat,lon:q.lng,z:m.getZoom()};}catch(x){}return JSON.stringify({click:c||null,view:v});}catch(e){return '';}})()");
                    if (string.IsNullOrEmpty(r) || r == "null" || r == "\"\"") return;
                    string j = (string)new JavaScriptSerializer().Deserialize(r, typeof(string));
                    if (string.IsNullOrEmpty(j) || core == null) return;
                    Dictionary<string, object> o = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(j);
                    if (o == null) return;
                    object ck, vw;
                    if (o.TryGetValue("click", out ck) && ck is Dictionary<string, object>) core.PostWebMessageAsString("mapclick:" + new JavaScriptSerializer().Serialize(ck));
                    if (o.TryGetValue("view", out vw) && vw is Dictionary<string, object>) core.PostWebMessageAsString("mapview:" + new JavaScriptSerializer().Serialize(vw));
                }
                catch { }
            };
            clickTimer.Start();
        }
        catch { }
    }
    async void SetMapTime(string arg)
    {
        long ts;
        string tsJs = long.TryParse(arg, out ts) ? ts.ToString() : "null";
        string js = "(function(ts){try{if(!(window.W&&W.store&&W.store.get('calendar')))return JSON.stringify({ok:0});" +
            "if(ts!==null){W.store.set('animation',false);W.store.set('timestamp',ts);}" +
            "var c=W.store.get('calendar');return JSON.stringify({ok:1,ts:W.store.get('timestamp'),start:c.start,end:c.end,ov:W.store.get('overlay')});}" +
            "catch(e){return JSON.stringify({ok:0,err:String(e)});}})(" + tsJs + ")";
        string result = "{\"ok\":0,\"err\":\"noframe\"}";
        try
        {
            if (mapFrame != null)
            {
                string r = await mapFrame.ExecuteScriptAsync(js);
                if (!string.IsNullOrEmpty(r) && r != "null")
                    result = (string)new JavaScriptSerializer().Deserialize(r, typeof(string));
            }
        }
        catch (Exception ex) { result = "{\"ok\":0,\"err\":\"" + ex.GetType().Name + "\"}"; }
        try { if (core != null) core.PostWebMessageAsString("frame:" + result); } catch { }
    }

    int GetInt(Dictionary<string, object> d, string k, int def)
    {
        object v;
        if (d == null || !d.TryGetValue(k, out v) || v == null) return def;
        try { return Convert.ToInt32(v); } catch { return def; }
    }

    bool GetBool(Dictionary<string, object> d, string k, bool def)
    {
        object v;
        if (d == null || !d.TryGetValue(k, out v) || v == null) return def;
        try { return Convert.ToBoolean(v); } catch { return def; }
    }

    void LoadSettings()
    {
        Rectangle wa = FsStable.PlacementArea(Rectangle.Empty);   // fsfix: stable area
        // designer layout (used when settings.json is missing): top-right glass, 16 px margins
        Rectangle home = FsStable.DesignerHome("wi", wa, new Size(Sc(CollapsedW), Sc(CollapsedH)));
        anchorR = home.Right;
        anchorY = home.Y;
        expW = ExpandedW;
        expH = ExpandedH;
        expanded = false;
        try
        {
            if (!File.Exists(SettingsPath)) return;
            Dictionary<string, object> d = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(File.ReadAllText(SettingsPath));
            if (d.ContainsKey("r"))
            {
                anchorR = GetInt(d, "r", anchorR);
                anchorY = GetInt(d, "y", anchorY);
            }
            object av; if (d.TryGetValue("a", out av) && av != null) anc = WidgetGeo.Norm(Convert.ToString(av));
            else if (d.ContainsKey("x"))
            {
                int x = GetInt(d, "x", wa.Right - ExpandedW);
                int w = GetInt(d, "w", ExpandedW);
                anchorR = x + w;
                anchorY = GetInt(d, "y", 1);
            }
            expanded = GetBool(d, "expanded", false);
            expW = GetInt(d, "ew", ExpandedW);
            expH = GetInt(d, "eh", ExpandedH);
            if (expW < MinExpW) expW = ExpandedW;
            if (expH < MinExpH) expH = ExpandedH;
            expW = Math.Min(MaxW, expW);
            expH = Math.Min(MaxH, expH);
        }
        catch { }
    }

    void SaveSettings()
    {
        try
        {
            Dictionary<string, object> d = new Dictionary<string, object>();
            d["r"] = anchorR; d["y"] = anchorY; d["a"] = anc;   // posfix: the visible compact pill + its anchor corner, no layout override
            d["expanded"] = expanded;
            d["ew"] = expW; d["eh"] = expH;
            File.WriteAllText(SettingsPath, new JavaScriptSerializer().Serialize(d));
        }
        catch { }
    }

    // anchors (anchorR/anchorY) and expW/expH describe the visible glass; the window is Pad px larger on every side (transparent shadow margin)
    int Pad { get { try { using (Graphics g = Graphics.FromHwnd(Handle)) return (int)Math.Round(8 * g.DpiX / 96.0); } catch { return 8; } } }
    // fix 2026-12-11: sizes below are css px of the page; the window is in screen px. Scale once by the DPI (125 % / 150 %
    // screens rendered the 365x456 panel at 456x570 px inside a 365x456 window and cut it off).
    double S { get { try { int d = DeviceDpi; return d > 0 ? d / 96.0 : 1.0; } catch { return 1.0; } } }
    int Sc(int v) { return (int)Math.Round(v * S); }
    Rectangle CompactGlass() { return new Rectangle(anchorR - Sc(CollapsedW), anchorY, Sc(CollapsedW), Sc(CollapsedH)); }
    Rectangle AreaNow() { return FsStable.PlacementArea(new Rectangle(Math.Max(anchorR - 8, 0), Math.Max(anchorY, 0) + 8, 1, 1)); }
    string Anc(Rectangle wa)
    {
        if (WidgetGeo.Norm(anc) == "") anc = WidgetGeo.AnchorFor(CompactGlass(), wa);
        return anc;
    }
    // posfix: the window is the open-size envelope sharing the anchor corner with the compact pill; at a screen edge it
    // shrinks instead of shifting, so the pill/panel never jumps on expand/collapse.
    void ApplyBounds()
    {
        int pd = Pad;
        Rectangle wa = AreaNow();
        string a = Anc(wa);
        Rectangle card = WidgetGeo.Inside(CompactGlass(), wa);
        anchorR = card.Right; anchorY = card.Y;
        Size openSz = new Size(Sc(Math.Max(expW, CollapsedW)), Sc(Math.Max(expH, CollapsedH)));
        Rectangle e = WidgetGeo.Envelope(a, card, openSz, wa);
        // fix 2026-12-11: the open panel has a fixed size; if it does not fit from this corner, move it ONCE (before the
        // open animation) so it stays 16 px inside the work area. The pill position (anchorR/anchorY) is kept, so it
        // comes back to the same place on collapse.
        if (expanded) e = WidgetGeo.OpenRect(a, card, openSz, wa);
        Rectangle nb = new Rectangle(e.X - pd, e.Y - pd, e.Width + 2 * pd, e.Height + 2 * pd);
        if (nb != Bounds) Bounds = nb;
        SendAnchor();
    }
    void SendAnchor() { try { if (core != null) core.ExecuteScriptAsync("window.__setAnchor&&window.__setAnchor('" + Anc(AreaNow()) + "')"); } catch { } }
    void SetCompactCard(Rectangle c)
    {
        anc = WidgetGeo.AnchorFor(c, FsStable.PlacementArea(c));
        anchorR = c.Right; anchorY = c.Y;
        ApplyBounds();
    }

    void SetExpanded(bool on)
    {
        if (expanded == on) { ApplyBounds(); return; }
        expanded = on;
        if (!on && editMode) SetEdit(false);
        ApplyBounds();
        SaveSettings();
        SendCfg();
    }

    void SendCfg()
    {
        try
        {
            if (core == null) return;
            Dictionary<string, object> d = new Dictionary<string, object>();
            d["expanded"] = expanded;
            core.PostWebMessageAsString("cfg:" + new JavaScriptSerializer().Serialize(d));
        }
        catch { }
    }

    void SetEdit(bool on)
    {
        try { if (core != null) core.ExecuteScriptAsync("window.__setEdit&&window.__setEdit(" + (on ? "true" : "false") + ")"); } catch { }
        if (on)
        {
            editMode = true;
            SetWindowPos(Handle, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE);
        }
        else
        {
            editMode = false;
            grabTimer.Stop();
            ApplyBounds();
            SaveSettings();   // posfix: saved when leaving edit mode
            SetWindowPos(Handle, HWND_NOTOPMOST, 0, 0, 0, 0, SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE);
            SetWindowPos(Handle, HWND_BOTTOM, 0, 0, 0, 0, SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE);
        }
    }

    Rectangle grabCompact;
    void BeginGrab(string mode)
    {
        if (!editMode) return;
        if (!expanded && mode != "move") mode = "move";
        ReleaseCapture();
        Capture = false;
        grabMode = mode;
        grabStart = Cursor.Position;
        grabBounds = Bounds;
        grabCompact = expanded ? CompactGlass() : WidgetGeo.ScreenCard(this, CompactGlass());
        grabTimer.Start();
    }

    void GrabTick()
    {
        if ((GetAsyncKeyState(VK_LBUTTON) & 0x8000) == 0)
        {
            grabTimer.Stop();
            SendMouse(CoreWebView2MouseEventKind.LeftButtonUp, CoreWebView2MouseEventVirtualKeys.None, 0, lastClientPt);
            Point rp = Cursor.Position;
            if (grabMode == "move" && Math.Abs(rp.X - grabStart.X) < 5 && Math.Abs(rp.Y - grabStart.Y) < 5) { Bounds = grabBounds; SetEdit(false); return; }   // tap = done
            DropHere();
            return;
        }
        Point p = Cursor.Position;
        int dx = p.X - grabStart.X, dy = p.Y - grabStart.Y;
        Rectangle b = grabBounds;
        if (grabMode == "move") { Bounds = new Rectangle(b.X + dx, b.Y + dy, b.Width, b.Height); return; }
        if (!expanded) return;
        int l = b.Left, t = b.Top, r = b.Right, bt = b.Bottom;
        if (grabMode.IndexOf('l') >= 0) l += dx;
        if (grabMode.IndexOf('r') >= 0) r += dx;
        if (grabMode.IndexOf('t') >= 0) t += dy;
        if (grabMode.IndexOf('b') >= 0) bt += dy;
        if (r - l < Sc(MinExpW)) { if (grabMode.IndexOf('l') >= 0) l = r - Sc(MinExpW); else r = l + Sc(MinExpW); }
        if (r - l > Sc(MaxW)) { if (grabMode.IndexOf('l') >= 0) l = r - Sc(MaxW); else r = l + Sc(MaxW); }
        if (bt - t < Sc(MinExpH)) { if (grabMode.IndexOf('t') >= 0) t = bt - Sc(MinExpH); else bt = t + Sc(MinExpH); }
        if (bt - t > Sc(MaxH)) { if (grabMode.IndexOf('t') >= 0) t = bt - Sc(MaxH); else bt = t + Sc(MaxH); }
        Rectangle nb = new Rectangle(l, t, r - l, bt - t);
        if (nb != Bounds) Bounds = nb;
    }
    // posfix: dropped pill = pill at grab start moved by the window delta; a resized open panel keeps its anchor corner
    void DropHere()
    {
        int pd = Pad;
        Rectangle c;
        if (grabMode == "move") c = new Rectangle(grabCompact.X + Left - grabBounds.X, grabCompact.Y + Top - grabBounds.Y, Sc(CollapsedW), Sc(CollapsedH));
        else
        {
            Rectangle open = new Rectangle(Left + pd, Top + pd, Width - 2 * pd, Height - 2 * pd);
            expW = (int)Math.Round(open.Width / S); expH = (int)Math.Round(open.Height / S);
            string a = Anc(AreaNow());
            c = WidgetGeo.AtCorner(WidgetGeo.Corner(open, a), new Size(Sc(CollapsedW), Sc(CollapsedH)), a);
        }
        string why; Rectangle fin = WidgetGeo.Drop(WidgetLayout.WI, c, grabCompact, FsStable.PlacementArea(c), out why);
        Harden.Log("posfix drop wi at " + WidgetGeo.Fmt(c) + " -> " + WidgetGeo.Fmt(fin) + " " + why);
        SetCompactCard(fin); SaveSettings();
    }

    static void OpenUrl(string url)
    {
        if (string.IsNullOrEmpty(url)) return;
        if (!(url.StartsWith("https://") || url.StartsWith("http://"))) return;
        WebLink.Open(url);
    }

    async void InitWeb()
    {
        try
        {
            CoreWebView2Environment env = await CoreWebView2Environment.CreateAsync(null, Path.Combine(baseDir, "data"), null);
            comp = await env.CreateCoreWebView2CompositionControllerAsync(Handle);
            comp.DefaultBackgroundColor = Color.Transparent;
            Guid iidDev = new Guid("C37EA93A-E7AA-450D-B16F-9746CB0407F3");
            IntPtr devPtr;
            int hr = DCompositionCreateDevice2(IntPtr.Zero, ref iidDev, out devPtr);
            if (hr != 0) throw new InvalidOperationException("DComp device 0x" + hr.ToString("X"));
            dcDevice = (IDCompositionDevice)Marshal.GetObjectForIUnknown(devPtr);
            Marshal.Release(devPtr);
            hr = dcDevice.CreateTargetForHwnd(Handle, true, out dcTarget);
            if (hr != 0) throw new InvalidOperationException("DComp target 0x" + hr.ToString("X"));
            hr = dcDevice.CreateVisual(out dcVisual);
            if (hr != 0) throw new InvalidOperationException("DComp visual 0x" + hr.ToString("X"));
            dcTarget.SetRoot(dcVisual);
            comp.RootVisualTarget = dcVisual;
            dcDevice.Commit();
            comp.CursorChanged += delegate
            {
                try { IntPtr cur = comp.Cursor; if (cur != IntPtr.Zero && ClientRectangle.Contains(PointToClient(Cursor.Position))) SetCursor(cur); } catch { }
            };
            comp.Bounds = new Rectangle(0, 0, ClientSize.Width, ClientSize.Height);
            comp.IsVisible = true;
            CoreWebView2 c = comp.CoreWebView2;
            core = c;
            c.Settings.AreDefaultContextMenusEnabled = false;
            c.Settings.AreDevToolsEnabled = false;
            c.Settings.IsStatusBarEnabled = false;
            c.Settings.IsZoomControlEnabled = false;
            c.Settings.AreBrowserAcceleratorKeysEnabled = false;
            c.SetVirtualHostNameToFolderMapping("windy-widget.local", Path.Combine(baseDir, "web"), CoreWebView2HostResourceAccessKind.Allow);
            Harden.Web(c, null, "windy-widget.local");
            ThemeSync.Attach(this, c, null);   // Widget Paketi: shared theme (theme.json)
            Harden.OnDisplayChange(this, delegate { if (FsStable.FullscreenActive()) return; if (!grabTimer.Enabled && !editMode) { ApplyBounds(); SendToBottom(); } });   // fsfix
            c.NewWindowRequested += delegate (object s, CoreWebView2NewWindowRequestedEventArgs e) { e.Handled = true; OpenUrl(e.Uri); };
            c.NavigationCompleted += delegate { FsStable.AttachFade(this, delegate (string j) { try { if (core != null) core.ExecuteScriptAsync(j); } catch { } }); SendCfg(); };   // fsfix: fade-in
            c.WebMessageReceived += delegate (object s, CoreWebView2WebMessageReceivedEventArgs e)
            {
                string msg = null;
                try { msg = e.TryGetWebMessageAsString(); } catch { }
                if (msg == null) return;
                if (FsStable.HandleVisibleRect(this, msg, Pad)) return;   // grow-fix
                if (msg.StartsWith("open:")) OpenUrl(msg.Substring(5));
                else if (msg.StartsWith("maptime:")) SetMapTime(msg.Substring(8));
                else if (msg == "locrefresh") WinLoc.RefreshFresh(delegate { try { BeginInvoke((Action)delegate { try { if (core != null) core.PostWebMessageAsString("locrefresh:done"); } catch { } }); } catch { } });
                else if (msg.StartsWith("setloc:")) ThemeSync.SaveLoc(msg.Substring(7));   // page picked a location (label search / map click / first-run detect)
                else if (msg == "edit:on") SetEdit(true);
                else if (msg == "edit:off") SetEdit(false);
                else if (msg.StartsWith("grab:")) BeginGrab(msg.Substring(5));
                else if (msg == "exp:1") SetExpanded(true);
                else if (msg == "exp:0") SetExpanded(false);
                else if (msg == "ready") { SendCfg(); SendAnchor(); }
                else if (msg.StartsWith("state:"))
                {
                    try { File.WriteAllText(Path.Combine(baseDir, "state.txt"), msg.Substring(6)); } catch { }
                }
            };
            c.FrameCreated += delegate (object s, CoreWebView2FrameCreatedEventArgs e)
            {
                CoreWebView2Frame f = e.Frame;
                if (f.Name == "windymap" || mapFrame == null) mapFrame = f;
                HookMapClick(f);
                f.Destroyed += delegate { if (mapFrame == f) mapFrame = null; };
            };
            c.Navigate("https://windy-widget.local/index.html");
        }
        catch (Exception ex)
        {
            try { File.WriteAllText(Path.Combine(baseDir, "error.log"), DateTime.Now + " " + ex.ToString()); } catch { }
        }
    }
}

static class Program
{
    [DllImport("user32.dll")] static extern bool SetProcessDPIAware();

    [STAThread]
    static void Main(string[] args)
    {
        Harden.Install("WindyWidget", args);
        bool created;
        using (Mutex mtx = new Mutex(true, "Local\\WindyWidget_WidgetPaketi_SingleInstance", out created))
        {
            if (!created) return; if (!WebView2Check.Ok()) return;
            try { SetProcessDPIAware(); } catch { }
            Application.EnableVisualStyles();
            string dir = Path.GetDirectoryName(Application.ExecutablePath);
            Application.Run(new WidgetForm(dir));
        }
    }
}
