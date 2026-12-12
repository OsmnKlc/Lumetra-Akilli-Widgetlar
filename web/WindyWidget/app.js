(function () {
  var REFRESH_MS = 15 * 60 * 1000;
  var HOURS = 72;
  // Konum: theme.json "loc" tek kaynaktır (yalnızca tepsideki "Görünüm ayarları…" şehir alanı yazar).
  // IP ile algılama YALNIZCA hiç konum kaydedilmemiş ilk kurulumda bir kez çalışır; sonuç loc olarak kaydedilir, sonra bir daha hiç IP aranmaz.
  var LOC_DEF = { name: 'İstanbul', lat: 41.015, lon: 28.979 };
  var LAT = LOC_DEF.lat, LON = LOC_DEF.lon, LOC_NAME = LOC_DEF.name, MAP_LAT = LAT, LOC_MANUAL = false, lastSelf = 0;
  var WINDY_SITE = '';
  function validLoc(l) { return !!l && isFinite(parseFloat(l.lat)) && isFinite(parseFloat(l.lon)) && Math.abs(l.lat) <= 90 && Math.abs(l.lon) <= 180; }
  function setLoc(l, manual) {
    LAT = +parseFloat(l.lat).toFixed(5); LON = +parseFloat(l.lon).toFixed(5); LOC_NAME = l.name || ''; LOC_MANUAL = !!manual;
    MAP_LAT = LAT;
    WINDY_SITE = 'https://www.windy.com/' + LAT + '/' + LON + '?wind,' + LAT + ',' + LON + ',9';
    var a = document.getElementById('s-loc'); if (a) a.textContent = LOC_NAME;
    try { labelText(); } catch (e0) { var b = document.querySelector('#e-head .loc span'); if (b) b.textContent = LOC_NAME; }
  }
  // kaydet: ana bilgisayar theme.json içindeki "loc" girdisini (diğer anahtarları koruyarak) günceller
  function saveLoc(l) {
    lastSelf = Date.now();
    try { localStorage.setItem('wpManLoc', JSON.stringify({ name: l.name || '', lat: +parseFloat(l.lat).toFixed(5), lon: +parseFloat(l.lon).toFixed(5) })); } catch (e) {}
    post('setloc:' + JSON.stringify({ name: l.name || '', lat: +parseFloat(l.lat).toFixed(5), lon: +parseFloat(l.lon).toFixed(5) }));
  }
  // sayfa yeniden yüklenmeden yeni konuma geç (harita görünümüne dokunulmaz; kullanıcı haritada serbestçe gezinmeye devam eder)
  function liveLoc(l) {
    lastSelf = Date.now();
    setLoc(l, true);
    try { localStorage.setItem('wpManLoc', JSON.stringify({ name: l.name || '', lat: LAT, lon: LON })); } catch (e) {}
    try { fetchData(); } catch (e) {}
  }
  // yalnızca hiç konum kaydedilmemişken (ilk kurulum) bir kez çağrılır
  function autoLoc(cb) {
    function done(l) { cb(validLoc(l) ? l : null); }
    function j(u) { return fetch(u, { cache: 'no-store' }).then(function (r) { if (!r.ok) throw new Error('HTTP ' + r.status); return r.json(); }); }
    j('https://ipapi.co/json/').then(function (d) { if (!d || !isFinite(d.latitude)) throw new Error('bad'); done({ name: d.city, lat: d.latitude, lon: d.longitude }); })
      .catch(function () { j('https://ipwho.is/').then(function (d) { done(d && d.success !== false ? { name: d.city, lat: d.latitude, lon: d.longitude } : null); }).catch(function () { done(null); }); });
  }
  function resolveLoc(cb) {
    var fired = false;
    function use(l, man) { setLoc(l, man); cb(); }
    function go() {
      if (fired) return; fired = true;
      var m = window.__wpLoc;   // geçerli konum = theme.json'daki loc; null = dosyada loc yok; undefined = dosya henüz okunmadı
      var c = null; try { c = JSON.parse(localStorage.getItem('wpManLoc') || 'null'); } catch (e) {}
      if (validLoc(m)) return use(m, true);
      if (validLoc(c)) return use(c, true);                  // dosyada loc yoksa son bilinen konumu göster, geri yazma, IP'ye bakma
      if (m === undefined) return use(LOC_DEF, false);         // dosya zamanında okunamadı: geçici varsayılan, algılama yok, kayıt yok
      autoLoc(function (l) { if (l) { saveLoc(l); use(l, true); } else use(LOC_DEF, false); });
    }
    if (window.__wpLoc !== undefined) return go();
    window.addEventListener('wptheme', go);
    setTimeout(go, 2500);
  }
  // theme.json "loc" değişirse (Windows konumu, Görünüm ayarları) etiket ve hava durumu yerinde güncellenir; harita asla kod tarafından oynatılmaz.
  // Sayfa kendisi loc yazmaz (ilk kurulumdaki tek IP sonucu hariç): eski bir kopyanın yeni Windows konumunu ezmesi böylece engellenir.
  function syncLoc(m) {
    if (!validLoc(m)) return;
    var nm = m.name || '';
    if (+parseFloat(m.lat).toFixed(4) !== LAT || +parseFloat(m.lon).toFixed(4) !== LON || (nm && nm !== LOC_NAME)) liveLoc(m);
  }
  window.addEventListener('wptheme', function (e) { syncLoc(e.detail && e.detail.loc); });
  // güvenlik ağı: olay kaçarsa theme.json'daki loc 3 sn'de bir denetlenir
  setInterval(function () { syncLoc(window.__wpLoc); }, 3000);
  // ---- Konum = haritadaki nokta. Harita durunca (kaydırma/yakınlaştırma bittikten ~0,9 sn sonra) merkez alınır; tıklanan nokta bir sonraki kaydırmaya kadar geçerlidir.
  // Üst etiket bu noktanın yer adını ve o anki sıcaklık/durumunu gösterir; kartın hava durumu da aynı nokta için yerinde yenilenir. Kod haritayı asla oynatmaz.
  var WX_SHORT = '';
  function labelText() {
    var b = document.querySelector('#e-head .loc span'); if (!b) return;
    b.textContent = LOC_NAME + (WX_SHORT ? ' · ' + WX_SHORT : '');
    b.style.display = 'inline-block'; b.style.maxWidth = '190px'; b.style.overflow = 'hidden'; b.style.textOverflow = 'ellipsis'; b.style.whiteSpace = 'nowrap'; b.style.verticalAlign = 'bottom';
  }
  var DAYS_LONG = ['Pazar', 'Pazartesi', 'Salı', 'Çarşamba', 'Perşembe', 'Cuma', 'Cumartesi'];
  var DAYS_SHORT = ['Paz', 'Pzt', 'Sal', 'Çar', 'Per', 'Cum', 'Cmt'];
  var DIRS = ['K', 'KD', 'D', 'GD', 'G', 'GB', 'B', 'KB'];

  var $ = function (id) { return document.getElementById(id); };
  var overlay = localStorage.getItem('overlay') || 'wind';
  var hourly = [];
  var sel = 0;
  var playing = null;
  var rawHourly = [];
  var calStart = null, calEnd = null;
  var mapTs = null, wantTs = null, retries = 0, retryT = null, lastSent = 0, sendT = null;
  var expanded = false;
  var mapLoaded = false;
  var astro = { rise: null, set: null, daySec: null, moonrise: null, moonset: null, phaseFrac: null, illum: null, waxing: true, name: '—' };

  function post(m) { try { if (window.chrome && chrome.webview) chrome.webview.postMessage(m); } catch (e) {} }

  /* ---------- SunCalc-style astronomy (Meeus; fallback + illumination) ---------- */
  var PI = Math.PI, rad = PI / 180, dayMs = 86400000, J1970 = 2440588, J2000 = 2451545;
  var eObl = rad * 23.4397;
  function toJulian(d) { return d.valueOf() / dayMs - 0.5 + J1970; }
  function fromJulian(j) { return new Date((j + 0.5 - J1970) * dayMs); }
  function toDays(d) { return toJulian(d) - J2000; }
  function siderealTime(d, lw) { return rad * (280.16 + 360.9856235 * d) - lw; }
  function rightAscension(l, b) { return Math.atan2(Math.sin(l) * Math.cos(eObl) - Math.tan(b) * Math.sin(eObl), Math.cos(l)); }
  function declination(l, b) { return Math.asin(Math.sin(b) * Math.cos(eObl) + Math.cos(b) * Math.sin(eObl) * Math.sin(l)); }
  function solarMeanAnomaly(d) { return rad * (357.5291 + 0.98560028 * d); }
  function eclipticLongitude(M) {
    var C = rad * (1.9148 * Math.sin(M) + 0.02 * Math.sin(2 * M) + 0.0003 * Math.sin(3 * M));
    var P = rad * 102.9372;
    return M + C + P + PI;
  }
  function sunCoords(d) {
    var M = solarMeanAnomaly(d), L = eclipticLongitude(M);
    return { dec: declination(L, 0), ra: rightAscension(L, 0) };
  }
  function moonCoords(d) {
    var L = rad * (218.316 + 13.176396 * d);
    var M = rad * (134.963 + 13.064993 * d);
    var F = rad * (93.272 + 13.229350 * d);
    var l = L + rad * 6.289 * Math.sin(M);
    var b = rad * 5.128 * Math.sin(F);
    var dist = 385001 - 20905 * Math.cos(M);
    return { ra: rightAscension(l, b), dec: declination(l, b), dist: dist };
  }
  function astroRefraction(h) {
    if (h < 0) h = 0;
    return 0.0002967 / Math.tan(h + 0.00312536 / (h + 0.08901179));
  }
  function altitude(H, phi, dec) { return Math.asin(Math.sin(phi) * Math.sin(dec) + Math.cos(phi) * Math.cos(dec) * Math.cos(H)); }
  function azimuth(H, phi, dec) { return Math.atan2(Math.sin(H), Math.cos(H) * Math.sin(phi) - Math.tan(dec) * Math.cos(phi)); }
  function hourAngle(h, phi, dec) { return Math.acos((Math.sin(h) - Math.sin(phi) * Math.sin(dec)) / (Math.cos(phi) * Math.cos(dec))); }
  function getMoonIllumination(date) {
    var d = toDays(date || new Date());
    var s = sunCoords(d), m = moonCoords(d);
    var sdist = 149598000;
    var phi = Math.acos(Math.sin(s.dec) * Math.sin(m.dec) + Math.cos(s.dec) * Math.cos(m.dec) * Math.cos(s.ra - m.ra));
    var inc = Math.atan2(sdist * Math.sin(phi), m.dist - sdist * Math.cos(phi));
    var angle = Math.atan2(Math.cos(s.dec) * Math.sin(s.ra - m.ra),
      Math.sin(s.dec) * Math.cos(m.dec) - Math.cos(s.dec) * Math.sin(m.dec) * Math.cos(s.ra - m.ra));
    return {
      fraction: (1 + Math.cos(inc)) / 2,
      phase: 0.5 + 0.5 * inc * (angle < 0 ? -1 : 1) / Math.PI,
      angle: angle
    };
  }
  function hoursLater(date, h) { return new Date(date.valueOf() + h * dayMs / 24); }
  function getMoonTimes(date, lat, lng) {
    var t = new Date(date);
    t.setHours(0, 0, 0, 0);
    var hc = 0.133 * rad, h0 = moonPos(t, lat, lng).alt - hc, h1, h2, rise, set, a, b, xe, ye, d, roots, x1, x2, dx;
    for (var i = 1; i <= 24; i += 2) {
      h1 = moonPos(hoursLater(t, i), lat, lng).alt - hc;
      h2 = moonPos(hoursLater(t, i + 1), lat, lng).alt - hc;
      a = (h0 + h2) / 2 - h1;
      b = (h2 - h0) / 2;
      xe = -b / (2 * a);
      ye = (a * xe + b) * xe + h1;
      d = b * b - 4 * a * h1;
      roots = 0;
      if (d >= 0) {
        dx = Math.sqrt(d) / (Math.abs(a) * 2);
        x1 = xe - dx; x2 = xe + dx;
        if (Math.abs(x1) <= 1) roots++;
        if (Math.abs(x2) <= 1) roots++;
        if (x1 < -1) x1 = x2;
      }
      if (roots === 1) {
        if (h0 < 0) rise = i + x1; else set = i + x1;
      } else if (roots === 2) {
        rise = i + (ye < 0 ? x2 : x1);
        set = i + (ye < 0 ? x1 : x2);
      }
      if (rise && set) break;
      h0 = h2;
    }
    var out = { rise: null, set: null };
    if (rise) out.rise = hoursLater(t, rise);
    if (set) out.set = hoursLater(t, set);
    return out;
  }
  function moonPos(date, lat, lng) {
    var lw = rad * -lng, phi = rad * lat, d = toDays(date), c = moonCoords(d), H = siderealTime(d, lw) - c.ra;
    var h = altitude(H, phi, c.dec);
    h = h + astroRefraction(h);
    return { az: azimuth(H, phi, c.dec), alt: h };
  }
  function getSunTimes(date, lat, lng) {
    var lw = rad * -lng, phi = rad * lat;
    var d = toDays(date);
    function julianCycle() { return Math.round(d - 0.0009 - lw / (2 * PI)); }
    function approxTransit(ht, lw, n) { return 0.0009 + (ht + lw) / (2 * PI) + n; }
    function solarTransit(ds, M, L) { return J2000 + ds + 0.0053 * Math.sin(M) - 0.0069 * Math.sin(2 * L); }
    function getSet(h, phi, dec, lw, n, M, L) {
      var w = hourAngle(h, phi, dec), a = approxTransit(w, lw, n);
      return solarTransit(a, M, L);
    }
    var n = julianCycle(), M, L, dec, Jnoon, Jset, Jrise;
    var ds = approxTransit(0, lw, n);
    M = solarMeanAnomaly(ds);
    L = eclipticLongitude(M);
    dec = declination(L, 0);
    Jnoon = solarTransit(ds, M, L);
    Jset = getSet(-0.833 * rad, phi, dec, lw, n, M, L);
    Jrise = Jnoon - (Jset - Jnoon);
    return { rise: fromJulian(Jrise), set: fromJulian(Jset), noon: fromJulian(Jnoon) };
  }

  function phaseName(phase) {
    var p = ((phase % 1) + 1) % 1;
    if (p < 0.03 || p >= 0.97) return 'Yeni Ay';
    if (p < 0.22) return 'Büyüyen hilal';
    if (p < 0.28) return 'İlk dördün';
    if (p < 0.47) return 'Büyüyen ay';
    if (p < 0.53) return 'Dolunay';
    if (p < 0.72) return 'Küçülen şişkin ay';
    if (p < 0.78) return 'Son dördün';
    return 'Küçülen hilal';
  }

  /* ---------- drawn moon (illumination + waxing/waning + glow + craters) ---------- */
  var CRATERS = [
    { x: -0.18, y: -0.22, r: 0.16, a: 0.16 },
    { x: 0.22, y: -0.08, r: 0.11, a: 0.13 },
    { x: -0.05, y: 0.28, r: 0.13, a: 0.14 },
    { x: 0.32, y: 0.22, r: 0.08, a: 0.12 },
    { x: -0.34, y: 0.08, r: 0.09, a: 0.11 },
    { x: 0.08, y: -0.38, r: 0.07, a: 0.10 },
    { x: -0.28, y: -0.42, r: 0.06, a: 0.10 }
  ];

  /* Slimmer crescents so ~35% reads as a thin hilal, not a half moon. */
  function visualFrac(f) {
    f = Math.max(0, Math.min(1, f));
    if (f <= 0.5) return Math.pow(f, 1.38);
    return 1 - Math.pow(1 - f, 1.38);
  }
  function moonLitPath(ctx, cx, cy, R, frac, waxing) {
    var f = Math.max(0, Math.min(1, frac));
    if (f <= 0.015) return false;
    ctx.beginPath();
    if (f >= 0.985) { ctx.arc(cx, cy, R, 0, PI * 2); return true; }
    var c = 2 * f - 1;
    var rx = Math.max(Math.abs(c) * R, 0.15);
    var lightRight = !!waxing;
    if (lightRight) ctx.arc(cx, cy, R, -PI / 2, PI / 2, false);
    else ctx.arc(cx, cy, R, -PI / 2, PI / 2, true);
    var anti = lightRight ? (c < 0) : (c > 0);
    ctx.ellipse(cx, cy, rx, R, 0, PI / 2, -PI / 2, anti);
    ctx.closePath();
    return true;
  }

  function drawMoon(canvas, frac, waxing, mode) {
    if (!canvas) return;
    var css = canvas.clientWidth || 16;
    var dpr = Math.min(2, window.devicePixelRatio || 1);
    var W = Math.max(16, Math.round(css * dpr));
    if (canvas.width !== W) { canvas.width = W; canvas.height = W; }
    var ctx = canvas.getContext('2d');
    ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
    ctx.clearRect(0, 0, css, css);
    var cx = css / 2, cy = css / 2, R = css * 0.36;
    var pale = mode === 'pale';
    var dusk = mode === 'dusk';
    var vf = visualFrac(frac);

    var glowA0 = pale ? 0.10 : dusk ? 0.32 : 0.28;
    var glow = ctx.createRadialGradient(cx, cy, R * 0.45, cx, cy, R * 1.55);
    glow.addColorStop(0, dusk ? 'rgba(255,210,170,' + glowA0 + ')' : 'rgba(236,226,196,' + glowA0 + ')');
    glow.addColorStop(0.5, dusk ? 'rgba(255,180,130,0.10)' : 'rgba(236,226,196,' + (pale ? 0.04 : 0.08) + ')');
    glow.addColorStop(1, 'rgba(236,226,196,0)');
    ctx.fillStyle = glow;
    ctx.beginPath(); ctx.arc(cx, cy, R * 1.55, 0, PI * 2); ctx.fill();

    ctx.save();
    ctx.beginPath(); ctx.arc(cx, cy, R, 0, PI * 2); ctx.clip();
    if (pale) {
      ctx.globalAlpha = 0.22;
      ctx.fillStyle = 'rgba(160,175,195,0.9)';
      ctx.fillRect(cx - R, cy - R, R * 2, R * 2);
      ctx.globalAlpha = 1;
    } else {
      var ug = ctx.createRadialGradient(cx - R * 0.2, cy - R * 0.25, R * 0.1, cx, cy, R);
      ug.addColorStop(0, dusk ? '#4a3340' : '#3d4450');
      ug.addColorStop(1, dusk ? '#261820' : '#1a1e26');
      ctx.fillStyle = ug;
      ctx.fillRect(cx - R, cy - R, R * 2, R * 2);
    }
    ctx.restore();

    ctx.save();
    if (moonLitPath(ctx, cx, cy, R, vf, waxing)) {
      ctx.clip();
      var sx = waxing ? cx + R * 0.35 : cx - R * 0.35;
      var lg = ctx.createRadialGradient(sx, cy - R * 0.2, R * 0.15, cx, cy, R * 1.05);
      if (pale) {
        lg.addColorStop(0, '#fbfcff');
        lg.addColorStop(0.5, '#e8eef6');
        lg.addColorStop(1, '#c5d0e0');
      } else if (dusk) {
        lg.addColorStop(0, '#fff3dc');
        lg.addColorStop(0.45, '#f0c9a0');
        lg.addColorStop(1, '#c48962');
      } else {
        lg.addColorStop(0, '#f7f1dc');
        lg.addColorStop(0.45, '#e6d9b4');
        lg.addColorStop(1, '#b9a87a');
      }
      ctx.fillStyle = lg;
      ctx.fillRect(cx - R, cy - R, R * 2, R * 2);
      if (!pale) {
        for (var i = 0; i < CRATERS.length; i++) {
          var cr = CRATERS[i];
          var x = cx + cr.x * R, y = cy + cr.y * R, rr = cr.r * R;
          var cg = ctx.createRadialGradient(x - rr * 0.25, y - rr * 0.25, rr * 0.1, x, y, rr);
          cg.addColorStop(0, 'rgba(90,80,55,' + (cr.a * 0.45) + ')');
          cg.addColorStop(0.7, 'rgba(70,62,42,' + cr.a + ')');
          cg.addColorStop(1, 'rgba(70,62,42,0)');
          ctx.fillStyle = cg;
          ctx.beginPath(); ctx.arc(x, y, rr, 0, PI * 2); ctx.fill();
        }
      }
    }
    ctx.restore();

    if (!pale) {
      ctx.strokeStyle = dusk ? 'rgba(255,220,190,0.28)' : 'rgba(240,228,196,0.28)';
      ctx.lineWidth = Math.max(0.5, css / 40);
      ctx.beginPath(); ctx.arc(cx, cy, R, 0, PI * 2); ctx.stroke();
    }
  }

  var skyState = { period: 'night', wx: 'cloud', code: 3 };
  function paintMoons() {
    var f = astro.illum == null ? 0 : astro.illum;
    var mode = 'night';
    if (skyState.period === 'day') mode = 'pale';
    else if (skyState.period === 'dawn' || skyState.period === 'dusk') mode = 'dusk';
    drawMoon($('moon-s'), f, astro.waxing, mode);
    drawMoon($('moon-e'), f, astro.waxing, 'night');
  }

  function wxKind(code) {
    if (code === 0) return 'clear';
    if (code === 1) return 'part';
    if (code === 2 || code === 3) return 'cloud';
    if (code === 45 || code === 48) return 'fog';
    if ((code >= 51 && code <= 67) || (code >= 80 && code <= 82) || code >= 95) return 'rain';
    if ((code >= 71 && code <= 77) || code === 85 || code === 86) return 'snow';
    return 'cloud';
  }
  function skyPeriod(now) {
    var rise = astro.rise, set = astro.set;
    if (!rise || !set) return skyState.period || 'night';
    var n = now.getTime(), a = rise.getTime(), b = set.getTime();
    if (n >= a - 50 * 60000 && n < a + 35 * 60000) return 'dawn';
    if (n >= b - 35 * 60000 && n < b + 50 * 60000) return 'dusk';
    if (n >= a + 35 * 60000 && n < b - 35 * 60000) return 'day';
    return 'night';
  }
  function applySky(now, code) {
    if (code == null) code = skyState.code;
    skyState.code = code;
    skyState.period = skyPeriod(now || new Date());
    skyState.wx = wxKind(code);
    var el = $('compact');
    if (el) {
      el.setAttribute('data-sky', skyState.period);
      el.setAttribute('data-wx', skyState.wx);
    }
  }

  /* ---------- helpers ---------- */
  function pad(n) { return (n < 10 ? '0' : '') + n; }
  function dir(deg) { return DIRS[Math.round(((deg % 360) / 45)) % 8]; }
  function hm(d) {
    if (!d || isNaN(d.getTime())) return '—';
    return pad(d.getHours()) + ':' + pad(d.getMinutes());
  }
  function parseOmTime(s) {
    if (!s) return null;
    var d = new Date(s);
    return isNaN(d.getTime()) ? null : d;
  }
  function dayLen(sec) {
    if (sec == null || !isFinite(sec)) return '—';
    var m = Math.round(sec / 60);
    return Math.floor(m / 60) + ' sa ' + (m % 60) + ' dk';
  }
  function icon(code, isDay) {
    if (code === 0) return isDay ? '☀️' : '🌙';
    if (code === 1 || code === 2) return isDay ? '🌤️' : '☁️';
    if (code === 3) return '☁️';
    if (code === 45 || code === 48) return '🌫️';
    if (code >= 51 && code <= 57) return '🌦️';
    if ((code >= 61 && code <= 67) || (code >= 80 && code <= 82)) return '🌧️';
    if ((code >= 71 && code <= 77) || code === 85 || code === 86) return '🌨️';
    if (code >= 95) return '⛈️';
    return '⛅';
  }
  function condText(code, isDay) {
    if (code === 0) return isDay ? 'Açık' : 'Açık (gece)';
    if (code === 1) return 'Çoğunlukla açık';
    if (code === 2) return 'Parçalı bulutlu';
    if (code === 3) return 'Bulutlu';
    if (code === 45 || code === 48) return 'Sisli';
    if (code >= 51 && code <= 57) return 'Çisenti';
    if ((code >= 61 && code <= 67) || (code >= 80 && code <= 82)) return 'Yağmurlu';
    if ((code >= 71 && code <= 77) || code === 85 || code === 86) return 'Karlı';
    if (code >= 95) return 'Gök gürültülü';
    return 'Değişken';
  }

  function bez(t, p0, p1, p2) {
    var u = 1 - t;
    return { x: u * u * p0.x + 2 * u * t * p1.x + t * t * p2.x, y: u * u * p0.y + 2 * u * t * p1.y + t * t * p2.y };
  }
  function sunProgress(now) {
    if (!astro.rise || !astro.set) return 0;
    var a = astro.rise.getTime(), b = astro.set.getTime(), n = now.getTime();
    if (b <= a) return 0;
    return Math.max(0, Math.min(1, (n - a) / (b - a)));
  }
  function placeSun(id, t, p0, p1, p2) {
    var el = $(id); if (!el) return;
    var p = bez(t, p0, p1, p2);
    el.setAttribute('transform', 'translate(' + p.x.toFixed(2) + ',' + p.y.toFixed(2) + ')');
    el.setAttribute('opacity', (t <= 0 || t >= 1) ? '0.72' : '1');
  }
  function updateSunArc() {
    var t = sunProgress(new Date());
    placeSun('s-sun', t, { x: 3, y: 12 }, { x: 50, y: 3 }, { x: 94, y: 12 });
    placeSun('e-sun', t, { x: 10, y: 28 }, { x: 100, y: 4 }, { x: 182, y: 28 });
    var prog = $('e-arcprog');
    if (prog) {
      prog.setAttribute('stroke-dasharray', (t * 100).toFixed(1) + ' 100');
    }
  }

  /* ---------- expand / collapse ---------- */
  function applyExpanded(on) {
    expanded = !!on;
    document.body.classList.toggle('expanded', expanded);
    document.body.classList.toggle('collapsed', !expanded);
    var hint = $('ehint');
    if (hint) hint.textContent = expanded ? 'Sürükle: taşı · Köşe: boyutlandır' : 'Sürükle: taşı';
    if (expanded) {
      if (!mapLoaded) loadMap();
      setTimeout(function () { paintMoons(); updateSunArc(); select(sel, false); }, 60);
    } else {
      paintMoons();
      updateSunArc();
    }
    try { report(); } catch (e) {}
  }
  function setExpanded(on) {
    if (expanded === on) { applyExpanded(on); return; }
    applyExpanded(on);
    post(on ? 'exp:1' : 'exp:0');
  }

  /* ---------- map time sync ---------- */
  function sendMapTime() {
    sendT = null; lastSent = Date.now();
    post('maptime:' + (wantTs == null ? 'null' : wantTs));
  }
  function requestMap(ts) {
    wantTs = ts;
    var wait = 150 - (Date.now() - lastSent);
    if (wait <= 0) sendMapTime();
    else if (!sendT) sendT = setTimeout(sendMapTime, wait);
  }
  function onFrame(r) {
    if (!r || !r.ok) {
      if (retries++ < 60) { clearTimeout(retryT); retryT = setTimeout(sendMapTime, 500); }
      return;
    }
    retries = 0;
    mapTs = r.ts;
    var changed = (r.end !== calEnd || r.start !== calStart);
    calStart = r.start; calEnd = r.end;
    if (changed && rawHourly.length) applyRange();
    report();
  }
  if (window.chrome && chrome.webview) {
    chrome.webview.addEventListener('message', function (e) {
      var d = e.data;
      if (typeof d === 'string' && d.indexOf('frame:') === 0) {
        try { onFrame(JSON.parse(d.substring(6))); } catch (ex) {}
      } else if (typeof d === 'string' && d.indexOf('locset:') === 0) {
        try { var pl = JSON.parse(d.substring(7)); if (validLoc(pl)) liveLoc(pl); } catch (ex) {}
      // harita yalnızca görüntüleme içindir: kaydırma/yakınlaştırma/tıklama etiket, hava durumu ya da loc'u değiştirmez
      } else if (typeof d === 'string' && d.indexOf('cfg:') === 0) {
        try {
          var cfg = JSON.parse(d.substring(4));
          applyExpanded(!!cfg.expanded);
        } catch (ex) {}
      }
    });
  }

  function mapSrc() {
    return 'https://embed.windy.com/embed2.html?lat=' + MAP_LAT + '&lon=' + LON +
      '&zoom=9&level=surface&overlay=' + overlay +
      '&product=ecmwf&menu=&message=&marker=&calendar=&pressure=&type=map&location=coordinates&detail=' +
      '&metricWind=km%2Fh&metricTemp=%C2%B0C&radarRange=-1';
  }
  function loadMap() {
    retries = 0; mapTs = null; mapLoaded = true;
    $('map').src = mapSrc();
  }
  $('map').addEventListener('load', function () {
    if (!mapLoaded) return;
    retries = 0;
    if (wantTs == null && hourly.length) wantTs = hourly[sel].t.getTime();
    setTimeout(sendMapTime, 300);
  });

  function setOverlay(ov) {
    overlay = ov;
    try { localStorage.setItem('overlay', ov); } catch (e) {}
    var btns = document.querySelectorAll('.pill');
    for (var i = 0; i < btns.length; i++) btns[i].classList.toggle('on', btns[i].getAttribute('data-ov') === ov);
    if (expanded || mapLoaded) loadMap();
  }

  function stamp() {
    var d = new Date();
    $('upd').textContent = 'güncellendi ' + pad(d.getHours()) + ':' + pad(d.getMinutes());
  }

  function applyIllum(now) {
    var ill = getMoonIllumination(now);
    astro.illum = ill.fraction;
    astro.waxing = ill.phase < 0.5;
    astro.name = phaseName(ill.phase);
    var pct = Math.round(ill.fraction * 100);
    if ($('s-mpct')) $('s-mpct').textContent = '%' + pct;
    if ($('s-phase')) $('s-phase').textContent = astro.name + ' · %' + pct;
    $('e-mpct').textContent = '%' + pct + ' aydınlık';
    $('e-mname').textContent = astro.name;
    if ($('moon-s')) $('moon-s').title = astro.name + ' · %' + pct + ' aydınlık';
    if ($('moon-e')) $('moon-e').title = astro.name + ' · %' + pct + ' aydınlık';
    paintMoons();
  }

  function applyAstroTimes() {
    if ($('s-rise')) $('s-rise').textContent = hm(astro.rise);
    if ($('s-set')) $('s-set').textContent = hm(astro.set);
    $('e-rise').textContent = hm(astro.rise);
    $('e-set').textContent = hm(astro.set);
    $('e-daylen').textContent = astro.daySec != null ? dayLen(astro.daySec) :
      (astro.rise && astro.set ? dayLen((astro.set - astro.rise) / 1000) : '—');
    $('e-mrise').textContent = hm(astro.moonrise);
    $('e-mset').textContent = hm(astro.moonset);
    updateSunArc();
  }

  function fillAstroFallback(now) {
    var day0 = new Date(now.getFullYear(), now.getMonth(), now.getDate());
    var st = getSunTimes(day0, LAT, LON);
    if (!astro.rise) astro.rise = st.rise;
    if (!astro.set) astro.set = st.set;
    if (astro.daySec == null && astro.rise && astro.set) astro.daySec = (astro.set - astro.rise) / 1000;
    var mt = getMoonTimes(day0, LAT, LON);
    if (!astro.moonrise) astro.moonrise = mt.rise;
    if (!astro.moonset) astro.moonset = mt.set;
  }

  function todayIndex(times) {
    var today = new Date();
    var key = today.getFullYear() + '-' + pad(today.getMonth() + 1) + '-' + pad(today.getDate());
    for (var i = 0; i < times.length; i++) if (String(times[i]).indexOf(key) === 0) return i;
    return 0;
  }

  function fetchData() {
    var url = 'https://api.open-meteo.com/v1/forecast?latitude=' + LAT + '&longitude=' + LON +
      '&current=temperature_2m,apparent_temperature,weather_code,wind_speed_10m,wind_direction_10m,is_day' +
      '&hourly=temperature_2m,weather_code,wind_speed_10m,wind_direction_10m,is_day' +
      '&daily=sunrise,sunset,daylight_duration,moonrise,moonset,moon_phase' +
      '&wind_speed_unit=kmh&timezone=auto&forecast_days=5';
    $('refresh').classList.add('spin');
    clearTimeout(fdRetry); fdRetry = null;
    var ac = null, to = null;
    try { ac = new AbortController(); to = setTimeout(function () { try { ac.abort(); } catch (e) {} }, 15000); } catch (e) {}
    return fetch(url, ac ? { cache: 'no-store', signal: ac.signal } : { cache: 'no-store' }).then(function (r) {
      clearTimeout(to);
      if (!r.ok) throw new Error('HTTP ' + r.status);
      return r.json();
    }).then(function (d) {
      if (!d || !d.current || !d.hourly) throw new Error('bad');
      try { localStorage.setItem('omCache', JSON.stringify({ ts: Date.now(), k: LAT + ',' + LON, d: d })); } catch (e) {}
      renderData(d);
      stamp();
    }).catch(function () {
      clearTimeout(to);
      var now = new Date();
      fillAstroFallback(now);
      applyAstroTimes();
      applySky(now);
      applyIllum(now);
      $('upd').textContent = 'bağlantı yok, tekrar denenecek';
      clearTimeout(fdRetry); fdRetry = setTimeout(fetchData, 60000);
    }).then(function () { try { $('refresh').classList.remove('spin'); } catch (e) {} });
  }
  var fdRetry = null;
  function loadCache() {
    try {
      var o = JSON.parse(localStorage.getItem('omCache') || 'null');
      if (o && o.d && o.k === LAT + ',' + LON && Date.now() - o.ts < 12 * 3600000) { renderData(o.d); var t = new Date(o.ts); $('upd').textContent = 'son veri ' + pad(t.getHours()) + ':' + pad(t.getMinutes()); }
    } catch (e) {}
  }
  window.addEventListener('online', function () { setTimeout(fetchData, 1500); });
  function renderData(d) {
    (function (d) {
      var c = d.current, isDay = c.is_day === 1;
      var t = Math.round(c.temperature_2m);
      try { WX_SHORT = t + '° ' + condText(c.weather_code, c.is_day === 1); labelText(); } catch (eL) {}
      var feels = c.apparent_temperature != null ? Math.round(c.apparent_temperature) : t;
      var wtxt = Math.round(c.wind_speed_10m) + ' km/h ' + dir(c.wind_direction_10m);
      var ic = icon(c.weather_code, isDay);
      if ($('s-icon')) $('s-icon').textContent = ic;
      $('e-icon').textContent = ic;
      $('s-temp').textContent = t + '°';
      $('e-temp').textContent = t + '°';
      if ($('s-cond')) $('s-cond').textContent = condText(c.weather_code, isDay);
      if ($('s-feels')) $('s-feels').textContent = 'Hissedilen ' + feels + '°';
      if ($('s-meta')) $('s-meta').textContent = 'Hissedilen ' + feels + '° · ' + wtxt;
      $('e-wind').textContent = wtxt;

      var now = new Date();
      if (d.daily && d.daily.time && d.daily.time.length) {
        var i = todayIndex(d.daily.time);
        astro.rise = parseOmTime(d.daily.sunrise && d.daily.sunrise[i]);
        astro.set = parseOmTime(d.daily.sunset && d.daily.sunset[i]);
        astro.daySec = d.daily.daylight_duration ? d.daily.daylight_duration[i] : null;
        astro.moonrise = parseOmTime(d.daily.moonrise && d.daily.moonrise[i]);
        astro.moonset = parseOmTime(d.daily.moonset && d.daily.moonset[i]);
        astro.phaseFrac = d.daily.moon_phase ? d.daily.moon_phase[i] : null;
      }
      fillAstroFallback(now);
      applyAstroTimes();
      applySky(now, c.weather_code);
      applyIllum(now);

      var h = d.hourly, start = -1, list = [];
      for (var k = 0; k < h.time.length; k++) {
        var tm = new Date(h.time[k]);
        if (start < 0 && tm.getTime() + 3600000 > now.getTime()) start = k;
        if (start >= 0 && list.length < HOURS) {
          list.push({ t: tm, temp: h.temperature_2m[k], code: h.weather_code[k], ws: h.wind_speed_10m[k], wd: h.wind_direction_10m[k], day: h.is_day[k] === 1 });
        }
      }
      rawHourly = list;
      applyRange();
    })(d);
  }

  function applyRange() {
    var keepTs = hourly.length ? hourly[sel].t.getTime() : null;
    var list = [];
    for (var i = 0; i < rawHourly.length; i++) {
      var ts = rawHourly[i].t.getTime();
      if (calEnd != null && ts > calEnd) break;
      list.push(rawHourly[i]);
    }
    hourly = list;
    sel = 0;
    if (keepTs != null) {
      for (var j = 0; j < hourly.length; j++) if (hourly[j].t.getTime() === keepTs) { sel = j; break; }
    }
    buildTrack();
  }

  function pos(i) { return hourly.length > 1 ? (i / (hourly.length - 1)) * 100 : 0; }

  function buildTrack() {
    var days = $('days'), ticks = $('ticks');
    days.innerHTML = ''; ticks.innerHTML = '';
    var n = hourly.length; if (!n) return;
    var segStart = 0;
    for (var i = 0; i <= n; i++) {
      var isBoundary = i === n || (i > 0 && hourly[i].t.getDate() !== hourly[i - 1].t.getDate());
      if (isBoundary) {
        var s = pos(segStart), e = pos(i === n ? n - 1 : i);
        var mid = (s + e) / 2, width = e - s;
        if (width > 10) {
          var lbl = document.createElement('div');
          lbl.className = 'day';
          var dt = hourly[segStart].t;
          lbl.textContent = (width > 24 ? DAYS_LONG[dt.getDay()] : DAYS_SHORT[dt.getDay()]) + ' ' + dt.getDate();
          lbl.style.left = mid + '%';
          days.appendChild(lbl);
        }
        segStart = i;
      }
      if (i < n) {
        var tk = document.createElement('div');
        var hr = hourly[i].t.getHours();
        if (hr === 0 && i > 0) tk.className = 'tick dayline';
        else if (hr % 6 === 0) tk.className = 'tick six';
        else if (hr % 3 === 0) tk.className = 'tick';
        else continue;
        tk.style.left = pos(i) + '%';
        ticks.appendChild(tk);
      }
    }
    select(sel, false);
  }

  function report() {
    var h = hourly[sel], tip = $('tip');
    var pct = astro.illum == null ? '-' : Math.round(astro.illum * 100);
    var txt = (h
      ? (DAYS_SHORT[h.t.getDay()] + ' ' + pad(h.t.getHours()) + ':00 tip=' + (tip.classList.contains('show') ? '1' : '0') + ' sel=' + sel +
         ' want=' + wantTs + ' map=' + mapTs + ' n=' + hourly.length + ' ov=' + overlay)
      : 'none') +
      ' exp=' + (expanded ? 1 : 0) +
      ' sky=' + skyState.period + ' wx=' + skyState.wx +
      ' moon=' + astro.name + ' ' + pct + '% wax=' + (astro.waxing ? 1 : 0) +
      ' sun=' + hm(astro.rise) + '-' + hm(astro.set) +
      ' mr=' + hm(astro.moonrise) + ' ms=' + hm(astro.moonset) +
      ' win=' + window.innerWidth + 'x' + window.innerHeight;
    post('state:' + txt);
  }

  function select(i, showTip) {
    if (!hourly.length) return;
    sel = Math.max(0, Math.min(hourly.length - 1, i));
    var p = pos(sel), h = hourly[sel];
    var trackW = $('track').clientWidth;
    var knob = $('knob'), label = DAYS_SHORT[h.t.getDay()] + ' ' + pad(h.t.getHours()) + ':00';
    if ($('knobTxt')) $('knobTxt').textContent = label;
    else knob.textContent = label;
    var kw = knob.offsetWidth / 2, px = Math.max(kw, Math.min(trackW - kw, p / 100 * trackW));
    knob.style.left = px + 'px';
    $('prog').style.width = p + '%';
    var tip = $('tip');
    tip.innerHTML = '<span class="e">' + icon(h.code, h.day) + '</span> ' + Math.round(h.temp) + '° · ' + Math.round(h.ws) + ' km/h ' + dir(h.wd);
    var tw = tip.offsetWidth / 2;
    tip.style.left = Math.max(tw, Math.min(trackW - tw, px)) + 'px';
    tip.classList.toggle('show', !!showTip);
    requestMap(h.t.getTime());
    report();
  }

  function idxFromX(clientX) {
    var r = $('track').getBoundingClientRect();
    if (!r.width) return 0;
    var f = Math.max(0, Math.min(1, (clientX - r.left) / r.width));
    return Math.round(f * (hourly.length - 1));
  }

  var dragging = false, hideT = null, capId = null;
  function hideTipSoon() { clearTimeout(hideT); hideT = setTimeout(function () { if (!dragging && !playing) { $('tip').classList.remove('show'); report(); } }, 2500); }
  function startDrag(e) {
    if (!hourly.length) return;
    dragging = true; stopPlay();
    capId = e.pointerId;
    try { $('track').setPointerCapture(e.pointerId); } catch (ex) {}
    select(idxFromX(e.clientX), true);
    if (e.preventDefault) e.preventDefault();
  }
  function moveDrag(e) {
    if (!dragging) return;
    select(idxFromX(e.clientX), true);
    if (e.preventDefault) e.preventDefault();
  }
  function endDrag(e) {
    if (!dragging) return;
    if (e && capId != null) { try { $('track').releasePointerCapture(capId); } catch (ex) {} }
    capId = null;
    dragging = false;
    hideTipSoon();
  }

  var track = $('track');
  track.addEventListener('pointerdown', startDrag);
  track.addEventListener('pointermove', moveDrag);
  track.addEventListener('pointerup', endDrag);
  track.addEventListener('pointercancel', endDrag);
  track.addEventListener('lostpointercapture', function () { if (dragging) endDrag(); });
  window.addEventListener('pointermove', moveDrag, true);
  window.addEventListener('pointerup', endDrag, true);
  window.addEventListener('pointercancel', endDrag, true);
  window.addEventListener('mousemove', function (e) { if (dragging) select(idxFromX(e.clientX), true); }, true);
  window.addEventListener('mouseup', function () { if (dragging) endDrag(); }, true);
  track.addEventListener('mousedown', function (e) { if (!dragging) startDrag(e); });
  track.addEventListener('wheel', function (e) {
    if (!hourly.length) return;
    e.preventDefault();
    stopPlay();
    var step = (e.deltaY > 0 || e.deltaX > 0) ? 1 : -1;
    select(sel + step, true);
    hideTipSoon();
  }, { passive: false });

  function stopPlay() {
    if (playing) { clearInterval(playing); playing = null; }
    $('playIco').innerHTML = '<path d="M7 4.5v15l12.5-7.5z"/>';
  }
  $('play').addEventListener('click', function (e) {
    e.stopPropagation();
    if (playing) { stopPlay(); hideTipSoon(); return; }
    if (sel >= hourly.length - 1) sel = 0;
    $('playIco').innerHTML = '<path d="M7 5h3.5v14H7zM13.5 5H17v14h-3.5z"/>';
    playing = setInterval(function () {
      if (sel >= hourly.length - 1) { stopPlay(); hideTipSoon(); return; }
      select(sel + 1, true);
    }, 700);
  });

  var pills = document.querySelectorAll('.pill');
  for (var i = 0; i < pills.length; i++) {
    pills[i].addEventListener('click', function (e) {
      e.stopPropagation();
      setOverlay(this.getAttribute('data-ov'));
    });
  }

  $('windyLink').addEventListener('click', function (e) {
    e.preventDefault();
    e.stopPropagation();
    if (window.chrome && chrome.webview) chrome.webview.postMessage('open:' + WINDY_SITE);
    else window.open(WINDY_SITE, '_blank');
  });

  function refreshAll() { fetchData(); if (expanded || mapLoaded) loadMap(); }
  $('refresh').addEventListener('click', function (e) { e.stopPropagation(); refreshAll(); });
  // konum yenileme tuşu: Windows konumunu taze sorgular (C# tarafı); sonuç theme.json loc üzerinden etikete ve hava durumuna gelir. Haritaya dokunulmaz.
  (function () {
    var b = $('locrf'); if (!b) return;
    var stopT = null;
    function stop() { clearTimeout(stopT); b.classList.remove('spin'); }
    b.addEventListener('mousedown', function (e) { e.stopPropagation(); });
    b.addEventListener('click', function (e) {
      e.stopPropagation();
      if (b.classList.contains('spin')) return;
      b.classList.add('spin');
      clearTimeout(stopT); stopT = setTimeout(stop, 30000);
      post('locrefresh');
    });
    if (window.chrome && chrome.webview) chrome.webview.addEventListener('message', function (e) {
      if (e.data === 'locrefresh:done') setTimeout(stop, 600);
    });
  })();
  window.addEventListener('resize', function () {
    paintMoons();
    updateSunArc();
    if (expanded) select(sel, false);
  });

  function setEdit(on, quiet) {
    stopPlay();
    $('edit').classList.toggle('on', on);
    document.documentElement.classList.toggle('editing', !!on);   // posfix: 1px #3EE0C8 edge on the visible card
    if (!quiet) post(on ? 'edit:on' : 'edit:off');
    setTimeout(report, 120);
  }
  window.__setEdit = function (on) { setEdit(!!on, true); };   // posfix: host ends edit mode (tap)
  function onGear(e) {
    e.stopPropagation();
    e.preventDefault();
    setEdit(!$('edit').classList.contains('on'));
  }
  $('gear-s').addEventListener('click', onGear);
  $('gear-e').addEventListener('click', onGear);
  $('edone').addEventListener('mousedown', function (e) { e.stopPropagation(); });
  $('edone').addEventListener('click', function (e) { e.stopPropagation(); setEdit(false); });
  $('edit').addEventListener('mousedown', function (e) {
    if (e.button !== 0 || e.target.id === 'edone') return;
    var g = e.target.getAttribute && e.target.getAttribute('data-g');
    post('grab:' + (g || 'move'));
    e.preventDefault();
  });

  $('xbtn').addEventListener('click', function (e) { e.stopPropagation(); setExpanded(false); });
  $('compact').addEventListener('click', function (e) {
    if (e.target.closest && e.target.closest('.gear')) return;
    setExpanded(true);
  });
  $('e-head').addEventListener('click', function (e) {
    if (e.target.closest && (e.target.closest('.gear') || e.target.closest('.xbtn'))) return;
    setExpanded(false);
  });

  // Initial UI from window size (host also sends cfg:)
  applyExpanded(window.innerWidth >= 300 && window.innerHeight >= 200);
  resolveLoc(function () {
    setOverlay(overlay);
    loadCache();
    fetchData();
    setInterval(refreshAll, REFRESH_MS);
  });
  setInterval(function () { var n = new Date(); applySky(n); applyIllum(n); updateSunArc(); report(); }, 60000);
  post('ready');
})();
