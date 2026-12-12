// ExportCommon.cs - shared by WidgetPaketi.exe (builds the export) and the export stub (applies it).
// Export layout (single exe):  [stub exe][base installer exe][controller WidgetPaketi.exe][settings zip][int64 baseOffset][int64 ctlOffset][int64 zipOffset][magic 16]
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Web.Script.Serialization;

static class ExportCommon
{
    public static readonly byte[] Magic = Encoding.ASCII.GetBytes("WPKEXPORT-v1\0\0\0\0");
    public const int FooterLen = 8 + 8 + 8 + 16;

    public class Parts { public long BaseOffset, BaseLen, CtlOffset, CtlLen, ZipOffset, ZipLen; public bool Found; }

    public static Parts ReadFooter(string exe)
    {
        Parts p = new Parts();
        using (FileStream fs = File.OpenRead(exe))
        {
            if (fs.Length < FooterLen + 2) return p;
            fs.Seek(-FooterLen, SeekOrigin.End);
            byte[] f = new byte[FooterLen]; fs.Read(f, 0, f.Length);
            for (int i = 0; i < 16; i++) if (f[24 + i] != Magic[i]) return p;
            p.BaseOffset = BitConverter.ToInt64(f, 0);
            p.CtlOffset = BitConverter.ToInt64(f, 8);
            p.ZipOffset = BitConverter.ToInt64(f, 16);
            p.BaseLen = p.CtlOffset - p.BaseOffset;
            p.CtlLen = p.ZipOffset - p.CtlOffset;
            p.ZipLen = fs.Length - FooterLen - p.ZipOffset;
            p.Found = p.BaseOffset > 0 && p.BaseLen > 0 && p.ZipLen >= 0;
        }
        return p;
    }

    public static void CopyRange(string src, long off, long len, string dst)
    {
        using (FileStream i = File.OpenRead(src))
        using (FileStream o = File.Create(dst))
        {
            i.Seek(off, SeekOrigin.Begin);
            byte[] buf = new byte[1 << 20];
            while (len > 0) { int n = i.Read(buf, 0, (int)Math.Min(buf.Length, len)); if (n <= 0) break; o.Write(buf, 0, n); len -= n; }
        }
    }

    // settings files that are exported (relative to %LOCALAPPDATA%). Personal data (histories, logs, caches,
    // modem credentials, MAC lists, network names) is NOT included.
    public static readonly string[] SettingsFiles = {
        @"HizliBaslatici\data\bar.json",
        @"HizliBaslatici\data\pins.json",
        @"HizliBaslatici\data\prefs.json",
        @"HizliBaslatici\data\profiles.json",
        @"HizliBaslatici\data\shortcuts.json",
        @"WindyWidget\settings.json",
        @"GuvenlikWidget\settings.json",
        @"SistemWidget\settings.json",
        @"AgWidget\settings.json",
        @"EkranCeviri\settings.json",
        @"WidgetLayout\layout.txt",
        @"WidgetPaketi\state.json",
    };

    // keys removed from AgWidget settings.json (network names / device ids / private host)
    static readonly string[] AgDrop = { "knownMacs", "netRole", "names", "rooms", "blocked", "customHost", "tplResv" };

    public static string Profile { get { return Environment.GetFolderPath(Environment.SpecialFolder.UserProfile); } }

    static string JsonEsc(string s) { return s.Replace("\\", "\\\\"); }

    // prepare a settings file for sharing: scrub + replace this user's profile path with %USERPROFILE%
    public static byte[] PrepareForExport(string rel, byte[] data)
    {
        string txt = Encoding.UTF8.GetString(data);
        bool bom = data.Length >= 3 && data[0] == 0xEF && data[1] == 0xBB && data[2] == 0xBF;
        if (bom) txt = txt.Substring(1);
        if (rel.Equals(@"AgWidget\settings.json", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                JavaScriptSerializer js = new JavaScriptSerializer();
                Dictionary<string, object> d = js.Deserialize<Dictionary<string, object>>(txt);
                foreach (string k in AgDrop) d.Remove(k);
                txt = PaketState.Pretty(js.Serialize(d));
            }
            catch { }
        }
        if (rel.Equals(@"WidgetLayout\layout.txt", StringComparison.OrdinalIgnoreCase))
        {
            // lines: key|pid|... -> zero the pid (other PC)
            string[] lines = txt.Replace("\r\n", "\n").Split('\n');
            for (int i = 0; i < lines.Length; i++) { string[] p = lines[i].Split('|'); if (p.Length > 2) { p[1] = "0"; lines[i] = string.Join("|", p); } }
            txt = string.Join("\r\n", lines);
        }
        string prof = Profile;
        txt = ReplaceNoCase(txt, JsonEsc(prof), "%USERPROFILE%");
        txt = ReplaceNoCase(txt, prof.Replace("\\", "/"), "%USERPROFILE%");
        return new UTF8Encoding(bom).GetBytes(txt);
    }

    public static byte[] PrepareForImport(byte[] data)
    {
        bool bom = data.Length >= 3 && data[0] == 0xEF && data[1] == 0xBB && data[2] == 0xBF;
        string txt = Encoding.UTF8.GetString(data); if (bom) txt = txt.Substring(1);
        string prof = Profile;
        txt = txt.Replace("%USERPROFILE%", JsonEsc(prof));
        return new UTF8Encoding(bom).GetBytes(txt);
    }

    static string ReplaceNoCase(string s, string old, string nw)
    {
        if (string.IsNullOrEmpty(old)) return s;
        int i = 0; StringBuilder sb = new StringBuilder();
        while (true)
        {
            int j = s.IndexOf(old, i, StringComparison.OrdinalIgnoreCase);
            if (j < 0) { sb.Append(s, i, s.Length - i); break; }
            sb.Append(s, i, j - i); sb.Append(nw); i = j + old.Length;
        }
        return sb.ToString();
    }
}
