// PaketState.cs - shared state for Widget Paketi (tray controller). Stored in %LOCALAPPDATA%\WidgetPaketi\state.json
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

class WState
{
    public string mode = "open";          // open | closed (Kapat: gizli/kapalı) | exited (Çıkış: süreç sonlandı, Aç'a kadar kapalı)
    public bool sched = false;            // saat bazlı zamanlama açık mı
    public int from = 8;                  // açılış saati (0-23)
    public int to = 23;                   // kapanış saati (0-23)
    public string changed = "";           // son kullanıcı/zamanlama değişikliği (ISO)
}

class PaketState
{
    public int v = 1;
    public bool startup = true;           // bilgi amaçlı (gerçek kayıt HKCU Run)
    public Dictionary<string, WState> widgets = new Dictionary<string, WState>();
    public Dictionary<string, bool> schedInside = new Dictionary<string, bool>(); // zamanlamanın son değerlendirdiği "içeride mi"

    public static string Dir { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WidgetPaketi"); } }
    public static string File_ { get { return Path.Combine(Dir, "state.json"); } }

    public static readonly string[] Ids = { "HizliBaslatici", "WindyWidget", "GuvenlikWidget", "SistemWidget", "AgWidget", "EkranCeviri" };
    public static readonly string[] Names = { "Hızlı Başlatıcı", "Windy", "Güvenlik ve Depolama", "Sistem", "Ağ", "Ekran Çevirisi" };

    static readonly object ioLock = new object();

    public static PaketState Load()
    {
        PaketState s = null;
        lock (ioLock)
        {
            try
            {
                if (File.Exists(File_))
                {
                    JavaScriptSerializer js = new JavaScriptSerializer();
                    s = js.Deserialize<PaketState>(File.ReadAllText(File_, Encoding.UTF8));
                }
            }
            catch { s = null; }
        }
        if (s == null) s = new PaketState();
        if (s.widgets == null) s.widgets = new Dictionary<string, WState>();
        if (s.schedInside == null) s.schedInside = new Dictionary<string, bool>();
        foreach (string id in Ids) if (!s.widgets.ContainsKey(id) || s.widgets[id] == null) s.widgets[id] = new WState();
        foreach (string id in Ids)
        {
            WState w = s.widgets[id];
            if (w.mode != "open" && w.mode != "closed" && w.mode != "exited") w.mode = "open";
            if (w.from < 0 || w.from > 23) w.from = 8;
            if (w.to < 0 || w.to > 23) w.to = 23;
        }
        return s;
    }

    public void Save()
    {
        lock (ioLock)
        {
            try
            {
                Directory.CreateDirectory(Dir);
                JavaScriptSerializer js = new JavaScriptSerializer();
                string json = Pretty(js.Serialize(this));
                string tmp = File_ + ".tmp";
                File.WriteAllText(tmp, json, new UTF8Encoding(false));
                if (File.Exists(File_)) File.Replace(tmp, File_, null); else File.Move(tmp, File_);
            }
            catch { }
        }
    }

    // tiny JSON pretty printer (keeps Turkish chars as-is)
    public static string Pretty(string j)
    {
        StringBuilder sb = new StringBuilder(); bool instr = false; int ind = 0;
        for (int i = 0; i < j.Length; i++)
        {
            char c = j[i];
            if (c == '"' && (i == 0 || j[i - 1] != '\\')) instr = !instr;
            if (instr) { sb.Append(c); continue; }
            if (c == '{' || c == '[') { sb.Append(c); ind++; sb.Append('\n'); sb.Append(' ', ind * 2); }
            else if (c == '}' || c == ']') { ind--; sb.Append('\n'); sb.Append(' ', ind * 2); sb.Append(c); }
            else if (c == ',') { sb.Append(c); sb.Append('\n'); sb.Append(' ', ind * 2); }
            else if (c == ':') sb.Append(": ");
            else sb.Append(c);
        }
        return sb.ToString();
    }

    // Is "hour" inside [from, to)? from==to => whole day. from>to => overnight window (e.g. 22 -> 06)
    public static bool InWindow(int hour, int from, int to)
    {
        if (from == to) return true;
        if (from < to) return hour >= from && hour < to;
        return hour >= from || hour < to;
    }

    // Apply the hour-based schedule. Returns true if any mode changed.
    // startup=true: apply the current window fully (a "closed" widget is opened if inside its window, never an "exited" one).
    // hourly: only act on window EDGES (entering -> open unless exited; leaving -> close if open).
    public bool ApplySchedule(DateTime now, bool startup, Action<string> log)
    {
        bool changed = false;
        foreach (string id in Ids)
        {
            WState w = widgets[id];
            if (!w.sched) { schedInside.Remove(id); continue; }
            bool inside = InWindow(now.Hour, w.from, w.to);
            bool had, prev = false; had = schedInside.TryGetValue(id, out prev);
            schedInside[id] = inside;
            string before = w.mode;
            if (startup || !had)
            {
                if (inside) { if (w.mode == "closed") w.mode = "open"; }
                else { if (w.mode == "open") w.mode = "closed"; }
            }
            else if (inside && !prev) { if (w.mode == "closed") w.mode = "open"; }
            else if (!inside && prev) { if (w.mode == "open") w.mode = "closed"; }
            if (before != w.mode)
            {
                changed = true;
                if (log != null) log("zamanlama " + id + ": " + before + " -> " + w.mode + " (saat " + now.Hour + ", pencere " + w.from + "-" + w.to + ")");
            }
        }
        return changed;
    }
}
