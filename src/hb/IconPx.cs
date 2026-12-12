using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PixelFormat = System.Drawing.Imaging.PixelFormat;

// Transparent-PNG cleanup (edge flood-fill of a white plate) + site logo fetch + recycle bin.
static class IconPx
{
    public const int CornerMin = 240;
    public const int FloodMin = 232;   // slightly below 240 to catch off-white fringe
    public const int Soft = 1;

    public static Bitmap Clean(Bitmap src)
    {
        if (src == null) return null;
        Bitmap b = To32(src);
        BitmapData d = b.LockBits(new Rectangle(0, 0, b.Width, b.Height), ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
        try
        {
            int w = b.Width, h = b.Height, stride = d.Stride;
            byte[] px = new byte[stride * h];
            Marshal.Copy(d.Scan0, px, 0, px.Length);
            if (!CornersWhite(px, stride, w, h))
            {
                // already a fine 32bpp copy
            }
            else
            {
                Knockout(px, stride, w, h);
            }
            Marshal.Copy(px, 0, d.Scan0, px.Length);
        }
        finally { b.UnlockBits(d); }
        return b;
    }

    public static bool ReprocessFile(string path)
    {
        try
        {
            Bitmap src;
            using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                src = DecodeStream(fs);
            if (src == null) return false;
            using (src)
            using (Bitmap c = Clean(src))
            {
                if (c == null) return false;
                string tmp = path + ".tmp.png";
                c.Save(tmp, ImageFormat.Png);
                File.Replace(tmp, path, null);
                return true;
            }
        }
        catch { try { File.Delete(path + ".tmp.png"); } catch { } return false; }
    }

    public static int ReprocessFolder(string dir)
    {
        int n = 0;
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return 0;
        foreach (string f in Directory.GetFiles(dir, "*.png"))
        {
            try { if (ReprocessFile(f)) n++; } catch { }
        }
        return n;
    }

    public static Bitmap To32(Bitmap src)
    {
        if (src.PixelFormat == PixelFormat.Format32bppArgb)
        {
            Bitmap copy = new Bitmap(src.Width, src.Height, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(copy))
            {
                g.CompositingMode = System.Drawing.Drawing2D.CompositingMode.SourceCopy;
                g.DrawImage(src, 0, 0, src.Width, src.Height);
            }
            return copy;
        }
        Bitmap b = new Bitmap(src.Width, src.Height, PixelFormat.Format32bppArgb);
        using (Graphics g = Graphics.FromImage(b))
        {
            g.Clear(System.Drawing.Color.Transparent);
            g.CompositingMode = System.Drawing.Drawing2D.CompositingMode.SourceCopy;
            g.DrawImage(src, 0, 0, src.Width, src.Height);
        }
        return b;
    }

    public static void SavePng(Bitmap b, string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        string tmp = path + ".tmp";
        b.Save(tmp, ImageFormat.Png);
        if (File.Exists(path)) File.Delete(path);
        File.Move(tmp, path);
    }

    public static bool IsSvg(byte[] data)
    {
        if (data == null || data.Length < 8) return false;
        int i = 0;
        if (data.Length >= 3 && data[0] == 0xEF && data[1] == 0xBB && data[2] == 0xBF) i = 3;
        while (i < data.Length && (data[i] == 0x20 || data[i] == 0x09 || data[i] == 0x0D || data[i] == 0x0A)) i++;
        string head = Encoding.UTF8.GetString(data, i, Math.Min(200, data.Length - i)).TrimStart().ToLowerInvariant();
        return head.StartsWith("<svg") || (head.StartsWith("<?xml") && head.Contains("<svg"));
    }

    public static Bitmap DecodeBytes(byte[] data)
    {
        if (data == null || data.Length < 16) return null;
        if (IsSvg(data)) return RasterizeSvg(data, 128);
        try
        {
            using (MemoryStream ms = new MemoryStream(data))
                return DecodeStream(ms);
        }
        catch { return null; }
    }

    public static Bitmap DecodeFile(string path)
    {
        try
        {
            using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                return DecodeStream(fs);
        }
        catch { return null; }
    }

    public static Bitmap DecodeStream(Stream s)
    {
        BitmapDecoder dec = BitmapDecoder.Create(s, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        BitmapFrame best = null;
        foreach (BitmapFrame fr in dec.Frames)
        {
            if (best == null || fr.PixelWidth * fr.PixelHeight > best.PixelWidth * best.PixelHeight) best = fr;
        }
        if (best == null) return null;
        FormatConvertedBitmap conv = new FormatConvertedBitmap(best, PixelFormats.Bgra32, null, 0);
        int w = conv.PixelWidth, h = conv.PixelHeight;
        if (w <= 0 || h <= 0) return null;
        int stride = w * 4;
        byte[] px = new byte[stride * h];
        conv.CopyPixels(px, stride, 0);
        Bitmap b = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        BitmapData d = b.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        try
        {
            if (d.Stride == stride) Marshal.Copy(px, 0, d.Scan0, px.Length);
            else
            {
                for (int y = 0; y < h; y++)
                    Marshal.Copy(px, y * stride, new IntPtr(d.Scan0.ToInt64() + (long)y * d.Stride), stride);
            }
        }
        finally { b.UnlockBits(d); }
        return b;
    }

    public static Bitmap RasterizeSvg(byte[] data, int size)
    {
        if (data == null || data.Length < 8) return null;
        string tmp = Path.Combine(Path.GetTempPath(), "hb-logo-" + Guid.NewGuid().ToString("n") + ".svg");
        try
        {
            File.WriteAllBytes(tmp, data);
            Bitmap b = ShellX.GetImage(tmp, size, true);
            if (b == null) b = ShellX.GetImage(tmp, size, false);
            return b;
        }
        catch { return null; }
        finally { try { File.Delete(tmp); } catch { } }
    }

    static bool CornersWhite(byte[] px, int stride, int w, int h)
    {
        int[] xs = new int[] { 0, w - 1, 0, w - 1 };
        int[] ys = new int[] { 0, 0, h - 1, h - 1 };
        int ok = 0;
        for (int i = 0; i < 4; i++)
        {
            int o = ys[i] * stride + xs[i] * 4;
            int b = px[o], g = px[o + 1], r = px[o + 2], a = px[o + 3];
            if (a >= 200 && r >= CornerMin && g >= CornerMin && b >= CornerMin) ok++;
        }
        return ok >= 3;
    }

    static bool IsPlate(byte[] px, int o)
    {
        int a = px[o + 3];
        if (a < 20) return true;           // already clear — treat as background so flood can pass
        if (a < 200) return false;         // anti-aliased logo edge, don't flood
        int b = px[o], g = px[o + 1], r = px[o + 2];
        return r >= FloodMin && g >= FloodMin && b >= FloodMin;
    }

    static void Knockout(byte[] px, int stride, int w, int h)
    {
        int n = w * h;
        bool[] flooded = new bool[n];
        int[] q = new int[n];
        int qs = 0, qe = 0;
        Action<int, int> tryEnq = delegate(int x, int y)
        {
            if ((uint)x >= (uint)w || (uint)y >= (uint)h) return;
            int i = y * w + x;
            if (flooded[i]) return;
            if (!IsPlate(px, y * stride + x * 4)) return;
            flooded[i] = true;
            q[qe++] = i;
        };
        for (int x = 0; x < w; x++) { tryEnq(x, 0); tryEnq(x, h - 1); }
        for (int y = 0; y < h; y++) { tryEnq(0, y); tryEnq(w - 1, y); }
        while (qs < qe)
        {
            int i = q[qs++];
            int x = i % w, y = i / w;
            tryEnq(x - 1, y); tryEnq(x + 1, y); tryEnq(x, y - 1); tryEnq(x, y + 1);
        }
        for (int i = 0; i < n; i++)
        {
            if (!flooded[i]) continue;
            int o = (i / w) * stride + (i % w) * 4;
            px[o] = px[o + 1] = px[o + 2] = px[o + 3] = 0;
        }
        if (Soft <= 0) return;
        byte[] a0 = new byte[n];
        for (int i = 0; i < n; i++) a0[i] = px[(i / w) * stride + (i % w) * 4 + 3];
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                int i = y * w + x;
                if (a0[i] == 0) continue;
                bool near = false;
                if (x > 0 && flooded[i - 1]) near = true;
                else if (x + 1 < w && flooded[i + 1]) near = true;
                else if (y > 0 && flooded[i - w]) near = true;
                else if (y + 1 < h && flooded[i + w]) near = true;
                if (!near) continue;
                int o = y * stride + x * 4;
                int na = a0[i] * 2 / 5;
                if (na < 0) na = 0;
                px[o + 3] = (byte)na;
                // keep color; straight alpha
            }
        }
    }
}

static class UwpIcon
{
    public static Bitmap TryUnplated(string parsing)
    {
        if (string.IsNullOrEmpty(parsing)) return null;
        try
        {
            string aumid = parsing;
            const string prefix = "shell:AppsFolder\\";
            if (aumid.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) aumid = aumid.Substring(prefix.Length);
            int bang = aumid.IndexOf('!');
            if (bang <= 0) return null;
            string family = aumid.Substring(0, bang);
            List<string> roots = new List<string>();
            CollectPackageRoots(family, roots);
            if (roots.Count == 0) return null;
            string best = null; int bestScore = -1;
            foreach (string root in roots)
            {
                string[] files = null;
                try { files = Directory.GetFiles(root, "*unplated*.png", SearchOption.AllDirectories); }
                catch { continue; }
                foreach (string f in files)
                {
                    string n = Path.GetFileName(f).ToLowerInvariant();
                    int score = 0;
                    Match m = Regex.Match(n, @"targetsize-(\d+)");
                    if (m.Success) score += 1000 + int.Parse(m.Groups[1].Value);
                    m = Regex.Match(n, @"scale-(\d+)");
                    if (m.Success) score += int.Parse(m.Groups[1].Value);
                    if (n.IndexOf("altform-unplated") >= 0) score += 100000;
                    else if (n.IndexOf("unplated") >= 0) score += 50000;
                    if (n.IndexOf("lightunplated") >= 0) score += 200;
                    if (score > bestScore) { bestScore = score; best = f; }
                }
            }
            if (best == null) return null;
            return IconPx.DecodeFile(best);
        }
        catch { return null; }
    }

    static void CollectPackageRoots(string family, List<string> roots)
    {
        string[] keys = new string[] {
            @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages",
            @"SOFTWARE\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages"
        };
        Microsoft.Win32.RegistryKey[] hives = new Microsoft.Win32.RegistryKey[] { Microsoft.Win32.Registry.CurrentUser, Microsoft.Win32.Registry.LocalMachine };
        foreach (Microsoft.Win32.RegistryKey hive in hives)
        {
            foreach (string key in keys)
            {
                try
                {
                    using (Microsoft.Win32.RegistryKey k = hive.OpenSubKey(key))
                    {
                        if (k == null) continue;
                        foreach (string name in k.GetSubKeyNames())
                        {
                            if (!name.StartsWith(family, StringComparison.OrdinalIgnoreCase)) continue;
                            using (Microsoft.Win32.RegistryKey sub = k.OpenSubKey(name))
                            {
                                if (sub == null) continue;
                                string path = sub.GetValue("Path") as string;
                                if (!string.IsNullOrEmpty(path) && Directory.Exists(path) && !roots.Contains(path)) roots.Add(path);
                            }
                        }
                    }
                }
                catch { }
            }
        }
        try
        {
            string wa = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WindowsApps");
            if (Directory.Exists(wa))
            {
                foreach (string d in Directory.GetDirectories(wa, family + "_*"))
                    if (!roots.Contains(d)) roots.Add(d);
            }
        }
        catch { }
    }
}

static class SiteLogo
{
    static readonly JavaScriptSerializer Json = new JavaScriptSerializer();

    public static string FilePath(string dir, string host)
    {
        string safe = Regex.Replace((host ?? "").ToLowerInvariant(), "[^a-z0-9.-]", "_");
        return Path.Combine(dir, safe + ".v2.png");
    }

    public static string UrlOf(string path)
    {
        return "https://hbc.local/logos/" + Path.GetFileName(path);
    }

    public static bool TryCached(string path, out string url)
    {
        url = null;
        if (File.Exists(path) && new FileInfo(path).Length > 0)
        {
            if ((DateTime.UtcNow - File.GetLastWriteTimeUtc(path)).TotalDays < 30)
            { url = UrlOf(path); return true; }
        }
        return false;
    }

    public static Bitmap FetchBest(string host)
    {
        if (string.IsNullOrEmpty(host)) return null;
        host = host.Trim().TrimEnd('.').ToLowerInvariant();
        if (host.StartsWith("www.")) host = host.Substring(4);
        Uri home = null;
        string html = null;
        foreach (string cand in new string[] { "https://" + host + "/", "https://www." + host + "/" })
        {
            html = DownloadString(cand, 400000);
            if (!string.IsNullOrEmpty(html)) { try { home = new Uri(cand); } catch { } break; }
        }
        List<string> svg = new List<string>();
        List<string> icos = new List<string>();
        List<string> pngs = new List<string>();
        List<string> apples = new List<string>();
        List<string> manifests = new List<string>();
        if (home != null && html != null) ParseHead(html, home, svg, icos, pngs, apples, manifests);

        Bitmap bestSmall = null;
        try
        {
            // 1) SVG
            Bitmap b = FirstGood(svg, true, 64, ref bestSmall);
            if (b != null) { Dispose(ref bestSmall, b); return b; }

            // 2) web manifest purpose "any" (not maskable-only)
            List<string> manPng = ManifestAny(manifests, home);
            b = FirstGood(manPng, false, 64, ref bestSmall);
            if (b != null) { Dispose(ref bestSmall, b); return b; }

            // 3) favicon.ico (page links, then /favicon.ico)
            if (icos.Count == 0 && home != null)
            {
                icos.Add(new Uri(home, "/favicon.ico").AbsoluteUri);
                if (!host.StartsWith("www.")) icos.Add("https://www." + host + "/favicon.ico");
            }
            b = FirstGood(icos, false, 64, ref bestSmall);
            if (b != null) { Dispose(ref bestSmall, b); return b; }

            // 3b) other rel=icon PNGs from the page (not apple-touch)
            b = FirstGood(pngs, false, 64, ref bestSmall);
            if (b != null) { Dispose(ref bestSmall, b); return b; }

            // 4) s2/favicons
            string[] s2 = new string[] {
                "https://www.google.com/s2/favicons?domain=" + Uri.EscapeDataString(host) + "&sz=128",
                "https://www.google.com/s2/favicons?domain=" + Uri.EscapeDataString("www." + host) + "&sz=128",
                "https://www.google.com/s2/favicons?domain=" + Uri.EscapeDataString(host) + "&sz=64"
            };
            b = FirstGood(new List<string>(s2), false, 64, ref bestSmall);
            if (b != null) { Dispose(ref bestSmall, b); return b; }

            // 5) apple-touch-icon last
            b = FirstGood(apples, false, 64, ref bestSmall);
            if (b != null) { Dispose(ref bestSmall, b); return b; }

            return bestSmall;
        }
        catch { return bestSmall; }
    }

    static void Dispose(ref Bitmap extra, Bitmap keep)
    {
        if (extra != null && extra != keep) { try { extra.Dispose(); } catch { } }
        extra = null;
    }

    static Bitmap FirstGood(List<string> urls, bool svg, int min, ref Bitmap bestSmall)
    {
        if (urls == null) return null;
        HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string u in urls)
        {
            if (string.IsNullOrEmpty(u) || !seen.Add(u)) continue;
            byte[] data = Download(u, 2000000);
            if (data == null) continue;
            Bitmap b = null;
            try
            {
                if (svg || IconPx.IsSvg(data))
                {
                    Bitmap raw = null;
                    Thread t = new Thread(delegate()
                    {
                        try { raw = IconPx.RasterizeSvg(data, 128); } catch { }
                    });
                    t.SetApartmentState(ApartmentState.STA);
                    t.IsBackground = true;
                    t.Start();
                    t.Join(8000);
                    b = raw;
                }
                else b = IconPx.DecodeBytes(data);
            }
            catch { b = null; }
            if (b == null) continue;
            int edge = Math.Max(b.Width, b.Height);
            if (edge >= min) return b;
            if (bestSmall == null || edge > Math.Max(bestSmall.Width, bestSmall.Height))
            {
                if (bestSmall != null) bestSmall.Dispose();
                bestSmall = b;
            }
            else b.Dispose();
        }
        return null;
    }

    static List<string> ManifestAny(List<string> manifests, Uri home)
    {
        List<string> r = new List<string>();
        if (manifests == null) return r;
        HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string mu in manifests)
        {
            if (string.IsNullOrEmpty(mu) || !seen.Add(mu)) continue;
            string json = DownloadString(mu, 300000);
            if (string.IsNullOrEmpty(json)) continue;
            try
            {
                Dictionary<string, object> root = Json.DeserializeObject(json) as Dictionary<string, object>;
                if (root == null || !root.ContainsKey("icons")) continue;
                System.Collections.ArrayList icons = root["icons"] as System.Collections.ArrayList;
                if (icons == null) continue;
                List<KeyValuePair<int, string>> ranked = new List<KeyValuePair<int, string>>();
                foreach (object it in icons)
                {
                    Dictionary<string, object> ic = it as Dictionary<string, object>;
                    if (ic == null) continue;
                    string src = ic.ContainsKey("src") ? Convert.ToString(ic["src"]) : "";
                    if (string.IsNullOrEmpty(src)) continue;
                    string purpose = ic.ContainsKey("purpose") ? Convert.ToString(ic["purpose"]) : "any";
                    if (string.IsNullOrEmpty(purpose)) purpose = "any";
                    purpose = purpose.ToLowerInvariant();
                    // skip maskable-only (no "any")
                    string[] parts = purpose.Split(new char[] { ' ', '\t', ',' }, StringSplitOptions.RemoveEmptyEntries);
                    bool hasAny = false, hasMask = false;
                    foreach (string p in parts)
                    {
                        if (p == "any") hasAny = true;
                        if (p == "maskable") hasMask = true;
                    }
                    if (hasMask && !hasAny && parts.Length > 0 && Array.IndexOf(parts, "any") < 0)
                    {
                        // maskable only
                        if (!hasAny) continue;
                    }
                    if (hasMask && !hasAny) continue;
                    int sz = 0;
                    string sizes = ic.ContainsKey("sizes") ? Convert.ToString(ic["sizes"]) : "";
                    Match m = Regex.Match(sizes ?? "", @"(\d+)\s*x\s*(\d+)", RegexOptions.IgnoreCase);
                    if (m.Success) sz = Math.Max(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value));
                    string typ = ic.ContainsKey("type") ? Convert.ToString(ic["type"]) : "";
                    if (typ != null && typ.IndexOf("svg", StringComparison.OrdinalIgnoreCase) >= 0) sz += 10000;
                    try
                    {
                        Uri u = home != null ? new Uri(home, src) : new Uri(src, UriKind.Absolute);
                        ranked.Add(new KeyValuePair<int, string>(sz, u.AbsoluteUri));
                    }
                    catch { }
                }
                ranked.Sort(delegate(KeyValuePair<int, string> a, KeyValuePair<int, string> b) { return b.Key.CompareTo(a.Key); });
                foreach (KeyValuePair<int, string> kv in ranked) r.Add(kv.Value);
            }
            catch { }
        }
        return r;
    }

    static void ParseHead(string html, Uri home, List<string> svg, List<string> icos, List<string> pngs, List<string> apples, List<string> manifests)
    {
        if (string.IsNullOrEmpty(html)) return;
        foreach (Match m in Regex.Matches(html, @"<link\s+[^>]+>", RegexOptions.IgnoreCase))
        {
            string tag = m.Value;
            string rel = Attr(tag, "rel").ToLowerInvariant().Trim();
            string href = Attr(tag, "href");
            string typ = Attr(tag, "type").ToLowerInvariant();
            if (string.IsNullOrEmpty(rel) || string.IsNullOrEmpty(href)) continue;
            string url;
            try { url = new Uri(home, href).AbsoluteUri; }
            catch { continue; }
            if (rel == "manifest" || rel.IndexOf("manifest") >= 0) { manifests.Add(url); continue; }
            bool apple = rel.IndexOf("apple-touch-icon") >= 0;
            bool icon = rel == "icon" || rel.IndexOf("icon") >= 0;
            if (!icon && !apple) continue;
            bool isSvg = typ.IndexOf("svg") >= 0 || url.IndexOf(".svg", StringComparison.OrdinalIgnoreCase) >= 0;
            bool isIco = typ.IndexOf("icon") >= 0 && typ.IndexOf("svg") < 0 && (url.IndexOf(".ico", StringComparison.OrdinalIgnoreCase) >= 0 || typ == "image/x-icon" || typ == "image/vnd.microsoft.icon");
            if (!isIco && url.IndexOf(".ico", StringComparison.OrdinalIgnoreCase) >= 0) isIco = true;
            if (apple) apples.Add(url);
            else if (isSvg) svg.Add(url);
            else if (isIco) icos.Add(url);
            else pngs.Add(url);
        }
        // prefer larger sizes first for pngs/apples
        Comparison<string> bySize = delegate(string a, string b) { return GuessSize(b).CompareTo(GuessSize(a)); };
        pngs.Sort(bySize);
        apples.Sort(bySize);
    }

    static int GuessSize(string url)
    {
        Match m = Regex.Match(url ?? "", @"(\d{2,4})\s*[xX×]\s*(\d{2,4})");
        if (m.Success) return Math.Max(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value));
        m = Regex.Match(url ?? "", @"(?:icon|favicon|logo)[-_]?(\d{2,4})", RegexOptions.IgnoreCase);
        if (m.Success) return int.Parse(m.Groups[1].Value);
        return 0;
    }

    static string Attr(string tag, string name)
    {
        Match m = Regex.Match(tag, name + @"\s*=\s*[""']([^""']*)[""']", RegexOptions.IgnoreCase);
        if (m.Success) return System.Net.WebUtility.HtmlDecode(m.Groups[1].Value);
        m = Regex.Match(tag, name + @"\s*=\s*([^\s>]+)", RegexOptions.IgnoreCase);
        return m.Success ? System.Net.WebUtility.HtmlDecode(m.Groups[1].Value.Trim('"').Trim('\'')) : "";
    }

    static byte[] Download(string url, int max)
    {
        Uri u;
        if (string.IsNullOrEmpty(url) || !Uri.TryCreate(url, UriKind.Absolute, out u)) return null;
        if (u.Scheme != Uri.UriSchemeHttp && u.Scheme != Uri.UriSchemeHttps) return null;
        try
        {
            using (TWebClient wc = new TWebClient())
            {
                wc.TimeoutMs = 8000;
                wc.Headers["User-Agent"] = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/122.0.0.0 Safari/537.36";
                wc.Headers["Accept"] = "image/avif,image/webp,image/apng,image/svg+xml,image/*,*/*;q=0.8";
                byte[] data = wc.DownloadData(u);
                if (data == null || data.Length < 16 || data.Length > max) return null;
                return data;
            }
        }
        catch { return null; }
    }

    static string DownloadString(string url, int max)
    {
        byte[] d = Download(url, max);
        if (d == null) return null;
        try { return Encoding.UTF8.GetString(d); }
        catch { return null; }
    }
}

static class FileBin
{
    const uint FO_DELETE = 3;
    const ushort FOF_SILENT = 0x0004;
    const ushort FOF_NOCONFIRMATION = 0x0010;
    const ushort FOF_ALLOWUNDO = 0x0040;
    const ushort FOF_NOERRORUI = 0x0400;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        public uint wFunc;
        public IntPtr pFrom;
        public IntPtr pTo;
        public ushort fFlags;
        public int fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public IntPtr lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern int SHFileOperation(ref SHFILEOPSTRUCT lpFileOp);

    public static bool IsProtected(string p)
    {
        try
        {
            string n = Path.GetFullPath(p ?? "").TrimEnd('\\').ToLowerInvariant();
            List<string> roots = new List<string>();
            try { roots.Add(Path.GetFullPath(Environment.GetFolderPath(Environment.SpecialFolder.Windows)).TrimEnd('\\').ToLowerInvariant()); } catch { }
            try { roots.Add(Path.GetFullPath(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)).TrimEnd('\\').ToLowerInvariant()); } catch { }
            try { roots.Add(Path.GetFullPath(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)).TrimEnd('\\').ToLowerInvariant()); } catch { }
            if (roots.Count == 0)
            {
                roots.Add("c:\\windows");
                roots.Add("c:\\program files");
                roots.Add("c:\\program files (x86)");
            }
            foreach (string r in roots)
                if (n == r || n.StartsWith(r + "\\")) return true;
        }
        catch { }
        return false;
    }

    public static Dictionary<string, object> Recycle(string p)
    {
        Dictionary<string, object> r = new Dictionary<string, object>();
        r["ok"] = false;
        try
        {
            if (string.IsNullOrEmpty(p)) { r["err"] = "Yol yok"; return r; }
            if (Directory.Exists(p) && !File.Exists(p)) { r["err"] = "Klasör silinemez"; return r; }
            if (!File.Exists(p)) { r["err"] = "Dosya yok"; return r; }
            if (IsProtected(p)) { r["err"] = "Korumalı yol"; return r; }
            bool ok = false; string err = null;
            Thread t = new Thread(delegate()
            {
                try { ok = ShellRecycle(Path.GetFullPath(p)); }
                catch (Exception ex) { err = ex.Message; }
            });
            t.SetApartmentState(ApartmentState.STA);
            t.IsBackground = true;
            t.Start();
            t.Join(30000);
            r["ok"] = ok && !File.Exists(p);
            if (!(bool)r["ok"] && err != null) r["err"] = err;
            else if (!(bool)r["ok"]) r["err"] = "Silinemedi";
        }
        catch (Exception ex) { r["err"] = ex.Message; }
        return r;
    }

    public static Dictionary<string, object> Restore(string p)
    {
        Dictionary<string, object> r = new Dictionary<string, object>();
        r["ok"] = false;
        try
        {
            if (string.IsNullOrEmpty(p)) { r["err"] = "Yol yok"; return r; }
            string want = Path.GetFullPath(p);
            if (File.Exists(want)) { r["ok"] = true; return r; }
            bool ok = false; string err = null;
            Thread t = new Thread(delegate()
            {
                try { ok = ShellUndelete(want); }
                catch (Exception ex) { err = ex.Message; }
            });
            t.SetApartmentState(ApartmentState.STA);
            t.IsBackground = true;
            t.Start();
            t.Join(30000);
            r["ok"] = ok && File.Exists(want);
            if (!(bool)r["ok"] && err != null) r["err"] = err;
            else if (!(bool)r["ok"]) r["err"] = "Geri alınamadı";
        }
        catch (Exception ex) { r["err"] = ex.Message; }
        return r;
    }

    static bool ShellRecycle(string p)
    {
        IntPtr from = Marshal.StringToHGlobalUni(p + "\0");
        try
        {
            SHFILEOPSTRUCT op = new SHFILEOPSTRUCT();
            op.hwnd = IntPtr.Zero;
            op.wFunc = FO_DELETE;
            op.pFrom = from;
            op.pTo = IntPtr.Zero;
            op.fFlags = (ushort)(FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT | FOF_NOERRORUI);
            int rc = SHFileOperation(ref op);
            return rc == 0 && op.fAnyOperationsAborted == 0;
        }
        finally { Marshal.FreeHGlobal(from); }
    }

    static bool ShellUndelete(string original)
    {
        string want = Path.GetFullPath(original).TrimEnd('\\');
        string wantDir = Path.GetDirectoryName(want) ?? "";
        string wantName = Path.GetFileName(want);
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application"));
        dynamic rec = shell.NameSpace(10);
        if (rec == null) return false;
        int locCol = 1;
        for (int c = 0; c < 16; c++)
        {
            string hdr = "";
            try { hdr = Convert.ToString(rec.GetDetailsOf(null, c)) ?? ""; } catch { continue; }
            string h = hdr.ToLowerInvariant();
            if (h.IndexOf("original") >= 0 || hdr.IndexOf("Özgün") >= 0 || hdr.IndexOf("ozgun") >= 0 || hdr.IndexOf("Orijinal") >= 0 || hdr.IndexOf("orijinal") >= 0)
            { locCol = c; break; }
        }
        object match = null;
        foreach (dynamic item in rec.Items())
        {
            string name = "", loc = "";
            try { name = Convert.ToString(rec.GetDetailsOf(item, 0)) ?? ""; } catch { }
            try { loc = Convert.ToString(rec.GetDetailsOf(item, locCol)) ?? ""; } catch { }
            name = name.Trim();
            loc = loc.Trim().TrimEnd('\\');
            bool ok = false;
            try
            {
                if (name.Equals(wantName, StringComparison.OrdinalIgnoreCase) && loc.Equals(wantDir, StringComparison.OrdinalIgnoreCase)) ok = true;
                else if (Path.Combine(loc, name).Equals(want, StringComparison.OrdinalIgnoreCase)) ok = true;
            }
            catch { }
            if (ok) { match = item; break; }
        }
        if (match == null) return false;
        ((dynamic)match).InvokeVerb("undelete");
        for (int i = 0; i < 25; i++)
        {
            if (File.Exists(want)) return true;
            Thread.Sleep(80);
        }
        return File.Exists(want);
    }
}
