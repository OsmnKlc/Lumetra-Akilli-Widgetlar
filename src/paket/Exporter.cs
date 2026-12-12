// Exporter.cs - "Kurulumu exe olarak dışa aktar": builds a single installer exe = stub + base installer + settings zip
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Windows.Forms;

static class Exporter
{
    public static string LocalApp { get { return Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData); } }

    static Stream Embedded(string name) { return typeof(Exporter).Assembly.GetManifestResourceStream(name); }

    // base installer: prefer an updated file dropped in %LOCALAPPDATA%\WidgetPaketi\taban\, else the embedded copy
    public static bool WriteBaseInstaller(Stream dst, out string source)
    {
        string ext = Path.Combine(PaketState.Dir, @"taban\WidgetPaketi-Kurulum.exe");
        if (File.Exists(ext)) { using (FileStream f = File.OpenRead(ext)) f.CopyTo(dst); source = ext; return true; }
        using (Stream s = Embedded("base-installer.exe")) { if (s == null) { source = "(yok)"; return false; } s.CopyTo(dst); }
        source = "gömülü"; return true;
    }

    public static byte[] BuildSettingsZip(PaketState st, List<string> included)
    {
        MemoryStream ms = new MemoryStream();
        using (ZipArchive z = new ZipArchive(ms, ZipArchiveMode.Create, true))
        {
            foreach (string rel in ExportCommon.SettingsFiles)
            {
                string p = Path.Combine(LocalApp, rel);
                if (!File.Exists(p)) continue;
                byte[] data;
                try { data = File.ReadAllBytes(p); } catch { continue; }
                data = ExportCommon.PrepareForExport(rel, data);
                ZipArchiveEntry e = z.CreateEntry("ayarlar/" + rel.Replace('\\', '/'), CompressionLevel.Optimal);
                using (Stream o = e.Open()) o.Write(data, 0, data.Length);
                included.Add(rel);
            }
            StringBuilder m = new StringBuilder();
            m.AppendLine("Widget Paketi - dışa aktarılan ayarlar");
            m.AppendLine("Tarih: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm"));
            m.AppendLine("Dosyalar:"); foreach (string r in included) m.AppendLine("  " + r);
            m.AppendLine("Dahil değil: geçmişler, günlükler, önbellekler, modem/şifre dosyaları, MAC listeleri, ağ adları.");
            ZipArchiveEntry me = z.CreateEntry("ICINDEKILER.txt");
            using (Stream o = me.Open()) { byte[] b = new UTF8Encoding(true).GetBytes(m.ToString()); o.Write(b, 0, b.Length); }
        }
        return ms.ToArray();
    }

    public static bool Export(string dst, PaketState st, Action<int, string> progress, out string err)
    {
        err = "";
        try
        {
            if (progress != null) progress(5, "Kurulum sihirbazı hazırlanıyor…");
            string tmp = dst + ".tmp";
            List<string> included = new List<string>();
            using (FileStream o = File.Create(tmp))
            {
                using (Stream stub = Embedded("export-stub.exe"))
                {
                    if (stub == null) { err = "dışa aktarma başlatıcısı gömülü değil"; return false; }
                    stub.CopyTo(o);
                }
                long baseOff = o.Position; string src;
                if (!WriteBaseInstaller(o, out src)) { err = "taban kurulum exe bulunamadı"; return false; }
                if (progress != null) progress(45, "Ayarlar ve durum toplanıyor…");
                long ctlOff = o.Position;
                using (FileStream c = File.OpenRead(Application.ExecutablePath)) c.CopyTo(o);
                long zipOff = o.Position;
                byte[] zip = BuildSettingsZip(st, included);
                o.Write(zip, 0, zip.Length);
                o.Write(BitConverter.GetBytes(baseOff), 0, 8);
                o.Write(BitConverter.GetBytes(ctlOff), 0, 8);
                o.Write(BitConverter.GetBytes(zipOff), 0, 8);
                o.Write(ExportCommon.Magic, 0, 16);
                Log.W("export: taban=" + src + " ayarlar=" + string.Join(", ", included.ToArray()));
            }
            if (progress != null) progress(90, "Kaydediliyor…");
            if (File.Exists(dst)) File.Delete(dst);
            File.Move(tmp, dst);
            if (progress != null) progress(100, "Kaydedildi");
            return true;
        }
        catch (Exception ex) { err = ex.Message; return false; }
    }

    public static void RunInteractive(PaketState st)
    {
        SaveFileDialog sd = new SaveFileDialog();
        sd.Title = "Kurulumu exe olarak dışa aktar";
        sd.Filter = "Kurulum programı (*.exe)|*.exe";
        sd.FileName = "WidgetPaketi-Kurulum-Ayarlarim.exe";
        sd.InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
        sd.OverwritePrompt = true;
        if (sd.ShowDialog() != DialogResult.OK) return;
        string dst = sd.FileName;
        Form f = new Form(); f.Text = "Kurulumu exe olarak dışa aktar"; f.FormBorderStyle = FormBorderStyle.FixedDialog; f.MaximizeBox = f.MinimizeBox = false;
        f.StartPosition = FormStartPosition.CenterScreen; f.ClientSize = new Size(420, 110); f.Font = new Font("Segoe UI", 9f); f.ShowInTaskbar = true;
        Label l = new Label(); l.SetBounds(16, 14, 390, 22); l.Text = "Hazırlanıyor…";
        ProgressBar pb = new ProgressBar(); pb.SetBounds(16, 42, 388, 20);
        Label p = new Label(); p.SetBounds(16, 70, 390, 32); p.ForeColor = Color.DimGray; p.AutoEllipsis = true; p.Text = dst;
        f.Controls.AddRange(new Control[] { l, pb, p });
        f.ControlBox = false;
        f.Shown += delegate
        {
            Application.DoEvents();
            string err;
            bool ok = Export(dst, st, delegate (int v, string msg) { pb.Value = v; l.Text = msg; Application.DoEvents(); }, out err);
            if (ok)
            {
                l.Text = "Kaydedildi";
                p.Text = dst;
                Button b = new Button(); b.Text = "Tamam"; b.SetBounds(320, 72, 84, 28); b.Click += delegate { f.Close(); };
                Button o = new Button(); o.Text = "Klasörde göster"; o.SetBounds(190, 72, 124, 28);
                o.Click += delegate { try { System.Diagnostics.Process.Start("explorer.exe", "/select,\"" + dst + "\""); } catch { } };
                f.Controls.Add(b); f.Controls.Add(o); f.ControlBox = true;
            }
            else { l.Text = "Dışa aktarılamadı: " + err; f.ControlBox = true; }
        };
        f.ShowDialog();
    }
}
