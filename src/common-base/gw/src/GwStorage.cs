// Depolama tab: disks + SMART, folder sizes / large files / duplicates (background, throttled), Downloads organizer,
// file cleanup (temp + junk, recycle bin, browser caches — moved here from SistemWidget), battery + energy report, programs.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Xml;
using Microsoft.Win32;

static class Cleaner
{
    // user temp older than 2 h + Explorer thumbnail cache (files in use are skipped) — formerly part of SistemWidget's Temizle
    public static void UserTemp(ref long freed, ref int files, ref int skipped)
    {
        CleanDir(Path.GetTempPath(), DateTime.Now.AddHours(-2), ref freed, ref files, ref skipped);
        try
        {
            string ex = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\Windows\Explorer");
            foreach (string f in Directory.GetFiles(ex, "thumbcache_*.db")) { try { long l = new FileInfo(f).Length; File.Delete(f); freed += l; files++; } catch { skipped++; } }
        }
        catch { }
    }
    public static void CleanDir(string dir, DateTime cutoff, ref long freed, ref int files, ref int skipped)
    {
        string[] fs, ds;
        try { fs = Directory.GetFiles(dir); ds = Directory.GetDirectories(dir); } catch { return; }
        foreach (string f in fs)
        {
            try
            {
                FileInfo fi = new FileInfo(f);
                if ((fi.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                if (fi.LastWriteTime > cutoff || fi.CreationTime > cutoff) { skipped++; continue; }
                long len = fi.Length;
                if ((fi.Attributes & FileAttributes.ReadOnly) != 0) fi.Attributes &= ~FileAttributes.ReadOnly;
                fi.Delete(); freed += len; files++;
            }
            catch { skipped++; }
        }
        foreach (string d in ds)
        {
            try
            {
                DirectoryInfo di = new DirectoryInfo(d);
                if ((di.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                CleanDir(d, cutoff, ref freed, ref files, ref skipped);
                if (di.LastWriteTime < cutoff && Directory.GetFileSystemEntries(d).Length == 0) di.Delete();
            }
            catch { }
        }
    }
    public static long SizeOf(string dir, DateTime? olderThan)
    {
        long s = 0; Stack<string> st = new Stack<string>(); st.Push(dir); int n = 0;
        while (st.Count > 0)
        {
            string d = st.Pop();
            try
            {
                foreach (FileSystemInfo i in new DirectoryInfo(d).EnumerateFileSystemInfos())
                {
                    if ((i.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                    if ((i.Attributes & FileAttributes.Directory) != 0) st.Push(i.FullName);
                    else if (olderThan == null || i.LastWriteTime < olderThan.Value) s += ((FileInfo)i).Length;
                    if (++n % 400 == 0) Thread.Sleep(1);
                }
            }
            catch { }
        }
        return s;
    }
}

partial class WidgetForm
{
    readonly object stoLock = new object();
    List<Dictionary<string, object>> disks = new List<Dictionary<string, object>>();
    public int cDiskPct; public int smartBad;
    Dictionary<string, object> scan = new Dictionary<string, object>(); volatile bool scanRunning; volatile string scanProgress = "";
    Dictionary<string, object> bat = new Dictionary<string, object>();
    List<Dictionary<string, object>> progs = new List<Dictionary<string, object>>(), upgrades = new List<Dictionary<string, object>>();
    Dictionary<string, object> dlPlan; long binSize = -1, binCount = -1; string lastSto; string wingetChecked = ""; bool wingetBusy;
    Dictionary<string, object> smart = new Dictionary<string, object>();
    string VaultRoot { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Şifreli Klasör"); } }
    string VaultOpenDir { get { return Vault.OpenDir(VaultRoot); } }
    static string Downloads
    {
        get
        {
            try { object v = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders", "{374DE290-123F-4565-9164-39C4925E467B}", null); if (v != null) return Environment.ExpandEnvironmentVariables(v.ToString()); } catch { }
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        }
    }

    void InitSto()
    {
        try { string f = Path.Combine(baseDir, "smart-cache.json"); if (File.Exists(f)) { var m = js.Deserialize<Dictionary<string, object>>(File.ReadAllText(f)); if (m != null) smart = m; } } catch { }
        try { string f = Path.Combine(baseDir, "scan.json"); if (File.Exists(f)) scan = js.Deserialize<Dictionary<string, object>>(File.ReadAllText(f)) ?? scan; } catch { }
        try { DownloadsPlan(); } catch { }
    }
    // ---------------- disks
    void RefreshDisks()
    {
        List<Dictionary<string, object>> l = new List<Dictionary<string, object>>();
        List<Dictionary<string, object>> phys = new List<Dictionary<string, object>>();
        try
        {
            using (ManagementObjectSearcher s = new ManagementObjectSearcher(@"root\Microsoft\Windows\Storage", "SELECT DeviceId,FriendlyName,MediaType,HealthStatus,BusType,Size FROM MSFT_PhysicalDisk"))
                foreach (ManagementObject o in s.Get())
                    phys.Add(new Dictionary<string, object> { { "id", Convert.ToString(o["DeviceId"]) }, { "name", Convert.ToString(o["FriendlyName"]) }, { "media", Convert.ToInt32(o["MediaType"]) == 4 ? "SSD" : Convert.ToInt32(o["MediaType"]) == 3 ? "HDD" : "" },
                        { "health", Convert.ToInt32(o["HealthStatus"]) }, { "bus", Convert.ToInt32(o["BusType"]) == 17 ? "NVMe" : Convert.ToInt32(o["BusType"]) == 7 ? "USB" : Convert.ToInt32(o["BusType"]) == 11 ? "SATA" : "" }, { "size", Convert.ToInt64(o["Size"]) } });
        }
        catch { }
        Dictionary<string, string> letterDisk = new Dictionary<string, string>();
        try
        {
            using (ManagementObjectSearcher s = new ManagementObjectSearcher(@"root\Microsoft\Windows\Storage", "SELECT DriveLetter,DiskNumber FROM MSFT_Partition"))
                foreach (ManagementObject o in s.Get()) { object dl = o["DriveLetter"]; if (dl != null && Convert.ToInt32(dl) != 0) letterDisk[((char)Convert.ToInt32(dl)).ToString()] = Convert.ToString(o["DiskNumber"]); }
        }
        catch { }
        int bad = 0;
        foreach (var p in phys) { if ((int)p["health"] != 0) bad++; Dictionary<string, object> sm; object x; if (smart.TryGetValue((string)p["id"], out x) && (sm = x as Dictionary<string, object>) != null) foreach (var kv in sm) p[kv.Key] = kv.Value; }
        foreach (DriveInfo d in DriveInfo.GetDrives())
        {
            try
            {
                if (!d.IsReady || (d.DriveType != DriveType.Fixed && d.DriveType != DriveType.Removable)) continue;
                string letter = d.Name.Substring(0, 1); string dn; letterDisk.TryGetValue(letter, out dn);
                Dictionary<string, object> pd = phys.FirstOrDefault(p => (string)p["id"] == dn);
                int pct = (int)Math.Round((d.TotalSize - d.TotalFreeSpace) * 100.0 / d.TotalSize);
                if (letter == "C") cDiskPct = pct;
                l.Add(new Dictionary<string, object> { { "l", letter }, { "label", d.VolumeLabel }, { "total", d.TotalSize }, { "free", d.TotalFreeSpace }, { "pct", pct }, { "removable", d.DriveType == DriveType.Removable }, { "phys", pd } });
            }
            catch { }
        }
        lock (stoLock) { disks = l; smartBad = bad; }
    }
    void ReadSmart()
    {
        string r = Helper("smart", 90, true);
        if (r == null) { Done("smart", "SMART okunamadı (yönetici izni gerekli)"); return; }
        try
        {
            string f = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "GuvenlikWidget\\smart.json");
            Dictionary<string, object> m = new Dictionary<string, object>();
            foreach (Dictionary<string, object> o in js.Deserialize<List<Dictionary<string, object>>>(File.ReadAllText(f)))
                m[S(o, "id")] = new Dictionary<string, object> { { "temp", o["temp"] }, { "wear", o["wear"] }, { "hours", o["hours"] }, { "readErr", o["readErr"] }, { "writeErr", o["writeErr"] } };
            smart = m; File.WriteAllText(Path.Combine(baseDir, "smart-cache.json"), js.Serialize(m));
            Done("smart", "Disk sağlığı ayrıntıları güncellendi");
        }
        catch (Exception ex) { Done("smart", "SMART okunamadı: " + ex.Message); }
        RefreshDisks(); PushSto();
    }

    // ---------------- background scan (lowest priority, throttled; cached in scan.json)
    void RunScan(bool force)
    {
        string cache = Path.Combine(baseDir, "scan.json");
        if (!force && scan.Count == 0) { try { if (File.Exists(cache)) scan = js.Deserialize<Dictionary<string, object>>(File.ReadAllText(cache)) ?? scan; } catch { } }
        if (!force && File.Exists(cache) && (DateTime.Now - File.GetLastWriteTime(cache)).TotalHours < 24) { PushSto(); return; }
        if (scanRunning) return; scanRunning = true; scanProgress = "başladı"; PushSto();
        Thread.CurrentThread.Priority = ThreadPriority.Lowest;
        try
        {
            string prof = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), appData = Path.Combine(prof, "AppData");
            Dictionary<string, long> folders = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            List<KeyValuePair<string, long>> large = new List<KeyValuePair<string, long>>();
            Dictionary<long, List<string>> bySize = new Dictionary<long, List<string>>();
            List<string> roots = new List<string>();
            foreach (string d in SafeDirs("C:\\")) { string n = Path.GetFileName(d); if (n.Equals("Users", StringComparison.OrdinalIgnoreCase) || n.StartsWith("$") || n == "System Volume Information") continue; roots.Add(d); }
            foreach (string d in SafeDirs(prof)) { if (d.Equals(appData, StringComparison.OrdinalIgnoreCase)) continue; roots.Add(d); }
            roots.Add(Path.Combine(appData, "Local")); roots.Add(Path.Combine(appData, "Roaming"));
            int n2 = 0;
            foreach (string root in roots)
            {
                if (closing) return;
                scanProgress = Path.GetFileName(root);
                bool userArea = Under(root, prof) && !Under(root + "\\", appData + "\\") && !root.StartsWith(appData, StringComparison.OrdinalIgnoreCase);
                long total = 0; Stack<string> st = new Stack<string>(); st.Push(root);
                while (st.Count > 0)
                {
                    string d = st.Pop();
                    try
                    {
                        foreach (FileSystemInfo i in new DirectoryInfo(d).EnumerateFileSystemInfos())
                        {
                            if ((i.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                            if ((i.Attributes & FileAttributes.Directory) != 0) { st.Push(i.FullName); continue; }
                            long len = ((FileInfo)i).Length; total += len;
                            if (userArea)
                            {
                                if (len >= 300L << 20) large.Add(new KeyValuePair<string, long>(i.FullName, len));
                                if (len >= 1L << 20) { List<string> l; if (!bySize.TryGetValue(len, out l)) { l = new List<string>(1); bySize[len] = l; } l.Add(i.FullName); }
                            }
                            if (++n2 % 300 == 0) Thread.Sleep(2);
                        }
                    }
                    catch { }
                }
                folders[root] = total;
            }
            scanProgress = "yinelenenler";
            List<Dictionary<string, object>> dups = new List<Dictionary<string, object>>();
            foreach (var kv in bySize.Where(k => k.Value.Count > 1).OrderByDescending(k => k.Key * (k.Value.Count - 1)).Take(200))
            {
                if (closing) return;
                foreach (var g in kv.Value.GroupBy(p => QuickHash(p, kv.Key)).Where(g => g.Key != null && g.Count() > 1))
                {
                    List<string> files = g.ToList(); bool sure = kv.Key <= 512L << 20;
                    if (sure) files = files.GroupBy(p => FullHash(p)).Where(x => x.Key != null && x.Count() > 1).SelectMany(x => x).ToList();
                    if (files.Count > 1) dups.Add(new Dictionary<string, object> { { "size", kv.Key }, { "files", files }, { "sure", sure }, { "waste", kv.Key * (files.Count - 1) } });
                }
                if (dups.Count >= 25) break;
            }
            DateTime old = DateTime.Now.AddDays(-60);
            List<Dictionary<string, object>> largeL = large.OrderByDescending(x => x.Value).Take(15).Select(x =>
            {
                DateTime lw = DateTime.Now; try { lw = File.GetLastWriteTime(x.Key); } catch { }
                string ext = Path.GetExtension(x.Key).ToLowerInvariant(); bool inst = ext == ".iso" || ext == ".exe" || ext == ".msi" || ext == ".zip" || ext == ".rar" || ext == ".7z";
                string why = (inst && Under(x.Key, Downloads)) ? "eski indirme / kurulum dosyası" : lw < old ? DaysAgo(lw) + " değişmedi" : "";
                return new Dictionary<string, object> { { "path", x.Key }, { "size", x.Value }, { "why", why } };
            }).ToList();
            List<Dictionary<string, object>> top = folders.OrderByDescending(x => x.Value).Take(8).Select(x => new Dictionary<string, object> { { "path", x.Key }, { "n", NiceName(x.Key, prof) }, { "size", x.Value } }).ToList();
            scanProgress = "geçici dosyalar";
            long tempUser = Cleaner.SizeOf(Path.GetTempPath(), DateTime.Now.AddHours(-2));
            Dictionary<string, object> res = new Dictionary<string, object> { { "at", DateTime.Now.ToString("dd.MM HH:mm") }, { "folders", top }, { "large", largeL }, { "dups", dups.OrderByDescending(d => (long)d["waste"]).Take(12).ToList() }, { "tempUser", tempUser }, { "browsers", BrowserSizes() } };
            object ts; if (scan.TryGetValue("tempSys", out ts)) res["tempSys"] = ts;
            scan = res;
            File.WriteAllText(cache, js.Serialize(res));
        }
        catch (Exception ex) { LogErr("scan", ex); }
        finally { scanRunning = false; scanProgress = ""; PushSto(); }
    }
    static IEnumerable<string> SafeDirs(string d) { try { return Directory.GetDirectories(d).Where(x => (File.GetAttributes(x) & FileAttributes.ReparsePoint) == 0).ToArray(); } catch { return new string[0]; } }
    static string DaysAgo(DateTime t) { int d = (int)(DateTime.Now - t).TotalDays; return d >= 365 ? (d / 365) + " yıldır" : d >= 30 ? (d / 30) + " aydır" : d + " gündür"; }
    static string NiceName(string p, string prof)
    {
        string n = Path.GetFileName(p);
        Dictionary<string, string> tr = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { { "Desktop", "Masaüstü" }, { "Documents", "Belgeler" }, { "Downloads", "İndirilenler" }, { "Pictures", "Resimler" }, { "Videos", "Videolar" }, { "Music", "Müzik" }, { "Local", "AppData\\Local" }, { "Roaming", "AppData\\Roaming" } };
        string t; return tr.TryGetValue(n, out t) && Under(p, prof) ? t : n;
    }
    static string QuickHash(string p, long size)
    {
        try
        {
            using (FileStream f = new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (SHA1 s = SHA1.Create())
            {
                byte[] buf = new byte[65536]; int n = f.Read(buf, 0, buf.Length); s.TransformBlock(buf, 0, n, null, 0);
                if (size > 3 * 65536) { f.Position = size / 2; n = f.Read(buf, 0, buf.Length); s.TransformBlock(buf, 0, n, null, 0); f.Position = size - 65536; n = f.Read(buf, 0, buf.Length); s.TransformBlock(buf, 0, n, null, 0); }
                s.TransformFinalBlock(buf, 0, 0); return Convert.ToBase64String(s.Hash);
            }
        }
        catch { return null; }
    }
    static string FullHash(string p)
    {
        try
        {
            using (FileStream f = new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (SHA1 s = SHA1.Create())
            {
                byte[] buf = new byte[1 << 20]; int n;
                while ((n = f.Read(buf, 0, buf.Length)) > 0) { s.TransformBlock(buf, 0, n, null, 0); Thread.Sleep(1); }
                s.TransformFinalBlock(buf, 0, 0); return Convert.ToBase64String(s.Hash);
            }
        }
        catch { return null; }
    }
    void RecycleFile(string path)
    {
        string prof = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (string.IsNullOrEmpty(path) || !File.Exists(path) || !Under(path, prof)) { Done("file", "Dosya bulunamadı"); return; }
        bool ok = false; try { ok = Nat.Recycle(path); } catch { }
        Done("file", ok ? Path.GetFileName(path) + " çöp kutusuna gönderildi (geri alınabilir)" : "Gönderilemedi (dosya kullanımda olabilir)");
        if (ok) RemoveFromScan(path);
        RefreshDisks(); RefreshBin(); PushSto();
    }
    void RemoveFromScan(string path)
    {
        try
        {
            object o;
            if (scan.TryGetValue("large", out o)) scan["large"] = ((System.Collections.IEnumerable)o).Cast<Dictionary<string, object>>().Where(d => !string.Equals(S(d, "path"), path, StringComparison.OrdinalIgnoreCase)).ToList();
            if (scan.TryGetValue("dups", out o))
            {
                List<Dictionary<string, object>> nd = new List<Dictionary<string, object>>();
                foreach (Dictionary<string, object> d in (System.Collections.IEnumerable)o)
                {
                    List<string> fl = ((System.Collections.IEnumerable)d["files"]).Cast<object>().Select(x => x.ToString()).Where(x => !string.Equals(x, path, StringComparison.OrdinalIgnoreCase)).ToList();
                    if (fl.Count > 1) { d["files"] = fl; d["waste"] = Convert.ToInt64(d["size"]) * (fl.Count - 1); nd.Add(d); }
                }
                scan["dups"] = nd;
            }
            File.WriteAllText(Path.Combine(baseDir, "scan.json"), js.Serialize(scan));
        }
        catch { }
    }

    // ---------------- Downloads organizer (moves, never deletes; undo log)
    static readonly Dictionary<string, string> DlCats = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    static WidgetForm()
    {
        foreach (string e in "jpg jpeg png gif webp bmp heic svg tif tiff ico".Split(' ')) DlCats["." + e] = "Görseller";
        foreach (string e in "mp4 mkv avi mov webm wmv flv m4v".Split(' ')) DlCats["." + e] = "Videolar";
        foreach (string e in "mp3 wav flac m4a ogg aac wma".Split(' ')) DlCats["." + e] = "Müzik";
        foreach (string e in "pdf doc docx xls xlsx ppt pptx txt csv odt ods rtf epub md".Split(' ')) DlCats["." + e] = "Belgeler";
        foreach (string e in "zip rar 7z tar gz bz2 xz".Split(' ')) DlCats["." + e] = "Arşivler";
        foreach (string e in "exe msi msix msixbundle appx iso apk".Split(' ')) DlCats["." + e] = "Kurulumlar";
    }
    List<KeyValuePair<string, string>> DlMoves()
    {
        List<KeyValuePair<string, string>> l = new List<KeyValuePair<string, string>>();
        string dl = Downloads; DateTime recent = DateTime.Now.AddMinutes(-10);
        foreach (string f in Directory.GetFiles(dl))
        {
            try
            {
                FileInfo fi = new FileInfo(f); string ext = fi.Extension; string cat;
                if (!DlCats.TryGetValue(ext, out cat)) continue;
                if (fi.LastWriteTime > recent || (fi.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue;
                l.Add(new KeyValuePair<string, string>(f, Path.Combine(dl, cat, fi.Name)));
            }
            catch { }
        }
        return l;
    }
    void DownloadsPlan()
    {
        var m = DlMoves();
        dlPlan = new Dictionary<string, object> { { "total", m.Count }, { "cats", m.GroupBy(x => Path.GetFileName(Path.GetDirectoryName(x.Value))).Select(g => new Dictionary<string, object> { { "n", g.Key }, { "c", g.Count() } }).OrderByDescending(d => (int)d["c"]).ToList() }, { "undo", File.Exists(Path.Combine(baseDir, "dl-undo.json")) } };
        PushSto();
    }
    void DownloadsApply()
    {
        var m = DlMoves(); List<string[]> done = new List<string[]>(); int fail = 0;
        foreach (var kv in m)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(kv.Value)); string dst = kv.Value;
                for (int i = 2; File.Exists(dst); i++) dst = Path.Combine(Path.GetDirectoryName(kv.Value), Path.GetFileNameWithoutExtension(kv.Value) + " (" + i + ")" + Path.GetExtension(kv.Value));
                File.Move(kv.Key, dst); done.Add(new[] { kv.Key, dst });
            }
            catch { fail++; }
        }
        if (done.Count > 0) File.WriteAllText(Path.Combine(baseDir, "dl-undo.json"), js.Serialize(done));
        Done("dl", done.Count + " dosya klasörlere taşındı" + (fail > 0 ? ", " + fail + " dosya kullanımda olduğu için kaldı" : "") + ". Geri alabilirsin.");
        DownloadsPlan();
    }
    void DownloadsUndo()
    {
        string f = Path.Combine(baseDir, "dl-undo.json"); if (!File.Exists(f)) return;
        int ok = 0, fail = 0;
        foreach (object[] p in js.Deserialize<object[][]>(File.ReadAllText(f)))
        {
            try { string src = p[0].ToString(), dst = p[1].ToString(); if (File.Exists(dst) && !File.Exists(src)) { File.Move(dst, src); ok++; } else fail++; } catch { fail++; }
        }
        File.Delete(f);
        Done("dl", ok + " dosya eski yerine döndü" + (fail > 0 ? ", " + fail + " dosya taşınmış/silinmiş" : ""));
        DownloadsPlan();
    }

    // ---------------- cleanup
    void RefreshBin() { long s, c; Nat.BinInfo(out s, out c); binSize = s; binCount = c; }
    void EmptyBin()
    {
        long before = binSize; int r = Nat.EmptyBin(); RefreshBin();
        Done("bin", r == 0 || binCount == 0 ? "Çöp kutusu boşaltıldı (" + Gb(before) + ")" : "Boşaltılamadı");
        RefreshDisks(); PushSto();
    }
    void TempClean()
    {
        long freed = 0; int files = 0, skipped = 0;
        Cleaner.UserTemp(ref freed, ref files, ref skipped);
        string r = Helper("systemp", 300, true); long sys = 0;
        if (r != null && r.StartsWith("ok ")) { string[] p = r.Split(' '); long.TryParse(p[1], out sys); int c; if (p.Length > 2 && int.TryParse(p[2], out c)) files += c; }
        string msg = "Geçici dosyalar temizlendi: " + Gb(freed + sys) + " (" + files + " dosya)";
        if (skipped > 0) msg += " · " + skipped + " dosya kullanımda/yeni, atlandı";
        if (r == null) msg += " · Windows geçici dosyaları için yönetici izni verilmedi";
        scan["tempUser"] = Cleaner.SizeOf(Path.GetTempPath(), DateTime.Now.AddHours(-2)); scan["tempSys"] = 0L;
        Done("temp", msg); RefreshDisks(); PushSto();
    }
    static readonly string[][] Browsers = {
        new[] { "Chrome", "chrome", @"%LOCALAPPDATA%\Google\Chrome\User Data" },
        new[] { "Edge", "msedge", @"%LOCALAPPDATA%\Microsoft\Edge\User Data" },
        new[] { "Opera", "opera", @"%LOCALAPPDATA%\Opera Software\Opera Stable|%APPDATA%\Opera Software\Opera Stable" },
        new[] { "Opera GX", "opera", @"%LOCALAPPDATA%\Opera Software\Opera GX Stable|%APPDATA%\Opera Software\Opera GX Stable" },
        new[] { "Brave", "brave", @"%LOCALAPPDATA%\BraveSoftware\Brave-Browser\User Data" },
        new[] { "Firefox", "firefox", @"%LOCALAPPDATA%\Mozilla\Firefox\Profiles" } };
    static List<string> CacheDirs(string[] b)
    {
        List<string> l = new List<string>();
        foreach (string raw in b[2].Split('|'))
        {
            string root = Environment.ExpandEnvironmentVariables(raw); if (!Directory.Exists(root)) continue;
            List<string> profiles = new List<string> { root };
            try { foreach (string d in Directory.GetDirectories(root)) { string n = Path.GetFileName(d); if (n == "Default" || n.StartsWith("Profile ") || b[0] == "Firefox") profiles.Add(d); } } catch { }
            foreach (string p in profiles)
                foreach (string c in new[] { "Cache", "Code Cache", "GPUCache", "cache2", @"Service Worker\CacheStorage", "DawnCache", "GrShaderCache" })
                { string d = Path.Combine(p, c); if (Directory.Exists(d)) l.Add(d); }
        }
        return l.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }
    List<Dictionary<string, object>> BrowserSizes()
    {
        List<Dictionary<string, object>> l = new List<Dictionary<string, object>>();
        foreach (string[] b in Browsers)
        {
            List<string> dirs = CacheDirs(b); if (dirs.Count == 0) continue;
            long s = 0; foreach (string d in dirs) s += Cleaner.SizeOf(d, null);
            l.Add(new Dictionary<string, object> { { "n", b[0] }, { "size", s } });
        }
        return l;
    }
    void BrowserClean(string names)
    {
        List<string> wanted = names.Split(',').Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
        List<string> busy = new List<string>(), done = new List<string>(); long freed = 0; int files = 0, skipped = 0;
        foreach (string[] b in Browsers)
        {
            if (!wanted.Contains(b[0])) continue;
            if (Process.GetProcessesByName(b[1]).Length > 0) { busy.Add(b[0]); continue; }
            foreach (string d in CacheDirs(b)) Cleaner.CleanDir(d, DateTime.Now.AddMinutes(1), ref freed, ref files, ref skipped);
            done.Add(b[0]);
        }
        string msg = done.Count > 0 ? string.Join(", ", done) + " önbelleği temizlendi: " + Gb(freed) : "";
        if (busy.Count > 0) msg += (msg.Length > 0 ? " · " : "") + string.Join(", ", busy) + " açık olduğu için atlandı, kapatıp tekrar dene";
        try { scan["browsers"] = BrowserSizes(); } catch { }
        Done("browser", msg.Length > 0 ? msg : "Temizlenecek tarayıcı seçilmedi"); PushSto();
    }
    public static string Gb(long b) { if (b < 0) return "–"; double g = b / 1073741824.0; return g >= 1 ? g.ToString("0.0", new System.Globalization.CultureInfo("tr-TR")) + " GB" : Math.Round(b / 1048576.0) + " MB"; }

    // ---------------- vault
    void VaultCreate(string pw) { string r = Vault.Create(VaultRoot, pw); Done("vault", r == "ok" ? "Şifreli klasör oluşturuldu. Dosyalarını “Açık” klasörüne koy, işin bitince Kilitle." : r); if (r == "ok") OpenPath(VaultOpenDir, false); PushSto(); }
    void VaultOpen(string pw) { int n; string r = Vault.Open(VaultRoot, pw, out n); Done("vault", r.StartsWith("ok") ? "Kilit açıldı" + (n > 0 ? ": " + n + " dosya" : "") + r.Substring(2) : r); if (r.StartsWith("ok")) OpenPath(VaultOpenDir, false); PushSto(); }
    void VaultLock(string pw) { int n; string r = Vault.Lock(VaultRoot, pw, out n); Done("vault", r.StartsWith("ok") ? "Kilitlendi: " + n + " dosya şifrelendi" + r.Substring(2) : r); PushSto(); }

    // ---------------- battery + energy
    void ReadBattery(bool force)
    {
        string xml = Path.Combine(baseDir, "battery.xml");
        try
        {
            if (force || !File.Exists(xml) || (DateTime.Now - File.GetLastWriteTime(xml)).TotalHours > 20)
                RunHidden(Path.Combine(Environment.SystemDirectory, "powercfg.exe"), "/batteryreport /xml /output \"" + xml + "\"", 60000);
            if (!File.Exists(xml)) { bat = new Dictionary<string, object> { { "has", false } }; return; }
            XmlDocument d = new XmlDocument(); d.Load(xml);
            XmlNamespaceManager ns = new XmlNamespaceManager(d.NameTable); ns.AddNamespace("b", d.DocumentElement.NamespaceURI);
            XmlNode b = d.SelectSingleNode("//b:Batteries/b:Battery", ns);
            if (b == null) { bat = new Dictionary<string, object> { { "has", false } }; return; }
            Func<string, long> num = delegate (string n) { XmlNode x = b.SelectSingleNode("b:" + n, ns); long v; return x != null && long.TryParse(x.InnerText, out v) ? v : -1; };
            long design = num("DesignCapacity"), full = num("FullChargeCapacity"), cyc = num("CycleCount");
            Dictionary<string, object> o = new Dictionary<string, object> { { "has", true }, { "design", design }, { "full", full }, { "cycles", cyc }, { "health", design > 0 && full > 0 ? (int)Math.Round(full * 100.0 / design) : -1 }, { "at", File.GetLastWriteTime(xml).ToString("dd.MM HH:mm") } };
            XmlNode name = b.SelectSingleNode("b:Id", ns); if (name != null) o["name"] = name.InnerText;
            bat = o;
        }
        catch (Exception ex) { LogErr("battery", ex); }
    }
    Dictionary<string, double> energyAcc = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase); Dictionary<int, double> lastCpu = new Dictionary<int, double>();
    void EnergySample()
    {
        // estimate: share of CPU time per app over roughly the last two hours (decaying sum); Windows has no public per-app energy API
        Dictionary<int, double> now = new Dictionary<int, double>(); Dictionary<string, double> delta = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (Process p in Process.GetProcesses())
        {
            try { if (p.Id <= 4) continue; double t = p.TotalProcessorTime.TotalMilliseconds; now[p.Id] = t; double prev; if (lastCpu.TryGetValue(p.Id, out prev) && t >= prev) { string n = p.ProcessName; double dv; delta.TryGetValue(n, out dv); delta[n] = dv + (t - prev); } }
            catch { }
            finally { p.Dispose(); }
        }
        lastCpu = now;
        lock (energyAcc)
        {
            foreach (string k in energyAcc.Keys.ToList()) { energyAcc[k] *= 0.992; if (energyAcc[k] < 1) energyAcc.Remove(k); }
            foreach (var kv in delta) { if (kv.Key == "Idle") continue; double v; energyAcc.TryGetValue(kv.Key, out v); energyAcc[kv.Key] = v + kv.Value; }
        }
    }
    List<Dictionary<string, object>> EnergyTop()
    {
        lock (energyAcc)
        {
            double sum = energyAcc.Values.Sum(); if (sum <= 0) return new List<Dictionary<string, object>>();
            return energyAcc.OrderByDescending(x => x.Value).Take(5).Select(x => new Dictionary<string, object> { { "n", x.Key }, { "pct", Math.Round(x.Value * 100 / sum) } }).ToList();
        }
    }

    // ---------------- programs (registry) + winget upgrades
    void ReadPrograms()
    {
        List<Dictionary<string, object>> l = new List<Dictionary<string, object>>(); HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var src in new[] { new { H = RegistryHive.LocalMachine, V = RegistryView.Registry64, N = "LM64" }, new { H = RegistryHive.LocalMachine, V = RegistryView.Registry32, N = "LM32" }, new { H = RegistryHive.CurrentUser, V = RegistryView.Registry64, N = "CU" } })
        {
            try
            {
                using (RegistryKey root = RegistryKey.OpenBaseKey(src.H, src.V).OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"))
                {
                    if (root == null) continue;
                    foreach (string sk in root.GetSubKeyNames())
                    {
                        using (RegistryKey k = root.OpenSubKey(sk))
                        {
                            if (k == null) continue;
                            string name = k.GetValue("DisplayName") as string, un = k.GetValue("UninstallString") as string;
                            if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(un)) continue;
                            if (Convert.ToInt32(k.GetValue("SystemComponent", 0)) == 1 || k.GetValue("ParentKeyName") != null) continue;
                            if (!seen.Add(name + "|" + (k.GetValue("DisplayVersion") ?? ""))) continue;
                            string date = k.GetValue("InstallDate") as string ?? ""; DateTime dt = DateTime.MinValue;
                            if (date.Length == 8) DateTime.TryParseExact(date, "yyyyMMdd", null, System.Globalization.DateTimeStyles.None, out dt);
                            long kb = 0; try { kb = Convert.ToInt64(k.GetValue("EstimatedSize", 0)); } catch { }
                            l.Add(new Dictionary<string, object> { { "key", src.N + "|" + sk }, { "n", name }, { "v", k.GetValue("DisplayVersion") ?? "" }, { "pub", k.GetValue("Publisher") ?? "" }, { "date", dt == DateTime.MinValue ? "" : dt.ToString("dd.MM.yyyy") }, { "days", dt == DateTime.MinValue ? 99999 : (int)(DateTime.Now - dt).TotalDays }, { "size", kb * 1024 } });
                        }
                    }
                }
            }
            catch { }
        }
        lock (stoLock) progs = l.OrderBy(x => (string)x["n"], StringComparer.CurrentCultureIgnoreCase).ToList();
    }
    static string Winget { get { string p = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\WindowsApps\winget.exe"); return File.Exists(p) ? p : "winget.exe"; } }
    void WingetCheck(bool manual)
    {
        if (wingetBusy) return; wingetBusy = true; if (manual) PushSto();
        try
        {
            string o = RunOut(Winget, "upgrade --include-unknown --accept-source-agreements --disable-interactivity", 180000, Encoding.UTF8);
            if (o != null) { List<Dictionary<string, object>> u = ParseWinget(o); lock (stoLock) upgrades = u; wingetChecked = DateTime.Now.ToString("dd.MM HH:mm"); }
        }
        catch (Exception ex) { Trace("winget " + ex.Message); }
        wingetBusy = false;
    }
    static List<Dictionary<string, object>> ParseWinget(string o)
    {
        List<Dictionary<string, object>> l = new List<Dictionary<string, object>>();
        string[] lines = o.Replace("\r\n", "\n").Split('\n').Select(x => { int i = x.LastIndexOf('\r'); return i >= 0 ? x.Substring(i + 1) : x; }).ToArray();
        int h = -1; for (int i = 1; i < lines.Length; i++) if (Regex.IsMatch(lines[i], "^-{10,}")) { h = i - 1; break; }
        if (h < 0) return l;
        string head = lines[h]; List<int> cols = Regex.Matches(head, @"\S+").Cast<Match>().Select(m => m.Index).ToList();
        if (cols.Count < 4) return l;
        for (int i = h + 2; i < lines.Length; i++)
        {
            string ln = lines[i]; if (ln.Trim().Length == 0 || ln.Length < cols[3]) break;
            Func<int, string> col = c => { int s = cols[c], e = c + 1 < cols.Count ? cols[c + 1] : ln.Length; if (s >= ln.Length) return ""; return ln.Substring(s, Math.Min(e, ln.Length) - s).Trim(); };
            string id = col(1); if (!Regex.IsMatch(id, @"^[\w.\-+]+$")) continue;
            l.Add(new Dictionary<string, object> { { "n", col(0).TrimEnd('…') }, { "id", id }, { "cur", col(2) }, { "av", col(3) } });
        }
        return l;
    }
    void WingetUpgrade(string id)
    {
        if (!Regex.IsMatch(id ?? "", @"^[\w.\-+]+$")) return;
        Toast(id + " güncelleniyor… (kurulum yönetici izni isteyebilir)");
        int rc = -1;
        try
        {
            ProcessStartInfo si = new ProcessStartInfo(Winget, "upgrade --id " + id + " -e --accept-package-agreements --accept-source-agreements --disable-interactivity") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            using (Process p = Process.Start(si)) { p.StandardOutput.ReadToEndAsync(); p.StandardError.ReadToEndAsync(); if (p.WaitForExit(1800000)) rc = p.ExitCode; }
        }
        catch { }
        Done("prog", rc == 0 ? id + " güncellendi" : id + " güncellenemedi (kod " + rc + ")");
        WingetCheck(false); ReadPrograms(); PushSto();
    }
    void Uninstall(string key)
    {
        string[] p = (key ?? "").Split(new[] { '|' }, 2); if (p.Length != 2) return;
        RegistryHive hv = p[0] == "CU" ? RegistryHive.CurrentUser : RegistryHive.LocalMachine; RegistryView vw = p[0] == "LM32" ? RegistryView.Registry32 : RegistryView.Registry64;
        string un = null, name = "";
        using (RegistryKey k = RegistryKey.OpenBaseKey(hv, vw).OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\" + p[1])) if (k != null) { un = k.GetValue("UninstallString") as string; name = k.GetValue("DisplayName") as string ?? ""; }
        if (string.IsNullOrEmpty(un)) { Done("prog", "Kaldırma bilgisi bulunamadı"); return; }
        // runs the program's own uninstaller (it asks again and can be cancelled there)
        try
        {
            string exe, args; un = Environment.ExpandEnvironmentVariables(un.Trim());
            if (un.StartsWith("\"")) { int e = un.IndexOf('"', 1); exe = un.Substring(1, e - 1); args = un.Substring(e + 1).Trim(); }
            else { int i = un.IndexOf(".exe", StringComparison.OrdinalIgnoreCase); exe = i > 0 ? un.Substring(0, i + 4) : un; args = i > 0 ? un.Substring(i + 4).Trim() : ""; }
            if (Path.GetFileName(exe).Equals("msiexec.exe", StringComparison.OrdinalIgnoreCase)) args = Regex.Replace(args, @"/I\{", "/X{", RegexOptions.IgnoreCase);
            Process pr = Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = true });
            Done("prog", name + " kaldırıcısı açıldı; oradaki adımları izle");
            Bg(delegate { try { pr.WaitForExit(1800000); } catch { } ReadPrograms(); PushSto(); });
        }
        catch (Exception ex) { Done("prog", "Kaldırıcı açılamadı: " + ex.Message); }
    }

    void PushSto()
    {
        Dictionary<string, object> o = new Dictionary<string, object>();
        lock (stoLock)
        {
            o["disks"] = disks; o["progs"] = progs;
            HashSet<string> upNames = new HashSet<string>(upgrades.Select(u => (string)u["n"]), StringComparer.OrdinalIgnoreCase);
            o["upgrades"] = upgrades; o["wingetChecked"] = wingetChecked; o["wingetBusy"] = wingetBusy;
            o["recent"] = progs.Where(x => (int)x["days"] <= 30).OrderBy(x => (int)x["days"]).Take(4).Select(x => x["n"]).ToList();
        }
        o["scan"] = scan; o["scanRunning"] = scanRunning; o["scanProgress"] = scanProgress;
        o["bat"] = bat; o["energy"] = EnergyTop(); o["bin"] = new Dictionary<string, object> { { "size", binSize }, { "count", binCount } };
        o["dl"] = dlPlan; o["dlUndo"] = File.Exists(Path.Combine(baseDir, "dl-undo.json"));
        o["vault"] = new Dictionary<string, object> { { "exists", Vault.Exists(VaultRoot) }, { "open", Vault.IsOpen(VaultRoot) }, { "files", Vault.BlobCount(VaultRoot) }, { "path", VaultRoot } };
        o["downloads"] = Downloads;
        string s = js.Serialize(o); lastSto = s; Post("sto:" + s);
    }
}
