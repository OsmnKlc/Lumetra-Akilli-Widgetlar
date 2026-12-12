// Hizli Baslatici - always-on pill search bar + smart start panel (WebView2, true per-pixel transparency)
using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;
using Microsoft.Web.WebView2.Core;

static class J
{
    public static JavaScriptSerializer S()
    {
        JavaScriptSerializer s = new JavaScriptSerializer();
        s.MaxJsonLength = int.MaxValue; s.RecursionLimit = 64;
        return s;
    }
    public static string Ser(object o) { return S().Serialize(o); }
    public static Dictionary<string, object> Obj(string s)
    {
        try { return S().Deserialize<Dictionary<string, object>>(s); } catch { return new Dictionary<string, object>(); }
    }
    public static string Str(Dictionary<string, object> d, string k)
    {
        object v; if (d == null || !d.TryGetValue(k, out v) || v == null) return ""; return Convert.ToString(v);
    }
    public static int Int(Dictionary<string, object> d, string k, int def)
    {
        object v; if (d == null || !d.TryGetValue(k, out v) || v == null) return def;
        try { return Convert.ToInt32(v); } catch { return def; }
    }
    public static bool Bool(Dictionary<string, object> d, string k)
    {
        object v; if (d == null || !d.TryGetValue(k, out v) || v == null) return false;
        try { return Convert.ToBoolean(v); } catch { return false; }
    }
    public static List<string> List(Dictionary<string, object> d, string k)
    {
        List<string> r = new List<string>(); object v;
        if (d == null || !d.TryGetValue(k, out v) || v == null) return r;
        System.Collections.IEnumerable e = v as System.Collections.IEnumerable;
        if (e == null || v is string) return r;
        foreach (object o in e) if (o != null) r.Add(Convert.ToString(o));
        return r;
    }
}

static class Norm
{
    public static string N(string s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        StringBuilder b = new StringBuilder(s.Length);
        foreach (char ch in s)
        {
            char c = ch;
            switch (c)
            {
                case 'I': c = 'i'; break; case 'İ': c = 'i'; break; case 'ı': c = 'i'; break;
                case 'Ş': case 'ş': c = 's'; break; case 'Ğ': case 'ğ': c = 'g'; break;
                case 'Ü': case 'ü': c = 'u'; break; case 'Ö': case 'ö': c = 'o'; break;
                case 'Ç': case 'ç': c = 'c'; break;
                default: c = char.ToLowerInvariant(c); break;
            }
            b.Append(c);
        }
        return b.ToString();
    }
}

// ------------------------------------------------------------------ shell helpers (STA only)
static class ShellX
{
    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItemImageFactory { [PreserveSig] int GetImage(SIZE size, int flags, out IntPtr phbm); }
    [StructLayout(LayoutKind.Sequential)] struct SIZE { public int cx, cy; public SIZE(int x, int y) { cx = x; cy = y; } }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    static extern void SHCreateItemFromParsingName(string path, IntPtr pbc, [MarshalAs(UnmanagedType.LPStruct)] Guid riid, [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory ppv);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr h);
    [DllImport("gdi32.dll")] static extern int GetObject(IntPtr h, int n, ref BITMAP bm);
    [DllImport("gdi32.dll")] static extern int GetDIBits(IntPtr hdc, IntPtr hbm, uint start, uint lines, byte[] bits, ref BITMAPINFOHEADER bi, uint usage);
    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr h);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr h, IntPtr dc);
    [StructLayout(LayoutKind.Sequential)] struct BITMAP { public int bmType, bmWidth, bmHeight, bmWidthBytes; public ushort bmPlanes, bmBitsPixel; public IntPtr bmBits; }
    [StructLayout(LayoutKind.Sequential)] struct BITMAPINFOHEADER { public int biSize, biWidth, biHeight; public short biPlanes, biBitCount; public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant; }
    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)] static extern int AssocQueryString(int flags, int str, string assoc, string extra, StringBuilder outp, ref int len);

    public static Bitmap GetImage(string parsingName, int size, bool thumb)
    {
        IShellItemImageFactory f = null; IntPtr hbm = IntPtr.Zero;
        try
        {
            SHCreateItemFromParsingName(parsingName, IntPtr.Zero, typeof(IShellItemImageFactory).GUID, out f);
            int flags = thumb ? (0x8 | 0x1) : (0x4 | 0x1);
            if (f.GetImage(new SIZE(size, size), flags, out hbm) != 0 || hbm == IntPtr.Zero) return null;
            return FromHbm(hbm);
        }
        catch { return null; }
        finally { if (hbm != IntPtr.Zero) DeleteObject(hbm); if (f != null) Marshal.ReleaseComObject(f); }
    }

    static Bitmap FromHbm(IntPtr hbm)
    {
        BITMAP bm = new BITMAP();
        GetObject(hbm, Marshal.SizeOf(typeof(BITMAP)), ref bm);
        int w = bm.bmWidth, h = Math.Abs(bm.bmHeight);
        if (w <= 0 || h <= 0) return null;
        BITMAPINFOHEADER bi = new BITMAPINFOHEADER();
        bi.biSize = Marshal.SizeOf(typeof(BITMAPINFOHEADER)); bi.biWidth = w; bi.biHeight = -h; bi.biPlanes = 1; bi.biBitCount = 32;
        byte[] px = new byte[w * h * 4];
        IntPtr dc = GetDC(IntPtr.Zero);
        try { GetDIBits(dc, hbm, 0, (uint)h, px, ref bi, 0); } finally { ReleaseDC(IntPtr.Zero, dc); }
        bool anyAlpha = false;
        for (int i = 3; i < px.Length; i += 4) if (px[i] != 0) { anyAlpha = true; break; }
        if (!anyAlpha) for (int i = 3; i < px.Length; i += 4) px[i] = 255;
        Bitmap b = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
        BitmapData d = b.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
        for (int y = 0; y < h; y++) Marshal.Copy(px, y * w * 4, new IntPtr(d.Scan0.ToInt64() + (long)y * d.Stride), w * 4);
        b.UnlockBits(d);
        return b;
    }

    public static string FriendlyApp(string ext)
    {
        try
        {
            StringBuilder sb = new StringBuilder(512); int n = 512;
            if (AssocQueryString(0, 4, ext, null, sb, ref n) == 0) return sb.ToString();
        }
        catch { }
        return "";
    }

    static object wsh;
    public static string[] ResolveLnk(string lnk)
    {
        try
        {
            if (wsh == null) wsh = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
            dynamic sc = ((dynamic)wsh).CreateShortcut(lnk);
            string t = sc.TargetPath; string a = sc.Arguments;
            return new string[] { t ?? "", a ?? "" };
        }
        catch { return new string[] { "", "" }; }
    }

    public static List<string[]> AppsFolder()
    {
        List<string[]> r = new List<string[]>();
        try
        {
            dynamic sh = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application"));
            dynamic folder = sh.NameSpace("shell:::{4234d49b-0245-4df3-b780-3893943456e1}");
            foreach (dynamic it in folder.Items())
            {
                try { string n = it.Name; string p = it.Path; if (!string.IsNullOrEmpty(n) && !string.IsNullOrEmpty(p)) r.Add(new string[] { n, p }); } catch { }
            }
        }
        catch { }
        return r;
    }

    [DllImport("shell32.dll")] static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid id, uint flags, IntPtr token, out IntPtr path);
    public static string ExpandKnown(string p)
    {
        if (string.IsNullOrEmpty(p) || p[0] != '{' || p.Length < 38) return p;
        try
        {
            Guid g = new Guid(p.Substring(0, 38)); IntPtr s;
            if (SHGetKnownFolderPath(g, 0, IntPtr.Zero, out s) == 0)
            {
                string root = Marshal.PtrToStringUni(s); Marshal.FreeCoTaskMem(s);
                return root + p.Substring(38);
            }
        }
        catch { }
        return p;
    }
}

// ------------------------------------------------------------------ index
class AppItem
{
    public string id, name, launch, target, cat, ic, cover, src, folder;
    public bool store, hidden;
    public int cnt; public long last;
}

class FEntry { public string name, norm, path; public bool dir; public long mt; }

class Indexer
{
    public volatile List<AppItem> Apps = new List<AppItem>();
    public volatile List<FEntry> Files = new List<FEntry>();
    public volatile bool Ready;
    public string BaseDir, IconDir, SteamDir;
    public string Status = "";
    public Action OnChanged;
    public Func<Action, bool> RunSta;
    int running;

    static readonly string[] SkipDirs = { "node_modules", ".git", ".svn", "library", "temp", "obj", "intermediate", "saved", "deriveddatacache", "__pycache__", ".vs", ".idea", "packages", "cache", "logs", "shadercache", ".gradle", "build-cache" };

    public Indexer(string baseDir)
    {
        BaseDir = baseDir; IconDir = Path.Combine(baseDir, "cache", "icons");
        Directory.CreateDirectory(IconDir);
        try { SteamDir = Convert.ToString(Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null)); } catch { }
        if (!string.IsNullOrEmpty(SteamDir)) SteamDir = SteamDir.Replace('/', '\\');
    }

    public static long Ms(DateTime utc) { return (long)(utc - new DateTime(1970, 1, 1)).TotalMilliseconds; }

    public static string Md5(string s)
    {
        using (MD5 m = MD5.Create())
        {
            byte[] h = m.ComputeHash(Encoding.UTF8.GetBytes(s ?? ""));
            StringBuilder b = new StringBuilder(); for (int i = 0; i < 8; i++) b.Append(h[i].ToString("x2")); return b.ToString();
        }
    }

    public string Icon(string parsing)
    {
        string fn = Md5(parsing) + ".png"; string full = Path.Combine(IconDir, fn);
        string stamp = Path.Combine(IconDir, ".clean2");
        if (!File.Exists(stamp))
        {
            try { IconPx.ReprocessFolder(IconDir); File.WriteAllText(stamp, "2"); } catch { try { File.WriteAllText(stamp, "2"); } catch { } }
        }
        if (File.Exists(full)) return fn;
        string res = null;
        RunSta(delegate
        {
            Bitmap b = null;
            try
            {
                b = UwpIcon.TryUnplated(parsing);
                if (b == null) b = ShellX.GetImage(parsing, 256, false);
                if (b == null) b = ShellX.GetImage(parsing, 64, false);
                if (b != null)
                {
                    using (b)
                    using (Bitmap c = IconPx.Clean(b))
                    { IconPx.SavePng(c, full); res = fn; }
                    b = null;
                }
            }
            catch { if (b != null) try { b.Dispose(); } catch { } }
        });
        return res;
    }

    Dictionary<string, int> uaCount = new Dictionary<string, int>();
    Dictionary<string, long> uaLast = new Dictionary<string, long>();

    static string Rot13(string s)
    {
        char[] a = s.ToCharArray();
        for (int i = 0; i < a.Length; i++)
        {
            char c = a[i];
            if (c >= 'a' && c <= 'z') a[i] = (char)('a' + (c - 'a' + 13) % 26);
            else if (c >= 'A' && c <= 'Z') a[i] = (char)('A' + (c - 'A' + 13) % 26);
        }
        return new string(a);
    }

    void LoadUserAssist()
    {
        uaCount.Clear(); uaLast.Clear();
        foreach (string g in new string[] { "{CEBFF5CD-ACE2-4F4F-9178-9926F41749EA}", "{F4E57C4B-2036-45F0-A9AB-443BCFE33D9F}" })
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\UserAssist\" + g + @"\Count"))
                {
                    if (k == null) continue;
                    foreach (string vn in k.GetValueNames())
                    {
                        byte[] d = k.GetValue(vn) as byte[]; if (d == null || d.Length < 68) continue;
                        string raw = Rot13(vn);
                        int cnt = BitConverter.ToInt32(d, 4); long ft = BitConverter.ToInt64(d, 60);
                        long ms = 0; try { if (ft > 0) ms = Ms(DateTime.FromFileTimeUtc(ft)); } catch { }
                        foreach (string name0 in new string[] { raw, ShellX.ExpandKnown(raw) })
                        {
                            string name = name0.ToLowerInvariant();
                            int oc; uaCount[name] = uaCount.TryGetValue(name, out oc) ? Math.Max(oc, cnt) : cnt;
                            long ol; if (!uaLast.TryGetValue(name, out ol) || ms > ol) uaLast[name] = ms;
                        }
                    }
                }
            }
            catch { }
        }
    }

    void Usage(AppItem a, params string[] keys)
    {
        foreach (string k0 in keys)
        {
            if (string.IsNullOrEmpty(k0)) continue;
            string k = k0.ToLowerInvariant();
            int c; long l;
            if (uaCount.TryGetValue(k, out c)) a.cnt = Math.Max(a.cnt, c);
            if (uaLast.TryGetValue(k, out l)) a.last = Math.Max(a.last, l);
        }
    }

    static readonly string[][] Rules = {
        new string[] { "Oyunlar", "steam", "epic games", "ubisoft", "uplay", "riot", "valorant", "battle.net", "blizzard", "ea app", "origin", "gog galaxy", "rockstar", "xbox", "marvel", "minecraft", "roblox", "\\games\\", "\\steamapps\\", "game launcher", "skyrim", "bannerlord", "witcher", "battlefield", "assassin", "medieval dynasty", "kingdom come", "oxygen not included" },
        new string[] { "Geliştirme", "cursor", "visual studio", "vs code", "\\microsoft vs code", "git bash", "git gui", "\\git\\", "github", "unity", "unreal", "godot", "android studio", "python", "node.js", "nodejs", "docker", "postman", "sql", "jetbrains", "intellij", "pycharm", "rider", "notepad++", "sublime", "wsl", "ubuntu", "putty", "winscp", "filezilla", "heidisql", "dbeaver", "dotnet", "java", "platform-tools", "sourcetree" },
        new string[] { "İnternet", "chrome", "edge", "firefox", "opera", "brave", "vivaldi", "discord", "whatsapp", "telegram", "zoom", "teams", "skype", "signal", "qbittorrent", "utorrent", "bittorrent", "anydesk", "teamviewer", "parsec", "dropbox", "google drive", "slack", "proton", "vpn", "messenger", "instagram", "tiktok", "twitter", "netflix", "youtube", "download manager" },
        new string[] { "Medya", "spotify", "vlc", "obs", "camtasia", "fotoğraflar", "photos", "media player", "medya oynatıcı", "film", "movies", "müzik", "music", "paint", "photoshop", "premiere", "after effects", "lightroom", "audacity", "blender", "wallpaper engine", "capcut", "davinci", "gimp", "krita", "clipchamp", "kamera", "camera", "potplayer", "mpc-hc", "kmplayer", "foobar", "itunes", "aimp", "handbrake", "shotcut", "kdenlive", "broadcast", "ses kaydedici", "sound recorder", "voicemeeter", "imobie", "anytrans", "phototrans" },
        new string[] { "Ofis", "word", "excel", "powerpoint", "outlook", "onenote", "access", "publisher", "acrobat", "pdf", "libreoffice", "openoffice", "notion", "obsidian", "takvim", "calendar", "posta", "mail", "to do", "yapılacaklar", "sticky", "yapışkan", "evernote", "wps", "office", "visio" },
        new string[] { "Sistem araçları", "ayarlar", "settings", "denetim masası", "control panel", "görev yöneticisi", "task manager", "terminal", "komut istemi", "command prompt", "powershell", "kayıt defteri", "regedit", "disk", "defrag", "birleştir", "temizle", "cleanup", "hizmetler", "services", "olay görüntüleyicisi", "event viewer", "bilgisayar yönetimi", "computer management", "sistem yapılandırma", "system configuration", "sistem bilgi", "system information", "kaynak izleyicisi", "resource monitor", "performans", "performance", "windows araçları", "windows tools", "kurtarma", "recovery", "odbc", "iscsi", "ekran alıntısı", "snipping", "hesap makinesi", "calculator", "not defteri", "notepad", "dosya gezgini", "file explorer", "nvidia", "amd software", "intel", "realtek", "armoury", "afterburner", "hwinfo", "cpu-z", "gpu-z", "crystaldisk", "7-zip", "winrar", "everything", "powertoys", "ccleaner", "malwarebytes", "defender", "güvenlik", "security", "sürücü", "driver", "uzak masaüstü", "remote desktop", "karakter eşlem", "character map", "büyüteç", "magnifier", "ekran klavyesi", "on-screen keyboard", "yazıcı", "quick assist", "hızlı yardım", "widget" }
    };

    static readonly string[] Junk = { "uninstall", "kaldir", "readme", "benioku", "help", "yardim", "documentation", "release notes", "manual", "website", "web sitesi", "license", "lisans", "changelog", "what's new", "support", "destek", "safe mode", "guvenli mod", "debug" };

    static string Categorize(string name, string target, string folder, bool store, bool game)
    {
        if (game) return "Oyunlar";
        string hay = " " + (name + " | " + (target ?? "") + " | " + (folder ?? "")).ToLowerInvariant() + " ";
        foreach (string[] r in Rules)
            for (int i = 1; i < r.Length; i++)
                if (hay.Contains(r[i])) return r[0];
        return store ? "Market" : "Programlar";
    }

    public void Run()
    {
        if (Interlocked.Exchange(ref running, 1) == 1) return;
        try
        {
            Status = "Uygulamalar taranıyor";
            BuildApps();
            Ready = true;
            if (OnChanged != null) OnChanged();
            Status = "Dosyalar taranıyor";
            BuildFiles();
            Status = "";
            if (OnChanged != null) OnChanged();
        }
        catch (Exception ex) { Status = ""; Log(ex.ToString()); }
        finally { Interlocked.Exchange(ref running, 0); }
    }

    public void Log(string s) { try { File.AppendAllText(Path.Combine(BaseDir, "error.log"), DateTime.Now + " " + s + "\r\n"); } catch { } }

    void BuildApps()
    {
        LoadUserAssist();
        Dictionary<string, string[]> lnk = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        List<string> roots = new List<string> {
            Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu),
            Environment.GetFolderPath(Environment.SpecialFolder.StartMenu) };
        List<string> lnkFiles = new List<string>();
        foreach (string r in roots)
        {
            try { lnkFiles.AddRange(Directory.GetFiles(r, "*.lnk", SearchOption.AllDirectories)); } catch { }
            try { lnkFiles.AddRange(Directory.GetFiles(r, "*.url", SearchOption.AllDirectories)); } catch { }
        }
        RunSta(delegate
        {
            foreach (string f in lnkFiles)
            {
                string n = Path.GetFileNameWithoutExtension(f);
                string folder = Path.GetFileName(Path.GetDirectoryName(f));
                string t = f.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) ? ShellX.ResolveLnk(f)[0] : ReadUrl(f);
                if (!lnk.ContainsKey(n)) lnk[n] = new string[] { t, folder, f };
            }
        });

        List<string[]> af = null;
        RunSta(delegate { af = ShellX.AppsFolder(); });
        List<AppItem> list = new List<AppItem>();
        HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (AppItem g in SteamGames()) { if (seen.Add(Norm.N(g.name))) list.Add(g); }
        foreach (AppItem g in EpicGames()) { if (seen.Add(Norm.N(g.name))) list.Add(g); }

        foreach (string[] it in af ?? new List<string[]>())
        {
            string name = it[0], id = it[1];
            string nn = Norm.N(name);
            if (seen.Contains(nn)) continue;
            AppItem a = new AppItem();
            a.id = id; a.name = name; a.launch = "shell:AppsFolder\\" + id; a.src = "start";
            a.store = id.Contains("!") && !id.Contains("\\");
            string exp = ShellX.ExpandKnown(id);
            string[] l;
            if (lnk.TryGetValue(name, out l)) { a.target = l[0]; a.folder = l[1]; }
            else if (exp.Contains(":\\")) a.target = exp;
            string t = a.target ?? "";
            bool steamUrl = t.StartsWith("steam://", StringComparison.OrdinalIgnoreCase) || id.StartsWith("steam://", StringComparison.OrdinalIgnoreCase);
            if (!steamUrl && (id.StartsWith("http", StringComparison.OrdinalIgnoreCase) || t.StartsWith("http", StringComparison.OrdinalIgnoreCase))) continue;
            a.hidden = Junk.Any(j => nn.Contains(j));
            a.cat = Categorize(name, t, a.folder, a.store, steamUrl);
            Usage(a, id, exp, t);
            seen.Add(nn);
            list.Add(a);
        }
        foreach (AppItem a in list)
        {
            if (a.ic != null) continue;
            string p = a.src == "start" ? "shell:AppsFolder\\" + a.id : a.target;
            if (!string.IsNullOrEmpty(p)) a.ic = Icon(p);
        }
        Apps = list;
    }

    static string ReadUrl(string f)
    {
        try { foreach (string line in File.ReadAllLines(f)) if (line.StartsWith("URL=", StringComparison.OrdinalIgnoreCase)) return line.Substring(4).Trim(); } catch { }
        return "";
    }

    static readonly string[] NotGames = { "wallpaper engine", "soundtrack", "dedicated server", "sdk", "steamvr" };

    List<AppItem> SteamGames()
    {
        List<AppItem> r = new List<AppItem>();
        if (string.IsNullOrEmpty(SteamDir) || !Directory.Exists(SteamDir)) return r;
        List<string> libs = new List<string> { SteamDir };
        try
        {
            string vdf = File.ReadAllText(Path.Combine(SteamDir, "steamapps", "libraryfolders.vdf"));
            foreach (Match m in Regex.Matches(vdf, "\"path\"\\s+\"([^\"]+)\""))
            {
                string p = m.Groups[1].Value.Replace("\\\\", "\\");
                if (!libs.Any(x => string.Equals(x.TrimEnd('\\'), p.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))) libs.Add(p);
            }
        }
        catch { }
        string steamExe = Path.Combine(SteamDir, "steam.exe");
        string cache = Path.Combine(SteamDir, "appcache", "librarycache");
        foreach (string lib in libs)
        {
            string sa = Path.Combine(lib, "steamapps");
            string[] mans; try { mans = Directory.GetFiles(sa, "appmanifest_*.acf"); } catch { continue; }
            foreach (string mf in mans)
            {
                try
                {
                    string t = File.ReadAllText(mf);
                    Match id = Regex.Match(t, "\"appid\"\\s+\"(\\d+)\""); Match nm = Regex.Match(t, "\"name\"\\s+\"([^\"]+)\"");
                    Match dir = Regex.Match(t, "\"installdir\"\\s+\"([^\"]+)\"");
                    if (!id.Success || !nm.Success) continue;
                    string name = nm.Groups[1].Value; string ln = name.ToLowerInvariant();
                    if (ln.Contains("steamworks common") || ln.Contains("redistributable") || ln.Contains("proton") || ln.Contains("steam linux runtime")) continue;
                    bool notGame = NotGames.Any(x => ln.Contains(x));
                    string appid = id.Groups[1].Value;
                    AppItem a = new AppItem();
                    a.id = "steam:" + appid; a.name = name; a.src = "steam";
                    a.launch = "steam://rungameid/" + appid;
                    a.target = dir.Success ? Path.Combine(sa, "common", dir.Groups[1].Value) : steamExe;
                    a.cat = notGame ? "Medya" : "Oyunlar";
                    if (File.Exists(Path.Combine(cache, appid, "library_600x900.jpg"))) a.cover = appid + "/library_600x900.jpg";
                    else if (File.Exists(Path.Combine(cache, appid + "_library_600x900.jpg"))) a.cover = appid + "_library_600x900.jpg";
                    string ico = null;
                    try { if (Directory.Exists(a.target)) { string[] ex = Directory.GetFiles(a.target, "*.exe"); if (ex.Length > 0) ico = ex.OrderByDescending(e => new FileInfo(e).Length).First(); } } catch { }
                    a.ic = Icon(ico ?? steamExe);
                    Usage(a, "steam://rungameid/" + appid);
                    r.Add(a);
                }
                catch { }
            }
        }
        try
        {
            string ud = Path.Combine(SteamDir, "userdata");
            foreach (string u in Directory.GetDirectories(ud))
            {
                string lc = Path.Combine(u, "config", "localconfig.vdf");
                if (!File.Exists(lc)) continue;
                string t = File.ReadAllText(lc);
                foreach (AppItem a in r)
                {
                    string appid = a.id.Substring(6);
                    Match pos = Regex.Match(t, "\"" + appid + "\"\\s*\\{");
                    if (!pos.Success) continue;
                    int end = Math.Min(t.Length, pos.Index + 2500);
                    Match m = Regex.Match(t.Substring(pos.Index, end - pos.Index), "\"LastPlayed\"\\s+\"(\\d+)\"");
                    if (m.Success) { long s = long.Parse(m.Groups[1].Value) * 1000; if (s > a.last) a.last = s; a.cnt = Math.Max(a.cnt, 1); }
                }
            }
        }
        catch { }
        return r;
    }

    List<AppItem> EpicGames()
    {
        List<AppItem> r = new List<AppItem>();
        string dir = @"C:\ProgramData\Epic\EpicGamesLauncher\Data\Manifests";
        string[] fs; try { fs = Directory.GetFiles(dir, "*.item"); } catch { return r; }
        foreach (string f in fs)
        {
            try
            {
                Dictionary<string, object> d = J.Obj(File.ReadAllText(f));
                string name = J.Str(d, "DisplayName"), app = J.Str(d, "AppName"), loc = J.Str(d, "InstallLocation"), exe = J.Str(d, "LaunchExecutable");
                if (name == "" || app == "") continue;
                AppItem a = new AppItem();
                a.id = "epic:" + app; a.name = name; a.src = "epic"; a.cat = "Oyunlar";
                a.launch = "com.epicgames.launcher://apps/" + app + "?action=launch&silent=true";
                a.target = Path.Combine(loc, exe);
                if (File.Exists(a.target)) a.ic = Icon(a.target);
                Usage(a, a.target);
                r.Add(a);
            }
            catch { }
        }
        return r;
    }

    public List<string[]> Roots()
    {
        string up = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        List<string[]> r = new List<string[]>();
        r.Add(new string[] { Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "4" });
        r.Add(new string[] { Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory), "2" });
        r.Add(new string[] { docs, "6" });
        r.Add(new string[] { Path.Combine(up, "Downloads"), "4" });
        r.Add(new string[] { Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "4" });
        r.Add(new string[] { Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "3" });
        r.Add(new string[] { Environment.GetFolderPath(Environment.SpecialFolder.MyMusic), "3" });
        r.Add(new string[] { Path.Combine(up, "Projects"), "5" });
        r.Add(new string[] { Path.Combine(up, "OneDrive"), "3" });
        r.Add(new string[] { @"D:\", "3" });
        return r;
    }

    void BuildFiles()
    {
        List<FEntry> list = new List<FEntry>(40000);
        HashSet<string> visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string[] r in Roots())
        {
            if (string.IsNullOrEmpty(r[0]) || !Directory.Exists(r[0])) continue;
            Walk(new DirectoryInfo(r[0]), int.Parse(r[1]), list, visited);
            if (list.Count > 120000) break;
        }
        Files = list;
    }

    void Walk(DirectoryInfo d, int depth, List<FEntry> list, HashSet<string> visited)
    {
        if (depth < 0 || list.Count > 120000) return;
        if (!visited.Add(d.FullName.TrimEnd('\\'))) return;
        FileSystemInfo[] items;
        try { items = d.GetFileSystemInfos(); } catch { return; }
        foreach (FileSystemInfo fi in items)
        {
            try
            {
                FileAttributes a = fi.Attributes;
                if ((a & FileAttributes.Hidden) != 0 || (a & FileAttributes.System) != 0) continue;
                string n = fi.Name;
                if (n.StartsWith(".") || n.StartsWith("~$") || n.StartsWith("$")) continue;
                bool dir = (a & FileAttributes.Directory) != 0;
                if (visited.Contains(fi.FullName.TrimEnd('\\'))) continue;
                FEntry e = new FEntry(); e.name = n; e.norm = Norm.N(n); e.path = fi.FullName; e.dir = dir;
                try { e.mt = Ms(fi.LastWriteTimeUtc); } catch { }
                list.Add(e);
                if (dir && Array.IndexOf(SkipDirs, n.ToLowerInvariant()) < 0) Walk((DirectoryInfo)fi, depth - 1, list, visited);
            }
            catch { }
        }
    }

    public List<Dictionary<string, object>> SearchFiles(string q, int maxFiles, int maxDirs)
    {
        string nq = Norm.N(q).Trim();
        List<Dictionary<string, object>> res = new List<Dictionary<string, object>>();
        if (nq.Length == 0) return res;
        string[] toks = nq.Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
        List<KeyValuePair<double, FEntry>> hits = new List<KeyValuePair<double, FEntry>>();
        List<FEntry> files = Files;
        long now = Ms(DateTime.UtcNow);
        foreach (FEntry e in files)
        {
            double s = 0; bool ok = true;
            foreach (string t in toks)
            {
                int i = e.norm.IndexOf(t, StringComparison.Ordinal);
                if (i < 0) { ok = false; break; }
                if (i == 0) s += 30; else { char p = e.norm[i - 1]; s += (p == ' ' || p == '_' || p == '-' || p == '.' || p == '(') ? 20 : 8; }
            }
            if (!ok) continue;
            if (e.norm == nq || Path.GetFileNameWithoutExtension(e.norm) == nq) s += 40;
            s -= e.name.Length * 0.15;
            double ageDays = (now - e.mt) / 86400000.0; if (ageDays < 0) ageDays = 0;
            s += Math.Max(0, 12 - Math.Log(1 + ageDays) * 2.2);
            hits.Add(new KeyValuePair<double, FEntry>(s, e));
        }
        hits.Sort((a, b) => b.Key.CompareTo(a.Key));
        int nf = 0, nd = 0;
        foreach (KeyValuePair<double, FEntry> h in hits)
        {
            if (h.Value.dir) { if (nd >= maxDirs) continue; nd++; } else { if (nf >= maxFiles) continue; nf++; }
            res.Add(FileDict(h.Value.path, h.Value.dir, h.Value.mt));
            if (nf >= maxFiles && nd >= maxDirs) break;
        }
        return res;
    }

    public static Dictionary<string, object> FileDict(string path, bool dir, long mt)
    {
        Dictionary<string, object> d = new Dictionary<string, object>();
        d["path"] = path; d["name"] = Path.GetFileName(path.TrimEnd('\\')); d["dir"] = dir; d["mt"] = mt;
        string par = ""; try { par = Path.GetDirectoryName(path.TrimEnd('\\')) ?? ""; } catch { }
        d["parent"] = par;
        d["ext"] = dir ? "" : Path.GetExtension(path).ToLowerInvariant();
        return d;
    }
}

// ------------------------------------------------------------------ the window
class LauncherForm : Form
{
    const int WM_MOUSEACTIVATE = 0x0021, MA_ACTIVATE = 1, WM_WINDOWPOSCHANGING = 0x0046, WM_HOTKEY = 0x0312;
    const uint SWP_NOSIZE = 0x0001, SWP_NOMOVE = 0x0002, SWP_NOZORDER = 0x0004, SWP_NOACTIVATE = 0x0010;
    static readonly IntPtr HWND_BOTTOM = new IntPtr(1), HWND_TOPMOST = new IntPtr(-1), HWND_NOTOPMOST = new IntPtr(-2);
    public const int WinW = 668;
    public const int IdleH = 84;

    [StructLayout(LayoutKind.Sequential)] struct WINDOWPOS { public IntPtr hwnd, hwndInsertAfter; public int x, y, cx, cy; public uint flags; }
    [StructLayout(LayoutKind.Sequential)] struct TRACKMOUSEEVENT { public int cbSize, dwFlags; public IntPtr hwndTrack; public int dwHoverTime; }
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int L, T, R, B; }
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint f);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vKey);
    [DllImport("user32.dll")] static extern bool ReleaseCapture();
    [DllImport("user32.dll")] static extern IntPtr SetCursor(IntPtr c);
    [DllImport("user32.dll")] static extern IntPtr LoadCursor(IntPtr inst, int id);
    [DllImport("user32.dll")] static extern bool TrackMouseEvent(ref TRACKMOUSEEVENT t);
    [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr h, int id, uint mods, uint vk);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr h, int id);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] static extern bool AttachThreadInput(uint a, uint b, bool attach);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(int pid);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsWindow(IntPtr h);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, int cmd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder sb, int n);
    delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc cb, IntPtr l);
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int val, int size);
    [DllImport("dcomp.dll")] static extern int DCompositionCreateDevice2(IntPtr renderingDevice, ref Guid iid, out IntPtr dev);
    [ComImport, Guid("4D93059D-097B-4651-9A60-F0F25116E2F3"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)] interface IDCompositionVisual { }
    [ComImport, Guid("EACDD04C-117E-4E17-88F4-D1B12B0E3D89"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)] interface IDCompositionTarget { [PreserveSig] int SetRoot(IDCompositionVisual v); }
    [ComImport, Guid("C37EA93A-E7AA-450D-B16F-9746CB0407F3"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDCompositionDevice
    {
        [PreserveSig] int Commit(); [PreserveSig] int WaitForCommitCompletion(); [PreserveSig] int GetFrameStatistics(IntPtr stats);
        [PreserveSig] int CreateTargetForHwnd(IntPtr hwnd, [MarshalAs(UnmanagedType.Bool)] bool topmost, out IDCompositionTarget target);
        [PreserveSig] int CreateVisual(out IDCompositionVisual visual);
    }

    CoreWebView2CompositionController comp; CoreWebView2 core;
    IDCompositionDevice dcDevice; IDCompositionTarget dcTarget; IDCompositionVisual dcVisual;
    bool tracking; IntPtr popupWnd;
    static readonly uint myPid = (uint)Process.GetCurrentProcess().Id;
    string baseDir, dataDir;
    public bool isOpen; public bool auxOpen; bool grabbing; Point grabStart; Point grabLoc; bool suppressClose;
    // ------------------------------------------------------------------ keyboard (low-level hook while the panel is open)
    delegate IntPtr LLProc(int nCode, IntPtr wParam, IntPtr lParam);
    [StructLayout(LayoutKind.Sequential)] struct KBDLLHOOKSTRUCT { public uint vkCode, scanCode, flags, time; public UIntPtr dwExtraInfo; }
    [DllImport("user32.dll", SetLastError = true)] static extern IntPtr SetWindowsHookEx(int idHook, LLProc lpfn, IntPtr hMod, uint dwThreadId);
    [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr hhk);
    [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] static extern bool GetKeyboardState(byte[] state);
    [DllImport("user32.dll")] static extern IntPtr GetKeyboardLayout(uint idThread);
    [DllImport("user32.dll")] static extern int ToUnicodeEx(uint wVirtKey, uint wScanCode, byte[] lpKeyState, [Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pwszBuff, int cchBuff, uint wFlags, IntPtr dwhkl);
    [DllImport("kernel32.dll")] static extern IntPtr GetModuleHandle(string name);
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr h, uint flags);
    IntPtr kbHook; LLProc kbProc; bool[] swallowed = new bool[256];

    void InstallKeyboardHook()
    {
        if (kbHook != IntPtr.Zero) return;
        kbProc = KbProc;
        kbHook = SetWindowsHookEx(13, kbProc, GetModuleHandle(null), 0);
        if (kbHook == IntPtr.Zero) idx.Log("Klavye kancasi kurulamadi: " + Marshal.GetLastWin32Error());
    }

    bool IsOurs(IntPtr h)
    {
        if (h == IntPtr.Zero) return false;
        if (h == Handle || h == popupWnd) return true;
        uint pid; GetWindowThreadProcessId(h, out pid);
        if (pid == myPid) return true;
        IntPtr root = GetAncestor(h, 2);
        return root == Handle || (popupWnd != IntPtr.Zero && root == popupWnd);
    }

    IntPtr KbProc(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            try
            {
                KBDLLHOOKSTRUCT k = (KBDLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(KBDLLHOOKSTRUCT));
                int msg = wParam.ToInt32();
                bool down = msg == 0x0100 || msg == 0x0104, up = msg == 0x0101 || msg == 0x0105;
                int vk = (int)k.vkCode;
                if ((up || down) && vk >= 0 && vk < 256 && swallowed[vk])
                {
                    if (up) swallowed[vk] = false;
                    return (IntPtr)1;
                }
                if (down && (isOpen || auxOpen) && vk == 0xE7 && k.scanCode != 0)
                {
                    // Unicode packet (SendInput KEYEVENTF_UNICODE, some IMEs / on-screen keyboard)
                    swallowed[vk] = true;
                    Post("ch:" + (int)k.scanCode);
                    return (IntPtr)1;
                }
                if (down && !isOpen && !auxOpen)
                {
                    // Panel closed but our bar is the foreground window: typing starts a search (first letter must not be lost).
                    IntPtr fg0 = GetForegroundWindow();
                    if (!IsOurs(fg0)) return CallNextHookEx(kbHook, nCode, wParam, lParam);
                    bool mod0 = vk == 0x10 || vk == 0x11 || vk == 0x12 || vk == 0x5B || vk == 0x5C || (vk >= 0xA0 && vk <= 0xA5) || vk == 0x14;
                    if (mod0 || (vk >= 0x70 && vk <= 0x87)) return CallNextHookEx(kbHook, nCode, wParam, lParam);
                    byte[] st0 = new byte[256]; GetKeyboardState(st0);
                    bool c0 = (st0[0x11] & 0x80) != 0, a0 = (st0[0x12] & 0x80) != 0, w0 = (st0[0x5B] & 0x80) != 0 || (st0[0x5C] & 0x80) != 0;
                    if (w0 || (a0 && !c0) || (c0 && !a0)) return CallNextHookEx(kbHook, nCode, wParam, lParam);
                    string txt = null;
                    if (vk == 0xE7 && k.scanCode >= 32) txt = char.ConvertFromUtf32((int)k.scanCode);
                    else if ((k.flags & 0x10) == 0 && vk != 0x08 && vk != 0x09 && vk != 0x0D && vk != 0x1B && vk != 0x2E && !(vk >= 0x21 && vk <= 0x28))
                    {
                        uint fpid0; uint ft0 = GetWindowThreadProcessId(fg0, out fpid0);
                        StringBuilder sb0 = new StringBuilder(8);
                        int n0 = ToUnicodeEx((uint)vk, k.scanCode, st0, sb0, sb0.Capacity, 0x4, GetKeyboardLayout(ft0));
                        if (n0 > 0 && sb0[0] >= 32 && sb0[0] != 127) txt = sb0.ToString(0, n0);
                    }
                    if (txt == null) return CallNextHookEx(kbHook, nCode, wParam, lParam);
                    swallowed[vk] = true;
                    string t0 = txt;
                    BeginInvoke((Action)delegate
                    {
                        OpenLauncher(true);
                        Post("ev:" + J.Ser(new Dictionary<string, object> { { "e", "type" }, { "s", t0 } }));
                    });
                    return (IntPtr)1;
                }
                if (down && (isOpen || auxOpen) && (k.flags & 0x10) == 0)
                {
                    IntPtr fg = GetForegroundWindow();
                    uint fpid; uint ft = GetWindowThreadProcessId(fg, out fpid);
                    IntPtr lay = GetKeyboardLayout(ft);
                    byte[] st = new byte[256]; GetKeyboardState(st);
                    bool shift = (st[0x10] & 0x80) != 0, ctrl = (st[0x11] & 0x80) != 0, alt = (st[0x12] & 0x80) != 0;
                    bool win = (st[0x5B] & 0x80) != 0 || (st[0x5C] & 0x80) != 0;
                    bool altgr = ctrl && alt;
                    // our own hotkey toggles the panel
                    uint mods = (alt ? 1u : 0u) | (ctrl ? 2u : 0u) | (shift ? 4u : 0u) | (win ? 8u : 0u);
                    if ((uint)vk == hkVk && mods == hkMods) { swallowed[vk] = true; BeginInvoke((Action)delegate { if (isOpen) CloseLauncher(); else if (auxOpen) { CloseAux(); OpenLauncher(true); } }); return (IntPtr)1; }
                    bool modifier = vk == 0x10 || vk == 0x11 || vk == 0x12 || vk == 0x5B || vk == 0x5C || vk == 0xA0 || vk == 0xA1 || vk == 0xA2 || vk == 0xA3 || vk == 0xA4 || vk == 0xA5 || vk == 0x14;
                    if (!modifier && !win && (!(alt && !altgr) || (vk >= 0x31 && vk <= 0x38)))
                    {
                        bool special = vk == 0x08 || vk == 0x09 || vk == 0x0D || vk == 0x1B || vk == 0x2E || vk == 0x24 || vk == 0x23 || vk == 0x21 || vk == 0x22
                            || (vk >= 0x25 && vk <= 0x28) || vk == 0x5D || (vk >= 0x70 && vk <= 0x87) || (ctrl && !altgr && (vk == 0x41 || vk == 0x43 || vk == 0x50 || vk == 0x58));
                        StringBuilder sb = new StringBuilder(8);
                        int n = 0;
                        if (ctrl && !altgr && vk == 0x56) { swallowed[vk] = true; BeginInvoke((Action)delegate { string t = ""; try { if (Clipboard.ContainsText()) t = Clipboard.GetText(); } catch { } Post("paste:" + t); }); return (IntPtr)1; }
                if (!special && !(ctrl && !altgr))
                        {
                            byte[] st2 = (byte[])st.Clone();
                            if (altgr) { st2[0x11] = 0; st2[0x12] = 0; st2[0xA2] = 0; st2[0xA5] = 0; } // AltGr: ask for the base character
                            n = ToUnicodeEx((uint)vk, k.scanCode, st2, sb, sb.Capacity, 0x4, lay);
                        }
                        if (special || n != 0)
                        {
                            if (!IsOurs(fg)) BeginInvoke((Action)delegate { Refocus(); });
                            int code = vk | (shift ? 0x10000 : 0) | ((ctrl && !altgr) ? 0x20000 : 0) | ((alt && !altgr) ? 0x40000 : 0);
                            Post("kd:" + code);
                            if (n > 0 && !(alt && !altgr)) { string s = sb.ToString(0, n); foreach (char ch in s) if (ch >= 32 && ch != 127) Post("ch:" + (int)ch); }
                            // n < 0: dead key; the next key press yields the composed character
                            swallowed[vk] = true;
                            return (IntPtr)1;
                        }
                    }
                }
            }
            catch { }
        }
        return CallNextHookEx(kbHook, nCode, wParam, lParam);
    }

    void Refocus()
    {
        if (!isOpen) return;
        try { Activate(); SetForegroundWindow(Handle); } catch { }
        try { if (comp != null) comp.MoveFocus(CoreWebView2MoveFocusReason.Programmatic); } catch { }
    }
    int posX = -1, posY = -1;
    uint hkMods = 0x0001, hkVk = 0x20; string hkLabel = "Alt+Boşluk"; bool hkOk;
    System.Windows.Forms.Timer zTimer, grabTimer;
    Indexer idx; Tools tools;
    Thread staThread; BlockingCollection<Action> staQueue = new BlockingCollection<Action>();

    public LauncherForm(string dir)
    {
        baseDir = dir; dataDir = Path.Combine(dir, "data"); Directory.CreateDirectory(dataDir);
        Text = "Hızlı Başlatıcı"; FormBorderStyle = FormBorderStyle.None; ControlBox = false; ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual; BackColor = Color.Black; AllowDrop = true;
        SetStyle(ControlStyles.Opaque | ControlStyles.AllPaintingInWmPaint, true);
        LoadHost();
        PlaceIdle();

        staThread = new Thread(delegate () { foreach (Action a in staQueue.GetConsumingEnumerable()) { try { a(); } catch { } } });
        staThread.SetApartmentState(ApartmentState.STA); staThread.IsBackground = true; staThread.Start();

        idx = new Indexer(dir);
        idx.RunSta = RunSta;
        idx.OnChanged = delegate { Post("ev:" + J.Ser(new Dictionary<string, object> { { "e", "index" } })); };
        tools = new Tools(this, idx, dir, dataDir);

        zTimer = new System.Windows.Forms.Timer(); zTimer.Interval = 400;
        zTimer.Tick += delegate { if (!isOpen && !auxOpen && !grabbing) SendToBottom(); else PlacePopupBelow(); };
        zTimer.Start();
        grabTimer = new System.Windows.Forms.Timer(); grabTimer.Interval = 12; grabTimer.Tick += delegate { GrabTick(); };

        Load += delegate { InitWeb(); RegisterHk(); InstallKeyboardHook(); StartIndex(); };
        Shown += delegate { SendToBottom(); LayoutStart(); };
        Deactivate += delegate
        {
            if ((!isOpen && !auxOpen) || suppressClose) return;
            System.Windows.Forms.Timer t = new System.Windows.Forms.Timer(); t.Interval = 120;
            t.Tick += delegate { t.Stop(); t.Dispose(); if (suppressClose || IsOurs(GetForegroundWindow())) return; if (isOpen) CloseLauncher(); else if (auxOpen) CloseAux(); };
            t.Start();
        };
        DragEnter += delegate (object s, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop)) { e.Effect = DragDropEffects.Copy; Post("ev:" + J.Ser(new Dictionary<string, object> { { "e", "dragover" } })); }
        };
        DragLeave += delegate { Post("ev:" + J.Ser(new Dictionary<string, object> { { "e", "dragleave" } })); };
        DragDrop += delegate (object s, DragEventArgs e)
        {
            string[] f = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (f == null || f.Length == 0) return;
            OpenLauncher(true);
            Post("ev:" + J.Ser(new Dictionary<string, object> { { "e", "drop" }, { "files", f } }));
        };
    }

    // ---- cross-widget layout (overlap fix) ----
    WidgetLayout layout;
    void LayoutStart()
    {
        layout = new WidgetLayout(WidgetLayout.HB);
        layout.Start(this, delegate { return PillRect(); }, delegate { return isOpen ? 1 : (auxOpen ? 2 : 0); },   // grow-fix: idle pill rect
            delegate { },   // the launcher panel is never auto-closed by the layout (it closes on focus loss / Esc as before)
            delegate (Rectangle g) { posX = g.X; posY = g.Y; SetWindowPos(Handle, IntPtr.Zero, g.X - sideL, g.Y, 0, 0, 0x0001 | 0x0004 | 0x0010); SaveHost(); },   // posfix: only after a monitor change
            delegate { return grabbing || editMode; });
    }

    public bool RunSta(Action a)
    {
        if (Thread.CurrentThread == staThread) { a(); return true; }
        ManualResetEvent ev = new ManualResetEvent(false);
        staQueue.Add(delegate { try { a(); } finally { ev.Set(); } });
        return ev.WaitOne(90000);
    }

    System.Threading.Timer reindexTimer;
    void StartIndex()
    {
        Thread t = new Thread(delegate () { idx.Run(); }); t.IsBackground = true; t.Start();
        reindexTimer = new System.Threading.Timer(delegate { try { idx.Run(); } catch { } }, null, 15 * 60000, 15 * 60000);
    }
    public void Reindex() { Thread t = new Thread(delegate () { idx.Run(); }); t.IsBackground = true; t.Start(); }

    protected override CreateParams CreateParams
    {
        get { CreateParams cp = base.CreateParams; cp.ExStyle |= 0x00000080 | 0x00200000; cp.ExStyle &= ~0x00040000; cp.Style &= ~0x00080000; return cp; }
    }
    protected override bool ShowWithoutActivation { get { return true; } }
    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        try { int v = 1; DwmSetWindowAttribute(Handle, 33, ref v, 4); } catch { }
        try { int v = unchecked((int)0xFFFFFFFE); DwmSetWindowAttribute(Handle, 34, ref v, 4); } catch { }
        try { int v = 1; DwmSetWindowAttribute(Handle, 2, ref v, 4); } catch { }
    }
    protected override void OnPaintBackground(PaintEventArgs e) { }
    protected override void OnPaint(PaintEventArgs e) { }
    protected override void OnSizeChanged(EventArgs e) { base.OnSizeChanged(e); try { if (comp != null) comp.Bounds = new Rectangle(0, 0, ClientSize.Width, ClientSize.Height); } catch { } }
    protected override void OnLocationChanged(EventArgs e) { base.OnLocationChanged(e); try { if (comp != null) comp.NotifyParentWindowPositionChanged(); } catch { } }

    string HostPath { get { return Path.Combine(dataDir, "host.json"); } }
    void LoadHost()
    {
        try
        {
            if (!File.Exists(HostPath)) return;
            Dictionary<string, object> d = J.Obj(File.ReadAllText(HostPath));
            posX = J.Int(d, "x", -1); posY = J.Int(d, "y", -1);
            hkMods = (uint)J.Int(d, "hkMods", 1); hkVk = (uint)J.Int(d, "hkVk", 0x20);
            string l = J.Str(d, "hkLabel"); if (l != "") hkLabel = l;
        }
        catch { }
    }
    void SaveHost()
    {
        int sx = posX, sy = posY;   // posfix: the user's own drop, no layout override
        try { File.WriteAllText(HostPath, J.Ser(new Dictionary<string, object> { { "x", sx }, { "y", sy }, { "hkMods", (int)hkMods }, { "hkVk", (int)hkVk }, { "hkLabel", hkLabel } })); } catch { }
    }
    // hover preview card: temporarily widen the (transparent) window to the left / right; the pill/sheet keep their place
    int sideL, sideR;
    public void SetSide(int l, int r)
    {
        l = Math.Max(0, l); r = Math.Max(0, r);
        if (l == sideL && r == sideR) return;
        int baseX = Left + sideL;
        int w = WinW + l + r;
        Rectangle wa = Screen.FromRectangle(Bounds).Bounds;
        int nx = baseX - l;
        if (nx + w > wa.Right) nx = wa.Right - w;
        if (nx < wa.Left) nx = wa.Left;
        sideL = baseX - nx; sideR = w - WinW - sideL;
        SetWindowPos(Handle, IntPtr.Zero, nx, Top, w, Height, 0x0004 | 0x0010);   // SWP_NOZORDER | SWP_NOACTIVATE
    }

    [DllImport("gdi32.dll")] static extern IntPtr CreateRectRgn(int l, int t, int r, int b);
    [DllImport("gdi32.dll")] static extern int CombineRgn(IntPtr dst, IntPtr a, IntPtr b, int mode);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr o);
    [DllImport("user32.dll")] static extern int SetWindowRgn(IntPtr h, IntPtr rgn, bool redraw);
    // While the hover preview card is open the window is wider than the panel; only the panel and the card accept the mouse.
    public void SetPreviewRegion(Dictionary<string, object> d)
    {
        try
        {
            if (!J.Bool(d, "on") || (sideL == 0 && sideR == 0)) { SetWindowRgn(Handle, IntPtr.Zero, true); return; }
            IntPtr r1 = CreateRectRgn(J.Int(d, "px", 0), J.Int(d, "py", 0), J.Int(d, "pr", 0), J.Int(d, "pb", 0));
            IntPtr r2 = CreateRectRgn(J.Int(d, "cx", 0), J.Int(d, "cy", 0), J.Int(d, "cr", 0), J.Int(d, "cb", 0));
            IntPtr rr = CreateRectRgn(0, 0, 0, 0);
            CombineRgn(rr, r1, r2, 2);   // RGN_OR
            SetWindowRgn(Handle, rr, true);   // system owns rr afterwards
            DeleteObject(r1); DeleteObject(r2);
        }
        catch { }
    }

    void PlaceIdle()
    {
        Rectangle wa = FsStable.PlacementArea(Rectangle.Empty);   // fsfix: stable area
        Rectangle home = FsStable.DesignerHome("hb", wa, new Size(WinW, IdleH));
        int x = posX >= 0 ? posX : home.X;
        int y = posY >= 0 ? posY : home.Y;
        Rectangle sb = FsStable.PlacementArea(new Rectangle(x + WinW / 2, y + 20, 1, 1));   // fsfix: stable area
        x = Math.Max(sb.Left - 24, Math.Min(x, sb.Right - WinW + 24));
        y = Math.Max(sb.Top - 8, Math.Min(y, sb.Bottom - IdleH));
        Bounds = new Rectangle(x, y, WinW + sideL + sideR, Math.Max(IdleH, MaxH()));   // grow-fix: envelope height
    }
    public int MaxH() { Rectangle sb = FsStable.PlacementArea(Bounds); return Math.Max(300, sb.Bottom - Top - 4); }   // fsfix: stable area

    // grow-fix: the window always has the maximum open height (top edge fixed); the page reveals the sheet with CSS.
    // Empty transparent area below the visible card passes clicks through (window region = visible card).
    int reportedH = IdleH;
    public void SetContentHeight(int h)
    {
        reportedH = Math.Max(IdleH, h);
        int env = Math.Max(IdleH, MaxH());
        if (env != Height) SetWindowPos(Handle, IntPtr.Zero, Left, Top, Width, env, 0x0004 | 0x0010);   // keep top, NOZORDER|NOACTIVATE
        ApplyHitRegion();
    }
    void ApplyHitRegion()
    {
        try
        {
            if (sideL != 0 || sideR != 0) return;   // hover preview card manages its own region
            int h = (isOpen || auxOpen) ? Math.Max(IdleH, Math.Min(reportedH, Height)) : IdleH;
            int l = sideL, r = Width - sideR;
            IntPtr rgn = CreateRectRgn(l, 0, r, h);
            SetWindowRgn(Handle, rgn, true);
        }
        catch { }
    }

    void RegisterHk()
    {
        UnregisterHotKey(Handle, 1);
        hkOk = RegisterHotKey(Handle, 1, hkMods | 0x4000, hkVk);
        if (!hkOk && hkMods == 1 && hkVk == 0x20)
        {
            hkOk = RegisterHotKey(Handle, 1, 0x0003 | 0x4000, 0x20);
            if (hkOk) { hkMods = 3; hkLabel = "Ctrl+Alt+Boşluk"; }
        }
        if (!hkOk) idx.Log("Kısayol kaydedilemedi: " + hkLabel);
        SendCfg();
    }
    public bool SetHotkey(uint mods, uint vk, string label)
    {
        uint om = hkMods, ov = hkVk; string ol = hkLabel;
        UnregisterHotKey(Handle, 1);
        hkMods = mods; hkVk = vk; hkLabel = label;
        hkOk = RegisterHotKey(Handle, 1, hkMods | 0x4000, hkVk);
        if (!hkOk) { hkMods = om; hkVk = ov; hkLabel = ol; hkOk = RegisterHotKey(Handle, 1, hkMods | 0x4000, hkVk); SendCfg(); return false; }
        SaveHost(); SendCfg(); return true;
    }

    void ForceForeground()
    {
        IntPtr fg = GetForegroundWindow();
        if (fg == Handle) return;
        uint pid; uint ft = GetWindowThreadProcessId(fg, out pid); uint me = GetCurrentThreadId();
        bool att = ft != 0 && ft != me && AttachThreadInput(me, ft, true);
        SetForegroundWindow(Handle);
        if (att) AttachThreadInput(me, ft, false);
    }

    public void OpenLauncher(bool focus)
    {
        auxOpen = false;
        if (!isOpen)
        {
            isOpen = true;
            SetWindowPos(Handle, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE);
            Post("ev:" + J.Ser(new Dictionary<string, object> { { "e", "open" }, { "maxH", MaxH() } }));
        }
        if (focus)
        {
            try { IntPtr pf = GetForegroundWindow(); if (pf != IntPtr.Zero && !IsOurs(pf)) prevFg = pf; } catch { }
            ForceForeground(); Refocus();
            Post("ev:" + J.Ser(new Dictionary<string, object> { { "e", "focus" } }));
            System.Windows.Forms.Timer ft = new System.Windows.Forms.Timer(); ft.Interval = 60;
            ft.Tick += delegate { ft.Stop(); ft.Dispose(); if (isOpen) { Refocus(); Post("ev:" + J.Ser(new Dictionary<string, object> { { "e", "focus" } })); } };
            ft.Start();
        }
        PlacePopupBelow();
    }

    public void CloseLauncher()
    {
        if (!isOpen) return;
        isOpen = false; auxOpen = false;
        Post("ev:" + J.Ser(new Dictionary<string, object> { { "e", "close" } }));
        SetSide(0, 0);
        ApplyHitRegion();   // grow-fix: window keeps its size; region shrinks to the idle pill
        SetWindowPos(Handle, HWND_NOTOPMOST, 0, 0, 0, 0, SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE);
        SetWindowPos(Handle, HWND_BOTTOM, 0, 0, 0, 0, SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE);
        IntPtr pf = prevFg; prevFg = IntPtr.Zero;
        // give focus back to the window that had it before the launcher opened (only if we still hold focus and nothing is being launched)
        if (!launching && pf != IntPtr.Zero)
        {
            try
            {
                if (IsWindowX(pf) && IsOurs(GetForegroundWindow()))
                {
                    uint pid; uint ft = GetWindowThreadProcessId(pf, out pid); uint me = GetCurrentThreadId();
                    bool att = ft != 0 && ft != me && AttachThreadInput(me, ft, true);
                    SetForegroundWindow(pf);
                    if (att) AttachThreadInput(me, ft, false);
                }
            }
            catch { }
        }
    }
    IntPtr prevFg = IntPtr.Zero; bool launching;
    [DllImport("user32.dll", EntryPoint = "IsWindow")] static extern bool IsWindowX(IntPtr h);

    public void BeforeLaunch() { try { AllowSetForegroundWindow(-1); } catch { } launching = true; try { CloseLauncher(); } finally { launching = false; } }
    public void HoldOpen(bool on) { suppressClose = on; }

    // small popover under the idle bar (quick-app + slot): window grows downward, keys go to the popover, closing restores focus
    public void OpenAux(bool focus)
    {
        if (isOpen) return;
        if (!auxOpen)
        {
            auxOpen = true;
            SetWindowPos(Handle, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE);
        }
        if (focus)
        {
            try { IntPtr pf = GetForegroundWindow(); if (pf != IntPtr.Zero && !IsOurs(pf)) prevFg = pf; } catch { }
            try { Activate(); SetForegroundWindow(Handle); } catch { }
            try { if (comp != null) comp.MoveFocus(CoreWebView2MoveFocusReason.Programmatic); } catch { }
        }
        PlacePopupBelow();
    }
    public void SetAuxHeight(int h)
    {
        if (isOpen || !auxOpen) return;
        reportedH = Math.Max(IdleH, h);
        ApplyHitRegion();   // grow-fix: no window resize
    }
    public void CloseAux()
    {
        if (!auxOpen) return;
        auxOpen = false;
        Post("ev:" + J.Ser(new Dictionary<string, object> { { "e", "auxclose" } }));
        if (isOpen) return;
        ApplyHitRegion();   // grow-fix: no window resize
        SetWindowPos(Handle, HWND_NOTOPMOST, 0, 0, 0, 0, SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE);
        SetWindowPos(Handle, HWND_BOTTOM, 0, 0, 0, 0, SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE);
        IntPtr pf = prevFg; prevFg = IntPtr.Zero;
        if (pf != IntPtr.Zero)
        {
            try
            {
                if (IsWindowX(pf) && IsOurs(GetForegroundWindow()))
                {
                    uint pid; uint ft = GetWindowThreadProcessId(pf, out pid); uint me = GetCurrentThreadId();
                    bool att = ft != 0 && ft != me && AttachThreadInput(me, ft, true);
                    SetForegroundWindow(pf);
                    if (att) AttachThreadInput(me, ft, false);
                }
            }
            catch { }
        }
    }

    // posfix: the bar moves only in position edit mode (settings > Görünüm ve konum > Konumu düzenle); a tap ends it
    bool editMode; Point grabPill0;
    // visible bar (screen px): #wrap padding is 6px top / 24px left+right, the bar is 54px high (CSS px = screen px here)
    const int PillPadX = 24, PillPadY = 6, PillH = 54;
    Rectangle PillRect() { return new Rectangle(Left + sideL + PillPadX, Top + PillPadY, WinW - 2 * PillPadX, PillH); }
    public void SetEdit(bool on)
    {
        editMode = on;
        Post("ev:" + J.Ser(new Dictionary<string, object> { { "e", "edit" }, { "on", on } }));
        if (on) { if (isOpen) CloseLauncher(); SetWindowPos(Handle, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE); }
        else
        {
            grabTimer.Stop(); grabbing = false; posX = Left + sideL; posY = Top; SaveHost();   // saved when leaving edit mode
            if (!isOpen) { SetWindowPos(Handle, HWND_NOTOPMOST, 0, 0, 0, 0, SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE); SendToBottom(); }
        }
    }
    public void BeginGrab()
    {
        if (!editMode) return;
        ReleaseCapture(); Capture = false; grabbing = true; grabStart = Cursor.Position; grabLoc = Location; grabPill0 = PillRect().Location;
        SetWindowPos(Handle, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE);
        grabTimer.Start();
    }
    void GrabTick()
    {
        if ((GetAsyncKeyState(0x01) & 0x8000) == 0)
        {
            grabTimer.Stop(); grabbing = false;
            Point rp = Cursor.Position;
            if (Math.Abs(rp.X - grabStart.X) < 5 && Math.Abs(rp.Y - grabStart.Y) < 5) { Location = grabLoc; SetEdit(false); return; }   // tap = done
            DropHere();
            return;
        }
        Point c = Cursor.Position;
        Location = new Point(grabLoc.X + c.X - grabStart.X, grabLoc.Y + c.Y - grabStart.Y);
    }
    void DropHere()
    {
        Rectangle pill = PillRect();
        Rectangle prev = new Rectangle(grabPill0, pill.Size);
        string why; Rectangle fin = WidgetGeo.Drop(WidgetLayout.HB, pill, prev, FsStable.PlacementArea(pill), out why);
        Harden.Log("posfix drop hb at " + WidgetGeo.Fmt(pill) + " -> " + WidgetGeo.Fmt(fin) + " " + why);
        Location = new Point(fin.X - PillPadX - sideL, fin.Y - PillPadY);
        posX = Left + sideL; posY = Top; SaveHost();
        SetContentHeight(reportedH);   // envelope height for the new place (top fixed), hit region
    }
    public void ResetPosition() { posX = -1; posY = -1; SaveHost(); PlaceIdle(); }

    static bool MouseHeld() { return (GetAsyncKeyState(0x01) & 0x8000) != 0 || (GetAsyncKeyState(0x02) & 0x8000) != 0; }
    void SendToBottom()
    {
        if (!IsHandleCreated || MouseHeld() || isOpen || auxOpen) return;
        if (ZGuard.NeedBottom(Handle)) SetWindowPos(Handle, HWND_BOTTOM, 0, 0, 0, 0, SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE);
        PlacePopupBelow();
    }
    bool IsPopupCandidate(IntPtr h, bool checkRect)
    {
        if (h == IntPtr.Zero || !IsWindow(h)) return false;
        uint pid; GetWindowThreadProcessId(h, out pid); if (pid == myPid) return false;
        StringBuilder sb = new StringBuilder(64); GetClassName(h, sb, 64);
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
            if (!IsPopupCandidate(popupWnd, false) || !IsPopupCandidate(popupWnd, true))
            {
                popupWnd = IntPtr.Zero;
                EnumWindows(delegate (IntPtr h, IntPtr l) { if (IsPopupCandidate(h, true)) { popupWnd = h; return false; } return true; }, IntPtr.Zero);
            }
            if (popupWnd == IntPtr.Zero) return;
            if (GetWindow(Handle, 2) == popupWnd) return;
            SetWindowPos(popupWnd, Handle, 0, 0, 0, 0, SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE);
        }
        catch { }
    }
    void SendMouse(CoreWebView2MouseEventKind kind, CoreWebView2MouseEventVirtualKeys vk, uint data, Point pt) { try { if (comp != null) comp.SendMouseInput(kind, vk, data, pt); } catch { } }
    bool ForwardMouse(ref Message m)
    {
        if (comp == null) return false;
        long wp = m.WParam.ToInt64(), lp = m.LParam.ToInt64();
        int lx = (short)(lp & 0xFFFF), ly = (short)((lp >> 16) & 0xFFFF);
        Point pt; uint data = 0;
        if (m.Msg == 0x020A || m.Msg == 0x020E) { pt = PointToClient(new Point(lx, ly)); data = (uint)(int)(short)((wp >> 16) & 0xFFFF); }
        else { pt = new Point(lx, ly); if (m.Msg == 0x020B || m.Msg == 0x020C || m.Msg == 0x020D) data = (uint)((wp >> 16) & 0xFFFF); }
        CoreWebView2MouseEventVirtualKeys vk = (CoreWebView2MouseEventVirtualKeys)(int)(wp & 0xFFFF);
        if (m.Msg == 0x0200 && !tracking)
        {
            TRACKMOUSEEVENT t = new TRACKMOUSEEVENT(); t.cbSize = Marshal.SizeOf(typeof(TRACKMOUSEEVENT)); t.dwFlags = 2; t.hwndTrack = Handle;
            if (TrackMouseEvent(ref t)) tracking = true;
        }
        if (m.Msg == 0x0201 || m.Msg == 0x0204 || m.Msg == 0x0207) Capture = true;
        SendMouse((CoreWebView2MouseEventKind)m.Msg, vk, data, pt);
        if ((m.Msg == 0x0202 || m.Msg == 0x0205 || m.Msg == 0x0208) && (wp & 0x13) == 0) Capture = false;
        return true;
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (msg.Msg != 0x0100 && msg.Msg != 0x0104) return base.ProcessCmdKey(ref msg, keyData);
        Keys k = keyData & Keys.KeyCode;
        bool ctrl = (keyData & Keys.Control) != 0, alt = (keyData & Keys.Alt) != 0;
        if (k == Keys.ControlKey || k == Keys.ShiftKey || k == Keys.Menu || k == Keys.LWin || k == Keys.RWin) return true;
        if (ctrl && alt) return false;
        if (ctrl && k == Keys.V)
        {
            string t = ""; try { if (Clipboard.ContainsText()) t = Clipboard.GetText(); } catch { }
            Post("paste:" + t); return true;
        }
        Post("kd:" + (int)keyData);
        if (ctrl || alt) return true;
        if (k == Keys.Enter || k == Keys.Escape || k == Keys.Back || k == Keys.Tab || k == Keys.Up || k == Keys.Down || k == Keys.Left || k == Keys.Right
            || k == Keys.Delete || k == Keys.Home || k == Keys.End || k == Keys.PageUp || k == Keys.PageDown || (k >= Keys.F1 && k <= Keys.F24) || k == Keys.Apps) return true;
        return false;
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
        if (FsStable.WndProc(this, ref m, grabbing)) return;   // fsfix: fullscreen position lock + fade on hide/close
        if (m.Msg == WM_MOUSEACTIVATE) { m.Result = (IntPtr)MA_ACTIVATE; return; }
        if (m.Msg == WM_HOTKEY) { if (isOpen) CloseLauncher(); else { auxOpen = false; OpenLauncher(true); } return; }
        if (m.Msg == 0x0102) { int c = (int)m.WParam.ToInt64(); if (c >= 32 && c != 127) Post("ch:" + c); return; }
        if (m.Msg == 0x0106) return; // WM_SYSCHAR (Alt+key) -> no beep
        if (m.Msg == 0x0112 && ((int)m.WParam.ToInt64() & 0xFFF0) == 0xF100) return;
        if (m.Msg == 0x0200) CancelLeave();
        if ((m.Msg >= 0x0200 && m.Msg <= 0x020E) && ForwardMouse(ref m)) { m.Result = IntPtr.Zero; return; }
        if (m.Msg == 0x02A3) { DelayedLeave(); return; }

        if (m.Msg == 0x0020 && comp != null && (m.LParam.ToInt64() & 0xFFFF) == 1)
        {
            IntPtr c = IntPtr.Zero; try { c = comp.Cursor; } catch { }
            SetCursor(c != IntPtr.Zero ? c : LoadCursor(IntPtr.Zero, 32512)); m.Result = (IntPtr)1; return;
        }
        if (m.Msg == WM_WINDOWPOSCHANGING && m.LParam != IntPtr.Zero && !isOpen && !auxOpen && !grabbing && !MouseHeld() && ZGuard.NeedBottom(Handle))
        {
            WINDOWPOS wp = (WINDOWPOS)Marshal.PtrToStructure(m.LParam, typeof(WINDOWPOS));
            if ((wp.flags & SWP_NOZORDER) == 0) { wp.hwndInsertAfter = HWND_BOTTOM; Marshal.StructureToPtr(wp, m.LParam, false); }
        }
        base.WndProc(ref m);
        FsStable.AfterMessage(this, ref m, grabbing);
        // Window activation no longer opens the panel by itself: a right-click on a pinned bar icon activates the window too,
        // which used to open the search panel over the icon's own menu. Left-click on the search field opens it from JS.
    }

    public void Post(string s)
    {
        if (IsDisposed) return;
        if (InvokeRequired) { try { BeginInvoke((Action)delegate { Post(s); }); } catch { } return; }
        try { if (core != null) core.PostWebMessageAsString(s); } catch { }
    }
    public void Reply(int rid, object data) { Post("rpc:" + J.Ser(new Dictionary<string, object> { { "rid", rid }, { "data", data } })); }

    public void SendCfg()
    {
        Dictionary<string, object> d = new Dictionary<string, object>();
        d["e"] = "cfg"; d["hk"] = hkLabel; d["hkOk"] = hkOk; d["maxH"] = MaxH(); d["open"] = isOpen;
        d["steam"] = !string.IsNullOrEmpty(idx.SteamDir) && Directory.Exists(Path.Combine(idx.SteamDir, "appcache", "librarycache"));
        d["user"] = Environment.UserName;
        d["home"] = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        d["lad"] = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        d["dl"] = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        d["desk"] = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        d["docs"] = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        d["pics"] = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
        
        Post("ev:" + J.Ser(d));
    }

    async void InitWeb()
    {
        try
        {
            CoreWebView2Environment env = await CoreWebView2Environment.CreateAsync(null, Path.Combine(baseDir, "wv2"), null);
            comp = await env.CreateCoreWebView2CompositionControllerAsync(Handle);
            comp.DefaultBackgroundColor = Color.Transparent;
            Guid iidDev = new Guid("C37EA93A-E7AA-450D-B16F-9746CB0407F3"); IntPtr devPtr;
            int hr = DCompositionCreateDevice2(IntPtr.Zero, ref iidDev, out devPtr);
            if (hr != 0) throw new InvalidOperationException("DComp device 0x" + hr.ToString("X"));
            dcDevice = (IDCompositionDevice)Marshal.GetObjectForIUnknown(devPtr); Marshal.Release(devPtr);
            hr = dcDevice.CreateTargetForHwnd(Handle, true, out dcTarget); if (hr != 0) throw new InvalidOperationException("DComp target");
            hr = dcDevice.CreateVisual(out dcVisual); if (hr != 0) throw new InvalidOperationException("DComp visual");
            dcTarget.SetRoot(dcVisual); comp.RootVisualTarget = dcVisual; dcDevice.Commit();
            comp.CursorChanged += delegate { try { IntPtr cur = comp.Cursor; if (cur != IntPtr.Zero && ClientRectangle.Contains(PointToClient(Cursor.Position))) SetCursor(cur); } catch { } };
            comp.Bounds = new Rectangle(0, 0, ClientSize.Width, ClientSize.Height);
            comp.IsVisible = true;
            CoreWebView2 c = comp.CoreWebView2; core = c;
            c.Settings.AreDefaultContextMenusEnabled = false; c.Settings.AreDevToolsEnabled = false; c.Settings.IsStatusBarEnabled = false;
            c.Settings.IsZoomControlEnabled = false; c.Settings.AreBrowserAcceleratorKeysEnabled = false;
            c.SetVirtualHostNameToFolderMapping("hb.local", Path.Combine(baseDir, "web"), CoreWebView2HostResourceAccessKind.Allow);
            ThemeSync.Attach(this, c, null);   // Widget Paketi: shared theme (theme.json)
            Harden.Web(c, null, "hb.local");
            Harden.OnDisplayChange(this, delegate { if (FsStable.FullscreenActive()) return; if (!isOpen) PlaceIdle(); });   // fsfix
            c.SetVirtualHostNameToFolderMapping("hbc.local", Path.Combine(baseDir, "cache"), CoreWebView2HostResourceAccessKind.Allow);
            if (!string.IsNullOrEmpty(idx.SteamDir) && Directory.Exists(Path.Combine(idx.SteamDir, "appcache", "librarycache")))
                c.SetVirtualHostNameToFolderMapping("hbs.local", Path.Combine(idx.SteamDir, "appcache", "librarycache"), CoreWebView2HostResourceAccessKind.Allow);
            c.NewWindowRequested += delegate (object s, CoreWebView2NewWindowRequestedEventArgs e) { e.Handled = true; };
            c.NavigationCompleted += delegate { FsStable.AttachFade(this, delegate (string j) { try { if (core != null) core.ExecuteScriptAsync(j); } catch { } }); SendCfg(); };   // fsfix: fade-in
            c.WebMessageReceived += delegate (object s, CoreWebView2WebMessageReceivedEventArgs e)
            {
                string msg = null; try { msg = e.TryGetWebMessageAsString(); } catch { }
                if (msg != null) tools.Handle(msg);
            };
            c.Navigate("https://hb.local/index.html");
        }
        catch (Exception ex) { idx.Log("InitWeb " + ex); }
    }
}

// ------------------------------------------------------------------ RPC handlers
class Tools
{
    LauncherForm F; Indexer X; string baseDir, dataDir;
    static readonly string[] DataKeys = { "bar", "pins", "shortcuts", "notes", "profiles", "prefs", "usage", "timers", "projects" };
    public static readonly string[] Protected = { "system", "idle", "csrss", "winlogon", "lsass", "services", "smss", "wininit", "svchost", "dwm", "explorer", "msedgewebview2", "fontdrvhost", "registry", "memory compression", "sihost", "ctfmon", "hizlibaslatici", "windywidget", "sistemwidget", "guvenlikwidget", "agwidget", "ekranceviri", "agwidgethelper", "sistemwidgethelper", "guvenlikwidgethelper", "msmpeng", "securityhealthservice", "audiodg", "conhost", "runtimebroker", "startmenuexperiencehost", "shellexperiencehost", "searchhost", "textinputhost", "lsaiso", "spoolsv", "wudfhost", "dllhost", "taskhostw", "secure system", "nissrv", "searchindexer" };

    public Tools(LauncherForm f, Indexer x, string b, string d)
    {
        F = f; X = x; baseDir = b; dataDir = d;
        try { ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12; } catch { }
    }

    void Bg(Action a) { ThreadPool.QueueUserWorkItem(delegate { try { a(); } catch (Exception ex) { X.Log(ex.ToString()); } }); }
    static long Ms(DateTime utc) { return Indexer.Ms(utc); }

    public void Handle(string msg)
    {
        Dictionary<string, object> d = J.Obj(msg);
        string t = J.Str(d, "t"); int rid = J.Int(d, "rid", 0);
        try
        {
            switch (t)
            {
                case "ready": F.SendCfg(); break;
                case "h": F.SetContentHeight(J.Int(d, "h", LauncherForm.IdleH)); break;
                case "aux": if (J.Bool(d, "on")) F.OpenAux(!J.Bool(d, "nofocus")); else F.CloseAux(); break;
                case "auxh": F.SetAuxHeight(J.Int(d, "h", LauncherForm.IdleH)); break;
                case "side": F.SetSide(J.Int(d, "l", 0), J.Int(d, "r", 0)); break;
                case "hpvreg": F.SetPreviewRegion(d); break;
                case "open": F.OpenLauncher(true); break;
                case "close": F.CloseLauncher(); break;
                case "hold": F.HoldOpen(J.Bool(d, "on")); break;
                case "grab": F.BeginGrab(); break;
                case "edit": F.SetEdit(J.Bool(d, "on")); break;
                case "resetpos": F.ResetPosition(); break;
                case "hotkey": F.Reply(rid, F.SetHotkey((uint)J.Int(d, "mods", 1), (uint)J.Int(d, "vk", 0x20), J.Str(d, "label"))); break;
                case "apps": F.Reply(rid, AppsPayload()); break;
                case "files": { string q = J.Str(d, "q"); Bg(delegate { F.Reply(rid, FileSearch(q)); }); break; }
                case "content": { string q = J.Str(d, "q"); Bg(delegate { F.Reply(rid, ContentSearch(q)); }); break; }
                case "launch": Launch(d); F.Reply(rid, true); break;
                case "reveal": Reveal(J.Str(d, "path")); break;
                case "copy": { string s = J.Str(d, "text"); try { Clipboard.SetText(s.Length == 0 ? " " : s); } catch { } F.Reply(rid, true); break; }
                case "load": F.Reply(rid, LoadData(J.Str(d, "key"))); break;
                case "save": SaveData(J.Str(d, "key"), J.Str(d, "json")); break;
                case "preview": { string p = J.Str(d, "path"); Bg(delegate { F.Reply(rid, Preview(p)); }); break; }
                case "cmd": { string n = J.Str(d, "name"), a = J.Str(d, "arg"); Bg(delegate { F.Reply(rid, Cmd(n, a)); }); break; }
                case "power": Power(J.Str(d, "name")); break;
                case "recent": Bg(delegate { F.Reply(rid, Recent()); }); break;
                case "projects": { List<string> roots = J.List(d, "roots"); Bg(delegate { F.Reply(rid, Projects(roots)); }); break; }
                case "lastbuild": { string p = J.Str(d, "path"); Bg(delegate { F.Reply(rid, LastBuild(p)); }); break; }
                case "translate": { string s = J.Str(d, "text"), pair = J.Str(d, "pair"); Bg(delegate { F.Reply(rid, Translate(s, pair)); }); break; }
                case "fx": { string b = J.Str(d, "base"); Bg(delegate { F.Reply(rid, Rates(b)); }); break; }
                case "fileop": FileOp(J.Str(d, "op"), J.List(d, "files"), J.Str(d, "dest")); F.Reply(rid, true); break;
                case "reindex": F.Reindex(); F.Reply(rid, true); break;
                case "status": F.Reply(rid, new Dictionary<string, object> { { "status", X.Status }, { "files", X.Files.Count }, { "apps", X.Apps.Count } }); break;
                case "weather": F.Reply(rid, Weather()); break;
                case "shot":
                    {
                        bool full = J.Bool(d, "full"); F.BeforeLaunch();
                        if (full) { System.Windows.Forms.Timer tm = new System.Windows.Forms.Timer(); tm.Interval = 400; tm.Tick += delegate { tm.Stop(); tm.Dispose(); FullShot(); }; tm.Start(); }
                        else Shell("ms-screenclip:", "");
                        break;
                    }
                case "ring": System.Media.SystemSounds.Exclamation.Play(); F.OpenLauncher(false); break;
                case "uninstall": F.BeforeLaunch(); Shell("ms-settings:appsfeatures", ""); break;
                case "kill": F.Reply(rid, Kill(J.Str(d, "name"))); break;
                case "log": X.Log("js: " + J.Str(d, "msg")); break;
                case "logo": { string h = J.Str(d, "host"); F.Reply(rid, Logo(h)); break; }
                case "recycle": F.Reply(rid, FileBin.Recycle(J.Str(d, "path"))); break;
                case "unrecycle": F.Reply(rid, FileBin.Restore(J.Str(d, "path"))); break;
            }
        }
        catch (Exception ex) { X.Log("Handle " + t + " " + ex); if (rid != 0) F.Reply(rid, null); }
    }

    object AppsPayload()
    {
        List<object> l = new List<object>();
        foreach (AppItem a in X.Apps)
        {
            Dictionary<string, object> d = new Dictionary<string, object>();
            d["id"] = a.id; d["name"] = a.name; d["launch"] = a.launch; d["target"] = a.target ?? ""; d["cat"] = a.cat; d["ic"] = a.ic ?? "";
            d["cover"] = a.cover ?? ""; d["src"] = a.src; d["store"] = a.store; d["hidden"] = a.hidden; d["cnt"] = a.cnt; d["last"] = a.last;
            l.Add(d);
        }
        return new Dictionary<string, object> { { "apps", l }, { "ready", X.Ready }, { "status", X.Status }, { "files", X.Files.Count } };
    }

    static string esPath; static bool esChecked;
    static string FindEs()
    {
        if (esChecked) return esPath; esChecked = true;
        foreach (string p in new string[] { @"C:\Program Files\Everything\es.exe", @"C:\Program Files (x86)\Everything\es.exe", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Programs\Everything\es.exe") })
            if (File.Exists(p)) { esPath = p; break; }
        return esPath;
    }

    object FileSearch(string q)
    {
        string es = FindEs();
        if (es != null && Process.GetProcessesByName("Everything").Length > 0)
        {
            try
            {
                List<Dictionary<string, object>> r = new List<Dictionary<string, object>>();
                foreach (string line in RunCapture(es, "-n 16 -sort date-modified-descending " + Quote(q), 4000).Split('\n'))
                {
                    string p = line.Trim(); if (p.Length == 0) continue;
                    r.Add(Indexer.FileDict(p, Directory.Exists(p), 0));
                }
                return new Dictionary<string, object> { { "items", r }, { "engine", "Everything" } };
            }
            catch { }
        }
        return new Dictionary<string, object> { { "items", X.SearchFiles(q, 8, 5) }, { "engine", "dizin" }, { "indexing", X.Status } };
    }

    object ContentSearch(string q)
    {
        List<Dictionary<string, object>> r = new List<Dictionary<string, object>>();
        string term = q.Replace("'", "''").Replace("\"", "").Trim();
        if (term.Length < 2) return new Dictionary<string, object> { { "items", r } };
        string scope = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile).Replace('\\', '/');
        string sql = "SELECT TOP 20 System.ItemUrl, System.DateModified, System.ItemPathDisplay FROM SYSTEMINDEX WHERE CONTAINS(*, '\"" + term + "*\"') AND SCOPE='file:" + scope + "' ORDER BY System.DateModified DESC";
        try
        {
            using (System.Data.OleDb.OleDbConnection cn = new System.Data.OleDb.OleDbConnection("Provider=Search.CollatorDSO;Extended Properties='Application=Windows';"))
            {
                cn.Open();
                using (System.Data.OleDb.OleDbCommand cmd = new System.Data.OleDb.OleDbCommand(sql, cn))
                using (System.Data.OleDb.OleDbDataReader rd = cmd.ExecuteReader())
                {
                    while (rd.Read())
                    {
                        string p = UrlToPath(Convert.ToString(rd[0])); if (p == "") p = Convert.ToString(rd[2]); if (p == "") continue;
                        long mt = 0; try { mt = Ms(Convert.ToDateTime(rd[1]).ToUniversalTime()); } catch { }
                        r.Add(Indexer.FileDict(p, Directory.Exists(p), mt));
                    }
                }
            }
        }
        catch (Exception ex) { return new Dictionary<string, object> { { "items", r }, { "err", ex.Message } }; }
        return new Dictionary<string, object> { { "items", r } };
    }

    // Windows Search ItemPathDisplay is localized on Turkish Windows (C:\\Kullanıcılar\\...), so use ItemUrl (file:C:/Users/...) instead.
    static string UrlToPath(string u)
    {
        if (string.IsNullOrEmpty(u)) return "";
        if (!u.StartsWith("file:", StringComparison.OrdinalIgnoreCase)) return "";
        string p = u.Substring(5).TrimStart('/').Replace('/', '\\');
        if (!File.Exists(p) && !Directory.Exists(p)) { try { string q = Uri.UnescapeDataString(p); if (File.Exists(q) || Directory.Exists(q)) p = q; } catch { } }
        return p;
    }

    public static string Quote(string s) { return "\"" + (s ?? "").Replace("\"", "") + "\""; }

    // ------------------------------------------------------------------ web links: default browser
    public static bool IsWebUrl(string s)
    {
        if (string.IsNullOrEmpty(s)) return false;
        return s.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || s.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
    }
    public static void OpenWeb(string url)
    {
        Shell(url, "");
    }

    // "Gizli pencerede aç": varsayılan tarayıcıda açılır
    public static void OpenWebPrivate(string url)
    {
        Shell(url, "");
    }

    public static void Shell(string file, string args)
    {
        try { ProcessStartInfo p = new ProcessStartInfo(file, args ?? ""); p.UseShellExecute = true; Process.Start(p); } catch { }
    }

    void Launch(Dictionary<string, object> d)
    {
        string target = J.Str(d, "target"), args = J.Str(d, "args"), mode = J.Str(d, "mode");
        if (mode == "folder") { Reveal(target); return; }
        F.BeforeLaunch();
        if (mode == "cursor")
        {
            string cur = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Programs\cursor\Cursor.exe");
            if (File.Exists(cur)) Shell(cur, Quote(target)); else Shell(target, "");
            return;
        }
        if (mode == "cmdwin") { Shell("cmd.exe", "/k " + target); return; }
        if (mode == "chain")
        {
            List<string> steps = J.List(d, "steps");
            Bg(delegate { foreach (string s in steps) { RunStep(s); Thread.Sleep(800); } });
            return;
        }
        if (IsWebUrl(target) && mode == "private") { OpenWebPrivate(target); return; }
        if (IsWebUrl(target) && mode != "admin") { OpenWeb(target); return; }
        try
        {
            ProcessStartInfo p = new ProcessStartInfo(target, args); p.UseShellExecute = true;
            if (mode == "admin") p.Verb = "runas";
            try { if (File.Exists(target)) { string dir = Path.GetDirectoryName(target); if (Directory.Exists(dir)) p.WorkingDirectory = dir; } } catch { }
            Process.Start(p);
        }
        catch (System.ComponentModel.Win32Exception) { }
        catch (Exception ex) { X.Log("launch " + target + " " + ex.Message); }
    }

    void RunStep(string s)
    {
        s = (s ?? "").Trim(); if (s.Length == 0) return;
        if (s.StartsWith(">")) { Shell("cmd.exe", "/c " + s.Substring(1).Trim()); return; }
        if (IsWebUrl(s)) { OpenWeb(s); return; }
        Shell(s, "");
    }

    void Reveal(string p)
    {
        if (string.IsNullOrEmpty(p)) return;
        F.BeforeLaunch();
        if (Directory.Exists(p) && !p.EndsWith("\\")) { Shell("explorer.exe", "/select," + Quote(p)); return; }
        if (File.Exists(p)) { Shell("explorer.exe", "/select," + Quote(p)); return; }
        try { string dir = Path.GetDirectoryName(p); if (Directory.Exists(dir)) Shell("explorer.exe", Quote(dir)); } catch { }
    }

    object LoadData(string key)
    {
        if (Array.IndexOf(DataKeys, key) < 0) return null;
        string p = Path.Combine(dataDir, key + ".json");
        try { return File.Exists(p) ? File.ReadAllText(p, Encoding.UTF8) : null; } catch { return null; }
    }
    void SaveData(string key, string json)
    {
        if (Array.IndexOf(DataKeys, key) < 0) return;
        string p = Path.Combine(dataDir, key + ".json");
        try
        {
            File.WriteAllText(p + ".tmp", json, new UTF8Encoding(false));
            if (File.Exists(p)) File.Replace(p + ".tmp", p, null); else File.Move(p + ".tmp", p);
        }
        catch (Exception ex) { X.Log("save " + ex.Message); }
    }

    static readonly string[] TextExt = { ".txt", ".md", ".json", ".cs", ".js", ".ts", ".py", ".log", ".ini", ".cfg", ".xml", ".html", ".css", ".csv", ".bat", ".cmd", ".ps1", ".lua", ".gd", ".yaml", ".yml", ".java", ".kt", ".cpp", ".h", ".c", ".sql", ".toml", ".gradle", ".properties", ".srt" };

    object Preview(string p)
    {
        Dictionary<string, object> d = new Dictionary<string, object>();
        try
        {
            bool dir = Directory.Exists(p);
            if (!dir && !File.Exists(p)) return null;
            bool cloud = false;
            if (dir)
            {
                List<string> kids = new List<string>(); int n = 0;
                try { foreach (string k in Directory.EnumerateFileSystemEntries(p)) { if (n < 8) kids.Add(Path.GetFileName(k)); n++; if (n > 5000) break; } } catch { }
                d["count"] = n; d["kids"] = kids;
            }
            else
            {
                FileInfo fi = new FileInfo(p);
                int at = (int)fi.Attributes;
                cloud = (at & 0x400000) != 0 || (at & 0x40000) != 0 || (fi.Attributes & FileAttributes.Offline) != 0;
                d["size"] = fi.Length; d["mt"] = Ms(fi.LastWriteTimeUtc); d["cloud"] = cloud;
                string ext = fi.Extension.ToLowerInvariant();
                if (!cloud && Array.IndexOf(TextExt, ext) >= 0 && fi.Length < 8 * 1024 * 1024)
                {
                    using (StreamReader sr = new StreamReader(p, Encoding.UTF8, true)) { char[] buf = new char[1400]; int n = sr.Read(buf, 0, buf.Length); d["text"] = new string(buf, 0, n); }
                }
                d["app"] = ShellX.FriendlyApp(ext);
                d["ext"] = ext;
            }
            if (!cloud)
            {
                string img = null;
                string ext0 = dir ? "" : Path.GetExtension(p).ToLowerInvariant();
                if (Array.IndexOf(ImgExt, ext0) >= 0)
                {
                    img = DirectUrl(p);
                    if (img == null) img = ImageThumb(p, 420);
                }
                if (img == null && !dir)
                {
                    F.RunSta(delegate
                    {
                        Bitmap b = ShellX.GetImage(p, 256, true);
                        if (b == null) b = ShellX.GetImage(p, 96, false);
                        if (b != null) using (b) using (MemoryStream ms = new MemoryStream()) { b.Save(ms, ImageFormat.Png); img = "data:image/png;base64," + Convert.ToBase64String(ms.ToArray()); }
                    });
                }
                if (img != null) d["img"] = img;
            }
        }
        catch (Exception ex) { d["err"] = ex.Message; }
        return d;
    }


    // ------------------------------------------------------------------ site logos (cached locally, transparent PNG)
    static HashSet<string> logoBusy = new HashSet<string>();
    string LogoFile(string host)
    {
        return SiteLogo.FilePath(Path.Combine(baseDir, "cache", "logos"), host);
    }
    object Logo(string host)
    {
        if (string.IsNullOrEmpty(host)) return null;
        string f = LogoFile(host);
        string url;
        if (SiteLogo.TryCached(f, out url)) return url;
        lock (logoBusy) { if (!logoBusy.Add(host)) return File.Exists(f) ? SiteLogo.UrlOf(f) : null; }
        Bg(delegate
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(f));
                using (Bitmap raw = SiteLogo.FetchBest(host))
                {
                    if (raw != null)
                    {
                        using (Bitmap c = IconPx.Clean(raw))
                            IconPx.SavePng(c, f);
                        F.Post("ev:" + J.Ser(new Dictionary<string, object> { { "e", "logo" }, { "host", host }, { "url", SiteLogo.UrlOf(f) } }));
                    }
                }
            }
            catch (Exception ex) { X.Log("logo " + host + " " + ex.Message); }
            finally { lock (logoBusy) logoBusy.Remove(host); }
        });
        return File.Exists(f) ? SiteLogo.UrlOf(f) : null;
    }

    static readonly string[] ImgExt = { ".png", ".jpg", ".jpeg", ".jfif", ".webp", ".gif", ".bmp", ".ico", ".tif", ".tiff", ".heic", ".avif", ".jxr", ".wdp" };
    static readonly Dictionary<string, string> MimeMap = new Dictionary<string, string> {
        { ".png", "image/png" }, { ".jpg", "image/jpeg" }, { ".jpeg", "image/jpeg" }, { ".jfif", "image/jpeg" }, { ".webp", "image/webp" },
        { ".gif", "image/gif" }, { ".bmp", "image/bmp" }, { ".ico", "image/x-icon" } };

    // Decodes with WIC (png/jpg/webp/gif/bmp/ico/tiff/heic) and returns a small PNG data URL (keeps alpha).
    public static string ImageThumb(string p, int max)
    {
        try
        {
            using (FileStream fs = new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                System.Windows.Media.Imaging.BitmapDecoder dec = System.Windows.Media.Imaging.BitmapDecoder.Create(fs, System.Windows.Media.Imaging.BitmapCreateOptions.PreservePixelFormat, System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
                System.Windows.Media.Imaging.BitmapFrame best = null;
                foreach (System.Windows.Media.Imaging.BitmapFrame f in dec.Frames) if (best == null || f.PixelWidth > best.PixelWidth) best = f;
                if (best == null) return null;
                System.Windows.Media.Imaging.BitmapSource src = best;
                double sc = Math.Min(1.0, (double)max / Math.Max(best.PixelWidth, best.PixelHeight));
                if (sc < 1.0) src = new System.Windows.Media.Imaging.TransformedBitmap(best, new System.Windows.Media.ScaleTransform(sc, sc));
                System.Windows.Media.Imaging.BitmapSource conv = new System.Windows.Media.Imaging.FormatConvertedBitmap(src, System.Windows.Media.PixelFormats.Pbgra32, null, 0);
                System.Windows.Media.Imaging.PngBitmapEncoder enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
                enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(conv));
                using (MemoryStream ms = new MemoryStream()) { enc.Save(ms); return "data:image/png;base64," + Convert.ToBase64String(ms.ToArray()); }
            }
        }
        catch { return null; }
    }

    // Browser-native formats: serve the original file through the local virtual host (instant, full fidelity).
    string DirectUrl(string p)
    {
        try
        {
            string ext = Path.GetExtension(p).ToLowerInvariant();
            string mime; if (!MimeMap.TryGetValue(ext, out mime) || ext == ".ico") return null;
            FileInfo fi = new FileInfo(p);
            if (fi.Length > 40L * 1024 * 1024) return null;
            string dir = Path.Combine(baseDir, "cache", "pv");
            Directory.CreateDirectory(dir);
            string key;
            using (MD5 m = MD5.Create()) { byte[] h = m.ComputeHash(Encoding.UTF8.GetBytes(p.ToLowerInvariant())); StringBuilder b = new StringBuilder(); for (int i = 0; i < 8; i++) b.Append(h[i].ToString("x2")); key = b.ToString(); }
            string dst = Path.Combine(dir, key + ext);
            if (!File.Exists(dst) || new FileInfo(dst).Length != fi.Length || File.GetLastWriteTimeUtc(dst) != fi.LastWriteTimeUtc)
            {
                File.Copy(p, dst, true);
                File.SetLastWriteTimeUtc(dst, fi.LastWriteTimeUtc);
            }
            // keep folder small
            try { FileInfo[] all = new DirectoryInfo(dir).GetFiles(); if (all.Length > 80) foreach (FileInfo o in all.OrderBy(x => x.LastAccessTimeUtc).Take(all.Length - 60)) o.Delete(); } catch { }
            return "https://hbc.local/pv/" + Uri.EscapeDataString(key + ext);
        }
        catch { return null; }
    }

    [DllImport("kernel32.dll")] static extern int GetOEMCP();
    public static string RunCapture(string file, string args, int timeoutMs)
    {
        ProcessStartInfo p = new ProcessStartInfo(file, args);
        p.UseShellExecute = false; p.CreateNoWindow = true; p.RedirectStandardOutput = true; p.RedirectStandardError = true;
        try { p.StandardOutputEncoding = Encoding.GetEncoding(GetOEMCP()); p.StandardErrorEncoding = p.StandardOutputEncoding; } catch { }
        using (Process pr = Process.Start(p))
        {
            StringBuilder sb = new StringBuilder();
            pr.OutputDataReceived += delegate (object s, DataReceivedEventArgs e) { if (e.Data != null) lock (sb) sb.AppendLine(e.Data); };
            pr.ErrorDataReceived += delegate (object s, DataReceivedEventArgs e) { if (e.Data != null) lock (sb) sb.AppendLine(e.Data); };
            pr.BeginOutputReadLine(); pr.BeginErrorReadLine();
            if (!pr.WaitForExit(timeoutMs)) { try { pr.Kill(); } catch { } lock (sb) sb.AppendLine("(zaman aşımı)"); }
            else pr.WaitForExit();
            lock (sb) return sb.ToString();
        }
    }

    static List<object> ProcList(string filter, int take)
    {
        string q = Norm.N(filter ?? "");
        Dictionary<string, long[]> g = new Dictionary<string, long[]>(StringComparer.OrdinalIgnoreCase);
        foreach (Process p in Process.GetProcesses())
        {
            try
            {
                if (q.Length > 0 && !Norm.N(p.ProcessName).Contains(q)) continue;
                long[] v; if (!g.TryGetValue(p.ProcessName, out v)) { v = new long[2]; g[p.ProcessName] = v; }
                v[0] += p.WorkingSet64; v[1]++;
            }
            catch { }
            finally { p.Dispose(); }
        }
        List<object> l = new List<object>();
        foreach (KeyValuePair<string, long[]> kv in g.OrderByDescending(x => x.Value[0]).Take(take))
            l.Add(new Dictionary<string, object> { { "name", kv.Key }, { "mb", kv.Value[0] / 1048576 }, { "n", kv.Value[1] }, { "prot", Array.IndexOf(Protected, kv.Key.ToLowerInvariant()) >= 0 } });
        return l;
    }

    object Cmd(string name, string arg)
    {
        Dictionary<string, object> r = new Dictionary<string, object>();
        switch (name)
        {
            case "ipconfig": r["out"] = RunCapture("ipconfig.exe", "", 8000); break;
            case "ipconfigall": r["out"] = RunCapture("ipconfig.exe", "/all", 8000); break;
            case "flushdns": r["out"] = RunCapture("ipconfig.exe", "/flushdns", 8000); break;
            case "ping":
                {
                    string host = string.IsNullOrEmpty(arg) ? "8.8.8.8" : arg.Trim();
                    List<long> times = new List<long>(); int lost = 0;
                    using (Ping pg = new Ping())
                        for (int i = 0; i < 4; i++)
                        {
                            try { PingReply pr = pg.Send(host, 2000); if (pr.Status == IPStatus.Success) times.Add(pr.RoundtripTime); else lost++; } catch { lost++; }
                            Thread.Sleep(150);
                        }
                    r["host"] = host; r["ok"] = times.Count; r["lost"] = lost;
                    if (times.Count > 0) { r["avg"] = (long)times.Average(); r["min"] = times.Min(); r["max"] = times.Max(); }
                    break;
                }
            case "ip":
                {
                    List<string> loc = new List<string>();
                    foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
                    {
                        if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                        foreach (UnicastIPAddressInformation u in ni.GetIPProperties().UnicastAddresses)
                            if (u.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork) loc.Add(ni.Name + "|" + u.Address);
                    }
                    r["local"] = loc;
                    try { using (WebClient wc = new TWebClient()) { r["public"] = wc.DownloadString("https://api.ipify.org").Trim(); } } catch { r["public"] = ""; }
                    break;
                }
            case "wifi":
                {
                    string inf = RunCapture("netsh.exe", "wlan show interfaces", 6000);
                    Match m = Regex.Match(inf, @"^\s*SSID\s*:\s*(.+?)\s*$", RegexOptions.Multiline);
                    if (!m.Success) { r["err"] = "Wi-Fi bağlantısı bulunamadı (kablolu bağlantı olabilir)"; break; }
                    string ssid = m.Groups[1].Value; r["ssid"] = ssid;
                    string prof = RunCapture("netsh.exe", "wlan show profile name=" + Quote(ssid) + " key=clear", 6000);
                    Match k = Regex.Match(prof, @"(Key Content|[İI]çeri[ğg]i|Content)\s*:\s*(.+?)\s*$", RegexOptions.Multiline);
                    if (k.Success) r["key"] = k.Groups[2].Value; else r["err"] = "Şifre okunamadı";
                    break;
                }
            case "speed":
                {
                    try
                    {
                        int bytes = 25000000;
                        Stopwatch sw = Stopwatch.StartNew();
                        HttpWebRequest rq = (HttpWebRequest)WebRequest.Create("https://speed.cloudflare.com/__down?bytes=" + bytes);
                        rq.Timeout = 30000; rq.UserAgent = "HizliBaslatici";
                        long total = 0;
                        using (WebResponse resp = rq.GetResponse()) using (Stream s = resp.GetResponseStream())
                        {
                            byte[] buf = new byte[65536]; int n;
                            while ((n = s.Read(buf, 0, buf.Length)) > 0) { total += n; if (sw.ElapsedMilliseconds > 20000) break; }
                        }
                        sw.Stop();
                        r["mbps"] = Math.Round(total * 8.0 / sw.Elapsed.TotalSeconds / 1e6, 1); r["mb"] = Math.Round(total / 1e6, 1); r["sec"] = Math.Round(sw.Elapsed.TotalSeconds, 1);
                        using (Ping pg = new Ping()) { PingReply pr = pg.Send("1.1.1.1", 2000); if (pr.Status == IPStatus.Success) r["ping"] = pr.RoundtripTime; }
                    }
                    catch (Exception ex) { r["err"] = ex.Message; }
                    break;
                }
            case "procs": r["list"] = ProcList("", 12); break;
            case "findproc": r["list"] = ProcList(arg, 10); break;
            case "emptybin": SHEmptyRecycleBin(IntPtr.Zero, null, 0x7); r["ok"] = true; break;
            case "unused": r["list"] = Unused(); break;
            default: r["err"] = "bilinmeyen komut"; break;
        }
        return r;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SHEmptyRecycleBin(IntPtr h, string root, uint flags);

    void Power(string name)
    {
        F.BeforeLaunch();
        switch (name)
        {
            case "logoff": Shell("shutdown.exe", "/l"); break;
        }
    }

    object Kill(string name)
    {
        if (string.IsNullOrEmpty(name) || Array.IndexOf(Protected, name.ToLowerInvariant()) >= 0) return new Dictionary<string, object> { { "err", "Bu işlem korunuyor, kapatılmadı" } };
        int n = 0, fail = 0;
        foreach (Process p in Process.GetProcessesByName(name)) { try { p.Kill(); n++; } catch { fail++; } finally { p.Dispose(); } }
        return new Dictionary<string, object> { { "killed", n }, { "failed", fail } };
    }

    List<object> Unused()
    {
        List<object> l = new List<object>();
        long now = Ms(DateTime.UtcNow);
        foreach (AppItem a in X.Apps)
        {
            if (a.hidden || a.store || a.cat == "Sistem araçları" || a.src != "start") continue;
            string t = (a.target ?? "").ToLowerInvariant();
            if (t == "" || t.Contains("\\windows\\") || t.StartsWith("http") || t.StartsWith("steam:")) continue;
            long age = a.last > 0 ? (now - a.last) / 86400000 : -1;
            if (a.last == 0 || age > 90) l.Add(new Dictionary<string, object> { { "id", a.id }, { "name", a.name }, { "ic", a.ic ?? "" }, { "days", age }, { "cat", a.cat }, { "launch", a.launch } });
        }
        return l;
    }

    object Recent()
    {
        string dir = Environment.GetFolderPath(Environment.SpecialFolder.Recent);
        List<FileInfo> lnks = new List<FileInfo>();
        try { lnks = new DirectoryInfo(dir).GetFiles("*.lnk").OrderByDescending(f => f.LastWriteTimeUtc).Take(80).ToList(); } catch { }
        List<object> items = new List<object>();
        HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        F.RunSta(delegate
        {
            foreach (FileInfo f in lnks)
            {
                string t = ShellX.ResolveLnk(f.FullName)[0];
                if (string.IsNullOrEmpty(t) || !seen.Add(t)) continue;
                bool isDir = Directory.Exists(t); if (!isDir && !File.Exists(t)) continue;
                Dictionary<string, object> d = Indexer.FileDict(t, isDir, Ms(f.LastWriteTimeUtc));
                string app = isDir ? "Klasörler" : ShellX.FriendlyApp(Path.GetExtension(t));
                d["app"] = app == "" ? "Diğer" : app;
                items.Add(d);
                if (items.Count >= 40) break;
            }
        });
        return items;
    }

    object Projects(List<string> extra)
    {
        string up = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        List<string> roots = new List<string> { Path.Combine(up, "Projects"), Path.Combine(docs, "projeler"), Path.Combine(docs, "Unreal Projects"), Path.Combine(docs, "Unity Projects"), Path.Combine(up, "source", "repos") };
        if (extra != null) roots.AddRange(extra);
        List<Dictionary<string, object>> l = new List<Dictionary<string, object>>();
        HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string r in roots)
        {
            if (string.IsNullOrEmpty(r) || !Directory.Exists(r)) continue;
            string[] subs; try { subs = Directory.GetDirectories(r); } catch { continue; }
            foreach (string s in subs)
            {
                if (!seen.Add(s)) continue;
                try { if ((new DirectoryInfo(s).Attributes & FileAttributes.Hidden) != 0) continue; } catch { }
                string kind = "Klasör";
                try
                {
                    if (Directory.Exists(Path.Combine(s, "ProjectSettings")) && Directory.Exists(Path.Combine(s, "Assets"))) kind = "Unity";
                    else if (File.Exists(Path.Combine(s, "project.godot"))) kind = "Godot";
                    else if (Directory.GetFiles(s, "*.uproject").Length > 0) kind = "Unreal";
                    else if (File.Exists(Path.Combine(s, "package.json"))) kind = "Node";
                    else if (Directory.GetFiles(s, "*.sln").Length > 0) kind = ".NET";
                    else if (Directory.Exists(Path.Combine(s, ".git"))) kind = "Git";
                }
                catch { }
                long mt = 0; try { mt = Ms(Directory.GetLastWriteTimeUtc(s)); } catch { }
                l.Add(new Dictionary<string, object> { { "path", s }, { "name", Path.GetFileName(s) }, { "kind", kind }, { "mt", mt }, { "root", Path.GetFileName(r) } });
            }
        }
        return l.OrderByDescending(o => (long)o["mt"]).Cast<object>().ToList();
    }

    object LastBuild(string proj)
    {
        string[] names = { "Build", "Builds", "build", "Binaries", "Export", "export", "dist", "Release", "Packaged", "Saved\\StagedBuilds" };
        string[] exts = { ".exe", ".apk", ".aab", ".zip", ".pck", ".msi", ".appx" };
        FileInfo best = null;
        Queue<KeyValuePair<string, int>> q = new Queue<KeyValuePair<string, int>>();
        foreach (string n in names) { string p = Path.Combine(proj, n); if (Directory.Exists(p)) q.Enqueue(new KeyValuePair<string, int>(p, 0)); }
        int guard = 0;
        while (q.Count > 0 && guard++ < 3000)
        {
            KeyValuePair<string, int> cur = q.Dequeue();
            try
            {
                foreach (string f in Directory.GetFiles(cur.Key))
                {
                    if (Array.IndexOf(exts, Path.GetExtension(f).ToLowerInvariant()) < 0) continue;
                    string fn = Path.GetFileName(f).ToLowerInvariant();
                    if (fn.Contains("crashhandler") || fn.StartsWith("unitycrash") || fn.Contains("unins")) continue;
                    FileInfo fi = new FileInfo(f); if (best == null || fi.LastWriteTimeUtc > best.LastWriteTimeUtc) best = fi;
                }
                if (cur.Value < 3) foreach (string dd in Directory.GetDirectories(cur.Key)) q.Enqueue(new KeyValuePair<string, int>(dd, cur.Value + 1));
            }
            catch { }
        }
        if (best == null) return null;
        return Indexer.FileDict(best.FullName, false, Ms(best.LastWriteTimeUtc));
    }

    object Translate(string text, string pair)
    {
        try
        {
            using (WebClient wc = new TWebClient())
            {
                wc.Encoding = Encoding.UTF8;
                wc.Headers["User-Agent"] = "Mozilla/5.0";
                string[] lg = pair.Split('|');
                // Google (gtx) first: fast and accurate; MyMemory as fallback
                try
                {
                    string g = wc.DownloadString("https://translate.googleapis.com/translate_a/single?client=gtx&sl=" + Uri.EscapeDataString(lg[0]) + "&tl=" + Uri.EscapeDataString(lg.Length > 1 ? lg[1] : "tr") + "&dt=t&q=" + Uri.EscapeDataString(text));
                    object root = new System.Web.Script.Serialization.JavaScriptSerializer().DeserializeObject(g);
                    object[] arr = root as object[];
                    object[] segs = arr != null && arr.Length > 0 ? arr[0] as object[] : null;
                    StringBuilder tb = new StringBuilder();
                    if (segs != null) foreach (object o in segs) { object[] seg = o as object[]; if (seg != null && seg.Length > 0 && seg[0] != null) tb.Append(Convert.ToString(seg[0])); }
                    if (tb.Length > 0) return new Dictionary<string, object> { { "text", tb.ToString() }, { "pair", pair }, { "src", "Google" } };
                }
                catch { }
                string url = "https://api.mymemory.translated.net/get?q=" + Uri.EscapeDataString(text) + "&langpair=" + Uri.EscapeDataString(pair);
                Dictionary<string, object> d = J.Obj(wc.DownloadString(url));
                Dictionary<string, object> rd = d.ContainsKey("responseData") ? d["responseData"] as Dictionary<string, object> : null;
                return new Dictionary<string, object> { { "text", WebUtility.HtmlDecode(J.Str(rd, "translatedText")) }, { "pair", pair } };
            }
        }
        catch (Exception ex) { return new Dictionary<string, object> { { "err", ex.Message } }; }
    }

    Dictionary<string, object> fxCache; DateTime fxAt; string fxBase;
    object Rates(string b)
    {
        b = (b ?? "USD").ToUpperInvariant();
        if (fxCache != null && fxBase == b && (DateTime.Now - fxAt).TotalMinutes < 60) return fxCache;
        try
        {
            using (WebClient wc = new TWebClient())
            {
                Dictionary<string, object> d = J.Obj(wc.DownloadString("https://open.er-api.com/v6/latest/" + Uri.EscapeDataString(b)));
                if (d != null && d.ContainsKey("rates")) { fxCache = d; fxAt = DateTime.Now; fxBase = b; }
                else if (fxCache != null && fxBase == b) return fxCache;
                return d;
            }
        }
        catch (Exception ex) { if (fxCache != null && fxBase == b) return fxCache; return new Dictionary<string, object> { { "err", ex.Message } }; }
    }

    object Weather()
    {
        try
        {
            string p = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WindyWidget", "state.txt");
            if (File.Exists(p)) return File.ReadAllText(p);
        }
        catch { }
        return null;
    }

    void FileOp(string op, List<string> files, string dest)
    {
        if (files == null || files.Count == 0 || !Directory.Exists(dest)) return;
        F.BeforeLaunch();
        Thread t = new Thread(delegate ()
        {
            foreach (string f in files)
            {
                try
                {
                    string target = Path.Combine(dest, Path.GetFileName(f.TrimEnd('\\')));
                    bool dir = Directory.Exists(f);
                    Microsoft.VisualBasic.FileIO.UIOption ui = Microsoft.VisualBasic.FileIO.UIOption.AllDialogs;
                    Microsoft.VisualBasic.FileIO.UICancelOption cn = Microsoft.VisualBasic.FileIO.UICancelOption.DoNothing;
                    if (op == "move") { if (dir) Microsoft.VisualBasic.FileIO.FileSystem.MoveDirectory(f, target, ui, cn); else Microsoft.VisualBasic.FileIO.FileSystem.MoveFile(f, target, ui, cn); }
                    else { if (dir) Microsoft.VisualBasic.FileIO.FileSystem.CopyDirectory(f, target, ui, cn); else Microsoft.VisualBasic.FileIO.FileSystem.CopyFile(f, target, ui, cn); }
                }
                catch (Exception ex) { X.Log("fileop " + ex.Message); }
            }
        });
        t.SetApartmentState(ApartmentState.STA); t.IsBackground = true; t.Start();
    }

    void FullShot()
    {
        try
        {
            Rectangle vs = SystemInformation.VirtualScreen;
            using (Bitmap b = new Bitmap(vs.Width, vs.Height))
            {
                using (Graphics g = Graphics.FromImage(b)) g.CopyFromScreen(vs.Left, vs.Top, 0, 0, vs.Size);
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Screenshots");
                Directory.CreateDirectory(dir);
                string f = Path.Combine(dir, "Ekran_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".png");
                b.Save(f, ImageFormat.Png);
                try { Clipboard.SetImage(b); } catch { }
                F.Post("ev:" + J.Ser(new Dictionary<string, object> { { "e", "toast" }, { "text", "Ekran görüntüsü kaydedildi ve panoya kopyalandı" }, { "path", f } }));
            }
        }
        catch (Exception ex) { X.Log("shot " + ex.Message); }
    }
}

static class Program
{
    [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
    [STAThread]
    static void Main(string[] args)
    {
        Harden.Install("HizliBaslatici", args);
        bool created;
        using (Mutex mtx = new Mutex(true, "Local\\HizliBaslatici_WidgetPaketi_SingleInstance", out created))
        {
            if (!created) return; if (!WebView2Check.Ok()) return;
            try { SetProcessDPIAware(); } catch { }
            Application.EnableVisualStyles();
            string dir = Path.GetDirectoryName(Application.ExecutablePath);
            Application.ThreadException += delegate (object s, ThreadExceptionEventArgs e) { try { File.AppendAllText(Path.Combine(dir, "error.log"), DateTime.Now + " " + e.Exception + "\r\n"); } catch { } };
            Application.Run(new LauncherForm(dir));
        }
    }
}

