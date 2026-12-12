// Güvenlik ve Depolama Merkezi — desktop widget (WebView2 host). Same window model as AgWidget/SistemWidget:
// tool window, no activation, kept at the bottom of the z-order; collapsed card + drawer with Güvenlik / Depolama tabs.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Management;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using Microsoft.Win32;

class Prefs
{
    public int r = int.MinValue, y = int.MinValue;      // right edge + top (the card grows to the left when the drawer opens)
    public int b = 0;   // compact card bottom (glass), survives height re-learn
    public string a = "";   // posfix: anchor corner (tl/tr/bl/br) = the corner that stays put on expand; from where the user dropped the card
    public bool expanded = false; public string tab = "guv";
    public bool maint = false;
    public List<string> trusted = new List<string>();   // exe paths the user marked as known
    public bool usbToast = true;
}

partial class WidgetForm : Form
{
    const int WM_MOUSEACTIVATE = 0x21, MA_NOACTIVATE = 3, WM_WINDOWPOSCHANGING = 0x46;
    const uint SWP_NOSIZE = 1, SWP_NOMOVE = 2, SWP_NOZORDER = 4, SWP_NOACTIVATE = 0x10;
    static readonly IntPtr HWND_BOTTOM = new IntPtr(1), HWND_TOPMOST = new IntPtr(-1), HWND_NOTOPMOST = new IntPtr(-2);
    [StructLayout(LayoutKind.Sequential)] struct WINDOWPOS { public IntPtr hwnd, hwndInsertAfter; public int x, y, cx, cy; public uint flags; }
    const int CollapsedW = 272, ExpandedW = 360, ExpandedH = 414; // gs2 open window = 376×430 incl. 8px transparent margin

    GlassComp glass; public string baseDir; Prefs prefs; public JavaScriptSerializer js = new JavaScriptSerializer();
    bool focusMode, alertTop, ready, grabbing, editMode; Point grabStart; Rectangle grabBounds; int contentCss = 150;
    System.Windows.Forms.Timer bottomTimer, alertTimer, grabTimer, tickTimer;
    volatile bool closing;
    string SettingsPath { get { return Path.Combine(baseDir, "settings.json"); } }
    double Scale { get { return DeviceDpi / 96.0; } }
    int Pad { get { return (int)Math.Round(GlassComp.ShadowPad * Scale); } }

    public WidgetForm(string dir)
    {
        baseDir = dir; js.MaxJsonLength = 32 * 1024 * 1024;
        glass = new GlassComp(this); // before any Bounds change (OnLocationChanged/OnSizeChanged)
        Text = "Guvenlik Widget";
        FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; StartPosition = FormStartPosition.Manual;
        BackColor = Color.FromArgb(28, 34, 48);
        prefs = LoadPrefs();
        if (prefs.r == int.MinValue)
        {
            // designer layout (clean install only): right 16, compact bottom 16 px above the taskbar; prefs.b sticky
            Rectangle wa = FsStable.PlacementArea(Rectangle.Empty);
            int cw = CollapsedW, ch = compactCss > 0 ? compactCss : 78;
            Rectangle home = FsStable.DesignerHome("gw", wa, new Size(cw, ch));
            prefs.r = home.Right; prefs.y = home.Y; prefs.b = home.Bottom; glassBottom = prefs.b;
        }
        ApplyBounds(150);
        BackColor = Color.Black; SetStyle(ControlStyles.Opaque | ControlStyles.AllPaintingInWmPaint, true);
        grabTimer = new System.Windows.Forms.Timer(); grabTimer.Interval = 12; grabTimer.Tick += delegate { GrabTick(); };
        bottomTimer = new System.Windows.Forms.Timer(); bottomTimer.Interval = 1500; bottomTimer.Tick += delegate { if (!focusMode && !alertTop && !grabbing && !editMode) SendToBottom(); }; bottomTimer.Start();
        alertTimer = new System.Windows.Forms.Timer(); alertTimer.Tick += delegate { DropRaise(); };
        tickTimer = new System.Windows.Forms.Timer(); tickTimer.Interval = 2000; tickTimer.Tick += delegate { Tick(); }; tickTimer.Start();
        ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
        Load += delegate { InitWeb(); };
        Shown += delegate { SendToBottom(); LayoutStart(); };
        FormClosing += delegate { closing = true; StopUsb(); };
        StartWorkers();
    }

    // ---- cross-widget layout (overlap fix) ----
    WidgetLayout layout;
    // grow-fix: layout sees the COMPACT card at the fixed bottom-right corner (window is the open-size envelope)
    // posfix: the layout sees the card that is really visible (page report, screen px)
    Rectangle LayoutGlass()
    {
        if (!prefs.expanded) return WidgetGeo.ScreenCard(this, CompactGlass());
        int p = Pad; return WidgetGeo.ScreenCard(this, new Rectangle(Left + p, Top + p, Width - 2 * p, Height - 2 * p));
    }
    void LayoutStart()
    {
        layout = new WidgetLayout(WidgetLayout.GW);
        layout.Pad = Pad;   // slots / clamping use the WINDOW rect (glass is Pad px inside)
        layout.Start(this, delegate { return LayoutGlass(); }, delegate { return prefs.expanded ? 1 : 0; },
            delegate { if (prefs.expanded) { prefs.expanded = false; PushCfg(); ApplyBounds(CurCss()); SavePrefs(); } },
            delegate (Rectangle g) { SetCompactCard(g); SavePrefs(); },   // posfix: only after a monitor change
            delegate { return grabTimer.Enabled || grabbing || editMode; });
    }

    // ------------------------------------------------ window
    protected override CreateParams CreateParams { get { CreateParams cp = base.CreateParams; cp.ExStyle |= 0x80 | 0x08000000 | 0x00200000; cp.ExStyle &= ~0x40000; return cp; } } // + NOREDIRECTIONBITMAP (per-pixel alpha)
    protected override bool ShowWithoutActivation { get { return true; } }
    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        // No DWM rounding/border/shadow: shape and soft edges come from the page (per-pixel alpha).
        try { int noRound = 1; Nat.DwmSetWindowAttribute(Handle, 33, ref noRound, 4); } catch { }
        try { int noBorder = unchecked((int)0xFFFFFFFE); Nat.DwmSetWindowAttribute(Handle, 34, ref noBorder, 4); } catch { }
        try { int ncOff = 1; Nat.DwmSetWindowAttribute(Handle, 2, ref ncOff, 4); } catch { }
    }
    static bool MouseHeld() { return (Nat.GetAsyncKeyState(1) & 0x8000) != 0 || (Nat.GetAsyncKeyState(2) & 0x8000) != 0; }
    void SendToBottom() { if (!IsHandleCreated || MouseHeld()) return; if (ZGuard.NeedBottom(Handle)) Nat.SetWindowPos(Handle, HWND_BOTTOM, 0, 0, 0, 0, SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE); glass.PlacePopupBelow(); }
    protected override void OnPaintBackground(PaintEventArgs e) { }
    protected override void OnPaint(PaintEventArgs e) { }
    protected override void OnSizeChanged(EventArgs e) { base.OnSizeChanged(e); if (glass != null) glass.SyncBounds(); }
    protected override void OnLocationChanged(EventArgs e) { try { base.OnLocationChanged(e); if (glass != null) glass.ParentMoved(); } catch (Exception ex) { try { Harden.Log("loc", ex); } catch { } } }   // fsfix: never crash on a location change
    protected override void WndProc(ref Message m)
    {
        if (FsStable.WndProc(this, ref m, grabbing || (grabTimer != null && grabTimer.Enabled))) return;   // fsfix: fullscreen position lock + fade on hide/close
        if (m.Msg == WM_MOUSEACTIVATE && !focusMode && !alertTop) { m.Result = (IntPtr)MA_NOACTIVATE; return; }
        if ((m.Msg >= 0x0200 && m.Msg <= 0x020E) && glass.HandleMouse(ref m)) { m.Result = IntPtr.Zero; return; }
        if (m.Msg == 0x02A3) { glass.HandleLeave(); return; }
        if (glass.HandleSetCursor(ref m)) return;
        if (focusMode && glass.HandleKey(ref m)) return;
        if (m.Msg == WM_WINDOWPOSCHANGING && m.LParam != IntPtr.Zero && !focusMode && !alertTop && !grabbing && !MouseHeld() && ZGuard.NeedBottom(Handle))
        {
            WINDOWPOS wp = (WINDOWPOS)Marshal.PtrToStructure(m.LParam, typeof(WINDOWPOS));
            if ((wp.flags & SWP_NOZORDER) == 0) { wp.hwndInsertAfter = HWND_BOTTOM; Marshal.StructureToPtr(wp, m.LParam, false); }
        }
        base.WndProc(ref m);
        FsStable.AfterMessage(this, ref m, grabbing || (grabTimer != null && grabTimer.Enabled));
    }
    void SetNoActivate(bool on)
    {
        if (!IsHandleCreated) return; int ex = Nat.GetWindowLong(Handle, -20);
        ex = on ? (ex | 0x08000000) : (ex & ~0x08000000); Nat.SetWindowLong(Handle, -20, ex);
    }
    // text inputs (search, vault password) need keyboard focus, which a no-activate window never gets
    void SetFocusMode(bool on)
    {
        if (on == focusMode) return; focusMode = on;
        if (on) { SetNoActivate(false); Nat.SetWindowPos(Handle, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOSIZE | SWP_NOMOVE); Nat.SetForegroundWindow(Handle); Activate(); try { glass.MoveFocus(); } catch { } }
        else { SetNoActivate(true); Nat.SetWindowPos(Handle, HWND_NOTOPMOST, 0, 0, 0, 0, SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE); SendToBottom(); }
    }
    void RaiseFor(int sec)
    {
        if (FsStable.FullscreenActive()) return;   // notif-fix: never lift the widget over a game
        alertTop = true; Nat.SetWindowPos(Handle, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE);
        alertTimer.Stop(); alertTimer.Interval = sec * 1000; alertTimer.Start();
    }
    void DropRaise()
    {
        alertTimer.Stop(); if (!alertTop) return; alertTop = false;
        if (!focusMode) { Nat.SetWindowPos(Handle, HWND_NOTOPMOST, 0, 0, 0, 0, SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE); SendToBottom(); }
    }
    // grow-fix: the window is always the OPEN size (expanded glass + shadow margin). The page draws the compact / open card
    // anchored at the bottom-right inside it (CSS), so the host window never moves or resizes on expand / collapse.
    int compactCss = 78;          // last compact content height reported by the page
    int glassBottom;   // compact card bottom in glass coords; stays fixed when height is re-learned
    int AnchorBottom()
    {
        if (glassBottom == 0)
        {
            if (prefs.b > 0) glassBottom = prefs.b;
            else
            {
                Rectangle wa = FsStable.PlacementArea(new Rectangle(Math.Max(prefs.r - 10, 0), 0, 1, 1));
                glassBottom = wa.Bottom - FsStable.EdgeMargin;
            }
            prefs.b = glassBottom;
        }
        return glassBottom;
    }
    // posfix: anchor corner from where the card is (stored once per drop, so a height change never flips it)
    string Anc(Rectangle wa)
    {
        string a = WidgetGeo.Norm(prefs.a);
        if (a != "") return a;
        int cw = (int)Math.Round(CollapsedW * Scale), ch = (int)Math.Ceiling(compactCss * Scale);
        int top = AnchorBottom() - ch;   // old settings: the bottom was the fixed edge
        a = WidgetGeo.AnchorFor(new Rectangle(prefs.r - cw, top, cw, ch), wa);
        prefs.a = a; return a;
    }
    Rectangle AreaNow() { return FsStable.PlacementArea(new Rectangle(prefs.r - 10, Math.Max(prefs.y, 0) + 10, 1, 1)); }
    // fix 2026-12-11: on collapse the last height was the OPEN content height (e.g. 348) and became the compact height,
    // so the stored compact card / grow config were wrong until the page re-reported. Use the height of the current state.
    int openCssLast = 0;
    int CurCss() { return prefs.expanded ? (openCssLast > 0 ? openCssLast : contentCss) : compactCss; }
    void ApplyBounds(int css)
    {
        contentCss = css;
        if (!prefs.expanded) compactCss = css; else openCssLast = css;
        int pd = Pad;
        Rectangle wa = AreaNow();
        string a = Anc(wa);
        Rectangle card = CompactGlass();
        Rectangle inside = WidgetGeo.Inside(card, wa);                 // never let the card sit off-screen
        if (inside != card) { card = inside; prefs.r = card.Right; prefs.y = card.Y; prefs.b = card.Bottom; glassBottom = prefs.b; }
        // envelope = open size, sharing the anchor corner with the compact card; shrinks (never shifts) at the screen edge
        Size openSz = new Size((int)Math.Round(ExpandedW * Scale), (int)Math.Round(ExpandedH * Scale));
        Rectangle env = WidgetGeo.Envelope(a, card, openSz, wa);
        if (prefs.expanded) env = WidgetGeo.OpenRect(a, card, openSz, wa);   // fix 2026-12-11: shift once instead of cutting the open panel
        Rectangle nb = new Rectangle(env.X - pd, env.Y - pd, env.Width + 2 * pd, env.Height + 2 * pd);
        if (nb != Bounds) Bounds = nb;
        prefs.y = card.Y; prefs.b = card.Bottom; glassBottom = prefs.b;
        SendGrowCfg();
    }
    // visible compact card (screen px): the anchor edge is fixed; a new compact height moves only the free edge
    Rectangle CompactGlass()
    {
        int cw = (int)Math.Round(CollapsedW * Scale), ch = (int)Math.Ceiling(compactCss * Scale);
        string a = WidgetGeo.Norm(prefs.a);
        if (a != "" && !WidgetGeo.Bottom(a) && prefs.y != int.MinValue) return new Rectangle(prefs.r - cw, prefs.y, cw, ch);
        return new Rectangle(prefs.r - cw, AnchorBottom() - ch, cw, ch);
    }
    void SetCompactCard(Rectangle c)
    {
        prefs.a = WidgetGeo.AnchorFor(c, AreaNow());
        prefs.r = c.Right; prefs.y = c.Y; prefs.b = c.Bottom; glassBottom = prefs.b;
        ApplyBounds(CurCss());
    }
    void SendGrowCfg()
    {
        try
        {
            if (glass == null || glass.Core == null) return;
            int cw = CollapsedW, ch = compactCss, ew = ExpandedW, eh = ExpandedH;
            Post("grow:" + js.Serialize(new Dictionary<string, object> { { "anchor", Anc(AreaNow()) }, { "cw", cw }, { "ch", ch }, { "ew", ew }, { "eh", eh }, { "pad", Math.Round(FsStable.CssPad(Scale), 3) }, { "openMs", 260 }, { "closeMs", 200 } }));
        }
        catch { }
    }
    // posfix: the card moves only in edit mode (settings gear); a plain tap in edit mode ends it and saves
    void BeginGrab() { if (!editMode) return; Nat.ReleaseCapture(); grabbing = true; grabStart = Cursor.Position; grabBounds = Bounds; grabCard = WidgetGeo.ScreenCard(this, prefs.expanded ? DeflateEnv() : CompactGlass()); grabCompact = CompactGlass(); grabTimer.Start(); }
    Rectangle grabCard, grabCompact;
    Rectangle DeflateEnv() { int p = Pad; return new Rectangle(Left + p, Top + p, Width - 2 * p, Height - 2 * p); }
    void GrabTick()
    {
        if ((Nat.GetAsyncKeyState(1) & 0x8000) == 0)
        {
            grabTimer.Stop(); grabbing = false;
            Point rp = Cursor.Position;
            bool tap = Math.Abs(rp.X - grabStart.X) < 5 && Math.Abs(rp.Y - grabStart.Y) < 5;
            if (tap) { Bounds = grabBounds; SetEdit(false); return; }   // tap = done
            DropHere();
            return;
        }
        Point p = Cursor.Position; Location = new Point(grabBounds.X + p.X - grabStart.X, grabBounds.Y + p.Y - grabStart.Y);
    }
    // where the user let go -> compact card rect (same anchor corner as the visible card) -> drop rules -> save
    void DropHere()
    {
        int dx = Left - grabBounds.X, dy = Top - grabBounds.Y;
        Rectangle vis = WidgetGeo.ScreenCard(this, new Rectangle(grabCard.X + dx, grabCard.Y + dy, grabCard.Width, grabCard.Height));
        Rectangle compact = new Rectangle(grabCompact.X + dx, grabCompact.Y + dy, grabCompact.Width, grabCompact.Height);
        if (prefs.expanded)
        {
            string oa = Anc(AreaNow());
            compact = WidgetGeo.AtCorner(WidgetGeo.Corner(vis, oa), grabCompact.Size, oa);
        }
        else compact = vis;
        Rectangle wa = FsStable.PlacementArea(compact);
        string why; Rectangle fin = WidgetGeo.Drop(WidgetLayout.GW, compact, grabCompact, wa, out why);
        Harden.Log("posfix drop gw at " + WidgetGeo.Fmt(compact) + " -> " + WidgetGeo.Fmt(fin) + " " + why);
        SetCompactCard(fin); SavePrefs();
    }
    void SetEdit(bool on)
    {
        editMode = on;
        try { if (glass != null && glass.Core != null) glass.Core.ExecuteScriptAsync("window.__setEdit&&window.__setEdit(" + (on ? "true" : "false") + ")"); } catch { }
        if (on) Nat.SetWindowPos(Handle, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE);
        else
        {
            grabTimer.Stop(); grabbing = false; SavePrefs();
            Nat.SetWindowPos(Handle, HWND_NOTOPMOST, 0, 0, 0, 0, SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE); SendToBottom();
        }
    }

    // ------------------------------------------------ prefs / logging
    Prefs LoadPrefs()
    {
        try { if (File.Exists(SettingsPath)) { Prefs p = js.Deserialize<Prefs>(File.ReadAllText(SettingsPath)); if (p != null) return p; } } catch { }
        return new Prefs();
    }
    public void SavePrefs()
    {
        try
        {
            if (InvokeRequired) { BeginInvoke((Action)SavePrefs); return; }
            string tmp = SettingsPath + ".tmp";
            // layout moves (open slot / nudge) are temporary: persist the user's own compact place, not the moved spot
            string json = js.Serialize(prefs);
            File.WriteAllText(tmp, json);
            if (File.Exists(SettingsPath)) File.Replace(tmp, SettingsPath, null); else File.Move(tmp, SettingsPath);
        }
        catch (Exception ex) { LogErr("save", ex); }
    }
    static string SetJsonInt(string json, string key, int v)
    {
        return System.Text.RegularExpressions.Regex.Replace(json, "\"" + key + "\":-?[0-9]+", "\"" + key + "\":" + v.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }
    public void LogErr(string where, Exception ex) { try { File.AppendAllText(Path.Combine(baseDir, "error.log"), DateTime.Now.ToString("s") + " " + where + ": " + ex + "\r\n"); } catch { } }
    public void Trace(string s)
    {
        try { string f = Path.Combine(baseDir, "trace.log"); if (File.Exists(f) && new FileInfo(f).Length > 300000) File.Delete(f); File.AppendAllText(f, DateTime.Now.ToString("HH:mm:ss") + " " + s + "\r\n"); } catch { }
    }

    // ------------------------------------------------ messaging
    public void Post(string s)
    {
        if (closing) return;
        try
        {
            if (InvokeRequired) { BeginInvoke((Action)delegate { Post(s); }); return; }
            if (glass != null && glass.Core != null && ready) glass.Core.PostWebMessageAsString(s);
        }
        catch { }
    }
    public void Toast(string s) { Post("toast:" + s); }
    public void Done(string key, string text) { Post("done:" + js.Serialize(new Dictionary<string, object> { { "k", key }, { "t", text } })); }
    void PushCfg()
    {
        Post("cfg:" + js.Serialize(new Dictionary<string, object> { { "expanded", prefs.expanded }, { "tab", prefs.tab }, { "maint", prefs.maint }, { "usbToast", prefs.usbToast } }));
    }
    void OnMessage(string msg)
    {
        try
        {
            if (FsStable.HandleVisibleRect(this, msg, Pad)) { }
            else if (msg.StartsWith("h:")) { int h; if (int.TryParse(msg.Substring(2), out h) && h >= 40 && h < 3000) ApplyBounds(h); }
            else if (msg == "ready") { ready = true; FsStable.AttachFade(this, delegate (string j) { try { if (glass != null && glass.Core != null) glass.Core.ExecuteScriptAsync(j); } catch { } }); PushCfg(); PushAll(); SendGrowCfg(); }   // fsfix: fade-in
            else if (msg.StartsWith("exp:")) { prefs.expanded = msg == "exp:1"; ApplyBounds(CurCss()); SavePrefs(); if (prefs.expanded) Bg(delegate { RefreshSec(true); }); }
            else if (msg.StartsWith("tab:")) { prefs.tab = msg.Substring(4) == "dep" ? "dep" : "guv"; SavePrefs(); }
            else if (msg == "grab") BeginGrab();
            else if (msg == "edit:on") SetEdit(true);
            else if (msg == "edit:off") SetEdit(false);
            else if (msg == "focus:1") SetFocusMode(true);
            else if (msg == "focus:0") SetFocusMode(false);
            else if (msg.StartsWith("act:"))
            {
                string rest = msg.Substring(4); int c = rest.IndexOf(':');
                string verb = c < 0 ? rest : rest.Substring(0, c), arg = c < 0 ? "" : rest.Substring(c + 1);
                Dictionary<string, object> a = arg.Length > 0 ? js.Deserialize<Dictionary<string, object>>(arg) : new Dictionary<string, object>();
                Action(verb, a);
            }
        }
        catch (Exception ex) { LogErr("msg " + msg, ex); }
    }
    public static string S(Dictionary<string, object> a, string k) { object o; return a != null && a.TryGetValue(k, out o) && o != null ? Convert.ToString(o) : ""; }
    public void Bg(ThreadStart f)
    {
        Thread t = new Thread(delegate () { try { f(); } catch (Exception ex) { LogErr("bg", ex); } });
        t.IsBackground = true; t.Priority = ThreadPriority.BelowNormal; t.Start();
    }

    void Action(string verb, Dictionary<string, object> a)
    {
        string path = S(a, "path");
        switch (verb)
        {
            // ---- security
            case "mpscan": Bg(QuickScan); break;
            case "fwon": Bg(delegate { string r = Helper("fwon|" + S(a, "p"), 30, true); Done("fw", r != null && r.StartsWith("ok") ? "Güvenlik duvarı açıldı" : "Açılamadı: " + (r ?? "yönetici izni yok")); RefreshSec(true); }); break;
            case "wuinstall": Bg(delegate { WuInstall(S(a, "kind")); }); break;
            case "drvscan": Bg(delegate { ScanMissing(); }); break;
            case "drvinstall": { string id = S(a, "id"); Guid g; if (Guid.TryParse(id, out g)) Bg(delegate { string r = Helper("wuinstall|" + id, 7000, true); Done("drv", r == null ? "Kurulamadı (yönetici izni gerekli ya da zaman aşımı)" : r.StartsWith("ok") ? "Sürücü kuruldu" : "Kurulamadı: " + r); ScanMissing(); }); } break;
            case "wucheck": Bg(delegate { WuCheck(true); }); break;
            case "startup": Bg(delegate { StartupToggle(S(a, "id"), S(a, "on") == "True" || S(a, "on") == "true"); }); break;
            case "block": Bg(delegate { AgBlock("block", path); }); break;
            case "unblock": Bg(delegate { AgBlock("unblock", path); }); break;
            case "kill": Bg(delegate { KillPath(path); }); break;
            case "trust": if (path.Length > 0 && !prefs.trusted.Contains(path)) { prefs.trusted.Add(path); SavePrefs(); Bg(delegate { RefreshProcs(); PushSec(); }); } break;
            case "maint": Bg(delegate { SetMaint(S(a, "on") == "True" || S(a, "on") == "true"); }); break;
            case "usbToast": prefs.usbToast = S(a, "on") == "True" || S(a, "on") == "true"; SavePrefs(); break;
            case "open": OpenPath(path, false); break;
            case "thispc": try { Process.Start("explorer.exe", "shell:MyComputerFolder"); } catch { } break;
            case "reveal": OpenPath(path, true); break;
            // ---- storage
            case "rescan": Bg(delegate { RunScan(true); }); break;
            case "smart": Bg(ReadSmart); break;
            case "recycle": Bg(delegate { RecycleFile(path); }); break;
            case "dlplan": Bg(DownloadsPlan); break;
            case "dlapply": Bg(DownloadsApply); break;
            case "dlundo": Bg(DownloadsUndo); break;
            case "binempty": Bg(EmptyBin); break;
            case "tempclean": Bg(TempClean); break;
            case "browserclean": Bg(delegate { BrowserClean(S(a, "names")); }); break;
            case "vaultcreate": { string pw = S(a, "pw"); Bg(delegate { VaultCreate(pw); }); } break;
            case "vaultopen": { string pw = S(a, "pw"); Bg(delegate { VaultOpen(pw); }); } break;
            case "vaultlock": { string pw = S(a, "pw"); Bg(delegate { VaultLock(pw); }); } break;
            case "vaultshow": OpenPath(VaultOpenDir, false); break;
            case "upgrade": Bg(delegate { WingetUpgrade(S(a, "id")); }); break;
            case "uninstall": Bg(delegate { Uninstall(S(a, "key")); }); break;
            case "progs": Bg(delegate { ReadPrograms(); WingetCheck(true); PushSto(); }); break;
            case "battery": Bg(delegate { ReadBattery(true); PushSto(); }); break;
        }
    }
    void OpenPath(string path, bool select)
    {
        try
        {
            if (string.IsNullOrEmpty(path)) return;
            if (select && File.Exists(path)) Process.Start("explorer.exe", "/select,\"" + path + "\"");
            else if (Directory.Exists(path)) Process.Start("explorer.exe", "\"" + path + "\"");
        }
        catch { }
    }

    // ------------------------------------------------ elevated helper (lazy install: one UAC prompt the first time an admin action is used)
    const string HelperTask = "GuvenlikWidgetHelper";
    readonly object helperLock = new object();
    static string Schtasks { get { return Path.Combine(Environment.SystemDirectory, "schtasks.exe"); } }
    public static int RunHidden(string exe, string args, int waitMs)
    {
        ProcessStartInfo si = new ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        using (Process p = Process.Start(si)) { p.StandardOutput.ReadToEndAsync(); p.StandardError.ReadToEndAsync(); if (!p.WaitForExit(waitMs)) { try { p.Kill(); } catch { } return -1; } return p.ExitCode; }
    }
    public static string RunOut(string exe, string args, int waitMs, Encoding enc)
    {
        ProcessStartInfo si = new ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        if (enc != null) si.StandardOutputEncoding = enc;
        using (Process p = Process.Start(si))
        {
            try { p.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }
            var o = p.StandardOutput.ReadToEndAsync(); p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(waitMs)) { try { p.Kill(); } catch { } return null; }
            return o.Result;
        }
    }
    bool helperKnown, helperCache;
    public bool HelperInstalled()
    {
        if (helperKnown) return helperCache;
        string inst = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "GuvenlikWidget\\GuvenlikWidgetHelper.exe");
        try { helperCache = File.Exists(inst) && RunHidden(Schtasks, "/query /tn " + HelperTask, 10000) == 0; } catch { helperCache = false; }
        helperKnown = true; return helperCache;
    }
    bool InstallHelper()
    {
        string exe = Path.Combine(baseDir, "GuvenlikWidgetHelper.exe"); if (!File.Exists(exe)) return false;
        try
        {
            IntPtr owner = IntPtr.Zero;
            try { Invoke((Action)delegate { SetNoActivate(false); Nat.SetForegroundWindow(Handle); owner = Handle; }); } catch { }
            ProcessStartInfo si = new ProcessStartInfo(exe, "/install") { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden, ErrorDialog = true, ErrorDialogParentHandle = owner };
            using (Process p = Process.Start(si)) { if (!p.WaitForExit(180000) || p.ExitCode != 0) return false; }
        }
        catch { return false; }
        finally { try { BeginInvoke((Action)delegate { if (!focusMode) { SetNoActivate(true); SendToBottom(); } }); } catch { } }
        helperKnown = false; return HelperInstalled();
    }
    public string Helper(string verb, int timeoutSec, bool allowInstall)
    {
        if (!HelperInstalled()) { if (!allowInstall) return null; Toast("Bu işlem için bir kerelik yönetici izni isteniyor…"); if (!InstallHelper()) return null; }
        lock (helperLock)
        {
            try
            {
                string dir = Path.Combine(baseDir, "helper"); Directory.CreateDirectory(dir);
                string res = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "GuvenlikWidget\\res.txt");
                string id = Guid.NewGuid().ToString("N").Substring(0, 10);
                File.WriteAllText(Path.Combine(dir, "req.txt"), id + "|" + verb);
                if (RunHidden(Schtasks, "/run /tn " + HelperTask, 10000) != 0) { helperKnown = false; return null; }
                DateTime until = DateTime.Now.AddSeconds(timeoutSec);
                while (DateTime.Now < until)
                {
                    Thread.Sleep(400);
                    try { if (File.Exists(res)) { string t = File.ReadAllText(res); if (t.StartsWith(id + "|") && !t.EndsWith("|running")) { Trace("helper " + verb + " -> " + t); return t.Substring(id.Length + 1).Trim(); } } } catch { }
                }
                return null;
            }
            catch (Exception ex) { LogErr("helper", ex); return null; }
        }
    }

    // ------------------------------------------------ AgWidget: blocks go through AgWidget so both widgets share one rule list ("AgWidget Engel - …")
    static string AgDir { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AgWidget"); } }
    public HashSet<string> AgBlocked()
    {
        HashSet<string> h = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            string f = Path.Combine(AgDir, "settings.json");
            if (File.Exists(f)) { Dictionary<string, object> d = js.Deserialize<Dictionary<string, object>>(File.ReadAllText(f)); object o; if (d.TryGetValue("blocked", out o) && o is System.Collections.ArrayList) foreach (object x in (System.Collections.ArrayList)o) h.Add(Convert.ToString(x)); }
        }
        catch { }
        return h;
    }
    void AgBlock(string verb, string path)
    {
        string name = Path.GetFileNameWithoutExtension(path);
        if (verb == "block" && IsProtectedApp(path)) { Done("conn", name + " widgetların çalışması için gerekli, engellenemez."); return; }
        if (Process.GetProcessesByName("AgWidget").Length == 0) { Done("conn", "Engelleme Ağ widget'ı üzerinden yapılır; Ağ widget'ı şu an çalışmıyor."); return; }
        string dir = Path.Combine(AgDir, "ext"); Directory.CreateDirectory(dir);
        string id = Guid.NewGuid().ToString("N").Substring(0, 10), res = Path.Combine(dir, "res.txt");
        File.WriteAllText(Path.Combine(dir, "cmd.txt"), id + "|" + verb + "|" + path);
        DateTime until = DateTime.Now.AddSeconds(60); string r = null;
        while (DateTime.Now < until && r == null) { Thread.Sleep(500); try { if (File.Exists(res)) { string t = File.ReadAllText(res); if (t.StartsWith(id + "|")) r = t.Substring(11); } } catch { } }
        if (r == null) Done("conn", "Ağ widget'ı yanıt vermedi.");
        else if (r.StartsWith("ok")) Done("conn", verb == "block" ? name + " internete erişemez (Ağ widget'ında da engelli görünür)" : name + " engeli kaldırıldı");
        else Done("conn", "Yapılamadı: " + r.Substring(r.IndexOf('|') + 1));
        RefreshConns(); PushSec();
    }

    // ------------------------------------------------ timers / workers
    DateTime nextSec, nextConn, nextProcs, nextWu, nextWinget, nextBat, nextSto, nextEnergy;
    int tickBusy;
    void StartWorkers()
    {
        DateTime n = DateTime.Now;
        nextSec = n.AddSeconds(3); nextConn = n.AddSeconds(8); nextProcs = n.AddSeconds(20); nextSto = n.AddSeconds(5);
        nextWu = n.AddMinutes(3); nextWinget = n.AddMinutes(6); nextBat = n.AddSeconds(40); nextEnergy = n.AddSeconds(30);
        StartUsb();
        Bg(InitSto);
        Bg(delegate { Thread.Sleep(120000); RunScan(false); });
    }
    void Tick()
    {
        if (Interlocked.CompareExchange(ref tickBusy, 1, 0) != 0) return;
        Bg(delegate
        {
            try
            {
                DateTime n = DateTime.Now; bool sec = false, sto = false;
                if (n >= nextSec) { RefreshSec(false); nextSec = n.AddSeconds(prefs.expanded ? 60 : 300); sec = true; }
                if (n >= nextConn) { RefreshConns(); nextConn = n.AddSeconds(prefs.expanded ? 20 : 60); sec = true; }
                if (n >= nextProcs) { RefreshProcs(); nextProcs = n.AddMinutes(5); sec = true; }
                if (n >= nextEnergy) { EnergySample(); nextEnergy = n.AddSeconds(60); }
                if (n >= nextSto) { RefreshDisks(); RefreshBin(); nextSto = n.AddSeconds(prefs.expanded ? 60 : 300); sto = true; }
                if (n >= nextBat) { ReadBattery(false); ReadPrograms(); nextBat = n.AddHours(6); sto = true; }
                if (n >= nextWu) { nextWu = n.AddHours(6); WuCheck(false); sec = true; }
                if (n >= nextWinget) { nextWinget = n.AddHours(12); WingetCheck(false); sto = true; }
                if (sec) PushSec(); if (sto) PushSto();
            }
            catch (Exception ex) { LogErr("tick", ex); }
            finally { Interlocked.Exchange(ref tickBusy, 0); }
        });
    }
    void PushAll() { Bg(delegate { PushSec(); PushSto(); }); }

    async void InitWeb()
    {
        try
        {
            CoreWebView2 c = await glass.InitAsync(Path.Combine(baseDir, "data"));
            c.Settings.AreDefaultContextMenusEnabled = false; c.Settings.AreDevToolsEnabled = false; c.Settings.IsStatusBarEnabled = false;
            c.Settings.IsZoomControlEnabled = false; c.Settings.AreBrowserAcceleratorKeysEnabled = false;
            c.SetVirtualHostNameToFolderMapping("guvenlik-widget.local", Path.Combine(baseDir, "web"), CoreWebView2HostResourceAccessKind.Allow);
            Harden.Web(c, null, "guvenlik-widget.local");
            ThemeSync.Attach(this, c, null);   // Widget Paketi: shared theme (theme.json)
            Harden.OnDisplayChange(this, delegate { if (FsStable.FullscreenActive()) return; if (!grabTimer.Enabled) { ApplyBounds(CurCss()); SendToBottom(); } });   // fsfix
            c.NewWindowRequested += delegate (object s, CoreWebView2NewWindowRequestedEventArgs e) { e.Handled = true; };
            c.WebMessageReceived += delegate (object s, CoreWebView2WebMessageReceivedEventArgs e) { string m = null; try { m = e.TryGetWebMessageAsString(); } catch { } if (m != null) OnMessage(m); };
            c.Navigate("https://guvenlik-widget.local/index.html");
        }
        catch (Exception ex) { LogErr("initweb", ex); }
    }
}

static class Program
{
    [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
    [STAThread]
    static int Main(string[] args)
    {
        if (args.Length > 0 && args[0] == "/maintain") return Maint.Run(Path.GetDirectoryName(Application.ExecutablePath));
        if (args.Length > 1 && args[0] == "/vaulttest") return Vault.SelfTest(args[1]);
        Harden.Install("GuvenlikWidget", args);
        bool created;
        using (Mutex mtx = new Mutex(true, "Local\\GuvenlikWidget_WidgetPaketi_SingleInstance", out created))
        {
            if (!created) return 0; if (!WebView2Check.Ok()) return 0;
            try { SetProcessDPIAware(); } catch { }
            Application.EnableVisualStyles();
            Application.Run(new WidgetForm(Path.GetDirectoryName(Application.ExecutablePath)));
        }
        return 0;
    }
}
