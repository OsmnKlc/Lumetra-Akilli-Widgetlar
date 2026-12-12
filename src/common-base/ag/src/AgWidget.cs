// AgWidget - compact network / modem desktop widget (Windows 10/11). Portable: no user paths, SSIDs or IPs are hardcoded.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

// ---------------------------------------------------------------- settings
class Prefs
{
    public int x = int.MinValue, y = int.MinValue, w = 272;
    public int b = 0; public string a = "";   // posfix: compact card bottom + anchor corner (tl/tr/bl/br) from the user's drop
    public bool expanded = false; public string tab = "durum";
    public string target = "google", customHost = "";
    public bool newDev = true, autoGame = false, dlShut = false;
    public string mode = "";              // "", "game", "dl"
    public bool modeAuto = false;         // mode was switched on by the game detector
    public List<string> relaunch = new List<string>(); // "exe|args" to restart when the mode ends
    public bool wuPaused = false;
    public List<string> knownMacs = new List<string>();
    public bool devBaseline = false;
    public List<string> blocked = new List<string>();    // exe paths blocked by firewall
    public Dictionary<string, int> limits = new Dictionary<string, int>(); // exe path -> kbit/s
    public long lastUpTicks = 0;
    public Dictionary<string, string> names = new Dictionary<string, string>();   // MAC -> name given by the user
    public bool autoWifi = true; public int autoTh = 40, autoGap = 15;            // auto switch: below autoTh %, other network at least autoGap better
    public Dictionary<string, string> netRole = new Dictionary<string, string>(); // SSID -> "modem" / "router" (learned)
    public List<Dictionary<string, object>> rooms = new List<Dictionary<string, object>>();
    public string modemHost = "";
    public bool tplBad = false;                                                   // router rejected the saved router password: never retried automatically
    public List<string> tplResv = new List<string>();                             // MACs whose DHCP reservation this widget created
    public int tplDown = 0, tplUp = 0, tplGuestKbps = 0;                          // WAN totals (kbit/s) for router Bandwidth Control
    public Dictionary<string, int> tplLimits = new Dictionary<string, int>();    // MAC -> limit kbit/s set by the widget
}

class History
{
    public List<Dictionary<string, object>> outs = new List<Dictionary<string, object>>();
    public List<Dictionary<string, object>> tests = new List<Dictionary<string, object>>();
}

// ---------------------------------------------------------------- modem ZCFG web API (RSA + AES-256-CBC session, like the modem's own web UI)
class ModemApi
{
    public string Host, User, Pass;
    byte[] aes; public string SessionKey; CookieContainer cookies = new CookieContainer();
    JavaScriptSerializer js = new JavaScriptSerializer();
    public string LastError = ""; public bool AuthFailed;
    public ModemApi(string host, string user, string pass) { Host = host; User = user; Pass = pass; js.MaxJsonLength = 16 * 1024 * 1024; }
    string Base { get { return "http://" + Host; } }

    string Http(string method, string path, string body, Dictionary<string, string> headers, int timeoutMs, out int status)
    {
        status = 0;
        HttpWebRequest r = (HttpWebRequest)WebRequest.Create(Base + path);
        r.Method = method; r.Timeout = timeoutMs; r.ReadWriteTimeout = timeoutMs; r.CookieContainer = cookies; r.Proxy = null; r.KeepAlive = false;
        r.UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AgWidget"; r.Accept = "application/json, text/plain, */*";
        r.Headers["X-Requested-With"] = "XMLHttpRequest";
        if (headers != null) foreach (KeyValuePair<string, string> h in headers) r.Headers[h.Key] = h.Value;
        if (body != null)
        {
            byte[] b = Encoding.UTF8.GetBytes(body); r.ContentType = "application/json"; r.ContentLength = b.Length;
            using (Stream s = r.GetRequestStream()) s.Write(b, 0, b.Length);
        }
        else if (method == "POST") r.ContentLength = 0;
        HttpWebResponse resp;
        try { resp = (HttpWebResponse)r.GetResponse(); }
        catch (WebException ex) { resp = ex.Response as HttpWebResponse; if (resp == null) throw; }
        using (resp)
        {
            status = (int)resp.StatusCode;
            using (StreamReader sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8)) return sr.ReadToEnd();
        }
    }

    // --- crypto helpers
    static byte[] Rand(int n) { byte[] b = new byte[n]; using (RandomNumberGenerator g = RandomNumberGenerator.Create()) g.GetBytes(b); return b; }
    static byte[] AesCbc(byte[] key, byte[] iv16, byte[] data, bool enc)
    {
        using (AesCryptoServiceProvider a = new AesCryptoServiceProvider())
        {
            a.Key = key; a.IV = iv16; a.Mode = CipherMode.CBC; a.Padding = PaddingMode.PKCS7;
            using (ICryptoTransform t = enc ? a.CreateEncryptor() : a.CreateDecryptor()) return t.TransformFinalBlock(data, 0, data.Length);
        }
    }
    static byte[] First16(byte[] b) { byte[] r = new byte[16]; Array.Copy(b, r, 16); return r; }
    // minimal DER reader for SubjectPublicKeyInfo -> RSA modulus/exponent
    static int DerLen(byte[] d, ref int i) { int l = d[i++]; if ((l & 0x80) == 0) return l; int n = l & 0x7F; l = 0; for (int k = 0; k < n; k++) l = (l << 8) | d[i++]; return l; }
    static byte[] DerInt(byte[] d, ref int i) { if (d[i++] != 0x02) throw new Exception("DER int"); int l = DerLen(d, ref i); byte[] v = new byte[l]; Array.Copy(d, i, v, 0, l); i += l; int z = 0; while (z < v.Length - 1 && v[z] == 0) z++; return v.Skip(z).ToArray(); }
    static RSAParameters ParsePem(string pem)
    {
        string b64 = Regex.Replace(pem, "-----[^-]+-----", "").Replace("\\n", "").Replace("\\/", "/"); b64 = Regex.Replace(b64, "\\s", "");
        byte[] d = Convert.FromBase64String(b64); int i = 0;
        if (d[i++] != 0x30) throw new Exception("DER seq"); DerLen(d, ref i);
        if (d[i] == 0x30) { i++; int al = DerLen(d, ref i); i += al; // AlgorithmIdentifier
            if (d[i++] != 0x03) throw new Exception("DER bitstring"); DerLen(d, ref i); i++; // unused bits
            if (d[i++] != 0x30) throw new Exception("DER rsa seq"); DerLen(d, ref i); }
        RSAParameters p = new RSAParameters(); p.Modulus = DerInt(d, ref i); p.Exponent = DerInt(d, ref i); return p;
    }

    string Decrypt(string raw)
    {
        try
        {
            Dictionary<string, object> o = js.Deserialize<Dictionary<string, object>>(raw);
            if (o != null && o.ContainsKey("content") && o.ContainsKey("iv") && aes != null)
            {
                byte[] iv = Convert.FromBase64String(Convert.ToString(o["iv"]));
                return Encoding.UTF8.GetString(AesCbc(aes, First16(iv), Convert.FromBase64String(Convert.ToString(o["content"])), false));
            }
        }
        catch { }
        return raw;
    }

    public bool Login()
    {
        LastError = "";
        int st;
        string pk = Http("GET", "/getRSAPublickKey", null, null, 6000, out st);
        Dictionary<string, object> pj = js.Deserialize<Dictionary<string, object>>(pk);
        string pem = pj != null && pj.ContainsKey("RSAPublicKey") ? Convert.ToString(pj["RSAPublicKey"]) : "";
        Dictionary<string, object> login = new Dictionary<string, object>();
        login["Input_Account"] = User; login["Input_Passwd"] = Convert.ToBase64String(Encoding.UTF8.GetBytes(Pass ?? ""));
        login["RememberPassword"] = 0; login["SHA512_password"] = false;
        string body;
        if (pem.Length > 0 && pem != "None")
        {
            aes = Rand(32); byte[] iv = Rand(32);
            byte[] content = AesCbc(aes, First16(iv), Encoding.UTF8.GetBytes(js.Serialize(login)), true);
            byte[] key;
            using (RSACryptoServiceProvider rsa = new RSACryptoServiceProvider()) { rsa.ImportParameters(ParsePem(pem)); key = rsa.Encrypt(Encoding.ASCII.GetBytes(Convert.ToBase64String(aes)), false); }
            Dictionary<string, object> req = new Dictionary<string, object>();
            req["content"] = Convert.ToBase64String(content); req["iv"] = Convert.ToBase64String(iv); req["key"] = Convert.ToBase64String(key);
            body = js.Serialize(req);
        }
        else { aes = null; body = js.Serialize(login); }
        string resp = Decrypt(Http("POST", "/UserLogin", body, null, 10000, out st));
        Dictionary<string, object> r = null; try { r = js.Deserialize<Dictionary<string, object>>(resp); } catch { }
        string result = r != null && r.ContainsKey("result") ? Convert.ToString(r["result"]) : "";
        if (r != null && r.ContainsKey("sessionkey") && (result == "" || result == "ZCFG_SUCCESS"))
        { SessionKey = Convert.ToString(r["sessionkey"]); AuthFailed = false; return true; }
        SessionKey = null;
        string msg = r != null && r.ContainsKey("ReplyMsg") ? Convert.ToString(r["ReplyMsg"]) : "";
        if (st == 401 || result.IndexOf("Invalid", StringComparison.OrdinalIgnoreCase) >= 0 || result.IndexOf("fail", StringComparison.OrdinalIgnoreCase) >= 0 || msg.Length > 0)
        { AuthFailed = true; LastError = "Kullanıcı adı veya şifre yanlış" + (msg.Length > 0 ? " (" + msg + ")" : ""); }
        else LastError = "Modem yanıtı anlaşılamadı (" + st + ")";
        return false;
    }

    public string Get(string pathAndQuery)
    {
        if (SessionKey == null && !Login()) return null;
        for (int attempt = 0; attempt < 2; attempt++)
        {
            int st; string sep = pathAndQuery.Contains("?") ? "&" : "?";
            Dictionary<string, string> h = new Dictionary<string, string>(); h["CSRFToken"] = SessionKey;
            string raw = Http("GET", pathAndQuery + sep + "sessionkey=" + Uri.EscapeDataString(SessionKey), null, h, 15000, out st);
            if ((st == 401 || st == 403) && attempt == 0) { SessionKey = null; if (!Login()) return null; continue; }
            if (st != 200) { LastError = "HTTP " + st; return null; }
            return Decrypt(raw);
        }
        return null;
    }

    // encrypted DAL write (POST add / PUT edit / DELETE with &Index=N), like the modem's own web UI
    public string Send(string method, string oid, object payload, string extraQuery)
    {
        if (SessionKey == null && !Login()) return null;
        for (int attempt = 0; attempt < 2; attempt++)
        {
            string body = null;
            if (payload != null)
            {
                string json = js.Serialize(payload);
                if (aes != null)
                {
                    byte[] iv = Rand(32); byte[] c = AesCbc(aes, First16(iv), Encoding.UTF8.GetBytes(json), true);
                    Dictionary<string, object> env = new Dictionary<string, object>(); env["content"] = Convert.ToBase64String(c); env["key"] = ""; env["iv"] = Convert.ToBase64String(iv);
                    body = js.Serialize(env);
                }
                else body = json;
            }
            Dictionary<string, string> h = new Dictionary<string, string>(); h["CSRFToken"] = SessionKey;
            int st; string raw = Http(method, "/cgi-bin/DAL?oid=" + oid + (extraQuery ?? "") + "&sessionkey=" + Uri.EscapeDataString(SessionKey), body, h, 15000, out st);
            if ((st == 401 || st == 403) && attempt == 0) { SessionKey = null; if (!Login()) return null; continue; }
            string d = Decrypt(raw);
            try { Dictionary<string, object> r = js.Deserialize<Dictionary<string, object>>(d); if (r != null && r.ContainsKey("sessionkey") && Convert.ToString(r["sessionkey"]).Length > 0) SessionKey = Convert.ToString(r["sessionkey"]); } catch { }
            if (st != 200 && st != 0) LastError = "HTTP " + st;
            return d;
        }
        return null;
    }

    public bool Reboot()
    {
        if (SessionKey == null && !Login()) return false;
        Dictionary<string, string> h = new Dictionary<string, string>(); h["CSRFToken"] = SessionKey;
        try { int st; Http("POST", "/cgi-bin/Reboot?sessionkey=" + Uri.EscapeDataString(SessionKey), null, h, 10000, out st); SessionKey = null; return st == 200 || st == 0; }
        catch (WebException) { SessionKey = null; return true; } // modem went down before answering
    }

#if TESTHOOKS
    // test only: fetch the modem's RSA key and build an encrypted login envelope without sending it
    public string ProbeKey()
    {
        int st; string pk = Http("GET", "/getRSAPublickKey", null, null, 6000, out st);
        Dictionary<string, object> pj = js.Deserialize<Dictionary<string, object>>(pk);
        string pem = Convert.ToString(pj["RSAPublicKey"]);
        RSAParameters p = ParsePem(pem); byte[] k = Rand(32);
        byte[] enc; using (RSACryptoServiceProvider rsa = new RSACryptoServiceProvider()) { rsa.ImportParameters(p); enc = rsa.Encrypt(Encoding.ASCII.GetBytes(Convert.ToBase64String(k)), false); }
        byte[] c = AesCbc(k, First16(Rand(32)), Encoding.UTF8.GetBytes("{\"t\":1}"), true);
        return "http=" + st + " modulusBits=" + (p.Modulus.Length * 8) + " rsaOut=" + enc.Length + " aesOut=" + c.Length;
    }
#endif
    public void Logout()
    {
        try { if (SessionKey != null) { int st; Http("GET", "/cgi-bin/UserLogout?sessionkey=" + Uri.EscapeDataString(SessionKey), null, null, 4000, out st); } } catch { }
        SessionKey = null;
    }

    public object Parse(string s) { try { return js.DeserializeObject(s); } catch { return null; } }
}

// ---------------------------------------------------------------- native helpers
static class Native
{
    [DllImport("kernel32.dll", SetLastError = true)] public static extern IntPtr OpenProcess(int access, bool inherit, int pid);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] public static extern bool QueryFullProcessImageName(IntPtr h, int flags, StringBuilder sb, ref int size);
    [DllImport("kernel32.dll")] public static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] public static extern uint QueryDosDevice(string dev, StringBuilder sb, int max);
    [DllImport("shell32.dll")] public static extern int SHQueryUserNotificationState(out int state);
    [DllImport("user32.dll")] public static extern int GetWindowLong(IntPtr h, int i);
    [DllImport("user32.dll")] public static extern int SetWindowLong(IntPtr h, int i, int v);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    public static string ProcPath(int pid)
    {
        IntPtr h = OpenProcess(0x1000, false, pid); if (h == IntPtr.Zero) return null;
        try { StringBuilder sb = new StringBuilder(1024); int n = sb.Capacity; return QueryFullProcessImageName(h, 0, sb, ref n) ? sb.ToString() : null; }
        finally { CloseHandle(h); }
    }
    static Dictionary<string, string> devMap;
    public static string DevicePathToDos(string p)
    {
        if (string.IsNullOrEmpty(p) || !p.StartsWith("\\device\\", StringComparison.OrdinalIgnoreCase)) return null;
        if (devMap == null)
        {
            devMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string d in Environment.GetLogicalDrives())
            {
                string l = d.TrimEnd('\\'); StringBuilder sb = new StringBuilder(512);
                if (QueryDosDevice(l, sb, 512) > 0) devMap[sb.ToString()] = l;
            }
        }
        foreach (KeyValuePair<string, string> kv in devMap)
            if (p.StartsWith(kv.Key + "\\", StringComparison.OrdinalIgnoreCase)) return kv.Value + p.Substring(kv.Key.Length);
        return null;
    }
}

// ---------------------------------------------------------------- main widget window
partial class WidgetForm : Form
{
    const int WM_MOUSEACTIVATE = 0x21, MA_NOACTIVATE = 3, WM_WINDOWPOSCHANGING = 0x46, VK_LBUTTON = 1, VK_RBUTTON = 2;
    const uint SWP_NOSIZE = 1, SWP_NOMOVE = 2, SWP_NOZORDER = 4, SWP_NOACTIVATE = 0x10;
    static readonly IntPtr HWND_BOTTOM = new IntPtr(1), HWND_TOPMOST = new IntPtr(-1), HWND_NOTOPMOST = new IntPtr(-2);
    const int MinW = 230, MaxW = 560;
    [StructLayout(LayoutKind.Sequential)] struct WINDOWPOS { public IntPtr hwnd, hwndInsertAfter; public int x, y, cx, cy; public uint flags; }
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint f);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vKey);
    [DllImport("user32.dll")] static extern bool ReleaseCapture();
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int val, int size);
    [DllImport("kernel32.dll")] static extern ulong GetTickCount64();

    GlassComp glass; string baseDir; Prefs prefs; History hist = new History();
    JavaScriptSerializer js = new JavaScriptSerializer();
    bool editMode, focusMode, ready, alertTop; string grabMode; Point grabStart; Rectangle grabBounds; int contentH = 120;
    System.Windows.Forms.Timer grabTimer, bottomTimer, tickTimer, alertTimer;
    readonly object lk = new object();
    volatile bool closing;
    string SettingsPath { get { return Path.Combine(baseDir, "settings.json"); } }
    string HistPath { get { return Path.Combine(baseDir, "history.json"); } }
    string ModemPath { get { return Path.Combine(baseDir, "modem.dat"); } }
    static readonly string WarpCli = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Cloudflare\\Cloudflare WARP\\warp-cli.exe");
    const string HelperTask = "AgWidgetHelper";

    // live state
    bool netUp = true; DateTime upSince; int failStreak, okStreak; DateTime downAt;
    List<int> pings = new List<int>(); int lastPing = -1;
    long lastRx = -1, lastTx = -1; double rateRx, rateTx; string primaryId; DateTime lastRateAt;
    // info state
    Dictionary<string, object> wifi = new Dictionary<string, object>();
    string extIp, extCity; long useToday = -1, useMonth = -1;
    List<Dictionary<string, object>> devs = new List<Dictionary<string, object>>(); string devSrc = "";
    Dictionary<string, object> line = new Dictionary<string, object>();
    string vpnState = ""; bool vpnBusy; bool hsBusy; string hsState = "", hsCap = "", hsSsid = ""; int hsClients;
    string dnsMode = ""; bool helperOk; string lastInfoJson = "";
    List<Dictionary<string, object>> apps = new List<Dictionary<string, object>>();
    // modem
    ModemApi modem; bool modemLogged; DateTime modemPauseUntil = DateTime.MinValue; long modemUptime;
    // shutdown-after-download
    bool dlArmed; DateTime dlQuietSince = DateTime.MinValue; bool shutdownPending;

    public WidgetForm(string dir)
    {
        baseDir = dir; js.MaxJsonLength = 16 * 1024 * 1024;
        glass = new GlassComp(this); // before any Bounds change (OnLocationChanged/OnSizeChanged)
        Text = "Ag Widget";
        FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; StartPosition = FormStartPosition.Manual;
        BackColor = Color.FromArgb(30, 37, 52);
        prefs = LoadPrefs(); LoadHist();
        if (prefs.x == int.MinValue) DefaultPos();
        Bounds = InflatePad(Fit(new Rectangle(prefs.x, prefs.y, prefs.w, contentH)));
        PlaceEnvelope();   // grow-fix
        upSince = DateTime.Now.AddMilliseconds(-(double)GetTickCount64());
        if (prefs.lastUpTicks > upSince.Ticks && prefs.lastUpTicks < DateTime.Now.Ticks) upSince = new DateTime(prefs.lastUpTicks);

        grabTimer = new System.Windows.Forms.Timer(); grabTimer.Interval = 12; grabTimer.Tick += delegate { GrabTick(); };
        BackColor = Color.Black; SetStyle(ControlStyles.Opaque | ControlStyles.AllPaintingInWmPaint, true);
        bottomTimer = new System.Windows.Forms.Timer(); bottomTimer.Interval = 1500; bottomTimer.Tick += delegate { if (!editMode && !focusMode && !alertTop) SendToBottom(); }; bottomTimer.Start();
        alertTimer = new System.Windows.Forms.Timer(); alertTimer.Tick += delegate { DropRaise(); };
        tickTimer = new System.Windows.Forms.Timer(); tickTimer.Interval = 1000; tickTimer.Tick += delegate { Tick(); }; tickTimer.Start();
        extTimer = new System.Windows.Forms.Timer(); extTimer.Interval = 2000; extTimer.Tick += delegate { ExtCheck(); }; extTimer.Start();
        ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; ServicePointManager.DefaultConnectionLimit = 32; ServicePointManager.Expect100Continue = false;
        LoadModem();
        Load += delegate { InitWeb(); };
        Shown += delegate { SendToBottom(); LayoutStart(); };
        FormClosing += delegate { closing = true; try { if (modem != null) modem.Logout(); } catch { } };
        StartWorkers();
    }

    // ---- cross-widget layout (overlap fix) ----
    WidgetLayout layout;
    void LayoutStart()
    {
        layout = new WidgetLayout(WidgetLayout.AG);
        layout.Pad = Pad;   // slots / clamping use the WINDOW rect (glass is Pad px inside)
        layout.Start(this, delegate { return WidgetGeo.ScreenCard(this, prefs.expanded ? DeflatePad(Bounds) : CompactGlass()); }, delegate { return prefs.expanded ? 1 : 0; },   // posfix: the visible card
            delegate { if (prefs.expanded) { prefs.expanded = false; PushCfg(); } },
            delegate (Rectangle g) { SetCompactCard(g); SavePrefs(); },   // posfix: only after a monitor change
            delegate { return grabTimer.Enabled || editMode; });
    }

    // ------------------------------------------------ placement: left of WindyWidget if present, otherwise top-right
    void DefaultPos()
    {
        // designer layout (clean install only): top-left glass at 16,16 in the placement area
        Rectangle wa = FsStable.PlacementArea(Rectangle.Empty);
        int w = prefs.w > 0 ? prefs.w : 272;
        Rectangle home = FsStable.DesignerHome("ag", wa, new Size(w, 1));
        prefs.x = home.X; prefs.y = home.Y;
    }

    protected override CreateParams CreateParams { get { CreateParams cp = base.CreateParams; cp.ExStyle |= 0x80 | 0x08000000 | 0x00200000; cp.ExStyle &= ~0x40000; return cp; } } // + NOREDIRECTIONBITMAP (per-pixel alpha)
    protected override bool ShowWithoutActivation { get { return true; } }
    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        // No DWM rounding/border/shadow: shape and soft edges come from the page (per-pixel alpha).
        try { int noRound = 1; DwmSetWindowAttribute(Handle, 33, ref noRound, 4); } catch { }
        try { int noBorder = unchecked((int)0xFFFFFFFE); DwmSetWindowAttribute(Handle, 34, ref noBorder, 4); } catch { }
        try { int ncOff = 1; DwmSetWindowAttribute(Handle, 2, ref ncOff, 4); } catch { }
    }
    static bool MouseHeld() { return (GetAsyncKeyState(VK_LBUTTON) & 0x8000) != 0 || (GetAsyncKeyState(VK_RBUTTON) & 0x8000) != 0; }
    void SendToBottom() { if (!IsHandleCreated || MouseHeld()) return; if (ZGuard.NeedBottom(Handle)) SetWindowPos(Handle, HWND_BOTTOM, 0, 0, 0, 0, SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE); glass.PlacePopupBelow(); }
    protected override void OnPaintBackground(PaintEventArgs e) { }
    protected override void OnPaint(PaintEventArgs e) { }
    protected override void OnSizeChanged(EventArgs e) { base.OnSizeChanged(e); if (glass != null) glass.SyncBounds(); }
    protected override void OnLocationChanged(EventArgs e) { try { base.OnLocationChanged(e); if (glass != null) glass.ParentMoved(); } catch (Exception ex) { try { Harden.Log("loc", ex); } catch { } } }   // fsfix: never crash on a location change

    // Shadow margin: the window is Pad px larger than the glass on every side (transparent), glass keeps its old place/size.
    int Pad { get { return (int)Math.Round(GlassComp.ShadowPad * DeviceDpi / 96.0); } }
    // zoom is relative to the glass width (window minus the two shadow margins)
    double Zoom { get { return Math.Max(0.5, (Width - 2 * Pad) / BaseW / (DeviceDpi / 96.0)); } }
    Rectangle InflatePad(Rectangle r) { int p = Pad; return new Rectangle(r.X - p, r.Y - p, r.Width + 2 * p, r.Height + 2 * p); }
    Rectangle DeflatePad(Rectangle r) { int p = Pad; return new Rectangle(r.X + p, r.Y + p, r.Width - 2 * p, r.Height - 2 * p); }
    protected override void WndProc(ref Message m)
    {
        if (FsStable.WndProc(this, ref m, editMode || (grabTimer != null && grabTimer.Enabled))) return;   // fsfix: fullscreen position lock + fade on hide/close
        if (m.Msg == WM_MOUSEACTIVATE && !focusMode && !alertTop) { m.Result = (IntPtr)MA_NOACTIVATE; return; }
        if ((m.Msg >= 0x0200 && m.Msg <= 0x020E) && glass.HandleMouse(ref m)) { m.Result = IntPtr.Zero; return; }
        if (m.Msg == 0x02A3) { glass.HandleLeave(); return; }
        if (glass.HandleSetCursor(ref m)) return;
        if (focusMode && glass.HandleKey(ref m)) return;
        if (m.Msg == WM_WINDOWPOSCHANGING && m.LParam != IntPtr.Zero && !editMode && !focusMode && !alertTop && !MouseHeld() && ZGuard.NeedBottom(Handle))
        {
            WINDOWPOS wp = (WINDOWPOS)Marshal.PtrToStructure(m.LParam, typeof(WINDOWPOS));
            if ((wp.flags & SWP_NOZORDER) == 0) { wp.hwndInsertAfter = HWND_BOTTOM; Marshal.StructureToPtr(wp, m.LParam, false); }
        }
        base.WndProc(ref m);
        FsStable.AfterMessage(this, ref m, editMode || (grabTimer != null && grabTimer.Enabled));
    }
    void SetNoActivate(bool on)
    {
        if (!IsHandleCreated) return; int ex = Native.GetWindowLong(Handle, -20);
        ex = on ? (ex | 0x08000000) : (ex & ~0x08000000); Native.SetWindowLong(Handle, -20, ex);
    }
    // Text inputs (modem password, custom ping host) need keyboard focus, which a no-activate window never gets.
    void SetFocusMode(bool on)
    {
        if (on == focusMode) return; focusMode = on;
        if (on) { SetNoActivate(false); SetWindowPos(Handle, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOSIZE | SWP_NOMOVE); Native.SetForegroundWindow(Handle); Activate(); try { glass.MoveFocus(); } catch { } }
        else { SetNoActivate(true); SetWindowPos(Handle, HWND_NOTOPMOST, 0, 0, 0, 0, SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE); SendToBottom(); }
    }
    void RaiseFor(int sec)
    {
        if (FsStable.FullscreenActive()) return;   // notif-fix: never lift the widget over a game
        alertTop = true; SetWindowPos(Handle, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE);
        alertTimer.Stop(); alertTimer.Interval = sec * 1000; alertTimer.Start();
    }
    void DropRaise()
    {
        alertTimer.Stop(); if (!alertTop) return; alertTop = false;
        if (!editMode && !focusMode) { SetWindowPos(Handle, HWND_NOTOPMOST, 0, 0, 0, 0, SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE); SendToBottom(); }
    }

    // ------------------------------------------------ prefs / history
    Prefs LoadPrefs()
    {
        try { if (File.Exists(SettingsPath)) { Prefs p = js.Deserialize<Prefs>(File.ReadAllText(SettingsPath)); if (p != null) return p; } } catch { }
        return new Prefs();
    }
    void SavePrefs()
    {
        try
        {
            if (InvokeRequired) { BeginInvoke((Action)SavePrefs); return; }
            Rectangle vr = CompactGlass(); prefs.x = vr.X; prefs.y = vr.Y; prefs.w = vr.Width; prefs.b = vr.Bottom;   // posfix: the visible compact card, no layout override
            string tmp = SettingsPath + ".tmp"; File.WriteAllText(tmp, js.Serialize(prefs));
            if (File.Exists(SettingsPath)) File.Replace(tmp, SettingsPath, null); else File.Move(tmp, SettingsPath);
        }
        catch (Exception ex) { LogErr("save", ex); }
    }
    void LoadHist() { try { if (File.Exists(HistPath)) { History h = js.Deserialize<History>(File.ReadAllText(HistPath)); if (h != null) hist = h; } } catch { } }
    void SaveHist()
    {
        lock (hist)
        {
            while (hist.outs.Count > 30) hist.outs.RemoveAt(hist.outs.Count - 1);
            while (hist.tests.Count > 20) hist.tests.RemoveAt(hist.tests.Count - 1);
            try { File.WriteAllText(HistPath, js.Serialize(hist)); } catch { }
        }
        Post("hist:" + js.Serialize(hist));
    }

    static Rectangle Fit(Rectangle r)
    {
        int w = Math.Max(MinW, Math.Min(MaxW, r.Width)); r = new Rectangle(r.X, r.Y, w, Math.Max(60, r.Height));
        Rectangle wa = FsStable.PlacementArea(r); bool vis = false;   // fsfix: stable area
        foreach (Screen sc in Screen.AllScreens) { Rectangle i = Rectangle.Intersect(r, FsStable.PlacementArea(sc.Bounds)); if (i.Width >= 100 && i.Height >= 40) vis = true; }
        if (!vis) { r.X = Math.Max(wa.Left, Math.Min(r.X, wa.Right - w)); r.Y = Math.Max(wa.Top, Math.Min(r.Y, wa.Bottom - r.Height)); }
        return r;
    }
    const double BaseW = 272.0;
    int contentCss = 120;
    void ApplyZoom() { try { if (glass != null && glass.Core != null) { double z = Zoom; if (Math.Abs(glass.ZoomFactor - z) > 0.001) glass.ZoomFactor = z; } } catch { } }
    // grow-fix: window = open-size envelope, never resized on expand/collapse. Page anchors the card at the top-left (CSS).
    int compactCss = 147, openCss = 0;
    double Z { get { return Zoom * (DeviceDpi / 96.0); } }
    int CompactGlassH() { int c = compactCss > 0 ? compactCss : contentCss; return (int)Math.Ceiling(c * Z); }
    void SetContentHeight(int css)
    {
        if (css < 40 || css > 1400) return;
        contentCss = css;
        if (prefs.expanded) openCss = Math.Max(openCss, css); else compactCss = css;
        if (grabTimer.Enabled) return;
        PlaceEnvelope();
    }
    // posfix: envelope shares the anchor corner with the compact card; it shrinks at the screen edge, never shifts
    Rectangle AreaNow() { return FsStable.PlacementArea(new Rectangle(prefs.x + 10, Math.Max(prefs.y, 0) + 10, 1, 1)); }
    string Anc(Rectangle wa)
    {
        string a = WidgetGeo.Norm(prefs.a);
        if (a != "") return a;
        a = WidgetGeo.AnchorFor(new Rectangle(prefs.x, prefs.y, DeflatePad(Bounds).Width, CompactGlassH()), wa);   // old settings: the top was fixed
        prefs.a = a; return a;
    }
    void PlaceEnvelope()
    {
        int env = Math.Max(Math.Max(openCss, compactCss), contentCss);
        contentH = (int)Math.Ceiling(env * Z);
        Rectangle wa = AreaNow();
        string a = Anc(wa);
        Rectangle card = WidgetGeo.Inside(CompactGlass(), wa);
        Rectangle e = WidgetGeo.Envelope(a, card, new Size(card.Width, wa.Height - 2 * FsStable.EdgeMargin), wa);
        Rectangle nb = InflatePad(e);
        if (nb != Bounds) Bounds = nb;
        prefs.x = card.X; prefs.y = card.Y; prefs.b = card.Bottom;
        SendGrowCfg();
    }
    Rectangle CompactGlass()
    {
        int ch = CompactGlassH(), w = DeflatePad(Bounds).Width;
        if (WidgetGeo.Bottom(WidgetGeo.Norm(prefs.a)) && prefs.b > 0) return new Rectangle(prefs.x, prefs.b - ch, w, ch);
        return new Rectangle(prefs.x, prefs.y, w, ch);
    }
    void SetCompactCard(Rectangle c)
    {
        prefs.a = WidgetGeo.AnchorFor(c, FsStable.PlacementArea(c));
        prefs.x = c.X; prefs.y = c.Y; prefs.b = c.Bottom;
        PlaceEnvelope();
    }
    void SendGrowCfg()
    {
        try
        {
            if (!ready) return;
            double pad = Math.Round(FsStable.CssPad(Zoom), 3);
            Post("grow:" + js.Serialize(new Dictionary<string, object> { { "anchor", Anc(AreaNow()) }, { "ch", compactCss }, { "pad", pad }, { "openMs", 260 }, { "closeMs", 200 } }));
            if (glass != null && glass.Core != null)
            {
                string px = pad.ToString(System.Globalization.CultureInfo.InvariantCulture);
                glass.Core.ExecuteScriptAsync("document.documentElement.style.setProperty('--grow-pad','" + px + "px')");
            }
        }
        catch { }
    }
    void SetEdit(bool on)
    {
        editMode = on;
        Post("edit:" + (on ? "1" : "0"));
        if (on) SetWindowPos(Handle, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE);
        else
        {
            grabTimer.Stop(); PlaceEnvelope(); SavePrefs();   // posfix: saved when leaving edit mode
            SetWindowPos(Handle, HWND_NOTOPMOST, 0, 0, 0, 0, SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE); SendToBottom();
        }
    }
    Rectangle grabCompact;
    void BeginGrab(string mode) { if (!editMode) return; ReleaseCapture(); grabMode = mode; grabStart = Cursor.Position; grabBounds = Bounds; grabCompact = prefs.expanded ? CompactGlass() : WidgetGeo.ScreenCard(this, CompactGlass()); grabTimer.Start(); }
    void GrabTick()
    {
        if ((GetAsyncKeyState(VK_LBUTTON) & 0x8000) == 0)
        {
            grabTimer.Stop();
            Point rp = Cursor.Position;
            if (grabMode == "move" && Math.Abs(rp.X - grabStart.X) < 5 && Math.Abs(rp.Y - grabStart.Y) < 5) { Bounds = grabBounds; SetEdit(false); return; }   // tap = done
            DropHere();
            return;
        }
        Point p = Cursor.Position; int dx = p.X - grabStart.X, dy = p.Y - grabStart.Y; Rectangle b = grabBounds;
        if (grabMode == "move") { Bounds = new Rectangle(b.X + dx, b.Y + dy, b.Width, Height); return; }
        int l = b.Left, r = b.Right;
        if (grabMode.IndexOf('l') >= 0) l += dx; else r += dx;
        int pd = Pad;
        if (r - l - 2 * pd < MinW) { if (grabMode.IndexOf('l') >= 0) l = r - MinW - 2 * pd; else r = l + MinW + 2 * pd; }
        if (r - l - 2 * pd > MaxW) { if (grabMode.IndexOf('l') >= 0) l = r - MaxW - 2 * pd; else r = l + MaxW + 2 * pd; }
        Rectangle nb = new Rectangle(l, b.Y, r - l, b.Height); if (nb != Bounds) { Bounds = nb; ApplyZoom(); }
    }
    void DropHere()
    {
        ApplyZoom();
        int dx = Left - grabBounds.X, dy = Top - grabBounds.Y, w = DeflatePad(Bounds).Width, ch = CompactGlassH();
        Rectangle c;
        if (grabMode == "move") c = new Rectangle(grabCompact.X + dx, grabCompact.Y + dy, grabCompact.Width, grabCompact.Height);
        else
        {
            bool bot = WidgetGeo.Bottom(Anc(AreaNow()));
            c = new Rectangle(Left + Pad, bot ? grabCompact.Bottom - ch : grabCompact.Y, w, ch);
        }
        string why; Rectangle fin = WidgetGeo.Drop(WidgetLayout.AG, c, grabCompact, FsStable.PlacementArea(c), out why);
        if (why == "blocked" && grabMode != "move") { Bounds = grabBounds; ApplyZoom(); fin = grabCompact; }
        Harden.Log("posfix drop ag at " + WidgetGeo.Fmt(c) + " -> " + WidgetGeo.Fmt(fin) + " " + why);
        if (fin.Width != DeflatePad(Bounds).Width) { Bounds = new Rectangle(Left, Top, fin.Width + 2 * Pad, Height); ApplyZoom(); }
        SetCompactCard(fin); SavePrefs();
    }

    // ------------------------------------------------ messaging
    void Post(string s)
    {
        if (closing) return;
        try
        {
            if (InvokeRequired) { BeginInvoke((Action)delegate { Post(s); }); return; }
            if (glass != null && glass.Core != null && ready) glass.Core.PostWebMessageAsString(s);
        }
        catch { }
    }
    void Toast(string s) { Post("toast:" + s); }
    void PushCfg()
    {
        Dictionary<string, object> c = new Dictionary<string, object>();
        c["expanded"] = prefs.expanded; c["tab"] = prefs.tab; c["target"] = prefs.target; c["customHost"] = prefs.customHost;
        c["newDev"] = prefs.newDev; c["autoGame"] = prefs.autoGame; c["dlShut"] = prefs.dlShut;
        c["autoWifi"] = prefs.autoWifi; c["autoTh"] = prefs.autoTh; c["autoGap"] = prefs.autoGap;
        Post("cfg:" + js.Serialize(c));
    }
    void Notify(string title, string text)
    {
#if TESTHOOKS
        if (quietNotify) { Trace("NOTIFY " + title + " | " + text); return; }
#endif
        try
        {
            if (InvokeRequired) { BeginInvoke((Action)delegate { Notify(title, text); }); return; }
            NotifyIcon ni = new NotifyIcon(); ni.Icon = SystemIcons.Information; ni.Text = "Ağ Widget"; ni.Visible = true;
            ni.ShowBalloonTip(8000, title, text, ToolTipIcon.Info);
            System.Windows.Forms.Timer t = new System.Windows.Forms.Timer(); t.Interval = 12000;
            t.Tick += delegate { t.Stop(); t.Dispose(); ni.Visible = false; ni.Dispose(); }; t.Start();
        }
        catch { }
    }
    void Trace(string t)
    {
#if TESTHOOKS
        try { lock (lk) File.AppendAllText(Path.Combine(baseDir, "trace.log"), DateTime.Now.ToString("HH:mm:ss.fff") + " " + t + "\r\n"); } catch { }
#endif
    }
    void LogErr(string where, Exception ex) { try { File.AppendAllText(Path.Combine(baseDir, "error.log"), DateTime.Now.ToString("s") + " " + where + ": " + ex.Message + "\r\n"); } catch { } }

    // ------------------------------------------------ process helpers
    static string Run(string file, string args, int timeoutMs)
    {
        int code; return Run(file, args, timeoutMs, out code);
    }
    static string Run(string file, string args, int timeoutMs, out int code)
    {
        code = -1;
        try
        {
            ProcessStartInfo psi = new ProcessStartInfo(file, args);
            psi.UseShellExecute = false; psi.CreateNoWindow = true; psi.RedirectStandardOutput = true; psi.RedirectStandardError = true;
            psi.StandardOutputEncoding = Encoding.UTF8; psi.WindowStyle = ProcessWindowStyle.Hidden;
            using (Process p = Process.Start(psi))
            {
                Task<string> o = p.StandardOutput.ReadToEndAsync(); Task<string> e = p.StandardError.ReadToEndAsync();
                if (!p.WaitForExit(timeoutMs)) { try { p.Kill(); } catch { } return ""; }
                code = p.ExitCode; return o.Result + e.Result;
            }
        }
        catch { return ""; }
    }
    static string RunOem(string file, string args, int timeoutMs)
    {
        try
        {
            ProcessStartInfo psi = new ProcessStartInfo(file, args);
            psi.UseShellExecute = false; psi.CreateNoWindow = true; psi.RedirectStandardOutput = true;
            psi.StandardOutputEncoding = Encoding.GetEncoding(System.Globalization.CultureInfo.CurrentCulture.TextInfo.OEMCodePage);
            using (Process p = Process.Start(psi))
            {
                Task<string> o = p.StandardOutput.ReadToEndAsync();
                if (!p.WaitForExit(timeoutMs)) { try { p.Kill(); } catch { } return ""; }
                return o.Result;
            }
        }
        catch { return ""; }
    }
    string PowerShell(string verb, int timeoutMs)
    {
        string ps1 = Path.Combine(baseDir, "winrt.ps1");
        return Run(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell\\v1.0\\powershell.exe"),
            "-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"" + ps1 + "\" " + verb, timeoutMs).Trim();
    }
    static void Launch(string cmdline)
    {
        try
        {
            string file, args; SplitCmd(cmdline, out file, out args);
            ProcessStartInfo psi = new ProcessStartInfo(file, args); psi.UseShellExecute = true; psi.WorkingDirectory = Path.GetDirectoryName(file);
            Process.Start(psi);
        }
        catch { }
    }
    static void SplitCmd(string c, out string file, out string args)
    {
        c = c.Trim();
        if (c.StartsWith("\"")) { int e = c.IndexOf('"', 1); file = c.Substring(1, e - 1); args = c.Substring(e + 1).Trim(); }
        else { int e = c.IndexOf(".exe", StringComparison.OrdinalIgnoreCase); if (e < 0) { file = c; args = ""; } else { file = c.Substring(0, e + 4); args = c.Substring(e + 4).Trim(); } }
    }

    // ------------------------------------------------ network basics
    static NetworkInterface Primary()
    {
        NetworkInterface best = null;
        try
        {
            foreach (NetworkInterface n in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (n.OperationalStatus != OperationalStatus.Up) continue;
                if (n.NetworkInterfaceType == NetworkInterfaceType.Loopback || n.NetworkInterfaceType == NetworkInterfaceType.Tunnel) continue;
                string d = (n.Description + " " + n.Name).ToLowerInvariant();
                if (d.Contains("cloudflare") || d.Contains("warp") || d.Contains("virtual") || d.Contains("vethernet") || d.Contains("hyper-v") || d.Contains("wintun") || d.Contains("tap-")) continue;
                IPInterfaceProperties p = n.GetIPProperties();
                bool gw = p.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any));
                if (!gw) continue;
                if (best == null || n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 && best.NetworkInterfaceType != NetworkInterfaceType.Ethernet) best = n;
                if (n.NetworkInterfaceType == NetworkInterfaceType.Ethernet && best.NetworkInterfaceType != NetworkInterfaceType.Ethernet) best = n;
            }
        }
        catch { }
        return best;
    }
    static string Gateway()
    {
        NetworkInterface n = Primary(); if (n == null) return null;
        foreach (GatewayIPAddressInformation g in n.GetIPProperties().GatewayAddresses)
            if (g.Address.AddressFamily == AddressFamily.InterNetwork) return g.Address.ToString();
        return null;
    }
    static IPAddress LocalIp(NetworkInterface n, out IPAddress mask)
    {
        mask = null;
        foreach (UnicastIPAddressInformation u in n.GetIPProperties().UnicastAddresses)
            if (u.Address.AddressFamily == AddressFamily.InterNetwork) { mask = u.IPv4Mask; return u.Address; }
        return null;
    }
    string PingHost()
    {
        switch (prefs.target)
        {
            case "cloudflare": return "1.1.1.1";
            case "modem": return Gateway() ?? "8.8.8.8";
            case "custom": return string.IsNullOrEmpty(prefs.customHost) ? "8.8.8.8" : prefs.customHost;
            default: return "8.8.8.8";
        }
    }
    static int PingOnce(string host, int timeout)
    {
        try { using (Ping p = new Ping()) { PingReply r = p.Send(host, timeout); return r.Status == IPStatus.Success ? (int)Math.Max(1, r.RoundtripTime) : -1; } }
        catch { return -1; }
    }

    void StartWorkers()
    {
        Thread t;
        t = new Thread(PingLoop); t.IsBackground = true; t.Start();
        t = new Thread(OutageLoop); t.IsBackground = true; t.Start();
        t = new Thread(InfoLoop); t.IsBackground = true; t.Start();
    }

    void PingLoop()
    {
        while (!closing)
        {
            DateTime st = DateTime.Now;
            int v = PingOnce(PingHost(), 1500);
            lock (pings) { pings.Add(v); while (pings.Count > 60) pings.RemoveAt(0); lastPing = v; }
            int ms = 1000 - (int)(DateTime.Now - st).TotalMilliseconds; if (ms > 0) Thread.Sleep(ms);
        }
    }

    // Internet counts as down only when both 1.1.1.1 and 8.8.8.8 fail three times in a row.
    void OutageLoop()
    {
        Thread.Sleep(3000);
        while (!closing)
        {
            bool ok = PingOnce("1.1.1.1", 1200) >= 0 || PingOnce("8.8.8.8", 1200) >= 0;
#if TESTHOOKS
            if (testDown) ok = false;
#endif
            if (!ok && switching) { Thread.Sleep(2000); continue; }
            if (ok) { okStreak++; failStreak = 0; } else { failStreak++; okStreak = 0; }
            if (netUp && failStreak >= 3)
            {
                netUp = false; downAt = DateTime.Now.AddSeconds(-6); upSince = downAt;
                Dictionary<string, object> o = new Dictionary<string, object>(); o["t"] = downAt.ToString("dd.MM HH:mm"); o["d"] = null; o["at"] = downAt.Ticks;
                lock (hist) hist.outs.Insert(0, o); SaveHist();
                Trace("DOWN");
            }
            else if (!netUp && okStreak >= 1)
            {
                netUp = true; int secs = (int)(DateTime.Now - downAt).TotalSeconds; upSince = DateTime.Now; prefs.lastUpTicks = upSince.Ticks; SavePrefs();
                lock (hist) if (hist.outs.Count > 0 && hist.outs[0]["d"] == null) hist.outs[0]["d"] = secs;
                SaveHist();
                Notify("İnternet geri geldi", "Kesinti " + Dur(secs) + " sürdü.");
                Toast("İnternet geri geldi · kesinti " + Dur(secs));
                lastExt = DateTime.MinValue; Trace("UP after " + secs);
            }
            if (!netUp && failStreak == 3) { Notify("İnternet kesildi", "Bağlantı geri gelince haber vereceğim."); }
            Thread.Sleep(2000);
        }
    }
    static string Dur(int s) { if (s >= 3600) return (s / 3600) + " sa " + (s % 3600 / 60) + " dk"; if (s >= 60) return (s / 60) + " dk " + (s % 60) + " sn"; return s + " sn"; }

    // Called every second on the UI thread.
    void Tick()
    {
        try
        {
            NetworkInterface n = Primary();
            if (n != null)
            {
                IPv4InterfaceStatistics s = n.GetIPv4Statistics(); long rx = s.BytesReceived, tx = s.BytesSent; DateTime now = DateTime.Now;
                if (n.Id == primaryId && lastRx >= 0)
                {
                    double dt = Math.Max(0.2, (now - lastRateAt).TotalSeconds);
                    rateRx = Math.Max(0, (rx - lastRx) / dt); rateTx = Math.Max(0, (tx - lastTx) / dt);
                }
                primaryId = n.Id; lastRx = rx; lastTx = tx; lastRateAt = now;
            }
            else { rateRx = rateTx = 0; }
            DlShutTick();
            if (!ready) return;
            Dictionary<string, object> l = new Dictionary<string, object>();
            l["up"] = netUp; l["since"] = (int)(DateTime.Now - upSince).TotalSeconds;
            l["dn"] = Rate(rateRx); l["upr"] = Rate(rateTx);
            List<int> pc; lock (pings) pc = new List<int>(pings);
            l["ping"] = lastPing; l["pings"] = pc;
            List<int> last = pc.Skip(Math.Max(0, pc.Count - 30)).ToList();
            if (last.Count >= 5)
            {
                l["loss"] = (int)Math.Round(100.0 * last.Count(v => v < 0) / last.Count);
                List<int> okv = last.Where(v => v >= 0).ToList(); double jit = 0;
                for (int i = 1; i < okv.Count; i++) jit += Math.Abs(okv[i] - okv[i - 1]);
                l["jitter"] = okv.Count > 1 ? (object)(int)Math.Round(jit / (okv.Count - 1)) : null;
            }
            l["game"] = prefs.mode == "game"; l["dl"] = prefs.mode == "dl"; l["vpnOn"] = vpnState == "Connected";
            Post("live:" + js.Serialize(l));
        }
        catch (Exception ex) { LogErr("tick", ex); }
    }
    static string Rate(double bps)
    {
        double mbit = bps * 8 / 1e6;
        if (mbit >= 10) return Math.Round(mbit).ToString() + " Mbps";
        if (mbit >= 1) return mbit.ToString("0.0").Replace('.', ',') + " Mbps";
        return Math.Round(bps * 8 / 1e3).ToString() + " Kbps";
    }

    // ------------------------------------------------ slower info loop
    DateTime lastWifi, lastExt, lastUse, lastVpn, lastHs, lastDns, lastDev, lastModem, lastGame, lastApps, lastHelper;
    volatile bool appsWanted, devWanted;
    void InfoLoop()
    {
        Thread.Sleep(1500);
        while (!closing)
        {
            DateTime now = DateTime.Now;
            try
            {
                if (now - lastHelper > TimeSpan.FromMinutes(2)) { lastHelper = now; int c; Run("schtasks.exe", "/query /tn " + HelperTask, 8000, out c); helperOk = c == 0; }
                if (now - lastWifi > TimeSpan.FromSeconds(5) && !switching) { lastWifi = now; ReadWifi(); AutoWifiTick(); }
                TplTick();
                if (modemHostFound == null && now - lastModemProbe > TimeSpan.FromMinutes(10)) ProbeModemHost();
                bool durumOpen = prefs.expanded && prefs.tab == "durum";
                if (!switching && durumOpen && !anyGame && now - lastScan > TimeSpan.FromSeconds(60)) { lastScan = now; Wlan.Scan(); lastNets = now.AddSeconds(-15); }
                if (!switching && now - lastNets > TimeSpan.FromSeconds(durumOpen ? 20 : 60)) BuildNets(false);
                if (now - lastDns > TimeSpan.FromSeconds(10)) { lastDns = now; ReadDns(); }
                if (now - lastVpn > TimeSpan.FromSeconds(vpnBusy ? 1 : 6)) { lastVpn = now; ReadVpn(); }
                if (now - lastGame > TimeSpan.FromSeconds(5)) { lastGame = now; GameTick(); }
                if (netUp && now - lastExt > TimeSpan.FromMinutes(10)) { lastExt = now; ReadExt(); }
                if (now - lastHs > TimeSpan.FromSeconds(hsBusy ? 2 : (prefs.expanded ? 20 : 60))) { lastHs = now; ReadHotspot(); }
                if (now - lastUse > TimeSpan.FromSeconds(60)) { lastUse = now; ReadUsage(); }
                if (appsWanted || (prefs.expanded && prefs.tab == "apps" && now - lastApps > TimeSpan.FromSeconds(60))) { appsWanted = false; lastApps = now; ReadApps(); }
                if (devWanted || now - lastDev > TimeSpan.FromMinutes(10)) { devWanted = false; lastDev = now; ScanDevices(); }
                if (modem != null && !modem.AuthFailed && now > modemPauseUntil && now - lastModem > TimeSpan.FromSeconds(60)) { lastModem = now; ReadModem(); }
                PushInfo(false);
            }
            catch (Exception ex) { LogErr("info", ex); }
            Thread.Sleep(1000);
        }
    }

    void PushInfo(bool force)
    {
        Dictionary<string, object> i = new Dictionary<string, object>();
        i["wifi"] = wifi; i["ip"] = extIp; i["city"] = extCity;
        Dictionary<string, object> u = new Dictionary<string, object>(); u["today"] = useToday; u["month"] = useMonth; i["use"] = u;
        lock (devs) i["devs"] = new List<Dictionary<string, object>>(devs); i["devSrc"] = devSrc;
        Dictionary<string, object> ln = new Dictionary<string, object>(line); i["line"] = ln;
        Dictionary<string, object> v = new Dictionary<string, object>(); v["installed"] = File.Exists(WarpCli); v["state"] = vpnState; v["busy"] = vpnBusy; i["vpn"] = v;
        Dictionary<string, object> h = new Dictionary<string, object>(); h["state"] = hsState; h["cap"] = hsCap; h["ssid"] = hsSsid; h["clients"] = hsClients; h["busy"] = hsBusy; i["hs"] = h;
        i["dns"] = dnsMode; i["helper"] = helperOk; i["modemLogged"] = modemLogged; i["modemSaved"] = File.Exists(ModemPath);
        // no supported modem answered on the gateway: the page shows one dim "not available" line, everything else keeps working
        i["modemNone"] = !modemLogged && ModemHost() == null && lastModemProbe != DateTime.MinValue;
        i["rules"] = prefs.blocked.Count + prefs.limits.Count;
        i["tpl"] = TplInfo(); i["nets"] = nets; i["switching"] = switching ? switchTarget : ""; i["modemHost"] = ModemHost();
        lock (prefs.rooms) i["rooms"] = prefs.rooms.ToList();
        string j = js.Serialize(i);
        if (!force && j == lastInfoJson) return; lastInfoJson = j;
        Post("info:" + j);
    }

    static string Field(string text, params string[] names)
    {
        foreach (string nm in names)
        {
            Match m = Regex.Match(text, "^\\s*" + Regex.Escape(nm) + "\\s*:\\s*(.*?)\\s*$", RegexOptions.Multiline | RegexOptions.IgnoreCase);
            if (m.Success) return m.Groups[1].Value;
        }
        return null;
    }
    void ReadWifi()
    {
        NetworkInterface n = Primary(); Dictionary<string, object> w = new Dictionary<string, object>();
        if (n != null && n.NetworkInterfaceType == NetworkInterfaceType.Ethernet) { w["wired"] = true; w["name"] = n.Description; wifi = w; return; }
        string o = RunOem("netsh.exe", "wlan show interfaces", 5000);
        string state = Field(o, "State", "Durum");
        string ssid = Field(o, "SSID");
        if (ssid != null && (state == null || state.IndexOf("connected", StringComparison.OrdinalIgnoreCase) >= 0 || state.IndexOf("bağlı", StringComparison.OrdinalIgnoreCase) >= 0) && state != null && state.IndexOf("disconnected", StringComparison.OrdinalIgnoreCase) < 0)
        {
            w["ssid"] = ssid;
            int sig; string ss = (Field(o, "Signal", "Sinyal") ?? "").Replace("%", "").Trim(); if (int.TryParse(ss, out sig)) w["sig"] = sig;
            string ch = Field(o, "Channel", "Kanal"); if (ch != null) w["ch"] = ch;
            string band = Field(o, "Band", "Bant");
            string radio = Field(o, "Radio type", "Radyo türü");
            if (band == null && ch != null) { int c; if (int.TryParse(ch, out c)) band = c > 14 ? "5 GHz" : "2,4 GHz"; }
            if (band != null) w["band"] = band.Replace("2.4", "2,4");
            if (radio != null) w["radio"] = radio;
            string rssi = Field(o, "Rssi"); if (rssi != null) w["rssi"] = rssi;
        }
        wifi = w;
    }
    void ReadDns()
    {
        NetworkInterface n = Primary(); if (n == null) { dnsMode = ""; return; }
        string ns = "";
        try
        {
            using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey("SYSTEM\\CurrentControlSet\\Services\\Tcpip\\Parameters\\Interfaces\\" + n.Id))
                if (k != null) ns = Convert.ToString(k.GetValue("NameServer", "")) ?? "";
        }
        catch { }
        if (ns.Trim() == "") dnsMode = "auto";
        else if (ns.Contains("1.1.1.1")) dnsMode = "cloudflare";
        else if (ns.Contains("8.8.8.8")) dnsMode = "google";
        else dnsMode = "custom";
    }
    void ReadVpn()
    {
        if (!File.Exists(WarpCli)) { vpnState = ""; return; }
        string o = Run(WarpCli, "status", 6000);
        Match m = Regex.Match(o, "Status update:\\s*(\\w+)");
        string st = m.Success ? m.Groups[1].Value : (o.Contains("Disconnected") ? "Disconnected" : vpnState);
        if (st != vpnState) { string old = vpnState; vpnState = st; if (old != "" && (st == "Connected" || st == "Disconnected")) { lastExt = DateTime.MinValue; } }
    }
    void ReadExt()
    {
        try
        {
            using (WebClient wc = new TWebClient())
            {
                wc.Encoding = Encoding.UTF8; wc.Proxy = null;
                string s = wc.DownloadString("http://ip-api.com/json/?fields=status,query,city,country&lang=tr");
                Dictionary<string, object> d = js.Deserialize<Dictionary<string, object>>(s);
                if (d != null && Convert.ToString(d["status"]) == "success") { extIp = Convert.ToString(d["query"]); extCity = Convert.ToString(d["city"]); if (vpnState == "Connected") extCity += " (WARP)"; }
            }
        }
        catch { lastExt = DateTime.Now.AddMinutes(-9); }
    }
    void ReadHotspot()
    {
        string o = PowerShell("tether status", 20000);
        try
        {
            Dictionary<string, object> d = js.Deserialize<Dictionary<string, object>>(o);
            if (d != null) { hsState = Convert.ToString(d["state"]); hsCap = Convert.ToString(d["cap"]); hsSsid = Convert.ToString(d["ssid"]); hsClients = Convert.ToInt32(d["clients"]); }
        }
        catch { }
    }
    void ReadUsage()
    {
        string o = PowerShell("usage", 30000);
        try { Dictionary<string, object> d = js.Deserialize<Dictionary<string, object>>(o); if (d != null) { useToday = Convert.ToInt64(d["today"]); useMonth = Convert.ToInt64(d["month"]); } }
        catch { }
    }
    void ReadApps()
    {
        string o = PowerShell("apps", 45000);
        List<Dictionary<string, object>> list = new List<Dictionary<string, object>>();
        try
        {
            object[] arr = js.DeserializeObject(o) as object[];
            if (arr != null)
                foreach (object x in arr)
                {
                    Dictionary<string, object> a = x as Dictionary<string, object>; if (a == null) continue;
                    string id = Convert.ToString(a["id"]); string path = Native.DevicePathToDos(id);
                    if (path == null && id.Length > 2 && id[1] == ':') path = id;
                    string name;
                    if (path != null)
                    {
                        name = Path.GetFileNameWithoutExtension(path);
                        try { FileVersionInfo fv = FileVersionInfo.GetVersionInfo(path); if (!string.IsNullOrEmpty(fv.FileDescription) && fv.FileDescription.Length < 40) name = fv.FileDescription; } catch { }
                        if (!path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) path = null;
                    }
                    else { name = id; int us = name.IndexOf('_'); if (us > 0) name = name.Substring(0, us); int dot = name.LastIndexOf('.'); if (dot >= 0) name = name.Substring(dot + 1); if (name.Length == 0) name = "Sistem"; }
                    Dictionary<string, object> r = new Dictionary<string, object>();
                    r["id"] = id; r["path"] = path; r["name"] = name; r["r"] = Convert.ToInt64(a["r"]); r["s"] = Convert.ToInt64(a["s"]);
                    r["blocked"] = path != null && prefs.blocked.Contains(path, StringComparer.OrdinalIgnoreCase);
                    r["prot"] = path != null && IsProtectedApp(path);
                    int lim = 0; if (path != null) foreach (KeyValuePair<string, int> kv in prefs.limits) if (string.Equals(kv.Key, path, StringComparison.OrdinalIgnoreCase)) lim = kv.Value;
                    r["limit"] = lim;
                    list.Add(r);
                }
        }
        catch (Exception ex) { LogErr("apps", ex); }
        // merge same name+path rows
        apps = list.OrderByDescending(a => (long)a["r"] + (long)a["s"]).Take(15).ToList();
        Post("apps:" + js.Serialize(apps));
    }

    // ------------------------------------------------ device scan
    void ScanDevices()
    {
        NetworkInterface n = Primary(); if (n == null) return;
        IPAddress mask; IPAddress me = LocalIp(n, out mask); if (me == null) return;
        byte[] b = me.GetAddressBytes(); string gw = Gateway();
        // 1) wake the ARP table with a parallel ping sweep of the /24
        List<Task> pt = new List<Task>(); List<Ping> pingers = new List<Ping>();
        for (int i = 1; i < 255; i++)
        {
            if (i == b[3]) continue;
            Ping pg = new Ping(); pingers.Add(pg);
            try { pt.Add(pg.SendPingAsync(new IPAddress(new byte[] { b[0], b[1], b[2], (byte)i }), 800)); } catch { }
        }
        try { Task.WaitAll(pt.ToArray(), 5000); } catch { }
        foreach (Ping pg in pingers) pg.Dispose();
        Thread.Sleep(300);
        // 2) read the ARP cache for this interface
        string prefix = b[0] + "." + b[1] + "." + b[2] + ".";
        Dictionary<string, string> arp = new Dictionary<string, string>();
        foreach (Match m in Regex.Matches(RunOem("arp.exe", "-a -N " + me, 8000), "^\\s*(\\d+\\.\\d+\\.\\d+\\.\\d+)\\s+([0-9a-fA-F]{2}(?:-[0-9a-fA-F]{2}){5})", RegexOptions.Multiline))
        {
            string ip = m.Groups[1].Value, mac = m.Groups[2].Value.ToUpperInvariant();
            if (!ip.StartsWith(prefix) || ip.EndsWith(".255") || mac == "FF-FF-FF-FF-FF-FF" || mac.StartsWith("01-00-5E")) continue;
            arp[ip] = mac;
        }
        // 3) names via reverse DNS (the modem usually answers with the device's DHCP name)
        List<Task<Dictionary<string, object>>> tasks = new List<Task<Dictionary<string, object>>>();
        foreach (KeyValuePair<string, string> kv in arp)
        {
            string ip = kv.Key, mac = kv.Value;
            tasks.Add(Task.Run(() =>
            {
                Dictionary<string, object> d = new Dictionary<string, object>(); d["ip"] = ip; d["mac"] = mac;
                string name = null;
                try { Task<IPHostEntry> t = Dns.GetHostEntryAsync(IPAddress.Parse(ip)); if (t.Wait(2000)) name = t.Result.HostName; } catch { }
                if (name != null && name == ip) name = null;
                if (name != null) { int dot = name.IndexOf('.'); if (dot > 0) name = name.Substring(0, dot); }
                d["n"] = name ?? "Bilinmeyen cihaz";
                return d;
            }));
        }
        try { Task.WaitAll(tasks.ToArray(), 8000); } catch { }
        List<Dictionary<string, object>> found = new List<Dictionary<string, object>>();
        foreach (Task<Dictionary<string, object>> t in tasks) if (t.IsCompleted && !t.IsFaulted && t.Result != null) found.Add(t.Result);
        Dictionary<string, object> self = new Dictionary<string, object>(); self["ip"] = me.ToString(); self["n"] = "Bu bilgisayar (" + Environment.MachineName + ")"; self["mac"] = BitConverter.ToString(n.GetPhysicalAddress().GetAddressBytes()); found.Insert(0, self);
        string src = "ağ taraması";
        // modem host list gives proper names and sleeping devices
        if (modemLogged && modem != null && DateTime.Now > modemPauseUntil)
        {
            try
            {
                string s = modem.Get("/cgi-bin/DAL?oid=lanhosts");
                Dictionary<string, object> root = modem.Parse(s) as Dictionary<string, object>;
                object[] objs = root != null && root.ContainsKey("Object") ? root["Object"] as object[] : null;
                Dictionary<string, object> o0 = objs != null && objs.Length > 0 ? objs[0] as Dictionary<string, object> : null;
                object[] hosts = o0 != null && o0.ContainsKey("lanhosts") ? o0["lanhosts"] as object[] : null;
                if (hosts != null)
                {
                    src = "modem + tarama";
                    foreach (object ho in hosts)
                    {
                        Dictionary<string, object> h = ho as Dictionary<string, object>; if (h == null) continue;
                        string mac = (Convert.ToString(h.ContainsKey("PhysAddress") ? h["PhysAddress"] : "") ?? "").ToUpperInvariant().Replace(':', '-');
                        string hn = h.ContainsKey("HostName") ? Convert.ToString(h["HostName"]) : "";
                        bool active = h.ContainsKey("Active") && Convert.ToBoolean(h["Active"]);
                        if (!active) continue;
                        Dictionary<string, object> ex = found.FirstOrDefault(f => string.Equals(Convert.ToString(f["mac"]), mac, StringComparison.OrdinalIgnoreCase));
                        if (ex == null) { ex = new Dictionary<string, object>(); ex["ip"] = h.ContainsKey("IPAddress") ? Convert.ToString(h["IPAddress"]) : ""; ex["mac"] = mac; ex["n"] = "Bilinmeyen cihaz"; ex["src"] = "modem"; found.Add(ex); }
                        if (!string.IsNullOrEmpty(hn) && Convert.ToString(ex["n"]) == "Bilinmeyen cihaz") ex["n"] = hn;
                    }
                }
            }
            catch { }
        }
        DecorateDevices(found, gw, arp, n.NetworkInterfaceType == NetworkInterfaceType.Ethernet);
        List<string> newOnes = new List<string>();
        foreach (Dictionary<string, object> d in found)
        {
            string mac = Convert.ToString(d["mac"]);
            if (string.IsNullOrEmpty(mac)) continue;
            if (!prefs.knownMacs.Contains(mac))
            {
                if (prefs.devBaseline) { d["isNew"] = true; newOnes.Add(Convert.ToString(d["n"]) + " (" + d["ip"] + ")"); }
                prefs.knownMacs.Add(mac);
            }
        }
        bool wasBaseline = prefs.devBaseline; prefs.devBaseline = true; SavePrefs();
        found = found.Take(1).Concat(found.Skip(1).OrderBy(d => d.ContainsKey("src") || (d.ContainsKey("modem") && !Convert.ToString(d["ip"]).StartsWith(prefix)) ? 1 : 0).ThenBy(d => { IPAddress a; return IPAddress.TryParse(Convert.ToString(d["ip"]), out a) ? a.GetAddressBytes()[3] : 999; })).ToList();
        foreach (Dictionary<string, object> d in found) d.Remove("src");
        lock (devs) { devs = found; } devSrc = src; ApplyDevFlags();
        if (wasBaseline && newOnes.Count > 0 && prefs.newDev)
        {
            Notify("Ağa yeni cihaz bağlandı", string.Join(", ", newOnes));
            Toast("Yeni cihaz: " + string.Join(", ", newOnes));
        }
        Trace("scan " + found.Count + " new=" + newOnes.Count);
    }

    // ------------------------------------------------ modem login (credentials stored with Windows DPAPI, current user only)
    static readonly byte[] Entropy = Encoding.UTF8.GetBytes("AgWidget-modem-v1");
    class ModemCreds { public string user = "admin", pass = "", host = ""; }
    ModemCreds ReadCreds()
    {
        try
        {
            if (!File.Exists(ModemPath)) return null;
            byte[] plain = ProtectedData.Unprotect(File.ReadAllBytes(ModemPath), Entropy, DataProtectionScope.CurrentUser);
            return js.Deserialize<ModemCreds>(Encoding.UTF8.GetString(plain));
        }
        catch { return null; }
    }
    void SaveCreds(ModemCreds c)
    {
        byte[] enc = ProtectedData.Protect(Encoding.UTF8.GetBytes(js.Serialize(c)), Entropy, DataProtectionScope.CurrentUser);
        File.WriteAllBytes(ModemPath, enc);
    }
    void LoadModem()
    {
        ModemCreds c = ReadCreds(); if (c == null || string.IsNullOrEmpty(c.pass)) return;
        credHost = string.IsNullOrEmpty(c.host) ? null : c.host;
        modem = new ModemApi(credHost ?? (string.IsNullOrEmpty(prefs.modemHost) ? (Gateway() ?? "192.168.1.1") : prefs.modemHost), c.user, c.pass);
    }
    void ModemLogin(string json)
    {
        Dictionary<string, object> r = new Dictionary<string, object>();
        try
        {
            Dictionary<string, object> o = js.Deserialize<Dictionary<string, object>>(json);
            ModemCreds saved = ReadCreds();
            ModemCreds c = new ModemCreds();
            c.user = Convert.ToString(o["user"]).Trim();
            c.pass = Convert.ToString(o["pass"]);
            c.host = Convert.ToString(o["host"]).Trim();
            if (string.IsNullOrEmpty(c.pass) && saved != null) c.pass = saved.pass;
            if (string.IsNullOrEmpty(c.pass)) { r["ok"] = false; r["msg"] = "Şifre gerekli."; Post("login:" + js.Serialize(r)); return; }
            if (c.host.StartsWith("http://")) c.host = c.host.Substring(7); c.host = c.host.TrimEnd('/');
            if (!Regex.IsMatch(c.host, "^[A-Za-z0-9.\\-]+(:\\d+)?$")) { if (modemHostFound == null) ProbeModemHost(); c.host = modemHostFound ?? Gateway() ?? "192.168.1.1"; }
            if (modem != null) { try { modem.Logout(); } catch { } }
            ModemApi z = new ModemApi(c.host, c.user, c.pass);
            bool ok;
            try { ok = z.Login(); }
            catch (WebException ex)
            {
                HttpWebResponse hr = ex.Response as HttpWebResponse;
                r["ok"] = false; r["msg"] = hr != null && (int)hr.StatusCode == 404 ? "Bu modemde bu giriş yöntemi yok (desteklenen modem arayüzü bulunamadı)." : "Modeme ulaşılamadı (" + c.host + ").";
                Post("login:" + js.Serialize(r)); return;
            }
            if (!ok) { r["ok"] = false; r["msg"] = z.LastError.Length > 0 ? z.LastError : "Giriş başarısız."; Post("login:" + js.Serialize(r)); return; }
            SaveCreds(c); credHost = c.host; modem = z; modemLogged = true; modemPauseUntil = DateTime.MinValue;
            r["ok"] = true; r["msg"] = "Bağlandı. Şifre bu bilgisayarda şifreli kaydedildi.";
            Post("login:" + js.Serialize(r));
            lastModem = DateTime.MinValue; devWanted = true;
        }
        catch (Exception ex) { r["ok"] = false; r["msg"] = "Hata: " + ex.Message; Post("login:" + js.Serialize(r)); }
        PushInfo(true);
    }
    bool modemBadLogged;
    void ReadModem()
    {
        ModemApi z = modem; if (z == null) return;
        Dictionary<string, object> ln = new Dictionary<string, object>(); ln["on"] = true;
        try
        {
            string s = z.Get("/cgi-bin/xDSLStatistics_handle?line=0");
            if (s == null)
            {
                modemLogged = false;
                if (z.AuthFailed) { ln["on"] = false; ln["err"] = "Modem girişi reddedildi, şifreyi kontrol et."; }
                else ln["err"] = "Hat bilgisi okunamadı: " + z.LastError;
                line = ln; return;
            }
            if (!modemLogged) devWanted = true;
            modemLogged = true;
            string text = s;
            object p = z.Parse(s); object[] arr = p as object[];
            if (arr != null && arr.Length > 0) { Dictionary<string, object> d0 = arr[0] as Dictionary<string, object>; if (d0 != null && d0.ContainsKey("result")) text = Convert.ToString(d0["result"]); }
            else { Dictionary<string, object> d = p as Dictionary<string, object>; if (d != null && d.ContainsKey("result")) text = Convert.ToString(d["result"]); }
            Func<string, double?> num = pat => { Match m = Regex.Match(text, pat, RegexOptions.IgnoreCase); double v; return m.Success && double.TryParse(m.Groups[1].Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out v) ? (double?)v : null; };
            ln["down"] = num("near-end (?:fast|interleaved) channel bit rate:\\s*([\\d.]+)");
            ln["up"] = num("far-end (?:fast|interleaved) channel bit rate:\\s*([\\d.]+)");
            ln["snrD"] = num("noise margin downstream:\\s*([\\d.\\-]+)"); ln["snrU"] = num("noise margin upstream:\\s*([\\d.\\-]+)");
            ln["attD"] = num("attenuation downstream:\\s*([\\d.\\-]+)"); ln["attU"] = num("attenuation upstream:\\s*([\\d.\\-]+)");
            Match st = Regex.Match(text, "Line State:\\s*([^\\r\\n]+)", RegexOptions.IgnoreCase); if (st.Success) ln["state"] = st.Groups[1].Value.Trim();
            if (ln["down"] == null && ln["state"] == null) ln["err"] = "Hat istatistiği bulunamadı (fiber/ethernet bağlantı olabilir).";
            try
            {
                string ss = z.Get("/cgi-bin/DAL?oid=status");
                Match um = Regex.Match(ss ?? "", "\"UpTime\"\\s*:\\s*(\\d+)"); if (um.Success) { modemUptime = long.Parse(um.Groups[1].Value); ln["uptime"] = modemUptime; }
            }
            catch { }
        }
        catch (WebException) { ln["err"] = "Modeme ulaşılamadı."; }
        catch (Exception ex)
        {
            ln["err"] = "Hat bilgisi okunamadı.";
            // fix 2026-12-11: an expired modem session answers 200 with a non-JSON page, and the same dead session key was
            // re-used every minute for hours (error.log: "Geçersiz JSON basit öğesi"). Drop the key so the next read logs in again.
            if (!modemBadLogged) { LogErr("modem", ex); modemBadLogged = true; }
            try { z.SessionKey = null; } catch { }
        }
        if (!ln.ContainsKey("err")) modemBadLogged = false;
        line = ln;
    }

    // ------------------------------------------------ elevated helper (one-time UAC, then a scheduled task runs on demand)
    readonly object helperLock = new object();
    string Helper(string verb, int timeoutSec)
    {
        lock (helperLock)
        {
            try
            {
                string dir = Path.Combine(baseDir, "helper"); Directory.CreateDirectory(dir);
                string res = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "AgWidget\\res.txt");
                string id = Guid.NewGuid().ToString("N").Substring(0, 10);
                File.WriteAllText(Path.Combine(dir, "req.txt"), id + "|" + verb);
                int code; Run("schtasks.exe", "/run /tn " + HelperTask, 10000, out code);
                if (code != 0) { helperOk = false; return null; }
                DateTime until = DateTime.Now.AddSeconds(timeoutSec);
                while (DateTime.Now < until)
                {
                    Thread.Sleep(300);
                    try { if (File.Exists(res)) { string t = File.ReadAllText(res); if (t.StartsWith(id + "|")) { Trace("helper " + verb + " -> " + t); return t.Substring(id.Length + 1).Trim(); } } } catch { }
                }
                Trace("helper timeout " + verb);
                return null;
            }
            catch (Exception ex) { LogErr("helper", ex); return null; }
        }
    }
    void InstallHelper()
    {
        try
        {
            ProcessStartInfo psi = new ProcessStartInfo(Path.Combine(baseDir, "AgWidgetHelper.exe"), "/install"); psi.UseShellExecute = true; psi.Verb = "runas";
            using (Process p = Process.Start(psi)) p.WaitForExit(120000);
        }
        catch { Toast("Yönetici izni verilmedi."); }
        lastHelper = DateTime.MinValue;
    }

    // ------------------------------------------------ actions
    void SetDns(string mode)
    {
        NetworkInterface n = Primary(); if (n == null) { Toast("Etkin bağlantı yok."); return; }
        int idx = n.GetIPProperties().GetIPv4Properties().Index;
        string ips = mode == "cloudflare" ? "1.1.1.1,1.0.0.1" : mode == "google" ? "8.8.8.8,8.8.4.4" : "auto";
        string r = Helper("dns|" + idx + "|" + ips, 30);
        if (r == null) { Toast("DNS değiştirilemedi (yönetici izni gerekli)."); return; }
        if (!r.StartsWith("ok")) { Toast("DNS değiştirilemedi: " + r); return; }
        ReadDns(); PushInfo(true);
        Toast("DNS: " + (mode == "cloudflare" ? "Cloudflare (1.1.1.1)" : mode == "google" ? "Google (8.8.8.8)" : "Otomatik (modemden)"));
    }
    void Repair()
    {
        string r = helperOk ? Helper("renew", 60) : null;
        if (r == null) { Run("ipconfig.exe", "/flushdns", 15000); }
        Thread.Sleep(1500);
        bool ok = PingOnce("1.1.1.1", 2000) >= 0 || PingOnce("8.8.8.8", 2000) >= 0;
        Post("busy:{\"id\":\"repair\",\"on\":false}");
        Toast(ok ? "Onarıldı · internet çalışıyor" + (r == null ? " (yalnız DNS önbelleği temizlendi)" : "") : "Onarım bitti ama internet yok. Modemi kontrol et.");
    }
    void Vpn(bool on)
    {
        if (!File.Exists(WarpCli)) { Toast("Cloudflare WARP kurulu değil."); return; }
        vpnBusy = true; PushInfo(true);
        string o = Run(WarpCli, on ? "connect" : "disconnect", 20000);
        for (int i = 0; i < 25; i++) { Thread.Sleep(800); ReadVpn(); if (on ? vpnState == "Connected" : vpnState == "Disconnected") break; }
        vpnBusy = false; lastExt = DateTime.MinValue; PushInfo(true);
        if (on && vpnState != "Connected") Toast("VPN bağlanamadı: " + (o.Length > 0 ? o.Trim() : vpnState));
        else Toast(on ? "VPN açık · Cloudflare WARP" : "VPN kapalı");
    }
    void Hotspot(bool on)
    {
        hsBusy = true; PushInfo(true);
        string o = PowerShell("tether " + (on ? "on" : "off"), 40000);
        hsBusy = false; ReadHotspot(); PushInfo(true);
        if (on && hsState != "On") Toast("Hotspot açılamadı: " + o);
        else if (on) Toast("Mobil hotspot açık · " + hsSsid);
        else Toast("Mobil hotspot kapalı");
    }

    // Widget exes and the shared WebView2 runtime must not be firewalled or rate-limited; that takes down every widget.
    static bool IsProtectedApp(string path)
    {
        if (string.IsNullOrEmpty(path)) return false;
        string n = Path.GetFileName(path);
        if (n.Equals("msedgewebview2.exe", StringComparison.OrdinalIgnoreCase)) return true;
        string[] names = new string[] { "AgWidget.exe", "AgWidgetHelper.exe", "WindyWidget.exe", "SistemWidget.exe", "SistemWidgetHelper.exe", "GuvenlikWidget.exe", "GuvenlikWidgetHelper.exe", "EkranCeviri.exe" };
        for (int i = 0; i < names.Length; i++) if (n.Equals(names[i], StringComparison.OrdinalIgnoreCase)) return true;
        try
        {
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string full = Path.GetFullPath(path);
            string[] dirs = new string[] { "AgWidget", "WindyWidget", "SistemWidget", "GuvenlikWidget", "EkranCeviri" };
            foreach (string d in dirs)
            {
                string root = Path.GetFullPath(Path.Combine(local, d));
                if (full.StartsWith(root.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)) return true;
            }
        }
        catch { }
        return false;
    }
    void AppRule(string verb, string path, int kbps)
    {
        if (!path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(path)) { Toast("Uygulama dosyası bulunamadı."); return; }
        string r = null; string name = Path.GetFileNameWithoutExtension(path);
        if ((verb == "block" || verb == "limit") && IsProtectedApp(path)) { Toast(name + " widgetların çalışması için gerekli, engellenemez."); return; }
        if (verb == "block") { r = Helper("fwblock|" + path, 30); if (r != null && r.StartsWith("ok") && !prefs.blocked.Contains(path)) prefs.blocked.Add(path); }
        else if (verb == "unblock") { r = Helper("fwunblock|" + path, 30); if (r != null && r.StartsWith("ok")) prefs.blocked.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase)); }
        else if (verb == "limit")
        {
            r = kbps > 0 ? Helper("qos|" + path + "|" + kbps, 30) : Helper("qosoff|" + path, 30);
            if (r != null && r.StartsWith("ok")) { foreach (string k in prefs.limits.Keys.Where(k => string.Equals(k, path, StringComparison.OrdinalIgnoreCase)).ToList()) prefs.limits.Remove(k); if (kbps > 0) prefs.limits[path] = kbps; }
        }
        SavePrefs();
        if (r == null) Toast("İşlem yapılamadı (yönetici izni gerekli).");
        else if (!r.StartsWith("ok")) Toast("Hata: " + r);
        else Toast(verb == "block" ? name + " engellendi" : verb == "unblock" ? name + " engeli kaldırıldı" : kbps > 0 ? name + " gönderme hızı " + (kbps / 1000) + " Mbit ile sınırlandı" : name + " hız sınırı kaldırıldı");
        ReadApps(); PushInfo(true);
    }
    // ------------------------------------------------ requests from GuvenlikWidget: same block list and rule names as the per-app block
    System.Windows.Forms.Timer extTimer; int extBusy;
    void ExtCheck()
    {
        string dir = Path.Combine(baseDir, "ext"), f = Path.Combine(dir, "cmd.txt");
        if (!File.Exists(f) || Interlocked.CompareExchange(ref extBusy, 1, 0) != 0) return;
        string c; try { c = File.ReadAllText(f).Trim(); File.Delete(f); } catch { Interlocked.Exchange(ref extBusy, 0); return; }
        ThreadPool.QueueUserWorkItem(delegate
        {
            string[] p = c.Split('|'); string res = "err|geçersiz istek";
            try
            {
                if (p.Length == 3 && (p[1] == "block" || p[1] == "unblock"))
                {
                    if (p[1] == "block" && IsProtectedApp(p[2])) res = "err|widget veya WebView2 engellenemez";
                    else
                    {
                        AppRule(p[1], p[2], 0);
                        bool b = prefs.blocked.Any(x => string.Equals(x, p[2], StringComparison.OrdinalIgnoreCase));
                        res = (p[1] == "block") == b ? "ok|" + (b ? "blocked" : "unblocked") : "err|işlem yapılamadı";
                    }
                }
            }
            catch (Exception ex) { res = "err|" + ex.Message; }
            try { File.WriteAllText(Path.Combine(dir, "res.txt"), p[0] + "|" + res); } catch { }
            Interlocked.Exchange(ref extBusy, 0);
        });
    }
    void ClearRules()
    {
        string a = Helper("fwclear", 40), b = Helper("qosclear", 40);
        if (a != null && b != null) { prefs.blocked.Clear(); prefs.limits.Clear(); SavePrefs(); Toast("Tüm engel ve sınırlar kaldırıldı"); }
        else Toast("Kaldırılamadı (yönetici izni gerekli).");
        ReadApps(); PushInfo(true);
    }

    // speed test against Cloudflare's public speed endpoints
    volatile bool speedRunning;
    void SpeedTest()
    {
        if (speedRunning) return; speedRunning = true;
        try
        {
            List<double> lat = new List<double>();
            for (int i = 0; i < 6; i++)
            {
                Stopwatch sw = Stopwatch.StartNew();
                try { HttpWebRequest r = (HttpWebRequest)WebRequest.Create("https://speed.cloudflare.com/__down?bytes=0"); r.Timeout = 5000; r.Proxy = null; using (WebResponse resp = r.GetResponse()) { } lat.Add(sw.Elapsed.TotalMilliseconds); } catch { }
            }
            int pingMs = lat.Count > 1 ? (int)lat.Skip(1).OrderBy(x => x).ElementAt((lat.Count - 1) / 2) : -1;
            Post("speed:İndirme ölçülüyor…");
            double down = Measure(true, 10), upv;
            Post("speed:↓ " + down.ToString("0.0").Replace('.', ',') + " Mbps · yükleme ölçülüyor…");
            upv = Measure(false, 8);
            string res = "↓ " + down.ToString("0.0").Replace('.', ',') + " Mbps   ↑ " + upv.ToString("0.0").Replace('.', ',') + " Mbps   " + pingMs + " ms";
            Post("speed:" + res);
            Dictionary<string, object> o = new Dictionary<string, object>(); o["t"] = DateTime.Now.ToString("dd.MM HH:mm"); o["d"] = Math.Round(down, 1); o["u"] = Math.Round(upv, 1); o["p"] = pingMs;
            lock (hist) hist.tests.Insert(0, o); SaveHist();
        }
        catch (Exception ex) { Post("speed:Test başarısız: " + ex.Message); }
        finally { speedRunning = false; Post("busy:{\"id\":\"speed\",\"on\":false}"); }
    }
    double Measure(bool down, int seconds)
    {
        long total = 0; DateTime end = DateTime.Now.AddSeconds(seconds); Stopwatch sw = Stopwatch.StartNew(); long warm = 0; double warmT = 0; bool warmed = false;
        object l = new object();
        Action worker = () =>
        {
            byte[] buf = new byte[65536]; byte[] upBuf = new byte[1 << 20]; new Random().NextBytes(upBuf);
            while (DateTime.Now < end)
            {
                try
                {
                    if (down)
                    {
                        HttpWebRequest r = (HttpWebRequest)WebRequest.Create("https://speed.cloudflare.com/__down?bytes=50000000"); r.Timeout = 15000; r.ReadWriteTimeout = 15000; r.Proxy = null;
                        using (WebResponse resp = r.GetResponse()) using (Stream s = resp.GetResponseStream())
                        { int n; while (DateTime.Now < end && (n = s.Read(buf, 0, buf.Length)) > 0) { lock (l) total += n; } r.Abort(); }
                    }
                    else
                    {
                        HttpWebRequest r = (HttpWebRequest)WebRequest.Create("https://speed.cloudflare.com/__up"); r.Method = "POST"; r.Timeout = 15000; r.ReadWriteTimeout = 15000; r.Proxy = null;
                        r.ContentType = "application/octet-stream"; r.AllowWriteStreamBuffering = false; int chunks = 8; r.ContentLength = (long)upBuf.Length * chunks;
                        using (Stream s = r.GetRequestStream()) for (int c = 0; c < chunks && DateTime.Now < end; c++) for (int off = 0; off < upBuf.Length; off += 65536) { s.Write(upBuf, off, 65536); lock (l) total += 65536; if (DateTime.Now >= end) break; }
                        if (DateTime.Now < end) using (WebResponse resp = r.GetResponse()) { } else r.Abort();
                    }
                }
                catch { if (DateTime.Now < end) Thread.Sleep(200); }
            }
        };
        Task[] ts = new Task[4]; for (int i = 0; i < ts.Length; i++) ts[i] = Task.Run(worker);
        while (DateTime.Now < end) { Thread.Sleep(250); if (!warmed && sw.Elapsed.TotalSeconds > 2) { lock (l) warm = total; warmT = sw.Elapsed.TotalSeconds; warmed = true; } }
        double t = sw.Elapsed.TotalSeconds; long tot; lock (l) tot = total;
        try { Task.WaitAll(ts, 3000); } catch { }
        if (!warmed || t - warmT < 1) return tot * 8 / 1e6 / Math.Max(0.5, t);
        return (tot - warm) * 8 / 1e6 / (t - warmT);
    }

    // ------------------------------------------------ game detection + modes
    static readonly string[] NeverTouch = { "opera", "opera_gx", "chrome", "msedge", "firefox", "brave", "vivaldi", "launcher" /* Opera GX's launcher.exe */ };
    bool steamGame, epicGame, ubiGame, anyGame;
    void ScanGames()
    {
        bool s = false, e = false, u = false, other = false;
        foreach (Process p in Process.GetProcesses())
        {
            try
            {
                string path = Native.ProcPath(p.Id); if (path == null) continue; string lp = path.ToLowerInvariant();
                if (lp.Contains("\\steamapps\\common\\") && !lp.Contains("wallpaper_engine") && !lp.Contains("steamvr") && !lp.Contains("steamworks shared")) s = true;
                else if (lp.Contains("\\epic games\\") && !lp.Contains("\\launcher\\") && !lp.Contains("epicgameslauncher") && !lp.Contains("epiconlineservices") && !lp.Contains("epicwebhelper")) e = true;
                else if (lp.Contains("\\ubisoft game launcher\\games\\")) u = true;
                else if (lp.Contains("\\xboxgames\\") || lp.Contains("\\riot games\\") && lp.Contains("game")) other = true;
            }
            catch { }
            finally { p.Dispose(); }
        }
#if TESTHOOKS
        if (testGame) s = true;
#endif
        steamGame = s; epicGame = e; ubiGame = u; anyGame = s || e || u || other;
    }
    bool lastAnyGame;
    void GameTick()
    {
        ScanGames();
        if (anyGame != lastAnyGame)
        {
            lastAnyGame = anyGame;
            if (prefs.autoGame && anyGame && prefs.mode == "") { SetMode("game", true); Toast("Oyun algılandı · Oyun modu açıldı"); }
            else if (!anyGame && prefs.modeAuto && prefs.mode == "game") { SetMode("", false); Toast("Oyun kapandı · normal moda dönüldü"); }
        }
    }
    static string RunEntryFor(string exe)
    {
        try
        {
            using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey("Software\\Microsoft\\Windows\\CurrentVersion\\Run"))
                if (k != null) foreach (string n in k.GetValueNames()) { string v = Convert.ToString(k.GetValue(n)); if (v.IndexOf("\\" + exe, StringComparison.OrdinalIgnoreCase) >= 0) return v; }
        }
        catch { }
        return null;
    }
    // Close one background app (if running) and remember how to start it again.
    void CloseApp(string exe, string defaultArgs, string closeArgs, List<string> relaunch, List<string> done)
    {
        string name = Path.GetFileNameWithoutExtension(exe);
        foreach (string nt in NeverTouch) if (string.Equals(nt, name, StringComparison.OrdinalIgnoreCase)) return;
        Process[] ps = Process.GetProcessesByName(name); if (ps.Length == 0) return;
        string path = null; foreach (Process p in ps) { path = path ?? Native.ProcPath(p.Id); }
        if (path == null) return;
        string cmd = RunEntryFor(exe) ?? ("\"" + path + "\"" + (defaultArgs.Length > 0 ? " " + defaultArgs : ""));
        relaunch.Add(exe + "|" + cmd); done.Add(name);
#if TESTHOOKS
        if (dryModes) { Trace("DRY close " + exe + " relaunch=" + cmd); foreach (Process p in ps) p.Dispose(); return; }
#endif
        if (closeArgs != null)
        {
            try { ProcessStartInfo psi = new ProcessStartInfo(path, closeArgs); psi.UseShellExecute = false; psi.CreateNoWindow = true; Process.Start(psi).Dispose(); } catch { }
            for (int i = 0; i < 40 && Process.GetProcessesByName(name).Length > 0; i++) Thread.Sleep(250);
        }
        foreach (Process p in Process.GetProcessesByName(name)) { try { p.Kill(); } catch { } p.Dispose(); }
        foreach (Process p in ps) p.Dispose();
    }
    readonly object modeLock = new object();
    void SetMode(string mode, bool auto)
    {
        lock (modeLock)
        {
            if (prefs.mode == mode) return;
            if (prefs.mode != "") RestoreMode();
            if (mode == "") { prefs.mode = ""; prefs.modeAuto = false; SavePrefs(); return; }
            ScanGames();
            List<string> relaunch = new List<string>(), done = new List<string>();
            CloseApp("OneDrive.exe", "/background", "/shutdown", relaunch, done);
            if (mode == "game")
            {
                CloseApp("fdm.exe", "--hidden", null, relaunch, done);
                if (!epicGame) CloseApp("EpicGamesLauncher.exe", "-silent", null, relaunch, done);
                if (!ubiGame) { CloseApp("UbisoftConnect.exe", "", null, relaunch, done); CloseApp("upc.exe", "", null, relaunch, done); }
                if (!steamGame) CloseApp("steam.exe", "-silent", "-shutdown", relaunch, done);
            }
            bool wu = false;
            if (helperOk)
            {
#if TESTHOOKS
                if (dryModes) { Trace("DRY wu pause"); wu = false; } else
#endif
                { string r = Helper("wu|pause", 40); wu = r != null && r.StartsWith("ok"); }
            }
            prefs.mode = mode; prefs.modeAuto = auto; prefs.relaunch = relaunch; prefs.wuPaused = wu; SavePrefs();
            string what = done.Count > 0 ? string.Join(", ", done) : "";
            if (wu) what += (what.Length > 0 ? ", " : "") + "Windows Update";
            Toast((mode == "game" ? "Oyun modu açık" : "İndirme modu açık") + (what.Length > 0 ? " · durduruldu: " + what : " · durdurulacak uygulama yoktu"));
        }
    }
    void RestoreMode()
    {
        List<string> started = new List<string>();
        foreach (string r in prefs.relaunch)
        {
            int bar = r.IndexOf('|'); if (bar < 0) continue;
            string exe = r.Substring(0, bar), cmd = r.Substring(bar + 1);
            if (Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exe)).Length > 0) continue;
#if TESTHOOKS
            if (dryModes) { Trace("DRY relaunch " + cmd); started.Add(exe); continue; }
#endif
            Launch(cmd); started.Add(Path.GetFileNameWithoutExtension(exe));
        }
        if (prefs.wuPaused) { Helper("wu|resume", 40); }
        prefs.relaunch = new List<string>(); prefs.wuPaused = false; prefs.mode = ""; prefs.modeAuto = false; SavePrefs();
        Toast("Normal mod · " + (started.Count > 0 ? "yeniden açıldı: " + string.Join(", ", started) : "her şey eski haline döndü"));
    }

    // ------------------------------------------------ shut down after downloads finish
    void DlShutTick()
    {
        if (!prefs.dlShut || shutdownPending) { dlArmed = false; dlQuietSince = DateTime.MinValue; return; }
        double bits = rateRx * 8;
#if TESTHOOKS
        if (testRate >= 0) bits = testRate;
#endif
        if (bits > 1e6) { dlArmed = true; dlQuietSince = DateTime.MinValue; return; }
        if (!dlArmed) return;
        if (bits < 200e3) { if (dlQuietSince == DateTime.MinValue) dlQuietSince = DateTime.Now; }
        else { dlQuietSince = DateTime.MinValue; return; }
#if TESTHOOKS
        if (testQuiet) dlQuietSince = DateTime.Now.AddMinutes(-4);
#endif
        if (dlQuietSince != DateTime.MinValue && DateTime.Now - dlQuietSince > TimeSpan.FromMinutes(3))
        {
            shutdownPending = true; prefs.dlShut = false; SavePrefs(); PushCfg();
#if TESTHOOKS
            Trace("WOULD shutdown /s /t 120");
#else
            Run("shutdown.exe", "/s /t 120 /c \"İndirme bitti, Ağ Widget bilgisayarı kapatıyor. İptal için widget'taki İptal düğmesine bas.\"", 10000);
#endif
            Post("alert:{\"text\":\"İndirme bitti. Bilgisayar 2 dakika içinde kapanacak.\",\"btn\":\"İptal et\",\"act\":\"cancelshutdown\"}");
            if (!FsStable.AlertGate("\u0130ndirme bitti", "Bilgisayar 2 dakika i\u00e7inde kapanacak. \u0130ptal i\u00e7in A\u011f widget\u0027\u0131n\u0131 a\u00e7")) RaiseFor(120);
        }
    }

    // ------------------------------------------------ messages from the page
    void Bg(Action a) { ThreadPool.QueueUserWorkItem(delegate { try { a(); } catch (Exception ex) { LogErr("bg", ex); } }); }
    void OnMessage(string msg)
    {
        try
        {
            if (msg == "ready") { ready = true; ApplyZoom(); PushCfg(); lastInfoJson = ""; PushInfo(true); Post("hist:" + js.Serialize(hist)); if (apps.Count > 0) Post("apps:" + js.Serialize(apps)); SendGrowCfg(); }
            else if (FsStable.HandleVisibleRect(this, msg, Pad)) { }   // grow-fix
            else if (msg.StartsWith("h:")) { int h; if (int.TryParse(msg.Substring(2), out h)) SetContentHeight(h); }
            else if (msg == "edit:on") SetEdit(true);
            else if (msg == "edit:off") SetEdit(false);
            else if (msg.StartsWith("grab:")) BeginGrab(msg.Substring(5));
            else if (msg.StartsWith("focus:")) SetFocusMode(msg.EndsWith("1"));
            else if (msg.StartsWith("drawer:")) { prefs.expanded = msg.EndsWith("1"); SavePrefs(); if (prefs.expanded && prefs.tab == "apps") appsWanted = true; }
            else if (msg.StartsWith("tab:")) { prefs.tab = msg.Substring(4); SavePrefs(); if (prefs.tab == "durum") lastNets = DateTime.MinValue; if (prefs.tab == "apps" && (DateTime.Now - lastApps).TotalSeconds > 20) appsWanted = true; }
            else if (msg.StartsWith("target:custom:")) { string h = msg.Substring(14).Trim(); if (Regex.IsMatch(h, "^[A-Za-z0-9.\\-:]{1,253}$")) { prefs.target = "custom"; prefs.customHost = h; lock (pings) pings.Clear(); SavePrefs(); PushCfg(); } else Toast("Geçersiz adres."); }
            else if (msg.StartsWith("target:")) { prefs.target = msg.Substring(7); lock (pings) pings.Clear(); SavePrefs(); PushCfg(); }
            else if (msg.StartsWith("toggle:newdev:")) { prefs.newDev = msg.EndsWith("1"); SavePrefs(); PushCfg(); }
            else if (msg.StartsWith("toggle:auto:")) { prefs.autoGame = msg.EndsWith("1"); SavePrefs(); PushCfg(); lastAnyGame = false; }
            else if (msg.StartsWith("toggle:dlshut:")) { prefs.dlShut = msg.EndsWith("1"); dlArmed = false; shutdownPending = false; SavePrefs(); PushCfg(); if (prefs.dlShut) Toast("İndirme bitince (3 dk boyunca trafik düşük kalınca) bilgisayar kapanacak."); }
            else if (msg == "mode:game") Bg(() => SetMode(prefs.mode == "game" ? "" : "game", false));
            else if (msg == "mode:dl") Bg(() => SetMode(prefs.mode == "dl" ? "" : "dl", false));
            else if (msg == "devscan") { devWanted = true; }
            else if (msg == "tpl:form") { TplCreds c = ReadTpl(); Dictionary<string, object> f = new Dictionary<string, object>(); f["user"] = c != null ? c.user : "admin"; f["host"] = c != null ? c.host : "192.168.0.1"; f["saved"] = c != null; f["bad"] = prefs.tplBad; Post("tplform:" + js.Serialize(f)); }
            else if (msg.StartsWith("tpl:login:")) { string j = msg.Substring(10); Bg(() => TplLogin(j)); }
            else if (msg == "tpl:forget") { lock (tplLock) { try { if (tpl != null) tpl.Logout(); } catch { } tpl = null; } try { File.Delete(TplPath); } catch { } prefs.tplBad = false; prefs.tplLimits.Clear(); prefs.tplResv.Clear(); prefs.tplDown = 0; prefs.tplUp = 0; prefs.tplGuestKbps = 0; tplState = "off"; tplLimitedIps = new HashSet<string>(); tplRate.Clear(); SavePrefs(); ApplyDevFlags(); PushInfo(true); Toast("Kayıtlı Router girişi silindi"); }
            else if (msg == "tpl:ui") Bg(TplOpenUi);
            else if (msg == "tpl:statson") Bg(TplStatsOn);
            else if (msg.StartsWith("tpl:limit:")) { string r = msg.Substring(10); int bar = r.IndexOf('|'); int k; if (bar > 0 && int.TryParse(r.Substring(bar + 1), out k)) { string mac = r.Substring(0, bar); Bg(() => TplLimit(mac, k)); } }
            else if (msg.StartsWith("tpl:guest:")) { int k; if (int.TryParse(msg.Substring(10), out k) && (k == 0 || k == 5000 || k == 2000 || k == 1000)) Bg(() => TplGuestLimit(k)); }
            else if (msg.StartsWith("tpl:wan:")) { string[] w = msg.Substring(8).Split('|'); int d, u; if (w.Length == 2 && int.TryParse(w[0], out d) && int.TryParse(w[1], out u) && d > 0 && u > 0 && d <= 100 && u <= 100) { prefs.tplDown = d * 950; prefs.tplUp = u * 950; SavePrefs(); tplAskWan = false; PushInfo(true); Toast("Hat hızı kaydedildi, Hız tuşuna tekrar bas"); } else Toast("Mbit olarak iki sayı yaz (1–100)."); }
            else if (msg.StartsWith("net:connect:")) { string ss = msg.Substring(12); Bg(() => Connect(ss, false)); }
            else if (msg == "nets:refresh") { Bg(() => { BuildNets(true); PushInfo(true); }); }
            else if (msg.StartsWith("toggle:autowifi:")) { prefs.autoWifi = msg.EndsWith("1"); lowCount = 0; SavePrefs(); PushCfg(); }
            else if (msg.StartsWith("autowifi:th:")) { int v; if (int.TryParse(msg.Substring(12), out v) && v >= 15 && v <= 70) { prefs.autoTh = v; SavePrefs(); PushCfg(); } }
            else if (msg.StartsWith("autowifi:gap:")) { int v; if (int.TryParse(msg.Substring(13), out v) && v >= 5 && v <= 40) { prefs.autoGap = v; SavePrefs(); PushCfg(); } }
            else if (msg.StartsWith("dev:name:")) { string r = msg.Substring(9); int bar = r.IndexOf('|'); if (bar > 0) { string mac = r.Substring(0, bar), nm = r.Substring(bar + 1); RenameDevice(mac, nm); } }
            else if (msg.StartsWith("dev:cut:")) { string mac = msg.Substring(8); Bg(() => CutDevice(mac, true)); }
            else if (msg.StartsWith("dev:uncut:")) { string mac = msg.Substring(10); Bg(() => CutDevice(mac, false)); }
            else if (msg.StartsWith("qr:")) { string ss = msg.Substring(3); Bg(() => WifiQr(ss)); }
            else if (msg.StartsWith("room:measure:")) { string nm = msg.Substring(13); Bg(() => MeasureRoom(nm)); }
            else if (msg.StartsWith("room:del:")) { string nm = msg.Substring(9); lock (prefs.rooms) prefs.rooms.RemoveAll(x => string.Equals(Convert.ToString(x["n"]), nm, StringComparison.OrdinalIgnoreCase)); SavePrefs(); PushInfo(true); }
            else if (msg == "apps:refresh") { appsWanted = true; }
            else if (msg.StartsWith("app:block:")) { string p = msg.Substring(10); Bg(() => AppRule("block", p, 0)); }
            else if (msg.StartsWith("app:unblock:")) { string p = msg.Substring(12); Bg(() => AppRule("unblock", p, 0)); }
            else if (msg.StartsWith("app:limit:")) { string rest = msg.Substring(10); int c = rest.IndexOf(':'); int k; if (c > 0 && int.TryParse(rest.Substring(0, c), out k)) { string p = rest.Substring(c + 1); Bg(() => AppRule("limit", p, k)); } }
            else if (msg == "app:clear") Bg(ClearRules);
            else if (msg.StartsWith("vpn:")) { bool on = msg.EndsWith("on"); Bg(() => Vpn(on)); }
            else if (msg.StartsWith("dns:")) { string m = msg.Substring(4); if (m == "cloudflare" || m == "google" || m == "auto") Bg(() => SetDns(m)); }
            else if (msg == "repair") Bg(Repair);
            else if (msg == "speedtest") Bg(SpeedTest);
            else if (msg.StartsWith("hotspot:")) { bool on = msg.EndsWith("on"); Bg(() => Hotspot(on)); }
            else if (msg == "helper:install") Bg(InstallHelper);
            else if (msg == "modem:form") { ModemCreds c = ReadCreds(); Dictionary<string, object> f = new Dictionary<string, object>(); f["user"] = c != null ? c.user : "admin"; f["host"] = c != null && c.host.Length > 0 ? c.host : (ModemHost() ?? Gateway() ?? ""); f["saved"] = c != null; Post("loginform:" + js.Serialize(f)); }
            else if (msg.StartsWith("modem:login:")) { string j = msg.Substring(12); Bg(() => ModemLogin(j)); }
            else if (msg == "modem:forget") { try { if (modem != null) modem.Logout(); } catch { } modem = null; credHost = null; modemLogged = false; line = new Dictionary<string, object>(); try { File.Delete(ModemPath); } catch { } PushInfo(true); Toast("Kayıtlı modem girişi silindi"); }
            else if (msg == "modem:ui")
            {
                ModemCreds c = ReadCreds(); string host = c != null && c.host.Length > 0 ? c.host : (ModemHost() ?? Gateway() ?? "192.168.1.1");
                ModemApi z = modem; modemPauseUntil = DateTime.Now.AddMinutes(15);
                Bg(() => { if (z != null) z.Logout(); modemLogged = false; });
                if (System.Text.RegularExpressions.Regex.IsMatch(host ?? "", "^[A-Za-z0-9.:\\-\\[\\]]+$")) WebLink.Open("http://" + host + "/");
                Toast("Modem arayüzü açılıyor · widget 15 dk modeme bağlanmayacak");
            }
            else if (msg == "modem:reboot") { ModemApi z = modem; if (z == null) return; Bg(() => { bool ok = z.Reboot(); modemLogged = false; modemPauseUntil = DateTime.Now.AddMinutes(4); Toast(ok ? "Modem yeniden başlatılıyor · 2–3 dk sürer" : "Modem yeniden başlatılamadı: " + z.LastError); }); }
            else if (msg == "alert:cancelshutdown") { Run("shutdown.exe", "/a", 10000); shutdownPending = false; Post("alert:{}"); DropRaise(); Toast("Kapatma iptal edildi"); }
            else if (msg.StartsWith("alert:")) DropRaise();
            else if (msg.StartsWith("ui:")) { File.WriteAllText(Path.Combine(baseDir, "ui.json"), msg.Substring(3)); }
        }
        catch (Exception ex) { LogErr("msg " + msg, ex); }
    }


    async void InitWeb()
    {
        try
        {
            CoreWebView2 c = await glass.InitAsync(Path.Combine(baseDir, "data"));
            c.Settings.AreDefaultContextMenusEnabled = false; c.Settings.AreDevToolsEnabled = false; c.Settings.IsStatusBarEnabled = false;
            c.Settings.IsZoomControlEnabled = false; c.Settings.AreBrowserAcceleratorKeysEnabled = false; c.Settings.IsPasswordAutosaveEnabled = false; c.Settings.IsGeneralAutofillEnabled = false;
            c.SetVirtualHostNameToFolderMapping("ag-widget.local", Path.Combine(baseDir, "web"), CoreWebView2HostResourceAccessKind.Allow);
            Harden.Web(c, null, "ag-widget.local");
            ThemeSync.Attach(this, c, null);   // Widget Paketi: shared theme (theme.json)
            Harden.OnDisplayChange(this, delegate { if (FsStable.FullscreenActive()) return; if (!grabTimer.Enabled && !editMode) { Bounds = InflatePad(Fit(DeflatePad(Bounds))); ApplyZoom(); SetContentHeight(contentCss); SendToBottom(); } });   // fsfix
            c.NewWindowRequested += delegate (object s, CoreWebView2NewWindowRequestedEventArgs e) { e.Handled = true; };
            c.WebMessageReceived += delegate (object s, CoreWebView2WebMessageReceivedEventArgs e) { string m = null; try { m = e.TryGetWebMessageAsString(); } catch { } if (m != null) OnMessage(m); };
            c.NavigationCompleted += delegate { FsStable.AttachFade(this, delegate (string j) { try { if (glass != null && glass.Core != null) glass.Core.ExecuteScriptAsync(j); } catch { } }); ApplyZoom(); };   // fsfix: fade-in
            c.Navigate("https://ag-widget.local/index.html");
        }
        catch (Exception ex) { LogErr("initweb", ex); }
    }
}

static class Program
{
    [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
    [STAThread]
    static void Main(string[] args)
    {
        Harden.Install("AgWidget", args);
        bool created;
        using (Mutex mtx = new Mutex(true, "Local\\AgWidget_SingleInstance", out created))
        {
            if (!created) return; if (!WebView2Check.Ok()) return;
            try { SetProcessDPIAware(); } catch { }
            Application.EnableVisualStyles();
            Application.Run(new WidgetForm(Path.GetDirectoryName(Application.ExecutablePath)));
        }
    }
}
