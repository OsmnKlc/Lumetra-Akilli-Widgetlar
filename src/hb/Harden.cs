// Harden.cs - common robustness helper for the Widget Paketi widgets (crash log, nav lock, WebView2 recovery, display/resume re-place)
using System;
using System.IO;
using System.Diagnostics;
using System.Threading;
using System.Windows.Forms;
#if !NOWV2
using Microsoft.Web.WebView2.Core;
#endif

static class Harden
{
    static string logPath;
    static string name;
    static int crashes;

    public static string Dir { get { return Path.GetDirectoryName(Application.ExecutablePath); } }

    // Call first thing in Main (before any window / mutex).
    public static void Install(string appName, string[] args)
    {
        name = appName;
        try { logPath = Path.Combine(Dir, "crash.log"); } catch { }
        try { Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException); } catch { }
        Application.ThreadException += delegate(object s, ThreadExceptionEventArgs e)
        {
            Log("ui", e.Exception);
            // keep running; if exceptions storm, restart cleanly
            if (Interlocked.Increment(ref crashes) > 20) Restart("too many ui exceptions");
        };
        AppDomain.CurrentDomain.UnhandledException += delegate(object s, UnhandledExceptionEventArgs e)
        {
            Log("fatal", e.ExceptionObject as Exception);
        };
        if (args != null) foreach (string a in args)
            if (string.Equals(a, "/restart", StringComparison.OrdinalIgnoreCase)) Thread.Sleep(2500);
    }

    public static void Log(string where, Exception ex)
    {
        Log(where + ": " + (ex == null ? "?" : ex.GetType().Name + ": " + ex.Message + " @ " + Short(ex.StackTrace)));
    }
    public static void Log(string msg)
    {
        try
        {
            if (logPath == null) return;
            FileInfo fi = new FileInfo(logPath);
            if (fi.Exists && fi.Length > 256 * 1024)
            {
                string old = logPath + ".1";
                try { if (File.Exists(old)) File.Delete(old); File.Move(logPath, old); } catch { }
            }
            File.AppendAllText(logPath, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " [" + name + "] " + msg + Environment.NewLine);
        }
        catch { } // disk full etc. - never throw from logging
    }
    static string Short(string st)
    {
        if (string.IsNullOrEmpty(st)) return "";
        st = st.Replace("\r", "").Replace("\n", " | ");
        return st.Length > 600 ? st.Substring(0, 600) : st;
    }

    static int restarting;
    public static void Restart(string why)
    {
        if (Interlocked.Exchange(ref restarting, 1) == 1) return;
        Log("restart: " + why);
        try
        {
            ProcessStartInfo psi = new ProcessStartInfo(Application.ExecutablePath, "/restart");
            psi.UseShellExecute = false; psi.WorkingDirectory = Dir;
            Process.Start(psi);
        }
        catch (Exception ex) { Log("restart-fail", ex); }
        Environment.Exit(3);
    }

    // Re-place the window after resolution/DPI change, monitor wake, or resume from sleep.
    public static void OnDisplayChange(Control owner, Action replace)
    {
        EventHandler h = null;
        Microsoft.Win32.PowerModeChangedEventHandler p = null;
        h = delegate { Later(owner, replace, 800); };
        p = delegate(object s, Microsoft.Win32.PowerModeChangedEventArgs e) { if (e.Mode == Microsoft.Win32.PowerModes.Resume) Later(owner, replace, 2500); };
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += h;
        Microsoft.Win32.SystemEvents.PowerModeChanged += p;
        owner.Disposed += delegate
        {
            try { Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= h; Microsoft.Win32.SystemEvents.PowerModeChanged -= p; } catch { }
        };
    }
    static void Later(Control owner, Action a, int ms)
    {
        try
        {
            if (owner.IsDisposed || !owner.IsHandleCreated) return;
            owner.BeginInvoke((MethodInvoker)delegate
            {
                System.Windows.Forms.Timer t = new System.Windows.Forms.Timer(); t.Interval = ms;
                t.Tick += delegate { t.Stop(); t.Dispose(); try { a(); } catch (Exception ex) { Log("replace", ex); } };
                t.Start();
            });
        }
        catch { }
    }

#if !NOWV2
    // Lock navigation to our virtual host and recover from WebView2 process failures.
    public static void Web(CoreWebView2 c, Action reloadUi, params string[] hosts)
    {
        c.NavigationStarting += delegate(object s, CoreWebView2NavigationStartingEventArgs e)
        {
            string u = e.Uri ?? "";
            foreach (string h in hosts) if (u.StartsWith("https://" + h + "/", StringComparison.OrdinalIgnoreCase)) return;
            if (u == "about:blank" || u.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) return;
            e.Cancel = true; Log("blocked nav: " + (u.Length > 200 ? u.Substring(0, 200) : u));
        };
        c.ProcessFailed += delegate(object s, CoreWebView2ProcessFailedEventArgs e)
        {
            Log("webview process failed: " + e.ProcessFailedKind);
            try
            {
                if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.RenderProcessExited ||
                    e.ProcessFailedKind == CoreWebView2ProcessFailedKind.RenderProcessUnresponsive ||
                    e.ProcessFailedKind == CoreWebView2ProcessFailedKind.FrameRenderProcessExited)
                {
                    if (reloadUi != null) reloadUi(); else c.Reload();
                }
                else if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.BrowserProcessExited)
                {
                    Restart("webview browser process exited");
                }
            }
            catch (Exception ex) { Log("pf", ex); Restart("webview recovery failed"); }
        };
    }
#endif
}

static class WebLink
{
    // Opens only http(s) links, in the default browser. Quotes/newlines rejected.
    public static void Open(string url)
    {
        if (string.IsNullOrEmpty(url)) return;
        if (!(url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("http://", StringComparison.OrdinalIgnoreCase))) return;
        if (url.IndexOfAny(new char[] { '"', '\r', '\n', '\0' }) >= 0) return;
        try { ProcessStartInfo d = new ProcessStartInfo(url); d.UseShellExecute = true; Process.Start(d); } catch { }
    }
}


// WebClient with a short timeout so offline / slow APIs never leave threads hanging for 100 s
class TWebClient : System.Net.WebClient
{
    public int TimeoutMs = 9000;
    protected override System.Net.WebRequest GetWebRequest(Uri address)
    {
        System.Net.WebRequest r = base.GetWebRequest(address);
        if (r != null) r.Timeout = TimeoutMs;
        System.Net.HttpWebRequest h = r as System.Net.HttpWebRequest; if (h != null) h.ReadWriteTimeout = TimeoutMs;
        return r;
    }
}


// WebView2Check: a missing Edge WebView2 Runtime would leave an empty window, so say so once and open the download page.
static class WebView2Check
{
    public const string Url = "https://go.microsoft.com/fwlink/p/?LinkId=2124703";
    public static bool Ok()
    {
#if !NOWV2
        try { string v = CoreWebView2Environment.GetAvailableBrowserVersionString(); if (!string.IsNullOrEmpty(v)) return true; } catch { }
        try
        {
            if (MessageBox.Show("Bu widget için Microsoft Edge WebView2 Runtime gerekli ama bu bilgisayarda bulunamadı.\n\nİndirme sayfası açılsın mı? Kurduktan sonra widget'ı yeniden başlatın.",
                "WebView2 gerekli", MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes)
                Process.Start(new ProcessStartInfo(Url) { UseShellExecute = true });
        }
        catch { }
        return false;
#else
        return true;
#endif
    }
}
