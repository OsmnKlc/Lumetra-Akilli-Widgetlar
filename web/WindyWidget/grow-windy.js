/* grow-fix (Windy): report visible rect (clip area) to host for click-through region */
(function () {
  var host = window.chrome && window.chrome.webview;
  function post(m) { try { if (host) host.postMessage(m); } catch (e) {} }
  var OPEN_MS = 260, CLOSE_MS = 200, timers = [];
  function expanded() { return document.body.classList.contains('expanded'); }
  function visible() {
    // target rect of the visible card in viewport css px
    var W = window.innerWidth, H = window.innerHeight;
    if (expanded()) return { l: 8, t: 8, r: W - 8, b: Math.min(H - 8, 8 + 456) };
    // posfix: compact pill sits in the anchor corner (tl/tr/bl/br, set by the host from where it was dropped)
    var a = document.documentElement.getAttribute('data-anchor') || 'tr';
    var l = a.charAt(1) === 'l' ? 8 : W - 8 - 300, t = a.charAt(0) === 'b' ? H - 8 - 104 : 8;
    return { l: l, t: t, r: l + 300, b: t + 104 };
  }
  function report() { var v = visible(); post('vr:' + Math.round(v.l) + ',' + Math.round(v.t) + ',' + Math.round(v.r) + ',' + Math.round(v.b)); }
  var last = null, animUntil = 0;
  // notif-fix: never depend on transitionend; snap the clip-path to its target when the window comes back or after the animation time
  function settle() {
    try {
      if (Date.now() < animUntil) return;
      var c = document.getElementById('card'); if (!c) return;
      c.style.setProperty('transition', 'none', 'important'); void c.offsetHeight; c.style.removeProperty('transition');
      report();
    } catch (e) {}
  }
  document.addEventListener('visibilitychange', function () { animUntil = 0; settle(); });
  window.addEventListener('focus', function () { animUntil = 0; settle(); });
  window.addEventListener('pageshow', function () { animUntil = 0; settle(); });
  setInterval(function () { if (Date.now() >= animUntil) settle(); }, 1500);
  function changed() {
    var e = expanded();
    if (last === null) { last = e; report(); return; }
    if (e === last) return;
    last = e;
    var ms = e ? OPEN_MS : CLOSE_MS;
    document.documentElement.style.setProperty('--grow-ms', ms + 'ms');
    timers.forEach(clearTimeout); timers = [];
    for (var t = 30; t < ms; t += 40) timers.push(setTimeout(report, t));
    animUntil = Date.now() + ms + 60;
    timers.push(setTimeout(report, ms + 40));
    timers.push(setTimeout(settle, ms + 80));
    timers.push(setTimeout(settle, ms + 300));
  }
  new MutationObserver(changed).observe(document.body, { attributes: true, attributeFilter: ['class'] });
  window.addEventListener('resize', function () { setTimeout(report, 50); });
  window.__setAnchor = function (a) { document.documentElement.setAttribute('data-anchor', a); setTimeout(report, 30); setTimeout(report, 300); };
  setTimeout(report, 100);
})();
