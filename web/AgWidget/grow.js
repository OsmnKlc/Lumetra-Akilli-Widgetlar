/* grow-fix: the host window is always the open-size envelope and never moves/resizes on expand/collapse.
   The page sizes the visible card with CSS (width/height transition) anchored at a fixed point:
   anchor = tl | tc | tr | bl | br.  States are stacked (grid) so content does not jump.
   Reports the visible card rect to the host as "vr:l,t,r,b" (CSS px, viewport) for the click-through window region. */
(function () {
  var host = window.chrome && window.chrome.webview;
  var card = document.getElementById('card');
  if (!card) return;
  var anchor = document.documentElement.getAttribute('data-grow-anchor') || 'tl';
  var OPEN_MS = 260, CLOSE_MS = 200;
  var lastOpen = null;
  var noWidth = document.documentElement.getAttribute('data-grow-width') === 'fixed';
  var cfg = {};   // grow-fix: host sizes {cw,ch,ew,eh}
  var timers = [];

  function post(m) { try { if (host) host.postMessage(m); } catch (e) {} }
  var usesMini = document.documentElement.getAttribute('data-grow-state') === 'mini';
  function isOpen() { return usesMini ? !card.classList.contains('mini') : card.classList.contains('open'); }

  function cs0(el) { return getComputedStyle(el); }
  function natural(open) {
    var prevW = card.style.getPropertyValue('width'), prevWP = card.style.getPropertyPriority('width');
    // grow-fix: do NOT remove the inline width here; removing it lets the stylesheet width (e.g. GW :not(.mini) 360px)
    // apply with transitions off, which commits the open width and makes the width jump instead of animating.
    card.classList.add('grow-measure');
    card.classList.toggle('grow-m-compact', !open);
    card.classList.toggle('grow-m-open', open);
    var w = card.getBoundingClientRect().width;
    var inner = card.querySelector(':scope > .inner') || card;
    var h = inner.getBoundingClientRect().height;
    if (inner === card) {
      var maxB = -Infinity;
      for (var i = 0; i < card.children.length; i++) {
        var k = card.children[i], ks = getComputedStyle(k);
        if (ks.position === 'absolute' || ks.position === 'fixed' || ks.display === 'none') continue;
        maxB = Math.max(maxB, k.getBoundingClientRect().bottom + (parseFloat(ks.marginBottom) || 0));
      }
      // children are measured relative to the card's padding box top (absolute containing block), not the border box
      var padTop = card.getBoundingClientRect().top + (parseFloat(cs0(card).borderTopWidth) || 0);
      if (maxB > -Infinity) h = maxB - padTop + (parseFloat(cs0(card).paddingBottom) || 0);
    }
    var cs = getComputedStyle(card);
    if (inner !== card) h += (parseFloat(cs.paddingTop) || 0) + (parseFloat(cs.paddingBottom) || 0) + (parseFloat(cs.borderTopWidth) || 0) + (parseFloat(cs.borderBottomWidth) || 0);
    card.classList.remove('grow-measure', 'grow-m-compact', 'grow-m-open');
    if (prevW) card.style.setProperty('width', prevW, prevWP);
    return { w: w, h: h };
  }

  function setSize(w, h, ms) {
    card.style.setProperty('--grow-ms', ms + 'ms');
    if (!noWidth) card.style.setProperty('width', Math.round(w) + 'px', 'important');
    card.style.setProperty('height', Math.round(h) + 'px', 'important');
  }

  function reportVisible() {
    var r = card.getBoundingClientRect();
    post('vr:' + Math.floor(r.left) + ',' + Math.floor(r.top) + ',' + Math.ceil(r.right) + ',' + Math.ceil(r.bottom));
  }
  function clearTimers() { timers.forEach(clearTimeout); timers = []; }
  // notif-fix: the final state must never depend on transitionend / animation frames. A window that sits behind a game
  // can have its transitions and timers paused, which left the card half way (and the click region stale).
  // settle() snaps the card to its target size without animation, then re-reports the visible rect.
  var animUntil = 0;
  function settle() {
    try {
      if (Date.now() < animUntil) return;
      var prev = card.style.transition;
      card.style.setProperty('transition', 'none', 'important');
      void card.offsetHeight;
      card.classList.remove('grow-open', 'grow-closing');
      card.style.removeProperty('transition'); if (prev) card.style.transition = prev;
      reportVisible();
    } catch (e) {}
  }
  function scheduleReports(ms) {
    clearTimers();
    animUntil = Date.now() + ms + 60;
    for (var t = 30; t < ms; t += 40) timers.push(setTimeout(reportVisible, t));
    timers.push(setTimeout(reportVisible, ms + 40));
    timers.push(setTimeout(settle, ms + 80));
    timers.push(setTimeout(settle, ms + 300));
  }

  function apply(animate, onlyIfChanged) {
    var open = isOpen();
    var dr = card.querySelector(':scope > .drawer');
    if (dr) { dr.style.maxHeight = ''; dr.style.overflowY = ''; }
    var n = natural(open);
    if (open && cfg.eh) n.h = cfg.eh;
    if (open && cfg.ew) n.w = cfg.ew;
    // notif-fix: the open card never exceeds the usable area (window - 2 x pad); the drawer is then the ONE scroll area
    if (open && dr && usesMini === false) {
      var padCss = parseFloat(getComputedStyle(document.documentElement).getPropertyValue('--grow-pad')) || 8;
      var cap = Math.floor(window.innerHeight - 2 * padCss);
      if (cap > 120 && n.h > cap) {
        var room = cap - dr.offsetTop - 6;
        if (room > 80) { dr.style.maxHeight = room + 'px'; dr.style.overflowY = 'auto'; dr.style.overscrollBehavior = 'contain'; n.h = cap; }
      }
    }
    if (!open && cfg.cw && !noWidth) n.w = cfg.cw;
    // grow-fix: compact size is measured from the page itself. The host's ch/cw can be the open size when the page
    // reported its height before the collapsed state was applied, which left Ağ/Sistem tall while compact.
    // hotfix-1212: content-driven re-measure: nothing to do when the card already has the right size
    if (onlyIfChanged && open === lastOpen && Math.abs((parseFloat(card.style.height) || 0) - Math.round(n.h)) < 1) return;
    var ms = !animate ? 0 : (open ? OPEN_MS : CLOSE_MS);
    card.classList.toggle('grow-open', open && animate);
    card.classList.toggle('grow-closing', !open && animate);
    setSize(n.w, n.h, ms);
    if (animate) scheduleReports(ms); else setTimeout(reportVisible, 30);
    lastOpen = open;
  }

  if (host) host.addEventListener('message', function (e) {
    var s = String(e.data);
    if (s.indexOf('grow:') === 0) {
      try {
        var g = JSON.parse(s.substr(5));
        if (g.anchor) { anchor = g.anchor; document.documentElement.setAttribute('data-grow-anchor', anchor); }   // posfix: anchor follows where the card was dropped
        cfg = g;
        if (g.openMs) OPEN_MS = g.openMs;
        if (g.closeMs) CLOSE_MS = g.closeMs;
        if (g.pad) document.documentElement.style.setProperty('--grow-pad', g.pad + 'px');
        apply(false);
      } catch (x) {}
    }
  });

  // hotfix-1212: the card height was measured only when the card opened. A tab switch (short Durum -> long Uygulamalar) or a list that
  // fills in later changed the content but not the card, so the lower part was clipped (overflow:hidden) and nothing could scroll.
  // Re-measure (smooth) whenever the drawer content changes while open; taller than the screen => the drawer scrolls (apply()).
  var remT = 0;
  function remeasure() {
    clearTimeout(remT);
    remT = setTimeout(function () {
      if (!isOpen() || card.classList.contains('grow-measure')) return;
      if (Date.now() < animUntil) { remeasure(); return; }
      apply(true, true);   // follows the active tab / list content with the existing smooth height transition
    }, 60);
  }
  new MutationObserver(function () { if (isOpen() && !card.classList.contains('grow-measure')) remeasure(); })
    .observe(card.querySelector('.drawer') || card, { childList: true, subtree: true, characterData: true, attributes: true, attributeFilter: ['class', 'hidden'] });

  var mo = new MutationObserver(function () {
    if (card.classList.contains('grow-measure')) return;
    var open = isOpen();
    if (lastOpen === null) { apply(false); return; }
    if (open !== lastOpen) apply(true);
  });
  mo.observe(card, { attributes: true, attributeFilter: ['class'] });
  window.addEventListener('resize', function () { setTimeout(reportVisible, 50); });
  // notif-fix: back on screen / focus / page shown again => sit in the right state at once, no animation
  document.addEventListener('visibilitychange', function () { animUntil = 0; settle(); });
  window.addEventListener('focus', function () { animUntil = 0; settle(); });
  window.addEventListener('pageshow', function () { animUntil = 0; settle(); });
  setInterval(function () { if (Date.now() >= animUntil) { settle(); } }, 1500);

  // notif-fix: "more below" fade for the single scroll area of the open card (class sc-more while content is hidden below)
  var scrollSel = document.documentElement.getAttribute('data-grow-scroll');
  function updMore() {
    if (!scrollSel) return;
    Array.prototype.forEach.call(document.querySelectorAll(scrollSel), function (el) {
      var more = el.scrollHeight - el.clientHeight > 2 && el.scrollTop + el.clientHeight < el.scrollHeight - 2;
      el.classList.toggle('sc-more', more);
      if (!el.__scBound) { el.__scBound = 1; el.addEventListener('scroll', updMore, { passive: true }); }
    });
  }
  if (scrollSel) { setInterval(updMore, 400); window.addEventListener('resize', updMore); setTimeout(updMore, 300); }
  setTimeout(function () { apply(false); }, 80);
})();
