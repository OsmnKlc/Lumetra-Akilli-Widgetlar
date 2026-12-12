// EkranCeviri: global hotkey -> drag a region -> Windows OCR -> free online translation -> result card. C# 5 compatible (csc of .NET Framework 4.x).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Speech.Synthesis;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Web.WebView2.Core;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Timer = System.Windows.Forms.Timer;

static class Nat
{
    [DllImport("user32.dll")] public static extern bool RegisterHotKey(IntPtr h, int id, uint mod, uint vk);
    [DllImport("user32.dll")] public static extern bool UnregisterHotKey(IntPtr h, int id);
    [DllImport("user32.dll")] public static extern short GetAsyncKeyState(int k);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("shcore.dll")] public static extern int SetProcessDpiAwareness(int v);
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [DllImport("winmm.dll", CharSet = CharSet.Auto)] public static extern int mciSendString(string cmd, StringBuilder ret, int len, IntPtr cb);
    [DllImport("user32.dll")] public static extern bool DestroyIcon(IntPtr h);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int RegisterWindowMessage(string s);
    [DllImport("user32.dll")] public static extern IntPtr FindWindow(string cls, string title);
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, int msg, IntPtr w, IntPtr l);
}

class Settings { public string target = "tr"; public string src = "auto"; public bool autoCopy = false; public bool copyOnly = false; public int vk = 0x2D; }
class Hist { public string t = "", src = "", orig = "", tr = "", target = "tr"; }

static class Util
{
    public static string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "EkranCeviri");
    public static readonly JavaScriptSerializer Js = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
    public static void Log(string s) { try { File.AppendAllText(Path.Combine(Dir, "ekran.log"), DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " " + s + "\r\n"); } catch { } }
    static readonly Dictionary<string, string> Names = new Dictionary<string, string> {
        {"en","İngilizce"},{"tr","Türkçe"},{"de","Almanca"},{"fr","Fransızca"},{"es","İspanyolca"},{"it","İtalyanca"},{"ru","Rusça"},{"ar","Arapça"},{"ja","Japonca"},{"ko","Korece"},
        {"zh-CN","Çince"},{"zh-TW","Çince"},{"zh","Çince"},{"pt","Portekizce"},{"nl","Felemenkçe"},{"pl","Lehçe"},{"uk","Ukraynaca"},{"sv","İsveççe"},{"el","Yunanca"},{"fa","Farsça"},{"hi","Hintçe"},{"vi","Vietnamca"},{"id","Endonezce"},{"cs","Çekçe"},{"ro","Romence"},{"bg","Bulgarca"},{"hu","Macarca"},{"th","Tayca"} };
    public static string LangName(string c) { if (string.IsNullOrEmpty(c)) return "Bilinmeyen dil"; string n; if (Names.TryGetValue(c, out n)) return n; int d = c.IndexOf('-'); if (d > 0 && Names.TryGetValue(c.Substring(0, d), out n)) return n; return c; }
    public static readonly string[][] TargetLangs = new string[][] { new[] {"tr","Türkçe"}, new[] {"en","İngilizce"}, new[] {"de","Almanca"}, new[] {"fr","Fransızca"}, new[] {"es","İspanyolca"}, new[] {"it","İtalyanca"}, new[] {"ru","Rusça"}, new[] {"ar","Arapça"}, new[] {"ja","Japonca"}, new[] {"ko","Korece"}, new[] {"zh-CN","Çince"}, new[] {"pt","Portekizce"}, new[] {"nl","Felemenkçe"}, new[] {"pl","Lehçe"}, new[] {"uk","Ukraynaca"}, new[] {"fa","Farsça"}, new[] {"el","Yunanca"} };
    public static readonly string[][] SourceLangs = new string[][] { new[] {"auto","Otomatik algıla"} }.Concat(TargetLangs).ToArray();
    // drop unrenderable / junk characters OCR sometimes emits (boxes, private use, control chars, stray symbols) and lines without any letter or digit
    public static string Clean(string t)
    {
        if (t == null) return ""; StringBuilder sb = new StringBuilder();
        foreach (char ch in t)
        {
            if (ch == '\n') { sb.Append(ch); continue; } if (ch == '\r' || ch == '\t' || ch == '\u00A0') { sb.Append(' '); continue; }
            System.Globalization.UnicodeCategory c = char.GetUnicodeCategory(ch);
            if (ch == '\uFFFD' || c == System.Globalization.UnicodeCategory.Control || c == System.Globalization.UnicodeCategory.PrivateUse || c == System.Globalization.UnicodeCategory.OtherNotAssigned || c == System.Globalization.UnicodeCategory.Format) continue;
            if (c == System.Globalization.UnicodeCategory.OtherSymbol && "©®°™№℃℉".IndexOf(ch) < 0) continue;
            sb.Append(ch);
        }
        List<string> keep = new List<string>();
        foreach (string ln in sb.ToString().Split('\n')) { string l = Regex.Replace(ln, "[ ]{2,}", " ").Trim(); if (l.Length > 0 && Regex.IsMatch(l, "[\\p{L}\\p{Nd}]")) keep.Add(l); }
        return string.Join("\n", keep.ToArray());
    }
    public static readonly KeyValuePair<string, int>[] Keys = new KeyValuePair<string, int>[] {
        new KeyValuePair<string,int>("Insert", 0x2D), new KeyValuePair<string,int>("F9", 0x78), new KeyValuePair<string,int>("F8", 0x77), new KeyValuePair<string,int>("F10", 0x79),
        new KeyValuePair<string,int>("F11", 0x7A), new KeyValuePair<string,int>("F12", 0x7B), new KeyValuePair<string,int>("Pause", 0x13), new KeyValuePair<string,int>("Scroll Lock", 0x91) };
    public static string KeyName(int vk) { foreach (KeyValuePair<string, int> k in Keys) if (k.Value == vk) return k.Key; return "Insert"; }
    // OCR lines -> running text: line breaks kept only after sentence ends
    public static string Flow(string t)
    {
        string[] ls = (t ?? "").Replace("\r", "").Split('\n').Select(x => x.Trim()).Where(x => x.Length > 0).ToArray(); StringBuilder sb = new StringBuilder();
        for (int i = 0; i < ls.Length; i++) { sb.Append(ls[i]); if (i < ls.Length - 1) sb.Append(Regex.IsMatch(ls[i], "[.!?:;。！？]$") ? "\n" : " "); }
        return sb.ToString();
    }
}

class Ocr
{
    Process p; StreamWriter w; StreamReader r; readonly object lk = new object(); public string Langs = ""; readonly string script;
    public Ocr(string dir) { script = Path.Combine(dir, "ocr.ps1"); }
    string ReadLine(int ms) { Task_ t = new Task_(r); return t.Wait(ms); }
    class Task_ { System.Threading.Tasks.Task<string> t; public Task_(StreamReader r) { t = r.ReadLineAsync(); } public string Wait(int ms) { return t.Wait(ms) ? t.Result : null; } }
    public bool Start()
    {
        Stop();
        try
        {
            ProcessStartInfo si = new ProcessStartInfo("powershell.exe", "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"" + script + "\"");
            si.UseShellExecute = false; si.RedirectStandardInput = true; si.RedirectStandardOutput = true; si.CreateNoWindow = true; si.StandardOutputEncoding = Encoding.ASCII;
            p = Process.Start(si); w = new StreamWriter(p.StandardInput.BaseStream, new UTF8Encoding(false)); w.AutoFlush = true; r = p.StandardOutput;
            string first = ReadLine(25000); if (first == null) { Util.Log("ocr worker: no ready line"); Stop(); return false; }
            Dictionary<string, object> d = Util.Js.Deserialize<Dictionary<string, object>>(Encoding.UTF8.GetString(Convert.FromBase64String(first)));
            if (d.ContainsKey("langs")) Langs = string.Join(",", ((System.Collections.ArrayList)d["langs"]).Cast<object>().Select(x => x.ToString()).ToArray());
            return true;
        }
        catch (Exception ex) { Util.Log("ocr start: " + ex.Message); Stop(); return false; }
    }
    public void Stop() { try { if (p != null && !p.HasExited) p.Kill(); } catch { } p = null; w = null; r = null; }
    public Dictionary<string, object> Run(string[] imgs, string hint)
    {
        lock (lk)
        {
            Dictionary<string, object> err = new Dictionary<string, object>(); err["ok"] = false;
            if (p == null || p.HasExited) { if (!Start()) { err["err"] = "OCR başlatılamadı"; return err; } }
            try
            {
                w.WriteLine((string.IsNullOrEmpty(hint) ? "auto" : hint) + "|" + string.Join("|", imgs)); string l = ReadLine(30000);
                if (l == null) { Stop(); err["err"] = "OCR zaman aşımı"; return err; }
                return Util.Js.Deserialize<Dictionary<string, object>>(Encoding.UTF8.GetString(Convert.FromBase64String(l)));
            }
            catch (Exception ex) { Stop(); err["err"] = ex.Message; return err; }
        }
    }
}

static class Tr
{
    static string Http(string url, string body)
    {
        HttpWebRequest q = (HttpWebRequest)WebRequest.Create(url); q.Timeout = 12000; q.UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) EkranCeviri";
        if (body != null) { q.Method = "POST"; q.ContentType = "application/x-www-form-urlencoded; charset=UTF-8"; byte[] b = Encoding.UTF8.GetBytes(body); q.ContentLength = b.Length; using (Stream s = q.GetRequestStream()) s.Write(b, 0, b.Length); }
        using (HttpWebResponse rs = (HttpWebResponse)q.GetResponse()) using (StreamReader sr = new StreamReader(rs.GetResponseStream(), Encoding.UTF8)) return sr.ReadToEnd();
    }
    public static bool Google(string text, string tl, string sl, out string result, out string detected)
    {
        result = ""; detected = "";
        try
        {
            string json = Http("https://translate.googleapis.com/translate_a/single?client=gtx&sl=" + (string.IsNullOrEmpty(sl) ? "auto" : sl) + "&tl=" + tl + "&dt=t&dj=0", "q=" + Uri.EscapeDataString(text));
            object[] root = (object[])Util.Js.DeserializeObject(json); StringBuilder sb = new StringBuilder();
            foreach (object s in (object[])root[0]) { object[] seg = s as object[]; if (seg != null && seg.Length > 0 && seg[0] != null) sb.Append(seg[0].ToString()); }
            if (root.Length > 2 && root[2] != null) detected = root[2].ToString();
            result = sb.ToString().Trim(); return result.Length > 0;
        }
        catch (Exception ex) { Util.Log("google: " + ex.Message); return false; }
    }
    public static bool MyMemory(string text, string src, string tl, out string result)
    {
        result = "";
        try
        {
            if (string.IsNullOrEmpty(src)) src = "en"; if (src.Length > 2 && src.IndexOf('-') > 0) src = src.Substring(0, src.IndexOf('-'));
            StringBuilder sb = new StringBuilder(); List<string> chunks = new List<string>(); string cur = "";
            foreach (string sent in Regex.Split(text, "(?<=[.!?\\n])\\s*")) { if (cur.Length + sent.Length > 420 && cur.Length > 0) { chunks.Add(cur); cur = ""; } cur += (cur.Length > 0 ? " " : "") + sent; }
            if (cur.Length > 0) chunks.Add(cur);
            foreach (string c in chunks)
            {
                string json = Http("https://api.mymemory.translated.net/get?q=" + Uri.EscapeDataString(c.Length > 480 ? c.Substring(0, 480) : c) + "&langpair=" + src + "|" + tl, null);
                Dictionary<string, object> d = Util.Js.Deserialize<Dictionary<string, object>>(json);
                Dictionary<string, object> rd = (Dictionary<string, object>)d["responseData"]; sb.Append(sb.Length > 0 ? " " : "").Append(Convert.ToString(rd["translatedText"]));
            }
            result = sb.ToString().Trim(); return result.Length > 0;
        }
        catch (Exception ex) { Util.Log("mymemory: " + ex.Message); return false; }
    }
}

static class Speak
{
    static volatile bool stop; static Thread th; static SpeechSynthesizer cur; public static volatile bool Busy;
    static void Mci(string c) { try { Nat.mciSendString(c, null, 0, IntPtr.Zero); } catch { } }
    public static void Stop() { stop = true; try { if (cur != null) cur.SpeakAsyncCancelAll(); } catch { } Mci("stop ecs"); Mci("close ecs"); }
    public static void Say(string text, string lang)
    {
        Stop(); Thread old = th; if (old != null) old.Join(300); stop = false; Busy = true;
        th = new Thread(delegate () { try { Run(text, lang); } catch (Exception ex) { Util.Log("tts: " + ex.Message); } Busy = false; }); th.IsBackground = true; th.Start();
    }
    public static List<string> Chunks(string text)
    {
        List<string> res = new List<string>(); string cur2 = "";
        foreach (string sent in Regex.Split(text.Replace("\r", " ").Replace("\n", " "), "(?<=[.!?;:])\\s+"))
        {
            string s = sent; while (s.Length > 180) { int cut = s.LastIndexOf(' ', 180); if (cut < 40) cut = 180; if (cur2.Length > 0) { res.Add(cur2); cur2 = ""; } res.Add(s.Substring(0, cut).Trim()); s = s.Substring(cut).Trim(); }
            if (cur2.Length + s.Length + 1 > 180 && cur2.Length > 0) { res.Add(cur2); cur2 = ""; } cur2 += (cur2.Length > 0 ? " " : "") + s;
        }
        if (cur2.Trim().Length > 0) res.Add(cur2.Trim()); return res;
    }
    public static byte[] Download(string chunk, string lang)
    {
        HttpWebRequest q = (HttpWebRequest)WebRequest.Create("https://translate.google.com/translate_tts?ie=UTF-8&client=tw-ob&tl=" + lang + "&q=" + Uri.EscapeDataString(chunk));
        q.UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) EkranCeviri"; q.Referer = "https://translate.google.com/"; q.Timeout = 10000;
        using (HttpWebResponse rs = (HttpWebResponse)q.GetResponse()) using (Stream s = rs.GetResponseStream()) using (MemoryStream ms = new MemoryStream()) { s.CopyTo(ms); return ms.ToArray(); }
    }
    static void Run(string text, string lang)
    {
        // an installed voice for that language first
        try
        {
            SpeechSynthesizer s = new SpeechSynthesizer(); InstalledVoice v = s.GetInstalledVoices().FirstOrDefault(x => x.Enabled && x.VoiceInfo.Culture.TwoLetterISOLanguageName == lang);
            if (v != null) { s.SelectVoice(v.VoiceInfo.Name); cur = s; s.SpeakAsync(text); Thread.Sleep(200); while (s.State == SynthesizerState.Speaking && !stop) Thread.Sleep(80); if (stop) s.SpeakAsyncCancelAll(); cur = null; s.Dispose(); return; }
            s.Dispose();
        }
        catch (Exception ex) { Util.Log("tts sapi: " + ex.Message); }
        bool any = false;
        foreach (string ch in Chunks(text))
        {
            if (stop) return; string f = Path.Combine(Path.GetTempPath(), "ec-tts-" + Guid.NewGuid().ToString("N") + ".mp3");
            try
            {
                File.WriteAllBytes(f, Download(ch, lang)); if (stop) return; any = true;
                Mci("open \"" + f + "\" type mpegvideo alias ecs"); Mci("play ecs wait"); Mci("close ecs");
            }
            catch (Exception ex) { Util.Log("tts net: " + ex.Message); if (!any) break; }
            finally { try { File.Delete(f); } catch { } }
        }
        if (!any && !stop) { try { SpeechSynthesizer s2 = new SpeechSynthesizer(); cur = s2; s2.SpeakAsync(text); Thread.Sleep(200); while (s2.State == SynthesizerState.Speaking && !stop) Thread.Sleep(80); cur = null; s2.Dispose(); } catch { } }
    }
}

class HotWin : Form
{
    public Action OnHot, OnEsc;
    public Action<int> OnCmd; public static int CmdMsg = Nat.RegisterWindowMessage("WidgetPaketi.EkranCeviri.Cmd");
    public const string WinTitle = "EkranCeviri.HotWin";
    public HotWin() { FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; Opacity = 0; StartPosition = FormStartPosition.Manual; Location = new Point(-32000, -32000); Size = new Size(1, 1); Text = WinTitle; var h = Handle; }
    protected override void SetVisibleCore(bool value) { base.SetVisibleCore(false); }
    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x0312) { int id = m.WParam.ToInt32(); if (id == 1 && OnHot != null) OnHot(); else if (id == 2 && OnEsc != null) OnEsc(); }
        else if (CmdMsg != 0 && m.Msg == CmdMsg) { if (OnCmd != null) OnCmd(m.WParam.ToInt32()); }
        base.WndProc(ref m);
    }
    public bool Reg(int vk) { Nat.UnregisterHotKey(Handle, 1); return Nat.RegisterHotKey(Handle, 1, 0x4000, (uint)vk); }
    public void RegEsc(bool on) { if (on) Nat.RegisterHotKey(Handle, 2, 0x4000, 0x1B); else Nat.UnregisterHotKey(Handle, 2); }
}

class Overlay : Form
{
    Bitmap shot; Point a, b, mouse; bool drag; public Rectangle Sel; public bool Done; string hint; DateTime opened = DateTime.Now;
    public Overlay(Bitmap bmp, Rectangle bounds, bool copyOnly)
    {
        shot = bmp; hint = copyOnly ? "Kopyalanacak yazının üstünü sürükleyerek seç   ·   Esc: iptal" : "Çevrilecek yazının üstünü sürükleyerek seç   ·   Esc: iptal";
        FormBorderStyle = FormBorderStyle.None; StartPosition = FormStartPosition.Manual; Bounds = bounds; TopMost = true; ShowInTaskbar = false; Cursor = Cursors.Cross; KeyPreview = true;
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true); BackColor = Color.Black;
    }
    public Rectangle Rect() { return Rectangle.FromLTRB(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Max(a.X, b.X), Math.Max(a.Y, b.Y)); }
    protected override void OnShown(EventArgs e) { base.OnShown(e); Activate(); Nat.SetForegroundWindow(Handle); }
    protected override void OnDeactivate(EventArgs e) { base.OnDeactivate(e); if ((DateTime.Now - opened).TotalMilliseconds > 700 && !Done) Close(); }
    protected override void OnKeyDown(KeyEventArgs e) { if (e.KeyCode == Keys.Escape) { Done = false; Close(); } base.OnKeyDown(e); }
    protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { drag = true; a = b = e.Location; Invalidate(); } else if (e.Button == MouseButtons.Right) { Done = false; Close(); } }
    protected override void OnMouseMove(MouseEventArgs e) { mouse = e.Location; if (drag) b = e.Location; Invalidate(); }
    protected override void OnMouseUp(MouseEventArgs e) { if (!drag || e.Button != MouseButtons.Left) return; drag = false; b = e.Location; Sel = Rect(); Sel.Intersect(new Rectangle(0, 0, shot.Width, shot.Height)); Done = Sel.Width >= 8 && Sel.Height >= 8; Close(); }
    protected override void OnFormClosed(FormClosedEventArgs e) { base.OnFormClosed(e); }
    public void DemoSelect(Rectangle r) { a = r.Location; b = new Point(r.Right, r.Bottom); drag = true; mouse = b; }
    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics; g.DrawImageUnscaled(shot, 0, 0);
        using (SolidBrush dim = new SolidBrush(Color.FromArgb(125, 4, 6, 12)))
        {
            if (drag) { Rectangle r = Rect(); g.FillRectangle(dim, 0, 0, Width, r.Top); g.FillRectangle(dim, 0, r.Bottom, Width, Height - r.Bottom); g.FillRectangle(dim, 0, r.Top, r.Left, r.Height); g.FillRectangle(dim, r.Right, r.Top, Width - r.Right, r.Height); }
            else g.FillRectangle(dim, 0, 0, Width, Height);
        }
        if (drag)
        {
            Rectangle r = Rect(); using (Pen p = new Pen(Color.FromArgb(255, 80, 170, 255), 2)) g.DrawRectangle(p, r);
            string sz = r.Width + " × " + r.Height; using (Font f = new Font("Segoe UI", 9f)) { SizeF s = g.MeasureString(sz, f); float y = r.Top - s.Height - 4; if (y < 0) y = r.Bottom + 4; using (SolidBrush bg = new SolidBrush(Color.FromArgb(200, 20, 26, 36))) g.FillRectangle(bg, r.Left, y, s.Width + 8, s.Height + 2); g.DrawString(sz, f, Brushes.White, r.Left + 4, y + 1); }
        }
        else
        {
            using (Pen p = new Pen(Color.FromArgb(150, 255, 255, 255), 1)) { g.DrawLine(p, 0, mouse.Y, Width, mouse.Y); g.DrawLine(p, mouse.X, 0, mouse.X, Height); }
        }
        using (Font f = new Font("Segoe UI", 11f, FontStyle.Bold))
        {
            SizeF s = g.MeasureString(hint, f); float x = (Width - s.Width) / 2, y = 26; g.SmoothingMode = SmoothingMode.AntiAlias;
            using (GraphicsPath gp = Rounded(new RectangleF(x - 16, y - 8, s.Width + 32, s.Height + 16), 12)) using (SolidBrush bg = new SolidBrush(Color.FromArgb(215, 18, 22, 30))) g.FillPath(bg, gp);
            g.DrawString(hint, f, Brushes.White, x, y);
        }
    }
    public static GraphicsPath Rounded(RectangleF r, float rad)
    {
        GraphicsPath p = new GraphicsPath(); float d = rad * 2; p.AddArc(r.X, r.Y, d, d, 180, 90); p.AddArc(r.Right - d, r.Y, d, d, 270, 90); p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.X, r.Bottom - d, d, d, 90, 90); p.CloseFigure(); return p;
    }
}

class LangItem { public string Code, Name; public LangItem(string c, string n) { Code = c; Name = n; } public override string ToString() { return Name; } }

class Card : Form
{
    public Action OnClose; public Action<bool> OnLang; public Action OnSwap;
    GlassComp glass;
    bool loading, showLangs = true, copyOnly, ready, starting, dropOpen;
    string srcSel = "auto", tgtSel = "tr", detected = "", langText = "", origText = "", trText = "", langCode = "", copyMode = "", copyLabel = "Kopyala";
    Rectangle anchor, screen;
    readonly float s;
    readonly int pad, glassW;
    int glassH;
    System.Windows.Forms.Timer clickOut, speakTick, zTick, flashTick;
    DateTime guardUntil = DateTime.MinValue, shownAt = DateTime.MinValue;
    string pendingJson, flashTarget;

    public bool Loading { get { return loading; } set { loading = value; Push(); } }
    public bool ShowLangs { get { return showLangs; } set { showLangs = value; Push(); } }
    public bool CopyOnlyMode { get { return copyOnly; } set { copyOnly = value; Push(); } }
    public string SrcSel { get { return srcSel; } set { srcSel = value ?? "auto"; Push(); } }
    public string TgtSel { get { return tgtSel; } set { tgtSel = value ?? "tr"; Push(); } }
    public string DetectedSrc { get { return detected; } set { detected = value ?? ""; Push(); } }
    public string OrigText { get { return origText; } }
    public string TrText { get { return trText; } }
    public bool Ready { get { return ready; } }
    protected override bool ShowWithoutActivation { get { return true; } }

    public Card()
    {
        using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) s = g.DpiX / 96f;
        pad = (int)Math.Round(8 * s);
        glassW = (int)(440 * s);
        glassH = (int)(200 * s);
        glass = new GlassComp(this);
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        BackColor = Color.Black;
        KeyPreview = true;
        AutoScaleMode = AutoScaleMode.None;
        Size = new Size(glassW + 2 * pad, glassH + 2 * pad);
        clickOut = new System.Windows.Forms.Timer(); clickOut.Interval = 60; clickOut.Tick += delegate { CheckOutside(); };
        speakTick = new System.Windows.Forms.Timer(); speakTick.Interval = 250; speakTick.Tick += delegate { if (!Speak.Busy) { speakTick.Stop(); Push(); } };
        zTick = new System.Windows.Forms.Timer(); zTick.Interval = 400; zTick.Tick += delegate { try { if (glass != null) glass.PlacePopupBelow(); } catch { } };
        flashTick = new System.Windows.Forms.Timer(); flashTick.Interval = 1400; flashTick.Tick += delegate
        {
            flashTick.Stop();
            if (flashTarget == "copy") copyLabel = copyOnly ? "Tekrar kopyala" : "Kopyala";
            flashTarget = ""; Push();
        };
        Shown += delegate { StartWeb(); if (clickOut != null) clickOut.Start(); if (zTick != null) zTick.Start(); };
        if (!IsHandleCreated) CreateHandle();
        StartWeb();
    }

    async void StartWeb()
    {
        if (starting) return; starting = true;
        try
        {
            string data = Environment.GetEnvironmentVariable("EC_DATA");
            if (string.IsNullOrEmpty(data)) data = Path.Combine(Util.Dir, "data");
            string web = Path.Combine(Util.Dir, "web");
            if (!Directory.Exists(web)) web = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "web");
            Util.Log("card web init data=" + data + " web=" + web);
            CoreWebView2 c = await glass.InitAsync(data);
            Harden.Web(c, delegate { try { c.Reload(); } catch { } }, "ekran-ceviri.local");
            c.SetVirtualHostNameToFolderMapping("ekran-ceviri.local", web, CoreWebView2HostResourceAccessKind.Allow);
            ThemeSync.Attach(this, c, null);   // Widget Paketi: shared theme (theme.json)
            c.WebMessageReceived += OnMsg;
            c.NavigationCompleted += delegate (object s3, CoreWebView2NavigationCompletedEventArgs e3)
            {
                Util.Log("card nav ok=" + e3.IsSuccess + " err=" + e3.WebErrorStatus);
                if (!ready) { ready = e3.IsSuccess; Push(); }
                if (e3.IsSuccess) FsStable.AttachFade(this, delegate (string j) { try { c.ExecuteScriptAsync(j); } catch { } });   // fsfix: fade-in
            };
            c.Navigate("https://ekran-ceviri.local/index.html");
            Util.Log("card web navigate issued");
        }
        catch (Exception ex) { Util.Log("card web: " + ex); Harden.Log("card web", ex); }
    }

    void OnMsg(object s2, CoreWebView2WebMessageReceivedEventArgs e)
    {
        string m = "";
        try { m = e.TryGetWebMessageAsString() ?? ""; } catch { return; }
        if (m == "ready")
        {
            ready = true;
            if (pendingJson != null) { string j = pendingJson; pendingJson = null; PostJs(j); }
            else Push();
            return;
        }
        if (m.StartsWith("h:"))
        {
            int h; if (int.TryParse(m.Substring(2), out h) && h > 40 && h < 2000)
            {
                int want = h + 2 * pad;
                if (Math.Abs(want - Height) > 1)
                {
                    glassH = h;
                    Size = new Size(glassW + 2 * pad, want);
                    Place();
                }
            }
            return;
        }
        if (m == "drop:1") { dropOpen = true; guardUntil = DateTime.MaxValue; return; }
        if (m == "drop:0") { dropOpen = false; guardUntil = DateTime.Now.AddMilliseconds(600); return; }
        if (m == "copy") { FlashCopy("copy", CopyText(), copyOnly ? "Tekrar kopyala" : "Kopyala"); return; }
        if (m == "copyorig") { FlashCopy("orig", origText, "Orijinali kopyala"); return; }
        if (m == "speak")
        {
            if (Speak.Busy) Speak.Stop();
            else
            {
                string say = trText.Length > 0 ? trText : origText;
                string lc = trText.Length > 0 ? langCode : "en";
                Speak.Say(say, lc);
                speakTick.Start();
            }
            Push();
            return;
        }
        if (m == "close") { Close(); return; }
        if (m == "swap") { Swap(); return; }
        if (m.StartsWith("src:") || m.StartsWith("tgt:"))
        {
            bool isSrc = m.StartsWith("src:");
            string code = m.Substring(4);
            if (isSrc) { srcSel = code; if (srcSel != "auto") detected = ""; }
            else tgtSel = code;
            Push();
            if (OnLang != null) OnLang(isSrc);
        }
    }

    void PostJs(string json)
    {
        try
        {
            if (glass != null && glass.Core != null && ready) glass.Core.PostWebMessageAsString(json);
            else pendingJson = json;
        }
        catch { pendingJson = json; }
    }

    string LabelAuto()
    {
        if (!loading && srcSel == "auto" && detected.Length > 0) return Util.LangName(detected) + " (algılandı)";
        return "Otomatik algıla";
    }

    string SrcLabel()
    {
        if (srcSel != "auto") return Util.LangName(srcSel);
        return LabelAuto();
    }

    List<Dictionary<string, string>> LangList(string[][] items, bool src)
    {
        List<Dictionary<string, string>> r = new List<Dictionary<string, string>>();
        foreach (string[] it in items)
        {
            Dictionary<string, string> d = new Dictionary<string, string>();
            d["code"] = it[0];
            d["name"] = (src && it[0] == "auto") ? LabelAuto() : it[1];
            r.Add(d);
        }
        return r;
    }

    string CopyText() { return copyMode == "copyonly" || copyOnly ? origText : (trText.Length > 0 ? trText : origText); }

    void Push()
    {
        bool showOrig = trText.Length > 0 && origText.Length > 0;
        string big = trText.Length > 0 ? trText : origText;
        Dictionary<string, object> d = new Dictionary<string, object>();
        d["lang"] = langText ?? "";
        d["loading"] = loading;
        d["showLangs"] = showLangs;
        d["copyOnly"] = copyOnly;
        d["showOrig"] = showOrig && !copyOnly;
        d["orig"] = origText ?? "";
        d["trans"] = big ?? "";
        d["transPt"] = trText.Length > 0 ? 13 : 11;
        d["src"] = srcSel;
        d["tgt"] = tgtSel;
        d["srcLabel"] = SrcLabel();
        d["srcLangs"] = LangList(Util.SourceLangs, true);
        d["tgtLangs"] = LangList(Util.TargetLangs, false);
        d["copy"] = copyLabel;
        d["copyOrig"] = flashTarget == "orig" ? "Kopyalandı ✓" : "Orijinali kopyala";
        d["speak"] = Speak.Busy ? "Durdur" : "Sesli oku";
        d["enabled"] = !loading && big.Length > 0;
        d["langEnabled"] = !loading;
        d["transMax"] = screen.Height > 0 ? (int)(screen.Height * 0.40) : (int)(220 * s);
        PostJs(Util.Js.Serialize(d));
    }

    void FlashCopy(string which, string text, string back)
    {
        try { Clipboard.SetText(text ?? ""); } catch { return; }
        flashTarget = which;
        if (which == "copy") copyLabel = "Kopyalandı ✓";
        try { flashTick.Stop(); flashTick.Start(); } catch { }
        Push();
    }

    public void EscPressed()
    {
        if (dropOpen) { try { if (glass != null && glass.Core != null) glass.Core.PostWebMessageAsString("esc"); } catch { } dropOpen = false; guardUntil = DateTime.Now.AddMilliseconds(600); return; }
        Close();
    }

    public void Swap()
    {
        if (loading || copyOnly || !showLangs) return;
        string src = srcSel == "auto" ? detected : srcSel;
        if (string.IsNullOrEmpty(src)) src = tgtSel == "tr" ? "en" : "tr";
        if (src == tgtSel) return;
        srcSel = tgtSel; tgtSel = src; detected = "";
        copyLabel = copyOnly ? "Tekrar kopyala" : "Kopyala";
        Push();
        if (OnSwap != null) OnSwap();
    }

    public void SetContent(string label, string original, string translated, string code, string mode)
    {
        langText = label ?? "";
        origText = original ?? "";
        trText = translated ?? "";
        langCode = code ?? "";
        copyMode = mode ?? "";
        copyLabel = copyOnly ? "Tekrar kopyala" : "Kopyala";
        flashTarget = "";
        string big = trText.Length > 0 ? trText : origText;
        bool showOrig = trText.Length > 0 && origText.Length > 0;
        int inner = glassW - 2 * (int)(14 * s);
        Font fo = new Font("Segoe UI", 8.5f * s, FontStyle.Regular, GraphicsUnit.Pixel);
        Font ft = new Font("Segoe UI", (trText.Length > 0 ? 13f : 11f) * s, FontStyle.Regular, GraphicsUnit.Pixel);
        int y = (int)(14 * s) + (int)(20 * s);
        if (showLangs) y += (int)(26 * s) + (int)(8 * s);
        if (showOrig && !copyOnly)
        {
            int lh = TextRenderer.MeasureText("Ag", fo).Height;
            int h = Math.Min(TextRenderer.MeasureText(origText, fo, new Size(inner, 0), TextFormatFlags.WordBreak).Height, lh * 3);
            y += h + (int)(8 * s);
        }
        if (big.Length > 0)
        {
            int maxH = screen.Height > 0 ? (int)(screen.Height * 0.40) : (int)(220 * s);
            int th = TextRenderer.MeasureText(big, ft, new Size(inner - 4, 0), TextFormatFlags.WordBreak | TextFormatFlags.NoPadding).Height + (int)(8 * s);
            if (th > maxH) th = maxH;
            y += th + (int)(10 * s);
        }
        y += (int)(28 * s) + (int)(14 * s);
        glassH = Math.Max(y, (int)(120 * s));
        Size = new Size(glassW + 2 * pad, glassH + 2 * pad);
        Place();
        Push();
    }

    public void Anchor(Rectangle sel, Rectangle scr) { anchor = sel; screen = scr; }

    void Place()
    {
        // Visible card (inset by pad) is placed the same way the old Region card was.
        int cw = Width - 2 * pad, ch = Height - 2 * pad;
        // fsfix / designer layout: the card opens at the bottom centre, 16 px above the taskbar (stable area: ignores fullscreen work-area changes)
        Rectangle sa = FsStable.PlacementArea(screen.Width > 0 ? screen : new Rectangle(anchor.X, anchor.Y, 1, 1));
        Rectangle home = FsStable.DesignerHome("ek", sa, new Size(cw, ch));
        Location = new Point(home.X - pad, home.Y - pad);
    }

    public void Present()
    {
        shownAt = DateTime.Now;
        if (!Visible) Show();
        else { try { if (glass != null) glass.ParentMoved(); } catch { } }
        try { if (clickOut != null) clickOut.Start(); } catch { }
    }

    void CheckOutside()
    {
        if (DateTime.Now - shownAt < TimeSpan.FromMilliseconds(600)) return;
        if (dropOpen || DateTime.Now < guardUntil) return;
        Rectangle vis = new Rectangle(Left + pad, Top + pad, Width - 2 * pad, Height - 2 * pad);
        if (((Nat.GetAsyncKeyState(1) | Nat.GetAsyncKeyState(2)) & 0x8000) != 0 && !vis.Contains(Cursor.Position)) Close();
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        try { if (clickOut != null) { clickOut.Stop(); clickOut.Dispose(); clickOut = null; } } catch { }
        try { if (speakTick != null) { speakTick.Stop(); speakTick.Dispose(); speakTick = null; } } catch { }
        try { if (zTick != null) { zTick.Stop(); zTick.Dispose(); zTick = null; } } catch { }
        try { if (flashTick != null) { flashTick.Stop(); flashTick.Dispose(); flashTick = null; } } catch { }
        if (OnClose != null) OnClose();
        base.OnFormClosed(e);
    }
    protected override void OnLocationChanged(EventArgs e)
    {
        base.OnLocationChanged(e);
        try { if (glass != null) glass.ParentMoved(); } catch { }
    }
    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        try { if (glass != null) glass.SyncBounds(); } catch { }
    }
    protected override CreateParams CreateParams
    {
        get
        {
            CreateParams cp = base.CreateParams;
            cp.ExStyle |= 0x80 | 0x08000000 | 0x00200000 | 0x8; // TOOLWINDOW | NOACTIVATE | NOREDIRECTIONBITMAP | TOPMOST
            cp.ExStyle &= ~0x40000;
            return cp;
        }
    }
    protected override void WndProc(ref Message m)
    {
        if (FsStable.WndProc(this, ref m, false)) return;   // fsfix: fullscreen position lock + fade on hide/close
        if (m.Msg == 0x21) { m.Result = (IntPtr)3; return; }
        if (glass != null)
        {
            if (glass.HandleSetCursor(ref m)) return;
            if (glass.HandleKey(ref m)) return;
            if ((m.Msg >= 0x0200 && m.Msg <= 0x020E) && glass.HandleMouse(ref m)) { m.Result = IntPtr.Zero; return; }
            if (m.Msg == 0x02A3) { glass.HandleLeave(); return; }
        }
        base.WndProc(ref m);
        FsStable.AfterMessage(this, ref m, false);   // fsfix
    }
}

static class Pipe
{
    static int Pct(int[] h, long n, double p) { long t = (long)(n * p), c = 0; for (int i = 0; i < 256; i++) { c += h[i]; if (c >= t) return i; } return 255; }
    // Builds up to 3 OCR images: (A) colour, upscaled; (B) grayscale + contrast stretch, dark text on light; (C) the opposite polarity. Returns temp PNG paths.
    public static List<string> Prepare(Bitmap crop)
    {
        List<string> res = new List<string>(); int w0 = crop.Width, h0 = crop.Height, mx = Math.Max(w0, h0);
        int scale = Math.Min(w0, h0) < 40 ? 4 : (mx < 700 ? 3 : (mx < 1400 ? 2 : 1)); while (scale > 1 && mx * scale > 3200) scale--;
        int[] hist = new int[256]; long cnt = 0;
        BitmapData d = crop.LockBits(new Rectangle(0, 0, w0, h0), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            byte[] buf = new byte[Math.Abs(d.Stride) * h0]; Marshal.Copy(d.Scan0, buf, 0, buf.Length); int step = Math.Max(1, (int)Math.Sqrt((double)w0 * h0 / 90000.0));
            for (int y = 0; y < h0; y += step) for (int x = 0; x < w0; x += step) { int i = y * d.Stride + x * 4; int l = (299 * buf[i + 2] + 587 * buf[i + 1] + 114 * buf[i]) / 1000; hist[l]++; cnt++; }
        }
        finally { crop.UnlockBits(d); }
        float lo = Pct(hist, cnt, 0.02), hi = Pct(hist, cnt, 0.98); int med = Pct(hist, cnt, 0.5);
        if (hi - lo < 40) { float mid = (hi + lo) / 2; lo = mid - 20; hi = mid + 20; }
        bool dark = med < 128; Color edge = crop.GetPixel(0, 0); string id = Path.Combine(Path.GetTempPath(), "ec-" + Guid.NewGuid().ToString("N"));
        res.Add(Render(crop, scale, false, lo, hi, false, edge, id + "-a.png"));
        res.Add(Render(crop, scale, true, lo, hi, dark, edge, id + "-b.png"));
        res.Add(Render(crop, scale, true, lo, hi, !dark, edge, id + "-c.png"));
        return res;
    }
    static string Render(Bitmap crop, int scale, bool gray, float lo, float hi, bool invert, Color edge, string path)
    {
        int w0 = crop.Width, h0 = crop.Height, pad = 16 * scale, w = w0 * scale + 2 * pad, h = h0 * scale + 2 * pad;
        using (Bitmap b = new Bitmap(w, h, PixelFormat.Format24bppRgb))
        using (Graphics g = Graphics.FromImage(b))
        {
            Color padc = edge; ImageAttributes ia = null;
            if (gray)
            {
                float l = lo / 255f, hh = hi / 255f, k = 1f / (hh - l), kk = invert ? -k : k, off = invert ? hh * k : -l * k;
                ColorMatrix cm = new ColorMatrix(new float[][] { new float[] { kk * .299f, kk * .299f, kk * .299f, 0, 0 }, new float[] { kk * .587f, kk * .587f, kk * .587f, 0, 0 }, new float[] { kk * .114f, kk * .114f, kk * .114f, 0, 0 }, new float[] { 0, 0, 0, 1, 0 }, new float[] { off, off, off, 0, 1 } });
                ia = new ImageAttributes(); ia.SetColorMatrix(cm); ia.SetWrapMode(WrapMode.TileFlipXY);
                float le = (0.299f * edge.R + 0.587f * edge.G + 0.114f * edge.B) / 255f, v = invert ? (hh - le) * k : (le - l) * k; v = Math.Max(0f, Math.Min(1f, v)); int vi = (int)(v * 255); padc = Color.FromArgb(vi, vi, vi);
            }
            g.Clear(padc); g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.PixelOffsetMode = PixelOffsetMode.Half; Rectangle dst = new Rectangle(pad, pad, w0 * scale, h0 * scale);
            if (ia != null) { g.DrawImage(crop, dst, 0, 0, w0, h0, GraphicsUnit.Pixel, ia); ia.Dispose(); } else g.DrawImage(crop, dst, 0, 0, w0, h0, GraphicsUnit.Pixel);
            b.Save(path, ImageFormat.Png);
        }
        return path;
    }
}

class App : ApplicationContext
{
    Settings cfg = new Settings(); List<Hist> hist = new List<Hist>(); NotifyIcon ni; ContextMenuStrip cm; HotWin hot; Ocr ocr; Card card; Overlay ov; SynchronizationContext ui; bool hotOk; bool busy; Bitmap lastCrop; Rectangle lastAbs, lastWork; bool lastCopyOnly; string lastOrig = "", lastOcrSrc = "";
    ToolStripMenuItem miSrc;
    ToolStripMenuItem miCopyOnly, miAuto, miHist, miLang, miKey, miNow; string SetFile { get { return Path.Combine(Util.Dir, "settings.json"); } } string HistFile { get { return Path.Combine(Util.Dir, "history.json"); } }
    public App()
    {
        Directory.CreateDirectory(Util.Dir);
        try { if (File.Exists(SetFile)) cfg = Util.Js.Deserialize<Settings>(File.ReadAllText(SetFile, Encoding.UTF8)); } catch { }
        try { if (File.Exists(HistFile)) hist = Util.Js.Deserialize<List<Hist>>(File.ReadAllText(HistFile, Encoding.UTF8)); } catch { }
        if (hist == null) hist = new List<Hist>(); if (cfg == null) cfg = new Settings();
        ocr = new Ocr(AppDomain.CurrentDomain.BaseDirectory); ThreadPool.QueueUserWorkItem(delegate { try { ocr.Start(); Util.Log("ocr langs: " + ocr.Langs); } catch (Exception ex) { Util.Log("ocr start: " + ex); } });
        hot = new HotWin();
        ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
        SynchronizationContext.SetSynchronizationContext(ui);
        hot.OnHot = delegate { Trigger(false); }; hot.OnEsc = delegate { Card cc = card; if (cc != null) cc.EscPressed(); }; RegHot(true);
        BuildTray();
        hot.OnCmd = delegate (int c) { Util.Log("paket cmd " + c); if (c == 1) Later(false); else if (c == 2) Later(true); else if (c == 3) ShowOwnMenu(); else if (c == 4) Quit(); };
        Util.Log("started hotkey=" + Util.KeyName(cfg.vk) + " ok=" + hotOk + " ui=" + (ui != null) + " tray=" + Program.ShowTray);
    }
    void Save() { try { File.WriteAllText(SetFile, Util.Js.Serialize(cfg), Encoding.UTF8); } catch { } }
    void SaveHist() { try { File.WriteAllText(HistFile, Util.Js.Serialize(hist), Encoding.UTF8); } catch { } }
    void RegHot(bool toast)
    {
        hotOk = hot.Reg(cfg.vk);
        if (!hotOk && toast && ni != null) ni.ShowBalloonTip(6000, "EkranÇeviri", Util.KeyName(cfg.vk) + " tuşu başka bir program tarafından kullanılıyor. Tepsi menüsünden başka bir tuş seç.", ToolTipIcon.Warning);
        UpdateTexts();
    }
    static Icon MakeIcon()
    {
        using (Bitmap b = new Bitmap(32, 32))
        {
            using (Graphics g = Graphics.FromImage(b)) { g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit; using (GraphicsPath p = Overlay.Rounded(new RectangleF(1, 1, 30, 30), 8)) using (LinearGradientBrush br = new LinearGradientBrush(new Rectangle(0, 0, 32, 32), Color.FromArgb(70, 150, 255), Color.FromArgb(40, 90, 200), 90f)) g.FillPath(br, p); using (Font f = new Font("Segoe UI", 15f, FontStyle.Bold, GraphicsUnit.Pixel)) { SizeF sz = g.MeasureString("Ç", f); g.DrawString("Ç", f, Brushes.White, (32 - sz.Width) / 2, (32 - sz.Height) / 2); } }
            IntPtr h = b.GetHicon(); Icon ic = (Icon)Icon.FromHandle(h).Clone(); Nat.DestroyIcon(h); return ic;
        }
    }
    void BuildTray()
    {
        cm = new ContextMenuStrip(); cm.Font = new Font("Segoe UI", 9f);
        miNow = new ToolStripMenuItem("Alan seç ve çevir"); miNow.Click += delegate { Later(false); };
        ToolStripMenuItem miOnce = new ToolStripMenuItem("Alan seç, sadece kopyala"); miOnce.Click += delegate { Later(true); };
        miCopyOnly = new ToolStripMenuItem("Sadece kopyalama modu (çevirmeden)"); miCopyOnly.CheckOnClick = true; miCopyOnly.Checked = cfg.copyOnly; miCopyOnly.Click += delegate { cfg.copyOnly = miCopyOnly.Checked; Save(); };
        miHist = new ToolStripMenuItem("Geçmiş (son 20)"); miHist.DropDownOpening += delegate { FillHist(); }; miHist.DropDownItems.Add("(boş)");
        ToolStripMenuItem miSet = new ToolStripMenuItem("Ayarlar");
        miLang = new ToolStripMenuItem("Hedef dil"); foreach (string[] l in Util.TargetLangs) { string code = l[0]; ToolStripMenuItem it = new ToolStripMenuItem(l[1]); it.Tag = code; it.Checked = cfg.target == code; it.Click += delegate { cfg.target = code; Save(); SyncTrayLang(); }; miLang.DropDownItems.Add(it); }
        miSrc = new ToolStripMenuItem("Kaynak dil"); foreach (string[] l in Util.SourceLangs) { string code = l[0]; ToolStripMenuItem it = new ToolStripMenuItem(l[1]); it.Tag = code; it.Checked = cfg.src == code; it.Click += delegate { cfg.src = code; Save(); SyncTrayLang(); }; miSrc.DropDownItems.Add(it); }
        miAuto = new ToolStripMenuItem("Çeviriyi otomatik kopyala"); miAuto.CheckOnClick = true; miAuto.Checked = cfg.autoCopy; miAuto.Click += delegate { cfg.autoCopy = miAuto.Checked; Save(); };
        miKey = new ToolStripMenuItem("Kısayol tuşu"); foreach (KeyValuePair<string, int> k in Util.Keys) { int vk = k.Value; ToolStripMenuItem it = new ToolStripMenuItem(k.Key); it.Tag = vk; it.Checked = cfg.vk == vk; it.Click += delegate { cfg.vk = vk; Save(); RegHot(true); foreach (ToolStripMenuItem o in miKey.DropDownItems) o.Checked = (int)o.Tag == vk; }; miKey.DropDownItems.Add(it); }
        miSet.DropDownItems.AddRange(new ToolStripItem[] { miLang, miSrc, miAuto, miKey });
        ToolStripMenuItem miExit = new ToolStripMenuItem("Çıkış"); miExit.Click += delegate { Quit(); };
        cm.Items.AddRange(new ToolStripItem[] { miNow, miOnce, miCopyOnly, new ToolStripSeparator(), miHist, miSet, new ToolStripSeparator(), miExit });
        ni = new NotifyIcon(); ni.Icon = MakeIcon(); ni.ContextMenuStrip = cm; ni.Visible = Program.ShowTray; ni.MouseClick += delegate (object s, MouseEventArgs e) { if (e.Button == MouseButtons.Left) Later(false); };
        UpdateTexts();
    }
    // Widget Paketi: show EkranCeviri's own menu (history, languages, hotkey...) at the cursor
    void ShowOwnMenu()
    {
        try { Nat.SetForegroundWindow(hot.Handle); cm.Show(Cursor.Position); } catch (Exception ex) { Util.Log("showmenu: " + ex); }
    }
    void UpdateTexts() { if (ni == null) return; string k = Util.KeyName(cfg.vk); ni.Text = "EkranÇeviri · " + k + (hotOk ? "" : " (kullanımda!)"); miNow.Text = "Alan seç ve çevir  (" + k + ")"; }
    void SyncTrayLang()
    {
        foreach (ToolStripMenuItem o in miLang.DropDownItems) o.Checked = (string)o.Tag == cfg.target;
        foreach (ToolStripMenuItem o in miSrc.DropDownItems) o.Checked = (string)o.Tag == cfg.src;
    }
    void PostUi(SendOrPostCallback cb)
    {
        try
        {
            if (ui != null) ui.Post(cb, null);
            else if (hot != null && hot.IsHandleCreated) hot.BeginInvoke(cb, new object[] { null });
        }
        catch (Exception ex) { Util.Log("post: " + ex); }
    }
    void Later(bool copyOnce) { Timer t = new Timer(); t.Interval = 350; t.Tick += delegate { t.Stop(); t.Dispose(); Trigger(copyOnce); }; t.Start(); }
    void Quit() { Speak.Stop(); ocr.Stop(); hot.RegEsc(false); Nat.UnregisterHotKey(hot.Handle, 1); if (ni != null) { ni.Visible = false; ni.Dispose(); } Application.Exit(); }
    void FillHist()
    {
        miHist.DropDownItems.Clear(); if (hist.Count == 0) { ToolStripMenuItem e = new ToolStripMenuItem("(henüz çeviri yok)"); e.Enabled = false; miHist.DropDownItems.Add(e); return; }
        foreach (Hist h in hist.AsEnumerable().Reverse().ToList())
        {
            Hist hh = h; string txt = (hh.tr.Length > 0 ? hh.tr : hh.orig).Replace("\n", " "); if (txt.Length > 46) txt = txt.Substring(0, 45) + "…";
            ToolStripMenuItem it = new ToolStripMenuItem(hh.t + "  " + txt); it.ToolTipText = hh.orig; it.Click += delegate { ShowHist(hh); }; miHist.DropDownItems.Add(it);
        }
        miHist.DropDownItems.Add(new ToolStripSeparator()); ToolStripMenuItem clr = new ToolStripMenuItem("Geçmişi temizle"); clr.Click += delegate { hist.Clear(); SaveHist(); }; miHist.DropDownItems.Add(clr);
    }
    void ShowHist(Hist h)
    {
        CloseCard(); Rectangle sb = Screen.FromPoint(Cursor.Position).WorkingArea; Card c = NewCard(); c.ShowLangs = false; c.Anchor(new Rectangle(sb.Left + sb.Width / 2 - 220, sb.Top + sb.Height / 3, 0, 0), sb);
        c.SetContent(Util.LangName(h.src) + " → " + Util.LangName(h.target), h.orig, h.tr, h.target, ""); c.Present();
    }
    Card NewCard()
    {
        Card c = new Card(); card = c;
        c.OnLang = delegate (bool srcChanged)
        {
            cfg.src = c.SrcSel; cfg.target = c.TgtSel; Save(); SyncTrayLang();
            if (busy || card != c || lastCrop == null) return; Work(srcChanged || lastOrig.Length == 0, false);
        };
        c.OnSwap = delegate
        {
            cfg.src = c.SrcSel; cfg.target = c.TgtSel; Save(); SyncTrayLang();
            if (busy || card != c) return;
            if (c.TrText.Length > 0) { lastOrig = c.TrText; lastOcrSrc = c.SrcSel; }
            else lastOcrSrc = c.SrcSel;
            Work(false, false);
        };
        c.OnClose = delegate { if (card == c) { card = null; hot.RegEsc(false); } }; hot.RegEsc(true); return c;
    }
    void CloseCard() { Card c = card; if (c != null) { card = null; hot.RegEsc(false); try { c.Close(); } catch { } } }

    void Trigger(bool copyOnce)
    {
        if (busy || ov != null) return; CloseCard(); Speak.Stop(); bool copyOnly = copyOnce || cfg.copyOnly;
        Util.Log("trigger copyOnly=" + copyOnly);
        Screen sc = Screen.FromPoint(Cursor.Position); Rectangle sb = sc.Bounds;
        Bitmap shot = new Bitmap(sb.Width, sb.Height, PixelFormat.Format32bppRgb); using (Graphics g = Graphics.FromImage(shot)) g.CopyFromScreen(sb.Location, Point.Empty, sb.Size);
        Overlay o = new Overlay(shot, sb, copyOnly); ov = o;
        o.FormClosed += delegate
        {
            ov = null;
            try
            {
                if (o.Done)
                {
                    Rectangle sel = o.Sel;
                    if (sel.Width >= 8 && sel.Height >= 8 && sel.Left >= 0 && sel.Top >= 0 && sel.Right <= shot.Width && sel.Bottom <= shot.Height)
                    {
                        Bitmap crop = shot.Clone(sel, shot.PixelFormat); shot.Dispose(); shot = null;
                        Process_(crop, new Rectangle(sb.Left + sel.Left, sb.Top + sel.Top, sel.Width, sel.Height), sc.WorkingArea, copyOnly);
                    }
                    else { Util.Log("selection too small: " + sel); shot.Dispose(); shot = null; }
                }
                else { shot.Dispose(); shot = null; }
            }
            catch (Exception ex) { Util.Log("overlay close: " + ex); try { if (shot != null) shot.Dispose(); } catch { } }
            try { o.Dispose(); } catch { }
        };
        o.Show();
    }
    void Process_(Bitmap crop, Rectangle abs, Rectangle work, bool copyOnly)
    {
        if (lastCrop != null) { try { lastCrop.Dispose(); } catch { } }
        lastCrop = crop; lastAbs = abs; lastWork = work; lastCopyOnly = copyOnly; lastOrig = ""; lastOcrSrc = "";
        Work(true, true);
    }
    // reocr = read the picture again (new source language); otherwise only translate the text already read (new target language)
    void Work(bool reocr, bool fresh)
    {
        busy = true; Card c = fresh ? NewCard() : card; if (c == null || lastCrop == null) { busy = false; return; }
        c.Loading = true; c.CopyOnlyMode = lastCopyOnly; c.ShowLangs = true; c.SrcSel = cfg.src; c.TgtSel = cfg.target; c.Anchor(lastAbs, lastWork);
        c.SetContent(reocr ? "Okunuyor…" : "Çevriliyor…", "", "", "tr", ""); c.Present();
        string target = cfg.target, srcSel = cfg.src; bool auto = cfg.autoCopy, copyOnly = lastCopyOnly; Bitmap crop = lastCrop; string prevOrig = lastOrig, prevSrc = lastOcrSrc;
        ThreadPool.QueueUserWorkItem(delegate
        {
            string label = "", orig = prevOrig, trn = "", srcCode = prevSrc, err = null; List<string> imgs = null;
            try
            {
                try
                {
                    if (reocr || orig.Length == 0)
                    {
                        imgs = Pipe.Prepare(crop); Dictionary<string, object> r = ocr.Run(imgs.ToArray(), srcSel);
                        if (!(r.ContainsKey("ok") && (bool)r["ok"])) err = "Metin okunamadı: " + (r.ContainsKey("err") ? Convert.ToString(r["err"]) : "");
                        else
                        {
                            string ocrLang = Convert.ToString(r["lang"]); srcCode = ocrLang.Length > 1 ? ocrLang.Split('-')[0] : ocrLang;
                            orig = Util.Flow(Util.Clean(Convert.ToString(r["text"]))); Util.Log("ocr lang=" + ocrLang + " " + (r.ContainsKey("dbg") ? Convert.ToString(r["dbg"]) : "") + " chars=" + orig.Length);
                            if (orig.Trim().Length == 0) err = "Seçilen alanda okunabilir yazı bulunamadı. Kaynak dili değiştirmeyi dene.";
                        }
                    }
                    if (err == null && !copyOnly)
                    {
                        string det, res; string sl = srcSel == "auto" ? "auto" : srcSel;
                        if (Tr.Google(orig, target, sl, out res, out det)) { trn = res; srcCode = det.Length > 0 ? det : (srcSel != "auto" ? srcSel : srcCode); }
                        else if (Tr.MyMemory(orig, srcSel != "auto" ? srcSel : srcCode, target, out res)) { trn = res; if (srcSel != "auto") srcCode = srcSel; }
                        else err = "Çeviri servisine ulaşılamadı (internet var mı?). Okunan yazı: " + orig;
                    }
                }
                catch (Exception ex) { err = "Hata: " + ex.Message; Util.Log("process: " + ex); }
                finally { try { if (imgs != null) foreach (string f in imgs) File.Delete(f); } catch { } }
                PostUi(delegate
                {
                    busy = false; if (card != c || c.IsDisposed) return; c.Loading = false; lastOrig = orig; lastOcrSrc = srcCode;
                    if (err != null) { Util.Log("done err=" + err); c.SetContent("Uyarı", "", err, target, ""); c.Present(); return; }
                    if (copyOnly) { try { Clipboard.SetText(orig); } catch { } c.SrcSel = srcSel; c.DetectedSrc = (srcSel == "auto" && srcCode.Length > 0) ? srcCode : ""; c.SetContent("Kopyalandı · " + Util.LangName(srcCode), "", orig, srcCode.Length > 0 ? srcCode : "en", "copyonly"); c.Present(); Util.Log("done copyonly chars=" + orig.Length); return; }
                    label = Util.LangName(srcCode) + " → " + Util.LangName(target);
                    if (auto) { try { Clipboard.SetText(trn); } catch { } label += "  ·  kopyalandı"; }
                    hist.Add(new Hist { t = DateTime.Now.ToString("HH:mm"), src = srcCode, orig = orig, tr = trn, target = target }); while (hist.Count > 20) hist.RemoveAt(0); SaveHist();
                    c.SrcSel = srcSel; c.TgtSel = target; c.DetectedSrc = (srcSel == "auto" && srcCode.Length > 0) ? srcCode : "";
                    c.SetContent(label, orig, trn, target, ""); c.Present();
                    Util.Log("done " + label + " chars=" + orig.Length);
                });
            }
            catch (Exception ex) { busy = false; Util.Log("process outer: " + ex); }
        });
    }

    public static void ShowCardPreview()
    {
        string outPng = Path.Combine(Util.Dir, "showcard-live.png");
        string outTxt = Path.Combine(Util.Dir, "showcard-out.txt");
        StringBuilder sb = new StringBuilder();
        Card c = new Card();
        Rectangle wa = Screen.PrimaryScreen.WorkingArea;
        c.ShowLangs = true; c.CopyOnlyMode = false; c.SrcSel = "auto"; c.TgtSel = "tr"; c.DetectedSrc = "en";
        string orig = "The weather today is sunny and warm.\nPlease copy this sentence carefully.";
        string tr = "Bugün hava güneşli ve sıcak.\nLütfen bu cümleyi dikkatlice kopyalayın.";
        c.Anchor(new Rectangle(wa.Right - 500, wa.Bottom - 420, 360, 80), wa);
        c.SetContent("İngilizce → Türkçe", orig.Replace("\\n", "\n"), tr.Replace("\\n", "\n"), "tr", "");
        c.Present();
        System.Windows.Forms.Timer t = new System.Windows.Forms.Timer(); t.Interval = 200;
        DateTime t0 = DateTime.Now; DateTime readyAt = DateTime.MaxValue;
        t.Tick += delegate
        {
            try
            {
                if (c.Ready && readyAt == DateTime.MaxValue) { readyAt = DateTime.Now; sb.AppendLine("ready ms=" + (int)(readyAt - t0).TotalMilliseconds); }
                bool painted = c.Ready && (DateTime.Now - readyAt).TotalMilliseconds >= 1500;
                bool timeout = (DateTime.Now - t0).TotalSeconds >= 25;
                if (!painted && !timeout) return;
                t.Stop();
                sb.AppendLine("ready=" + c.Ready + " src=" + c.SrcSel + " tgt=" + c.TgtSel + " det=" + c.DetectedSrc + " size=" + c.Width + "x" + c.Height + " loc=" + c.Location);
                string beforeSrc = c.SrcSel, beforeTgt = c.TgtSel; c.Swap();
                sb.AppendLine("swap " + beforeSrc + "/" + c.DetectedSrc + " => src=" + c.SrcSel + " tgt=" + c.TgtSel);
                // restore languages for the screenshot
                c.SrcSel = "auto"; c.TgtSel = "tr"; c.DetectedSrc = "en";
                c.SetContent("İngilizce → Türkçe", orig.Replace("\\n", "\n"), tr.Replace("\\n", "\n"), "tr", "");
                Application.DoEvents();
                Rectangle rc = c.Bounds;
                if (rc.Width > 0 && rc.Height > 0 && rc.Left > -10000)
                {
                    using (Bitmap lb = new Bitmap(rc.Width, rc.Height))
                    using (Graphics lg = Graphics.FromImage(lb))
                    { lg.CopyFromScreen(rc.Location, Point.Empty, rc.Size); lb.Save(outPng, ImageFormat.Png); }
                    sb.AppendLine("saved " + outPng + " " + rc);
                }
                else sb.AppendLine("bad bounds " + rc);
                File.WriteAllText(outTxt, sb.ToString(), Encoding.UTF8);
                c.Close();
                Application.Exit();
            }
            catch (Exception ex) { try { File.WriteAllText(outTxt, sb.ToString() + "ERR " + ex, Encoding.UTF8); } catch { } try { c.Close(); } catch { } Application.Exit(); }
        };
        t.Start();
        Application.Run();
    }

    // ---------------- self tests (no tray): selftest <img> [tl] = OCR + translate + render; ocrtest <dir> [hint] = OCR every png in a folder
    public static void SelfTest(string[] a)
    {
        bool oct = a[0] == "ocrtest"; string outp = Path.Combine(Util.Dir, oct ? "ocrtest-out.txt" : "selftest-out.txt"); StringBuilder sb = new StringBuilder(); Directory.CreateDirectory(Util.Dir);
        try
        {
            Ocr oc = new Ocr(AppDomain.CurrentDomain.BaseDirectory); Stopwatch sw = Stopwatch.StartNew(); bool st = oc.Start(); sb.AppendLine("ocr worker start=" + st + " langs=" + oc.Langs + " ms=" + sw.ElapsedMilliseconds);
            if (oct)
            {
                string hint = a.Length > 2 ? a[2] : "auto";
                foreach (string f in Directory.GetFiles(a[1], "*.png").OrderBy(x => x))
                {
                    using (Bitmap src = new Bitmap(f))
                    {
                        List<string> imgs = Pipe.Prepare(src);
                        sw.Restart(); Dictionary<string, object> one = oc.Run(new string[] { imgs[0] }, hint); long t1 = sw.ElapsedMilliseconds;
                        sw.Restart(); Dictionary<string, object> all = oc.Run(imgs.ToArray(), hint); long t3 = sw.ElapsedMilliseconds;
                        sb.AppendLine("== " + Path.GetFileName(f) + " " + src.Width + "x" + src.Height);
                        sb.AppendLine("  A-only(" + t1 + "ms) lang=" + (one.ContainsKey("lang") ? one["lang"] : "") + " raw: " + (one.ContainsKey("text") ? Convert.ToString(one["text"]).Replace("\n", " ⏎ ") : "ERR " + one["err"]));
                        sb.AppendLine("  all-variants(" + t3 + "ms) lang=" + (all.ContainsKey("lang") ? all["lang"] : "") + " dbg=" + (all.ContainsKey("dbg") ? all["dbg"] : "") + " raw: " + (all.ContainsKey("text") ? Convert.ToString(all["text"]).Replace("\n", " ⏎ ") : "ERR " + all["err"]));
                        if (all.ContainsKey("text")) sb.AppendLine("  cleaned: " + Util.Flow(Util.Clean(Convert.ToString(all["text"]))).Replace("\n", " ⏎ "));
                        foreach (string x in imgs) File.Delete(x);
                    }
                }
            }
            else
            {
                string img = a.Length > 1 ? a[1] : ""; string tl = a.Length > 2 ? a[2] : "tr";
                // history file encoding roundtrip
                string uni = "ğüşıöçĞÜŞİÖÇ — çeviri → 日本語 العربية Привет ©®°"; List<Hist> hl = new List<Hist>(); hl.Add(new Hist { t = "12:00", src = "tr", orig = uni, tr = uni, target = "tr" });
                string hp = Path.Combine(Util.Dir, "hist-test.json"); File.WriteAllText(hp, Util.Js.Serialize(hl), Encoding.UTF8); List<Hist> back = Util.Js.Deserialize<List<Hist>>(File.ReadAllText(hp, Encoding.UTF8)); File.Delete(hp);
                sb.AppendLine("history utf8 roundtrip ok=" + (back[0].orig == uni && back[0].tr == uni));
                sb.AppendLine("clean('a\uFFFD\u25A1\uE000b ★ ok 50% $9.99 ©') = " + Util.Clean("a\uFFFD\u25A1\uE000b ★ ok 50% $9.99 ©"));
                if (img.Length > 0 && File.Exists(img))
                {
                    using (Bitmap src = new Bitmap(img))
                    {
                        List<string> imgs = Pipe.Prepare(src); sw.Restart(); Dictionary<string, object> r = oc.Run(imgs.ToArray(), "auto"); sb.AppendLine("ocr ms=" + sw.ElapsedMilliseconds + " lang=" + (r.ContainsKey("lang") ? r["lang"] : "") + " ok=" + r["ok"]); foreach (string x in imgs) File.Delete(x);
                        string txt = r.ContainsKey("text") ? Util.Flow(Util.Clean(Convert.ToString(r["text"]))) : ""; sb.AppendLine("text=" + txt.Replace("\n", " ⏎ "));
                        string res, det; sw.Restart(); bool g = Tr.Google(txt, tl, "auto", out res, out det); sb.AppendLine("google ok=" + g + " ms=" + sw.ElapsedMilliseconds + " det=" + det + " -> " + res.Replace("\n", " ⏎ "));
                        string res2, det2; bool g2 = Tr.Google(txt, "de", "en", out res2, out det2); sb.AppendLine("google en->de ok=" + g2 + " -> " + res2.Replace("\n", " ⏎ "));
                        string mm; sw.Restart(); bool m2 = Tr.MyMemory(txt, "en", tl, out mm); sb.AppendLine("mymemory ok=" + m2 + " ms=" + sw.ElapsedMilliseconds + " -> " + mm.Replace("\n", " ⏎ "));
                        // render the card offscreen; new language row + buttons
                        Rectangle scr = Screen.PrimaryScreen.WorkingArea; Card c = new Card(); c.Anchor(new Rectangle(200, 300, 360, 90), scr); int changes = 0; c.OnLang = delegate (bool sc) { changes++; };
                        c.SrcSel = "auto"; c.TgtSel = tl; c.DetectedSrc = det.Length > 0 ? det : "en"; c.SetContent(Util.LangName(det.Length > 0 ? det : "en") + " → " + Util.LangName(tl), txt, g ? res : mm, tl, "");
                        c.Location = new Point(-20000, -20000); c.Show(); c.Location = new Point(-20000, -20000); Application.DoEvents();
                        DateTime wr = DateTime.Now; while (!c.Ready && (DateTime.Now - wr).TotalSeconds < 12) { Application.DoEvents(); Thread.Sleep(40); }
                        sb.AppendLine("webview ready=" + c.Ready + " srcsel=" + c.SrcSel + " detected=" + c.DetectedSrc);
                        string beforeSrc = c.SrcSel, beforeTgt = c.TgtSel, beforeDet = c.DetectedSrc; c.Swap();
                        sb.AppendLine("swap " + beforeSrc + "/" + beforeDet + "→" + beforeTgt + " => src=" + c.SrcSel + " tgt=" + c.TgtSel);
                        c.SrcSel = "auto"; c.TgtSel = tl; c.DetectedSrc = beforeDet; c.SetContent(Util.LangName(c.DetectedSrc) + " → " + Util.LangName(tl), txt, g ? res : mm, tl, ""); Application.DoEvents();
                        if (Environment.GetEnvironmentVariable("EC_LIVE") == "1") { Rectangle wa = Screen.PrimaryScreen.WorkingArea; c.Location = new Point(wa.Right - c.Width - 10, wa.Bottom - c.Height - 10); DateTime t0 = DateTime.Now; while ((DateTime.Now - t0).TotalMilliseconds < 1200) { Application.DoEvents(); Thread.Sleep(20); } Rectangle rc = c.Bounds; using (Bitmap lb = new Bitmap(rc.Width, rc.Height)) { using (Graphics lg = Graphics.FromImage(lb)) lg.CopyFromScreen(rc.Location, Point.Empty, rc.Size); lb.Save(Path.Combine(Util.Dir, "selftest-card-live.png"), ImageFormat.Png); } }
                        c.Dispose();
                    }
                }
                string tts = ""; try { byte[] mp3 = Speak.Download("Merhaba dünya, bu bir deneme.", "tr"); tts = "tts mp3 bytes=" + mp3.Length; } catch (Exception ex) { tts = "tts download failed: " + ex.Message; }
                sb.AppendLine(tts);
            }
            oc.Stop();
        }
        catch (Exception ex) { sb.AppendLine("SELFTEST ERROR " + ex); }
        File.WriteAllText(outp, sb.ToString(), Encoding.UTF8);
    }
}

static class Program
{
    // Widget Paketi (tray controller) owns the single tray icon: EkranCeviri's own tray icon is OFF unless "--tray" is given.
    public static bool ShowTray = false;
    public static void Forward(int cmd)
    {
        try { IntPtr h = Nat.FindWindow(null, HotWin.WinTitle); if (h != IntPtr.Zero && HotWin.CmdMsg != 0) Nat.PostMessage(h, HotWin.CmdMsg, (IntPtr)cmd, IntPtr.Zero); } catch { }
    }
    [STAThread]
    static void Main(string[] a)
    {
        try { if (Nat.SetProcessDpiAwareness(2) != 0) Nat.SetProcessDPIAware(); } catch { try { Nat.SetProcessDPIAware(); } catch { } }
        Harden.Install("EkranCeviri", a);
        ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072 | (SecurityProtocolType)768 | SecurityProtocolType.Tls;
        Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
        if (!WebView2Check.Ok()) return;
        if (a.Length > 0 && (a[0] == "selftest" || a[0] == "ocrtest")) { App.SelfTest(a); return; }
        if (a.Length > 0 && a[0] == "showcard") { App.ShowCardPreview(); return; }
        int cmd = 0;
        foreach (string x in a)
        {
            string l = x.ToLowerInvariant();
            if (l == "--tray" || l == "/tray") Program.ShowTray = true;
            else if (l == "--no-tray" || l == "/no-tray") Program.ShowTray = false;
            else if (l == "--translate") cmd = 1; else if (l == "--copy") cmd = 2; else if (l == "--menu") cmd = 3; else if (l == "--quit") cmd = 4;
        }
        bool created; using (Mutex m = new Mutex(true, "EkranCeviri-single-instance", out created))
        {
            if (!created) { if (cmd != 0) Program.Forward(cmd); return; }
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += delegate (object s, ThreadExceptionEventArgs e) { Util.Log("ui exception: " + e.Exception); };
            AppDomain.CurrentDomain.UnhandledException += delegate (object s, UnhandledExceptionEventArgs e) { Util.Log("fatal: " + e.ExceptionObject); };
            Application.Run(new App());
        }
    }
}
