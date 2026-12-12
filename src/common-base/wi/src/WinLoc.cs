// WinLoc.cs - Windy: gerçek konum Windows Konum Hizmeti'nden (Wi-Fi tabanlı) alınır.
// Sıra: 1) Windows konumu (izin verilmişse ve başarılıysa) -> loc'a yazılır, etiket ve hava durumu bunu gösterir
//       2) alınamazsa son kayıtlı loc (ör. Görünüm ayarlarında yazılan şehir)  3) IP yalnızca hiç loc yokken (ilk kurulum, sayfa tarafı)
// Başlangıçta ve ~30 dakikada bir yenilenir. İzin kapalıysa hiçbir izin penceresi açılmaz, sessizce vazgeçilir.
// Harita görünümüne dokunulmaz.
using System;
using System.Globalization;
using System.IO;
using System.Net;
using System.Reflection;
using System.Threading;
using System.Collections.Generic;
using System.Web.Script.Serialization;
using Microsoft.Win32;

static class WinLoc
{
    static System.Windows.Forms.Timer timer;
    static int busy;
    public static void Start()
    {
        if (timer != null) return;
        timer = new System.Windows.Forms.Timer(); timer.Interval = 30 * 60 * 1000;
        timer.Tick += delegate { Refresh(); };
        timer.Start();
        System.Windows.Forms.Timer first = new System.Windows.Forms.Timer(); first.Interval = 4000;
        first.Tick += delegate { first.Stop(); first.Dispose(); Refresh(); };
        first.Start();
    }
    static bool freshNext;
    // Yenileme tuşu: taze Windows konumu iste; bitince done çağrılır (başarısızsa kayıtlı konum aynen kalır).
    public static void RefreshFresh(Action done)
    {
        if (Interlocked.CompareExchange(ref busy, 1, 0) != 0) { if (done != null) done(); return; }
        freshNext = true;
        RefreshCore(done);
    }
    public static void Refresh()
    {
        if (Interlocked.CompareExchange(ref busy, 1, 0) != 0) return;
        RefreshCore(null);
    }
    static void RefreshCore(Action done)
    {
        Thread t = new Thread(delegate ()
        {
            try
            {
                if (!Allowed()) { Log("location not allowed"); return; }
                double lat, lon;
                if (!GetPosition(out lat, out lon)) { Log("no position"); return; }
                string src; double acc;
                GetQuality(out src, out acc);
                // Windows bazen Wi-Fi yerine IP tabanlı kaba bir konum döndürür (ör. ilçe merkezi). Bu gerçek konum sayılmaz:
                // kaynak Wi-Fi/GPS değilse ya da doğruluk 5 km'den kötüyse yazılmaz, son kayıtlı konum kalır.
                if ((src.Length > 0 && src != "WiFi" && src != "Satellite" && src != "Cellular") || acc > 5000)
                { Log("skip src=" + src + " acc=" + acc.ToString("0", CultureInfo.InvariantCulture)); return; }
                string name = ReverseName(lat, lon);
                Dictionary<string, object> cur = CurrentLoc();
                if (name.Length == 0 && cur != null && cur.ContainsKey("name")) name = Convert.ToString(cur["name"]);
                var l = new Dictionary<string, object> { { "name", name }, { "lat", Math.Round(lat, 5) }, { "lon", Math.Round(lon, 5) }, { "src", "win" } };
                ThemeSync.SaveLoc(new JavaScriptSerializer().Serialize(l));
                Log("ok " + lat.ToString("0.#####", CultureInfo.InvariantCulture) + "," + lon.ToString("0.#####", CultureInfo.InvariantCulture) + " " + name);
            }
            catch (Exception ex) { Log("err " + ex.Message); }
            finally { Interlocked.Exchange(ref busy, 0); try { if (done != null) done(); } catch { } }
        });
        t.IsBackground = true; t.SetApartmentState(ApartmentState.MTA); t.Start();
    }
    static void Log(string s) { try { File.AppendAllText(Path.Combine(ThemeSync.Dir, "winloc.log"), DateTime.Now.ToString("HH:mm:ss") + " " + s + "\r\n"); } catch { } }
    // Konum izni: makine ve kullanıcı ayarı "Allow" olmalı; "Deny" ise ya da ayar yoksa istek yapılmaz (izin penceresi açılmasın).
    static bool Allowed()
    {
        try
        {
            string k = @"SOFTWARE\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\location";
            string m = Val(Registry.LocalMachine, k), u = Val(Registry.CurrentUser, k);
            string np = Val(Registry.CurrentUser, k + @"\NonPackaged");
            if (m != null && !m.Equals("Allow", StringComparison.OrdinalIgnoreCase)) return false;
            if (u != null && !u.Equals("Allow", StringComparison.OrdinalIgnoreCase)) return false;
            if (np != null && !np.Equals("Allow", StringComparison.OrdinalIgnoreCase)) return false;
            return m != null || u != null;
        }
        catch { return false; }
    }
    static string Val(RegistryKey root, string sub)
    {
        using (RegistryKey k = root.OpenSubKey(sub)) { if (k == null) return null; object v = k.GetValue("Value"); return v == null ? null : Convert.ToString(v); }
    }
    static Dictionary<string, object> CurrentLoc()
    {
        try
        {
            var d = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(File.ReadAllText(ThemeSync.FilePath));
            object l; if (d != null && d.TryGetValue("loc", out l)) return l as Dictionary<string, object>;
        }
        catch { }
        return null;
    }
    // WinRT Geolocator yansıma ile çağrılır (ek başvuru derlemesi gerekmez).
    static bool GetPosition(out double lat, out double lon)
    {
        lat = lon = 0;
        try
        {
            Type gt = Type.GetType("Windows.Devices.Geolocation.Geolocator, Windows.Devices.Geolocation, ContentType=WindowsRuntime");
            if (gt == null) return false;
            object g = Activator.CreateInstance(gt);
            object op;
            MethodInfo fresh = freshNext ? gt.GetMethod("GetGeopositionAsync", new Type[] { typeof(TimeSpan), typeof(TimeSpan) }) : null;
            freshNext = false;
            // yenileme tuşu: önbellekteki konumu kullanma (maximumAge = 0), en çok 20 sn bekle
            if (fresh != null) op = fresh.Invoke(g, new object[] { TimeSpan.Zero, TimeSpan.FromSeconds(20) });
            else op = gt.GetMethod("GetGeopositionAsync", Type.EmptyTypes).Invoke(g, null);
            object pos = AwaitOp(op, Type.GetType("Windows.Devices.Geolocation.Geoposition, Windows.Devices.Geolocation, ContentType=WindowsRuntime"));
            if (pos == null) return false;
            dynamic coord = ((dynamic)pos).Coordinate;
            lat = Convert.ToDouble(coord.Latitude, CultureInfo.InvariantCulture);
            lon = Convert.ToDouble(coord.Longitude, CultureInfo.InvariantCulture);
            try { lastSrc = Convert.ToString(coord.PositionSource); } catch { lastSrc = ""; }
            try { lastAcc = Convert.ToDouble(coord.Accuracy, CultureInfo.InvariantCulture); } catch { lastAcc = 0; }
            return !(lat == 0 && lon == 0) && Math.Abs(lat) <= 90 && Math.Abs(lon) <= 180;
        }
        catch (Exception ex) { Log("geo " + (ex.InnerException ?? ex).Message); return false; }
    }
    static string lastSrc = ""; static double lastAcc = 0;
    static void GetQuality(out string src, out double acc) { src = lastSrc ?? ""; acc = lastAcc; }
    static object AwaitOp(object op, Type resultType)
    {
        Type ext = typeof(System.WindowsRuntimeSystemExtensions);
        MethodInfo m = null;
        foreach (MethodInfo x in ext.GetMethods())
            if (x.Name == "AsTask" && x.IsGenericMethodDefinition && x.GetParameters().Length == 1 && x.GetParameters()[0].ParameterType.Name.StartsWith("IAsyncOperation")) { m = x; break; }
        object task = m.MakeGenericMethod(resultType).Invoke(null, new object[] { op });
        Type tt = task.GetType();
        if (!(bool)tt.GetMethod("Wait", new Type[] { typeof(int) }).Invoke(task, new object[] { 30000 })) return null;
        return tt.GetProperty("Result").GetValue(task, null);
    }
    // Ters coğrafi kodlama: Nominatim zoom 16. Ad, kasaba/mahalle düzeyinde seçilir; ilçe adı ancak daha özel bir ad yoksa kullanılır.
    // Yerleşim alanı adı (residential) kasaba adıyla başlıyorsa ve il/ilçe adı değilse o kullanılır. Olmazsa BigDataCloud.
    static string ReverseName(double lat, double lon)
    {
        string la = lat.ToString("0.#####", CultureInfo.InvariantCulture), lo = lon.ToString("0.#####", CultureInfo.InvariantCulture);
        try
        {
            var d = GetJson("https://nominatim.openstreetmap.org/reverse?format=jsonv2&zoom=16&accept-language=tr&lat=" + la + "&lon=" + lo);
            object a; var ad = d != null && d.TryGetValue("address", out a) ? a as Dictionary<string, object> : null;
            if (ad != null)
            {
                string prov = S(ad, "province"), city = S(ad, "city"), town = S(ad, "town"), res = S(ad, "residential");
                if (prov == "İstanbul" || city == "İstanbul") return "İstanbul";
                if (res.Length > 0 && res != prov && res != city && res != town && town.Length > 0 && res.StartsWith(town, StringComparison.OrdinalIgnoreCase))
                {
                    // "… Adası …" yerleşim adlarında ada adı yeter: " Adası" sonrasını at
                    int ia = res.IndexOf(" Adası", StringComparison.Ordinal);
                    if (ia > 0) res = res.Substring(0, ia + " Adası".Length);
                    return res;
                }
                string t = First(S(ad, "village"), town, city, S(ad, "municipality"), prov, S(ad, "state"));
                if (t.Length > 0) return t;
            }
        }
        catch { }
        try
        {
            var d = GetJson("https://api.bigdatacloud.net/data/reverse-geocode-client?latitude=" + la + "&longitude=" + lo + "&localityLanguage=tr");
            if (d != null) { string t = First(S(d, "locality"), S(d, "city"), S(d, "principalSubdivision")); if (t.Length > 0) return t; }
        }
        catch { }
        return "";
    }
    static string S(Dictionary<string, object> d, string k) { object v; return d.TryGetValue(k, out v) && v != null ? Convert.ToString(v) : ""; }
    static string First(params string[] a) { foreach (string s in a) if (!string.IsNullOrEmpty(s)) return s; return ""; }
    static Dictionary<string, object> GetJson(string url)
    {
        ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072;
        HttpWebRequest r = (HttpWebRequest)WebRequest.Create(url);
        r.UserAgent = "LumetraWidgets/1.0"; r.Timeout = 8000;
        using (WebResponse p = r.GetResponse()) using (StreamReader sr = new StreamReader(p.GetResponseStream(), System.Text.Encoding.UTF8))
            return new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(sr.ReadToEnd());
    }
}
