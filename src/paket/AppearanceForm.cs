// AppearanceForm.cs - "Görünüm ayarları…" window of the Widget Paketi tray app.
// Edits %LOCALAPPDATA%\WidgetLayout\theme.json, which every widget polls (ThemeSync.cs) and applies live as CSS variables:
//   { "all": { look }, "w": { "<WidgetId>": { look overrides } }, "loc": { "name", "lat", "lon" } | { "auto": true } }
//   look: bg "#rrggbb", acc "#rrggbb", op 30..95 (compact transparency %), oo 85..100 (open panel opacity %), autoDark bool
// A missing key = the original design, so "Varsayılana dön" just removes keys. Changes are previewed live on the desktop;
// closing without "Kaydet" writes the previous file back.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Web.Script.Serialization;
using System.Windows.Forms;

class AppearanceForm : Form
{
    static AppearanceForm open;
    public static void ShowSingle()
    {
        if (open != null && !open.IsDisposed) { open.WindowState = FormWindowState.Normal; open.Activate(); return; }
        open = new AppearanceForm(); open.Show();
    }

    static string FilePath { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WidgetLayout", "theme.json"); } }
    static readonly Color CBg = ColorTranslator.FromHtml("#081627"), CBd = ColorTranslator.FromHtml("#1E3A55"), CIn = ColorTranslator.FromHtml("#0c1d33"),
        CT1 = ColorTranslator.FromHtml("#E9EEF7"), CT2 = ColorTranslator.FromHtml("#B8C6D8"), CAcc = ColorTranslator.FromHtml("#3EE0C8");
    static readonly string[] BgSw = { "#081627", "#0F2A2E", "#121418", "#1A120D", "#1B1530" };
    static readonly string[] AccSw = { "#3EE0C8", "#5FC8FF", "#8FA8FF", "#FFB35C", "#FF7E73" };
    const int DefOp = 48, DefOo = 100;   // today's look: compact glass alpha .48, open panels opaque

    readonly JavaScriptSerializer js = new JavaScriptSerializer();
    Dictionary<string, object> root;
    readonly string original; readonly bool hadFile; bool saved, loading;
    ComboBox target; FlowLayoutPanel bgRow, accRow; TrackBar op, oo; Label opV, ooV; CheckBox dark; TextBox locName; Label locMsg; bool locDirty;

    AppearanceForm()
    {
        hadFile = File.Exists(FilePath);
        try { original = hadFile ? File.ReadAllText(FilePath) : null; } catch { original = null; }
        try { root = original != null ? js.Deserialize<Dictionary<string, object>>(original) : null; } catch { root = null; }
        if (root == null) root = new Dictionary<string, object>();

        Text = "Görünüm ayarları"; Font = new Font("Segoe UI", 9f);
        FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = false; MinimizeBox = false; ShowInTaskbar = true;
        StartPosition = FormStartPosition.CenterScreen; BackColor = CBg; ForeColor = CT1;
        try { Icon = new Icon(typeof(AppearanceForm).Assembly.GetManifestResourceStream("paket.ico")); } catch { }
        ClientSize = new Size(440, 520);
        int x = 18, w = 404, y = 14;

        y = Caption("Uygulanacak widget", null, y);
        target = new ComboBox(); target.DropDownStyle = ComboBoxStyle.DropDownList; target.FlatStyle = FlatStyle.Flat; target.BackColor = CIn; target.ForeColor = CT1;
        target.SetBounds(x, y, w, 26); target.Items.Add("Tüm widget'lar"); foreach (string n in PaketState.Names) target.Items.Add(n);
        target.SelectedIndex = 0; target.SelectedIndexChanged += delegate { LoadUi(); }; Controls.Add(target); y += 36;

        y = Caption("Arka plan rengi", null, y); bgRow = Swatches(BgSw, "bg", y); y += 42;
        y = Caption("Vurgu rengi", null, y); accRow = Swatches(AccSw, "acc", y); y += 42;

        opV = new Label(); y = Caption("Küçük hal saydamlığı", opV, y);
        op = Slider(30, 95, y, delegate { Set("op", op.Value); }); y += 38;
        ooV = new Label(); y = Caption("Açık panel opaklığı", ooV, y);
        oo = Slider(85, 100, y, delegate { Set("oo", oo.Value); }); y += 40;

        dark = new CheckBox(); dark.Text = "Parlak arka planda otomatik koyulaştır"; dark.AutoSize = true; dark.ForeColor = CT1; dark.Location = new Point(x, y);
        dark.CheckedChanged += delegate { Set("autoDark", dark.Checked); }; Controls.Add(dark); y += 34;

        // weather location (shared by Hava Durumu and Hızlı Başlatıcı; not per widget)
        y = Caption("Hava durumu konumu", null, y);
        locName = new TextBox(); locName.SetBounds(x, y, w, 24); locName.BackColor = CIn; locName.ForeColor = CT1; locName.BorderStyle = BorderStyle.FixedSingle;
        Controls.Add(locName); y += 30;
        locMsg = new Label(); locMsg.AutoSize = false; locMsg.SetBounds(x, y, w, 18); locMsg.ForeColor = CT2; locMsg.Text = "Şehir adı yazın (ör. Ankara); Kaydet'e basınca konumu bulunur."; Controls.Add(locMsg);

        Panel ft = new Panel(); ft.SetBounds(0, 468, 440, 52); ft.BackColor = CBg; ft.Paint += delegate (object s, PaintEventArgs e) { using (Pen p = new Pen(CBd)) e.Graphics.DrawLine(p, 0, 0, ft.Width, 0); }; Controls.Add(ft);
        Button reset = Btn("Varsayılana dön", false); reset.SetBounds(18, 10, 130, 32); reset.Click += delegate { Reset(); }; ft.Controls.Add(reset);
        Button save = Btn("Kaydet", true); save.SetBounds(440 - 18 - 96, 10, 96, 32); save.Click += delegate { Save(); }; ft.Controls.Add(save);
        AcceptButton = save;

        Dictionary<string, object> loc = Sub(root, "loc", false);
        locName.Text = loc != null && loc.ContainsKey("name") ? Convert.ToString(loc["name"]) : "";
        LoadUi();
        FormClosed += delegate
        {
            if (saved) return;
            // revert the look settings only; "loc" (and any other key) is whatever the file holds now, never the stale copy from when the window opened
            try { Dictionary<string, object> o = null; try { o = original != null ? js.Deserialize<Dictionary<string, object>>(original) : null; } catch { } WriteMerged(o != null && o.ContainsKey("all") ? o["all"] : null, o != null && o.ContainsKey("w") ? o["w"] : null, false); } catch { }
        };
    }

    // ---------------- ui helpers ----------------
    int Caption(string text, Label right, int y)
    {
        Label l = new Label(); l.Text = text; l.AutoSize = true; l.ForeColor = CT2; l.Location = new Point(18, y); Controls.Add(l);
        if (right != null) { right.AutoSize = false; right.TextAlign = ContentAlignment.TopRight; right.ForeColor = CT2; right.SetBounds(300, y, 122, 18); Controls.Add(right); }
        return y + 22;
    }
    TrackBar Slider(int min, int max, int y, Action changed)
    {
        TrackBar t = new TrackBar(); t.Minimum = min; t.Maximum = max; t.TickStyle = TickStyle.None; t.AutoSize = false; t.SetBounds(12, y, 416, 28); t.BackColor = CBg;
        t.ValueChanged += delegate { if (!loading) changed(); }; Controls.Add(t); return t;
    }
    Button Btn(string text, bool primary)
    {
        Button b = new Button(); b.Text = text; b.FlatStyle = FlatStyle.Flat; b.FlatAppearance.BorderColor = primary ? CAcc : CBd; b.FlatAppearance.BorderSize = 1;
        b.BackColor = primary ? CAcc : CBg; b.ForeColor = primary ? ColorTranslator.FromHtml("#032228") : CT1; b.Font = new Font(Font, FontStyle.Bold); return b;
    }
    FlowLayoutPanel Swatches(string[] cols, string key, int y)
    {
        FlowLayoutPanel f = new FlowLayoutPanel(); f.SetBounds(16, y, 410, 38); f.BackColor = CBg; f.Tag = key;
        foreach (string c in cols) f.Controls.Add(Swatch(c, key));
        Panel plus = Swatch(null, key); f.Controls.Add(plus); Controls.Add(f); return f;
    }
    Panel Swatch(string hex, string key)
    {
        Panel p = new Panel(); p.Size = new Size(34, 34); p.Margin = new Padding(2, 2, 8, 2); p.Cursor = Cursors.Hand; p.Tag = hex;
        p.BackColor = hex != null ? ColorTranslator.FromHtml(hex) : CIn;
        p.Paint += delegate (object s, PaintEventArgs e)
        {
            Graphics g = e.Graphics; string cur = Effective(key) as string; string me = p.Tag as string;
            bool on = me != null ? string.Equals(cur, me, StringComparison.OrdinalIgnoreCase) : (cur != null && !IsPreset(key, cur));
            if (me == null)
            {
                if (on) using (SolidBrush b = new SolidBrush(ColorTranslator.FromHtml(cur))) g.FillRectangle(b, 3, 3, 28, 28);
                TextRenderer.DrawText(g, "+", new Font("Segoe UI", 13f), new Rectangle(0, 0, 34, 34), CT2, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            }
            using (Pen pen = new Pen(on ? CAcc : Color.FromArgb(60, 255, 255, 255), on ? 2 : 1)) g.DrawRectangle(pen, on ? 1 : 0, on ? 1 : 0, on ? 31 : 33, on ? 31 : 33);
        };
        p.Click += delegate
        {
            string v = p.Tag as string;
            if (v == null)
            {
                using (ColorDialog cd = new ColorDialog()) { cd.FullOpen = true; string cur = Effective(key) as string; if (cur != null) cd.Color = ColorTranslator.FromHtml(cur); if (cd.ShowDialog(this) != DialogResult.OK) return; v = "#" + cd.Color.R.ToString("X2") + cd.Color.G.ToString("X2") + cd.Color.B.ToString("X2"); }
            }
            Set(key, v);
        };
        return p;
    }
    static bool IsPreset(string key, string v) { foreach (string c in key == "bg" ? BgSw : AccSw) if (string.Equals(c, v, StringComparison.OrdinalIgnoreCase)) return true; return false; }

    // ---------------- settings model ----------------
    string TargetId { get { return target.SelectedIndex <= 0 ? null : PaketState.Ids[target.SelectedIndex - 1]; } }
    static Dictionary<string, object> Sub(Dictionary<string, object> d, string k, bool create)
    {
        object o; if (d.TryGetValue(k, out o) && o is Dictionary<string, object>) return (Dictionary<string, object>)o;
        if (!create) return null; Dictionary<string, object> n = new Dictionary<string, object>(); d[k] = n; return n;
    }
    Dictionary<string, object> Section(bool create)
    {
        if (TargetId == null) return Sub(root, "all", create);
        Dictionary<string, object> w = Sub(root, "w", create); return w == null ? null : Sub(w, TargetId, create);
    }
    object Effective(string key)
    {
        object v = null; Dictionary<string, object> a = Sub(root, "all", false); if (a != null && a.ContainsKey(key)) v = a[key];
        if (TargetId != null) { Dictionary<string, object> s = Section(false); if (s != null && s.ContainsKey(key)) v = s[key]; }
        return v;
    }
    void Set(string key, object v)
    {
        if (loading) return;
        Section(true)[key] = v; Write(); LoadUi();
    }
    void Reset()
    {
        if (TargetId == null) { root.Remove("all"); root.Remove("w"); }
        else { Dictionary<string, object> w = Sub(root, "w", false); if (w != null) w.Remove(TargetId); }
        Write(); LoadUi();
    }
    void LoadUi()
    {
        loading = true;
        try
        {
            int o = ToInt(Effective("op"), DefOp), q = ToInt(Effective("oo"), DefOo);
            op.Value = Math.Max(30, Math.Min(95, o)); oo.Value = Math.Max(85, Math.Min(100, q));
            opV.Text = "%" + op.Value + (Effective("op") == null ? " (varsayılan)" : ""); ooV.Text = "%" + oo.Value + (Effective("oo") == null ? " (varsayılan)" : "");
            object d = Effective("autoDark"); dark.Checked = d is bool && (bool)d;
            bgRow.Invalidate(true); accRow.Invalidate(true); foreach (Control c in bgRow.Controls) c.Invalidate(); foreach (Control c in accRow.Controls) c.Invalidate();
        }
        finally { loading = false; }
    }
    static int ToInt(object v, int def) { try { return v == null ? def : Convert.ToInt32(v, CultureInfo.InvariantCulture); } catch { return def; } }
    // Writes the look settings (all / w) into the file as it is NOW, keeping "loc" and any unknown key the file holds
    // (the deploy / the widgets can write loc while this window is open). "loc" is only replaced after a successful city lookup.
    void Write()
    {
        object a, w; root.TryGetValue("all", out a); root.TryGetValue("w", out w);
        WriteMerged(a, w, locDirty);
    }
    void WriteMerged(object all, object w, bool takeLoc)
    {
        try
        {
            Dictionary<string, object> d = null;
            try { if (File.Exists(FilePath)) d = js.Deserialize<Dictionary<string, object>>(File.ReadAllText(FilePath)); } catch { d = null; }
            if (d == null) d = new Dictionary<string, object>();
            if (all != null) d["all"] = all; else d.Remove("all");
            if (w != null) d["w"] = w; else d.Remove("w");
            if (takeLoc) { object l; if (root.TryGetValue("loc", out l) && l != null) d["loc"] = l; }
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)); string tmp = FilePath + ".tmp"; File.WriteAllText(tmp, js.Serialize(d));
            if (File.Exists(FilePath)) File.Replace(tmp, FilePath, null); else File.Move(tmp, FilePath);
        }
        catch { }
    }
    void Save()
    {
        // a city typed here replaces the saved location; an empty field or a failed lookup keeps the saved one (never falls back to IP detection)
        string name = (locName.Text ?? "").Trim();
        Dictionary<string, object> cur = Sub(root, "loc", false);
        string curName = cur != null && cur.ContainsKey("name") ? Convert.ToString(cur["name"]) : "";
        bool same = cur != null && cur.ContainsKey("lat") && string.Equals(curName, name, StringComparison.OrdinalIgnoreCase);
        if (name.Length > 0 && !same)
        {
            locMsg.Text = "Aranıyor…"; locMsg.Refresh();
            Dictionary<string, object> g = Geocode(name);
            if (g == null) { locMsg.Text = "\"" + name + "\" bulunamadı (internet bağlantısını ve yazımı kontrol edin). Kayıtlı konum korunuyor."; return; }
            root["loc"] = g; locDirty = true;
        }
        Write(); saved = true; Close();
    }
    // Open-Meteo geocoding (no key). Returns { name, lat, lon } or null.
    Dictionary<string, object> Geocode(string name)
    {
        try
        {
            using (TWebClient wc = new TWebClient())
            {
                wc.Encoding = System.Text.Encoding.UTF8;
                string s = wc.DownloadString("https://geocoding-api.open-meteo.com/v1/search?count=1&language=tr&format=json&name=" + Uri.EscapeDataString(name));
                Dictionary<string, object> d = js.Deserialize<Dictionary<string, object>>(s);
                object[] res = d != null && d.ContainsKey("results") ? d["results"] as object[] : null;
                if (res == null) { System.Collections.ArrayList al = d != null && d.ContainsKey("results") ? d["results"] as System.Collections.ArrayList : null; if (al != null) res = al.ToArray(); }
                if (res == null || res.Length == 0) return null;
                Dictionary<string, object> r = res[0] as Dictionary<string, object>; if (r == null) return null;
                Dictionary<string, object> o = new Dictionary<string, object>();
                o["name"] = r.ContainsKey("name") ? Convert.ToString(r["name"]) : name;
                o["lat"] = Math.Round(Convert.ToDouble(r["latitude"], CultureInfo.InvariantCulture), 3);
                o["lon"] = Math.Round(Convert.ToDouble(r["longitude"], CultureInfo.InvariantCulture), 3);
                return o;
            }
        }
        catch { return null; }
    }
}
