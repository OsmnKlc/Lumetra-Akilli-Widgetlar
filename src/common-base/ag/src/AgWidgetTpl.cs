// Ağ Widget v5: router (classic userRpm firmware) client + per-device speed / limit.
// Rules: one login attempt per user action, never retried after a rejection; only whitelisted pages are touched.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Net.NetworkInformation;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

class TplCreds { public string user = "admin", pass = "", host = "192.168.0.1"; }

class FormField { public string tag = "input", name = "", type = "text", value = ""; public bool on; }

class TpForm
{
    public List<FormField> fields = new List<FormField>();
    static Dictionary<string, string> Attrs(string s)
    {
        Dictionary<string, string> d = new Dictionary<string, string>();
        foreach (Match m in Regex.Matches(s, "([A-Za-z_\\-]+)\\s*=\\s*(?:\"([^\"]*)\"|'([^']*)'|([^\\s>\"']+))"))
            d[m.Groups[1].Value.ToLowerInvariant()] = m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Success ? m.Groups[3].Value : m.Groups[4].Value;
        return d;
    }
    public static TpForm Parse(string html)
    {
        TpForm f = new TpForm(); if (html == null) return f;
        html = html.Replace("\\\"", "\"").Replace("\\'", "'");
        foreach (Match m in Regex.Matches(html, "<input\\b([^>]*)>", RegexOptions.IgnoreCase | RegexOptions.Singleline))
        {
            string a = m.Groups[1].Value; Dictionary<string, string> at = Attrs(a); string n; if (!at.TryGetValue("name", out n) || n.Length == 0) continue;
            FormField x = new FormField(); x.name = n; at.TryGetValue("type", out x.type); x.type = (x.type ?? "text").ToLowerInvariant(); at.TryGetValue("value", out x.value); x.value = x.value ?? "";
            x.on = Regex.IsMatch(a, "\\bchecked\\b", RegexOptions.IgnoreCase); f.fields.Add(x);
        }
        foreach (Match m in Regex.Matches(html, "<select\\b([^>]*)>(.*?)</select>", RegexOptions.IgnoreCase | RegexOptions.Singleline))
        {
            Dictionary<string, string> at = Attrs(m.Groups[1].Value); string n; if (!at.TryGetValue("name", out n) || n.Length == 0) continue;
            FormField x = new FormField(); x.tag = "select"; x.type = "select"; x.name = n; string first = null, sel = null;
            foreach (Match o in Regex.Matches(m.Groups[2].Value, "<option\\b([^>]*)>", RegexOptions.IgnoreCase))
            { Dictionary<string, string> oa = Attrs(o.Groups[1].Value); string v; oa.TryGetValue("value", out v); v = v ?? ""; if (first == null) first = v; if (Regex.IsMatch(o.Groups[1].Value, "\\bselected\\b", RegexOptions.IgnoreCase)) sel = v; }
            x.value = sel ?? first ?? ""; f.fields.Add(x);
        }
        return f;
    }
    public string Names() { return string.Join(", ", fields.Select(x => x.name + ":" + x.type)); }
    public FormField Find(string typeRx, string nameRx) { return fields.FirstOrDefault(x => Regex.IsMatch(x.type, typeRx) && Regex.IsMatch(x.name, nameRx, RegexOptions.IgnoreCase)); }
    public List<FormField> Texts() { return fields.Where(x => x.type == "text" || x.type == "number").ToList(); }
    // query string the browser would send; over[name]="" removes a checkbox, any other value replaces the field's value
    public string Build(Dictionary<string, string> over, string submitRx, out string firstEmpty)
    {
        firstEmpty = null; List<string> parts = new List<string>(); string subN = null, subV = null;
        foreach (FormField x in fields)
        {
            if (x.type == "submit" || x.type == "button" || x.type == "image" || x.type == "reset") { if (subN == null && Regex.IsMatch(x.name + " " + x.value, submitRx, RegexOptions.IgnoreCase)) { subN = x.name; subV = x.value; } continue; }
            string v; bool has = over != null && over.TryGetValue(x.name, out v);
            v = has ? over[x.name] : x.value;
            if (x.type == "checkbox" || x.type == "radio") { bool include = has ? v.Length > 0 : x.on; if (!include) continue; if (v.Length == 0 || (!has && x.value.Length == 0)) v = x.value.Length > 0 ? x.value : "1"; }
            else if (v.Length == 0 && firstEmpty == null && x.type != "hidden") firstEmpty = x.name;
            parts.Add(Uri.EscapeDataString(x.name) + "=" + Uri.EscapeDataString(v));
        }
        if (subN == null) { subN = "Save"; subV = "Save"; }
        parts.Add(Uri.EscapeDataString(subN) + "=" + Uri.EscapeDataString(subV));
        return string.Join("&", parts);
    }
}

class RouterApi
{
    public string Host, User, Pass, Session; public bool AuthFailed, Locked, OtherAdmin; public string LastError = "";
    public DateTime NextTry = DateTime.MinValue; bool useMd5 = true;
    public static bool Audit;   // test-only read-only audit: allows plain GETs (no query) of a fixed list of status/settings pages
    public static bool FixWrite; // test-only: allow the four approved fix pages, including save queries
    static readonly Regex FixRx = new Regex("^(WpsCfgRpm|UpnpCfgRpm|WlanNetworkRpm|DateTimeCfgRpm)\\.htm(\\?|$)");
    static readonly Regex AuditRx = new Regex("^(MenuRpm|OperationModeRpm|WorkModeRpm|ApModeRpm|SysModeRpm|StatusRpm|NetworkCfgRpm|WanCfgRpm|WanDynamicIpCfgRpm|WanStaticIpCfgRpm|WanPPPoECfgRpm|MacCloneCfgRpm|WlanNetworkRpm|WlanSecurityRpm|WlanAdvRpm|WlanMacFilterRpm|WlanStationRpm|WpsCfgRpm|WpsRpm|LanDhcpServerRpm|UPnPCfgRpm|UpnpCfgRpm|ManageControlRpm|DateTimeCfgRpm|SoftwareUpgradeRpm|VirtualServerRpm|SpecialAppRpm|DMZRpm|FireWallCfgRpm|SecurityCfgRpm|BasicSecurityRpm|DdnsAddRpm|DynamicDnsCfgRpm|StaticRouteTableRpm|SysLogRpm|AssignedIpAddrListRpm|FixMapCfgRpm|GuestNetWirelessCfgRpm|WlanGuestNetRpm|IpMacBindRpm|AccessCtrlAccessRulesRpm|AccessCtrlHostsListsRpm|LocalManageControlRpm|ParentCtrlRpm|WlanSsidRpm|WlanWdsRpm|WlanStatusRpm|DiagnosticRpm|LanArpBindingListRpm|IPv6Rpm)\\.htm$");
    static readonly Regex Allowed = new Regex("^(LoginRpm|LogoutRpm|StatusRpm|SystemStatisticRpm|QoSCfgRpm|QoSRuleListRpm|QoSRuleCfgRpm|FixMapCfgRpm|AssignedIpAddrListRpm|GuestNetWirelessCfgRpm)\\.htm(\\?|$)");
    public RouterApi(string host, string user, string pass) { Host = host; User = user; Pass = pass; }
    public static string Md5Hex(string s) { using (MD5 m = MD5.Create()) return BitConverter.ToString(m.ComputeHash(Encoding.GetEncoding(28591).GetBytes(s))).Replace("-", "").ToLowerInvariant(); }
    public static string CookieFor(string user, string pass, bool md5) { string tok = Convert.ToBase64String(Encoding.ASCII.GetBytes(user + ":" + (md5 ? Md5Hex(pass) : pass))); return "Authorization=Basic%20" + tok.Replace("=", "%3D"); }
    string Http(string path, string cookie, string referer, int timeoutMs, out int status)
    {
        HttpWebRequest r = (HttpWebRequest)WebRequest.Create("http://" + Host + path);
        r.Method = "GET"; r.Timeout = timeoutMs; r.ReadWriteTimeout = timeoutMs; r.Proxy = null; r.KeepAlive = false; r.AllowAutoRedirect = false;
        r.UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AgWidget"; if (referer != null) r.Referer = referer; if (cookie != null) r.Headers["Cookie"] = cookie;
        HttpWebResponse resp; try { resp = (HttpWebResponse)r.GetResponse(); } catch (WebException ex) { resp = ex.Response as HttpWebResponse; if (resp == null) throw; }
        using (resp) { status = (int)resp.StatusCode; using (StreamReader sr = new StreamReader(resp.GetResponseStream(), Encoding.GetEncoding(28591))) return sr.ReadToEnd(); }
    }
    // login page state without logging in: [0] 3=fresh 2=wrong password 1=locked 0=another admin is logged in, [1]=1 means the password is sent as MD5
    public static bool ParseState(string body, out int code, out bool md5)
    {
        code = -1; md5 = true; Match m = Regex.Match(body ?? "", "httpAutErrorArray\\s*=\\s*new\\s+Array\\(\\s*(\\d+)\\s*,\\s*(\\d+)");
        if (!m.Success) return false; code = int.Parse(m.Groups[1].Value); md5 = m.Groups[2].Value == "1"; return true;
    }
    public bool Login()
    {
        LastError = ""; Session = null; AuthFailed = false; Locked = false; OtherAdmin = false; int st, code; bool md5;
        string pre; try { pre = Http("/", null, null, 5000, out st); } catch (Exception) { LastError = "Router'a ulaşılamadı (" + Host + ")"; NextTry = DateTime.Now.AddSeconds(60); return false; }
        if (!ParseState(pre, out code, out md5)) { LastError = "Bu adres klasik Router girişi değil (" + Host + ")"; NextTry = DateTime.Now.AddMinutes(5); return false; }
        if (code == 1) { Locked = true; LastError = "Router 10 hatalı denemeden sonra kilitli, 2 saat bekle"; NextTry = DateTime.Now.AddMinutes(30); return false; }
        if (code == 0) { OtherAdmin = true; LastError = "Router'a başka bir oturum açık (tarayıcıda Router sayfası açık olabilir)"; NextTry = DateTime.Now.AddMinutes(3); return false; }
        useMd5 = md5; string body;
        try { body = Http("/userRpm/LoginRpm.htm?Save=Save", CookieFor(User, Pass, useMd5), "http://" + Host + "/", 8000, out st); }
        catch (Exception) { LastError = "Router yanıt vermedi"; NextTry = DateTime.Now.AddSeconds(60); return false; }
        Match m = Regex.Match(body, "/([A-Za-z0-9]{8,40})/userRpm/Index\\.htm");
        if (m.Success) { Session = m.Groups[1].Value; return true; }
        int c2; bool m2; ParseState(body, out c2, out m2);
        if (c2 == 2) { AuthFailed = true; LastError = "Kullanıcı adı veya şifre yanlış"; }
        else if (c2 == 1) { Locked = true; LastError = "Router 10 hatalı denemeden sonra kilitlendi, 2 saat bekle"; }
        else if (c2 == 0) { OtherAdmin = true; LastError = "Router'a başka bir oturum açık"; }
        else LastError = "Router girişi anlaşılamadı";
        NextTry = DateTime.Now.AddMinutes(c2 == 2 ? 60 : 5); return false;
    }
    public string Get(string pageAndQuery)
    {
        if (Session == null) return null;
        if (!Allowed.IsMatch(pageAndQuery) && !(Audit && AuditRx.IsMatch(pageAndQuery)) && !(FixWrite && FixRx.IsMatch(pageAndQuery))) throw new InvalidOperationException("sayfa izinli değil: " + pageAndQuery);
        int st; string body; int to = FixWrite ? 20000 : 8000;
        try { body = Http("/" + Session + "/userRpm/" + pageAndQuery, CookieFor(User, Pass, useMd5), "http://" + Host + "/" + Session + "/userRpm/MenuRpm.htm", to, out st); }
        catch (Exception) { LastError = "Router yanıt vermedi"; return null; }
        if (st == 401 || body.IndexOf("httpAutErrorArray", StringComparison.Ordinal) >= 0 || body.IndexOf("no authority", StringComparison.OrdinalIgnoreCase) >= 0) { Session = null; LastError = "Oturum düştü"; NextTry = DateTime.Now.AddSeconds(20); return null; }
        return body;
    }
    public void Logout() { try { if (Session != null) { int st; Http("/" + Session + "/userRpm/LogoutRpm.htm", CookieFor(User, Pass, useMd5), "http://" + Host + "/", 2500, out st); } } catch { } Session = null; }
}

partial class WidgetForm
{
    RouterApi tpl; readonly object tplLock = new object(); string tplState = "off", tplErr = ""; DateTime tplPauseUntil = DateTime.MinValue, lastTplPoll = DateTime.MinValue, tplLastUse = DateTime.MinValue, lastTplRules = DateTime.MinValue;
    Dictionary<string, long> tplPrev = new Dictionary<string, long>(); Dictionary<string, DateTime> tplPrevAt = new Dictionary<string, DateTime>(); Dictionary<string, double> tplRate = new Dictionary<string, double>();
    HashSet<string> tplLimitedIps = new HashSet<string>(); bool tplStatsOff, tplAskWan, tplBusy; int tplRuleCount; Dictionary<string, object> tplGuest;
    static readonly byte[] TplEntropy = Encoding.UTF8.GetBytes("AgWidget-router-v1");
    string TplPath { get { return Path.Combine(baseDir, "router.dat"); } }
    TplCreds ReadTpl()
    {
        try { if (!File.Exists(TplPath)) return null; return js.Deserialize<TplCreds>(Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(TplPath), TplEntropy, DataProtectionScope.CurrentUser))); } catch { return null; }
    }
    void SaveTpl(TplCreds c) { File.WriteAllBytes(TplPath, ProtectedData.Protect(Encoding.UTF8.GetBytes(js.Serialize(c)), TplEntropy, DataProtectionScope.CurrentUser)); }
    string TplHost() { TplCreds c = ReadTpl(); return c != null && c.host.Length > 0 ? c.host : "192.168.0.1"; }
    string TplPrefix() { string h = TplHost(); int d = h.LastIndexOf('.'); return d > 0 ? h.Substring(0, d + 1) : "192.168.0."; }
    // access point mode: the Router sits in the modem's own subnet, so it routes nothing (no NAT, no DHCP, no rate limits)
    bool TplAp() { string mh = ModemHost() ?? "192.168.1.1"; int d = mh.LastIndexOf('.'); return d > 0 && TplPrefix() == mh.Substring(0, d + 1); }
    static bool GoodChars(string s) { return Regex.IsMatch(s ?? "", "^[\\x21-\\x7e]{1,15}$"); }

    void TplLogin(string json)
    {
        Dictionary<string, object> r = new Dictionary<string, object>();
        try
        {
            Dictionary<string, object> o = js.Deserialize<Dictionary<string, object>>(json); TplCreds saved = ReadTpl();
            TplCreds c = new TplCreds(); c.user = Convert.ToString(o["user"]).Trim(); c.pass = Convert.ToString(o["pass"]); c.host = Convert.ToString(o["host"]).Trim().Replace("http://", "").TrimEnd('/');
            if (c.host.Length == 0) c.host = "192.168.0.1";
            if (string.IsNullOrEmpty(c.pass) && saved != null && !prefs.tplBad) c.pass = saved.pass;
            if (!Regex.IsMatch(c.host, "^[A-Za-z0-9.\\-]+$")) { r["ok"] = false; r["msg"] = "Router adresi geçersiz."; Post("tpllogin:" + js.Serialize(r)); return; }
            if (string.IsNullOrEmpty(c.pass)) { r["ok"] = false; r["msg"] = prefs.tplBad ? "Kayıtlı şifre reddedilmişti, yeni şifreyi yaz." : "Şifre gerekli."; Post("tpllogin:" + js.Serialize(r)); return; }
            if (!GoodChars(c.user) || !GoodChars(c.pass)) { r["ok"] = false; r["msg"] = "Router 1–15 karakter, boşluksuz ister. Hiçbir deneme yapılmadı."; Post("tpllogin:" + js.Serialize(r)); return; }
            bool ok; string err;
            lock (tplLock)
            {
                if (tpl != null) { try { tpl.Logout(); } catch { } }
                tpl = new RouterApi(c.host, c.user, c.pass); tplBusy = true; PushInfo(true);
                ok = tpl.Login(); err = tpl.LastError;   // exactly one attempt
                if (ok) { SaveTpl(c); prefs.tplBad = false; SavePrefs(); tplState = "ok"; tplErr = ""; tplPauseUntil = DateTime.MinValue; lastTplPoll = DateTime.MinValue; lastTplRules = DateTime.MinValue; }
                else { if (tpl.AuthFailed) { prefs.tplBad = true; SavePrefs(); tplState = "bad"; } tplErr = err; }
                tplBusy = false;
            }
            r["ok"] = ok;
            r["msg"] = ok ? "Bağlandı. Şifre bu bilgisayarda şifreli kaydedildi." : err + (tpl.AuthFailed ? ". Tekrar denemedim: router 10 hatalı denemede 2 saat kilitlenir." : "");
            Post("tpllogin:" + js.Serialize(r));
            if (ok) { devWanted = true; Bg(TplProbe); }
        }
        catch (Exception ex) { r["ok"] = false; r["msg"] = "Hata: " + ex.Message; Post("tpllogin:" + js.Serialize(r)); }
        tplBusy = false; PushInfo(true);
    }

    bool TplEnsure(bool force)   // caller holds tplLock; logs in at most once, only if nothing has been rejected
    {
        TplCreds c = ReadTpl(); if (c == null) { tplState = "off"; return false; }
        if (tpl == null) tpl = new RouterApi(c.host, c.user, c.pass);
        if (tpl.Session != null) return true;
        if (prefs.tplBad || tpl.AuthFailed || tpl.Locked) { tplState = "bad"; return false; }
        if (DateTime.Now < tpl.NextTry) { tplState = tpl.OtherAdmin ? "busy" : "wait"; return false; }
        if (!Gateway_IsLan()) { tplState = "wait"; tplErr = "Router ağında değilsin"; tpl.NextTry = DateTime.Now.AddSeconds(30); return false; }
        bool ok = tpl.Login();
        if (ok) { tplState = "ok"; tplErr = ""; return true; }
        tplErr = tpl.LastError; if (tpl.AuthFailed) { prefs.tplBad = true; SavePrefs(); tplState = "bad"; } else tplState = tpl.OtherAdmin ? "busy" : "wait"; return false;
    }
    bool Gateway_IsLan() { string ip = null; try { NetworkInterface n = Primary(); IPAddress m; if (n != null) { IPAddress a = LocalIp(n, out m); if (a != null) ip = a.ToString(); } } catch { } return ip != null && ip.StartsWith(TplPrefix()); }

    void TplTick()
    {
        if (!File.Exists(TplPath)) { if (tplState != "off") { tplState = "off"; } return; }
        DateTime now = DateTime.Now; bool want = prefs.expanded && prefs.tab == "dev" && !anyGame;
        if (TplAp()) { if (tpl != null && tpl.Session != null && !tplBusy) { lock (tplLock) { tpl.Logout(); } } if (tplState != "ap") { tplState = "ap"; ApplyDevFlags(); PushInfo(false); } return; }
        if (want) tplLastUse = now;
        if (tpl != null && tpl.Session != null && !want && now - tplLastUse > TimeSpan.FromMinutes(2)) { lock (tplLock) { tpl.Logout(); } tplState = "idle"; PushInfo(false); return; }
        if (!want) return;
        if (now < tplPauseUntil) { tplState = "paused"; return; }
        if (now - lastTplPoll < TimeSpan.FromSeconds(6) || tplBusy) return;
        lastTplPoll = now; TplPoll();
    }

    static Dictionary<string, long> ParseStats(string html)
    {
        Dictionary<string, long> res = new Dictionary<string, long>(); List<string> t = ArrayTokens(html);
        for (int i = 0; i + 3 < t.Count; i++)
        {
            if (!Regex.IsMatch(t[i], "^\\d{1,3}(\\.\\d{1,3}){3}$") || !Regex.IsMatch(t[i + 1], "^([0-9A-Fa-f]{2}[-:]){5}[0-9A-Fa-f]{2}$")) continue;
            long b; if (long.TryParse(t[i + 3], out b)) res[NormMac(t[i + 1])] = b;
        }
        return res;
    }
    static List<string> ArrayTokens(string html)
    {
        List<string> res = new List<string>(); if (html == null) return res;
        foreach (Match m in Regex.Matches(html, "var\\s+\\w+\\s*=\\s*new\\s+Array\\s*\\((.*?)\\)\\s*;", RegexOptions.Singleline | RegexOptions.IgnoreCase))
            foreach (Match t in Regex.Matches(m.Groups[1].Value, "\"((?:[^\"\\\\]|\\\\.)*)\"|'([^']*)'|(-?[0-9A-Za-z_.:\\-]+)"))
                res.Add(t.Groups[1].Success ? t.Groups[1].Value : t.Groups[2].Success ? t.Groups[2].Value : t.Groups[3].Value);
        return res;
    }

    void TplPoll()
    {
        lock (tplLock)
        {
            if (!TplEnsure(false)) return;
            string html = tpl.Get("SystemStatisticRpm.htm?interval=10&autoRefresh=0&sortType=3&Num_per_page=100&Goto_page=1");
            if (html == null) { tplErr = tpl.LastError; tplState = tpl.Session == null ? "wait" : "err"; return; }
            Dictionary<string, long> cur = ParseStats(html); DateTime now = DateTime.Now;
            foreach (KeyValuePair<string, long> kv in cur)
            {
                long pb; DateTime pt;
                if (tplPrev.TryGetValue(kv.Key, out pb) && tplPrevAt.TryGetValue(kv.Key, out pt))
                {
                    double dt = (now - pt).TotalSeconds;
                    if (dt >= 1 && kv.Value >= pb) { double nr = (kv.Value - pb) * 8.0 / dt, old; tplRate[kv.Key] = tplRate.TryGetValue(kv.Key, out old) ? old * 0.4 + nr * 0.6 : nr; }
                }
                tplPrev[kv.Key] = kv.Value; tplPrevAt[kv.Key] = now;
            }
            { List<string> sp = ArrayNamed(html, "StatRulePara"); tplStatsOff = sp.Count > 0 && sp[0] == "0"; }
            tplState = "ok"; tplErr = "";
            if (DateTime.Now - lastTplRules > TimeSpan.FromSeconds(60)) { lastTplRules = DateTime.Now; TplReadRules(); TplReadGuest(); }
        }
        ApplyDevFlags(); PushInfo(false);
    }
    static List<string> ArrayNamed(string html, string name)
    {
        List<string> res = new List<string>(); if (html == null) return res;
        Match m = Regex.Match(html, "var\\s+" + name + "\\s*=\\s*new\\s+Array\\s*\\((.*?)\\)\\s*;", RegexOptions.Singleline | RegexOptions.IgnoreCase); if (!m.Success) return res;
        foreach (Match t in Regex.Matches(m.Groups[1].Value, "\"((?:[^\"\\\\]|\\\\.)*)\"|'([^']*)'|(-?[0-9A-Za-z_.:\\-]+)"))
            res.Add(t.Groups[1].Success ? t.Groups[1].Value : t.Groups[2].Success ? t.Groups[2].Value : t.Groups[3].Value);
        if (res.Count >= 2) res.RemoveRange(res.Count - 2, 2);   // trailing "0,0" end marker
        return res;
    }
    // rule rows: id, "ip - ip", ... (stride from QoSRuleListParam[3], default 8)
    List<string[]> RuleRows(string html, out int page)
    {
        List<string> a = ArrayNamed(html, "QoSRuleListArray"), pr = ArrayNamed(html, "QoSRuleListParam"); int stride = 8, pg = 1; page = 1;
        if (pr.Count > 3) { int.TryParse(pr[3], out stride); if (stride < 2) stride = 8; } if (pr.Count > 0 && int.TryParse(pr[0], out pg)) page = pg;
        List<string[]> rows = new List<string[]>();
        for (int r = 0; r + 1 < a.Count; r += stride)
        { Match m = Regex.Match(a[r + 1], "^(\\d+\\.\\d+\\.\\d+\\.\\d+)(?:\\s*-\\s*(\\d+\\.\\d+\\.\\d+\\.\\d+))?$"); rows.Add(new string[] { a[r], m.Success ? m.Groups[1].Value : a[r + 1], m.Success ? (m.Groups[2].Success ? m.Groups[2].Value : m.Groups[1].Value) : a[r + 1] }); }
        return rows;
    }
    void TplReadRules()
    {
        string html = tpl.Get("QoSRuleListRpm.htm"); if (html == null) return; int pg;
        List<string[]> rows = RuleRows(html, out pg);
        tplLimitedIps = new HashSet<string>(rows.Where(x => x[1] == x[2]).Select(x => x[1])); tplRuleCount = rows.Count;
    }
    void TplReadGuest()
    {
        tplGuest = null; string html = tpl.Get("GuestNetWirelessCfgRpm.htm"); if (html == null) return;
        TpForm f = TpForm.Parse(html); FormField bw = f.Find("checkbox", "band|bw|qos|limit|ctrl"); if (bw == null) return;
        FormField en = f.fields.FirstOrDefault(x => x.type == "checkbox" && x != bw && Regex.IsMatch(x.name, "enable|guest|gn|wlan", RegexOptions.IgnoreCase)); if (en == null || !en.on) return;
        Dictionary<string, object> g = new Dictionary<string, object>(); g["limit"] = bw.on ? Math.Max(1, prefs.tplGuestKbps) : 0; tplGuest = g;
    }

    // names only (never values) of every form this feature will write, so field mapping can be checked after the first real login
    void TplProbe()
    {
        try
        {
            StringBuilder sb = new StringBuilder("Router form probe " + DateTime.Now.ToString("s") + " (names/types only)\r\n");
            lock (tplLock)
            {
                foreach (string p in new string[] { "QoSCfgRpm.htm", "QoSRuleListRpm.htm", "QoSRuleCfgRpm.htm?Add=Add&Page=1", "FixMapCfgRpm.htm", "FixMapCfgRpm.htm?Add=Add&Page=1", "SystemStatisticRpm.htm", "GuestNetWirelessCfgRpm.htm" })
                {
                    string h = tpl == null ? null : tpl.Get(p); if (h == null) { sb.Append(p + ": (okunamadı)\r\n"); continue; }
                    TpForm f = TpForm.Parse(h); sb.Append(p + ": " + f.Names() + "\r\n");
                    sb.Append("   arrays=" + Regex.Matches(h, "var\\s+(\\w+)\\s*=\\s*new\\s+Array").Cast<Match>().Select(m => m.Groups[1].Value).Aggregate("", (a, b) => a + b + ",") + " delParam=" + Regex.Match(h, "\\?(Del[A-Za-z_]*)=").Groups[1].Value + "\r\n");
                }
            }
            File.WriteAllText(Path.Combine(baseDir, "router-probe.txt"), sb.ToString());
        }
        catch (Exception ex) { LogErr("tplprobe", ex); }
    }

    // ------------------------------------------------ limits
    string DevIp(string mac) { lock (devs) { Dictionary<string, object> d = devs.FirstOrDefault(x => Convert.ToString(x["mac"]) == mac); return d == null ? null : Convert.ToString(d["ip"]); } }
    bool TplWan(out int down, out int up)
    {
        down = prefs.tplDown; up = prefs.tplUp;
        if (down > 0 && up > 0) return true;
        lock (hist) { if (hist.tests.Count > 0) { Dictionary<string, object> t = hist.tests[0]; try { double d = Convert.ToDouble(t["d"]), u = Convert.ToDouble(t["u"]); down = (int)Math.Min(100000, d * 950); up = (int)Math.Min(100000, u * 950); } catch { } } }
        return down > 0 && up > 0;
    }
    static string Fld(TpForm f, string rx) { FormField x = f.Texts().FirstOrDefault(y => Regex.IsMatch(y.name, rx, RegexOptions.IgnoreCase)); return x == null ? null : x.name; }
    string TplEnsureBandwidth()   // null = ok; "ASKWAN" = needs line speed; else error
    {
        string html = tpl.Get("QoSCfgRpm.htm"); if (html == null) return "QoS sayfası okunamadı";
        List<string> p = ArrayNamed(html, "QoSCfgPara"); if (p.Count < 6 || !html.Contains("name=\"QoSCtrl\"")) return "Bant genişliği sayfası tanınmadı";
        long uv, dv; long.TryParse(p[1], out uv); long.TryParse(p[2], out dv);
        if (p[0] == "1" && uv >= 5000 && dv >= 5000) return null;
        int wd, wu; if (!TplWan(out wd, out wu)) return "ASKWAN";
        string wt = p[5] == "0" ? "0" : "1";
        if (tpl.Get("QoSCfgRpm.htm?QoSCtrl=1&userWanType=" + wt + "&up_bandWidth=" + wu + "&down_bandWidth=" + wd + "&Save=Save") == null) return "Bant genişliği kaydedilemedi";
        List<string> c = ArrayNamed(tpl.Get("QoSCfgRpm.htm"), "QoSCfgPara"); if (c.Count < 3 || c[0] != "1" || c[1] != wu.ToString()) return "Bant genişliği ayarı doğrulanamadı";
        return null;
    }
    static bool IsMacTok(string t) { return Regex.IsMatch(t, "^([0-9A-Fa-f]{2}[-:]){5}[0-9A-Fa-f]{2}$"); }
    string TplEnsureReservation(string mac, string ip)
    {
        string html = tpl.Get("FixMapCfgRpm.htm"); if (html == null) return "Adres rezervasyon sayfası okunamadı";
        List<string> t = ArrayNamed(html, "dhcpList"); if (!html.Contains("DHCPStaticPara")) return "Rezervasyon sayfası tanınmadı";
        for (int i = 0; i + 1 < t.Count; i += 3)
        {
            if (IsMacTok(t[i]) && NormMac(t[i]) == mac) return t[i + 1] == ip ? null : "Bu cihaz router'da başka IP'ye (" + t[i + 1] + ") rezerve";
            if (t[i + 1] == ip && IsMacTok(t[i]) && NormMac(t[i]) != mac) return "Bu IP başka bir cihaza rezerve";
        }
        if (tpl.Get("FixMapCfgRpm.htm?Mac=" + mac + "&Ip=" + ip + "&State=1&Changed=0&SelIndex=0&Page=1&Save=Save") == null) return "Rezervasyon kaydedilemedi";
        List<string> c = ArrayNamed(tpl.Get("FixMapCfgRpm.htm"), "dhcpList"); bool ok = false; for (int i = 0; i + 1 < c.Count; i += 3) if (IsMacTok(c[i]) && NormMac(c[i]) == mac && c[i + 1] == ip) ok = true;
        if (!ok) return "Rezervasyon doğrulanamadı";
        if (!prefs.tplResv.Contains(mac)) { prefs.tplResv.Add(mac); SavePrefs(); }
        return null;
    }
    string TplRemoveReservation(string mac)   // only reservations this widget created
    {
        if (!prefs.tplResv.Contains(mac)) return null;
        string html = tpl.Get("FixMapCfgRpm.htm"); if (html == null) return "Adres rezervasyon sayfası okunamadı";
        List<string> t = ArrayNamed(html, "dhcpList"); int idx = -1; for (int i = 0, n = 0; i + 1 < t.Count; i += 3, n++) if (IsMacTok(t[i]) && NormMac(t[i]) == mac) idx = n;
        if (idx >= 0)
        {
            if (tpl.Get("FixMapCfgRpm.htm?Del=" + idx + "&Page=1") == null) return "Rezervasyon silinemedi";
            List<string> c = ArrayNamed(tpl.Get("FixMapCfgRpm.htm"), "dhcpList"); for (int i = 0; i + 1 < c.Count; i += 3) if (IsMacTok(c[i]) && NormMac(c[i]) == mac) return "Rezervasyon silinemedi";
        }
        prefs.tplResv.Remove(mac); SavePrefs(); return null;
    }
    string TplRuleOp(string ip, int kbps)
    {
        string list = tpl.Get("QoSRuleListRpm.htm"); if (list == null || !list.Contains("QoSRuleListParam")) return "Kural listesi okunamadı";
        int pg; List<string[]> rows = RuleRows(list, out pg); string[] mine = rows.FirstOrDefault(x => x[1] == ip && x[2] == ip);
        if (mine != null)
        {
            if (rows.Count > prefs.tplLimits.Count) return "Router'da bu widget'ın koymadığı kurallar var, silmeyi riske atmadım";
            if (!Regex.IsMatch(mine[0], "^\\d{1,4}$")) return "Kural numarası tanınmadı";
            if (tpl.Get("QoSRuleListRpm.htm?Del=" + mine[0] + "&Page=" + pg) == null) return "Kural silinemedi";
            string chk = tpl.Get("QoSRuleListRpm.htm"); if (chk == null) return "Silme doğrulanamadı";
            if (RuleRows(chk, out pg).Any(x => x[1] == ip && x[2] == ip)) return "Eski kural silinemedi";
        }
        if (kbps == 0) { TplReadRules(); return null; }
        string q = "QoSRuleListRpm.htm?enable=true&start_ip_addr=" + ip + "&end_ip_addr=" + ip + "&start_port=&end_port=&protocol=0&mode=1&min_up_band_width=0&max_up_band_width=" + kbps + "&min_down_band_width=0&max_down_band_width=" + kbps + "&curEditId=0&Page=1&Save=Save";
        tpl.Get("QoSRuleCfgRpm.htm?Add=Add&Page=1"); if (tpl.Get(q) == null) return "Kural eklenemedi";
        TplReadRules(); if (!tplLimitedIps.Contains(ip)) return "Kural eklendi ama listede göremedim";
        return null;
    }
    void TplLimit(string mac, int kbps)
    {
        mac = NormMac(mac); string ip = DevIp(mac);
        if (ip == null || !ip.StartsWith(TplPrefix())) { Toast("Cihaz Router ağında değil."); return; }
        if (kbps != 0 && kbps != 5000 && kbps != 2000 && kbps != 1000) return;
        string nm = DevName(mac), err = null; tplBusy = true; PushInfo(true);
        try
        {
            lock (tplLock)
            {
                if (!TplEnsure(false)) err = "Router oturumu yok (" + tplErr + ")";
                else
                {
                    if (kbps > 0) err = TplEnsureBandwidth();
                    if (err == null && kbps > 0) err = TplEnsureReservation(mac, ip);
                    if (err == null) err = TplRuleOp(ip, kbps);
                    if (err == null && kbps == 0) err = TplRemoveReservation(mac);
                }
            }
        }
        catch (Exception ex) { err = ex.Message; LogErr("tpllimit", ex); }
        tplBusy = false;
        if (err == "ASKWAN") { tplAskWan = true; Post("tpl:askwan"); PushInfo(true); return; }
        if (err != null) { Toast("Hız sınırı: " + err); Trace("TPL limit fail: " + err); }
        else { if (kbps > 0) prefs.tplLimits[mac] = kbps; else prefs.tplLimits.Remove(mac); SavePrefs(); Toast(nm + (kbps > 0 ? " · hız sınırı " + (kbps / 1000) + " Mb" : " · hız sınırı kaldırıldı")); }
        ApplyDevFlags(); PushInfo(true);
    }
    void TplGuestLimit(int kbps)
    {
        string err = null; tplBusy = true; PushInfo(true);
        try
        {
            lock (tplLock)
            {
                if (!TplEnsure(false)) err = "Router oturumu yok";
                else if (kbps > 0 && (err = TplEnsureBandwidth()) != null) { }
                else
                {
                    string html = tpl.Get("GuestNetWirelessCfgRpm.htm"); TpForm f = TpForm.Parse(html); FormField bw = f.Find("checkbox", "band|bw|qos|limit|ctrl");
                    FormField up = f.Texts().FirstOrDefault(x => Regex.IsMatch(x.name, "up|egress|tx", RegexOptions.IgnoreCase) && !Regex.IsMatch(x.name, "down", RegexOptions.IgnoreCase));
                    FormField dn = f.Texts().FirstOrDefault(x => Regex.IsMatch(x.name, "down|ingress|rx", RegexOptions.IgnoreCase));
                    if (bw == null || up == null || dn == null) err = "Misafir ağı formu tanınmadı";
                    else
                    {
                        Dictionary<string, string> over = new Dictionary<string, string>(); over[bw.name] = kbps > 0 ? "1" : ""; if (kbps > 0) { over[up.name] = kbps.ToString(); over[dn.name] = kbps.ToString(); }
                        string empty; string q = f.Build(over, "save", out empty);
                        FormField bad = f.fields.FirstOrDefault(x => (x.type == "password" || Regex.IsMatch(x.name, "ssid|pwd|pass|psk|key", RegexOptions.IgnoreCase)) && x.type != "hidden" && x.type != "checkbox" && x.value.Length == 0);
                        if (bad != null) err = "Misafir ağı alanı okunamadı (" + bad.name + "), dokunmadım";
                        else if (tpl.Get("GuestNetWirelessCfgRpm.htm?" + q) == null) err = "Misafir ağı kaydedilemedi";
                    }
                    if (err == null) TplReadGuest();
                }
            }
        }
        catch (Exception ex) { err = ex.Message; LogErr("tplguest", ex); }
        tplBusy = false;
        if (err == "ASKWAN") { tplAskWan = true; Post("tpl:askwan"); PushInfo(true); return; }
        if (err != null) Toast("Misafir ağı: " + err); else { prefs.tplGuestKbps = kbps; SavePrefs(); Toast("Misafir ağı " + (kbps > 0 ? "sınırı " + (kbps / 1000) + " Mb" : "sınırsız")); }
        PushInfo(true);
    }
    void TplStatsOn()
    {
        string err = null;
        lock (tplLock)
        {
            if (!TplEnsure(false)) err = "oturum yok";
            else { string h = tpl.Get("SystemStatisticRpm.htm?Staton=Enable&interval=10&autoRefresh=0&sortType=3&Num_per_page=100&Goto_page=1"); List<string> sp = ArrayNamed(h, "StatRulePara"); if (h == null || sp.Count == 0 || sp[0] != "1") err = "istatistik açılamadı"; }
        }
        Toast(err == null ? "Router istatistiği açıldı, hızlar birkaç saniyede görünür" : "İstatistik: " + err); lastTplPoll = DateTime.MinValue;
    }
    void TplOpenUi()
    {
        lock (tplLock) { if (tpl != null) tpl.Logout(); }
        tplPauseUntil = DateTime.Now.AddMinutes(15); tplState = "paused"; PushInfo(true);
        try { Process.Start("http://" + TplHost() + "/"); } catch { }
        Toast("Router sayfası açılıyor · widget 15 dk router'a bağlanmayacak");
    }

    Dictionary<string, object> TplInfo()
    {
        Dictionary<string, object> t = new Dictionary<string, object>(); t["saved"] = File.Exists(TplPath); t["state"] = tplState; t["err"] = tplErr; t["bad"] = prefs.tplBad; t["statsOff"] = tplStatsOff;
        t["ap"] = TplAp(); t["busy"] = tplBusy; t["askWan"] = tplAskWan; t["guest"] = tplGuest; t["host"] = TplHost(); return t;
    }
#if TESTHOOKS
    static string RedactCode(string h)   // test only: only script lines that assign form controls from array indexes (code, no values)
    {
        StringBuilder sb = new StringBuilder(); if (h == null) return "NULL";
        foreach (string l in h.Split('\n')) { string x = l.Trim(); if (Regex.IsMatch(x, "(\\.value|\\.checked|selectedIndex)\\s*=.*\\w+\\[\\s*\\d+\\s*\\]") && !x.StartsWith("//")) sb.AppendLine(x.Substring(0, Math.Min(150, x.Length))); }
        return sb.ToString();
    }
    static string RedactAudit(string h, bool hide)   // test only: form structure + array values; strings hidden on key-bearing pages
    {
        StringBuilder sb = new StringBuilder(); if (h == null) return "NULL";
        foreach (string l in h.Split('\n')) { string x = l.Trim(); if (Regex.IsMatch(x, "<input|<select|<form|<option\\s+[^>]*selected|<title", RegexOptions.IgnoreCase)) sb.AppendLine(hide ? Regex.Replace(x, "value\\s*=\\s*\"[^\"]*\"", "value=\"*\"") : x.Substring(0, Math.Min(200, x.Length))); }
        foreach (Match m in Regex.Matches(h, "var\\s+(\\w+)\\s*=\\s*new\\s+Array", RegexOptions.IgnoreCase))
        { List<string> t = ArrayNamed(h, m.Groups[1].Value); sb.AppendLine("ARR " + m.Groups[1].Value + "(" + t.Count + ") = " + string.Join(" | ", t.Take(80).Select(z => hide && !Regex.IsMatch(z, "^-?\\d{1,6}$") ? "s" + z.Length : z.Substring(0, Math.Min(70, z.Length))).ToArray())); }
        return sb.ToString();
    }
    static string RedactGuest(string h)   // test only: structure without any values (the page may hold the guest Wi-Fi key)
    {
        StringBuilder sb = new StringBuilder();
        foreach (string l in h.Split('\n')) { string x = l.Trim(); if (Regex.IsMatch(x, "<input|<select|<form|<option", RegexOptions.IgnoreCase) || Regex.IsMatch(x, "^\\s*var\\s+\\w+\\s*=\\s*new\\s+Array", RegexOptions.IgnoreCase)) sb.AppendLine(Regex.Replace(Regex.Replace(x, "value\\s*=\\s*\"[^\"]*\"", "value=\"*\""), "value\\s*=\\s*'[^']*'", "value='*'")); }
        List<string> ar = ArrayNamed(h, "guestPara"); string arrays = string.Join(",", Regex.Matches(h, "var\\s+(\\w+)\\s*=\\s*new\\s+Array").Cast<Match>().Select(m => m.Groups[1].Value + ":" + ArrayNamed(h, m.Groups[1].Value).Count + (ArrayNamed(h, m.Groups[1].Value).Count > 0 && ArrayNamed(h, m.Groups[1].Value).Count < 12 ? "=" + string.Join("|", ArrayNamed(h, m.Groups[1].Value).Select(z => Regex.IsMatch(z, "^-?\\d{1,6}$") ? z : "s" + z.Length)) : "")).ToArray());
        return sb.ToString() + "ARRAYS " + arrays;
    }

    static void ApplyJsValues(TpForm f, string html)
    {
        if (html == null) return;
        foreach (Match m in Regex.Matches(html, @"(?:document\.forms\s*\[\s*0\s*\]|cf)\.([A-Za-z0-9_]+)\.(value|checked)\s*=\s*([A-Za-z0-9_]+)\s*\[\s*(\d+)\s*\]"))
        {
            string name = m.Groups[1].Value, prop = m.Groups[2].Value, arr = m.Groups[3].Value; int idx;
            if (!int.TryParse(m.Groups[4].Value, out idx)) continue;
            List<string> a = ArrayNamed(html, arr); if (idx >= a.Count) continue;
            FormField x = f.fields.FirstOrDefault(y => string.Equals(y.name, name, StringComparison.OrdinalIgnoreCase));
            if (x == null) { x = new FormField(); x.name = name; x.type = prop == "checked" ? "checkbox" : "text"; f.fields.Add(x); }
            if (prop == "checked") { string v = a[idx].ToLowerInvariant(); x.on = v == "1" || v == "true"; }
            else x.value = a[idx];
        }
    }
    static string SafeQuery(string q)
    {
        if (q == null) return "";
        return Regex.Replace(q, "(?i)((?:^|&)(?:keytext|pskSecret|radiusSecret|key[1-4]|brlbssid|password|pwd|pin)=)[^&]*", "$1***");
    }
    string ArrSnap(string html, string arr)
    {
        List<string> a = ArrayNamed(html, arr);
        return arr + "(" + a.Count + ") = " + string.Join(" | ", a.Select(z => (Regex.IsMatch(z, "pass|secret|key|pin", RegexOptions.IgnoreCase) && !Regex.IsMatch(z, "^-?\\d+$")) ? ("s" + z.Length) : z).ToArray());
    }
    string TplGetFix(string page)
    {
        RouterApi.FixWrite = true; RouterApi.Audit = true;
        try { return tpl.Get(page); }
        finally { RouterApi.FixWrite = false; }
    }
    string TplRunFix(string act)
    {
        StringBuilder sb = new StringBuilder();
        try
        {
            lock (tplLock)
            {
                if (!TplEnsure(false)) return "NO SESSION " + tplErr;
                if (act == "dump")
                {
                    foreach (string p in new string[] { "WpsCfgRpm.htm", "UpnpCfgRpm.htm", "WlanNetworkRpm.htm", "DateTimeCfgRpm.htm" })
                    {
                        string h = TplGetFix(p);
                        sb.AppendLine("=== " + p + (h == null ? " NULL " + tpl.LastError : " len=" + h.Length));
                        if (h == null) continue;
                        if (p.StartsWith("Wps")) { sb.AppendLine(ArrSnap(h, "wpsInf")); foreach (Match m in Regex.Matches(h, "(?i)<input[^>]*(name|value)=[^>]*>")) { string t = m.Value; if (Regex.IsMatch(t, "EnWps|DisWps|DefPin|NewPin|pin_lock", RegexOptions.IgnoreCase)) sb.AppendLine(t); } }
                        else if (p.StartsWith("Upnp")) { sb.AppendLine(ArrSnap(h, "uPnPPara")); foreach (Match m in Regex.Matches(h, "(?i)<input[^>]*>")) { string t = m.Value; if (Regex.IsMatch(t, "upnp", RegexOptions.IgnoreCase)) sb.AppendLine(t); } }
                        else if (p.StartsWith("Wlan"))
                        {
                            TpForm f = TpForm.Parse(h); ApplyJsValues(f, h);
                            sb.AppendLine("ssid1=" + (f.fields.FirstOrDefault(x => x.name == "ssid1") != null ? f.fields.FirstOrDefault(x => x.name == "ssid1").value : "?"));
                            foreach (string n in new string[] { "channel", "chanWidth", "mode", "rate", "region", "ap", "broadcast", "wdsbrl", "band" })
                            { FormField x = f.fields.FirstOrDefault(y => string.Equals(y.name, n, StringComparison.OrdinalIgnoreCase)); if (x != null) sb.AppendLine(n + " type=" + x.type + " val=" + x.value + " on=" + x.on); }
                            // option values for channel / width (no secrets)
                            foreach (Match m in Regex.Matches(h, "(?i)<select[^>]*name\\s*=\\s*[\"']?(chanWidth|channel|mode)[\"']?[^>]*>.*?</select>", RegexOptions.Singleline))
                                sb.AppendLine("SEL " + Regex.Replace(Regex.Replace(m.Value, "\\s+", " "), "(?i)value\\s*=\\s*\"[^\"]{9,}\"", "value=\"*\""));
                        }
                        else if (p.StartsWith("Date"))
                        {
                            sb.AppendLine(ArrSnap(h, "timeInf"));
                            foreach (Match m in Regex.Matches(h, "(?i)<input[^>]*(name=\"Save\"|name=\"GetGmtTime\"|onclick)[^>]*>")) sb.AppendLine(m.Value);
                            foreach (Match m in Regex.Matches(h, "function doSave[\\s\\S]{0,800}|location\\.href\\s*=\\s*\"DateTime[^\"]+\"")) sb.AppendLine(Regex.Replace(m.Value, "\\s+", " ").Substring(0, Math.Min(400, m.Value.Length)));
                        }
                    }
                    return sb.ToString();
                }
                if (act == "wps")
                {
                    string h = TplGetFix("WpsCfgRpm.htm"); if (h == null) return "WPS page unreadable: " + tpl.LastError;
                    List<string> a = ArrayNamed(h, "wpsInf"); sb.AppendLine("OLD " + ArrSnap(h, "wpsInf"));
                    if (a.Count == 0) return sb.ToString() + "wpsInf missing";
                    if (a[0] == "0") { sb.AppendLine("ALREADY off"); sb.AppendLine("VERIFIED=yes"); return sb.ToString(); }
                    string q = "WpsCfgRpm.htm?DisWps=" + Uri.EscapeDataString("Disable WPS");
                    sb.AppendLine("GET " + q);
                    string after = TplGetFix(q); if (after == null) { sb.AppendLine("WRITE FAIL " + tpl.LastError); after = TplGetFix("WpsCfgRpm.htm"); }
                    sb.AppendLine("NEW " + ArrSnap(after, "wpsInf"));
                    List<string> b = ArrayNamed(after, "wpsInf");
                    sb.AppendLine("VERIFIED=" + (b.Count > 0 && b[0] == "0" ? "yes" : "no"));
                    return sb.ToString();
                }
                if (act == "upnp")
                {
                    string h = TplGetFix("UpnpCfgRpm.htm"); if (h == null) return "UPnP page unreadable: " + tpl.LastError;
                    List<string> a = ArrayNamed(h, "uPnPPara"); sb.AppendLine("OLD " + ArrSnap(h, "uPnPPara"));
                    if (a.Count == 0) return sb.ToString() + "uPnPPara missing";
                    if (a[0] == "0") { sb.AppendLine("ALREADY off"); sb.AppendLine("VERIFIED=yes"); return sb.ToString(); }
                    string q = "UpnpCfgRpm.htm?upnpenb=Disable&Upnpdisable=Disable";
                    sb.AppendLine("GET " + q);
                    string after = TplGetFix(q); if (after == null) { sb.AppendLine("WRITE FAIL " + tpl.LastError); after = TplGetFix("UpnpCfgRpm.htm"); }
                    sb.AppendLine("NEW " + ArrSnap(after, "uPnPPara"));
                    List<string> b = ArrayNamed(after, "uPnPPara");
                    sb.AppendLine("VERIFIED=" + (b.Count > 0 && b[0] == "0" ? "yes" : "no"));
                    return sb.ToString();
                }
                if (act == "time")
                {
                    string h = TplGetFix("DateTimeCfgRpm.htm"); if (h == null) return "Time page unreadable: " + tpl.LastError;
                    List<string> a = ArrayNamed(h, "timeInf"); sb.AppendLine("OLD " + ArrSnap(h, "timeInf"));
                    TpForm f = TpForm.Parse(h); ApplyJsValues(f, h);
                    FormField tz = f.fields.FirstOrDefault(x => string.Equals(x.name, "timezone", StringComparison.OrdinalIgnoreCase));
                    sb.AppendLine("OLD timezone field=" + (tz != null ? tz.value : "?"));
                    DateTime nowChk = DateTime.Now; int oldHour = 0; if (a.Count > 3) int.TryParse(a[3], out oldHour);
                    if (tz != null && tz.value == "900" && Math.Abs((nowChk.Hour + 24 - oldHour) % 24) <= 1) { sb.AppendLine("ALREADY GMT+3 and clock close"); sb.AppendLine("VERIFIED=yes"); return sb.ToString(); }
                    sb.AppendLine("clock vs local: routerHour=" + oldHour + " localHour=" + nowChk.Hour);
                    Dictionary<string, string> over = new Dictionary<string, string>(); over["timezone"] = "900"; over["isTimeChanged"] = "1";
                    // keep the current wall-clock in UTC terms? router is on GMT; set clock to this PC's local Istanbul time
                    DateTime n = DateTime.Now;
                    over["year"] = n.Year.ToString(); over["month"] = n.Month.ToString(); over["day"] = n.Day.ToString();
                    over["hour"] = n.Hour.ToString(); over["minute"] = n.Minute.ToString(); over["second"] = n.Second.ToString();
                    string empty; string qs = f.Build(over, "^Save$", out empty);
                    sb.AppendLine("GET DateTimeCfgRpm.htm?" + SafeQuery(qs) + (empty != null ? " firstEmpty=" + empty : ""));
                    string after = TplGetFix("DateTimeCfgRpm.htm?" + qs);
                    if (after == null) { sb.AppendLine("WRITE FAIL " + tpl.LastError); after = TplGetFix("DateTimeCfgRpm.htm"); }
                    sb.AppendLine("NEW " + ArrSnap(after, "timeInf"));
                    List<string> b = ArrayNamed(after, "timeInf");
                    sb.AppendLine("VERIFIED=" + (b.Count > 6 && b[6] == "900" ? "yes" : "no"));
                    return sb.ToString();
                }
                if (act.StartsWith("wifi:"))
                {
                    int ch; if (!int.TryParse(act.Substring(5), out ch) || (ch != 1 && ch != 6)) return "bad channel";
                    string h = TplGetFix("WlanNetworkRpm.htm"); if (h == null) return "Wi-Fi page unreadable: " + tpl.LastError;
                    TpForm f = TpForm.Parse(h); ApplyJsValues(f, h);
                    FormField ssid = f.fields.FirstOrDefault(x => x.name == "ssid1");
                    FormField chan = f.fields.FirstOrDefault(x => x.name == "channel");
                    FormField width = f.fields.FirstOrDefault(x => x.name == "chanWidth");
                    FormField mode = f.fields.FirstOrDefault(x => x.name == "mode");
                    FormField ap = f.fields.FirstOrDefault(x => x.name == "ap");
                    FormField bc = f.fields.FirstOrDefault(x => x.name == "broadcast");
                    FormField wds = f.fields.FirstOrDefault(x => x.name == "wdsbrl");
                    sb.AppendLine("OLD ssid=" + (ssid != null ? ssid.value : "?") + " channel=" + (chan != null ? chan.value : "?") + " chanWidth=" + (width != null ? width.value : "?") + " mode=" + (mode != null ? mode.value : "?") + " ap=" + (ap != null && ap.on) + " broadcast=" + (bc != null && bc.on) + " wds=" + (wds != null && wds.on));
                    if (ssid == null || ssid.value.Length == 0 || chan == null || width == null) return sb.ToString() + "form incomplete, aborted";
                    if (wds != null && wds.on) return sb.ToString() + "WDS is on, will not touch Wi-Fi form";
                    Dictionary<string, string> over = new Dictionary<string, string>(); over["channel"] = ch.ToString(); over["chanWidth"] = "1";
                    over["ap"] = "1"; over["broadcast"] = "2"; // live form values; keep both enabled
                    if (wds == null || !wds.on) { over["wdsbrl"] = ""; over["keytext"] = ""; over["brlssid"] = ""; }
                    string empty; string qs = f.Build(over, "^Save$", out empty);
                    // abort if ssid would be blank in the query
                    if (!Regex.IsMatch(qs, "(^|&)ssid1=" + Regex.Escape(Uri.EscapeDataString(ssid.value)) + "(&|$)")) return sb.ToString() + "ssid missing from query, aborted";
                    sb.AppendLine("GET WlanNetworkRpm.htm?" + SafeQuery(qs));
                    string after = null;
                    try { after = TplGetFix("WlanNetworkRpm.htm?" + qs); }
                    catch (Exception ex) { sb.AppendLine("WRITE EX " + ex.Message); }
                    if (after == null) { sb.AppendLine("WRITE result null: " + (tpl != null ? tpl.LastError : "")); }
                    // session may have dropped if the radio restarted; caller will re-login and verify
                    if (tpl != null && tpl.Session != null && after == null) after = TplGetFix("WlanNetworkRpm.htm");
                    if (after != null)
                    {
                        TpForm f2 = TpForm.Parse(after); ApplyJsValues(f2, after);
                        FormField c2 = f2.fields.FirstOrDefault(x => x.name == "channel"); FormField w2 = f2.fields.FirstOrDefault(x => x.name == "chanWidth"); FormField s2 = f2.fields.FirstOrDefault(x => x.name == "ssid1");
                        sb.AppendLine("NEW ssid=" + (s2 != null ? s2.value : "?") + " channel=" + (c2 != null ? c2.value : "?") + " chanWidth=" + (w2 != null ? w2.value : "?"));
                        bool ok = s2 != null && s2.value == ssid.value && c2 != null && c2.value == ch.ToString() && w2 != null && w2.value == "1";
                        sb.AppendLine("VERIFIED=" + (ok ? "yes" : "pending"));
                    }
                    else sb.AppendLine("VERIFIED=pending (no immediate reply, likely radio restart)");
                    return sb.ToString();
                }
                if (act == "logout") { if (tpl != null && tpl.Session != null) { tpl.Logout(); sb.AppendLine("logged out"); } else sb.AppendLine("no session"); return sb.ToString(); }
                if (act == "wifiverify")
                {
                    string h = TplGetFix("WlanNetworkRpm.htm"); if (h == null) return "Wi-Fi page unreadable: " + tpl.LastError;
                    TpForm f = TpForm.Parse(h); ApplyJsValues(f, h);
                    FormField ssid = f.fields.FirstOrDefault(x => x.name == "ssid1");
                    FormField chan = f.fields.FirstOrDefault(x => x.name == "channel");
                    FormField width = f.fields.FirstOrDefault(x => x.name == "chanWidth");
                    FormField ap = f.fields.FirstOrDefault(x => x.name == "ap");
                    FormField bc = f.fields.FirstOrDefault(x => x.name == "broadcast");
                    sb.AppendLine("ssid=" + (ssid != null ? ssid.value : "?") + " channel=" + (chan != null ? chan.value : "?") + " chanWidth=" + (width != null ? width.value : "?") + " ap=" + (ap != null && ap.on) + " broadcast=" + (bc != null && bc.on));
                    return sb.ToString();
                }
                return "unknown action " + act;
            }
        }
        catch (Exception ex) { return "ERR " + ex; }
    }
    string ModemSetUpnp(bool enable)
    {
        StringBuilder sb = new StringBuilder();
        try
        {
            ModemApi z = modem; if (z == null || !modemLogged) return "NO MODEM SESSION";
            string raw = z.Get("/cgi-bin/DAL?oid=lanadv");
            if (raw == null) return "lanadv unreadable " + z.LastError;
            string red = Regex.Replace(raw, "(\"[A-Za-z_]*(?:[Pp]ass|PSK|[Pp]sk|[Kk]ey|PIN|[Pp]in|[Ss]ecret|[Pp]wd|[Tt]oken)[A-Za-z_]*\"\\s*:\\s*)\"[^\"]*\"", "$1\"***\"");
            sb.AppendLine("OLD " + red.Substring(0, Math.Min(1500, red.Length)));
            bool cur = false; bool found = false;
            try
            {
                Dictionary<string, object> root = z.Parse(raw) as Dictionary<string, object>;
                object[] objs = root != null && root.ContainsKey("Object") ? root["Object"] as object[] : null;
                if (objs != null) foreach (object oo in objs)
                {
                    Dictionary<string, object> o = oo as Dictionary<string, object>;
                    if (o != null && o.ContainsKey("UPnPEnable")) { found = true; cur = Convert.ToBoolean(o["UPnPEnable"]); }
                }
            }
            catch (Exception ex) { sb.AppendLine("parse " + ex.Message); }
            sb.AppendLine("OLD UPnPEnable=" + (found ? cur.ToString() : "missing"));
            if (found && cur == enable) { sb.AppendLine("ALREADY " + enable); sb.AppendLine("VERIFIED=yes"); return sb.ToString(); }
            if (!found) return sb.ToString() + "UPnPEnable field missing, aborted";
            Dictionary<string, object> p = new Dictionary<string, object>(); p["UPnPEnable"] = enable;
            string wr = z.Send("PUT", "lanadv", p, null); string err;
            sb.AppendLine("PUT " + (wr != null ? wr.Substring(0, Math.Min(400, wr.Length)) : "null"));
            if (!DalOk(z, wr, out err) && wr != null && wr.IndexOf("NAT-T", StringComparison.OrdinalIgnoreCase) >= 0 && !enable)
            {
                sb.AppendLine("retry with NATTEnable=false too (required to turn UPnP off)");
                p["NATTEnable"] = false;
                wr = z.Send("PUT", "lanadv", p, null);
                sb.AppendLine("PUT2 " + (wr != null ? wr.Substring(0, Math.Min(400, wr.Length)) : "null"));
                if (!DalOk(z, wr, out err)) { sb.AppendLine("WRITE FAIL " + err); sb.AppendLine("VERIFIED=no"); return sb.ToString(); }
            }
            else if (!DalOk(z, wr, out err)) { sb.AppendLine("WRITE FAIL " + err); sb.AppendLine("VERIFIED=no"); return sb.ToString(); }
            string after = z.Get("/cgi-bin/DAL?oid=lanadv");
            bool now = false; bool found2 = false;
            Dictionary<string, object> root2 = z.Parse(after) as Dictionary<string, object>;
            object[] objs2 = root2 != null && root2.ContainsKey("Object") ? root2["Object"] as object[] : null;
            if (objs2 != null) foreach (object oo in objs2)
            { Dictionary<string, object> o = oo as Dictionary<string, object>; if (o != null && o.ContainsKey("UPnPEnable")) { found2 = true; now = Convert.ToBoolean(o["UPnPEnable"]); } }
            sb.AppendLine("NEW UPnPEnable=" + (found2 ? now.ToString() : "missing"));
            sb.AppendLine("VERIFIED=" + (found2 && now == enable ? "yes" : "no"));
            return sb.ToString();
        }
        catch (Exception ex) { return sb.ToString() + "ERR " + ex; }
    }

    // offline self-test: no network, no login. Synthetic pages stand in for the router.
    string TplSelfTest()
    {
        StringBuilder sb = new StringBuilder();
        sb.AppendLine("md5(admin)=" + RouterApi.Md5Hex("admin") + " ok=" + (RouterApi.Md5Hex("admin") == "21232f297a57a5a743894a0e4a801fc3"));
        sb.AppendLine("cookie=" + RouterApi.CookieFor("admin", "admin", true) + " ok=" + (RouterApi.CookieFor("admin", "admin", true) == "Authorization=Basic%20YWRtaW46MjEyMzJmMjk3YTU3YTVhNzQzODk0YTBlNGE4MDFmYzM%3D"));
        int code; bool m5; bool ps = RouterApi.ParseState("var httpAutErrorArray = new Array(\r\n3, 1, \"http://192.168.0.1\", 0,0 );", out code, out m5); sb.AppendLine("state parse=" + ps + " code=" + code + " md5=" + m5);
        ps = RouterApi.ParseState("var httpAutErrorArray = new Array(2, 1, \"x\", 0,0 );", out code, out m5); sb.AppendLine("wrongpw parse code=" + code);
        string stats = "var statList = new Array(\r\n1, \"192.168.0.12\", \"02-00-00-00-00-01\", 120, 4096, 3, 100, 0, 0, 0,\r\n2, \"192.168.0.11\", \"02-00-00-00-00-02\", 900, 123456, 10, 800, 0, 0, 0,\r\n0,0 );";
        Dictionary<string, long> st = ParseStats(stats); sb.AppendLine("stats rows=" + st.Count + " a=" + (st.ContainsKey("02-00-00-00-00-01") ? st["02-00-00-00-00-01"] : -1) + " b=" + (st.ContainsKey("02-00-00-00-00-02") ? st["02-00-00-00-00-02"] : -1));
        string rule = "<form action=\"QoSRuleCfgRpm.htm\"><input type=\"checkbox\" name=\"enable\" value=\"1\"><input name=\"ip_start\" type=\"text\" value=\"\"><input name=\"ip_end\" type=\"text\" value=\"\"><input name=\"port_start\" type=\"text\" value=\"\"><select name=\"protocol\"><option value=\"0\" selected>ALL</option><option value=\"1\">TCP</option></select><input name=\"up_min\" type=\"text\" value=\"\"><input name=\"up_max\" type=\"text\" value=\"\"><input name=\"down_min\" type=\"text\"><input name=\"down_max\" type=\"text\"><input type=\"hidden\" name=\"Page\" value=\"1\"><input type=\"submit\" name=\"Save\" value=\"Save\"></form>";
        TpForm f = TpForm.Parse(rule); sb.AppendLine("rule fields=" + f.Names());
        Dictionary<string, string> o = new Dictionary<string, string>(); o["enable"] = "1"; o["ip_start"] = "192.168.0.12"; o["ip_end"] = "192.168.0.12"; o["up_max"] = "2000"; o["down_max"] = "2000"; o["up_min"] = "0"; o["down_min"] = "0";
        string empty; sb.AppendLine("rule query=" + f.Build(o, "save", out empty) + " firstEmpty=" + empty);
        string qos = "<input type=checkbox name=qos_enable checked><input type=text name=up_bandwidth value=1000><input type=text name=down_bandwidth value=''><select name=line><option value=1>ADSL</option><option value=2 selected>Other</option></select><input type=submit name=Save value=Save>";
        TpForm g = TpForm.Parse(qos); Dictionary<string, string> o2 = new Dictionary<string, string>(); o2["down_bandwidth"] = "50000"; sb.AppendLine("qos query=" + g.Build(o2, "save", out empty) + " firstEmpty=" + empty);
        Dictionary<string, string> o3 = new Dictionary<string, string>(); o3["qos_enable"] = ""; sb.AppendLine("qos off query=" + g.Build(o3, "save", out empty));
        try { new RouterApi("192.168.0.1", "a", "b").Session = "ABCDEFGHABCDEFGH"; RouterApi t = new RouterApi("192.168.0.1", "a", "b"); t.Session = "ABCDEFGHABCDEFGH"; t.Get("SysRebootRpm.htm?Reboot=1"); sb.AppendLine("whitelist: NOT enforced"); }
        catch (InvalidOperationException) { sb.AppendLine("whitelist: reboot page blocked ok"); }
        string tmp = tplState; return sb.ToString();
    }
#endif
    protected override void OnFormClosing(FormClosingEventArgs e) { try { if (tpl != null && tpl.Session != null) tpl.Logout(); } catch { } base.OnFormClosing(e); }
}
