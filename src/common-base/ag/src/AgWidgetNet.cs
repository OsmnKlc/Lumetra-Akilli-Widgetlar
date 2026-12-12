// Ağ Widget v4: Wi-Fi networks + switch, auto switch, Wi-Fi QR, room measurements, device names/vendors, modem parental-control cut.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

static class Wlan
{
    [DllImport("wlanapi.dll")] static extern int WlanOpenHandle(uint ver, IntPtr res, out uint neg, out IntPtr h);
    [DllImport("wlanapi.dll")] static extern int WlanCloseHandle(IntPtr h, IntPtr res);
    [DllImport("wlanapi.dll")] static extern int WlanEnumInterfaces(IntPtr h, IntPtr res, out IntPtr list);
    [DllImport("wlanapi.dll")] static extern int WlanScan(IntPtr h, ref Guid g, IntPtr ssid, IntPtr ie, IntPtr res);
    [DllImport("wlanapi.dll")] static extern void WlanFreeMemory(IntPtr p);
    // asks every Wi-Fi adapter for a fresh scan (no admin needed); results show up in netsh a few seconds later
    public static int Scan()
    {
        int n = 0;
        try
        {
            IntPtr h; uint neg; if (WlanOpenHandle(2, IntPtr.Zero, out neg, out h) != 0) return 0;
            try
            {
                IntPtr list; if (WlanEnumInterfaces(h, IntPtr.Zero, out list) != 0) return 0;
                try
                {
                    int cnt = Marshal.ReadInt32(list);
                    for (int i = 0; i < cnt; i++)
                    {
                        byte[] g = new byte[16]; Marshal.Copy(new IntPtr(list.ToInt64() + 8 + i * 532), g, 0, 16);
                        Guid id = new Guid(g); if (WlanScan(h, ref id, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero) == 0) n++;
                    }
                }
                finally { WlanFreeMemory(list); }
            }
            finally { WlanCloseHandle(h, IntPtr.Zero); }
        }
        catch { }
        return n;
    }
}

class NetSeen { public string ssid; public int best = -1; public string bestBand = ""; public Dictionary<string, int> bands = new Dictionary<string, int>(); }

partial class WidgetForm
{
    // ------------------------------------------------ vendor lookup (IEEE OUI list shipped as oui.txt)
    Dictionary<string, string> oui; readonly object ouiLk = new object();
    string Vendor(string mac)
    {
        if (string.IsNullOrEmpty(mac)) return "";
        string hex = mac.Replace("-", "").Replace(":", "").ToUpperInvariant(); if (hex.Length < 6) return "";
        int b0; if (!int.TryParse(hex.Substring(0, 2), System.Globalization.NumberStyles.HexNumber, null, out b0)) return "";
        if ((b0 & 2) != 0) return "Rastgele MAC";
        lock (ouiLk)
        {
            if (oui == null)
            {
                oui = new Dictionary<string, string>();
                try { foreach (string l in File.ReadAllLines(Path.Combine(baseDir, "oui.txt"), Encoding.UTF8)) { if (l.Length > 7 && l[6] == '\t') oui[l.Substring(0, 6)] = l.Substring(7); } } catch { }
            }
            string v; return oui.TryGetValue(hex.Substring(0, 6), out v) ? v : "";
        }
    }

    // ------------------------------------------------ modem address discovery (works from behind the Router too)
    string modemHostFound, credHost; DateTime lastModemProbe = DateTime.MinValue;
    string ModemHost() { if (!string.IsNullOrEmpty(credHost)) return credHost; if (modemHostFound != null) return modemHostFound; return string.IsNullOrEmpty(prefs.modemHost) ? null : prefs.modemHost; }
    static bool IsSupportedModem(string h)
    {
        if (string.IsNullOrEmpty(h)) return false;
        try
        {
            HttpWebRequest r = (HttpWebRequest)WebRequest.Create("http://" + h + "/getRSAPublickKey");
            r.Timeout = 2500; r.ReadWriteTimeout = 2500; r.Proxy = null; r.KeepAlive = false;
            using (HttpWebResponse resp = (HttpWebResponse)r.GetResponse())
            using (StreamReader sr = new StreamReader(resp.GetResponseStream())) return sr.ReadToEnd().Contains("RSAPublicKey");
        }
        catch { return false; }
    }
    void ProbeModemHost()
    {
        lastModemProbe = DateTime.Now;
        List<string> c = new List<string>(); string gw = Gateway();
        foreach (string h in new string[] { credHost, prefs.modemHost, gw, "192.168.1.1" }) if (!string.IsNullOrEmpty(h) && !c.Contains(h)) c.Add(h);
        foreach (string h in c) if (IsSupportedModem(h)) { modemHostFound = h; if (prefs.modemHost != h) { prefs.modemHost = h; SavePrefs(); } Trace("modem host " + h); return; }
    }

    // ------------------------------------------------ Wi-Fi networks
    List<string> savedProfiles = new List<string>(); DateTime lastProfiles = DateTime.MinValue;
    List<string> Profiles(bool force)
    {
        if (!force && DateTime.Now - lastProfiles < TimeSpan.FromMinutes(2)) return savedProfiles;
        List<string> r = new List<string>();
        string o = RunOem("netsh.exe", "wlan show profiles", 6000);
        foreach (Match m in Regex.Matches(o, "^\\s{2,}[^:\\r\\n]{3,40}?\\s+:\\s(.+?)\\s*$", RegexOptions.Multiline))
        { string v = m.Groups[1].Value; if (v.Length > 0 && !v.StartsWith("<") && !r.Contains(v)) r.Add(v); }
        savedProfiles = r; lastProfiles = DateTime.Now; return r;
    }
    Dictionary<string, NetSeen> ReadVisible()
    {
        Dictionary<string, NetSeen> res = new Dictionary<string, NetSeen>();
        string o = RunOem("netsh.exe", "wlan show networks mode=bssid", 8000);
        NetSeen cur = null; int sig = -1; string band = null, ch = null;
        Action flush = delegate
        {
            if (cur != null && sig >= 0)
            {
                string b = band; int c; if (b == null && ch != null && int.TryParse(ch, out c)) b = c > 14 ? "5 GHz" : "2,4 GHz"; if (b == null) b = "";
                b = b.Replace("2.4", "2,4");
                if (!cur.bands.ContainsKey(b) || cur.bands[b] < sig) cur.bands[b] = sig;
                if (sig > cur.best) { cur.best = sig; cur.bestBand = b; }
            }
            sig = -1; band = null; ch = null;
        };
        foreach (string raw in o.Split('\n'))
        {
            string l = raw.Trim();
            Match m = Regex.Match(l, "^SSID\\s+\\d+\\s*:\\s*(.*)$");
            if (m.Success) { flush(); string s = m.Groups[1].Value.Trim(); if (s.Length == 0) { cur = null; continue; } if (!res.TryGetValue(s, out cur)) { cur = new NetSeen(); cur.ssid = s; res[s] = cur; } continue; }
            if (Regex.IsMatch(l, "^BSSID\\s+\\d+")) { flush(); continue; }
            Match kv = Regex.Match(l, "^([^:]+?)\\s*:\\s*(.*)$"); if (!kv.Success) continue;
            string k = kv.Groups[1].Value.ToLowerInvariant(), v = kv.Groups[2].Value.Trim();
            if (k == "signal" || k == "sinyal") { int s; if (int.TryParse(v.Replace("%", "").Trim(), out s)) sig = s; }
            else if (k == "band" || k == "bant") band = v;
            else if (k == "channel" || k == "kanal") ch = v;
        }
        flush();
        return res;
    }
    string NetLabel(string ssid)
    {
        string role; prefs.netRole.TryGetValue(ssid ?? "", out role);
        // by name first: in access point mode both networks sit behind the modem's gateway, the subnet no longer tells them apart
        if (role == "modem") return "Modem";
        if (role == "router") return "Router";
        return ssid == null ? "" : (ssid.Length > 14 ? ssid.Substring(0, 13) + "…" : ssid);
    }
    string CurSsid() { Dictionary<string, object> w = wifi; return w != null && w.ContainsKey("ssid") ? Convert.ToString(w["ssid"]) : null; }
    int CurSig()
    {
#if TESTHOOKS
        if (testSig >= 0 && CurSsid() != null) return testSig;
#endif
        Dictionary<string, object> w = wifi; return w != null && w.ContainsKey("sig") ? Convert.ToInt32(w["sig"]) : -1; }
    void LearnRole()
    {
        string s = CurSsid(), mh = modemHostFound ?? credHost; if (s == null || mh == null) return;
        string gw = Gateway(); if (gw == null) return;
        string role = gw == mh ? "modem" : "router"; string old;
        if (!prefs.netRole.TryGetValue(s, out old) || old != role) { prefs.netRole[s] = role; SavePrefs(); }
    }

    List<Dictionary<string, object>> nets = new List<Dictionary<string, object>>(); DateTime lastNets = DateTime.MinValue, lastScan = DateTime.MinValue;
    void BuildNets(bool scanNow)
    {
        if (scanNow) { Wlan.Scan(); lastScan = DateTime.Now; Thread.Sleep(4500); }
        lastNets = DateTime.Now;
        Dictionary<string, NetSeen> vis = ReadVisible(); List<string> prof = Profiles(false);
        string cs = CurSsid(); int csig = CurSig();
        List<Dictionary<string, object>> l = new List<Dictionary<string, object>>();
        foreach (string p in prof)
        {
            NetSeen ns; vis.TryGetValue(p, out ns);
            if (ns == null && p != cs) continue;
            Dictionary<string, object> d = new Dictionary<string, object>();
            d["ssid"] = p; d["label"] = NetLabel(p); d["cur"] = p == cs;
            d["sig"] = p == cs && csig >= 0 ? csig : (ns != null ? ns.best : -1);
            d["bands"] = ns == null ? "" : string.Join(" · ", ns.bands.OrderBy(b => b.Key).Select(b => (b.Key.Length > 0 ? b.Key + " " : "") + "%" + b.Value));
            l.Add(d);
        }
        nets = l.OrderByDescending(d => (bool)d["cur"]).ThenByDescending(d => (int)d["sig"]).Take(3).ToList();
    }

    // ------------------------------------------------ switching
    volatile bool switching; int lowCount; DateTime lastSwitch = DateTime.MinValue; string switchTarget = "";
    void Connect(string ssid, bool auto)
    {
        if (switching || string.IsNullOrEmpty(ssid) || ssid.Contains("\"")) return;
        if (!Profiles(true).Contains(ssid)) { Toast("Bu ağ için kayıtlı Wi-Fi profili yok."); return; }
        string prev = CurSsid(); if (prev == ssid) { Toast(NetLabel(ssid) + " zaten bağlı."); return; }
        switching = true; switchTarget = ssid; lastSwitch = DateTime.Now; PushInfo(true);
        bool ok = false;
        try
        {
            Toast((auto ? "Sinyal zayıf · " : "") + NetLabel(ssid) + " ağına geçiliyor…");
            Trace("switch " + (auto ? "auto " : "") + prev + " -> " + ssid);
            ok = TryConnect(ssid);
            if (ok) { Toast("✓ " + NetLabel(ssid) + " ağına geçildi"); }
            else if (prev != null)
            {
                Toast(NetLabel(ssid) + " ağına geçilemedi, " + NetLabel(prev) + " ağına dönülüyor…");
                TryConnect(prev);
            }
        }
        finally
        {
            switching = false; switchTarget = ""; lowCount = 0; lastSwitch = DateTime.Now;
            lastExt = DateTime.MinValue; devWanted = true; lastDns = DateTime.MinValue;
            ReadWifi(); LearnRole(); BuildNets(false); PushInfo(true);
            Trace("switch done ok=" + ok + " now=" + CurSsid());
        }
    }
    bool TryConnect(string ssid)
    {
        DateTime until = DateTime.Now.AddSeconds(40); bool assoc = false; DateTime next = DateTime.MinValue; int tries = 0;
        while (DateTime.Now < until)
        {
            if (DateTime.Now >= next && tries < 3)
            {
                tries++;
                // Windows only connects to networks in its fresh scan list: scan first, then ask
                Wlan.Scan(); lastScan = DateTime.Now; Thread.Sleep(tries == 1 ? 4000 : 3000);
                next = DateTime.Now.AddSeconds(9);
                int code; string o = Run("netsh.exe", "wlan connect name=\"" + ssid + "\" interface=\"" + WifiIfName() + "\"", 10000, out code);
                Trace("netsh connect try" + tries + " rc=" + code + " " + o.Trim().Replace("\r", " ").Replace("\n", " "));
            }
            Thread.Sleep(1000); ReadWifi(); if (CurSsid() == ssid) { assoc = true; break; }
        }
        if (!assoc) return false;
        until = DateTime.Now.AddSeconds(25);
        while (DateTime.Now < until) { if (PingOnce("1.1.1.1", 1000) >= 0 || PingOnce("8.8.8.8", 1000) >= 0) return true; Thread.Sleep(800); }
        return false;
    }
    static string WifiIfName()
    {
        try { foreach (NetworkInterface n in NetworkInterface.GetAllNetworkInterfaces()) if (n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 && n.Description.IndexOf("virtual", StringComparison.OrdinalIgnoreCase) < 0 && n.Description.IndexOf("Direct", StringComparison.OrdinalIgnoreCase) < 0) return n.Name; } catch { }
        return "Wi-Fi";
    }
    // every 5 s from the info loop: weak signal for ~20 s, a saved network at least autoGap better, 5 min cooldown, never during a game
    void AutoWifiTick()
    {
        LearnRole();
        int sig = CurSig();
        if (!prefs.autoWifi || switching || sig < 0) { lowCount = 0; return; }
        if (sig >= prefs.autoTh) { lowCount = 0; return; }
        lowCount++;
        if (lowCount < 4 || DateTime.Now - lastSwitch < TimeSpan.FromMinutes(5) || anyGame || prefs.mode == "game") return;
        lowCount = 0; lastSwitch = DateTime.Now;
        BuildNets(true);
        string cs = CurSsid(); int now = CurSig(); if (now < 0 || now >= prefs.autoTh) return;
        Dictionary<string, object> best = nets.Where(d => !(bool)d["cur"] && (int)d["sig"] >= now + prefs.autoGap).OrderByDescending(d => (int)d["sig"]).FirstOrDefault();
        Trace("auto check cur=" + cs + " " + now + "% best=" + (best == null ? "-" : best["ssid"] + " " + best["sig"]));
        if (best != null)
        {
            string t = Convert.ToString(best["ssid"]);
#if TESTHOOKS
            if (dryModes) { Trace("AUTO WOULD SWITCH -> " + t); return; }
#endif
            Bg(() => Connect(t, true));
        }
    }

    // ------------------------------------------------ Wi-Fi QR (key read on demand, sent only to the page, never stored or logged)
    static string QrEsc(string s) { return Regex.Replace(s ?? "", "([\\\\;,\":])", "\\$1"); }
    void WifiQr(string ssid)
    {
        if (string.IsNullOrEmpty(ssid) || ssid.Contains("\"") || !Profiles(false).Contains(ssid)) { Toast("Profil bulunamadı."); return; }
        string o = RunOem("netsh.exe", "wlan show profile name=\"" + ssid + "\" key=clear", 8000);
        string key = Field(o, "Key Content", "Anahtar İçeriği", "Anahtar içeriği");
        string auth = Field(o, "Authentication", "Kimlik doğrulama") ?? "";
        string t = auth.IndexOf("Open", StringComparison.OrdinalIgnoreCase) >= 0 || auth.IndexOf("Açık", StringComparison.OrdinalIgnoreCase) >= 0 ? "nopass" : auth.IndexOf("WEP", StringComparison.OrdinalIgnoreCase) >= 0 ? "WEP" : "WPA";
        if (t != "nopass" && string.IsNullOrEmpty(key)) { Toast("Bu ağın şifresi okunamadı."); return; }
        Dictionary<string, object> q = new Dictionary<string, object>();
        q["ssid"] = ssid; q["label"] = NetLabel(ssid);
        q["data"] = "WIFI:T:" + t + ";S:" + QrEsc(ssid) + ";" + (t == "nopass" ? "" : "P:" + QrEsc(key) + ";") + ";";
        Post("qr:" + js.Serialize(q));
        key = null; o = null; q = null;
    }

    // ------------------------------------------------ room by room measurement
    void MeasureRoom(string name)
    {
        name = (name ?? "").Trim(); if (name.Length == 0) { Toast("Oda adı yaz."); return; } if (name.Length > 24) name = name.Substring(0, 24);
        Toast(name + " ölçülüyor…");
        BuildNets(true);
        Dictionary<string, object> v = new Dictionary<string, object>();
        foreach (Dictionary<string, object> d in nets) { string lb = Convert.ToString(d["label"]); if (!v.ContainsKey(lb)) v[lb] = d["sig"]; }
        if (v.Count == 0) { Toast("Wi-Fi ağı görülmedi."); return; }
        Dictionary<string, object> r = new Dictionary<string, object>(); r["n"] = name; r["t"] = DateTime.Now.ToString("dd.MM HH:mm"); r["v"] = v;
        lock (prefs.rooms) { prefs.rooms.RemoveAll(x => string.Equals(Convert.ToString(x["n"]), name, StringComparison.OrdinalIgnoreCase)); prefs.rooms.Add(r); while (prefs.rooms.Count > 12) prefs.rooms.RemoveAt(0); }
        SavePrefs(); PushInfo(true); Toast(name + " ölçüldü");
    }

    // ------------------------------------------------ devices: names, vendors, network tags, cut state
    HashSet<string> cutMacs = new HashSet<string>(); Dictionary<string, string> cutIdx = new Dictionary<string, string>();
    static string NormMac(string m) { return (m ?? "").Trim().ToUpperInvariant().Replace(':', '-'); }
    void ReadCuts()
    {
        ModemApi z = modem; if (z == null || !modemLogged) return;
        try
        {
            object[] objs = DalObjects(z, "paren_ctl"); if (objs == null) return;
            HashSet<string> s = new HashSet<string>(); Dictionary<string, string> ix = new Dictionary<string, string>();
            foreach (object oo in objs)
            {
                Dictionary<string, object> o = oo as Dictionary<string, object>; if (o == null || !o.ContainsKey("pcpName")) continue;
                if (!Convert.ToString(o["pcpName"]).StartsWith("AgW")) continue;
                string idx = o.ContainsKey("Index") ? Convert.ToString(o["Index"]) : "";
                foreach (string m in Convert.ToString(o.ContainsKey("MACAddressList") ? o["MACAddressList"] : "").Split(','))
                { string mm = NormMac(m); if (mm.Length == 17) { s.Add(mm); ix[mm] = idx; } }
            }
            cutMacs = s; cutIdx = ix;
        }
        catch (Exception ex) { LogErr("cuts", ex); }
    }
    static object[] DalObjects(ModemApi z, string oid)
    {
        string s = z.Get("/cgi-bin/DAL?oid=" + oid); if (s == null) return null;
        Dictionary<string, object> root = z.Parse(s) as Dictionary<string, object>;
        return root != null && root.ContainsKey("Object") ? root["Object"] as object[] : null;
    }
    static bool DalOk(ModemApi z, string resp, out string err)
    {
        err = "";
        if (resp == null) { err = z.LastError.Length > 0 ? z.LastError : "yanıt yok"; return false; }
        Dictionary<string, object> r = z.Parse(resp) as Dictionary<string, object>;
        string res = r != null && r.ContainsKey("result") ? Convert.ToString(r["result"]) : "";
        if (res == "ZCFG_SUCCESS") return true;
        err = (r != null && r.ContainsKey("ReplyMsg") ? Convert.ToString(r["ReplyMsg"]) : "") + (res.Length > 0 ? " " + res : ""); if (err.Trim().Length == 0) err = "beklenmeyen yanıt";
        return false;
    }
    void CutDevice(string mac, bool cut)
    {
        ModemApi z = modem; if (z == null || !modemLogged) { Toast("Önce modem girişi yap (⚙ → Modem girişi)."); return; }
        mac = NormMac(mac); if (!Regex.IsMatch(mac, "^[0-9A-F]{2}(-[0-9A-F]{2}){5}$")) return;
        string nm = DevName(mac); string err; string r;
        try
        {
            if (cut)
            {
                object[] objs = DalObjects(z, "paren_ctl");
                bool en = false;
                if (objs != null) foreach (object oo in objs) { Dictionary<string, object> o = oo as Dictionary<string, object>; if (o != null && o.ContainsKey("PrentalCtlEnable")) { try { en = Convert.ToBoolean(o["PrentalCtlEnable"]); } catch { } } }
                if (!en)
                {
                    Dictionary<string, object> g = new Dictionary<string, object>(); g["PrentalCtlEnable"] = true;
                    r = z.Send("PUT", "paren_ctl", g, null); if (!DalOk(z, r, out err)) { Toast("Modem ebeveyn denetimi açılamadı: " + err); return; }
                }
                Dictionary<string, object> p = new Dictionary<string, object>();
                p["pcpEnable"] = true; p["pcpName"] = "AgW-" + mac.Replace("-", "").Substring(6);
                p["MACAddressList"] = mac.Replace('-', ':').ToLowerInvariant();
                p["Days"] = "Mon,Tue,Wed,Thu,Fri,Sat,Sun"; p["TimeRangeList"] = "00:00-23:59"; p["TimeType"] = "Normal"; p["TimeEnable"] = "1";
                p["ServicePolicy"] = "Block"; p["UrlPolicy"] = "Block"; p["WebRedirect"] = 0; p["URLFilter"] = ""; p["NetworkServiceList"] = "";
                r = z.Send("POST", "paren_ctl", p, null);
                if (!DalOk(z, r, out err)) { Toast(nm + " kesilemedi: " + err); return; }
                Toast(nm + " · internet kesildi");
            }
            else
            {
                ReadCuts(); string idx; if (!cutIdx.TryGetValue(mac, out idx) || idx.Length == 0) { Toast("Bu cihaz için kesme kuralı bulunamadı."); return; }
                r = z.Send("DELETE", "paren_ctl", null, "&Index=" + Uri.EscapeDataString(idx));
                if (!DalOk(z, r, out err)) { Toast(nm + " açılamadı: " + err); return; }
                Toast(nm + " · internet açıldı");
            }
        }
        catch (Exception ex) { Toast("Modem hatası: " + ex.Message); LogErr("cut", ex); return; }
        finally { ReadCuts(); ApplyDevFlags(); PushInfo(true); }
    }
    string DevName(string mac)
    {
        string n; if (prefs.names.TryGetValue(mac, out n)) return n;
        lock (devs) { Dictionary<string, object> d = devs.FirstOrDefault(x => Convert.ToString(x["mac"]) == mac); if (d != null) return Convert.ToString(d["n"]); }
        return mac;
    }
    void RenameDevice(string mac, string name)
    {
        mac = NormMac(mac); if (!Regex.IsMatch(mac, "^[0-9A-F]{2}(-[0-9A-F]{2}){5}$")) return;
        name = Regex.Replace(name ?? "", "[\\r\\n\\t]", " ").Trim(); if (name.Length > 32) name = name.Substring(0, 32);
        if (name.Length == 0) prefs.names.Remove(mac); else prefs.names[mac] = name;
        SavePrefs(); ApplyDevFlags(); PushInfo(true);
    }
    // refresh name / cut flags on the current device list without rescanning
    void ApplyDevFlags()
    {
        lock (devs)
        {
            foreach (Dictionary<string, object> d in devs)
            {
                string mac = Convert.ToString(d["mac"]);
                string orig = d.ContainsKey("orig") ? Convert.ToString(d["orig"]) : Convert.ToString(d["n"]);
                d["orig"] = orig; string cn; d["n"] = mac.Length > 0 && prefs.names.TryGetValue(mac, out cn) ? cn : orig;
                d["custom"] = mac.Length > 0 && prefs.names.ContainsKey(mac);
                d["cut"] = mac.Length > 0 && cutMacs.Contains(mac);
                string dip = Convert.ToString(d["ip"]); bool onTp = tplState == "ok" && dip.StartsWith(TplPrefix()); double rt;
                d["canLimit"] = onTp && !d.ContainsKey("router") && !d.ContainsKey("modem") && mac.Length > 0;
                d["rate"] = onTp && mac.Length > 0 && tplRate.TryGetValue(mac, out rt) ? (object)rt : null;
                int lim; d["limit"] = !tplLimitedIps.Contains(dip) ? 0 : (prefs.tplLimits.TryGetValue(mac, out lim) ? lim : -1);
                d["canCut"] = modemLogged && Convert.ToString(d["net"]) == "Modem" && !d.ContainsKey("self") && !d.ContainsKey("router") && !d.ContainsKey("modem") && mac.Length > 0;
            }
        }
    }
    // tag scanned + modem-listed devices with vendor and network, mark the routers and this PC
    void DecorateDevices(List<Dictionary<string, object>> found, string gw, Dictionary<string, string> arp, bool wired)
    {
        string mh = ModemHost(); bool onModem = gw != null && gw == mh;
        string here = onModem ? "Modem" : (wired ? "Kablo" : NetLabel(CurSsid()));
        string gwMac = gw != null && arp.ContainsKey(gw) ? arp[gw] : "";
        if (modemLogged) ReadCuts();
        List<Dictionary<string, object>> drop = new List<Dictionary<string, object>>();
        for (int i = 0; i < found.Count; i++)
        {
            Dictionary<string, object> d = found[i]; string mac = NormMac(Convert.ToString(d["mac"])); d["mac"] = mac;
            string ip = Convert.ToString(d["ip"]);
            bool fromModem = d.ContainsKey("src");
            d["net"] = fromModem || onModem ? "Modem" : here;
            d["v"] = Vendor(mac);
            if (i == 0) d["self"] = true;
            if (gw != null && ip == gw)
            {
                if (onModem) { d["modem"] = true; d["n"] = "Modem"; }
                else { d["router"] = true; d["n"] = (d["v"].ToString().Length > 0 && d["v"].ToString() != "Rastgele MAC" ? d["v"] + " router" : "Router"); }
            }
            else if (mh != null && ip == mh) { d["modem"] = true; d["n"] = "Modem"; }
            // the router's own WAN side as seen by the modem: same MAC except the last byte
            if (!onModem && fromModem && gwMac.Length == 17 && mac.Length == 17 && mac.Substring(0, 14) == gwMac.Substring(0, 14)) drop.Add(d);
        }
        foreach (Dictionary<string, object> d in drop) found.Remove(d);
        if (!onModem && mh != null && !found.Any(d => Convert.ToString(d["ip"]) == mh))
        {
            Dictionary<string, object> m = new Dictionary<string, object>(); m["ip"] = mh; m["mac"] = ""; m["n"] = "Modem"; m["net"] = "Modem"; m["v"] = "Modem"; m["modem"] = true; found.Add(m);
        }
        foreach (Dictionary<string, object> d in found) d.Remove("orig");
    }
}
