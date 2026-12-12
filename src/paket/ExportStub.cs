// ExportStub.cs - front of the exported single exe: [stub][base installer][settings zip][footer]
// 1) extract base installer + settings to temp  2) run the SAME setup wizard (interactive)
// 3) after it finishes, apply the exported settings and state, and point HKCU Run to WidgetPaketi.exe (single entry)
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Windows.Forms;
using Microsoft.Win32;

static class ExportStub
{
    static string LogFile;
    static void L(string m) { try { File.AppendAllText(LogFile, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " " + m + "\r\n", new UTF8Encoding(false)); } catch { } }

    [STAThread]
    static void Main(string[] args)
    {
        string self = Application.ExecutablePath;
        string tmp = Path.Combine(Path.GetTempPath(), "WidgetPaketi-Kurulum-" + Guid.NewGuid().ToString("N").Substring(0, 8));
        string L0 = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        LogFile = Path.Combine(tmp, "disa-aktarma-kurulum.log");
        bool silent = false, keepState = false;
        List<string> pass = new List<string>();
        foreach (string a in args)
        {
            string l = a.ToLowerInvariant();
            if (l == "/wpkeepstate") { keepState = true; continue; }
            if (l == "/silent" || l == "/verysilent") silent = true;
            pass.Add(Quote(a));
        }
        try
        {
            Directory.CreateDirectory(tmp);
            ExportCommon.Parts p = ExportCommon.ReadFooter(self);
            if (!p.Found) { MessageBox.Show("Bu dosya geçerli bir Widget Paketi dışa aktarımı değil.", "Widget Paketi", MessageBoxButtons.OK, MessageBoxIcon.Error); return; }
            string setup = Path.Combine(tmp, "WidgetPaketi-Kurulum.exe");
            ExportCommon.CopyRange(self, p.BaseOffset, p.BaseLen, setup);
            string ctl = Path.Combine(tmp, "WidgetPaketi.exe");
            ExportCommon.CopyRange(self, p.CtlOffset, p.CtlLen, ctl);
            string zip = Path.Combine(tmp, "ayarlar.zip");
            ExportCommon.CopyRange(self, p.ZipOffset, p.ZipLen, zip);
            L("extracted base=" + p.BaseLen + " controller=" + p.CtlLen + " zip=" + p.ZipLen);

            // settings BEFORE the wizard, so widgets started by "Widget'ları şimdi başlat" already read them
            bool hadSettings = AnySettingsExist(L0);
            int applied = ApplySettings(zip, L0, keepState);
            L("settings applied=" + applied + " targetHadSettings=" + hadSettings);
            if (applied > 0 && hadSettings && !silent)
            {
                // widgets running before this install still hold their old settings in memory
                bool anyRunning = false;
                foreach (string id in PaketState.Ids) if (Process.GetProcessesByName(id).Length > 0) anyRunning = true;
                if (anyRunning) MessageBox.Show("Aktarılan ayarlar kopyalandı. Zaten çalışan widget'lar bu ayarları bir sonraki açılışta kullanır (Widget Paketi menüsünden Çıkış, sonra Aç).", "Widget Paketi", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }

            ProcessStartInfo psi = new ProcessStartInfo(setup, string.Join(" ", pass.ToArray()));
            psi.UseShellExecute = false;
            Process pr = Process.Start(psi);
            pr.WaitForExit();
            L("installer exit=" + pr.ExitCode);

            InstallController(ctl, L0);
            FixStartup(L0);
        }
        catch (Exception ex)
        {
            L("error " + ex);
            if (!silent) MessageBox.Show("Kurulum tamamlanamadı: " + ex.Message, "Widget Paketi", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    static bool AnySettingsExist(string root)
    {
        foreach (string s in ExportCommon.SettingsFiles) if (File.Exists(Path.Combine(root, s))) return true;
        return false;
    }

    static string Quote(string a) { return a.IndexOf(' ') >= 0 && !a.StartsWith("\"") ? "\"" + a + "\"" : a; }

    // put the tray controller in %LOCALAPPDATA%\WidgetPaketi and start it (it manages the widgets from then on)
    static void InstallController(string ctl, string root)
    {
        string dir = Path.Combine(root, "WidgetPaketi");
        string dst = Path.Combine(dir, "WidgetPaketi.exe");
        Directory.CreateDirectory(dir);
        bool running = Process.GetProcessesByName("WidgetPaketi").Length > 0;
        try
        {
            if (File.Exists(dst) && running) { string old = dst + ".eski"; try { if (File.Exists(old)) File.Delete(old); File.Move(dst, old); } catch { } }
            File.Copy(ctl, dst, true);
            L("controller installed " + dst);
        }
        catch (Exception ex) { L("controller copy: " + ex.Message); }
        // keep a copy of the base installer for future exports on this PC
        try { string tb = Path.Combine(dir, "taban"); Directory.CreateDirectory(tb); File.Copy(Path.Combine(Path.GetDirectoryName(ctl), "WidgetPaketi-Kurulum.exe"), Path.Combine(tb, "WidgetPaketi-Kurulum.exe"), true); } catch { }
        if (!running)
        {
            try { ProcessStartInfo psi = new ProcessStartInfo(dst); psi.WorkingDirectory = dir; psi.UseShellExecute = false; Process.Start(psi); L("controller started"); } catch (Exception ex) { L("controller start: " + ex.Message); }
        }
    }

    static int ApplySettings(string zip, string root, bool keepState)
    {
        int n = 0;
        using (ZipArchive z = ZipFile.OpenRead(zip))
        {
            foreach (ZipArchiveEntry e in z.Entries)
            {
                string name = e.FullName.Replace('\\', '/');
                if (!name.StartsWith("ayarlar/") || name.EndsWith("/")) continue;
                string rel = name.Substring("ayarlar/".Length);
                if (rel.Contains("..")) continue;
                if (keepState && rel.Equals("WidgetPaketi/state.json", StringComparison.OrdinalIgnoreCase)) continue;
                bool allowed = false;
                foreach (string s in ExportCommon.SettingsFiles) if (s.Replace('\\', '/').Equals(rel, StringComparison.OrdinalIgnoreCase)) allowed = true;
                if (!allowed) { L("skip (not in list) " + rel); continue; }
                byte[] data;
                using (Stream s = e.Open()) using (MemoryStream ms = new MemoryStream()) { s.CopyTo(ms); data = ms.ToArray(); }
                data = ExportCommon.PrepareForImport(data);
                string dst = Path.Combine(root, rel.Replace('/', '\\'));
                Directory.CreateDirectory(Path.GetDirectoryName(dst));
                if (File.Exists(dst)) { try { File.Copy(dst, dst + ".onceki", true); } catch { } }
                File.WriteAllBytes(dst, data);
                n++; L("applied " + rel);
            }
        }
        return n;
    }

    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    static void FixStartup(string root)
    {
        try
        {
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey, true))
            {
                if (k == null) return;
                object old = k.GetValue("WidgetStarter");
                string ctl = Path.Combine(root, @"WidgetPaketi\WidgetPaketi.exe");
                if (old != null)
                {
                    k.DeleteValue("WidgetStarter", false);
                    if (File.Exists(ctl)) k.SetValue("WidgetPaketi", "\"" + ctl + "\"", RegistryValueKind.String);
                    L("Run: WidgetStarter -> WidgetPaketi");
                }
            }
        }
        catch (Exception ex) { L("run fix: " + ex.Message); }
    }

}
