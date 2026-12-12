(function () {
  'use strict';
  var $ = function (id) { return document.getElementById(id); };
  function post(m) { try { if (window.chrome && chrome.webview) chrome.webview.postMessage(m); } catch (e) {} }
  var ARC = 155.5, CIRC = 207.3;
  var cfg = { fan: -1, gcu: false, game: false, auto: true, heat: true, expanded: false, timerEnd: 0 };
  var st = null, offset = 0; // host clock offset
  var hist = { cpu: [], gpu: [], ram: [] }; // 5 min @1s
  // same order and names as üretici kontrol merkezi
  var FAN = { 0: 'Ofis', 1: 'Oyun', 2: 'Turbo', 3: 'Turbo Fan' };
  var FANL = { 0: 'Ofis Modu (sessiz)', 1: 'Oyun Modu (Kontrol Merkezi: Temel Mod, dengeli)', 2: 'Turbo mod', 3: 'Turbo Fan (fanlar en yüksek hızda)' };

  // ---------- height reporting (host sizes the window to the content)
  var lastH = 0;
  function reportH() {
    var h = Math.ceil($('card').getBoundingClientRect().height);
    if (h !== lastH) { lastH = h; post('h:' + h); }
  }
  new ResizeObserver(reportH).observe($('card'));

  // ---------- rings
  function setRing(id, pct, sub, temp, kind) {
    var r = $(id), arc = r.querySelector('.arc');
    var p = Math.max(0, Math.min(100, pct || 0));
    arc.style.strokeDasharray = (ARC * p / 100).toFixed(1) + ' ' + CIRC;
    r.querySelector('.rv').textContent = (pct == null || pct < 0) ? '–' : Math.round(pct) + '%';
    r.querySelector('.rs').innerHTML = sub;
    r.classList.remove('warm', 'hot');
    if (temp != null && temp >= 0) {
      var warm = kind === 'cpu' ? 85 : 80, hot = kind === 'cpu' ? 95 : 87;
      if (temp >= hot) r.classList.add('hot'); else if (temp >= warm) r.classList.add('warm');
    } else if (kind === 'ram') {
      if (pct >= 90) r.classList.add('hot'); else if (pct >= 80) r.classList.add('warm');
    }
  }
  function tstr(t) { return (t == null || t < 0) ? '–' : t + '°'; }

  function fmtLeft(ms) {
    var s = Math.max(0, Math.round(ms / 1000)), h = Math.floor(s / 3600), m = Math.floor((s % 3600) / 60), x = s % 60;
    return h > 0 ? h + ':' + (m < 10 ? '0' : '') + m + ':' + (x < 10 ? '0' : '') + x : m + ':' + (x < 10 ? '0' : '') + x;
  }

  function render() {
    if (st) {
      setRing('r-cpu', st.cpu, tstr(st.cpuT), st.cpuT, 'cpu');
      setRing('r-gpu', st.gpu, tstr(st.gpuT), st.gpuT, 'gpu');
      // donanıma göre: ayrı ekran kartı yoksa GPU halkası gizlenir, kart kalan halkalara göre dizilir
      $('r-gpu').classList.toggle('hide', st.hasGpu === false);
      if (st.gpuLbl) $('r-gpu').querySelector('.rl').textContent = st.gpuLbl;
      $('maxg').classList.toggle('hide', st.hasGpu === false);
      $('t-auto').classList.toggle('hide', !!st.noBat); $('t-charge').classList.toggle('hide', !!st.noBat);
      if (st.diskName) $('diskn').textContent = st.diskName;
      setRing('r-ram', st.ram, st.ramUsed + ' GB', null, 'ram');
      var ig = $('igpu'); if (st.igpu != null && st.igpu >= 0) { ig.textContent = (st.igpuLbl ? st.igpuLbl + ' ' : '') + st.igpu + '%'; ig.classList.remove('hide'); } else ig.classList.add('hide');
      $('ramc').textContent = (st.ramCache != null && st.ramCache >= 0) ? 'Önbellek ' + String(st.ramCache.toFixed(1)).replace('.', ',') + ' GB' : '';
      if (st.noBat) { $('batwrap').classList.add('hide'); }
      else {
        $('batpct').textContent = st.bat + '%';
        $('batfill').setAttribute('width', (17 * Math.max(0.05, st.bat / 100)).toFixed(1));
        $('batwrap').classList.toggle('low', st.bat <= 20 && !st.ac);
        $('bolt').classList.toggle('hide', !st.ac);
        $('batwrap').title = st.ac ? (st.charging ? 'Şarj oluyor' : 'Fişe takılı') : 'Pilde';
      }
      $('disk').textContent = st.disk || '–';
      $('diskpct').textContent = st.diskPct ? '%' + Math.round(st.diskPct) : '';
      $('diskbar').style.width = (st.diskPct || 0) + '%';
      $('maxcpu').textContent = st.maxCpu >= 0 ? st.maxCpu : '–';
      $('maxgpu').textContent = st.maxGpu >= 0 ? st.maxGpu : '–';
      if (st.fan !== cfg.fan && st.fan >= 0) { cfg.fan = st.fan; }
      cfg.gcu = st.gcu;
    }
    // fan
    var fb = $('b-fan');
    fb.classList.remove('f0', 'f1', 'f2', 'f3');
    if (cfg.gcu && cfg.fan >= 0) { fb.classList.remove('dis'); fb.classList.add('f' + cfg.fan); $('fanlbl').textContent = FAN[cfg.fan]; fb.title = 'Fan: ' + FANL[cfg.fan] + '\nTıkla → sıradaki: Ofis → Oyun → Turbo → Turbo Fan'; }
    else { fb.classList.add('dis'); $('fanlbl').textContent = 'Fan'; fb.title = 'Üretici kontrol merkezi servisine bağlanılamadı (GCUBridge/GCUService çalışmıyor)'; }
    // üretici kontrol merkezi yoksa fan modu, ısı uyarısı (sıcaklık oradan gelir) ve günlük en yüksek sıcaklık gizlenir
    var noCc = cfg.cc === false;
    fb.classList.toggle('hide', noCc); $('t-heat').classList.toggle('hide', noCc); document.querySelector('.maxt').classList.toggle('hide', noCc);
    if (noCc) $('b-game').title = 'Oyun Modu: yüksek performans güç planı. Tekrar basınca eski ayara döner.';
    $('b-game').classList.toggle('on', !!cfg.game);
    $('t-auto').classList.toggle('on', !!cfg.auto);
    $('t-heat').classList.toggle('on', !!cfg.heat);
    $('t-charge').classList.toggle('on', !!cfg.chargeWarn);
    $('shield').classList.toggle('hide', !cfg.chargeWarn);
    $('hk').classList.toggle('hide', !cfg.hotkey);
    // timer
    var now = Date.now() + offset;
    var active = cfg.timerEnd && cfg.timerEnd > now;
    $('b-timer').classList.toggle('on', !!active);
    $('timerlbl').textContent = active ? fmtLeft(cfg.timerEnd - now) : 'Zamanlayıcı';
    $('timer-active').classList.toggle('hide', !active);
    $('timer-pick').classList.toggle('hide', !!active);
    if (active) $('timer-left').textContent = fmtLeft(cfg.timerEnd - now);
    $('card').classList.toggle('open', !!cfg.expanded);
    $('chev').title = cfg.expanded ? 'Daralt' : 'Daha fazla';
  }

  // ---------- host messages
  window.chrome && chrome.webview && chrome.webview.addEventListener('message', function (e) {
    var d = e.data; if (typeof d !== 'string') return;
    var i = d.indexOf(':'), k = d.substring(0, i), v = d.substring(i + 1);
    if (k === 'st') {
      st = JSON.parse(v); offset = st.now - Date.now();
      push('cpu', st.cpuT); push('gpu', st.gpuT); push('ram', st.ram);
      render(); if (sparkKind) drawSpark(sparkKind);
    } else if (k === 'cfg') {
      var c = JSON.parse(v); var firstCfg = !cfgSeen; cfgSeen = true;
      for (var key in c) cfg[key] = c[key];
      if ($('b-fan').classList.contains('spinning')) $('b-fan').classList.remove('spinning');
      render();
    } else if (k === 'toast') toast(v);
    else if (k === 'cleaned') { $('b-clean').classList.remove('busy'); toast(v, 9000); }
    else if (k === 'chargewarn') toast('Pil %' + v + ' oldu: pili korumak için şarj aletini çıkarabilirsin.', 12000);
    else if (k === 'procs') showProcs(JSON.parse(v));
    else if (k === 'alert') showAlert(JSON.parse(v));
    else if (k === 'alertgone') { if (alertData && String(alertData.pid) === v) { alertData = null; $('alert').classList.remove('show'); } }
  });
  var cfgSeen = false;
  function push(k, v) { var a = hist[k]; a.push(v == null ? -1 : v); if (a.length > 300) a.shift(); }

  // ---------- toast
  var toastT;
  function toast(t, ms) { var el = $('toast'); el.textContent = t; el.classList.add('show'); clearTimeout(toastT); toastT = setTimeout(function () { el.classList.remove('show'); }, ms || 3800); }

  // ---------- buttons
  $('b-fan').addEventListener('click', function () { if (this.classList.contains('dis')) { toast(this.title); return; } this.classList.add('spinning'); post('fan:cycle'); setTimeout(function () { $('b-fan').classList.remove('spinning'); }, 2500); });
  $('b-game').addEventListener('click', function () { post('game:toggle'); });
  $('b-clean').addEventListener('click', function () { if (this.classList.contains('busy')) return; this.classList.add('busy'); toast('RAM ve RAM önbelleği temizleniyor…', 60000); post('clean'); });
  $('b-timer').addEventListener('click', function () { closeAll(); render(); $('ov-timer').classList.add('show'); });
  Array.prototype.forEach.call(document.querySelectorAll('[data-min]'), function (b) {
    b.addEventListener('click', function () { post('timer:start:' + b.getAttribute('data-min')); $('ov-timer').classList.remove('show'); });
  });
  var cm = 45;
  function cmShow() { $('cm-val').textContent = cm >= 60 ? (Math.floor(cm / 60) + ' sa' + (cm % 60 ? ' ' + (cm % 60) + ' dk' : '')) : cm + ' dk'; }
  $('cm-minus').addEventListener('click', function () { cm = Math.max(5, cm - (cm > 60 ? 15 : 5)); cmShow(); });
  $('cm-plus').addEventListener('click', function () { cm = Math.min(600, cm + (cm >= 60 ? 15 : 5)); cmShow(); });
  $('cm-go').addEventListener('click', function () { post('timer:start:' + cm); $('ov-timer').classList.remove('show'); });
  $('timer-cancel').addEventListener('click', function () { post('timer:cancel'); $('ov-timer').classList.remove('show'); });
  cmShow();

  $('chev').addEventListener('click', function () { cfg.expanded = !cfg.expanded; post('drawer:' + (cfg.expanded ? 1 : 0)); hideTip(); render(); });
  $('t-auto').addEventListener('click', function () { cfg.auto = !cfg.auto; post('toggle:auto:' + (cfg.auto ? 1 : 0)); render(); });
  $('t-heat').addEventListener('click', function () { cfg.heat = !cfg.heat; post('toggle:heat:' + (cfg.heat ? 1 : 0)); render(); });
  $('t-charge').addEventListener('click', function () { cfg.chargeWarn = !cfg.chargeWarn; post('toggle:charge:' + (cfg.chargeWarn ? 1 : 0)); render(); });

  // tooltips
  var tipT;
  function showTip(el) { clearTimeout(tipT); var t = $('tip'); t.textContent = el.getAttribute('data-tip'); t.classList.add('show'); }
  function hideTip() { $('tip').classList.remove('show'); }
  Array.prototype.forEach.call(document.querySelectorAll('.tg'), function (el) {
    el.addEventListener('mouseenter', function () { clearTimeout(tipT); tipT = setTimeout(function () { showTip(el); }, 350); });
    el.addEventListener('mouseleave', function () { clearTimeout(tipT); hideTip(); });
  });

  // ---------- ring hover sparkline + click top processes
  var sparkKind = null, sparkT;
  var SPARK_T = { cpu: 'İşlemci sıcaklığı · son 5 dk', gpu: 'Ekran kartı sıcaklığı · son 5 dk', ram: 'RAM kullanımı · son 5 dk' };
  function drawSpark(k) {
    var a = hist[k].filter(function (v) { return v >= 0; });
    $('sparkt').textContent = SPARK_T[k];
    if (a.length < 2) { $('sparkl').setAttribute('points', ''); $('sparkf').innerHTML = '<span>Veri toplanıyor…</span>'; return; }
    var mn = Math.min.apply(null, a), mx = Math.max.apply(null, a), lo = Math.max(0, mn - 3), hi = mx + 3;
    var n = hist[k].length, pts = [], x0 = 200 * (1 - n / 300);
    hist[k].forEach(function (v, i) { if (v < 0) return; pts.push((x0 + i * 200 / 300).toFixed(1) + ',' + (48 - (v - lo) / (hi - lo) * 46).toFixed(1)); });
    $('sparkl').setAttribute('points', pts.join(' '));
    var u = k === 'ram' ? '%' : '°';
    $('sparkf').innerHTML = '<span>en düşük ' + mn + u + '</span><span>şimdi ' + a[a.length - 1] + u + '</span><span>en yüksek ' + mx + u + '</span>';
  }
  Array.prototype.forEach.call(document.querySelectorAll('.ring'), function (r) {
    var k = r.getAttribute('data-k');
    r.addEventListener('mouseenter', function () { clearTimeout(sparkT); sparkT = setTimeout(function () { if (anyOverlay()) return; sparkKind = k; drawSpark(k); $('spark').classList.add('show'); }, 300); });
    r.addEventListener('mouseleave', function () { clearTimeout(sparkT); sparkKind = null; $('spark').classList.remove('show'); });
    r.addEventListener('click', function () {
      clearTimeout(sparkT); sparkKind = null; $('spark').classList.remove('show'); closeAll();
      $('procst').textContent = k === 'cpu' ? 'En çok işlemci kullananlar' : k === 'gpu' ? 'En çok ekran kartı kullananlar' : 'En çok RAM kullananlar';
      $('procsl').innerHTML = '<div class="note">Ölçülüyor…</div>';
      $('ov-procs').classList.add('show'); post('procs:' + k);
    });
  });
  function esc(s) { return String(s).replace(/[&<>"]/g, function (c) { return { '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;' }[c]; }); }
  function showProcs(d) {
    if (!$('ov-procs').classList.contains('show')) return;
    var h = '';
    d.list.forEach(function (p) { h += '<div class="pr"><span class="pn">' + esc(p.name) + (p.count > 1 ? ' <span class="pc">×' + p.count + '</span>' : '') + '</span><span class="pv">' + esc(p.val) + '</span><button class="pk" data-n="' + esc(p.name) + '" data-c="' + p.count + '" title="Kapat">✕</button></div>'; });
    if (!d.list.length) h = '<div class="note">' + esc(d.note || 'Gösterilecek program yok') + '</div>';
    $('procsl').innerHTML = h;
    Array.prototype.forEach.call($('procsl').querySelectorAll('.pk'), function (b) {
      b.addEventListener('click', function () {
        var n = b.getAttribute('data-n'), c = +b.getAttribute('data-c');
        confirmBox('<b>' + esc(n) + '</b>' + (c > 1 ? ' (' + c + ' işlem)' : '') + ' kapatılsın mı? Kaydedilmemiş işler kaybolabilir.', function () { post('kill:' + n); $('ov-procs').classList.remove('show'); });
      });
    });
  }
  var confirmFn = null;
  function confirmBox(html, fn) { $('confirmt').innerHTML = html; confirmFn = fn; $('ov-confirm').classList.add('show'); }
  $('confirm-yes').addEventListener('click', function () { $('ov-confirm').classList.remove('show'); var f = confirmFn; confirmFn = null; if (f) f(); });
  $('confirm-no').addEventListener('click', function () { $('ov-confirm').classList.remove('show'); confirmFn = null; });
  Array.prototype.forEach.call(document.querySelectorAll('[data-close]'), function (b) { b.addEventListener('click', function () { $(b.getAttribute('data-close')).classList.remove('show'); }); });
  function anyOverlay() { return !!document.querySelector('.ov.show'); }
  function closeAll() { Array.prototype.forEach.call(document.querySelectorAll('.ov.show'), function (o) { o.classList.remove('show'); }); }

  // ---------- freeze / RAM alert
  var alertData = null, alertT = 0;
  function showAlert(a) {
    alertData = a;
    $('alertt').innerHTML = a.kind === 'hung' ? '<b>' + esc(a.name || a.text) + '</b> yanıt vermiyor' + (cfg.hotkey ? '<div class="hk2">Kısayol: Ctrl+Alt+K</div>' : '') : '<b>' + esc(a.text) + '</b> kullanıyor';
    $('alert-kill').textContent = a.kind === 'hung' ? 'Donanı kapat' : 'Kapat';
    $('alert').classList.toggle('hung', a.kind === 'hung');
    $('alert').classList.add('show');
    clearTimeout(alertT); alertT = setTimeout(function () { if (alertData === a) { alertData = null; $('alert').classList.remove('show'); } }, a.kind === 'hung' ? 125000 : 25000);   // notif-fix: never stuck
  }
  $('alert-kill').addEventListener('click', function () {
    if (!alertData) return; var a = alertData;
    $('alert').classList.remove('show'); alertData = null;
    if (a.kind === 'hung') { post('killpid:' + a.pid); post('alert:closed'); return; } // frozen: one click, force-close
    post('alert:closed');
    confirmBox('<b>' + esc(a.name) + '</b> kapatılsın mı? Kaydedilmemiş işler kaybolabilir.', function () { post('killpid:' + a.pid); });
  });
  $('alert-x').addEventListener('click', function () { if (alertData) post('ignore:' + alertData.pid); alertData = null; $('alert').classList.remove('show'); post('alert:closed'); });

  // ---------- edit mode
  function setEdit(on) { $('edit').classList.toggle('on', on); post(on ? 'edit:on' : 'edit:off'); }
  window.__setEdit = function (on) { $('edit').classList.toggle('on', !!on); };   // posfix: host ends edit mode (tap)
  $('gear').addEventListener('click', function () { closeAll(); setEdit(!$('edit').classList.contains('on')); });
  $('edone').addEventListener('mousedown', function (e) { e.stopPropagation(); });
  $('edone').addEventListener('click', function (e) { e.stopPropagation(); setEdit(false); });
  $('edit').addEventListener('mousedown', function (e) {
    if (e.button !== 0 || e.target.id === 'edone') return;
    var g = e.target.getAttribute && e.target.getAttribute('data-g');
    post('grab:' + (g || 'move')); e.preventDefault();
  });

  // ---------- UI geometry dump (used by the install-time self test)
  window.__dumpUI = function () {
    var ids = ['gear', 'r-cpu', 'r-gpu', 'r-ram', 'b-fan', 'b-game', 'b-clean', 'b-timer', 'chev', 't-auto', 't-charge', 't-heat', 'tip', 'spark', 'ov-procs', 'ov-timer', 'ov-confirm', 'confirm-yes', 'confirm-no', 'timer-cancel', 'cm-go', 'cm-plus', 'cm-minus', 'edone', 'toast', 'alert', 'alert-kill', 'alert-x'];
    var o = { dpr: window.devicePixelRatio, w: innerWidth, h: innerHeight, open: $('card').classList.contains('open'), edit: $('edit').classList.contains('on'), toast: $('toast').classList.contains('show') ? $('toast').textContent : '', fan: $('fanlbl').textContent, timer: $('timerlbl').textContent, tip: $('tip').classList.contains('show') ? $('tip').textContent : '', spark: $('spark').classList.contains('show') ? $('sparkt').textContent + ' | ' + $('sparkf').textContent : '', procs: $('ov-procs').classList.contains('show') ? $('procsl').innerText : '', alert: $('alert').classList.contains('show') ? $('alertt').innerText : '', confirm: $('ov-confirm').classList.contains('show') ? $('confirmt').innerText : '', timerOv: $('ov-timer').classList.contains('show'), game: $('b-game').classList.contains('on'), auto: $('t-auto').classList.contains('on'), heat: $('t-heat').classList.contains('on'), r: {} };
    ids.forEach(function (id) { var el = $(id); if (!el) return; var b = el.getBoundingClientRect(); o.r[id] = [Math.round(b.left + b.width / 2), Math.round(b.top + b.height / 2), Math.round(b.width), Math.round(b.height)]; });
    var pk = document.querySelectorAll('#procsl .pk'); o.pk = []; Array.prototype.forEach.call(pk, function (b) { var r = b.getBoundingClientRect(); o.pk.push([b.getAttribute('data-n'), Math.round(r.left + r.width / 2), Math.round(r.top + r.height / 2)]); });
    var mins = document.querySelectorAll('[data-min]'); o.mins = []; Array.prototype.forEach.call(mins, function (b) { var r = b.getBoundingClientRect(); o.mins.push([b.getAttribute('data-min'), Math.round(r.left + r.width / 2), Math.round(r.top + r.height / 2)]); });
    post('ui:' + JSON.stringify(o));
  };
  setInterval(function () { render(); }, 1000);
  render(); reportH();
  post('ready');
})();
