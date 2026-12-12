// SistemWidget - compact system monitor desktop widget (Windows 10/11). Laptop vendor extras (fan modes, temperatures via
// Kontrol Merkezi) are used only when that software is installed; elsewhere those controls stay hidden.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using Microsoft.Win32;

// ---------------------------------------------------------------- üretici kontrol merkezi bridge (local MQTT on 127.0.0.1:13688)
class GcuClient
{
    public volatile int CpuTemp = -1, GpuTemp = -1, GpuUsage = -1, FanMode = -1; // raw CC mode: 0=Gaming 1=Office 2=Turbo
    public volatile bool FanBoost; // CC "Turbo Fan" (FanEnhanced): fans at full speed
    // Widget fan level, same order as Control Center: 0 Ofis Modu, 1 Oyun Modu, 2 Turbo mod, 3 Turbo Fan (max)
    public int Level { get { int m = FanMode; if (m < 0) return -1; if (FanBoost && m != 1) return 3; return m == 1 ? 0 : m == 0 ? 1 : 2; } }
    public volatile bool Connected;
    public DateTime LastCpuInfo = DateTime.MinValue, LastFanStatus = DateTime.MinValue;
    public event Action FanStatusChanged;
    TcpClient tc; NetworkStream ns; readonly object wlock = new object();
    int idIndex = new Random().Next(10, 20);
    Thread th; volatile bool stop;
    public string Log = "";

    public void Start() { th = new Thread(Loop); th.IsBackground = true; th.Start(); }
    public void Stop() { stop = true; try { if (tc != null) tc.Close(); } catch { } }

    static void Rem(List<byte> b, int len) { do { int d = len % 128; len /= 128; if (len > 0) d |= 128; b.Add((byte)d); } while (len > 0); }
    static void Str(List<byte> b, string s) { byte[] x = Encoding.UTF8.GetBytes(s); b.Add((byte)(x.Length >> 8)); b.Add((byte)(x.Length & 255)); b.AddRange(x); }
    static byte[] Pkt(byte h, List<byte> body) { List<byte> p = new List<byte>(); p.Add(h); Rem(p, body.Count); p.AddRange(body); return p.ToArray(); }
    static int ReadRem(Stream s) { int m = 1, v = 0, d; do { d = s.ReadByte(); if (d < 0) throw new EndOfStreamException(); v += (d & 127) * m; m *= 128; } while ((d & 128) != 0); return v; }
    static byte[] ReadN(Stream s, int n) { byte[] b = new byte[n]; int o = 0; while (o < n) { int r = s.Read(b, o, n - o); if (r <= 0) throw new EndOfStreamException(); o += r; } return b; }

    void Send(byte[] p) { lock (wlock) { if (ns != null) ns.Write(p, 0, p.Length); } }

    public bool Publish(string topic, string payload, bool retain)
    {
        try
        {
            if (!Connected) return false;
            List<byte> b = new List<byte>(); Str(b, topic); b.AddRange(Encoding.UTF8.GetBytes(payload));
            Send(Pkt((byte)(retain ? 0x31 : 0x30), b));
            return true;
        }
        catch { return false; }
    }

    bool Fan(string m, bool retain) { return Publish("Fan/Control", "{\"Mode\":\"" + m + "\"}", retain); }
    public bool SetLevel(int lv)
    {
        if (!Connected) return false;
        bool ok;
        if (lv == 3) { ok = Fan("FAN_TURBO_MODE", false); Thread.Sleep(250); ok &= Fan("FAN_TURBO_MODE_BOOST_ON", true); }
        else
        {
            if (FanBoost) { Fan(FanMode == 0 ? "FAN_GAMING_MODE_BOOST_OFF" : "FAN_TURBO_MODE_BOOST_OFF", false); Thread.Sleep(250); }
            ok = Fan(lv == 0 ? "FAN_OFFICE_MODE" : lv == 1 ? "FAN_GAMING_MODE" : "FAN_TURBO_MODE", true);
        }
        Thread.Sleep(250); Fan("GETSTATUS", false);
        return ok;
    }

    void Loop()
    {
        while (!stop)
        {
            DateTime connectedAt = DateTime.MinValue;
            try
            {
                string id = idIndex.ToString();
                tc = new TcpClient(); tc.Connect("127.0.0.1", 13688);
                ns = tc.GetStream(); ns.ReadTimeout = 1000;
                List<byte> c = new List<byte>(); Str(c, "MQTT"); c.Add(4); c.Add(0xC2); c.Add(0); c.Add(30);
                Str(c, "UWPClient_" + id); Str(c, "UWPClient_User_" + id); Str(c, "UWPClient_Pwd888881772688_" + id);
                Send(Pkt(0x10, c));
                ns.ReadTimeout = 5000;
                int h = ns.ReadByte(); int l = ReadRem(ns); byte[] ack = ReadN(ns, l);
                if (h != 0x20 || ack[1] != 0) throw new Exception("connack " + ack[1]);
                Connected = true; connectedAt = DateTime.Now;
                List<byte> sb = new List<byte>(); sb.Add(0); sb.Add(1);
                foreach (string t in new[] { "System/CpuInfo", "System/GpuInfo", "Fan/Status", "System/Control" }) { Str(sb, t); sb.Add(0); }
                Send(Pkt(0x82, sb));
                Publish("System/Control", "{\"Action\":\"System_ON\"}", false);
                Publish("Fan/Control", "{\"Mode\":\"GETSTATUS\"}", false);
                ns.ReadTimeout = 1000;
                DateTime ping = DateTime.Now.AddSeconds(15), lastOn = DateTime.Now, lastFanAsk = DateTime.Now;
                while (!stop)
                {
                    if (DateTime.Now > ping) { Send(new byte[] { 0xC0, 0 }); ping = DateTime.Now.AddSeconds(15); }
                    if ((DateTime.Now - LastCpuInfo).TotalSeconds > 6 && (DateTime.Now - lastOn).TotalSeconds > 6)
                    { Publish("System/Control", "{\"Action\":\"System_ON\"}", false); lastOn = DateTime.Now; }
                    if ((DateTime.Now - LastFanStatus).TotalSeconds > 60 && (DateTime.Now - lastFanAsk).TotalSeconds > 60)
                    { Publish("Fan/Control", "{\"Mode\":\"GETSTATUS\"}", false); lastFanAsk = DateTime.Now; }
                    int hb;
                    try { hb = ns.ReadByte(); } catch (IOException) { continue; }
                    if (hb < 0) throw new Exception("closed");
                    ns.ReadTimeout = 5000;
                    int len = ReadRem(ns); byte[] body = ReadN(ns, len);
                    ns.ReadTimeout = 1000;
                    if ((hb >> 4) == 3) Handle(hb, body);
                }
            }
            catch (Exception ex) { Log = DateTime.Now.ToString("HH:mm:ss") + " " + ex.Message; }
            Connected = false;
            try { if (tc != null) tc.Close(); } catch { }
            // kicked quickly (another client took the same id) -> rotate id
            if (connectedAt != DateTime.MinValue && (DateTime.Now - connectedAt).TotalSeconds < 20) idIndex = 10 + ((idIndex - 9) % 10);
            for (int i = 0; i < 30 && !stop; i++) Thread.Sleep(100);
        }
    }

    static string JStr(string json, string key)
    {
        int i = json.IndexOf("\"" + key + "\""); if (i < 0) return null;
        i = json.IndexOf(':', i); if (i < 0) return null; i++;
        while (i < json.Length && (json[i] == ' ' || json[i] == '"')) i++;
        int j = i; while (j < json.Length && json[j] != '"' && json[j] != ',' && json[j] != '}') j++;
        return json.Substring(i, j - i);
    }
    static int JInt(string json, string key) { int v; return int.TryParse(JStr(json, key), out v) ? v : -1; }

    void Handle(int hb, byte[] body)
    {
        int tl = (body[0] << 8) | body[1]; string topic = Encoding.UTF8.GetString(body, 2, tl);
        int off = 2 + tl; if (((hb >> 1) & 3) > 0) off += 2;
        string p = Encoding.UTF8.GetString(body, off, body.Length - off);
        if (topic == "System/CpuInfo") { int t = JInt(p, "CpuTemperature"); if (t > 0 && t < 120) CpuTemp = t; LastCpuInfo = DateTime.Now; }
        else if (topic == "System/GpuInfo") { int t = JInt(p, "GpuTemperature"); if (t > 0 && t < 120) GpuTemp = t; int u = JInt(p, "GpuUsage"); if (u >= 0) GpuUsage = u; }
        else if (topic == "Fan/Status") { int m = JInt(p, "Mode"); if (m >= 0 && m <= 2) { FanMode = m; FanBoost = JInt(p, "FanEnhanced") == 1; LastFanStatus = DateTime.Now; Action a = FanStatusChanged; if (a != null) a(); } }
        else if (topic == "System/Control" && p.Contains("System_OFF")) { LastCpuInfo = DateTime.MinValue; }
    }
}

// ---------------------------------------------------------------- Windows power plans / overlays
static class Power
{
    [DllImport("powrprof.dll")] static extern uint PowerGetActiveScheme(IntPtr root, out IntPtr guid);
    [DllImport("powrprof.dll")] static extern uint PowerSetActiveScheme(IntPtr root, ref Guid guid);
    [DllImport("powrprof.dll")] static extern uint PowerGetEffectiveOverlayScheme(out Guid g);
    [DllImport("powrprof.dll")] static extern uint PowerSetActiveOverlayScheme(Guid g);
    [DllImport("kernel32.dll")] static extern IntPtr LocalFree(IntPtr h);
    public static readonly Guid Balanced = new Guid("381b4222-f694-41f0-9685-ff5bb260df2e");
    public static readonly Guid HighPerf = new Guid("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");
    public static readonly Guid OverlayBestPerf = new Guid("ded574b5-45a0-4f42-8737-46345c09c238");
    public static readonly Guid OverlayEfficiency = new Guid("961cc777-2547-4f9d-8174-7d86181b8a7a");

    public static Guid Active()
    {
        IntPtr p; if (PowerGetActiveScheme(IntPtr.Zero, out p) != 0) return Guid.Empty;
        Guid g = (Guid)Marshal.PtrToStructure(p, typeof(Guid)); LocalFree(p); return g;
    }
    public static bool SetActive(Guid g) { return g != Guid.Empty && PowerSetActiveScheme(IntPtr.Zero, ref g) == 0; }
    public static Guid Overlay() { Guid g; return PowerGetEffectiveOverlayScheme(out g) == 0 ? g : Guid.Empty; }
    public static bool SetOverlay(Guid g) { try { return PowerSetActiveOverlayScheme(g) == 0; } catch { return false; } }

    // Best available "performance" plan: Ultimate/High performance if present, else none.
    public static Guid PerformancePlan()
    {
        try
        {
            ProcessStartInfo si = new ProcessStartInfo("powercfg", "/list") { UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true, StandardOutputEncoding = Encoding.GetEncoding(857) };
            string o; using (Process p = Process.Start(si)) { o = p.StandardOutput.ReadToEnd(); p.WaitForExit(5000); }
            Guid found = Guid.Empty;
            foreach (string line in o.Split('\n'))
            {
                int i = line.IndexOf("GUID:"); if (i < 0) continue;
                string rest = line.Substring(i + 5).Trim(); if (rest.Length < 36) continue;
                Guid g; if (!Guid.TryParse(rest.Substring(0, 36), out g)) continue;
                string low = rest.ToLowerInvariant();
                if (g == HighPerf) { if (found == Guid.Empty) found = g; }
                else if (g != Balanced && (low.Contains("nihai") || low.Contains("ultimate"))) found = g;
            }
            return found;
        }
        catch { return Guid.Empty; }
    }
}

// ---------------------------------------------------------------- native helpers
static class Native
{
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [StructLayout(LayoutKind.Sequential)]
    public class MEMORYSTATUSEX { public uint dwLength = 64; public uint dwMemoryLoad; public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual; }
    [DllImport("kernel32.dll")] public static extern bool GlobalMemoryStatusEx([In, Out] MEMORYSTATUSEX m);
    [DllImport("psapi.dll")] public static extern bool EmptyWorkingSet(IntPtr h);
    public delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc f, IntPtr l);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] public static extern bool IsHungAppWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern IntPtr GetWindow(IntPtr h, uint cmd);
    [DllImport("user32.dll")] public static extern int GetWindowLong(IntPtr h, int n);
    [DllImport("user32.dll")] public static extern int SetWindowLong(IntPtr h, int n, int v);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    public static MEMORYSTATUSEX Mem() { MEMORYSTATUSEX m = new MEMORYSTATUSEX(); GlobalMemoryStatusEx(m); return m; }

    // RAM cache = standby list (Memory\Standby Cache Core/Normal Priority/Reserve Bytes) via PDH English counter names
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern int PdhOpenQuery(string src, IntPtr user, out IntPtr q);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern int PdhAddEnglishCounter(IntPtr q, string path, IntPtr user, out IntPtr c);
    [DllImport("pdh.dll")] static extern int PdhCollectQueryData(IntPtr q);
    [StructLayout(LayoutKind.Explicit)] struct PDH_VALUE { [FieldOffset(0)] public int CStatus; [FieldOffset(8)] public long Large; }
    [DllImport("pdh.dll")] static extern int PdhGetFormattedCounterValue(IntPtr c, int fmt, IntPtr type, out PDH_VALUE v);
    static IntPtr cacheQ; static List<IntPtr> cacheC; static bool cacheFailed;
    public static long StandbyBytes()
    {
        try
        {
            if (cacheFailed) return -1;
            if (cacheC == null)
            {
                if (PdhOpenQuery(null, IntPtr.Zero, out cacheQ) != 0) { cacheFailed = true; return -1; }
                cacheC = new List<IntPtr>();
                foreach (string n in new string[] { "Core", "Normal Priority", "Reserve" })
                { IntPtr c; if (PdhAddEnglishCounter(cacheQ, "\\Memory\\Standby Cache " + n + " Bytes", IntPtr.Zero, out c) == 0) cacheC.Add(c); }
                if (cacheC.Count == 0) { cacheFailed = true; return -1; }
            }
            if (PdhCollectQueryData(cacheQ) != 0) return -1;
            long sum = 0;
            foreach (IntPtr c in cacheC) { PDH_VALUE v; if (PdhGetFormattedCounterValue(c, 0x400, IntPtr.Zero, out v) == 0 && v.CStatus == 0) sum += v.Large; }
            return sum;
        }
        catch { cacheFailed = true; return -1; }
    }

    // GPU usage via DXGI adapters + PDH "GPU Engine" counters (any vendor).
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct DXGI_ADAPTER_DESC1 { [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description; public uint VendorId, DeviceId, SubSysId, Revision; public UIntPtr DedVid, DedSys, Shared; public uint LuidLow; public int LuidHigh; public uint Flags; }
    [ComImport, Guid("29038f61-3839-4626-91fd-086879011a05"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDXGIAdapter1 { void SetPrivateData(); void SetPrivateDataInterface(); void GetPrivateData(); void GetParent(); void EnumOutputs(); void GetDesc(); void CheckInterfaceSupport(); [PreserveSig] int GetDesc1(out DXGI_ADAPTER_DESC1 d); }
    [ComImport, Guid("770aae78-f26f-4dba-a829-253c83d1b387"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDXGIFactory1 { void SetPrivateData(); void SetPrivateDataInterface(); void GetPrivateData(); void GetParent(); void EnumAdapters(); void MakeWindowAssociation(); void GetWindowAssociation(); void CreateSwapChain(); void CreateSoftwareAdapter(); [PreserveSig] int EnumAdapters1(uint i, out IDXGIAdapter1 a); }
    [DllImport("dxgi.dll")] static extern int CreateDXGIFactory1(ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out IDXGIFactory1 f);
    [StructLayout(LayoutKind.Sequential)] struct PDH_ITEM { public IntPtr Name; public int CStatus; public double Value; }
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern int PdhGetFormattedCounterArray(IntPtr c, int fmt, ref int size, ref int count, IntPtr buf);
    // GPUs found via DXGI (software adapters skipped). "Discrete" = the adapter with the most dedicated video memory (>= 1 GB);
    // "integrated" = an adapter with less than 1 GB dedicated memory. Either may be missing on a given PC.
    public static string DGpuName = null, IGpuVendor = null;
    static string dLuid, iLuid; static IntPtr gpuQ, gpuC; static bool gpuFailed, gpuScanned;
    static void ScanGpus()
    {
        gpuScanned = true;
        Guid g = new Guid("770aae78-f26f-4dba-a829-253c83d1b387"); IDXGIFactory1 f;
        if (CreateDXGIFactory1(ref g, out f) != 0 || f == null) return;
        ulong best = 0;
        try
        {
            for (uint i = 0; i < 8; i++)
            {
                IDXGIAdapter1 a; if (f.EnumAdapters1(i, out a) != 0 || a == null) break;
                try
                {
                    DXGI_ADAPTER_DESC1 d; if (a.GetDesc1(out d) != 0 || (d.Flags & 2) != 0 || d.VendorId == 0x1414) continue;
                    string luid = string.Format("luid_0x{0:X8}_0x{1:X8}", d.LuidHigh, d.LuidLow); ulong mem = d.DedVid.ToUInt64();
                    if (mem >= (1UL << 30)) { if (mem > best) { best = mem; dLuid = luid; DGpuName = ShortName(d.Description); } }
                    else if (iLuid == null) { iLuid = luid; IGpuVendor = d.VendorId == 0x8086 ? "Intel" : d.VendorId == 0x1002 ? "AMD" : "iGPU"; }
                }
                finally { Marshal.ReleaseComObject(a); }
            }
        }
        catch { }
        finally { Marshal.ReleaseComObject(f); }
    }
    public static bool HasDGpu { get { if (!gpuScanned) ScanGpus(); return dLuid != null; } }
    static string ShortName(string desc)
    {
        string u = (desc ?? "").ToUpperInvariant();
        foreach (string k in new string[] { "RTX", "GTX", "RADEON", "ARC" }) if (u.Contains(k)) return k == "RADEON" ? "Radeon" : k == "ARC" ? "Arc" : k;
        return "GPU";
    }
    // Busiest engine per adapter from "GPU Engine(*)\Utilization Percentage" (same rule as Task Manager); -1 when unknown.
    public static void GpuUsage(out int dgpu, out int igpu)
    {
        dgpu = -1; igpu = -1;
        try
        {
            if (!gpuScanned) ScanGpus();
            if (gpuFailed || (dLuid == null && iLuid == null)) return;
            if (gpuQ == IntPtr.Zero)
            {
                if (PdhOpenQuery(null, IntPtr.Zero, out gpuQ) != 0 || PdhAddEnglishCounter(gpuQ, "\\GPU Engine(*)\\Utilization Percentage", IntPtr.Zero, out gpuC) != 0) { gpuFailed = true; return; }
                PdhCollectQueryData(gpuQ); return;
            }
            if (PdhCollectQueryData(gpuQ) != 0) return;
            int size = 0, count = 0;
            PdhGetFormattedCounterArray(gpuC, 0x200 | 0x8000, ref size, ref count, IntPtr.Zero);   // DOUBLE | NOCAP100
            if (size <= 0) return;
            IntPtr buf = Marshal.AllocHGlobal(size);
            try
            {
                if (PdhGetFormattedCounterArray(gpuC, 0x200 | 0x8000, ref size, ref count, buf) != 0) return;
                Dictionary<string, double> de = new Dictionary<string, double>(), ie = new Dictionary<string, double>(); bool ds = false, iz = false;
                int item = Marshal.SizeOf(typeof(PDH_ITEM));
                for (int i = 0; i < count; i++)
                {
                    PDH_ITEM it = (PDH_ITEM)Marshal.PtrToStructure(new IntPtr(buf.ToInt64() + (long)i * item), typeof(PDH_ITEM));
                    string n = Marshal.PtrToStringUni(it.Name); if (n == null) continue;
                    Dictionary<string, double> eng = null;
                    if (dLuid != null && n.IndexOf(dLuid, StringComparison.OrdinalIgnoreCase) >= 0) { eng = de; ds = true; }
                    else if (iLuid != null && n.IndexOf(iLuid, StringComparison.OrdinalIgnoreCase) >= 0) { eng = ie; iz = true; }
                    if (eng == null || (it.CStatus != 0 && it.CStatus != 1)) continue;
                    int e = n.IndexOf("_eng_", StringComparison.Ordinal); string key = e >= 0 ? n.Substring(e) : n;
                    double v; eng.TryGetValue(key, out v); eng[key] = v + it.Value;
                }
                if (ds) dgpu = (int)Math.Round(Math.Min(100, de.Count == 0 ? 0 : de.Values.Max()));
                if (iz) igpu = (int)Math.Round(Math.Min(100, ie.Count == 0 ? 0 : ie.Values.Max()));
            }
            finally { Marshal.FreeHGlobal(buf); }
        }
        catch { gpuFailed = true; }
    }
}

// ---------------------------------------------------------------- settings
class Prefs
{
    public int x = int.MinValue, y = int.MinValue, w = 272;
    public int b = 0;   // compact card bottom (glass), survives height re-learn
    public string a = "";   // posfix: anchor corner (tl/tr/bl/br), from where the card was dropped
    public bool expanded = false, autoMode = true, heatWarn = true;
    public bool gameMode = false; public int prevFan = -1; public string prevScheme = "", prevOverlay = "";
    public long timerEnd = 0; // unix ms
    public bool chargeWarn = false; // %80 reminder (this model cannot stop charging by itself)
}

class WidgetForm : Form
{
    const int WM_WINDOWPOSCHANGING = 0x0046, WM_MOUSEACTIVATE = 0x0021, MA_NOACTIVATE = 3, VK_LBUTTON = 1, VK_RBUTTON = 2;
    const uint SWP_NOSIZE = 1, SWP_NOMOVE = 2, SWP_NOZORDER = 4, SWP_NOACTIVATE = 0x10;
    static readonly IntPtr HWND_BOTTOM = new IntPtr(1), HWND_TOPMOST = new IntPtr(-1), HWND_NOTOPMOST = new IntPtr(-2);
    const int MinW = 230, MaxW = 560;
    [StructLayout(LayoutKind.Sequential)] struct WINDOWPOS { public IntPtr hwnd, hwndInsertAfter; public int x, y, cx, cy; public uint flags; }
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint f);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vKey);
    [DllImport("user32.dll")] static extern bool ReleaseCapture();
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int val, int size);

    GlassComp glass; string baseDir; Prefs prefs; JavaScriptSerializer js = new JavaScriptSerializer();
    bool editMode; string grabMode; Point grabStart; Rectangle grabBounds; int contentH = 240;
    System.Windows.Forms.Timer grabTimer, bottomTimer, tickTimer;
    GcuClient gcu = new GcuClient();
    string SettingsPath { get { return Path.Combine(baseDir, "settings.json"); } }
    string TempLogPath { get { return Path.Combine(baseDir, "templog.json"); } }

    // sensors
    PerformanceCounter cpuCounter;
    float cpuPct;
    string diskText = ""; double diskPct; DateTime lastDisk = DateTime.MinValue;
    Dictionary<string, int[]> tempLog = new Dictionary<string, int[]>();
    int heatHigh, heatCool; bool autoTurbo; int autoTurboPrev = -1;
    PowerLineStatus lastLine = PowerLineStatus.Unknown;
    // hang / memory watch
    Dictionary<IntPtr, int> hungCount = new Dictionary<IntPtr, int>(); HashSet<int> ignored = new HashSet<int>(); int watchTick;
    bool ready; bool testTop; bool alertTop; System.Windows.Forms.Timer alertTimer;
    // Briefly lift the widget above other windows (without taking focus) so an alert is actually seen.
    void RaiseFor(int sec)
    {
        Trace("RaiseFor " + sec);
        if (FsStable.FullscreenActive()) { Trace("RaiseFor skipped (fullscreen)"); return; }   // notif-fix: never lift the widget over a game
        alertTop = true; SetNoActivate(false); SetWindowPos(Handle, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE);
        alertTimer.Stop(); alertTimer.Interval = sec * 1000; alertTimer.Start();
    }
    // While an alert is up the widget may take focus when clicked: if the foreground app is frozen,
    // a no-activate window does not get its clicks delivered to WebView2.
    void SetNoActivate(bool on)
    {
        if (!IsHandleCreated) return; int ex = Native.GetWindowLong(Handle, -20);
        ex = on ? (ex | 0x08000000) : (ex & ~0x08000000); Native.SetWindowLong(Handle, -20, ex);
    }
    void DropRaise()
    {
        Trace("DropRaise alertTop=" + alertTop + " st=" + new StackTrace().GetFrame(1).GetMethod().Name);
        alertTimer.Stop(); if (!alertTop) return; alertTop = false; SetNoActivate(true);
        if (!editMode && !testTop) { SetWindowPos(Handle, HWND_NOTOPMOST, 0, 0, 0, 0, SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE); SendToBottom(); }
    }

    public WidgetForm(string dir)
    {
        baseDir = dir;
        glass = new GlassComp(this); // before any Bounds change (OnLocationChanged/OnSizeChanged)
        Text = "Sistem Widget";
        FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; StartPosition = FormStartPosition.Manual;
        BackColor = Color.FromArgb(30, 37, 52);
        prefs = LoadPrefs();
        LoadTempLog();
        if (prefs.x == int.MinValue) DefaultPos();
        Bounds = InflatePad(Fit(new Rectangle(prefs.x, prefs.y, prefs.w, contentH)));
        PlaceEnvelope();   // grow-fix

        grabTimer = new System.Windows.Forms.Timer(); grabTimer.Interval = 12; grabTimer.Tick += delegate { GrabTick(); };
        BackColor = Color.Black; SetStyle(ControlStyles.Opaque | ControlStyles.AllPaintingInWmPaint, true);
        bottomTimer = new System.Windows.Forms.Timer(); bottomTimer.Interval = 1500; bottomTimer.Tick += delegate { if (!editMode && !testTop && !alertTop) SendToBottom(); };
        alertTimer = new System.Windows.Forms.Timer(); alertTimer.Tick += delegate { DropRaise(); }; bottomTimer.Start();
        tickTimer = new System.Windows.Forms.Timer(); tickTimer.Interval = 1000; tickTimer.Tick += delegate { Tick(); }; tickTimer.Start();
        try { cpuCounter = new PerformanceCounter("Processor Information", "% Processor Utility", "_Total"); cpuCounter.NextValue(); }
        catch { try { cpuCounter = new PerformanceCounter("Processor", "% Processor Time", "_Total"); cpuCounter.NextValue(); } catch { cpuCounter = null; } }
        gcu.FanStatusChanged += delegate { try { BeginInvoke((Action)delegate { PushCfg(); }); } catch { } };
        gcu.Start();
        lastLine = SystemInformation.PowerStatus.PowerLineStatus;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        Load += delegate { InitWeb(); };
        Shown += delegate { SendToBottom(); LayoutStart(); };
        FormClosed += delegate { SystemEvents.PowerModeChanged -= OnPowerModeChanged; gcu.Stop(); };
    }

    // ---- cross-widget layout (overlap fix) ----
    WidgetLayout layout;
    void LayoutStart()
    {
        layout = new WidgetLayout(WidgetLayout.SI);
        layout.Pad = Pad;   // slots / clamping use the WINDOW rect (glass is Pad px inside)
        layout.Start(this, delegate { return WidgetGeo.ScreenCard(this, prefs.expanded ? DeflatePad(Bounds) : CompactGlass()); }, delegate { return prefs.expanded ? 1 : 0; },   // posfix: the visible card
            delegate { if (prefs.expanded) { prefs.expanded = false; PushCfg(); } },
            delegate (Rectangle g) { SetCompactCard(g); SavePrefs(); },   // posfix: only after a monitor change
            delegate { return grabTimer.Enabled || editMode; });
    }

    void DefaultPos()
    {
        // designer layout (clean install only): left 16, compact bottom 16 px above the taskbar; prefs.b sticky
        Rectangle wa = FsStable.PlacementArea(Rectangle.Empty);
        int w = prefs.w > 0 ? prefs.w : 272;
        int h = CompactGlassH(); if (h < 40) h = 186;
        Rectangle home = FsStable.DesignerHome("si", wa, new Size(w, h));
        prefs.x = home.X; prefs.y = home.Y; prefs.b = home.Bottom; glassBottom = prefs.b;
    }

    protected override CreateParams CreateParams { get { CreateParams cp = base.CreateParams; cp.ExStyle |= 0x80 | 0x08000000 | 0x00200000; cp.ExStyle &= ~0x40000; return cp; } } // TOOLWINDOW + NOACTIVATE + NOREDIRECTIONBITMAP (per-pixel alpha)
    protected override bool ShowWithoutActivation { get { return true; } }
    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        // No DWM rounding/border/shadow: shape and soft edges come from the page (per-pixel alpha).
        try { int noRound = 1; DwmSetWindowAttribute(Handle, 33, ref noRound, 4); } catch { }
        try { int noBorder = unchecked((int)0xFFFFFFFE); DwmSetWindowAttribute(Handle, 34, ref noBorder, 4); } catch { }
        try { int ncOff = 1; DwmSetWindowAttribute(Handle, 2, ref ncOff, 4); } catch { }
        hotkeyOk = RegisterHotKey(Handle, 0x5357, 0x0001 | 0x0002 | 0x4000 /*ALT|CTRL|NOREPEAT*/, 0x4B /*K*/);
    }
    protected override void OnHandleDestroyed(EventArgs e) { try { UnregisterHotKey(Handle, 0x5357); } catch { } base.OnHandleDestroyed(e); }
    static bool MouseHeld() { return (GetAsyncKeyState(VK_LBUTTON) & 0x8000) != 0 || (GetAsyncKeyState(VK_RBUTTON) & 0x8000) != 0; }
    void SendToBottom() { if (!IsHandleCreated || MouseHeld()) return; if (alertTop) Trace("SendToBottom while alertTop from " + new StackTrace().GetFrame(1).GetMethod().Name); if (ZGuard.NeedBottom(Handle)) SetWindowPos(Handle, HWND_BOTTOM, 0, 0, 0, 0, SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE); glass.PlacePopupBelow(); }
    protected override void OnPaintBackground(PaintEventArgs e) { }
    protected override void OnPaint(PaintEventArgs e) { }
    protected override void OnSizeChanged(EventArgs e) { base.OnSizeChanged(e); if (glass != null) glass.SyncBounds(); }
    protected override void OnLocationChanged(EventArgs e) { try { base.OnLocationChanged(e); if (glass != null) glass.ParentMoved(); } catch (Exception ex) { try { Harden.Log("loc", ex); } catch { } } }   // fsfix: never crash on a location change
    protected override void WndProc(ref Message m)
    {
        if (FsStable.WndProc(this, ref m, editMode || (grabTimer != null && grabTimer.Enabled))) return;   // fsfix: fullscreen position lock + fade on hide/close
        if (m.Msg == WM_MOUSEACTIVATE && !alertTop) { m.Result = (IntPtr)MA_NOACTIVATE; return; }
        if ((m.Msg >= 0x0200 && m.Msg <= 0x020E) && glass.HandleMouse(ref m)) { m.Result = IntPtr.Zero; return; }
        if (m.Msg == 0x02A3) { glass.HandleLeave(); return; }
        if (glass.HandleSetCursor(ref m)) return;
        if (m.Msg == 0x0312 /*WM_HOTKEY*/ && (int)m.WParam == 0x5357) { Trace("hotkey"); OnHotkey(); return; }
        if (m.Msg == WM_WINDOWPOSCHANGING && m.LParam != IntPtr.Zero && !editMode && !testTop && !alertTop && !MouseHeld() && ZGuard.NeedBottom(Handle))
        {
            WINDOWPOS wp = (WINDOWPOS)Marshal.PtrToStructure(m.LParam, typeof(WINDOWPOS));
            if ((wp.flags & SWP_NOZORDER) == 0) { wp.hwndInsertAfter = HWND_BOTTOM; Marshal.StructureToPtr(wp, m.LParam, false); }
        }
        base.WndProc(ref m);
        FsStable.AfterMessage(this, ref m, editMode || (grabTimer != null && grabTimer.Enabled));
    }

    // ------------------------------------------------ prefs
    Prefs LoadPrefs()
    {
        try { if (File.Exists(SettingsPath)) { Prefs p = js.Deserialize<Prefs>(File.ReadAllText(SettingsPath)); if (p != null) return p; } } catch { }
        return new Prefs();
    }
    void SavePrefs()
    {
        try { Rectangle vr = CompactGlass(); prefs.x = vr.X; prefs.y = vr.Y; prefs.w = vr.Width; prefs.b = vr.Bottom; File.WriteAllText(SettingsPath, js.Serialize(prefs)); } catch { }   // grow-fix: compact card
    }
    void LoadTempLog()
    {
        try { if (File.Exists(TempLogPath)) tempLog = js.Deserialize<Dictionary<string, int[]>>(File.ReadAllText(TempLogPath)) ?? new Dictionary<string, int[]>(); } catch { }
    }
    void SaveTempLog()
    {
        try
        {
            string cutoff = DateTime.Today.AddDays(-30).ToString("yyyy-MM-dd");
            foreach (string k in tempLog.Keys.Where(k => string.CompareOrdinal(k, cutoff) < 0).ToList()) tempLog.Remove(k);
            File.WriteAllText(TempLogPath, js.Serialize(tempLog));
        }
        catch { }
    }

    static Rectangle Fit(Rectangle r)
    {
        int w = Math.Max(MinW, Math.Min(MaxW, r.Width)); r = new Rectangle(r.X, r.Y, w, Math.Max(60, r.Height));
        Rectangle wa = FsStable.PlacementArea(r); bool vis = false;   // fsfix: stable area
        foreach (Screen sc in Screen.AllScreens) { Rectangle i = Rectangle.Intersect(r, FsStable.PlacementArea(sc.Bounds)); if (i.Width >= 100 && i.Height >= 60) vis = true; }
        if (!vis) { r.X = Math.Max(wa.Left, Math.Min(r.X, wa.Right - w)); r.Y = Math.Max(wa.Top, Math.Min(r.Y, wa.Bottom - r.Height)); }
        return r;
    }

    const double BaseW = 272.0;
    int contentCss = 240;
    int Pad { get { return (int)Math.Round(GlassComp.ShadowPad * DeviceDpi / 96.0); } }
    Rectangle InflatePad(Rectangle r) { int p = Pad; return new Rectangle(r.X - p, r.Y - p, r.Width + 2 * p, r.Height + 2 * p); }
    Rectangle DeflatePad(Rectangle r) { int p = Pad; return new Rectangle(r.X + p, r.Y + p, r.Width - 2 * p, r.Height - 2 * p); }
    // zoom is relative to the glass width (window minus the two shadow margins)
    double Zoom { get { return Math.Max(0.5, (Width - 2 * Pad) / BaseW / (DeviceDpi / 96.0)); } }
    void ApplyZoom() { try { if (glass != null && glass.Core != null) { double z = Zoom; if (Math.Abs(glass.ZoomFactor - z) > 0.001) glass.ZoomFactor = z; } } catch { } }
    // grow-fix: window = open-size envelope, never resized on expand/collapse. Page anchors the card at the bottom-left (CSS).
    int compactCss = 186, openCss = 0;    // content heights (css px) reported in compact / open state
    int envCss = 0;                       // envelope content height
    double Z { get { return Zoom * (DeviceDpi / 96.0); } }
    int CompactGlassH() { int c = compactCss > 0 ? compactCss : contentCss; return (int)Math.Ceiling(c * Z); }
    int glassBottom;   // compact card bottom in glass coords; stays fixed when height is re-learned
    int AnchorBottom()
    {
        if (glassBottom == 0)
        {
            if (prefs.b > 0) glassBottom = prefs.b;
            else
            {
                Rectangle wa = FsStable.PlacementArea(new Rectangle(Math.Max(prefs.x, 0), 0, 1, 1));
                glassBottom = wa.Bottom - FsStable.EdgeMargin;
            }
            prefs.b = glassBottom;
        }
        return glassBottom;
    }
    void SetContentHeight(int css)
    {
        if (css < 40 || css > 1200) return;
        contentCss = css;
        if (prefs.expanded) openCss = Math.Max(openCss, css); else compactCss = css;
        if (grabTimer.Enabled) return;
        PlaceEnvelope();
    }
    // posfix: the window is the open-size envelope that shares the ANCHOR corner with the compact card (the corner the
    // user dropped it nearest to). At a screen edge the envelope shrinks; it never shifts, so the card never jumps.
    Rectangle AreaNow() { return FsStable.PlacementArea(new Rectangle(prefs.x + 10, Math.Max(prefs.y, 0) + 10, 1, 1)); }
    string Anc(Rectangle wa)
    {
        string a = WidgetGeo.Norm(prefs.a);
        if (a != "") return a;
        int ch = CompactGlassH(), w = DeflatePad(Bounds).Width;
        a = WidgetGeo.AnchorFor(new Rectangle(prefs.x, AnchorBottom() - ch, w, ch), wa);   // old settings: the bottom was fixed
        prefs.a = a; return a;
    }
    void PlaceEnvelope()
    {
        int pd = Pad;
        int env = Math.Max(Math.Max(openCss, compactCss), contentCss);
        contentH = (int)Math.Ceiling(env * Z); envCss = env;
        Rectangle wa = AreaNow();
        string a = Anc(wa);
        Rectangle card = WidgetGeo.Inside(CompactGlass(), wa);
        // open height: whatever the column allows from the anchor edge (the page caps the open card to it and scrolls)
        Rectangle e = WidgetGeo.Envelope(a, card, new Size(card.Width, wa.Height - 2 * FsStable.EdgeMargin), wa);
        Rectangle nb = InflatePad(e);
        if (nb != Bounds) Bounds = nb;
        prefs.x = card.X; prefs.y = card.Y; prefs.b = card.Bottom; glassBottom = prefs.b;
        SendGrowCfg();
    }
    // visible compact card (screen px); a re-learned compact height moves only the free (non-anchor) edge
    Rectangle CompactGlass()
    {
        int ch = CompactGlassH(), w = DeflatePad(Bounds).Width;
        string a = WidgetGeo.Norm(prefs.a);
        if (a != "" && !WidgetGeo.Bottom(a) && prefs.y != int.MinValue) return new Rectangle(prefs.x, prefs.y, w, ch);
        return new Rectangle(prefs.x, AnchorBottom() - ch, w, ch);
    }
    void SetCompactCard(Rectangle c)
    {
        prefs.a = WidgetGeo.AnchorFor(c, FsStable.PlacementArea(c));
        prefs.x = c.X; prefs.y = c.Y; prefs.b = c.Bottom; glassBottom = prefs.b;
        PlaceEnvelope();
    }
    void SendGrowCfg()
    {
        try
        {
            if (!ready) return;
            double pad = Math.Round(FsStable.CssPad(Zoom), 3);
            Post("grow:" + js.Serialize(new Dictionary<string, object> { { "anchor", Anc(AreaNow()) }, { "ch", compactCss }, { "pad", pad }, { "openMs", 260 }, { "closeMs", 200 } }));
            // apply immediately so the first paint is not still at 8 CSS px (Zoom != 1 was 1 px off)
            if (glass != null && glass.Core != null)
            {
                string px = pad.ToString(System.Globalization.CultureInfo.InvariantCulture);
                glass.Core.ExecuteScriptAsync("document.documentElement.style.setProperty('--grow-pad','" + px + "px')");
            }
        }
        catch { }
    }

    // ------------------------------------------------ edit mode
    void SetEdit(bool on)
    {
        editMode = on;
        try { if (glass != null && glass.Core != null) glass.Core.ExecuteScriptAsync("window.__setEdit&&window.__setEdit(" + (on ? "true" : "false") + ")"); } catch { }
        if (on) SetWindowPos(Handle, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE);
        else
        {
            grabTimer.Stop(); PlaceEnvelope(); SavePrefs();   // posfix: position is saved when leaving edit mode
            SetWindowPos(Handle, HWND_NOTOPMOST, 0, 0, 0, 0, SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE);
            SetWindowPos(Handle, HWND_BOTTOM, 0, 0, 0, 0, SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE);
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
    // posfix: dropped compact card = card at grab start moved by the window delta (open or compact: same anchor corner)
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
        string why; Rectangle fin = WidgetGeo.Drop(WidgetLayout.SI, c, grabCompact, FsStable.PlacementArea(c), out why);
        if (why == "blocked" && grabMode != "move") { Bounds = grabBounds; ApplyZoom(); fin = grabCompact; }
        Harden.Log("posfix drop si at " + WidgetGeo.Fmt(c) + " -> " + WidgetGeo.Fmt(fin) + " " + why);
        if (fin.Width != w) { Bounds = new Rectangle(Left, Top, fin.Width + 2 * Pad, Height); ApplyZoom(); }
        SetCompactCard(fin); SavePrefs();
    }
    // posfix test hook (programmatic PC test; no mouse, no focus change)

    // ------------------------------------------------ messaging
    void Post(string s) { try { if (glass.Core != null) glass.Core.PostWebMessageAsString(s); } catch { } }
    void Toast(string s) { Post("toast:" + s); }

    void PushCfg()
    {
        Dictionary<string, object> c = new Dictionary<string, object>();
        c["fan"] = gcu.Level; c["gcu"] = gcu.Connected; c["game"] = prefs.gameMode; c["auto"] = prefs.autoMode; c["heat"] = prefs.heatWarn;
        c["expanded"] = prefs.expanded; c["timerEnd"] = prefs.timerEnd; c["chargeWarn"] = prefs.chargeWarn; c["hotkey"] = hotkeyOk; c["helper"] = HelperInstalled(); c["cc"] = CcInstalled();
        Post("cfg:" + js.Serialize(c));
    }

    int igpuTick, igpuPct = -1, dgpuPct = -1;
    void Tick()
    {
        try
        {
            if (cpuCounter != null) cpuPct = Math.Min(100f, cpuCounter.NextValue());
            Native.MEMORYSTATUSEX m = Native.Mem();
            PowerStatus ps = SystemInformation.PowerStatus;
            if ((DateTime.Now - lastDisk).TotalSeconds > 30) DiskTick();
            int ct = (DateTime.Now - gcu.LastCpuInfo).TotalSeconds < 10 ? gcu.CpuTemp : -1;
            int gt = (DateTime.Now - gcu.LastCpuInfo).TotalSeconds < 10 ? gcu.GpuTemp : -1;
            int gu = (DateTime.Now - gcu.LastCpuInfo).TotalSeconds < 10 ? gcu.GpuUsage : -1;
            // daily max log
            string today = DateTime.Today.ToString("yyyy-MM-dd"); int[] mx; if (!tempLog.TryGetValue(today, out mx)) { mx = new int[] { -1, -1 }; tempLog[today] = mx; }
            bool changed = false; if (ct > mx[0]) { mx[0] = ct; changed = true; } if (gt > mx[1]) { mx[1] = gt; changed = true; }
            if (changed) tempDirty = true;
            if (tempDirty && (DateTime.Now - lastTempSave).TotalSeconds >= 15) { SaveTempLog(); tempDirty = false; lastTempSave = DateTime.Now; }
            HeatTick(ct, gt);
            if (prefs.timerEnd > 0 && prefs.timerEnd < NowMs() - 5000) { prefs.timerEnd = 0; SavePrefs(); PushCfg(); }
            Dictionary<string, object> s = new Dictionary<string, object>();
            s["cpu"] = Math.Round(cpuPct); s["cpuT"] = ct; s["gpu"] = gu; s["gpuT"] = gt;
            s["ram"] = m.dwMemoryLoad; s["ramUsed"] = Math.Round((m.ullTotalPhys - m.ullAvailPhys) / 1073741824.0, 1); s["ramTotal"] = Math.Round(m.ullTotalPhys / 1073741824.0, 1);
            long sb = Native.StandbyBytes(); s["ramCache"] = sb >= 0 ? Math.Round(sb / 1073741824.0, 1) : -1;
            if ((igpuTick++ & 1) == 0) Native.GpuUsage(out dgpuPct, out igpuPct);
            if (gu < 0) s["gpu"] = dgpuPct;   // no Kontrol Merkezi: generic GPU counters
            s["hasGpu"] = Native.HasDGpu; s["gpuLbl"] = Native.DGpuName ?? "GPU";
            s["igpu"] = Native.HasDGpu ? igpuPct : -1; s["igpuLbl"] = Native.IGpuVendor ?? "";
            s["bat"] = (int)Math.Round(ps.BatteryLifePercent * 100); s["ac"] = ps.PowerLineStatus == PowerLineStatus.Online;
            s["charging"] = (ps.BatteryChargeStatus & BatteryChargeStatus.Charging) != 0; s["noBat"] = (ps.BatteryChargeStatus & BatteryChargeStatus.NoSystemBattery) != 0;
            s["disk"] = diskText; s["diskPct"] = diskPct; s["diskName"] = diskName; s["maxCpu"] = mx[0]; s["maxGpu"] = mx[1];
            s["fan"] = gcu.Level; s["gcu"] = gcu.Connected; s["now"] = NowMs();
            ChargeTick(s);
            Post("st:" + js.Serialize(s));
            if (++watchTick % 3 == 0) ThreadPool.QueueUserWorkItem(delegate { WatchTick(); });
            if (ps.PowerLineStatus != lastLine && ps.PowerLineStatus != PowerLineStatus.Unknown) { PowerLineStatus prev = lastLine; lastLine = ps.PowerLineStatus; if (prev != PowerLineStatus.Unknown) ApplyAuto(false); }
        }
        catch (Exception ex) { LogErr("tick", ex); }
    }
    bool tempDirty; DateTime lastTempSave = DateTime.MinValue;
    bool chargeWarned; int testBat = -1;
    // %80 reminder for laptops that cannot stop charging by themselves: the widget tells you when to unplug
    void ChargeTick(Dictionary<string, object> s)
    {
        int bat = testBat >= 0 ? testBat : Convert.ToInt32(s["bat"]); bool ac = Convert.ToBoolean(s["ac"]);
        if (testBat >= 0) s["bat"] = bat;
        if (!ac || bat <= 75) chargeWarned = false;
        if (prefs.chargeWarn && ac && bat >= 80 && !chargeWarned && !Convert.ToBoolean(s["noBat"]))
        { chargeWarned = true; if (FsStable.AlertGate("Pil %" + bat + " oldu", "Pili korumak i\u00e7in \u015farj aletini \u00e7\u0131karabilirsin")) return; RaiseFor(12); Post("chargewarn:" + bat); }
    }
    static long NowMs() { return (long)(DateTime.UtcNow - new DateTime(1970, 1, 1)).TotalMilliseconds; }

    // the Windows drive of this PC (usually C:)
    static readonly string diskName = SysDrive();
    static string SysDrive() { try { return Path.GetPathRoot(Environment.SystemDirectory).TrimEnd('\\'); } catch { return "C:"; } }
    // üretici kontrol merkezi present? (its services are registered) - fan/temperature features only then
    static bool? ccCache;
    static bool CcInstalled()
    {
        if (ccCache.HasValue) return ccCache.Value;
        bool ok = false;
        try { foreach (string n in new string[] { "GCUService", "GCUBridge" }) using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + n)) if (k != null) ok = true; } catch { }
        ccCache = ok; return ok;
    }
    void DiskTick()
    {
        lastDisk = DateTime.Now;
        try { DriveInfo d = new DriveInfo(diskName); double tot = d.TotalSize / 1e9, used = (d.TotalSize - d.TotalFreeSpace) / 1e9; diskText = Math.Round(used) + "/" + Math.Round(tot) + " GB"; diskPct = Math.Round(used / tot * 100, 1); } catch { }
    }

    // ------------------------------------------------ fan / game / auto / heat
    static string FanName(int lv) { return lv == 0 ? "Ofis Modu" : lv == 1 ? "Oyun Modu" : lv == 2 ? "Turbo mod" : lv == 3 ? "Turbo Fan (en yüksek)" : "?"; }
    bool SetFan(int lv, string why)
    {
        bool ok = gcu.SetLevel(lv);
        if (!ok) Toast("Fan modu değiştirilemedi: üretici kontrol merkezi servisine bağlanılamadı");
        return ok;
    }
    void CycleFan()
    {
        if (!gcu.Connected) { Toast("Üretici kontrol merkezi servisine bağlanılamadı"); return; }
        int cur = gcu.Level; int next = cur < 0 ? 0 : (cur + 1) % 4; // Ofis -> Oyun -> Turbo -> Turbo Fan -> Ofis
        autoTurbo = false;
        if (SetFan(next, "user")) Toast("Fan: " + FanName(next));
    }
    void ToggleGame()
    {
        if (!prefs.gameMode)
        {
            prefs.prevFan = gcu.Level; prefs.prevScheme = Power.Active().ToString(); prefs.prevOverlay = Power.Overlay().ToString();
            bool fanOk = SetFan(2, "game");
            Guid perf = Power.PerformancePlan(); bool planOk;
            if (perf != Guid.Empty) planOk = Power.SetActive(perf);
            else planOk = Power.SetActive(Power.Balanced) && Power.SetOverlay(Power.OverlayBestPerf);
            prefs.gameMode = true; autoTurbo = false;
            Toast(planOk && fanOk ? "Oyun Modu açık: Turbo fan + yüksek performans" : planOk ? "Oyun Modu: güç planı açık, fan değiştirilemedi" : "Oyun Modu: güç planı değiştirilemedi");
        }
        else
        {
            Guid g; bool planOk = true;
            if (Guid.TryParse(prefs.prevScheme, out g) && g != Guid.Empty) planOk = Power.SetActive(g);
            if (Guid.TryParse(prefs.prevOverlay, out g) && Power.Active() == Power.Balanced) Power.SetOverlay(g);
            if (prefs.prevFan >= 0 && prefs.prevFan <= 3) SetFan(prefs.prevFan, "game-off");
            prefs.gameMode = false;
            Toast("Oyun Modu kapandı, önceki ayarlar geri yüklendi");
        }
        SavePrefs(); PushCfg();
    }
    void OnPowerModeChanged(object s, PowerModeChangedEventArgs e)
    {
        if (e.Mode != PowerModes.StatusChange) return;
        try { BeginInvoke((Action)delegate { PowerLineStatus now = SystemInformation.PowerStatus.PowerLineStatus; if (now != lastLine && now != PowerLineStatus.Unknown) { lastLine = now; ApplyAuto(false); } }); } catch { }
    }
    void ApplyAuto(bool fromToggle) { ApplyAutoFor(SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Online, fromToggle); }
    void ApplyAutoFor(bool ac, bool fromToggle)
    {
        if (!prefs.autoMode || prefs.gameMode) return;
        autoTurbo = false;
        bool fanOk = SetFan(ac ? 1 : 0, "auto");
        bool planOk = Power.SetActive(Power.Balanced) && Power.SetOverlay(ac ? Power.OverlayBestPerf : Power.OverlayEfficiency);
        Toast((ac ? "Fişe takılı: Oyun Modu fan + performans" : "Pilde: Ofis Modu (sessiz) fan + pil tasarrufu") + (fanOk && planOk ? "" : " (kısmen uygulandı)"));
    }
    void HeatTick(int ct, int gt)
    {
        if (!prefs.heatWarn) { heatHigh = 0; return; }
        bool hot = ct >= 95 || gt >= 87;
        if (hot) { heatHigh++; heatCool = 0; } else { heatHigh = 0; }
        if (heatHigh == 10)
        {
            string what = ct >= 95 ? "İşlemci " + ct + "°C" : "Ekran kartı " + gt + "°C";
            if (!FsStable.AlertGate("Is\u0131 uyar\u0131s\u0131", what)) RaiseFor(8);
            if (gcu.Level < 2 && gcu.Connected) { autoTurboPrev = gcu.Level; if (SetFan(2, "heat")) { autoTurbo = true; Toast("Isı uyarısı: " + what + " · fan Turbo'ya alındı"); return; } }
            Toast("Isı uyarısı: " + what);
        }
        if (autoTurbo && ct >= 0 && ct < 75 && (gt < 0 || gt < 70)) { if (++heatCool >= 120) { autoTurbo = false; heatCool = 0; if (autoTurboPrev >= 0 && gcu.Level == 2) { SetFan(autoTurboPrev, "heat-restore"); Toast("Sıcaklık normale döndü, fan " + FanName(autoTurboPrev) + " moduna geri alındı"); } } }
    }

    // ------------------------------------------------ cleaning
    int cleaning;
    const string HelperTask = "SistemWidgetHelper";
    static string HelperResult { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SistemWidget", "result.json"); } }
    static string HelperExeInstalled { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "SistemWidget", "SistemWidgetHelper.exe"); } }
    static int RunHidden(string exe, string args, int waitMs)
    {
        ProcessStartInfo si = new ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        using (Process p = Process.Start(si)) { p.StandardOutput.ReadToEnd(); p.WaitForExit(waitMs); return p.HasExited ? p.ExitCode : -1; }
    }
    static string Schtasks { get { return Path.Combine(Environment.SystemDirectory, "schtasks.exe"); } }
    bool helperKnown; bool helperCache;
    bool HelperInstalled()
    {
        if (helperKnown) return helperCache;
        try { helperCache = File.Exists(HelperExeInstalled) && SameFile(HelperExeInstalled, Path.Combine(baseDir, "SistemWidgetHelper.exe")) && RunHidden(Schtasks, "/query /tn " + HelperTask, 10000) == 0; } catch { helperCache = false; }
        helperKnown = true; return helperCache;
    }
    static bool SameFile(string a, string b)
    {
        if (!File.Exists(b)) return true;
        using (var h = System.Security.Cryptography.SHA1.Create())
            return Convert.ToBase64String(h.ComputeHash(File.ReadAllBytes(a))) == Convert.ToBase64String(h.ComputeHash(File.ReadAllBytes(b)));
    }
    // one-time setup: asks Windows for admin permission (UAC) and registers the elevated helper task
    bool InstallHelper(out string why)
    {
        why = "";
        string exe = Path.Combine(baseDir, "SistemWidgetHelper.exe");
        if (!File.Exists(exe)) { why = "yardımcı program bulunamadı"; return false; }
        try
        {
            // the UAC dialog only opens in front when the requesting window is the foreground one; otherwise
            // Windows just flashes a shield in the taskbar. The widget is normally no-activate, so take the foreground briefly.
            IntPtr owner = IntPtr.Zero;
            try { Invoke((Action)delegate { SetNoActivate(false); Native.SetForegroundWindow(Handle); owner = Handle; }); } catch { }
            ProcessStartInfo si = new ProcessStartInfo(exe, "/install") { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden, ErrorDialog = true, ErrorDialogParentHandle = owner };
            using (Process p = Process.Start(si)) { if (!p.WaitForExit(180000)) { why = "kurulum zaman aşımı"; return false; } if (p.ExitCode != 0) { why = "kurulum hatası " + p.ExitCode; return false; } }
        }
        catch (System.ComponentModel.Win32Exception ex) { why = ex.NativeErrorCode == 1223 ? "yönetici izni verilmedi" : ex.Message; return false; }
        finally { try { BeginInvoke((Action)delegate { if (!alertTop) SetNoActivate(true); if (!editMode && !testTop && !alertTop) SendToBottom(); }); } catch { } }
        helperKnown = false; return HelperInstalled();
    }
    static string Size(long b) { double g = b / 1073741824.0; return g >= 1 ? g.ToString("0.0", new System.Globalization.CultureInfo("tr-TR")) + " GB" : Math.Round(b / 1048576.0) + " MB"; }
    static long JL(Dictionary<string, object> d, string k) { object o; return d != null && d.TryGetValue(k, out o) && o != null ? Convert.ToInt64(o) : -1; }

    // Temizle = RAM only: working sets, modified list, standby list (RAM cache), system file cache. File cleanup lives in GuvenlikWidget.
    void Clean()
    {
        if (Interlocked.CompareExchange(ref cleaning, 1, 0) != 0) return;
        ThreadPool.QueueUserWorkItem(delegate
        {
            string msg; ulong availBefore = Native.Mem().ullAvailPhys; long cacheBefore = Native.StandbyBytes();
            StringBuilder log = new StringBuilder(DateTime.Now.ToString("s"));
            try
            {
                bool have = HelperInstalled(); string why = "";
                if (!have) { try { BeginInvoke((Action)delegate { Toast("RAM önbelleğini boşaltmak için bir kerelik yönetici izni isteniyor…"); }); } catch { } have = InstallHelper(out why); }
                Dictionary<string, object> r = null;
                if (have)
                {
                    DateTime prevStamp = File.Exists(HelperResult) ? File.GetLastWriteTime(HelperResult) : DateTime.MinValue;
                    int rc = RunHidden(Schtasks, "/run /tn " + HelperTask, 15000);
                    if (rc != 0) why = "görev başlatılamadı (" + rc + ")";
                    else
                    {
                        for (int i = 0; i < 120; i++)
                        {
                            Thread.Sleep(500);
                            try { if (File.Exists(HelperResult) && File.GetLastWriteTime(HelperResult) > prevStamp) { r = js.Deserialize<Dictionary<string, object>>(File.ReadAllText(HelperResult)); break; } } catch { }
                        }
                        if (r == null) why = "yardımcı yanıt vermedi";
                    }
                }
                if (r != null) log.Append(" helper=" + js.Serialize(r));
                else
                {
                    // fallback without admin: trim the working sets of this session's programs (RAM cache cannot be emptied)
                    long trimmed = 0; int mySession = Process.GetCurrentProcess().SessionId;
                    foreach (Process p in Process.GetProcesses())
                    {
                        try { if (p.SessionId == mySession && p.Id != Process.GetCurrentProcess().Id) { long ws = p.WorkingSet64; if (Native.EmptyWorkingSet(p.Handle)) { p.Refresh(); trimmed += Math.Max(0, ws - p.WorkingSet64); } } } catch { }
                        finally { p.Dispose(); }
                    }
                    Thread.Sleep(800);
                    log.Append(" fallback why=" + why + " trimmed=" + trimmed);
                }
                long ramFreed = Math.Max(0, (long)Native.Mem().ullAvailPhys - (long)availBefore);
                long sbB = r != null ? JL(r, "standbyBefore") : cacheBefore, sbA = r != null ? JL(r, "standbyAfter") : Native.StandbyBytes();
                if (r != null) { long fb = JL(r, "freeBefore"), fa = JL(r, "freeAfter"); if (fb >= 0 && fa >= 0) ramFreed = Math.Max(0, fa - fb); }
                msg = "RAM temizlendi: " + Size(ramFreed) + " boşaldı";
                if (sbB >= 0 && sbA >= 0) msg += " · önbellek " + Size(sbB) + " → " + Size(sbA);
                if (r == null) msg += " · RAM önbelleği boşaltılamadı: " + why;
                log.Append(" ramFreed=" + ramFreed);
            }
            catch (Exception ex) { msg = "Temizlik hatası: " + ex.Message; log.Append(" ex=" + ex.Message); }
            try { File.WriteAllText(Path.Combine(baseDir, "lastclean.txt"), log.ToString()); } catch { }
            Interlocked.Exchange(ref cleaning, 0);
            try { BeginInvoke((Action)delegate { Post("cleaned:" + msg); PushCfg(); }); } catch { }
        });
    }

    // ------------------------------------------------ shutdown timer
    static int RunShutdown(string args)
    {
        ProcessStartInfo si = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "shutdown.exe"), args) { UseShellExecute = false, CreateNoWindow = true };
        using (Process p = Process.Start(si)) { p.WaitForExit(10000); return p.ExitCode; }
    }
    void TimerStart(int minutes)
    {
        if (minutes < 1 || minutes > 1440) return;
        if (prefs.timerEnd > 0) RunShutdown("/a");
        int rc = RunShutdown("/s /t " + (minutes * 60) + " /c \"Sistem Widget: zamanlayıcı " + minutes + " dk sonra bilgisayarı kapatacak.\"");
        if (rc == 0) { prefs.timerEnd = NowMs() + minutes * 60000L; Toast("Bilgisayar " + minutes + " dk sonra kapanacak"); }
        else Toast("Zamanlayıcı kurulamadı (hata " + rc + ")");
        SavePrefs(); PushCfg();
    }
    void TimerCancel()
    {
        int rc = RunShutdown("/a");
        prefs.timerEnd = 0; SavePrefs(); PushCfg();
        Toast(rc == 0 ? "Kapatma zamanlayıcısı iptal edildi" : "Bekleyen kapatma yoktu");
    }

    // ------------------------------------------------ processes
    static readonly HashSet<string> Protected = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
        "System","Idle","Registry","smss","csrss","wininit","winlogon","services","lsass","svchost","dwm","explorer","fontdrvhost","sihost","ctfmon",
        "MemCompression","SistemWidget","WindyWidget","taskhostw","RuntimeBroker","StartMenuExperienceHost","ShellExperienceHost","SearchHost","TextInputHost",
        "conhost","dllhost","audiodg","spoolsv","SecurityHealthSystray","GCUService","GCUBridge","OSDTpDetect","Grok Bot","ShellHost","LockApp" };
    void TopProcs(string kind)
    {
        ThreadPool.QueueUserWorkItem(delegate
        {
            List<Dictionary<string, object>> list = new List<Dictionary<string, object>>();
            string note = "";
            try
            {
                int mySession = Process.GetCurrentProcess().SessionId;
                if (kind == "ram")
                {
                    Dictionary<string, long> ws = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase); Dictionary<string, int> cnt = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                    foreach (Process p in Process.GetProcesses()) { try { if (p.SessionId == mySession) { string n = p.ProcessName; long v; ws.TryGetValue(n, out v); ws[n] = v + p.PrivateMemorySize64; int c; cnt.TryGetValue(n, out c); cnt[n] = c + 1; } } catch { } finally { p.Dispose(); } }
                    foreach (var kv in ws.Where(k => !Protected.Contains(k.Key)).OrderByDescending(k => k.Value).Take(3))
                        list.Add(Row(kv.Key, kv.Value >= 1073741824 ? (kv.Value / 1073741824.0).ToString("0.0") + " GB" : (kv.Value / 1048576) + " MB", cnt[kv.Key]));
                }
                else if (kind == "gpu")
                {
                    Dictionary<int, float> byPid = new Dictionary<int, float>();
                    try
                    {
                        PerformanceCounterCategory cat = new PerformanceCounterCategory("GPU Engine");
                        List<PerformanceCounter> pcs = new List<PerformanceCounter>();
                        foreach (string inst in cat.GetInstanceNames()) if (inst.Contains("engtype_3D") || inst.Contains("engtype_Compute") || inst.Contains("engtype_VideoDecode")) pcs.Add(new PerformanceCounter("GPU Engine", "Utilization Percentage", inst, true));
                        foreach (PerformanceCounter pc in pcs) { try { pc.NextValue(); } catch { } }
                        Thread.Sleep(1000);
                        foreach (PerformanceCounter pc in pcs)
                        {
                            try { float v = pc.NextValue(); string inst = pc.InstanceName; int a = inst.IndexOf("pid_") + 4, b = inst.IndexOf('_', a); int pid = int.Parse(inst.Substring(a, b - a)); float o; byPid.TryGetValue(pid, out o); byPid[pid] = o + v; } catch { }
                            pc.Dispose();
                        }
                    }
                    catch { note = "Ekran kartı verisi okunamadı"; }
                    Dictionary<string, float> byName = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase); Dictionary<string, int> cnt = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                    foreach (var kv in byPid) { try { using (Process p = Process.GetProcessById(kv.Key)) { if (p.SessionId != mySession) continue; string n = p.ProcessName; float o; byName.TryGetValue(n, out o); byName[n] = o + kv.Value; int c; cnt.TryGetValue(n, out c); cnt[n] = c + 1; } } catch { } }
                    foreach (var kv in byName.Where(k => !Protected.Contains(k.Key) && k.Value >= 0.5f).OrderByDescending(k => k.Value).Take(3)) list.Add(Row(kv.Key, "%" + Math.Round(kv.Value), cnt[kv.Key]));
                    if (list.Count == 0 && note == "") note = "Şu an ekran kartını kullanan program yok";
                }
                else
                {
                    Dictionary<int, TimeSpan> t0 = new Dictionary<int, TimeSpan>(); Dictionary<int, string> names = new Dictionary<int, string>();
                    foreach (Process p in Process.GetProcesses()) { try { if (p.SessionId == mySession) { t0[p.Id] = p.TotalProcessorTime; names[p.Id] = p.ProcessName; } } catch { } finally { p.Dispose(); } }
                    Stopwatch sw = Stopwatch.StartNew(); Thread.Sleep(1000); double el = sw.Elapsed.TotalMilliseconds;
                    Dictionary<string, double> byName = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase); Dictionary<string, int> cnt = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                    foreach (var kv in t0) { try { using (Process p = Process.GetProcessById(kv.Key)) { double d = (p.TotalProcessorTime - kv.Value).TotalMilliseconds / el / Environment.ProcessorCount * 100; string n = names[kv.Key]; double o; byName.TryGetValue(n, out o); byName[n] = o + d; int c; cnt.TryGetValue(n, out c); cnt[n] = c + 1; } } catch { } }
                    foreach (var kv in byName.Where(k => !Protected.Contains(k.Key)).OrderByDescending(k => k.Value).Take(3)) list.Add(Row(kv.Key, "%" + kv.Value.ToString(kv.Value < 10 ? "0.0" : "0"), cnt[kv.Key]));
                }
            }
            catch (Exception ex) { note = "Okunamadı: " + ex.Message; }
            Dictionary<string, object> r = new Dictionary<string, object>(); r["kind"] = kind; r["list"] = list; r["note"] = note;
            string json = js.Serialize(r);
            try { BeginInvoke((Action)delegate { Post("procs:" + json); }); } catch { }
        });
    }
    static Dictionary<string, object> Row(string n, string v, int c) { Dictionary<string, object> d = new Dictionary<string, object>(); d["name"] = n; d["val"] = v; d["count"] = c; return d; }
    void KillByName(string name)
    {
        if (string.IsNullOrEmpty(name) || Protected.Contains(name)) { Toast("Bu sistem işlemi kapatılamaz"); return; }
        int mySession = Process.GetCurrentProcess().SessionId, killed = 0, failed = 0;
        foreach (Process p in Process.GetProcessesByName(name)) { try { if (p.SessionId == mySession) { p.Kill(); killed++; } } catch { failed++; } finally { p.Dispose(); } }
        Toast(killed > 0 ? name + " kapatıldı" + (killed > 1 ? " (" + killed + " işlem)" : "") : name + " kapatılamadı" + (failed > 0 ? " (yetki yok)" : ""));
    }
    // Force-kill (same as taskkill /F); used by the alert's "Donanı kapat" and by Ctrl+Alt+K
    bool KillPid(int pid, string via = "")
    {
        string n = "?";
        try
        {
            using (Process p = Process.GetProcessById(pid))
            {
                n = p.ProcessName; if (Protected.Contains(n) || pid == Process.GetCurrentProcess().Id) { Toast("Bu sistem işlemi kapatılamaz"); return false; }
                try { p.Kill(); } catch { }
                if (!p.WaitForExit(3000)) RunHidden(Path.Combine(Environment.SystemDirectory, "taskkill.exe"), "/F /T /PID " + pid, 8000);
                p.Refresh();
                if (!p.HasExited && !p.WaitForExit(2000)) { Toast(n + " kapatılamadı (yönetici olarak çalışıyor olabilir)"); return false; }
            }
            Toast(n + " kapatıldı" + via);
            if (curAlertPid == pid) { curAlertPid = 0; Post("alertgone:" + pid); DropRaise(); }
            return true;
        }
        catch (ArgumentException) { Toast("Program zaten kapanmış"); if (curAlertPid == pid) { curAlertPid = 0; Post("alertgone:" + pid); DropRaise(); } return false; }
        catch (Exception ex) { Toast("Kapatılamadı: " + ex.Message); return false; }
    }
    // global hotkey Ctrl+Alt+K: kill the frozen program (the one in the alert, or the frozen window in front)
    bool hotkeyOk; volatile string curAlertKind = "";
    [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr h, int id, uint mods, uint vk);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr h, int id);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    void OnHotkey()
    {
        int target = 0;
        if (curAlertPid != 0 && curAlertKind == "hung") target = curAlertPid;
        else
        {
            IntPtr fg = GetForegroundWindow(); uint pid;
            if (fg != IntPtr.Zero && Native.IsHungAppWindow(fg)) { Native.GetWindowThreadProcessId(fg, out pid); target = (int)pid; }
            else
            {
                // the frozen window may be represented by its "Yanıt Vermiyor" ghost; take the most recent hung top-level window
                Native.EnumWindows(delegate (IntPtr h, IntPtr l) { if (Native.IsWindowVisible(h) && Native.IsHungAppWindow(h)) { uint p2; Native.GetWindowThreadProcessId(h, out p2); target = (int)p2; return false; } return true; }, IntPtr.Zero);
            }
        }
        if (target == 0) { if (!FsStable.AlertGate("Ctrl+Alt+K", "Donmu\u015f program bulunamad\u0131")) RaiseFor(5); Toast("Ctrl+Alt+K: donmuş program bulunamadı"); return; }
        KillPid(target, " (Ctrl+Alt+K)");
    }

    // ------------------------------------------------ freeze / memory watch (background thread)
    void WatchTick()
    {
        try
        {
            List<Tuple<IntPtr, uint, string>> hung = new List<Tuple<IntPtr, uint, string>>();
            HashSet<IntPtr> seen = new HashSet<IntPtr>();
            Native.EnumWindows(delegate (IntPtr h, IntPtr l)
            {
                if (!Native.IsWindowVisible(h) || Native.GetWindow(h, 4) != IntPtr.Zero) return true; // skip owned windows
                if ((Native.GetWindowLong(h, -20) & 0x80) != 0) return true; // tool windows
                StringBuilder sb = new StringBuilder(256); if (Native.GetWindowText(h, sb, 256) == 0) return true;
                if (Native.IsHungAppWindow(h)) { uint pid; Native.GetWindowThreadProcessId(h, out pid); hung.Add(Tuple.Create(h, pid, sb.ToString())); }
                return true;
            }, IntPtr.Zero);
            lock (hungCount)
            {
                foreach (var t in hung)
                {
                    seen.Add(t.Item1); int c; hungCount.TryGetValue(t.Item1, out c); hungCount[t.Item1] = ++c;
                    if (c == 3 && !ignored.Contains((int)t.Item2)) Alert((int)t.Item2, "hung", t.Item3);
                }
                foreach (IntPtr k in hungCount.Keys.Where(k => !seen.Contains(k)).ToList()) hungCount.Remove(k);
            }
            int ap = curAlertPid;
            if (ap != 0)
            {
                bool gone = false; try { using (Process p = Process.GetProcessById(ap)) gone = p.HasExited; } catch { gone = true; }
                if (gone) { curAlertPid = 0; try { BeginInvoke((Action)delegate { Post("alertgone:" + ap); DropRaise(); }); } catch { } }
            }
            if (watchTick % 15 == 0)
            {
                ulong total = Native.Mem().ullTotalPhys; long limit = Math.Max(4L << 30, (long)(total * 0.30));
                int mySession = Process.GetCurrentProcess().SessionId;
                foreach (Process p in Process.GetProcesses())
                {
                    try { if (p.SessionId == mySession && p.PrivateMemorySize64 > limit && !Protected.Contains(p.ProcessName) && !ignored.Contains(p.Id)) { Alert(p.Id, "ram", p.ProcessName + " · " + (p.PrivateMemorySize64 / 1073741824.0).ToString("0.0") + " GB RAM"); } } catch { }
                    finally { p.Dispose(); }
                }
            }
        }
        catch { }
    }
    HashSet<string> alerted = new HashSet<string>(); volatile int curAlertPid;
    void Alert(int pid, string kind, string text)
    {
        string key = kind + pid; lock (alerted) { if (alerted.Contains(key)) return; alerted.Add(key); }
        string name = ""; try { using (Process p = Process.GetProcessById(pid)) name = p.ProcessName; } catch { }
        if (Protected.Contains(name)) return;
        Dictionary<string, object> a = new Dictionary<string, object>(); a["pid"] = pid; a["kind"] = kind; a["name"] = name; a["text"] = text;
        string json = js.Serialize(a);
        curAlertPid = pid; curAlertKind = kind;
        Trace("Alert " + kind + " " + pid);
        try { BeginInvoke((Action)delegate { if (FsStable.AlertGate(kind == "hung" ? (string.IsNullOrEmpty(name) ? text : name) + " yan\u0131t vermiyor" : text, kind == "hung" ? (hotkeyOk ? "Ctrl+Alt+K ile kapatabilirsin" : "Oyundan \u00e7\u0131k\u0131nca widget\u0027tan kapatabilirsin") : "Bellek kullan\u0131m\u0131 y\u00fcksek")) return; Post("alert:" + json); RaiseFor(kind == "hung" ? 120 : 20); }); } catch { }
    }

    void Trace(string t)
    {
#if TESTHOOKS
        try { File.AppendAllText(Path.Combine(baseDir, "trace.log"), DateTime.Now.ToString("HH:mm:ss.fff") + " " + t + "\r\n"); } catch { }
#endif
    }
    void LogErr(string where, Exception ex) { try { File.AppendAllText(Path.Combine(baseDir, "error.log"), DateTime.Now.ToString("s") + " " + where + ": " + ex + "\r\n"); } catch { } }

    void OnMessage(string msg)
    {
        try
        {
            if (msg == "ready") { ready = true; ApplyZoom(); PushCfg(); SendGrowCfg(); }
            else if (FsStable.HandleVisibleRect(this, msg, Pad)) { }   // grow-fix
            else if (msg.StartsWith("h:")) { int h; if (int.TryParse(msg.Substring(2), out h)) SetContentHeight(h); }
            else if (msg == "edit:on") SetEdit(true);
            else if (msg == "edit:off") SetEdit(false);
            else if (msg.StartsWith("grab:")) BeginGrab(msg.Substring(5));
            else if (msg == "fan:cycle") CycleFan();
            else if (msg == "game:toggle") ToggleGame();
            else if (msg == "clean") Clean();
            else if (msg.StartsWith("timer:start:")) { int m; if (int.TryParse(msg.Substring(12), out m)) TimerStart(m); }
            else if (msg == "timer:cancel") TimerCancel();
            else if (msg.StartsWith("drawer:")) { prefs.expanded = msg.EndsWith("1"); SavePrefs(); }
            else if (msg.StartsWith("toggle:auto:")) { prefs.autoMode = msg.EndsWith("1"); SavePrefs(); PushCfg(); if (prefs.autoMode) ApplyAuto(true); }
            else if (msg.StartsWith("toggle:heat:")) { prefs.heatWarn = msg.EndsWith("1"); if (!prefs.heatWarn) autoTurbo = false; SavePrefs(); PushCfg(); }
            else if (msg.StartsWith("procs:")) TopProcs(msg.Substring(6));
            else if (msg.StartsWith("kill:")) KillByName(msg.Substring(5));
            else if (msg.StartsWith("killpid:")) { int pid; if (int.TryParse(msg.Substring(8), out pid)) KillPid(pid); }
            else if (msg.StartsWith("toggle:charge:")) { prefs.chargeWarn = msg.EndsWith("1"); chargeWarned = false; SavePrefs(); PushCfg(); }
            else if (msg.StartsWith("ignore:")) { int pid; if (int.TryParse(msg.Substring(7), out pid)) lock (hungCount) ignored.Add(pid); }
            else if (msg == "alert:closed") { curAlertPid = 0; DropRaise(); }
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
            c.Settings.IsZoomControlEnabled = false; c.Settings.AreBrowserAcceleratorKeysEnabled = false;
            c.SetVirtualHostNameToFolderMapping("sistem-widget.local", Path.Combine(baseDir, "web"), CoreWebView2HostResourceAccessKind.Allow);
            Harden.Web(c, null, "sistem-widget.local");
            ThemeSync.Attach(this, c, null);   // Widget Paketi: shared theme (theme.json)
            Harden.OnDisplayChange(this, delegate { if (FsStable.FullscreenActive()) return; if (!grabTimer.Enabled && !editMode) { Bounds = InflatePad(Fit(DeflatePad(Bounds))); ApplyZoom(); SetContentHeight(contentCss); SendToBottom(); } });   // fsfix
            c.NewWindowRequested += delegate (object s, CoreWebView2NewWindowRequestedEventArgs e) { e.Handled = true; };
            c.WebMessageReceived += delegate (object s, CoreWebView2WebMessageReceivedEventArgs e) { string m = null; try { m = e.TryGetWebMessageAsString(); } catch { } if (m != null) OnMessage(m); };
            c.NavigationCompleted += delegate { FsStable.AttachFade(this, delegate (string j) { try { if (glass != null && glass.Core != null) glass.Core.ExecuteScriptAsync(j); } catch { } }); ApplyZoom(); };   // fsfix: fade-in
            c.Navigate("https://sistem-widget.local/index.html");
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
        Harden.Install("SistemWidget", args);
        bool created;
        using (Mutex mtx = new Mutex(true, "Local\\SistemWidget_WidgetPaketi_SingleInstance", out created))
        {
            if (!created) return; if (!WebView2Check.Ok()) return;
            try { SetProcessDPIAware(); } catch { }
            Application.EnableVisualStyles();
            Application.Run(new WidgetForm(Path.GetDirectoryName(Application.ExecutablePath)));
        }
    }
}
