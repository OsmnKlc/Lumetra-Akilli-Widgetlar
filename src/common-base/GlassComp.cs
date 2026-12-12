using System;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;

// Per-pixel transparent WebView2 hosting (DirectComposition) + click fix, copied from WindyWidget.
// The host form must use WS_EX_NOREDIRECTIONBITMAP and forward mouse messages via HandleMouse / HandleLeave.
class GlassComp
{
    [DllImport("dcomp.dll")] static extern int DCompositionCreateDevice2(IntPtr renderingDevice, ref Guid iid, out IntPtr dev);
    delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc cb, IntPtr l);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder sb, int n);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsWindow(IntPtr h);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint f);
    [DllImport("user32.dll")] static extern bool TrackMouseEvent(ref TRACKMOUSEEVENT t);
    [DllImport("user32.dll")] static extern IntPtr SetCursor(IntPtr c);
    [DllImport("user32.dll")] static extern IntPtr LoadCursor(IntPtr inst, int id);
    [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr wp, IntPtr lp);
    [DllImport("user32.dll")] static extern IntPtr GetParent(IntPtr h);
    [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr p, EnumProc cb, IntPtr l);

    [StructLayout(LayoutKind.Sequential)] struct RECT { public int L, T, R, B; }
    [StructLayout(LayoutKind.Sequential)] struct TRACKMOUSEEVENT { public int cbSize; public int dwFlags; public IntPtr hwndTrack; public int dwHoverTime; }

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

    public const int ShadowPad = 8; // css px transparent margin around the glass (shadow room)

    readonly Form form;
    public CoreWebView2CompositionController comp;
    IDCompositionDevice dcDevice; IDCompositionTarget dcTarget; IDCompositionVisual dcVisual;
    bool tracking;
    public Point lastClientPt;
    IntPtr popupWnd;
    static readonly uint myPid = (uint)Process.GetCurrentProcess().Id;

    public GlassComp(Form f) { form = f; }
    public CoreWebView2 Core { get { return comp == null ? null : comp.CoreWebView2; } }
    public double ZoomFactor { get { return comp == null ? 1 : comp.ZoomFactor; } set { try { if (comp != null) comp.ZoomFactor = value; } catch { } } }

    public async System.Threading.Tasks.Task<CoreWebView2> InitAsync(string dataDir)
    {
        CoreWebView2Environment env = await CoreWebView2Environment.CreateAsync(null, dataDir, null);
        comp = await env.CreateCoreWebView2CompositionControllerAsync(form.Handle);
        comp.DefaultBackgroundColor = Color.Transparent;
        Guid iidDev = new Guid("C37EA93A-E7AA-450D-B16F-9746CB0407F3");
        IntPtr devPtr;
        int hr = DCompositionCreateDevice2(IntPtr.Zero, ref iidDev, out devPtr);
        if (hr != 0) throw new InvalidOperationException("DComp device 0x" + hr.ToString("X"));
        dcDevice = (IDCompositionDevice)Marshal.GetObjectForIUnknown(devPtr);
        Marshal.Release(devPtr);
        hr = dcDevice.CreateTargetForHwnd(form.Handle, true, out dcTarget);
        if (hr != 0) throw new InvalidOperationException("DComp target 0x" + hr.ToString("X"));
        hr = dcDevice.CreateVisual(out dcVisual);
        if (hr != 0) throw new InvalidOperationException("DComp visual 0x" + hr.ToString("X"));
        dcTarget.SetRoot(dcVisual);
        comp.RootVisualTarget = dcVisual;
        dcDevice.Commit();
        comp.CursorChanged += delegate
        {
            try { IntPtr cur = comp.Cursor; if (cur != IntPtr.Zero && form.ClientRectangle.Contains(form.PointToClient(Cursor.Position))) SetCursor(cur); } catch { }
        };
        SyncBounds();
        comp.IsVisible = true;
        return comp.CoreWebView2;
    }

    public void SyncBounds() { try { if (comp != null) comp.Bounds = new Rectangle(0, 0, form.ClientSize.Width, form.ClientSize.Height); } catch { } }
    public void ParentMoved() { try { if (comp != null) comp.NotifyParentWindowPositionChanged(); } catch { } }
    public void MoveFocus() { try { if (comp != null) comp.MoveFocus(CoreWebView2MoveFocusReason.Programmatic); } catch { } }

    void SendMouse(CoreWebView2MouseEventKind kind, CoreWebView2MouseEventVirtualKeys vk, uint data, Point pt)
    {
        try { if (comp != null) comp.SendMouseInput(kind, vk, data, pt); } catch { }
    }
    public void SendLeftUp() { SendMouse(CoreWebView2MouseEventKind.LeftButtonUp, CoreWebView2MouseEventVirtualKeys.None, 0, lastClientPt); }

    public bool HandleMouse(ref Message m)
    {
        if (comp == null) return false;
        long wp = m.WParam.ToInt64(), lp = m.LParam.ToInt64();
        int lx = (short)(lp & 0xFFFF), ly = (short)((lp >> 16) & 0xFFFF);
        Point pt;
        uint data = 0;
        if (m.Msg == 0x020A || m.Msg == 0x020E)
        {
            pt = form.PointToClient(new Point(lx, ly));
            data = (uint)(int)(short)((wp >> 16) & 0xFFFF);
        }
        else
        {
            pt = new Point(lx, ly);
            if (m.Msg == 0x020B || m.Msg == 0x020C || m.Msg == 0x020D) data = (uint)((wp >> 16) & 0xFFFF);
        }
        CoreWebView2MouseEventVirtualKeys vk = (CoreWebView2MouseEventVirtualKeys)(int)(wp & 0xFFFF);
        lastClientPt = pt;
        if (m.Msg == 0x0200) CancelLeave();
        if (m.Msg == 0x0200 && !tracking)
        {
            TRACKMOUSEEVENT t = new TRACKMOUSEEVENT();
            t.cbSize = Marshal.SizeOf(typeof(TRACKMOUSEEVENT)); t.dwFlags = 2; t.hwndTrack = form.Handle;
            if (TrackMouseEvent(ref t)) tracking = true;
        }
        if (m.Msg == 0x0201 || m.Msg == 0x0204 || m.Msg == 0x0207) form.Capture = true;
        SendMouse((CoreWebView2MouseEventKind)m.Msg, vk, data, pt);
        if ((m.Msg == 0x0202 || m.Msg == 0x0205 || m.Msg == 0x0208) && (wp & 0x13) == 0) form.Capture = false;
        return true;
    }
    // Leave is forwarded to the page 300 ms late; if the mouse comes back within 300 ms (e.g. another widget's
    // window briefly slid over this one) the leave is cancelled, so hover states don't flicker.
    System.Windows.Forms.Timer leaveTimer;
    public void HandleLeave()
    {
        tracking = false;
        if (leaveTimer == null)
        {
            leaveTimer = new System.Windows.Forms.Timer(); leaveTimer.Interval = 300;
            leaveTimer.Tick += delegate { leaveTimer.Stop(); SendMouse(CoreWebView2MouseEventKind.Leave, CoreWebView2MouseEventVirtualKeys.None, 0, Point.Empty); };
        }
        leaveTimer.Stop(); leaveTimer.Start();
    }
    void CancelLeave() { if (leaveTimer != null) leaveTimer.Stop(); }
    public bool HandleSetCursor(ref Message m)
    {
        if (m.Msg == 0x0020 && comp != null && (m.LParam.ToInt64() & 0xFFFF) == 1)
        {
            IntPtr c = IntPtr.Zero;
            try { c = comp.Cursor; } catch { }
            SetCursor(c != IntPtr.Zero ? c : LoadCursor(IntPtr.Zero, 32512));
            m.Result = (IntPtr)1;
            return true;
        }
        return false;
    }

    // Keyboard: in visual-hosting mode the Chromium input window is the parked top-level popup.
    // Forward key messages to its Chrome_RenderWidgetHostHWND child so text fields keep working.
    public bool HandleKey(ref Message m)
    {
        if (m.Msg < 0x0100 || m.Msg > 0x0109) return false;
        IntPtr target = FindRenderWidget();
        if (target == IntPtr.Zero) return false;
        SendMessage(target, m.Msg, m.WParam, m.LParam);
        m.Result = IntPtr.Zero;
        return true;
    }
    IntPtr renderWnd;
    IntPtr FindRenderWidget()
    {
        if (renderWnd != IntPtr.Zero && IsWindow(renderWnd)) return renderWnd;
        renderWnd = IntPtr.Zero;
        if (!IsPopupCandidate(popupWnd, false)) return IntPtr.Zero;
        EnumChildWindows(popupWnd, delegate (IntPtr h, IntPtr l)
        {
            StringBuilder sb = new StringBuilder(64); GetClassName(h, sb, 64);
            if (sb.ToString() == "Chrome_RenderWidgetHostHWND") { renderWnd = h; return false; }
            return true;
        }, IntPtr.Zero);
        return renderWnd;
    }

    bool IsPopupCandidate(IntPtr h, bool checkRect)
    {
        if (h == IntPtr.Zero || !IsWindow(h)) return false;
        uint pid; GetWindowThreadProcessId(h, out pid);
        if (pid == myPid) return false;
        StringBuilder sb = new StringBuilder(64);
        GetClassName(h, sb, 64);
        if (sb.ToString() != "Chrome_WidgetWin_1" || !IsWindowVisible(h)) return false;
        if (!checkRect) return true;
        RECT r; if (!GetWindowRect(h, out r)) return false;
        Rectangle b = form.Bounds;
        return Math.Abs(r.L - b.Left) <= 2 && Math.Abs(r.T - b.Top) <= 2 && Math.Abs((r.R - r.L) - b.Width) <= 2 && Math.Abs((r.B - r.T) - b.Height) <= 2;
    }

    // Keep the Chromium popup directly BELOW the form: the form (transparent) gets the mouse and forwards it.
    public void PlacePopupBelow()
    {
        try
        {
            if (!form.IsHandleCreated) return;
            if (!IsPopupCandidate(popupWnd, false))
            {
                popupWnd = IntPtr.Zero; renderWnd = IntPtr.Zero;
                EnumWindows(delegate (IntPtr h, IntPtr l)
                {
                    if (IsPopupCandidate(h, true)) { popupWnd = h; return false; }
                    return true;
                }, IntPtr.Zero);
            }
            if (popupWnd == IntPtr.Zero) return;
            if (GetWindow(form.Handle, 2) == popupWnd) return; // GW_HWNDNEXT
            SetWindowPos(popupWnd, form.Handle, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);
        }
        catch { }
    }
}
