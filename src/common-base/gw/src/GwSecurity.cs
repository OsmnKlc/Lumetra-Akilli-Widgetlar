// Güvenlik tab: Defender, firewall, Windows Update + drivers, startup items, suspicious connections, unsigned processes, USB toast, score, weekly maintenance.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.Net;
using System.Text;
using System.Threading;
using Microsoft.Win32;

partial class WidgetForm
{
    readonly object secLock = new object();
    Dictionary<string, object> def = new Dictionary<string, object>();
    List<Dictionary<string, object>> fw = new List<Dictionary<string, object>>();
    List<Dictionary<string, object>> startup = new List<Dictionary<string, object>>();
    List<Dictionary<string, object>> conns = new List<Dictionary<string, object>>(); int connTotal;
    List<Dictionary<string, object>> procs = new List<Dictionary<string, object>>();
    List<Dictionary<string, object>> wuList = new List<Dictionary<string, object>>(), drvList = new List<Dictionary<string, object>>();
    string wuChecked = ""; bool wuBusy, wuInstalling, scanning; string wuErr = "";
    string lastSec;

    static readonly string LocalApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    static readonly string WinDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
    static readonly string[] OwnDirs = {
        Path.Combine(LocalApp, "AgWidget"), Path.Combine(LocalApp, "SistemWidget"), Path.Combine(LocalApp, "WindyWidget"), Path.Combine(LocalApp, "EkranCeviri"), Path.Combine(LocalApp, "GuvenlikWidget"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "AgWidget"), Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "SistemWidget"), Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "GuvenlikWidget") };
    static bool Under(string path, string dir) { return path.StartsWith(dir.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase); }
    static bool IsProtectedApp(string path)
    {
        if (string.IsNullOrEmpty(path)) return false;
        string n = Path.GetFileName(path);
        if (n.Equals("msedgewebview2.exe", StringComparison.OrdinalIgnoreCase)) return true;
        string[] names = new string[] { "AgWidget.exe", "AgWidgetHelper.exe", "WindyWidget.exe", "SistemWidget.exe", "SistemWidgetHelper.exe", "GuvenlikWidget.exe", "GuvenlikWidgetHelper.exe", "EkranCeviri.exe" };
        for (int i = 0; i < names.Length; i++) if (n.Equals(names[i], StringComparison.OrdinalIgnoreCase)) return true;
        foreach (string d in OwnDirs) if (Under(path, d)) return true;
        return false;
    }
    bool IsKnown(string path)
    {
        if (string.IsNullOrEmpty(path) || Under(path, WinDir)) return true;
        if (IsOwnComponent(path)) return true;
        if (path.IndexOf("\\WindowsApps\\", StringComparison.OrdinalIgnoreCase) >= 0) return true;
        return prefs.trusted.Contains(path);
    }
    // Widget Paketi'nin kendi bileşenleri: yalnızca dosya tam olarak %LOCALAPPDATA%\<widget klasörü>\ içindeyse (alt klasör değil)
    // ve dosya adı o klasörün bilinen bileşenlerinden biriyse güvenilir sayılır. Yalnızca ada göre ya da klasörün tamamı için güven verilmez.
    // Kit klasörü: %USERPROFILE%\GuvenlikWidget-Kit (yalnızca GuvenlikWidget.exe / GuvenlikWidgetHelper.exe).
    static bool IsOwnComponent(string path)
    {
        try
        {
            string full = Path.GetFullPath(path);
            string dir = Path.GetDirectoryName(full), name = Path.GetFileName(full);
            if (dir == null) return false;
            string[,] own = {
                { "AgWidget", "AgWidget.exe" }, { "AgWidget", "AgWidgetHelper.exe" },
                { "SistemWidget", "SistemWidget.exe" }, { "SistemWidget", "SistemWidgetHelper.exe" },
                { "GuvenlikWidget", "GuvenlikWidget.exe" }, { "GuvenlikWidget", "GuvenlikWidgetHelper.exe" },
                { "WindyWidget", "WindyWidget.exe" },
                { "HizliBaslatici", "HizliBaslatici.exe" },
                { "EkranCeviri", "EkranCeviri.exe" },
                { "WidgetPaketi", "WidgetPaketi.exe" } };
            for (int i = 0; i < own.GetLength(0); i++)
                if (dir.Equals(Path.Combine(LocalApp, own[i, 0]), StringComparison.OrdinalIgnoreCase) && name.Equals(own[i, 1], StringComparison.OrdinalIgnoreCase)) return true;
            string kit = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "GuvenlikWidget-Kit");
            if (dir.Equals(kit, StringComparison.OrdinalIgnoreCase) && (name.Equals("GuvenlikWidget.exe", StringComparison.OrdinalIgnoreCase) || name.Equals("GuvenlikWidgetHelper.exe", StringComparison.OrdinalIgnoreCase))) return true;
            return false;
        }
        catch { return false; }
    }

    static bool RiskyLocation(string path)
    {
        string p = path.ToLowerInvariant();
        return p.Contains("\\appdata\\local\\temp\\") || p.Contains("\\downloads\\") || p.Contains("\\indirilenler\\") || p.Contains("\\$recycle.bin\\");
    }

    // ---------------- Defender + firewall + startup
    void RefreshSec(bool push)
    {
        Dictionary<string, object> d = new Dictionary<string, object>();
        try
        {
            using (ManagementObjectSearcher s = new ManagementObjectSearcher(@"root\Microsoft\Windows\Defender", "SELECT AntivirusEnabled,RealTimeProtectionEnabled,AntivirusSignatureLastUpdated,AntivirusSignatureAge,QuickScanEndTime,QuickScanAge,FullScanAge,AntivirusSignatureVersion FROM MSFT_MpComputerStatus"))
                foreach (ManagementObject o in s.Get())
                {
                    d["av"] = o["AntivirusEnabled"]; d["rt"] = o["RealTimeProtectionEnabled"];
                    d["sigAge"] = o["AntivirusSignatureAge"]; d["scanAge"] = o["QuickScanAge"];
                    try { d["sigDate"] = ManagementDateTimeConverter.ToDateTime(Convert.ToString(o["AntivirusSignatureLastUpdated"])).ToString("dd.MM HH:mm"); } catch { }
                    try { d["scanDate"] = ManagementDateTimeConverter.ToDateTime(Convert.ToString(o["QuickScanEndTime"])).ToString("dd.MM HH:mm"); } catch { }
                }
            d["ok"] = true;
        }
        catch (Exception ex) { d["ok"] = false; d["err"] = ex.Message; }
        try
        {
            int cnt = 0;
            using (ManagementObjectSearcher s = new ManagementObjectSearcher(@"root\Microsoft\Windows\Defender", "SELECT InitialDetectionTime FROM MSFT_MpThreatDetection"))
                foreach (ManagementObject o in s.Get()) { try { if (ManagementDateTimeConverter.ToDateTime(Convert.ToString(o["InitialDetectionTime"])) > DateTime.Now.AddDays(-30)) cnt++; } catch { } }
            d["threats"] = cnt;
        }
        catch { d["threats"] = -1; }
        d["scanning"] = scanning;
        List<Dictionary<string, object>> f = new List<Dictionary<string, object>>();
        foreach (string[] p in new string[][] { new[] { "domain", "Etki alanı", "DomainProfile" }, new[] { "private", "Özel", "StandardProfile" }, new[] { "public", "Ortak", "PublicProfile" } })
        {
            int on = -1;
            try { object v = Registry.GetValue(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy\" + p[2], "EnableFirewall", null); if (v != null) on = Convert.ToInt32(v); } catch { }
            try { object v = Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\WindowsFirewall\" + p[2], "EnableFirewall", null); if (v != null) on = Convert.ToInt32(v); } catch { }
            f.Add(new Dictionary<string, object> { { "id", p[0] }, { "n", p[1] }, { "on", on != 0 } });
        }
        List<Dictionary<string, object>> st = ReadStartup();
        lock (secLock) { def = d; fw = f; startup = st; }
        if (push) PushSec();
    }

    static readonly string RunKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", Run32Key = @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run", ApprovedKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";
    List<Dictionary<string, object>> ReadStartup()
    {
        List<Dictionary<string, object>> l = new List<Dictionary<string, object>>();
        Action<RegistryKey, string, string, string> addRun = delegate (RegistryKey hive, string key, string hiveName, string scope)
        {
            try
            {
                using (RegistryKey k = hive.OpenSubKey(key))
                using (RegistryKey ap = hive.OpenSubKey(ApprovedKey + scope))
                {
                    if (k == null) return;
                    foreach (string n in k.GetValueNames())
                    {
                        if (n.Length == 0) continue;
                        string cmd = Convert.ToString(k.GetValue(n));
                        l.Add(StartItem(hiveName + "|" + scope + "|" + n, n, cmd, ap, n, hiveName == "HKLM"));
                    }
                }
            }
            catch { }
        };
        RegistryKey cu = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64), lm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        addRun(cu, RunKey, "HKCU", "Run"); addRun(lm, RunKey, "HKLM", "Run"); addRun(lm, Run32Key, "HKLM", "Run32");
        foreach (bool common in new[] { false, true })
        {
            try
            {
                string dir = Environment.GetFolderPath(common ? Environment.SpecialFolder.CommonStartup : Environment.SpecialFolder.Startup);
                using (RegistryKey ap = (common ? lm : cu).OpenSubKey(ApprovedKey + "StartupFolder"))
                    foreach (string f in Directory.GetFiles(dir))
                    {
                        string n = Path.GetFileName(f); if (n.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                        l.Add(StartItem((common ? "HKLM" : "HKCU") + "|StartupFolder|" + n, Path.GetFileNameWithoutExtension(n), f, ap, n, common));
                    }
            }
            catch { }
        }
        return l.OrderBy(x => (string)x["name"], StringComparer.CurrentCultureIgnoreCase).ToList();
    }
    Dictionary<string, object> StartItem(string id, string name, string cmd, RegistryKey approved, string valName, bool admin)
    {
        bool on = true;
        try { byte[] b = approved != null ? approved.GetValue(valName) as byte[] : null; if (b != null && b.Length > 0) on = (b[0] & 1) == 0; } catch { }
        string exe = ExeFromCommand(cmd), pub = "";
        try { if (exe != null && File.Exists(exe)) { FileVersionInfo vi = FileVersionInfo.GetVersionInfo(exe); pub = vi.CompanyName ?? ""; bool ugly = name.Length <= 3 || System.Text.RegularExpressions.Regex.IsMatch(name, "_[0-9A-Fa-f]{12,}$|^\\{?[0-9A-Fa-f-]{30,}\\}?$");
                if (ugly) name = !string.IsNullOrEmpty(vi.FileDescription) && vi.FileDescription.Length < 40 ? vi.FileDescription + (name.Contains("AutoLaunch") ? " (otomatik başlatma)" : "") : Path.GetFileNameWithoutExtension(exe); } } catch { }
        string impact = "";
        try { if (exe != null && File.Exists(exe)) { long len = new FileInfo(exe).Length; impact = len > 40000000 ? "Yüksek etki" : len > 5000000 ? "Orta etki" : "Düşük etki"; } } catch { }
        return new Dictionary<string, object> { { "id", id }, { "name", name }, { "cmd", cmd }, { "exe", exe ?? "" }, { "pub", pub }, { "on", on }, { "admin", admin }, { "impact", impact } };
    }
    public static string ExeFromCommand(string cmd)
    {
        if (string.IsNullOrEmpty(cmd)) return null; cmd = Environment.ExpandEnvironmentVariables(cmd.Trim());
        if (cmd.StartsWith("\"")) { int e = cmd.IndexOf('"', 1); return e > 1 ? cmd.Substring(1, e - 1) : null; }
        int i = cmd.IndexOf(".exe", StringComparison.OrdinalIgnoreCase); if (i > 0) return cmd.Substring(0, i + 4);
        return cmd.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) ? cmd : cmd.Split(' ')[0];
    }
    void StartupToggle(string id, bool on)
    {
        string[] p = id.Split(new[] { '|' }, 3); if (p.Length != 3) return;
        string hive = p[0], scope = p[1], name = p[2]; string msg;
        if (hive == "HKCU")
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(ApprovedKey + scope))
                {
                    byte[] v = new byte[12]; v[0] = (byte)(on ? 2 : 3); if (!on) BitConverter.GetBytes(DateTime.Now.ToFileTime()).CopyTo(v, 4);
                    k.SetValue(name, v, RegistryValueKind.Binary);
                }
                msg = name + (on ? " açılışta başlayacak" : " artık açılışta başlamayacak");
            }
            catch (Exception ex) { msg = "Değiştirilemedi: " + ex.Message; }
        }
        else
        {
            string r = Helper("startup|" + scope + "|" + name + "|" + (on ? "on" : "off"), 30, true);
            msg = r != null && r.StartsWith("ok") ? name + (on ? " açılışta başlayacak" : " artık açılışta başlamayacak") : "Değiştirilemedi: " + (r ?? "yönetici izni gerekli");
        }
        Done("startup", msg); RefreshSec(true);
    }

    // ---------------- connections (IP → country, cached)
    Dictionary<string, string> geo; DateTime geoSaved;
    void LoadGeo() { if (geo != null) return; geo = new Dictionary<string, string>(); try { string f = Path.Combine(baseDir, "geo.json"); if (File.Exists(f)) geo = js.Deserialize<Dictionary<string, string>>(File.ReadAllText(f)) ?? geo; } catch { } }
    void Geo(List<string> ips)
    {
        LoadGeo();
        List<string> need = ips.Where(i => !geo.ContainsKey(i)).Distinct().Take(90).ToList();
        if (need.Count == 0) return;
        try
        {
            using (WebClient wc = new TWebClient())
            {
                wc.Encoding = Encoding.UTF8; wc.Headers[HttpRequestHeader.ContentType] = "application/json";
                string body = js.Serialize(need.Select(i => new Dictionary<string, object> { { "query", i }, { "fields", "status,countryCode,country,org,query" }, { "lang", "tr" } }).ToList());
                string r = wc.UploadString("http://ip-api.com/batch", body);
                foreach (Dictionary<string, object> o in js.Deserialize<List<Dictionary<string, object>>>(r))
                    if (S(o, "status") == "success") geo[S(o, "query")] = S(o, "countryCode") + "|" + S(o, "country") + "|" + S(o, "org");
            }
            if ((DateTime.Now - geoSaved).TotalSeconds > 30) { File.WriteAllText(Path.Combine(baseDir, "geo.json"), js.Serialize(geo)); geoSaved = DateTime.Now; }
        }
        catch (Exception ex) { Trace("geo " + ex.Message); }
    }
    void RefreshConns()
    {
        List<Nat.Conn> all = Nat.TcpConns();
        List<Nat.Conn> est = all.Where(c => c.State == 5 && Nat.IsPublic(c.Remote) && c.Pid > 4).ToList();
        Dictionary<int, string> paths = new Dictionary<int, string>();
        HashSet<string> blocked = AgBlocked();
        List<Dictionary<string, object>> sus = new List<Dictionary<string, object>>(); List<string> ips = new List<string>();
        foreach (var g in est.GroupBy(c => c.Pid))
        {
            string path; if (!paths.TryGetValue(g.Key, out path)) { path = Nat.ProcPath(g.Key); paths[g.Key] = path; }
            if (path == null || IsKnown(path)) continue;
            bool risky = RiskyLocation(path), unsigned = !Nat.IsSigned(path);
            if (!risky && !unsigned) continue;
            Nat.Conn c = g.First(); string ip = c.Remote.ToString(); ips.Add(ip);
            sus.Add(new Dictionary<string, object> { { "pid", g.Key }, { "name", Path.GetFileName(path) }, { "path", path }, { "ip", ip }, { "port", c.RPort }, { "count", g.Count() },
                { "reason", (unsigned ? "İmzasız" : "İmzalı") + (risky ? " · geçici/indirilenler klasöründen çalışıyor" : "") }, { "blocked", blocked.Contains(path) } });
        }
        // programs blocked by AgWidget stay visible here so they can be unblocked
        if (ips.Count > 0) Geo(ips);
        foreach (var s in sus) { string v; if (geo != null && geo.TryGetValue((string)s["ip"], out v)) { string[] p = v.Split('|'); s["cc"] = p[0]; s["country"] = p.Length > 1 ? p[1] : ""; s["org"] = p.Length > 2 ? p[2] : ""; } }
        lock (secLock) { conns = sus; connTotal = est.Count; }
    }

    // ---------------- unsigned / unknown processes (same user, outside Windows, cached signature check)
    void RefreshProcs()
    {
        Dictionary<string, Dictionary<string, object>> byPath = new Dictionary<string, Dictionary<string, object>>(StringComparer.OrdinalIgnoreCase);
        int me = Process.GetCurrentProcess().SessionId;
        HashSet<int> netPids = new HashSet<int>(); try { foreach (var c in Nat.TcpConns()) if (c.State == 5 && Nat.IsPublic(c.Remote)) netPids.Add(c.Pid); } catch { }
        foreach (Process p in Process.GetProcesses())
        {
            try
            {
                if (p.SessionId != me || p.Id <= 4) continue;
                string path = Nat.ProcPath(p.Id); if (path == null || IsKnown(path)) continue;
                Dictionary<string, object> e;
                if (!byPath.TryGetValue(path, out e))
                {
                    if (Nat.IsSigned(path)) { byPath[path] = null; continue; }
                    string desc = ""; try { desc = FileVersionInfo.GetVersionInfo(path).CompanyName ?? ""; } catch { }
                    e = new Dictionary<string, object> { { "name", Path.GetFileName(path) }, { "path", path }, { "pub", desc }, { "count", 0 }, { "net", false }, { "risky", RiskyLocation(path) } };
                    byPath[path] = e;
                }
                if (e == null) continue;
                e["count"] = (int)e["count"] + 1; if (netPids.Contains(p.Id)) e["net"] = true;
            }
            catch { }
            finally { p.Dispose(); }
            Thread.Sleep(2);
        }
        List<Dictionary<string, object>> l = byPath.Values.Where(v => v != null).OrderByDescending(v => (bool)v["risky"]).ThenByDescending(v => (bool)v["net"]).ThenBy(v => (string)v["name"]).ToList();
        lock (secLock) procs = l;
    }
    void KillPath(string path)
    {
        if (IsProtectedApp(path)) { Done("proc", "Bu program widgetların çalışması için gerekli, kapatılamaz."); return; }
        int n = 0, fail = 0;
        foreach (Process p in Process.GetProcesses())
        {
            try { if (string.Equals(Nat.ProcPath(p.Id), path, StringComparison.OrdinalIgnoreCase)) { p.Kill(); n++; } } catch { fail++; }
            finally { p.Dispose(); }
        }
        Done("proc", n > 0 ? Path.GetFileName(path) + " kapatıldı (" + n + " işlem)" : "Kapatılamadı" + (fail > 0 ? " (yetki yok)" : ""));
        Thread.Sleep(800); RefreshProcs(); RefreshConns(); PushSec();
    }

    // ---------------- Defender quick scan
    void QuickScan()
    {
        if (scanning) return; scanning = true; RefreshSec(true);
        string mp = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Windows Defender\\MpCmdRun.exe");
        int rc = -1; try { rc = RunHidden(mp, "-Scan -ScanType 1", 3600000); } catch { }
        string msg;
        if (rc == 0) msg = "Hızlı tarama bitti: tehdit bulunmadı";
        else if (rc == 2) msg = "Hızlı tarama bitti: tehdit bulundu, Windows Güvenliği'ne bak";
        else
        {
            string r = Helper("mpscan", 3600, true);
            msg = r == null ? "Tarama başlatılamadı (" + rc + ")" : r == "ok" ? "Hızlı tarama bitti: tehdit bulunmadı" : r.StartsWith("ok") ? "Tarama bitti: tehdit bulundu, Windows Güvenliği'ne bak" : "Tarama hatası: " + r;
        }
        scanning = false; Done("def", msg); RefreshSec(true);
    }

    // ---------------- Windows Update (search as user; install through the helper)
    void WuCheck(bool manual)
    {
        if (wuBusy) return; wuBusy = true; if (manual) PushSec();
        try
        {
            Type st = Type.GetTypeFromProgID("Microsoft.Update.Session"); dynamic session = Activator.CreateInstance(st);
            session.ClientApplicationID = "GuvenlikWidget";
            dynamic sr = session.CreateUpdateSearcher().Search("IsInstalled=0 and IsHidden=0");
            List<Dictionary<string, object>> sw = new List<Dictionary<string, object>>(), dr = new List<Dictionary<string, object>>();
            int n = sr.Updates.Count;
            for (int i = 0; i < n; i++)
            {
                dynamic u = sr.Updates.Item(i);
                Dictionary<string, object> d = new Dictionary<string, object> { { "id", (string)u.Identity.UpdateID }, { "t", (string)u.Title }, { "size", (long)(decimal)u.MaxDownloadSize } };
                if ((int)u.Type == 2) dr.Add(d); else sw.Add(d);
            }
            lock (secLock) { wuList = sw; drvList = dr; wuChecked = DateTime.Now.ToString("dd.MM HH:mm"); wuErr = ""; }
        }
        catch (Exception ex) { wuErr = ex.Message; Trace("wu " + ex.Message); }
        wuBusy = false; if (manual) { Done("wu", wuErr.Length > 0 ? "Güncelleme denetlenemedi" : "Güncellemeler denetlendi"); PushSec(); }
    }
    void WuInstall(string kind)
    {
        if (wuInstalling) return; wuInstalling = true; PushSec();
        string r = Helper("wuinstall|" + (kind == "driver" ? "driver" : "software"), 7000, true);
        wuInstalling = false;
        string msg = r == null ? "Kurulamadı (yönetici izni gerekli ya da zaman aşımı)" : r.StartsWith("ok 0") ? "Kurulacak güncelleme yok" : r.StartsWith("ok") ? "Güncellemeler kuruldu" + (r.Contains("reboot") ? ", yeniden başlatman gerekiyor" : "") : "Kurulum hatası: " + r;
        Done(kind == "driver" ? "drv" : "wu", msg); WuCheck(false); PushSec();
    }

    // ---------------- weekly maintenance (user-level scheduled task, no admin)
    const string MaintTask = "GuvenlikWidget Haftalik Bakim";
    void SetMaint(bool on)
    {
        string msg;
        if (on)
        {
            string exe = Path.Combine(baseDir, "GuvenlikWidget.exe"), xmlPath = Path.Combine(baseDir, "maint-task.xml");
            string sid = System.Security.Principal.WindowsIdentity.GetCurrent().User.Value;
            string xml = "<?xml version=\"1.0\" encoding=\"UTF-16\"?>\n<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">\n" +
                "<RegistrationInfo><Description>Güvenlik ve Depolama widget'ı: haftalık hızlı Defender taraması ve geçici dosya temizliği.</Description></RegistrationInfo>\n" +
                "<Triggers><CalendarTrigger><StartBoundary>2026-01-04T12:00:00</StartBoundary><Enabled>true</Enabled><ScheduleByWeek><DaysOfWeek><Sunday/></DaysOfWeek><WeeksInterval>1</WeeksInterval></ScheduleByWeek></CalendarTrigger></Triggers>\n" +
                "<Principals><Principal id=\"Author\"><UserId>" + sid + "</UserId><LogonType>InteractiveToken</LogonType><RunLevel>LeastPrivilege</RunLevel></Principal></Principals>\n" +
                "<Settings><MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy><DisallowStartIfOnBatteries>true</DisallowStartIfOnBatteries><StopIfGoingOnBatteries>true</StopIfGoingOnBatteries><StartWhenAvailable>true</StartWhenAvailable><RunOnlyIfIdle>false</RunOnlyIfIdle><ExecutionTimeLimit>PT2H</ExecutionTimeLimit><Priority>7</Priority><Enabled>true</Enabled></Settings>\n" +
                "<Actions Context=\"Author\"><Exec><Command>\"" + exe + "\"</Command><Arguments>/maintain</Arguments></Exec></Actions>\n</Task>\n";
            File.WriteAllText(xmlPath, xml, Encoding.Unicode);
            int rc = RunHidden(Schtasks, "/create /tn \"" + MaintTask + "\" /xml \"" + xmlPath + "\" /f", 20000);
            try { File.Delete(xmlPath); } catch { }
            prefs.maint = rc == 0; msg = rc == 0 ? "Haftalık bakım açık: her pazar 12:00 (bilgisayar kapalıysa açılınca)" : "Bakım görevi oluşturulamadı (" + rc + ")";
        }
        else { RunHidden(Schtasks, "/delete /tn \"" + MaintTask + "\" /f", 20000); prefs.maint = false; msg = "Haftalık bakım kapatıldı"; }
        SavePrefs(); PushCfg(); Done("maint", msg); PushSec();
    }

    // ---------------- USB arrival toast
    ManagementEventWatcher usbWatcher;
    void StartUsb()
    {
        try
        {
            usbWatcher = new ManagementEventWatcher(new WqlEventQuery("SELECT * FROM Win32_VolumeChangeEvent WHERE EventType = 2"));
            usbWatcher.EventArrived += delegate (object s, EventArrivedEventArgs e)
            {
                try
                {
                    string drive = Convert.ToString(e.NewEvent["DriveName"]);
                    DriveInfo di = new DriveInfo(drive); Thread.Sleep(500);
                    if (di.DriveType != DriveType.Removable && di.DriveType != DriveType.Fixed) return;
                    if (di.DriveType == DriveType.Fixed && drive.StartsWith("C", StringComparison.OrdinalIgnoreCase)) return;
                    OnUsb(drive, di.IsReady ? di.VolumeLabel : "", di.IsReady ? di.TotalSize : 0);
                }
                catch (Exception ex) { LogErr("usb", ex); }
            };
            usbWatcher.Start();
        }
        catch (Exception ex) { LogErr("usbwatch", ex); }
    }
    void StopUsb() { try { if (usbWatcher != null) { usbWatcher.Stop(); usbWatcher.Dispose(); } } catch { } }
    void OnUsb(string drive, string label, long size)
    {
        if (!prefs.usbToast) return;
        int autorun = 0; try { autorun = File.Exists(Path.Combine(drive + "\\", "autorun.inf")) ? 1 : 0; } catch { }
        int exes = 0; try { exes = Directory.GetFiles(drive + "\\", "*.exe").Length; } catch { }
        Post("usb:" + js.Serialize(new Dictionary<string, object> { { "drive", drive }, { "label", label }, { "size", size }, { "autorun", autorun }, { "exes", exes } }));
        try { BeginInvoke((Action)delegate { if (!FsStable.AlertGate("USB ayg\u0131t\u0131 tak\u0131ld\u0131", (label != null && label.Length > 0 ? label + " (" + drive + ")" : drive))) RaiseFor(10); }); } catch { }
        RefreshDisks(); PushSto();
    }

    // ---------------- Eksik sürücüler (yalnızca "Tara" ile; kendiliğinden çalışmaz)
    List<Dictionary<string, object>> missList = new List<Dictionary<string, object>>();
    bool missBusy, missDone; string missAt = "", missErr = "";
    static string PnpErrText(int c)
    {
        switch (c)
        {
            case 1: return "Yapılandırılmamış";
            case 3: return "Sürücü bozuk";
            case 10: return "Başlatılamıyor";
            case 12: return "Kaynak yetersiz";
            case 14: return "Yeniden başlatma gerekli";
            case 18: return "Sürücü yeniden kurulmalı";
            case 19: return "Kayıt defteri bozuk";
            case 21: return "Kaldırılıyor";
            case 22: return "Devre dışı";
            case 24: return "Aygıt yok";
            case 28: return "Sürücü yok";
            case 31: return "Sürücü yüklenemedi";
            case 32: return "Sürücü devre dışı";
            case 37: return "Sürücü başlatılamadı";
            case 39: return "Sürücü bozuk veya eksik";
            case 43: return "Windows aygıtı durdurdu";
            default: return "Aygıt hatası (kod " + c + ")";
        }
    }
    void ScanMissing()
    {
        if (missBusy) return; missBusy = true; missErr = ""; PushSec();
        List<Dictionary<string, object>> res = new List<Dictionary<string, object>>();
        try
        {
            using (ManagementObjectSearcher q = new ManagementObjectSearcher("SELECT Name,ConfigManagerErrorCode,DeviceID,PNPClass FROM Win32_PnPEntity WHERE ConfigManagerErrorCode <> 0"))
            foreach (ManagementObject mo in q.Get())
            {
                int code = 0; try { code = Convert.ToInt32(mo["ConfigManagerErrorCode"]); } catch { }
                if (code == 0 || code == 22 || code == 24 || code == 21) continue;   // devre dışı / bağlı değil / kaldırılıyor = sürücü eksikliği değil
                string name = Convert.ToString(mo["Name"] ?? ""); if (name.Length == 0) name = "Bilinmeyen aygıt";
                Dictionary<string, object> d = new Dictionary<string, object> { { "name", name }, { "code", code }, { "status", PnpErrText(code) }, { "devid", Convert.ToString(mo["DeviceID"] ?? "") }, { "uid", "" } };
                res.Add(d);
            }
            MatchDriverUpdates(res);
        }
        catch (Exception ex) { missErr = ex.Message; Trace("miss " + ex.Message); }
        lock (secLock) { missList = res; missDone = true; missAt = DateTime.Now.ToString("HH:mm"); }
        missBusy = false; PushSec();
    }
    // Her eksik aygıt için Windows Update'te uyumlu sürücü arar (IsInstalled=0 and Type='Driver'); yoksa uid boş kalır.
    void MatchDriverUpdates(List<Dictionary<string, object>> res)
    {
        if (res.Count == 0) return;
        try
        {
            Type st = Type.GetTypeFromProgID("Microsoft.Update.Session"); dynamic session = Activator.CreateInstance(st);
            session.ClientApplicationID = "GuvenlikWidget";
            dynamic sr = session.CreateUpdateSearcher().Search("IsInstalled=0 and Type='Driver'");
            int n = sr.Updates.Count;
            foreach (Dictionary<string, object> d in res)
            {
                string dev = ((string)d["devid"]).ToUpperInvariant(), nm = ((string)d["name"]).ToUpperInvariant();
                for (int i = 0; i < n; i++)
                {
                    dynamic u = sr.Updates.Item(i);
                    bool hit = false;
                    try { string hw = (string)u.DriverHardwareID; if (!string.IsNullOrEmpty(hw) && dev.StartsWith(hw.ToUpperInvariant())) hit = true; } catch { }
                    if (!hit) { try { string t = ((string)u.Title).ToUpperInvariant(); string model = ""; try { model = ((string)u.DriverModel).ToUpperInvariant(); } catch { } if (nm.Length > 3 && (t.Contains(nm) || (model.Length > 3 && (nm.Contains(model) || model.Contains(nm))))) hit = true; } catch { } }
                    if (hit) { d["uid"] = (string)u.Identity.UpdateID; break; }
                }
            }
        }
        catch (Exception ex) { Trace("miss wu " + ex.Message); }
    }

    // ---------------- score + push
    void PushSec()
    {
        Dictionary<string, object> o = new Dictionary<string, object>();
        List<Dictionary<string, object>> ded = new List<Dictionary<string, object>>(); int score = 100;
        Action<string, int> minus = delegate (string t, int p) { if (p <= 0) return; ded.Add(new Dictionary<string, object> { { "t", t }, { "p", p } }); score -= p; };
        lock (secLock)
        {
            object v;
            bool rt = def.TryGetValue("rt", out v) && v is bool && (bool)v;
            if (def.ContainsKey("rt") && !rt) minus("Gerçek zamanlı koruma kapalı", 30);
            int sigAge = def.TryGetValue("sigAge", out v) && v != null ? Convert.ToInt32(v) : 0; if (sigAge > 3) minus("Virüs tanımları " + sigAge + " gündür eski", 8);
            int scanAge = def.TryGetValue("scanAge", out v) && v != null ? Convert.ToInt32(v) : 0; if (scanAge > 14) minus("Son tarama " + (scanAge > 1000 ? "hiç yapılmamış" : scanAge + " gün önce"), 6);
            int th = def.TryGetValue("threats", out v) && v != null ? Convert.ToInt32(v) : 0; if (th > 0) minus("Son 30 günde " + th + " tehdit bulundu", 10);
            int fwOff = fw.Count(x => !(bool)x["on"]); if (fwOff > 0) minus(fwOff + " güvenlik duvarı profili kapalı", Math.Min(30, fwOff * 15));
            int sc = conns.Count(x => !(bool)x["blocked"]); if (sc > 0) minus(sc + " şüpheli bağlantı", Math.Min(18, sc * 6));
            int up = procs.Count(x => (bool)x["risky"]), un = procs.Count; if (un > 0) minus(un + " imzasız işlem" + (up > 0 ? " (" + up + " riskli konumda)" : ""), Math.Min(12, un * 2 + up * 3));
            if (wuList.Count > 0) minus(wuList.Count + " Windows güncellemesi bekliyor", 6);
            if (drvList.Count > 0) minus(drvList.Count + " sürücü güncellemesi var", 3);
            if (cDiskPct >= 90) minus("C: diski %" + cDiskPct + " dolu", 8); else if (cDiskPct >= 80) minus("C: diski %" + cDiskPct + " dolu", 4);
            if (smartBad > 0) minus("Disk sağlığı uyarısı", 15);
            o["def"] = def; o["fw"] = fw; o["startup"] = startup; o["conns"] = conns; o["connTotal"] = connTotal; o["procs"] = procs;
            o["wu"] = new Dictionary<string, object> { { "list", wuList }, { "checked", wuChecked }, { "busy", wuBusy }, { "installing", wuInstalling }, { "err", wuErr } };
            o["drv"] = drvList;
            o["miss"] = new Dictionary<string, object> { { "list", missList }, { "busy", missBusy }, { "done", missDone }, { "at", missAt }, { "err", missErr } };
        }
        o["score"] = Math.Max(0, score); o["ded"] = ded; o["maint"] = prefs.maint; o["maintLast"] = MaintLast(); o["helper"] = helperKnown && helperCache;
        string s = js.Serialize(o); lastSec = s; Post("sec:" + s);
    }
    string MaintLast() { try { string f = Path.Combine(baseDir, "maint.json"); return File.Exists(f) ? File.ReadAllText(f) : ""; } catch { return ""; } }
}

// "/maintain": run by the weekly task (user level): quick Defender scan + temp cleanup (old files only), result in maint.json
static class Maint
{
    public static int Run(string baseDir)
    {
        DateTime t0 = DateTime.Now; string scan;
        try
        {
            string mp = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Windows Defender\\MpCmdRun.exe");
            int rc = WidgetForm.RunHidden(mp, "-Scan -ScanType 1", 3600000);
            scan = rc == 0 ? "tehdit yok" : rc == 2 ? "tehdit bulundu" : "tarama yapılamadı (" + rc + ")";
        }
        catch (Exception ex) { scan = "tarama hatası: " + ex.Message; }
        long freed = 0; int files = 0, skipped = 0;
        try { Cleaner.UserTemp(ref freed, ref files, ref skipped); } catch { }
        string j = "{\"at\":\"" + t0.ToString("dd.MM.yyyy HH:mm") + "\",\"scan\":\"" + scan + "\",\"freed\":" + freed + ",\"files\":" + files + "}";
        try { File.WriteAllText(Path.Combine(baseDir, "maint.json"), j); } catch { }
        return 0;
    }
}
