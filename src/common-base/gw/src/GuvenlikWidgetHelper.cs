// GuvenlikWidgetHelper: the elevated half of Güvenlik ve Depolama Merkezi. Installed only when the user first uses an
// admin-only action (one UAC prompt). Same pattern as AgWidgetHelper:
//   /install   : copies itself to Program Files\GuvenlikWidget, creates C:\ProgramData\GuvenlikWidget (users read-only)
//                and the on-demand "GuvenlikWidgetHelper" scheduled task (current user, highest privileges).
//   /run       : reads ONE request "id|verb|args" from %LOCALAPPDATA%\GuvenlikWidget\helper\req.txt, validates it against a
//                fixed list (Windows Update install, SMART read, firewall profile on, all-users startup toggle, Defender scan)
//                and writes "id|result" to C:\ProgramData\GuvenlikWidget\res.txt.
//   /uninstall : removes the task, the program and the data folder.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using Microsoft.Win32;

static class Helper
{
    const string TaskName = "GuvenlikWidgetHelper";
    static readonly string ProgDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "GuvenlikWidget");
    static readonly string DataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "GuvenlikWidget");
    static readonly string ReqPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GuvenlikWidget\\helper\\req.txt");

    static int Main(string[] a)
    {
        string mode = a.Length > 0 ? a[0].ToLowerInvariant() : "";
        try
        {
            if (mode == "/install") return Install();
            if (mode == "/uninstall") return Uninstall();
            if (mode == "/run") return RunRequest();
            return 2;
        }
        catch (Exception ex) { try { Directory.CreateDirectory(DataDir); File.WriteAllText(Path.Combine(DataDir, "error.txt"), DateTime.Now.ToString("s") + " " + ex); } catch { } return 1; }
    }

    static int Install()
    {
        Directory.CreateDirectory(ProgDir);
        string target = Path.Combine(ProgDir, "GuvenlikWidgetHelper.exe");
        string self = Process.GetCurrentProcess().MainModule.FileName;
        if (!string.Equals(Path.GetFullPath(self), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase)) File.Copy(self, target, true);
        Directory.CreateDirectory(DataDir);
        DirectorySecurity ds = new DirectorySecurity(); ds.SetAccessRuleProtection(true, false);
        ds.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        ds.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        ds.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null), FileSystemRights.ReadAndExecute, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        Directory.SetAccessControl(DataDir, ds);
        string sid = WindowsIdentity.GetCurrent().User.Value;
        string xml =
"<?xml version=\"1.0\" encoding=\"UTF-16\"?>\n" +
"<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">\n" +
"  <RegistrationInfo><Description>Güvenlik ve Depolama widget yardımcısı: Windows Update kurulumu, sistem geçici dosyaları, SMART okuma, güvenlik duvarı, tüm kullanıcılar için başlangıç öğeleri (yalnızca widget tetikler).</Description></RegistrationInfo>\n" +
"  <Principals><Principal id=\"Author\"><UserId>" + sid + "</UserId><LogonType>InteractiveToken</LogonType><RunLevel>HighestAvailable</RunLevel></Principal></Principals>\n" +
"  <Settings><MultipleInstancesPolicy>Queue</MultipleInstancesPolicy><DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries><StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>" +
"<AllowHardTerminate>true</AllowHardTerminate><StartWhenAvailable>false</StartWhenAvailable><AllowStartOnDemand>true</AllowStartOnDemand><Enabled>true</Enabled><Hidden>false</Hidden>" +
"<ExecutionTimeLimit>PT2H</ExecutionTimeLimit><Priority>7</Priority></Settings>\n" +
"  <Actions Context=\"Author\"><Exec><Command>\"" + target + "\"</Command><Arguments>/run</Arguments></Exec></Actions>\n" +
"</Task>\n";
        Type t = Type.GetTypeFromProgID("Schedule.Service"); dynamic svc = Activator.CreateInstance(t); svc.Connect();
        dynamic folder = svc.GetFolder("\\");
        dynamic def = svc.NewTask(0); def.XmlText = xml;
        string sddl = "D:P(A;;FA;;;SY)(A;;FA;;;BA)(A;;GRGX;;;" + sid + ")";
        folder.RegisterTaskDefinition(TaskName, def, 6, null, null, 3, sddl);
        File.WriteAllText(Path.Combine(DataDir, "installed.txt"), DateTime.Now.ToString("s") + " user=" + WindowsIdentity.GetCurrent().Name);
        return 0;
    }

    static int Uninstall()
    {
        try { Type t = Type.GetTypeFromProgID("Schedule.Service"); dynamic svc = Activator.CreateInstance(t); svc.Connect(); svc.GetFolder("\\").DeleteTask(TaskName, 0); } catch { }
        try { Directory.Delete(DataDir, true); } catch { }
        try { ProcessStartInfo psi = new ProcessStartInfo("cmd.exe", "/c timeout /t 2 >nul & rmdir /s /q \"" + ProgDir + "\""); psi.CreateNoWindow = true; psi.UseShellExecute = false; Process.Start(psi); } catch { }
        return 0;
    }

    static int RunRequest()
    {
        Directory.CreateDirectory(DataDir);
        if (!File.Exists(ReqPath)) return 0;
        FileInfo fi = new FileInfo(ReqPath);
        if ((fi.Attributes & FileAttributes.ReparsePoint) != 0 || fi.Length > 2048) { File.Delete(ReqPath); return 3; }
        string line = File.ReadAllText(ReqPath).Trim(); File.Delete(ReqPath);
        string[] p = line.Split('|');
        string id = p[0];
        if (!Regex.IsMatch(id, "^[0-9a-f]{10}$")) return 3;
        File.WriteAllText(Path.Combine(DataDir, "res.txt"), id + "|running");
        string result;
        try { result = Handle(p); } catch (Exception ex) { result = "error " + ex.Message.Replace('\n', ' '); }
        File.WriteAllText(Path.Combine(DataDir, "res.txt"), id + "|" + result);
        return 0;
    }

    static string Handle(string[] p)
    {
        string verb = p.Length > 1 ? p[1] : "";
        switch (verb)
        {
            case "ping": return "ok";
            case "smart": return "ok " + Smart();
            case "wuinstall":
                {
                    // p[2] = "software" | "driver" | comma separated update ids (GUIDs)
                    if (p.Length != 3) return "bad request";
                    string arg = p[2]; HashSet<string> ids = null;
                    if (arg != "software" && arg != "driver")
                    {
                        ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        foreach (string s in arg.Split(',')) { Guid g; if (!Guid.TryParse(s, out g)) return "bad id"; ids.Add(s); }
                        if (ids.Count == 0 || ids.Count > 50) return "bad id";
                    }
                    return WuInstall(arg, ids);
                }
            case "fwon":
                {
                    if (p.Length != 3) return "bad request";
                    string prof = p[2] == "domain" ? "domainprofile" : p[2] == "private" ? "privateprofile" : p[2] == "public" ? "publicprofile" : null;
                    if (prof == null) return "bad profile";
                    return Exec("netsh.exe", "advfirewall set " + prof + " state on", 20000) == 0 ? "ok" : "failed";
                }
            case "startup":
                {
                    // startup|Run or Run32 or StartupFolder|name|on/off  (HKLM StartupApproved; the entry itself is never removed)
                    if (p.Length != 5 || (p[4] != "on" && p[4] != "off")) return "bad request";
                    string scope = p[2], name = p[3];
                    if (scope != "Run" && scope != "Run32" && scope != "StartupFolder") return "bad scope";
                    if (name.Length == 0 || name.Length > 260 || name.IndexOfAny(new char[] { '\\', '/', '\0' }) >= 0) return "bad name";
                    if (!StartupExists(scope, name)) return "not found";
                    using (RegistryKey k = Registry.LocalMachine.CreateSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\" + scope))
                    {
                        byte[] v = new byte[12]; v[0] = (byte)(p[4] == "on" ? 2 : 3);
                        if (p[4] == "off") BitConverter.GetBytes(DateTime.Now.ToFileTime()).CopyTo(v, 4);
                        k.SetValue(name, v, RegistryValueKind.Binary);
                    }
                    return "ok";
                }
            case "systemp":
                {
                    // moved from SistemWidget: Windows temp, update download cache, error reports, Delivery Optimization cache (old, not in use)
                    long bytes = 0; int count = 0, skipped = 0;
                    string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows), pd = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
                    CleanDir(Path.Combine(win, "Temp"), DateTime.Now.AddHours(-2), ref bytes, ref count, ref skipped);
                    CleanDir(Path.Combine(win, @"SoftwareDistribution\Download"), DateTime.Now.AddDays(-3), ref bytes, ref count, ref skipped);
                    CleanDir(Path.Combine(pd, @"Microsoft\Windows\WER\ReportArchive"), DateTime.Now.AddHours(-2), ref bytes, ref count, ref skipped);
                    CleanDir(Path.Combine(pd, @"Microsoft\Windows\WER\ReportQueue"), DateTime.Now.AddHours(-2), ref bytes, ref count, ref skipped);
                    string o = PsOut("$b=(Get-DeliveryOptimizationPerfSnap).CacheSizeBytes; Delete-DeliveryOptimizationCache -Force -ErrorAction SilentlyContinue; Start-Sleep 1; $a=(Get-DeliveryOptimizationPerfSnap).CacheSizeBytes; Write-Output ($b-$a)", 60000);
                    long dob; if (o != null && long.TryParse(o.Trim(), out dob) && dob > 0) bytes += dob;
                    return "ok " + bytes + " " + count + " " + skipped;
                }
            case "systempsize":
                {
                    long bytes = 0; int count = 0;
                    string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows), pd = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
                    SizeDir(Path.Combine(win, "Temp"), ref bytes, ref count); SizeDir(Path.Combine(win, @"SoftwareDistribution\Download"), ref bytes, ref count);
                    SizeDir(Path.Combine(pd, @"Microsoft\Windows\WER"), ref bytes, ref count);
                    return "ok " + bytes + " " + count;
                }
            case "mpscan":
                {
                    string mp = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Windows Defender\\MpCmdRun.exe");
                    int rc = Exec(mp, "-Scan -ScanType 1", 3600000);
                    return rc == 0 ? "ok" : rc == 2 ? "ok threats" : "failed " + rc;
                }
        }
        return "unknown verb";
    }

    static bool StartupExists(string scope, string name)
    {
        if (scope == "StartupFolder")
        {
            string d = Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup);
            return File.Exists(Path.Combine(d, name));
        }
        string key = scope == "Run32" ? @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run" : @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
        using (RegistryKey k = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64).OpenSubKey(key))
            return k != null && k.GetValue(name) != null;
    }

    static string Smart()
    {
        // MSFT_StorageReliabilityCounter needs admin; the widget shows temperature, wear and power-on hours from this
        string script = "$o=@(); foreach($d in Get-PhysicalDisk){ $r=$d|Get-StorageReliabilityCounter -ErrorAction SilentlyContinue; " +
            "$o+=[pscustomobject]@{id=[string]$d.DeviceId;name=$d.FriendlyName;temp=$r.Temperature;tempMax=$r.TemperatureMax;wear=$r.Wear;hours=$r.PowerOnHours;readErr=$r.ReadErrorsUncorrected;writeErr=$r.WriteErrorsUncorrected} }; " +
            "ConvertTo-Json -Compress -InputObject @($o)";
        string o = PsOut(script, 60000);
        File.WriteAllText(Path.Combine(DataDir, "smart.json"), o ?? "[]", new UTF8Encoding(false));
        return "saved";
    }

    static string WuInstall(string arg, HashSet<string> ids)
    {
        Type st = Type.GetTypeFromProgID("Microsoft.Update.Session"); dynamic session = Activator.CreateInstance(st);
        session.ClientApplicationID = "GuvenlikWidget";
        dynamic searcher = session.CreateUpdateSearcher();
        string crit = "IsInstalled=0 and IsHidden=0" + (arg == "driver" ? " and Type='Driver'" : arg == "software" ? " and Type='Software'" : "");
        dynamic sr = searcher.Search(crit);
        Type ct = Type.GetTypeFromProgID("Microsoft.Update.UpdateColl"); dynamic coll = Activator.CreateInstance(ct);
        int n = sr.Updates.Count;
        for (int i = 0; i < n; i++)
        {
            dynamic u = sr.Updates.Item(i);
            string uid = u.Identity.UpdateID;
            if (ids != null && !ids.Contains(uid)) continue;
            if (!(bool)u.EulaAccepted) { try { u.AcceptEula(); } catch { } }
            coll.Add(u);
        }
        if (coll.Count == 0) return "ok 0 nothing";
        dynamic dl = session.CreateUpdateDownloader(); dl.Updates = coll; dl.Download();
        dynamic inst = session.CreateUpdateInstaller(); inst.Updates = coll;
        dynamic r = inst.Install();
        int code = r.ResultCode; bool reboot = r.RebootRequired;
        return (code == 2 || code == 3 ? "ok " : "failed ") + coll.Count + (reboot ? " reboot" : "") + " code=" + code;
    }

    static void SizeDir(string dir, ref long bytes, ref int count)
    {
        DirectoryInfo di = new DirectoryInfo(dir);
        try { if (!di.Exists || (di.Attributes & FileAttributes.ReparsePoint) != 0) return; } catch { return; }
        try { foreach (FileInfo f in di.GetFiles()) { bytes += f.Length; count++; } foreach (DirectoryInfo d in di.GetDirectories()) if ((d.Attributes & FileAttributes.ReparsePoint) == 0) SizeDir(d.FullName, ref bytes, ref count); } catch { }
    }
    static void CleanDir(string dir, DateTime cutoff, ref long bytes, ref int count, ref int skipped)
    {
        DirectoryInfo di = new DirectoryInfo(dir);
        try { if (!di.Exists || (di.Attributes & FileAttributes.ReparsePoint) != 0) return; } catch { return; }
        FileInfo[] fs; DirectoryInfo[] ds;
        try { fs = di.GetFiles(); ds = di.GetDirectories(); } catch { return; }
        foreach (FileInfo f in fs)
        {
            try
            {
                if ((f.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                if (f.LastWriteTime > cutoff || f.CreationTime > cutoff) { skipped++; continue; }
                long len = f.Length;
                if ((f.Attributes & FileAttributes.ReadOnly) != 0) f.Attributes &= ~FileAttributes.ReadOnly;
                f.Delete(); bytes += len; count++;
            }
            catch { skipped++; }
        }
        foreach (DirectoryInfo d in ds)
        {
            try
            {
                if ((d.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                bool oldDir = d.LastWriteTime < cutoff && d.CreationTime < cutoff;
                CleanDir(d.FullName, cutoff, ref bytes, ref count, ref skipped);
                if (oldDir && d.GetFileSystemInfos().Length == 0) d.Delete();
            }
            catch { }
        }
    }
    static int Exec(string file, string args, int timeout)
    {
        ProcessStartInfo psi = new ProcessStartInfo(file, args); psi.UseShellExecute = false; psi.CreateNoWindow = true;
        psi.RedirectStandardOutput = true; psi.RedirectStandardError = true;
        using (Process pr = Process.Start(psi))
        {
            pr.StandardOutput.ReadToEndAsync(); pr.StandardError.ReadToEndAsync();
            if (!pr.WaitForExit(timeout)) { try { pr.Kill(); } catch { } return -1; }
            return pr.ExitCode;
        }
    }
    static string PsOut(string script, int timeout)
    {
        string enc = Convert.ToBase64String(Encoding.Unicode.GetBytes("[Console]::OutputEncoding=[Text.Encoding]::UTF8; " + script));
        ProcessStartInfo psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell\\v1.0\\powershell.exe"), "-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand " + enc);
        psi.UseShellExecute = false; psi.CreateNoWindow = true; psi.RedirectStandardOutput = true; psi.RedirectStandardError = true; psi.StandardOutputEncoding = Encoding.UTF8;
        using (Process pr = Process.Start(psi))
        {
            var o = pr.StandardOutput.ReadToEndAsync(); pr.StandardError.ReadToEndAsync();
            if (!pr.WaitForExit(timeout)) { try { pr.Kill(); } catch { } return null; }
            return o.Result.Trim();
        }
    }
}
