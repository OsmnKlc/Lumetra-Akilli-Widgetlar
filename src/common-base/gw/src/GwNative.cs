// Native helpers for GuvenlikWidget: TCP tables, Authenticode, recycle bin, process paths, PDH-free bits.
using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;

static class Nat
{
    [DllImport("kernel32.dll", SetLastError = true)] public static extern IntPtr OpenProcess(int access, bool inherit, int pid);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] public static extern bool QueryFullProcessImageName(IntPtr h, int flags, StringBuilder sb, ref int size);
    [DllImport("kernel32.dll")] public static extern bool CloseHandle(IntPtr h);
    [DllImport("user32.dll")] public static extern int GetWindowLong(IntPtr h, int i);
    [DllImport("user32.dll")] public static extern int SetWindowLong(IntPtr h, int i, int v);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint f);
    [DllImport("user32.dll")] public static extern short GetAsyncKeyState(int vKey);
    [DllImport("user32.dll")] public static extern bool ReleaseCapture();
    [DllImport("dwmapi.dll")] public static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int val, int size);
    [DllImport("iphlpapi.dll", SetLastError = true)] static extern uint GetExtendedTcpTable(IntPtr tbl, ref int size, bool order, int af, int cls, int reserved);

    public static string ProcPath(int pid)
    {
        IntPtr h = OpenProcess(0x1000, false, pid); if (h == IntPtr.Zero) return null;
        try { StringBuilder sb = new StringBuilder(1024); int n = sb.Capacity; return QueryFullProcessImageName(h, 0, sb, ref n) ? sb.ToString() : null; }
        finally { CloseHandle(h); }
    }

    public class Conn { public int Pid; public IPAddress Remote; public int RPort; public int State; }
    public static List<Conn> TcpConns()
    {
        List<Conn> l = new List<Conn>();
        foreach (int af in new int[] { 2, 23 })
        {
            int size = 0; GetExtendedTcpTable(IntPtr.Zero, ref size, false, af, 5, 0);
            if (size <= 0) continue; size += 4096;
            IntPtr buf = Marshal.AllocHGlobal(size);
            try
            {
                if (GetExtendedTcpTable(buf, ref size, false, af, 5, 0) != 0) continue;
                int n = Marshal.ReadInt32(buf);
                int rowSize = af == 2 ? 24 : 56; IntPtr p = new IntPtr(buf.ToInt64() + 4);
                for (int i = 0; i < n; i++)
                {
                    IntPtr r = new IntPtr(p.ToInt64() + (long)i * rowSize);
                    Conn c = new Conn();
                    if (af == 2)
                    {
                        c.State = Marshal.ReadInt32(r, 0);
                        c.Remote = new IPAddress((long)(uint)Marshal.ReadInt32(r, 12));
                        int rp = Marshal.ReadInt32(r, 16); c.RPort = ((rp & 0xff) << 8) | ((rp >> 8) & 0xff);
                        c.Pid = Marshal.ReadInt32(r, 20);
                    }
                    else
                    {
                        byte[] a = new byte[16]; Marshal.Copy(new IntPtr(r.ToInt64() + 24), a, 0, 16);
                        c.Remote = new IPAddress(a);
                        if (c.Remote.IsIPv4MappedToIPv6) c.Remote = c.Remote.MapToIPv4();
                        int rp = Marshal.ReadInt32(r, 44); c.RPort = ((rp & 0xff) << 8) | ((rp >> 8) & 0xff);
                        c.State = Marshal.ReadInt32(r, 48); c.Pid = Marshal.ReadInt32(r, 52);
                    }
                    l.Add(c);
                }
            }
            finally { Marshal.FreeHGlobal(buf); }
        }
        return l;
    }
    public static bool IsPublic(IPAddress ip)
    {
        if (IPAddress.IsLoopback(ip)) return false;
        byte[] b = ip.GetAddressBytes();
        if (b.Length == 4)
        {
            if (b[0] == 10 || b[0] == 127 || b[0] == 0 || b[0] >= 224) return false;
            if (b[0] == 172 && b[1] >= 16 && b[1] < 32) return false;
            if (b[0] == 192 && b[1] == 168) return false;
            if (b[0] == 169 && b[1] == 254) return false;
            if (b[0] == 100 && b[1] >= 64 && b[1] < 128) return false;
            return true;
        }
        if (ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.IsIPv6Multicast) return false;
        if ((b[0] & 0xfe) == 0xfc) return false;
        bool zero = true; foreach (byte x in b) if (x != 0) zero = false;
        return !zero;
    }

    // ---- Authenticode (embedded signature; files under Windows are treated as system files)
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] struct WTFILE { public int cbStruct; public string path; public IntPtr hFile; public IntPtr known; }
    [StructLayout(LayoutKind.Sequential)] struct WTDATA { public int cbStruct; public IntPtr policy, sip; public int ui, revoke, union; public IntPtr file; public int stateAction; public IntPtr state, url; public int prov, uiCtx; public IntPtr sigSettings; }
    [DllImport("wintrust.dll", CharSet = CharSet.Unicode)] static extern int WinVerifyTrust(IntPtr hwnd, ref Guid action, ref WTDATA data);
    static Dictionary<string, KeyValuePair<long, bool>> sigCache = new Dictionary<string, KeyValuePair<long, bool>>(StringComparer.OrdinalIgnoreCase);
    public static bool IsSigned(string path)
    {
        long stamp; try { stamp = File.GetLastWriteTimeUtc(path).Ticks; } catch { return true; }
        lock (sigCache) { KeyValuePair<long, bool> kv; if (sigCache.TryGetValue(path, out kv) && kv.Key == stamp) return kv.Value; }
        bool ok = false;
        WTFILE f = new WTFILE(); f.cbStruct = Marshal.SizeOf(typeof(WTFILE)); f.path = path;
        IntPtr pf = Marshal.AllocHGlobal(f.cbStruct);
        try
        {
            Marshal.StructureToPtr(f, pf, false);
            WTDATA d = new WTDATA(); d.cbStruct = Marshal.SizeOf(typeof(WTDATA)); d.ui = 2; d.revoke = 0; d.union = 1; d.file = pf; d.stateAction = 0; d.prov = 0x1000 | 0x10; // cache-only URL retrieval, no revocation network checks
            Guid g = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");
            ok = WinVerifyTrust(new IntPtr(-1), ref g, ref d) == 0;
        }
        catch { ok = true; }
        finally { Marshal.DestroyStructure(pf, typeof(WTFILE)); Marshal.FreeHGlobal(pf); }
        lock (sigCache) sigCache[path] = new KeyValuePair<long, bool>(stamp, ok);
        return ok;
    }

    // ---- recycle bin
    [StructLayout(LayoutKind.Sequential)] struct SHQUERYRBINFO { public int cbSize; public long i64Size; public long i64NumItems; }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SHQueryRecycleBin(string root, ref SHQUERYRBINFO info);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SHEmptyRecycleBin(IntPtr hwnd, string root, int flags);
    public static void BinInfo(out long size, out long count)
    {
        SHQUERYRBINFO i = new SHQUERYRBINFO(); i.cbSize = Marshal.SizeOf(typeof(SHQUERYRBINFO));
        if (SHQueryRecycleBin(null, ref i) == 0) { size = i.i64Size; count = i.i64NumItems; } else { size = -1; count = -1; }
    }
    public static int EmptyBin() { return SHEmptyRecycleBin(IntPtr.Zero, null, 1 | 2 | 4); }

    // ---- send to recycle bin (FOF_ALLOWUNDO; Windows itself warns if a file is too big to be recycled)
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct SHFILEOPSTRUCT { public IntPtr hwnd; public uint wFunc; public string pFrom; public string pTo; public ushort fFlags; public bool fAnyOperationsAborted; public IntPtr hNameMappings; public string lpszProgressTitle; }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SHFileOperation(ref SHFILEOPSTRUCT op);
    public static bool Recycle(string path)
    {
        SHFILEOPSTRUCT op = new SHFILEOPSTRUCT(); op.wFunc = 3; op.pFrom = path + "\0\0";
        op.fFlags = 0x40 | 0x10 | 0x4 | 0x4000 | 0x400; // ALLOWUNDO | NOCONFIRMATION | SILENT | WANTNUKEWARNING | NOERRORUI
        int r = SHFileOperation(ref op);
        return r == 0 && !op.fAnyOperationsAborted && !File.Exists(path) && !Directory.Exists(path);
    }
}
