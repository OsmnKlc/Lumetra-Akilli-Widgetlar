// ThemeSync.cs - shared appearance settings for the Widget Paketi widgets, edited by the tray app's
// "Görünüm ayarları…" window. One file for all widgets:
//   %LOCALAPPDATA%\WidgetLayout\theme.json
//   { "all": {..}, "w": { "<WidgetExeName>": {..overrides..} }, "loc": { "name", "lat", "lon", "auto" } }
//   look keys: bg "#rrggbb", acc "#rrggbb", op 30..95 (compact %), oo 85..100 (expanded %), autoDark bool.
//   A missing key keeps the original look, so no file = every widget looks exactly as designed.
// Every widget polls the file and pushes the values into its page as CSS custom properties (--wt-*) + html[data-wt-*] flags.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;
using Microsoft.Web.WebView2.Core;

static class ThemeSync
{
    public static string Dir { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WidgetLayout"); } }
    public static string FilePath { get { return Path.Combine(Dir, "theme.json"); } }

    // Raw, validated JSON of the settings ("{}" when missing or broken).
    public static string Load()
    {
        try
        {
            if (!File.Exists(FilePath)) return "{}";
            JavaScriptSerializer js = new JavaScriptSerializer();
            Dictionary<string, object> d = js.Deserialize<Dictionary<string, object>>(File.ReadAllText(FilePath));
            return d == null ? "{}" : js.Serialize(d);
        }
        catch { return "{}"; }
    }

    // Saves { name, lat, lon } as the "loc" entry of theme.json, keeping every other key (all / w / unknown). Returns false when invalid.
    public static bool SaveLoc(string locJson)
    {
        try
        {
            JavaScriptSerializer js = new JavaScriptSerializer();
            Dictionary<string, object> n = js.Deserialize<Dictionary<string, object>>(locJson);
            if (n == null || !n.ContainsKey("lat") || !n.ContainsKey("lon")) return false;
            double la = Convert.ToDouble(n["lat"], CultureInfo.InvariantCulture), lo = Convert.ToDouble(n["lon"], CultureInfo.InvariantCulture);
            if (double.IsNaN(la) || double.IsNaN(lo) || Math.Abs(la) > 90 || Math.Abs(lo) > 180) return false;
            Dictionary<string, object> loc = new Dictionary<string, object>();
            string nm = n.ContainsKey("name") ? Convert.ToString(n["name"]) : "";
            loc["name"] = (nm ?? "").Trim(); loc["lat"] = Math.Round(la, 5); loc["lon"] = Math.Round(lo, 5);
            if (n.ContainsKey("src")) loc["src"] = Convert.ToString(n["src"]);   // "win" = Windows Konum Hizmeti
            Dictionary<string, object> d = null;
            try { if (File.Exists(FilePath)) d = js.Deserialize<Dictionary<string, object>>(File.ReadAllText(FilePath)); } catch { d = null; }
            if (d == null) d = new Dictionary<string, object>();
            d["loc"] = loc;
            Directory.CreateDirectory(Dir);
            string tmp = FilePath + ".tmp"; File.WriteAllText(tmp, js.Serialize(d));
            if (File.Exists(FilePath)) File.Replace(tmp, FilePath, null); else File.Move(tmp, FilePath);
            return true;
        }
        catch { return false; }
    }

    // ---- small city-search window ("Konum ara"): used by the Windy top label. Open-Meteo geocoding (same source as the Görünüm city field).
    // Type (suggestions appear after a short pause) or press Enter, pick a row (double-click / Enter): the location is saved to theme.json and onPicked gets { name, lat, lon } as JSON.
    static Form pickForm;
    public static void PickLocation(Form owner, Action<string> onPicked)
    {
        try
        {
            if (pickForm != null && !pickForm.IsDisposed) { pickForm.Activate(); return; }
            Color cBg = ColorTranslator.FromHtml("#081627"), cIn = ColorTranslator.FromHtml("#0c1d33"), cT = ColorTranslator.FromHtml("#E9EEF7"), cT2 = ColorTranslator.FromHtml("#B8C6D8");
            Form f = new Form(); pickForm = f;
            f.Text = "Konum ara"; f.FormBorderStyle = FormBorderStyle.FixedToolWindow; f.ShowInTaskbar = false; f.TopMost = true; f.BackColor = cBg; f.ForeColor = cT; f.Font = new Font("Segoe UI", 9f);
            f.ClientSize = new Size(330, 232); f.StartPosition = FormStartPosition.Manual;
            try { Rectangle b = owner.Bounds; Rectangle wa = Screen.FromRectangle(b).WorkingArea; int x = b.Left + (b.Width - f.Width) / 2, y = b.Top + 60; f.Location = new Point(Math.Max(wa.Left, Math.Min(x, wa.Right - f.Width)), Math.Max(wa.Top, Math.Min(y, wa.Bottom - f.Height))); } catch { f.StartPosition = FormStartPosition.CenterScreen; }
            TextBox tb = new TextBox(); tb.SetBounds(12, 12, 306, 24); tb.BackColor = cIn; tb.ForeColor = cT; tb.BorderStyle = BorderStyle.FixedSingle; f.Controls.Add(tb);
            ListBox lb = new ListBox(); lb.SetBounds(12, 44, 306, 150); lb.BackColor = cIn; lb.ForeColor = cT; lb.BorderStyle = BorderStyle.None; lb.IntegralHeight = false; f.Controls.Add(lb);
            Label msg = new Label(); msg.SetBounds(12, 202, 306, 20); msg.ForeColor = cT2; msg.Text = "Şehir adı yazın; sonuca çift tıklayın ya da Enter'a basın."; f.Controls.Add(msg);
            List<Dictionary<string, object>> items = new List<Dictionary<string, object>>();
            string lastQ = ""; Timer deb = new Timer(); deb.Interval = 450;
            Action search = delegate
            {
                string q = tb.Text.Trim(); if (q.Length < 2 || q == lastQ) return; lastQ = q; msg.Text = "Aranıyor…";
                System.Threading.ThreadPool.QueueUserWorkItem(delegate
                {
                    List<Dictionary<string, object>> res = GeocodeList(q);
                    try { f.BeginInvoke((Action)delegate { if (f.IsDisposed || tb.Text.Trim() != q) return; items = res ?? new List<Dictionary<string, object>>(); lb.Items.Clear(); foreach (Dictionary<string, object> it in items) lb.Items.Add(Convert.ToString(it["label"])); if (items.Count > 0) lb.SelectedIndex = 0; msg.Text = res == null ? "Arama yapılamadı (internet bağlantısını kontrol edin)." : (items.Count == 0 ? "Sonuç bulunamadı." : "Seçmek için çift tıklayın ya da Enter'a basın."); }); } catch { }
                });
            };
            Action pick = delegate
            {
                int i = lb.SelectedIndex; if (i < 0 || i >= items.Count) { search(); return; }
                Dictionary<string, object> it = items[i];
                string json = "{\"name\":" + new JavaScriptSerializer().Serialize(Convert.ToString(it["name"])) + ",\"lat\":" + Convert.ToDouble(it["lat"]).ToString("0.###", CultureInfo.InvariantCulture) + ",\"lon\":" + Convert.ToDouble(it["lon"]).ToString("0.###", CultureInfo.InvariantCulture) + "}";
                if (SaveLoc(json)) { try { if (onPicked != null) onPicked(json); } catch { } f.Close(); } else msg.Text = "Konum kaydedilemedi.";
            };
            deb.Tick += delegate { deb.Stop(); search(); };
            tb.TextChanged += delegate { deb.Stop(); deb.Start(); };
            tb.KeyDown += delegate (object s, KeyEventArgs e) { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; deb.Stop(); if (lb.Items.Count > 0 && tb.Text.Trim() == lastQ) pick(); else search(); } else if (e.KeyCode == Keys.Down && lb.Items.Count > 0) { e.Handled = true; lb.Focus(); } else if (e.KeyCode == Keys.Escape) f.Close(); };
            lb.KeyDown += delegate (object s, KeyEventArgs e) { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; pick(); } else if (e.KeyCode == Keys.Escape) f.Close(); };
            lb.DoubleClick += delegate { pick(); };
            f.FormClosed += delegate { try { deb.Stop(); deb.Dispose(); } catch { } };
            f.Show(); f.Activate(); tb.Focus();
        }
        catch { }
    }
    static List<Dictionary<string, object>> GeocodeList(string q)
    {
        try
        {
            using (TWebClient wc = new TWebClient())
            {
                wc.Encoding = System.Text.Encoding.UTF8;
                string s = wc.DownloadString("https://geocoding-api.open-meteo.com/v1/search?count=6&language=tr&format=json&name=" + Uri.EscapeDataString(q));
                JavaScriptSerializer js = new JavaScriptSerializer();
                Dictionary<string, object> d = js.Deserialize<Dictionary<string, object>>(s);
                List<Dictionary<string, object>> o = new List<Dictionary<string, object>>();
                System.Collections.IEnumerable res = d != null && d.ContainsKey("results") ? d["results"] as System.Collections.IEnumerable : null;
                if (res == null) return o;
                foreach (object x in res)
                {
                    Dictionary<string, object> r = x as Dictionary<string, object>; if (r == null || !r.ContainsKey("latitude")) continue;
                    string nm = r.ContainsKey("name") ? Convert.ToString(r["name"]) : q, a1 = r.ContainsKey("admin1") ? Convert.ToString(r["admin1"]) : "", cn = r.ContainsKey("country") ? Convert.ToString(r["country"]) : "";
                    Dictionary<string, object> it = new Dictionary<string, object>();
                    it["name"] = nm; it["lat"] = Convert.ToDouble(r["latitude"], CultureInfo.InvariantCulture); it["lon"] = Convert.ToDouble(r["longitude"], CultureInfo.InvariantCulture);
                    it["label"] = nm + (a1.Length > 0 && a1 != nm ? ", " + a1 : "") + (cn.Length > 0 ? ", " + cn : "");
                    o.Add(it);
                }
                return o;
            }
        }
        catch { return null; }
    }

    // widget id = exe name (AgWidget, SistemWidget, ...), used for per-widget overrides
    static string Id { get { try { return Regex.Replace(Path.GetFileNameWithoutExtension(Application.ExecutablePath), "[^A-Za-z0-9]", ""); } catch { return ""; } } }

    // Call once after the CoreWebView2 is created (UI thread). onPanel: reserved (pass null).
    public static void Attach(Form f, CoreWebView2 c, Action onPanel)
    {
        if (f == null || c == null) return;
        string lastJs = null; Rectangle lastB = Rectangle.Empty; double lum = 0; int tick = 0;
        Action push = delegate
        {
            try
            {
                string js = "(function(t,l,id){" + ApplyJs + "})(" + Load() + "," + lum.ToString("0.000", CultureInfo.InvariantCulture) + ",'" + Id + "');";
                if (js == lastJs) return;
                lastJs = js; c.ExecuteScriptAsync(js);
            }
            catch { }
        };
        c.NavigationCompleted += delegate { lastJs = null; push(); };
        Timer t = new Timer(); t.Interval = 700;
        t.Tick += delegate
        {
            try
            {
                if (f.IsDisposed) { t.Stop(); t.Dispose(); return; }
                tick++;
                if (AutoDarkOn()) { if (f.Bounds != lastB || tick % 20 == 0) { lastB = f.Bounds; lum = WallLum(f.Bounds); } }
                else lum = 0;
                push();
            }
            catch { }
        };
        t.Start();
        f.FormClosed += delegate { try { t.Stop(); t.Dispose(); } catch { } };
    }

    // wallpaper sampling only while some section has auto-darken on
    static bool AutoDarkOn()
    {
        try { return File.Exists(FilePath) && Regex.IsMatch(File.ReadAllText(FilePath), "\"autoDark\"\\s*:\\s*true"); }
        catch { return false; }
    }

    // ---- wallpaper brightness under a screen rectangle (0..1). Assumes the "Fill" wallpaper style. ----
    static Bitmap thumb; static string thumbKey;
    static double WallLum(Rectangle r)
    {
        try
        {
            string p = null;
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop")) { if (k != null) p = k.GetValue("WallPaper") as string; }
            if (string.IsNullOrEmpty(p) || !File.Exists(p))
            {
                string tw = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Microsoft\Windows\Themes\TranscodedWallpaper");
                p = File.Exists(tw) ? tw : null;
            }
            if (p == null)
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(@"Control Panel\Colors"))
                {
                    string[] v = ((k == null ? null : k.GetValue("Background") as string) ?? "0 0 0").Split(' ');
                    return Lum(int.Parse(v[0]), int.Parse(v[1]), int.Parse(v[2]));
                }
            }
            string key = p + "|" + File.GetLastWriteTimeUtc(p).Ticks;
            if (key != thumbKey)
            {
                Bitmap nb;
                using (FileStream fs = new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (Image img = Image.FromStream(fs))
                {
                    int tw = 128, th = Math.Max(1, (int)Math.Round(128.0 * img.Height / Math.Max(1, img.Width)));
                    nb = new Bitmap(img, tw, th);
                }
                if (thumb != null) thumb.Dispose();
                thumb = nb; thumbKey = key;
            }
            Rectangle s = Screen.FromRectangle(r).Bounds;
            double ia = (double)thumb.Width / thumb.Height, sa = (double)s.Width / Math.Max(1, s.Height);
            double fw = Math.Min(1.0, sa / ia), fh = Math.Min(1.0, ia / sa);
            double u0 = (1 - fw) / 2 + fw * (r.Left - s.Left) / s.Width, u1 = (1 - fw) / 2 + fw * (r.Right - s.Left) / s.Width;
            double v0 = (1 - fh) / 2 + fh * (r.Top - s.Top) / s.Height, v1 = (1 - fh) / 2 + fh * (r.Bottom - s.Top) / s.Height;
            int x0 = Clamp((int)(u0 * thumb.Width), 0, thumb.Width - 1), x1 = Clamp((int)Math.Ceiling(u1 * thumb.Width), x0 + 1, thumb.Width);
            int y0 = Clamp((int)(v0 * thumb.Height), 0, thumb.Height - 1), y1 = Clamp((int)Math.Ceiling(v1 * thumb.Height), y0 + 1, thumb.Height);
            double sum = 0; int n = 0;
            for (int y = y0; y < y1; y++) for (int x = x0; x < x1; x++) { Color px = thumb.GetPixel(x, y); sum += Lum(px.R, px.G, px.B); n++; }
            return n == 0 ? 0 : sum / n;
        }
        catch { return 0; }
    }
    static int Clamp(int v, int a, int b) { return v < a ? a : (v > b ? b : v); }
    static double Lum(int r, int g, int b) { return (0.2126 * r + 0.7152 * g + 0.0722 * b) / 255.0; }

    // Runs in the page with t = whole settings object, l = wallpaper brightness under the widget (0..1), id = widget id.
    const string ApplyJs =

        "var d=document.documentElement;if(!d)return;t=t||{};" +
        "var a=t.all||{},o=(t.w||{})[id]||{},s={};for(var k in a)s[k]=a[k];for(var k2 in o)s[k2]=o[k2];" +
        "function hx(v){return (typeof v==='string'&&/^#[0-9a-f]{6}$/i.test(v))?[parseInt(v.substr(1,2),16),parseInt(v.substr(3,2),16),parseInt(v.substr(5,2),16)]:null;}" +
        "function num(v,lo,hi){return typeof v==='number'?Math.max(lo,Math.min(hi,v)):null;}" +
        "function mix(c,p){return [0,1,2].map(function(i){return Math.round(c[i]+(255-c[i])*p);});}" +
        "function flag(n,on){if(on)d.setAttribute(n,'');else d.removeAttribute(n);}" +
        "var bg=hx(s.bg),ac=hx(s.acc),op=num(s.op,30,95),oo=num(s.oo,85,100),dark=s.autoDark===true&&l>0.55,any=false;" +
        "window.__wpTheme=s;window.__wpLoc=t.loc||null;" +
        "if(bg||op!==null||dark){var g=bg||[6,20,40],al=(op===null?48:op)/100;if(dark&&al<0.74)al=0.74;d.style.setProperty('--wt-glass','rgba('+g.join(',')+','+al+')');flag('data-wt-glass',1);any=true;}else{d.style.removeProperty('--wt-glass');flag('data-wt-glass',0);}" +
        "if(bg||oo!==null){var b=bg||[8,22,39],q=(oo===null?100:oo)/100;d.style.setProperty('--wt-solid','rgba('+b.join(',')+','+q+')');d.style.setProperty('--wt-solid2','rgba('+(bg?mix(b,.05):[15,34,54]).join(',')+','+q+')');d.style.setProperty('--wt-bd',bg?'rgb('+mix(b,.14).join(',')+')':'#1E3A55');flag('data-wt-solid',1);any=true;}else{['--wt-solid','--wt-solid2','--wt-bd'].forEach(function(n){d.style.removeProperty(n);});flag('data-wt-solid',0);}" +
        "if(ac){var lu=(0.2126*ac[0]+0.7152*ac[1]+0.0722*ac[2])/255;d.style.setProperty('--wt-acc','rgb('+ac.join(',')+')');d.style.setProperty('--wt-accR',ac.join(','));d.style.setProperty('--wt-on',lu>0.6?'#032228':'#F2F6FB');flag('data-wt-acc',1);any=true;}else{['--wt-acc','--wt-accR','--wt-on'].forEach(function(n){d.style.removeProperty(n);});flag('data-wt-acc',0);}" +
        "if(any&&!document.getElementById('wt-css')){var e=document.createElement('link');e.id='wt-css';e.rel='stylesheet';e.href='theme.css?v=1';(document.head||d).appendChild(e);}" +
        "try{window.dispatchEvent(new CustomEvent('wptheme',{detail:{s:s,loc:t.loc||null}}));}catch(x){}";
}
