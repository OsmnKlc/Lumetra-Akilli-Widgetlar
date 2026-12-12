'use strict';
/* Deniz camı redesign + idle bar quick apps (+ slot / popover) */
(function () {
  const BAR_MAX = 8;
  S.bar = null;          // array of app ids (idle bar quick apps)
  S.tab = 'all';         // search tabs: all | apps | files
  S.pop = null;          // {q:'', sel:0, list:[]}
  S.qaHover = false; let dzBarLoaded = false;

  // ------------------------------------------------------------ icons
  const KB_SVG = '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.7" stroke-linecap="round" stroke-linejoin="round"><rect x="2.5" y="6" width="19" height="12" rx="2.5"/><path d="M6 9.5h.01M9.5 9.5h.01M13 9.5h.01M16.5 9.5h.01M6 12.5h.01M18 9.5h.01M8 15h8"/></svg>';
  function hueOf(s) { let h = 0; s = String(s || ''); for (let i = 0; i < s.length; i++) h = (h * 31 + s.charCodeAt(i)) % 360; return h; }
  const _appIco = appIco;
  appIco = function (a, sm) {
    if (a && !a.ic && !(a.cover && S.cfg.steam && sm)) {
      const h = hueOf(a.name);
      return '<div class="ico tint lt' + (sm ? ' sm' : '') + '" style="background:linear-gradient(145deg,hsl(' + h + ' 55% 48%),hsl(' + ((h + 25) % 360) + ' 60% 30%))"><span class="let">' + esc((a.name || '?')[0].toLocaleUpperCase('tr')) + '</span></div>';
    }
    return _appIco(a, sm);
  };

  // ------------------------------------------------------------ bar data
  // bar ids: plain app id (apps), "s:<shortcut key>" (web / folder / file shortcuts), "p:<path>" (files / folders), "pj:<path>" (projects)
  function isWebTarget(t) { return /^https?:\/\//i.test(t || ''); }
  function pathName(p) { const x = String(p || '').replace(/[\\/]+$/, ''); const i = Math.max(x.lastIndexOf('\\'), x.lastIndexOf('/')); return i >= 0 ? x.slice(i + 1) : x; }
  function barItem(id) {
    if (!id || typeof id !== 'string') return null;
    if (id.indexOf('s:') === 0) {
      const k = id.slice(2); const sc = (S.shortcuts || []).find(x => x.k === k); if (!sc) return null;
      const web = isWebTarget(sc.t);
      const dir = !web && /^[a-z]:\\/i.test(sc.t) && !/\.[a-z0-9]{2,5}$/i.test(sc.t);
      const kind = web ? 'web' : (dir ? 'folder' : 'file');
      let ico;
      if (web) ico = logoIco(logoFor(sc.t), 'globe', T.blue, true, logoLetter(sc.t));
      else ico = '<div class="ico tint sm" style="' + grad((dir ? T.amber : T.indigo)[0], (dir ? T.amber : T.indigo)[1]) + '">' + IC.svg(dir ? 'folder' : 'file') + '</div>';
      return { id, kind, name: sc.n || sc.k, target: sc.t, ico };
    }
    if (id.indexOf('p:') === 0 || id.indexOf('pj:') === 0) {
      const p = id.slice(id.indexOf(':') + 1); const nm = pathName(p);
      const ext = /\.([a-z0-9]{1,6})$/i.exec(nm);
      const isDir = id.indexOf('pj:') === 0 || !ext;
      const ico = '<div class="ico tint sm" style="' + grad((isDir ? T.amber : T.indigo)[0], (isDir ? T.amber : T.indigo)[1]) + '">' + IC.svg(isDir ? 'folder' : 'file') + '</div>';
      return { id, kind: isDir ? 'folder' : 'file', name: nm, target: p, ico, dir: isDir };
    }
    const a = S.appsById[id];
    if (a) return { id, kind: 'app', name: a.name, app: a, ico: appIco(a, true) };
    return null;
  }
  function barItems() { return (S.bar || []).map(barItem).filter(Boolean); }
  function barOpen(it, mode) {
    if (!it) return;
    if (it.kind === 'app') { runApp(it.app, mode || ''); return; }
    if (it.kind === 'web') { bumpUsage(it.id); launch(it.target, mode === 'private' ? 'private' : ''); return; }
    bumpUsage(it.id);
    if (mode === 'folder') { reveal(it.target); return; }
    launch(it.target);
  }
  function inBar(id) { return (S.bar || []).indexOf(id) >= 0; }
  function saveBar() { send({ t: 'save', key: 'bar', json: JSON.stringify(S.bar || []) }); if (!S.prefs.barInit) { S.prefs.barInit = true; save('prefs'); } }
  function defaultBar() {
    const l = S.apps.filter(a => !a.hidden && a.cat !== 'Sistem araçları').slice().sort((a, b) => (b.cnt || 0) - (a.cnt || 0) || (b.last || 0) - (a.last || 0));
    return l.slice(0, 5).map(a => a.id);
  }
  function barAdd(id, animate) {
    if (!S.bar) S.bar = [];
    if (inBar(id)) { toast('Zaten çubukta'); return false; }
    if (S.bar.length >= BAR_MAX) { toast('Çubuk dolu (' + BAR_MAX + '/' + BAR_MAX + ')'); return false; }
    S.bar.push(id); saveBar(); S.barNew = animate ? id : null; renderQa();
    return true;
  }
  function barRemove(id) {
    if (!S.bar) return; const i = S.bar.indexOf(id); if (i < 0) return;
    const el = $('#qa').querySelector('[data-qa="' + CSS.escape(id) + '"]');
    const finish = () => {
      const j = S.bar.indexOf(id); if (j < 0) return;
      S.bar.splice(j, 1); saveBar(); renderQa();
      showUndo(id, j);
    };
    if (el && !S.open) { S.barOut = id; el.classList.add('slideout'); setTimeout(() => { S.barOut = null; finish(); }, 170); }
    else finish();
  }
  function barRestore(id, idx) {
    if (!S.bar) S.bar = [];
    if (inBar(id) || S.bar.length >= BAR_MAX) return;
    S.bar.splice(Math.min(idx, S.bar.length), 0, id); saveBar(); S.barNew = id; renderQa();
  }
  // "Kaldırıldı · Geri al" toast (5 s), below the idle bar (window grows a little) or inside the open panel
  let undoT = 0, undoAux = false;
  function showUndo(id, idx) {
    const t = $('#toast'); if (!t) return;
    const a = barItem(id);
    t.innerHTML = '<span class="ut">' + esc(a ? a.name : '') + (a ? ' · ' : '') + 'Kaldırıldı</span><span class="us">·</span><button class="ub" type="button">Geri al</button>';
    t.classList.add('on', 'undo');
    t.classList.toggle('idlepos', !S.open);
    if (!S.open) { undoAux = true; send({ t: 'aux', on: true, nofocus: true }); send({ t: 'auxh', h: 124 }); }
    clearTimeout(S.toastT); clearTimeout(undoT);
    const b = t.querySelector('.ub');
    b.onmousedown = e => { e.preventDefault(); e.stopPropagation(); };
    b.onclick = e => { e.stopPropagation(); barRestore(id, idx); hideUndo(); };
    undoT = setTimeout(hideUndo, 5000);
  }
  function hideUndo() {
    clearTimeout(undoT);
    const t = $('#toast'); if (t) { t.classList.remove('on', 'undo', 'idlepos'); t.innerHTML = ''; }
    if (undoAux) { undoAux = false; if (!S.open && !S.pop && !(S.ctx && S.ctx.bar)) send({ t: 'aux', on: false }); }
  }
  function barMove(id, d) {
    const i = S.bar.indexOf(id), j = i + d; if (i < 0 || j < 0 || j >= S.bar.length) return;
    S.bar.splice(i, 1); S.bar.splice(j, 0, id); saveBar(); renderQa();
  }
  async function loadBar() {
    const r = await loadKey('bar', null);
    dzBarLoaded = true;
    if (Array.isArray(r)) S.bar = r.filter(x => typeof x === 'string').slice(0, BAR_MAX);
    if ((!S.bar || !S.bar.length) && S.apps.length && !S.prefs.barInit) { S.bar = defaultBar(); S.prefs.barInit = true; save('prefs'); saveBar(); }
    renderQa();
  }

  // ------------------------------------------------------------ idle bar rendering
  function qaIconHtml(a) { return appIco(a, true); }
  function renderQa() {
    const qa = $('#qa'); if (!qa) return;
    document.body.classList.toggle('idle', !S.open);
    document.body.classList.toggle('open', !!S.open);
    if (S.bar === null) { qa.innerHTML = ''; return; }
    if (S.bar === undefined) S.bar = [];
    const apps = barItems();
    let h = '';
    apps.forEach(a => {
      h += '<span class="qai' + (a.kind === 'web' ? ' web' : '') + (S.barNew === a.id ? ' slidein' : '') + (S.barOut === a.id ? ' slideout' : '') + '" data-qa="' + esc(a.id) + '" title="' + esc(a.name) + '">' + a.ico + '</span>';
    });
    qa.innerHTML = h; S.barNew = null;
    renderTools();
  }

  // right-side tools inside the open search field
  function renderTools() {
    const el = $('#ptools'); if (!el) return;
    if (!S.open) { el.innerHTML = ''; return; }
    const q = S.qb.v.trim();
    if (!q && !S.mode) {
      el.innerHTML = '<span class="pt-cmd" data-pt="cmd"><b>›</b> Komut</span><span class="pt-ic" data-pt="help" title="Neler yazabilirim?">' + KB_SVG + '</span><span class="pt-ic" data-pt="settings" title="Ayarlar">' + IC.svg('gear') + '</span>';
    } else if (q && !S.mode && searchable(q)) {
      const t = S.tab;
      el.innerHTML = '<span class="ptabs">' + [['all', 'Tümü'], ['apps', 'Uygulamalar'], ['files', 'Dosyalar']].map(x => '<span class="ptab' + (t === x[0] ? ' on' : '') + '" data-tab="' + x[0] + '">' + x[1] + '</span>').join('') + '</span>';
    } else el.innerHTML = '';
  }
  function searchable(q) { return !/^[>?=:*]/.test(q) && !/^(çevir|cevir|translate|kill|sonlandır|not |yap )/i.test(q); }

  // ------------------------------------------------------------ search grouping + tabs
  function isGameApp(it) { const id = it.key && it.key.startsWith('a:') ? it.key.slice(2) : null; const a = id && S.appsById[id]; return !!(a && a.cat === 'Oyunlar'); }
  const _searchModel = searchModel;
  searchModel = function (raw) {
    const m = _searchModel(raw);
    if (!m || !m.groups) return m;
    const gs = [];
    m.groups.forEach(g => {
      if (g.title === 'Uygulamalar' && g.items && g.items.length) {
        const games = g.items.filter(isGameApp), apps = g.items.filter(x => !isGameApp(x));
        if (games.length) gs.push(Object.assign({}, g, { title: 'Oyunlar', items: games }));
        if (apps.length) gs.push(Object.assign({}, g, { items: apps }));
      } else gs.push(g);
    });
    // best match
    const q = raw.trim();
    if (q && !m.answer) {
      const gi = gs.findIndex(g => (g.title === 'Uygulamalar' || g.title === 'Oyunlar') && g.items && g.items.length);
      if (gi >= 0) {
        const g = gs[gi], first = g.items[0];
        const a = S.appsById[first.key.slice(2)];
        if (a && score(a.name, q) >= 78) {
          g.items = g.items.slice(1); if (!g.items.length) gs.splice(gi, 1);
          const best = Object.assign({}, first);
          best.html = first.html.replace('<div class="row', '<div class="row best').replace(/<span class="ra[^"]*">[^<]*<\/span>/, '<span class="rk"><span class="kbd2">↵</span></span>');
          gs.unshift(group('En iyi eşleşme', [best]));
        }
      }
    }
    // tabs
    if (S.tab !== 'all' && searchable(q)) {
      const keep = g => {
        const t = g.title || '';
        if (S.tab === 'apps') return /^(En iyi eşleşme|Uygulamalar|Oyunlar|Kısayollar)$/.test(t);
        if (S.tab === 'files') return /^(Dosyalar|Klasörler|Dosya içeriği|Projeler)/.test(t);
        return true;
      };
      const f = gs.filter(keep);
      m.groups = f;
    } else m.groups = gs;
    return m;
  };

  // ------------------------------------------------------------ home: smart folder mini icons
  function miniGrid(list) {
    const l = list.slice().sort((a, b) => (b.ic ? 1 : 0) - (a.ic ? 1 : 0) || usageBoost('a:' + b.id, b) - usageBoost('a:' + a.id, a)).slice(0, 4);
    return '<div class="mini">' + l.map(a => a._sfTile ? sfEntry(a.id).icoSm : appIco(a, true)).join('') + '</div>';
  }

  // ------------------------------------------------------------ preview pane
  function fmtWhen(ms) {
    if (!ms) return '';
    const d = new Date(ms), now = new Date();
    const day = x => new Date(x.getFullYear(), x.getMonth(), x.getDate()).getTime();
    const diff = Math.round((day(now) - day(d)) / 864e5);
    const hm = d.toLocaleTimeString('tr-TR', { hour: '2-digit', minute: '2-digit' });
    if (diff === 0) return 'Bugün ' + hm; if (diff === 1) return 'Dün ' + hm;
    return d.toLocaleDateString('tr-TR', { day: 'numeric', month: 'short', year: d.getFullYear() !== now.getFullYear() ? 'numeric' : undefined });
  }
  function heroFor(a) {
    if (!a.cover || !S.cfg.steam) return '';
    return 'https://hbs.local/' + esc(a.cover.replace('library_600x900', 'library_hero'));
  }
  function appPreviewHtml(a) {
    const game = a.cat === 'Oyunlar' && a.cover && S.cfg.steam;
    const src = a.src === 'steam' ? 'Steam' : a.src === 'epic' ? 'Epic Games' : a.store ? 'Mağaza uygulaması' : 'Uygulama';
    let h = '<div class="ap">';
    if (game) h += '<div class="ap-hero"><img src="' + heroFor(a) + '" onerror="if(!this.dataset.f){this.dataset.f=1;this.src=\'https://hbs.local/' + esc(a.cover) + '\';}else{this.parentNode.remove()}"></div>';
    h += '<div class="ap-body">';
    if (!game) h += '<div class="ap-ic">' + appIco(a) + '</div>';
    h += '<div class="ap-n">' + esc(a.name) + '</div><div class="ap-s">' + esc([src, a.cat].filter((x, i, arr) => x && arr.indexOf(x) === i).join(' · ')) + '</div>';
    const kv = [];
    if (a.last) kv.push([game ? 'Son oynama' : 'Son açılış', fmtWhen(a.last)]);
    if (a.cnt) kv.push(['Açılış sayısı', fmtNum(a.cnt)]);
    kv.push(['Klasör', a.cat || '']);
    h += '<div class="ap-kv">' + kv.map(x => '<div><span>' + esc(x[0]) + '</span><span>' + esc(x[1]) + '</span></div>').join('') + '</div>';
    h += '<div class="ap-sp"></div><div class="ap-btns"><span class="btn pri" data-ap="open">' + (game ? IC.svg('play') : '') + (game ? 'Oyna' : 'Aç') + '</span><span class="btn" data-ap="admin">Yönetici</span>';
    if (a.target && /^[a-z]:\\/i.test(a.target)) h += '<span class="btn sq" data-ap="folder" title="Dosya konumunu aç">' + IC.svg('folderOpen') + '</span>';
    h += '</div></div></div>';
    return h;
  }
  function filePreviewShell(f, inner) { return inner; }
  const _schedulePreview = schedulePreview;
  schedulePreview = function () {
    clearTimeout(pvT);
    const it = S.items[S.sel];
    if (S.form || !S.open) { hidePreview(); return; }
    if (it && it.prev) { _schedulePreview(); return; }
    const a = it && it.key && /^a:/.test(it.key) && !it.pin === false ? S.appsById[it.key.slice(2)] : (it && it.key && /^a:/.test(it.key) ? S.appsById[it.key.slice(2)] : null);
    if (a && (S.qb.v.trim() || S.mode)) {
      pvT = setTimeout(() => showAppPreview(a), S.pvPath ? 30 : 90);
      return;
    }
    hidePreview();
  };
  function showAppPreview(a) {
    S.pvPath = 'app:' + a.id; const pane = $('#pane'); $('#sheet').classList.add('split');
    pane.innerHTML = appPreviewHtml(a); pane._app = a; postH();
  }

  // ------------------------------------------------------------ context menus
  function barCtxFor(id) {
    const it = barItem(id); if (!it) return [];
    const i = S.bar.indexOf(id);
    const l = [{ n: it.name, i: '', head: true, ico: it.ico, f: () => barOpen(it) }, { sep: 1 }];
    l.push({ n: 'Aç', i: it.kind === 'folder' ? 'folderOpen' : 'play', f: () => barOpen(it) });
    if (it.kind === 'app') {
      l.push({ n: 'Yönetici olarak aç', i: 'shield', f: () => runApp(it.app, 'admin') });
      l.push({ n: 'Dosya konumunu aç', i: 'folderOpen', f: () => runApp(it.app, 'folder') });
    } else if (it.kind === 'web') {
      l.push({ n: 'Gizli pencerede aç', i: 'eye', f: () => barOpen(it, 'private') });
    } else {
      l.push({ n: 'Konumu aç', i: 'folder', f: () => barOpen(it, 'folder') });
    }
    l.push({ sep: 1 });
    l.push({ n: 'Sola taşı', i: 'chevR', flip: true, dis: i <= 0, f: () => barMove(id, -1) });
    l.push({ n: 'Sağa taşı', i: 'chevR', dis: i >= S.bar.length - 1, f: () => barMove(id, 1) });
    l.push({ sep: 1 });
    l.push({ n: 'Çubuktan kaldır', i: 'raptiye', danger: true, f: () => barRemove(id) });
    return withSfItem(l, sfKeyForBar(id));
  }
  function pillBottom() { const wrap = $('#wrap').getBoundingClientRect(); return $('#pill').getBoundingClientRect().bottom - wrap.top; }
  function openBarCtx(id, x, y) {
    const items = barCtxFor(id); if (!items.length) return;
    const m = $('#ctx'), wrap = $('#wrap').getBoundingClientRect();
    S.ctx = { items: items, sel: items.findIndex(c => !c.sep), bar: true };
    m.innerHTML = items.map((c, i) => c.sep ? '<div class="sep"></div>' : '<div class="mi' + (c.danger ? ' danger' : '') + (c.dis ? ' dis' : '') + '" data-ci="' + i + '">' + (c.ico ? '<span class="mico">' + c.ico + '</span>' : IC.svg(c.i || 'chevR').replace('<svg', c.flip ? '<svg style="transform:rotate(180deg)"' : '<svg')) + '<span' + (c.head ? ' class="hd"' : '') + '>' + esc(c.n) + '</span>' + (c.hint ? '<span class="kk">' + esc(c.hint) + '</span>' : '') + '</div>').join('');
    m.classList.add('on', 'barmenu');
    decorateSfRows();
    const mw = m.offsetWidth, W = document.documentElement.clientWidth;
    let lx = x - wrap.left; lx = Math.max(8, Math.min(lx, W - mw - 8));
    m.style.left = lx + 'px'; m.style.top = (pillBottom() + 8) + 'px';
    paintCtx(); ensureAuxHeight();
  }
  function withBarItem(ctx, id) {
    if (!id) return ctx;
    const l = ctx.slice();
    const idx = l.findIndex(c => c.sep);
    const full = (S.bar || []).length >= BAR_MAX;
    const item = inBar(id) ? { n: 'Çubuktan kaldır', i: 'raptiye', f: () => barRemove(id) }
      : full ? { n: 'Çubuğa sabitle', i: 'raptiye', dis: true, hint: 'Çubuk dolu (' + BAR_MAX + '/' + BAR_MAX + ')' }
      : { n: 'Çubuğa sabitle', i: 'raptiye', f: () => barAdd(id, true) };
    if (idx >= 0) l.splice(idx + 1, 0, item); else l.push(item);
    return l;
  }
  // disabled items + hint text in the open-panel context menu (e.g. "Çubuk dolu (8/8)")
  const _openCtx = openCtx;
  openCtx = function (ix, x, y) {
    // every list: app rows that don't use ctxApp (e.g. "Kullanılmayan uygulamalar") still get the bar pin item
    const it0 = S.items[ix];
    if (it0 && Array.isArray(it0.ctx)) {
      const bid = barIdForKey(it0.key || '');
      // rebuilt on every open so "full bar" / "already on bar" state is current
      if (bid && barItem(bid)) it0.ctx = withBarItem(it0.ctx.filter(c => c.n !== 'Çubuğa sabitle' && c.n !== 'Çubuktan kaldır'), bid);
    }
    if (it0 && Array.isArray(it0.ctx)) {
      const sk = sfKeyForItem(it0);
      if (sk) it0.ctx = withSfItem(it0.ctx.filter(c => !c.sfrm), sk);
    }
    const ok = _openCtx(ix, x, y);
    if (ok && S.ctx) {
      const m = $('#ctx');
      S.ctx.items.forEach((c, i) => {
        const el = m.querySelector('[data-ci="' + i + '"]'); if (!el || c.sep) return;
        if (c.dis) el.classList.add('dis');
        if (c.hint && !el.querySelector('.kk')) el.insertAdjacentHTML('beforeend', '<span class="kk">' + esc(c.hint) + '</span>');
      });
      decorateSfRows();
    }
    return ok;
  };
  const _ctxMove = ctxMove;
  ctxMove = function (d) {
    const l = S.ctx.items; let i = S.ctx.sel;
    for (let n = 0; n < l.length; n++) { i = (i + d + l.length) % l.length; if (!l[i].sep && !l[i].dis) break; }
    if (l[i].sep || l[i].dis) return;
    S.ctx.sel = i; paintCtx();
  };
  const _ctxRun = ctxRun;
  ctxRun = function (i) { const c = S.ctx && S.ctx.items[i]; if (c && c.dis) return; _ctxRun(i); };

  const _ctxApp = ctxApp;
  ctxApp = function (a) { return withBarItem(_ctxApp(a), a && a.id); };
  // map a list item key to its bar id
  function barIdForKey(k) {
    if (/^(a|u):/.test(k)) return k.slice(2);
    if (/^(s|p|pj):/.test(k)) return k;
    return null;
  }

  // ------------------------------------------------------------ render hooks
  const _render = render;
  render = function (keepSel) {
    _render(keepSel);
    // smart folder mini icons
    document.querySelectorAll('#view .folder').forEach(f => {
      const ix = +f.getAttribute('data-i'); const it = S.items[ix]; if (!it || !/^cat:/.test(it.key)) return;
      const cat = it.key.slice(4); const fic = f.querySelector('.fic'); if (!fic || f.querySelector('.mini')) return;
      fic.outerHTML = miniGrid(sfTileList(cat));
    });
    renderQa();
  };
  const _renderPill = renderPill;
  renderPill = function () {
    _renderPill();
    const qi = $('#qi');
    if (qi && !S.open) qi.placeholder = S.idleMsg || 'Ne açmak istersin?';
    else if (qi && S.open && !S.form && !S.mode && !S.qb.v) qi.placeholder = 'Ne açmak istersin?';
    if (!S.open) { const ch = $('#chips'); ch.querySelectorAll('.kbd').forEach(k => k.remove()); }
    renderQa();
  };

  const _closeCtx = closeCtx;
  closeCtx = function () {
    const wasBar = !!(S.ctx && S.ctx.bar);
    _closeCtx();
    $('#ctx').classList.remove('barmenu');
    closeSfSub();
    if (wasBar && !S.open && !S.pop) send({ t: 'aux', on: false });
  };


  // ------------------------------------------------------------ smart folders: manual membership (Akıllı klasöre ekle ›)
  // S.prefs.smart = { custom: [names], add: { folder: [keys] }, rm: { folder: [keys] } }
  // keys: "a:<app id>", "s:<shortcut key>", "p:<path>", "pj:<path>"
  function sf() {
    let d = S.prefs.smart;
    if (!d || typeof d !== 'object') d = S.prefs.smart = {};
    if (!Array.isArray(d.custom)) d.custom = [];
    if (!d.add || typeof d.add !== 'object') d.add = {};
    if (!d.rm || typeof d.rm !== 'object') d.rm = {};
    return d;
  }
  function sfIsBuiltin(f) { return CAT_ORDER.indexOf(f) >= 0; }
  function sfFolders() {
    const d = sf(); const out = [];
    CAT_ORDER.forEach(c => { if (S.apps.some(a => a.cat === c && !a.hidden) || (d.add[c] || []).length) out.push(c); });
    d.custom.forEach(c => { if (out.indexOf(c) < 0) out.push(c); });
    return out;
  }
  function sfMemberKeys(f) {
    const d = sf(); const rm = d.rm[f] || []; const seen = {}; const out = [];
    if (sfIsBuiltin(f)) S.apps.forEach(a => { if (a.hidden || a.cat !== f) return; const k = 'a:' + a.id; if (rm.indexOf(k) < 0 && !seen[k]) { seen[k] = 1; out.push(k); } });
    (d.add[f] || []).forEach(k => { if (rm.indexOf(k) < 0 && !seen[k] && sfEntry(k)) { seen[k] = 1; out.push(k); } });
    return out;
  }
  function sfHas(f, key) { return sfMemberKeys(f).indexOf(key) >= 0; }
  function sfIsAuto(f, key) { if (!sfIsBuiltin(f) || key.indexOf('a:') !== 0) return false; const a = S.appsById[key.slice(2)]; return !!(a && a.cat === f && !a.hidden); }
  function sfEntry(key) {
    if (!key) return null;
    if (key.indexOf('a:') === 0) {
      const a = S.appsById[key.slice(2)]; if (!a) return null;
      return { key, name: a.name, ico: appIco(a), icoSm: appIco(a, true), app: a, open: m => runApp(a, m), ctx: () => ctxApp(a) };
    }
    const b = barItem(key); if (!b) return null;
    const ico = b.ico.replace(' sm"', '"');
    return { key, name: b.name, ico, icoSm: b.ico, open: m => barOpen(b, m === 'folder' ? 'folder' : ''), ctx: () => {
      const l = [{ n: 'Aç', i: 'play', f: () => barOpen(b) }];
      if (b.kind === 'web') l.push({ n: 'Gizli pencerede aç', i: 'eye', f: () => barOpen(b, 'private') });
      else l.push({ n: b.kind === 'folder' ? 'Üst klasörde göster' : 'Dosya konumunu aç', i: 'folder', f: () => barOpen(b, 'folder') });
      l.push({ n: 'Hedefi kopyala', i: 'copy', f: () => copyText(b.target) });
      l.push({ sep: 1 });
      return l;
    } };
  }
  function sfKeyForItem(it) {
    const k = (it && it.key) || '';
    if (/^(a|u):/.test(k)) return 'a:' + k.slice(2);
    if (/^(s|p|pj):/.test(k)) return k;
    return null;
  }
  function sfKeyForBar(id) { if (!id) return null; return /^(s|p|pj):/.test(id) ? id : 'a:' + id; }
  function sfSnapshot() { return JSON.stringify(sf()); }
  function sfRestore(snap) { S.prefs.smart = JSON.parse(snap); save('prefs'); render(true); }
  function sfSet(f, key, on) {
    const d = sf(); const auto = sfIsAuto(f, key);
    d.add[f] = (d.add[f] || []).filter(k => k !== key);
    d.rm[f] = (d.rm[f] || []).filter(k => k !== key);
    if (on && !auto) d.add[f].push(key);
    if (!on && auto) d.rm[f].push(key);
    save('prefs');
  }
  // toast "Discord · İnternet klasörüne eklendi · Geri al" (2 s)
  let sfToastT = 0;
  function sfToast(name, text, undoSnap) {
    const t = $('#toast'); if (!t) return;
    hideUndo();
    t.innerHTML = '<span class="ut">' + esc(name) + ' · ' + esc(text) + '</span>' + (undoSnap ? '<button class="ub" type="button">Geri al</button>' : '');
    t.classList.add('on', 'undo', 'sf');
    clearTimeout(S.toastT); clearTimeout(sfToastT);
    const b = t.querySelector('.ub');
    if (b) { b.onmousedown = e => { e.preventDefault(); e.stopPropagation(); }; b.onclick = e => { e.stopPropagation(); sfRestore(undoSnap); sfHideToast(); }; }
    sfToastT = setTimeout(sfHideToast, 2000);
  }
  function sfHideToast() { const t = $('#toast'); if (t && t.classList.contains('sf')) { t.classList.remove('on', 'undo', 'sf'); t.innerHTML = ''; } }
  function sfToggle(f, key) {
    const e = sfEntry(key); if (!e) return;
    const snap = sfSnapshot(); const had = sfHas(f, key);
    sfSet(f, key, !had);
    render(true);
    sfToast(e.name, f + (had ? ' klasöründen çıkarıldı' : ' klasörüne eklendi'), snap);
  }
  function sfCreate(name, key) {
    name = String(name || '').trim(); if (!name) return false;
    const d = sf();
    const all = CAT_ORDER.concat(d.custom);
    const ex = all.find(c => c.toLocaleLowerCase('tr') === name.toLocaleLowerCase('tr'));
    const f = ex || name;
    const snap = sfSnapshot();
    if (!ex) { d.custom.push(name); CAT[name] = { g: ['#8fb4d9', '#4a6f96'], r: '143,180,217', i: 'folder' }; }
    sfSet(f, key, true);
    const e = sfEntry(key);
    render(true);
    sfToast(e ? e.name : '', f + ' klasörüne eklendi', snap);
    return true;
  }
  // register saved custom folders in CAT (for colours / icons)
  function sfRegisterCustom() { sf().custom.forEach(c => { if (!CAT[c]) CAT[c] = { g: ['#8fb4d9', '#4a6f96'], r: '143,180,217', i: 'folder' }; }); }

  // pseudo app entries so folder tile views can show shortcuts / files
  function sfTileEntry(key) {
    const e = sfEntry(key); if (!e) return null;
    if (e.app) return e.app;
    const o = { id: key, name: e.name, _sfTile: '<div class="tile sftile">' + e.ico + '<span>' + esc(e.name) + '</span></div>' };
    o._sfIt = { key, act: m => e.open(m), ctx: e.ctx() };
    return o;
  }
  function sfTileList(f) { return sfMemberKeys(f).map(sfTileEntry).filter(Boolean); }

  // home: folder cards reflect manual membership; custom folders appended
  const _homeModel = homeModel;
  homeModel = function () {
    sfRegisterCustom();
    const H = _homeModel();
    const names = sfFolders();
    const prev = {}; (H.cats || []).forEach(c => prev[c.c] = c);
    H.cats = names.map(n => ({ c: n, l: sfTileList(n) })).filter(c => c.l.length || !sfIsBuiltin(c));
    let oc = S.prefs.openCat; if (oc && !H.cats.some(c => c.c === oc)) oc = H.cats.length ? H.cats[0].c : null; H.openCat = oc;
    if (oc) {
      const games = oc === 'Oyunlar';
      const l = sfTileList(oc);
      l.sort((a, b) => games ? ((b.last || 0) - (a.last || 0) || (b.cnt || 0) - (a.cnt || 0)) : (usageBoost('a:' + b.id, b) - usageBoost('a:' + a.id, a)));
      H.openList = l.slice(0, games ? 6 : 7); H.games = games;
    }
    return H;
  };
  const _modeModel = modeModel;
  modeModel = function (mo, q) {
    if (mo && mo.id === 'folder' && mo.data) {
      sfRegisterCustom();
      const cat = mo.data; const games = cat === 'Oyunlar';
      let l = sfTileList(cat);
      if (q) l = l.filter(a => score(a.name, q) > 0);
      l.sort((a, b) => games ? ((b.last || 0) - (a.last || 0) || a.name.localeCompare(b.name, 'tr')) : (usageBoost('a:' + b.id, b) - usageBoost('a:' + a.id, a)) || a.name.localeCompare(b.name, 'tr'));
      return { tiles: l, games: games, title: cat + ' · ' + l.length };
    }
    return _modeModel(mo, q);
  };
  // which smart folder is the item currently viewed in (for "Bu klasörden çıkar")
  function sfCurrentFolder() {
    if (!S.open) return null;
    if (S.mode) return S.mode.id === 'folder' ? S.mode.data : null;
    if (S.qb && S.qb.v.trim()) return null;
    return S.prefs.openCat || null;
  }

  // ------------------------------------------------------------ submenu UI
  const SF_FOLDER_IC = '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round"><path d="M3.5 7.5a2 2 0 0 1 2-2h3.6l2 2h7.4a2 2 0 0 1 2 2v8a2 2 0 0 1-2 2h-13a2 2 0 0 1-2-2z"/></svg>';
  const SF_CHEV = '<svg class="sfchev" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M9 6l6 6-6 6"/></svg>';
  let sfSub = null;   // { key, anchor, naming, name }
  function sfSubEl() {
    let el = $('#sctx');
    if (!el) { el = document.createElement('div'); el.id = 'sctx'; $('#wrap').appendChild(el); }
    return el;
  }
  function sfMini(f) {
    const l = sfTileList(f).slice(0, 4);
    let h = '<span class="sfmini">';
    for (let i = 0; i < 4; i++) h += '<span class="sfc">' + (l[i] ? (l[i]._sfTile ? sfEntry(l[i].id).icoSm : appIco(l[i], true)) : '') + '</span>';
    return h + '</span>';
  }
  function renderSfSub() {
    const el = sfSubEl();
    if (!sfSub || !S.ctx) { el.classList.remove('on'); return; }
    const key = sfSub.key;
    let h = '';
    sfFolders().forEach(f => {
      const on = sfHas(f, key);
      h += '<div class="sfr' + (on ? ' in' : '') + '" data-sf="' + esc(f) + '">' + sfMini(f) + '<span class="sfn">' + esc(f) + '</span>' +
        (on ? '<span class="sfck">' + IC.svg('check') + '</span>' : '<span class="sfcnt">' + sfMemberKeys(f).length + '</span>') + '</div>';
    });
    h += '<div class="sep"></div>';
    if (sfSub.naming) h += '<div class="sfin"><span class="sfplus">+</span><span class="sfname">' + esc(sfSub.name || '') + '<i class="sfcaret"></i></span></div>';
    else h += '<div class="sfr new" data-sfnew="1"><span class="sfplus">+</span><span class="sfn">Yeni klasör…</span></div>';
    el.innerHTML = h;
    el.classList.add('on');
    positionSfSub();
  }
  function positionSfSub() {
    const el = sfSubEl(); if (!sfSub || !sfSub.anchor) return;
    const wrap = $('#wrap').getBoundingClientRect(); const a = sfSub.anchor.getBoundingClientRect(); const ctx = $('#ctx').getBoundingClientRect();
    const w = 220, W = document.documentElement.clientWidth, H = document.documentElement.clientHeight;
    let left = ctx.right - wrap.left + 4;
    if (ctx.right + 4 + w > W - 8) left = ctx.left - wrap.left - w - 4;
    if (left < 8) left = 8;
    let top = a.top - wrap.top - 5;
    const h = el.offsetHeight;
    if (top + h > H - 8) top = Math.max(8, H - 8 - h);
    el.style.left = left + 'px'; el.style.top = top + 'px';
  }
  function closeSfSub() { sfSub = null; const el = $('#sctx'); if (el) el.classList.remove('on'); $('#ctx').querySelectorAll('.mi.sfopen').forEach(e => e.classList.remove('sfopen')); }
  function openSfSub(key, anchor) {
    if (sfSub && sfSub.key === key) { sfSub.anchor = anchor; positionSfSub(); return; }
    sfSub = { key, anchor, naming: false, name: '' };
    anchor.classList.add('sfopen');
    renderSfSub();
  }
  function sfMenuItem(key) { return { n: 'Akıllı klasöre ekle', i: 'folder', sf: key }; }
  // insert right below "Çubuğa sabitle" (or, in the bar menu, above the last divider before "Çubuktan kaldır")
  function withSfItem(ctx, key) {
    if (!key || !sfEntry(key)) return ctx;
    const l = ctx.filter(c => !c.sf);
    let idx = l.findIndex(c => c.n === 'Çubuğa sabitle');
    if (idx < 0) idx = l.findIndex(c => c.n === 'Çubuktan kaldır' && !c.danger);   // panel menu: same slot when already on the bar
    if (idx >= 0) { let j = idx + 1; while (j < l.length && l[j].sep) j++; l.splice(j, 0, sfMenuItem(key)); }
    else {
      const dgr = l.findIndex(c => c.n === 'Çubuktan kaldır');   // idle bar menu: above the divider + coral remove
      const sil = l.findIndex(c => c.n === 'Sil' && c.danger);   // keep coral Sil at the very bottom
      const anchor = dgr >= 0 ? dgr : sil;
      if (anchor >= 0) { let j = anchor; while (j > 0 && l[j - 1].sep) j--; l.splice(j, 0, sfMenuItem(key)); }
      else l.push(sfMenuItem(key));
    }
    const cur = sfCurrentFolder();
    if (cur && sfHas(cur, key) && !l.some(c => c.sfrm)) {
      const at = l.findIndex(c => c.sf) + 1;
      l.splice(at, 0, { n: 'Bu klasörden çıkar', i: 'folderOpen', sfrm: cur, f: () => sfToggle(cur, key) });
    }
    return l;
  }
  function decorateSfRows() {
    const m = $('#ctx');
    S.ctx.items.forEach((c, i) => {
      if (!c.sf) return;
      const el = m.querySelector('[data-ci="' + i + '"]'); if (!el) return;
      el.classList.add('sfrow');
      if (!el.querySelector('.sfchev')) el.insertAdjacentHTML('beforeend', SF_CHEV);
    });
  }

  // ------------------------------------------------------------ + popover
  function popCandidates() {
    const q = (S.pop && S.pop.q || '').trim();
    let l = S.apps.filter(a => !a.hidden && !inBar(a.id));
    if (q) l = l.map(a => ({ a: a, s: score(a.name, q) })).filter(x => x.s > 0).sort((x, y) => y.s - x.s || usageBoost('a:' + y.a.id, y.a) - usageBoost('a:' + x.a.id, x.a)).map(x => x.a);
    else l = l.slice().sort((a, b) => (b.cnt || 0) - (a.cnt || 0) || usageBoost('a:' + b.id, b) - usageBoost('a:' + a.id, a));
    return l.slice(0, q ? 6 : 5);
  }
  function renderPop() {
    const p = $('#pop'); if (!p) return;
    if (!S.pop) { p.classList.remove('show'); setTimeout(() => { if (!S.pop) p.classList.remove('on'); }, 150); auxOff(); return; }
    const list = popCandidates(); S.pop.list = list;
    if (S.pop.sel >= list.length) S.pop.sel = Math.max(0, list.length - 1);
    const q = S.pop.q;
    let h = '<div class="pop-s' + (q ? ' focus' : '') + '">' + IC.svg('search') + '<input id="popq" placeholder="Eklemek için uygulama ara…" autocomplete="off" spellcheck="false" value="' + esc(q) + '"></div>';
    h += '<div class="pop-h"><span>' + (q ? 'Sonuçlar' : 'Önerilen · en çok açtıkların') + '</span><span>' + (S.bar || []).length + ' / ' + BAR_MAX + '</span></div><div class="pop-l">';
    if (!list.length) h += '<div class="pop-e">' + (q ? 'Uygulama bulunamadı' : 'Eklenecek uygulama yok') + '</div>';
    list.forEach((a, i) => {
      h += '<div class="prow' + (i === S.pop.sel ? ' s' : '') + '" data-pa="' + esc(a.id) + '">' + appIco(a, true) + '<div class="pn"><div>' + hilite(a.name, q) + '</div><div class="pc">' + esc(a.cat || '') + '</div></div><span class="tg">' + IC.svg('plus') + '</span></div>';
    });
    h += '</div>';
    p.innerHTML = h; p.classList.add('on');
    requestAnimationFrame(() => p.classList.add('show'));
    // position under the slot
    const slot = $('#qslot'); const wrap = $('#wrap').getBoundingClientRect();
    let left = wrap.width - 14 - 320;
    if (slot) { const r = slot.getBoundingClientRect(); left = Math.min(left, r.right - 320 + 6); }
    left = Math.max(8, left);
    p.style.left = left + 'px';
    const pill = $('#pill').getBoundingClientRect();
    p.style.top = (pill.bottom - wrap.top + 8) + 'px';
    const inp = $('#popq'); if (inp) { try { inp.focus({ preventScroll: true }); inp.setSelectionRange(q.length, q.length); } catch (e) { } }
    auxOn();
  }
  function openPop() {
    if ((S.bar || []).length >= BAR_MAX) { toast('Çubuk dolu (' + BAR_MAX + '/' + BAR_MAX + ')'); return; }
    S.pop = { q: '', sel: 0, list: [] }; closeCtx();
    send({ t: 'aux', on: true });
    renderPop();
  }
  function closePop() { if (!S.pop) return; S.pop = null; renderPop(); renderQa(); }
  function auxOn() {
    requestAnimationFrame(() => {
      const p = $('#pop'); if (!S.pop || !p) return;
      const h = Math.ceil(p.getBoundingClientRect().bottom + 18);
      send({ t: 'auxh', h: h });
    });
  }
  function auxOff() { if (!S.open) send({ t: 'aux', on: false }); }
  function ensureAuxHeight() {
    if (S.open) return;
    requestAnimationFrame(() => {
      const m = $('#ctx'); if (!S.ctx) return;
      send({ t: 'auxh', h: Math.ceil(m.getBoundingClientRect().bottom + 18) });
    });
  }
  function popPick(id) {
    if (barAdd(id, true)) { closePop(); }
    else renderPop();
  }

  // ------------------------------------------------------------ events
  function bindDz() {
    const pill = $('#pill');
    // idle bar clicks: quick apps launch, + opens popover, x removes. Capture phase to beat the pill's open handler.
    pill.addEventListener('mousedown', e => {
      const qa = e.target.closest('[data-qa]');
      if (!qa) return;
      // never let a bar-icon press reach the pill's "open the panel" handler
      e.stopPropagation();
      if (e.button !== 0) { e.preventDefault(); return; }
      e.preventDefault();
      S.qaDown = qa.getAttribute('data-qa');   // launch on mouseup unless the icon was dragged
    }, true);

    // right pointer press on a bar icon: keep it away from any panel-opening handler; the contextmenu event opens the bar menu
    pill.addEventListener('pointerdown', e => {
      if (e.button !== 2) return;
      const qa = e.target.closest('[data-qa]'); if (!qa) return;
      e.preventDefault(); e.stopPropagation();
    }, true);

    // right click on bar icon
    document.addEventListener('contextmenu', e => {
      const qa = e.target.closest && e.target.closest('[data-qa]');
      if (!qa) return;
      e.preventDefault(); e.stopPropagation();
      if (S.pop) closePop();
      send({ t: 'aux', on: true, nofocus: true });   // grow the (transparent) window for the menu only; bar stays idle
      openBarCtx(qa.getAttribute('data-qa'), e.clientX, e.clientY);
    }, true);

    // popover
    const pop = $('#pop');
    pop.addEventListener('mousedown', e => { e.stopPropagation(); });
    pop.addEventListener('click', e => {
      const r = e.target.closest('[data-pa]'); if (r) popPick(r.getAttribute('data-pa'));
    });
    pop.addEventListener('input', e => { if (e.target.id === 'popq' && S.pop) { S.pop.q = e.target.value; S.pop.sel = 0; const v = e.target.value; renderPop(); } });
    pop.addEventListener('keydown', e => {
      if (!S.pop) return;
      if (e.key === 'Escape') { e.preventDefault(); e.stopPropagation(); closePop(); }
      else if (e.key === 'ArrowDown') { e.preventDefault(); S.pop.sel = Math.min(S.pop.list.length - 1, S.pop.sel + 1); paintPopSel(); }
      else if (e.key === 'ArrowUp') { e.preventDefault(); S.pop.sel = Math.max(0, S.pop.sel - 1); paintPopSel(); }
      else if (e.key === 'Enter') { e.preventDefault(); const a = S.pop.list[S.pop.sel]; if (a) popPick(a.id); }
    });

    // tools in open field
    $('#ptools').addEventListener('mousedown', e => {
      const t = e.target.closest('[data-pt]'), tb = e.target.closest('[data-tab]');
      if (!t && !tb) return;
      e.stopPropagation(); e.preventDefault();
      if (tb) { S.tab = tb.getAttribute('data-tab'); render(false); return; }
      const v = t.getAttribute('data-pt');
      if (v === 'cmd') setQuery('>');
      else if (v === 'help') setMode('help');
      else if (v === 'settings') setMode('settings');
    }, true);

    // preview buttons
    $('#pane').addEventListener('click', e => {
      const b = e.target.closest('[data-ap]'); if (!b) return;
      const a = $('#pane')._app; if (!a) return;
      const m = b.getAttribute('data-ap');
      runApp(a, m === 'open' ? '' : m);
    });

    // drag to reorder bar icons
    let dg = null;
    pill.addEventListener('pointerdown', e => {
      const qa = e.target.closest('[data-qa]'); if (!qa || e.button !== 0 || e.target.closest('[data-qx]')) return;
      dg = { id: qa.getAttribute('data-qa'), x: e.clientX, moved: false, el: qa };
    });
    window.addEventListener('pointermove', e => {
      if (!dg) return;
      if (!dg.moved && Math.abs(e.clientX - dg.x) > 6) { dg.moved = true; S.qaDragged = true; dg.el.classList.add('drag'); }
      if (!dg.moved) return;
      const els = [...$('#qa').querySelectorAll('[data-qa]')];
      let target = null;
      for (const el of els) { const r = el.getBoundingClientRect(); if (e.clientX < r.left + r.width / 2) { target = el; break; } }
      const from = S.bar.indexOf(dg.id);
      let to = target ? S.bar.indexOf(target.getAttribute('data-qa')) : S.bar.length;
      if (to > from) to--;
      if (to !== from && to >= 0) { S.bar.splice(from, 1); S.bar.splice(to, 0, dg.id); renderQa(); dg.el = $('#qa').querySelector('[data-qa="' + CSS.escape(dg.id) + '"]'); if (dg.el) dg.el.classList.add('drag'); }
    });
    window.addEventListener('pointerup', e => {
      if (!dg) return;
      if (dg.moved) { saveBar(); if (dg.el) dg.el.classList.remove('drag'); }
      dg = null;
    });
    // quick-app click = launch (if it wasn't a drag)
    pill.addEventListener('mouseup', e => {
      const id = S.qaDown; S.qaDown = null;
      if (!id || e.button !== 0 || S.qaDragged) { S.qaDragged = false; return; }
      const qa = e.target.closest('[data-qa]');
      if (!qa || qa.getAttribute('data-qa') !== id || e.target.closest('[data-qx]')) return;
      e.stopPropagation();
      if (S.pop) closePop();
      barOpen(barItem(id));
    }, true);
    window.addEventListener('mouseup', () => { S.qaDown = null; S.qaDragged = false; });

    // close popover when clicking elsewhere in the widget
    document.addEventListener('mousedown', e => {
      if (S.pop && !e.target.closest('#pop') && !e.target.closest('#qslot')) closePop();
    });
  }
  function paintPopSel() { $('#pop').querySelectorAll('.prow').forEach((e, i) => e.classList.toggle('s', i === S.pop.sel)); }

  // host events: popover keyboard + close
  const _onEv = onEv;
  onEv = function (d) {
    if (d.e === 'auxclose') { if (S.pop) closePop(); if (S.ctx && S.ctx.bar) closeCtx(); undoAux = false; hideUndo(); return; }
    if (d.e === 'close' || d.e === 'open') { if (S.pop) { S.pop = null; $('#pop').classList.remove('on', 'show'); } S.tab = d.e === 'open' ? 'all' : S.tab; }
    _onEv(d);
    renderQa();
  };

  // keyboard from host while popover open (hook forwards kd/ch when aux)
  function popKey(k) {
    if (k === 27) { closePop(); return; }
    if (k === 40) { S.pop.sel = Math.min(S.pop.list.length - 1, S.pop.sel + 1); paintPopSel(); return; }
    if (k === 38) { S.pop.sel = Math.max(0, S.pop.sel - 1); paintPopSel(); return; }
    if (k === 13) { const a = S.pop.list[S.pop.sel]; if (a) popPick(a.id); return; }
    if (k === 8) { S.pop.q = S.pop.q.slice(0, -1); S.pop.sel = 0; renderPop(); }
  }
  const _onKey = onKey;
  onKey = function (code) {
    const k = code & 0xFFFF;
    if (!S.open && S.pop) { popKey(k); return; }
    if (!S.open && S.ctx && S.ctx.bar) { if (k === 27) { closeCtx(); send({ t: 'aux', on: false }); } return; }
    _onKey(code);
  };
  const _onChar = onChar;
  onChar = function (c) {
    if (!S.open && S.pop) { const ch = String.fromCharCode(c); if (ch >= ' ') { S.pop.q += ch; S.pop.sel = 0; renderPop(); } return; }
    _onChar(c);
  };
  const _onPaste = onPaste;
  onPaste = function (t) {
    if (!S.open && S.pop) { S.pop.q += String(t || '').replace(/\r?\n/g, ' '); S.pop.sel = 0; renderPop(); return; }
    _onPaste(t);
  };
  // native input events must not duplicate the hook's characters
  bindDz();
  loadBar();
  // default bar once apps are ready
  const _refreshApps = refreshApps;
  refreshApps = async function () {
    await _refreshApps();
    if (!dzBarLoaded || !S.apps.length) { renderQa(); return; }
    if (!Array.isArray(S.bar)) S.bar = [];
    // keep web / folder / file entries; only drop app ids that no longer exist
    const n = S.bar.filter(id => /^(s|p|pj):/.test(id) || S.appsById[id]);
    if (n.length !== S.bar.length) S.bar = n;
    if (!S.bar.length && !S.prefs.barInit) { S.bar = defaultBar(); S.prefs.barInit = true; save('prefs'); saveBar(); }
    renderQa();
  };

  // ------------------------------------------------------------ smart folder submenu: events + keyboard
  function sfBind() {
    const m = $('#ctx');
    m.addEventListener('mouseover', e => {
      if (!S.ctx) return;
      const mi = e.target.closest('.mi'); if (!mi) return;
      const c = S.ctx.items[+mi.getAttribute('data-ci')];
      if (c && c.sf) openSfSub(c.sf, mi);
      else if (sfSub && !(sfSub.naming)) closeSfSub();
    });
    m.addEventListener('click', e => {
      const mi = e.target.closest('.mi'); if (!mi || !S.ctx) return;
      const c = S.ctx.items[+mi.getAttribute('data-ci')];
      if (c && c.sf) { e.stopPropagation(); openSfSub(c.sf, mi); }
    }, true);
    const sub = sfSubEl();
    // keep the parent menu open while using the submenu (app.js closes #ctx on mousedown outside it)
    sub.addEventListener('mousedown', e => { e.stopPropagation(); e.preventDefault(); }, true);
    sub.addEventListener('click', e => {
      if (!sfSub) return;
      e.stopPropagation();
      const nw = e.target.closest('[data-sfnew]');
      if (nw) { sfSub.naming = true; sfSub.name = ''; renderSfSub(); return; }
      const r = e.target.closest('[data-sf]');
      if (r) { const f = r.getAttribute('data-sf'), k = sfSub.key; closeCtx(); sfToggle(f, k); }
    });
    document.addEventListener('mousedown', e => {
      if (sfSub && !e.target.closest('#sctx') && !e.target.closest('#ctx .sfrow')) closeSfSub();
    }, true);
  }
  function sfNameKey(k, code) {
    if (k === 27) { sfSub.naming = false; sfSub.name = ''; renderSfSub(); return; }
    if (k === 13) { const n = sfSub.name, key = sfSub.key; if (n.trim()) { closeCtx(); sfCreate(n, key); } return; }
    if (k === 8) { sfSub.name = sfSub.name.slice(0, -1); renderSfSub(); }
  }
  const _onKeySf = onKey;
  onKey = function (code) {
    if (sfSub && sfSub.naming) { sfNameKey(code & 0xFFFF); return; }
    if (sfSub && (code & 0xFFFF) === 27) { closeSfSub(); return; }
    _onKeySf(code);
  };
  const _onCharSf = onChar;
  onChar = function (c) {
    if (sfSub && sfSub.naming) { const ch = String.fromCharCode(c); if (ch >= ' ' && sfSub.name.length < 32) { sfSub.name += ch; renderSfSub(); } return; }
    _onCharSf(c);
  };
  const _onPasteSf = onPaste;
  onPaste = function (t) {
    if (sfSub && sfSub.naming) { sfSub.name = (sfSub.name + String(t || '')).replace(/\s+/g, ' ').slice(0, 32); renderSfSub(); return; }
    _onPasteSf(t);
  };
  sfBind();


  // ------------------------------------------------------------ hover preview card (option B, designer values)
  // 400ms hover delay; card 420px wide, 12px outside the panel's right edge (left if no room), vertically aligned with the row;
  // 150ms slide-in; moving to another file row only swaps content; 200ms close delay; stays open over the card; Space toggles; Esc closes.
  const PV_W = 420, PV_GAP = 12, PV_HOVER = 400, PV_CLOSE = 200, PV_SIDE = PV_W + PV_GAP + 24;
  const hpv = { on: false, path: null, side: 0, row: null, openT: 0, closeT: 0, hoverRow: null, overCard: false, byKey: false, spaceUsed: false };
  // the fixed right preview pane is gone: nothing may split the sheet any more
  schedulePreview = function () { clearTimeout(pvT); S.pvPath = null; $('#sheet').classList.remove('split'); };
  hidePreview = function () { S.pvPath = null; $('#sheet').classList.remove('split'); };

  function hpvEl() {
    let el = $('#hpv');
    if (!el) { el = document.createElement('div'); el.id = 'hpv'; $('#wrap').appendChild(el); }
    return el;
  }
  function hpvFileOf(row) {
    if (!row) return null;
    const ix = +row.getAttribute('data-i'); const it = S.items[ix];
    return it && it.prev && it.prev.path ? it.prev : null;
  }
  function hpvPanelRect() {
    const p = $('#pill').getBoundingClientRect(); const s = $('#sheet');
    let right = p.right, left = p.left;
    if (s && s.classList.contains('on')) { const r = s.getBoundingClientRect(); right = Math.max(right, r.right); left = Math.min(left, r.left); }
    return { left, right };
  }
  function hpvSide(want) {
    if (hpv.side === want) return;
    hpv.side = want;
    document.body.style.setProperty('--hpv-l', (want < 0 ? PV_SIDE : 0) + 'px');
    document.body.style.setProperty('--hpv-r', (want > 0 ? PV_SIDE : 0) + 'px');
    send({ t: 'side', l: want < 0 ? PV_SIDE : 0, r: want > 0 ? PV_SIDE : 0 });
  }
  function hpvChooseSide() {
    const pr = hpvPanelRect(); const W = window.innerWidth;
    const roomRight = screen.availWidth - (window.screenX + pr.right) - PV_GAP;
    if (roomRight >= PV_W + 8) return 1;
    const roomLeft = (window.screenX + pr.left) - PV_GAP;
    if (roomLeft >= PV_W + 8) return -1;
    return 1;
  }
  function hpvPosition(animate) {
    const el = hpvEl(); const wrap = $('#wrap').getBoundingClientRect(); const pr = hpvPanelRect();
    const left = hpv.side > 0 ? pr.right + PV_GAP - wrap.left : pr.left - PV_GAP - PV_W - wrap.left;
    el.style.left = Math.round(left) + 'px';
    let top;
    if (hpv.row && hpv.row.isConnected) top = hpv.row.getBoundingClientRect().top - wrap.top;
    else top = $('#pill').getBoundingClientRect().bottom - wrap.top + 8;
    const h = el.offsetHeight || 300; const H = window.innerHeight;
    top = Math.max(6, Math.min(top, H - h - 6));
    el.style.top = Math.round(top) + 'px';
    el.classList.toggle('fromleft', hpv.side < 0);
    hpvSendRegion();
  }
  // tell the host which rectangles may receive the mouse; the rest of the widened window is click-through
  function hpvSendRegion() {
    if (!hpv.side) { send({ t: 'hpvreg', on: false }); return; }
    const off = 0;   // client coords already include the widened left strip
    const pr = hpvPanelRect(); const s = $('#sheet');
    const pill = $('#pill').getBoundingClientRect();
    let bottom = pill.bottom;
    if (s && s.classList.contains('on')) bottom = Math.max(bottom, s.getBoundingClientRect().bottom);
    const c = hpvEl().getBoundingClientRect();
    send({ t: 'hpvreg', on: true, px: Math.floor(pr.left + off) - 2, py: Math.floor(pill.top) - 2, pr: Math.ceil(pr.right + off) + 2, pb: Math.ceil(bottom) + 2,
      cx: Math.floor(c.left + off) - 2, cy: Math.floor(c.top) - 2, cr: Math.ceil(c.right + off) + 2, cb: Math.ceil(c.bottom) + 2 });
  }
  function hpvHtml(f, r) {
    const loading = r === undefined;
    let media;
    if (loading) media = '<span class="spin"></span>';
    else if (r && r.img) media = '<img src="' + r.img + '" onerror="this.parentNode.classList.add(\'noimg\');this.remove()">';
    else if (r && r.text) media = '<pre class="hpv-t">' + esc(r.text.slice(0, 1400)) + '</pre>';
    else media = '<div class="hpv-ic">' + (f.dir ? tintIco('folder', T.amber) : fileIco(f)) + '</div>';
    let meta = '';
    if (r && !loading) {
      if (f.dir) meta = (r.count != null ? fmtNum(r.count) + ' öğe' : '');
      else meta = [fmtSize(r.size), r.app, r.cloud ? 'Yalnızca bulutta' : ''].filter(Boolean).join(' · ');
    }
    return '<div class="hpv-m' + (r && r.text && !r.img ? ' txt' : '') + '">' + media + '</div>' +
      '<div class="hpv-i"><div class="hpv-n">' + esc(f.name || pathName(f.path)) + '</div><div class="hpv-s">' + esc(meta || shortPath(f.path)) + '</div></div>';
  }
  function hpvRender(f) {
    const el = hpvEl();
    const r = getA('pv:' + f.path, () => rpc('preview', { path: f.path }, 10000), 0);
    el.innerHTML = hpvHtml(f, r);
  }
  // re-render when async preview data arrives (app.js render calls this through the render hook)
  function hpvRefresh() { if (hpv.on && hpv.file) hpvRender(hpv.file); }
  function hpvShow(f, row, byKey) {
    clearTimeout(hpv.closeT); clearTimeout(hpv.openT);
    const wasOn = hpv.on;
    hpv.file = f; hpv.row = row || null; hpv.byKey = !!byKey;
    if (!wasOn) {
      hpvSide(hpvChooseSide());
      // wait one frame so the host has widened the window before positioning
      requestAnimationFrame(() => requestAnimationFrame(() => {
        const el = hpvEl();
        hpvRender(f); hpvPosition();
        el.classList.remove('show');
        void el.offsetWidth;
        el.classList.add('on');
        requestAnimationFrame(() => el.classList.add('show'));
      }));
      hpv.on = true; hpv.path = f.path;
      return;
    }
    if (hpv.path !== f.path) { hpv.path = f.path; hpvRender(f); }
    hpvPosition();
  }
  function hpvHide() {
    clearTimeout(hpv.openT); clearTimeout(hpv.closeT);
    if (!hpv.on) return;
    hpv.on = false; hpv.path = null; hpv.file = null; hpv.byKey = false;
    const el = hpvEl(); el.classList.remove('show');
    setTimeout(() => { if (!hpv.on) { el.classList.remove('on'); hpvSide(0); send({ t: 'hpvreg', on: false }); } }, 160);
  }
  function hpvScheduleClose() {
    clearTimeout(hpv.closeT);
    hpv.closeT = setTimeout(() => { if (!hpv.overCard && !hpv.hoverRow) hpvHide(); }, PV_CLOSE);
  }
  function hpvBind() {
    const view = $('#view');
    view.addEventListener('mouseover', e => {
      if (!S.open) return;
      const row = e.target.closest('[data-i]');
      const f = hpvFileOf(row);
      if (f) {
        hpv.hoverRow = row;
        clearTimeout(hpv.closeT);
        if (hpv.on) { if (hpv.path !== f.path) hpvShow(f, row, false); else { hpv.row = row; hpvPosition(); } return; }
        clearTimeout(hpv.openT);
        hpv.openT = setTimeout(() => { if (hpv.hoverRow === row && row.isConnected) hpvShow(f, row, false); }, PV_HOVER);
      } else {
        hpv.hoverRow = null;
        clearTimeout(hpv.openT);
        if (hpv.on && !hpv.byKey) hpvScheduleClose();
      }
    });
    view.addEventListener('mouseleave', () => { hpv.hoverRow = null; clearTimeout(hpv.openT); if (hpv.on && !hpv.byKey) hpvScheduleClose(); });
    document.addEventListener('mouseleave', () => { hpv.hoverRow = null; clearTimeout(hpv.openT); if (hpv.on) hpvScheduleClose(); });
    const card = hpvEl();
    card.addEventListener('mouseenter', () => { hpv.overCard = true; clearTimeout(hpv.closeT); });
    card.addEventListener('mouseleave', () => { hpv.overCard = false; if (hpv.on) hpvScheduleClose(); });
    // scrolling the list moves rows: keep alignment / close if the row disappeared
    view.addEventListener('scroll', () => { if (hpv.on) { if (hpv.row && hpv.row.isConnected) hpvPosition(); } }, true);
  }
  const _renderHpv = render;
  render = function (keepSel) {
    _renderHpv(keepSel);
    if (hpv.on) {
      if (!S.open) { hpvHide(); return; }
      // rows were rebuilt: re-find the hovered row by path
      if (hpv.path) {
        const rows = [...document.querySelectorAll('#view [data-i]')];
        const r = rows.find(e => { const f = hpvFileOf(e); return f && f.path === hpv.path; });
        if (r) hpv.row = r;
      }
      hpvRefresh(); hpvPosition();
    }
  };
  const _onKeyHpv = onKey;
  onKey = function (code) {
    const k = code & 0xFFFF;
    if (k === 27 && hpv.on) { hpvHide(); return; }
    if (k === 32 && S.open && !S.form && !S.ctx && !(sfSub && sfSub.naming)) {
      const it = S.items[S.sel];
      if (it && it.prev && it.prev.path) {
        if (hpv.on && hpv.path === it.prev.path) hpvHide();
        else { const row = document.querySelector('#view [data-i="' + S.sel + '"]'); hpvShow(it.prev, row, true); }
        hpv.spaceUsed = true;
        return;
      }
    }
    hpv.spaceUsed = false;
    _onKeyHpv(code);
  };
  const _onCharHpv = onChar;
  onChar = function (c) {
    if (c === 32 && hpv.spaceUsed) { hpv.spaceUsed = false; return; }
    _onCharHpv(c);
  };
  const _onEvHpv = onEv;
  onEv = function (d) {
    if (d.e === 'close') hpvHide();
    _onEvHpv(d);
  };
  hpvBind();
  window.hpvPreview = function (f) {
    if (!f || !f.path) return;
    const row = document.querySelector('#view [data-i="' + S.sel + '"]');
    if (hpv.on && hpv.path === f.path) hpvHide();
    else hpvShow(f, row, true);
  };

})();
