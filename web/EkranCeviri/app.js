(function () {
  const chromeWv = window.chrome && window.chrome.webview;
  function send(t) { try { if (chromeWv) chromeWv.postMessage(t); } catch (e) {} }
  const $ = function (id) { return document.getElementById(id); };
  let state = {};
  let drop = null;

  function closeMenus() {
    ["srcMenu", "tgtMenu"].forEach(function (id) {
      $(id).hidden = true;
      $(id).parentElement.classList.remove("open");
    });
    if (drop) { drop = null; send("drop:0"); }
  }

  function fillMenu(menu, items, selected) {
    menu.innerHTML = "";
    (items || []).forEach(function (it) {
      const d = document.createElement("div");
      d.className = "item" + (it.code === selected ? " active" : "");
      d.textContent = it.name;
      d.setAttribute("data-code", it.code);
      menu.appendChild(d);
    });
  }

  function openMenu(which) {
    const box = $(which === "src" ? "srcBox" : "tgtBox");
    const menu = $(which === "src" ? "srcMenu" : "tgtMenu");
    const other = $(which === "src" ? "tgtMenu" : "srcMenu");
    other.hidden = true;
    other.parentElement.classList.remove("open");
    fillMenu(menu, which === "src" ? state.srcLangs : state.tgtLangs, which === "src" ? state.src : state.tgt);
    menu.hidden = false;
    box.classList.add("open");
    drop = which;
    send("drop:1");
  }

  function reportH() {
    const card = $("card");
    const r = card.getBoundingClientRect();
    const h = Math.ceil(r.height);
    send("h:" + h);
  }

  function render(s) {
    state = s || {};
    $("lang").textContent = state.lang || "";
    const showLangs = !!state.showLangs;
    $("langs").classList.toggle("hidden", !showLangs);
    $("swap").classList.toggle("hidden", !showLangs || !!state.copyOnly);
    $("tgtBox").classList.toggle("hidden", !showLangs || !!state.copyOnly);
    $("srcLab").textContent = state.srcLabel || "";
    let tgtName = "";
    (state.tgtLangs || []).forEach(function (it) { if (it.code === state.tgt) tgtName = it.name; });
    $("tgtLab").textContent = tgtName;
    const showOrig = !!state.showOrig;
    $("orig").textContent = showOrig ? (state.orig || "") : "";
    $("orig").classList.toggle("hidden", !showOrig);
    $("trans").textContent = state.trans || "";
    $("trans").style.maxHeight = (state.transMax || 220) + "px";
    $("trans").style.fontSize = (state.transPt || 13) + "pt";
    $("bCopy").textContent = state.copy || "Kopyala";
    $("bCopyOrig").textContent = state.copyOrig || "Orijinali kopyala";
    $("bCopyOrig").classList.toggle("hidden", !showOrig);
    $("bSpeak").textContent = state.speak || "Sesli oku";
    $("bSpeak").classList.toggle("hidden", !!state.copyOnly);
    $("bClose").textContent = "Kapat";
    const en = state.enabled !== false;
    const len = state.langEnabled !== false;
    ["bCopy","bCopyOrig","bSpeak"].forEach(function (id) { $(id).disabled = !en; });
    $("srcBox").classList.toggle("off", !len);
    $("tgtBox").classList.toggle("off", !len);
    $("swap").disabled = !len;
    if (!drop) closeMenus();
    requestAnimationFrame(function () { requestAnimationFrame(reportH); });
  }

  $("srcBox").addEventListener("click", function (e) {
    if (e.target.closest(".menu")) return;
    if (drop === "src") closeMenus(); else openMenu("src");
  });
  $("tgtBox").addEventListener("click", function (e) {
    if (e.target.closest(".menu")) return;
    if (drop === "tgt") closeMenus(); else openMenu("tgt");
  });
  $("srcMenu").addEventListener("click", function (e) {
    const it = e.target.closest(".item"); if (!it) return;
    send("src:" + it.getAttribute("data-code"));
    closeMenus();
  });
  $("tgtMenu").addEventListener("click", function (e) {
    const it = e.target.closest(".item"); if (!it) return;
    send("tgt:" + it.getAttribute("data-code"));
    closeMenus();
  });
  $("swap").addEventListener("click", function (e) { e.stopPropagation(); closeMenus(); send("swap"); });
  $("bCopy").addEventListener("click", function () { send("copy"); });
  $("bCopyOrig").addEventListener("click", function () { send("copyorig"); });
  $("bSpeak").addEventListener("click", function () { send("speak"); });
  $("bClose").addEventListener("click", function () { send("close"); });
  document.addEventListener("click", function (e) {
    if (drop && !e.target.closest(".sel")) closeMenus();
  });
  document.addEventListener("keydown", function (e) {
    if (e.key === "Escape") { if (drop) { closeMenus(); e.preventDefault(); } }
  });

  if (chromeWv) {
    chromeWv.addEventListener("message", function (ev) {
      const m = ev.data;
      if (typeof m === "string") {
        if (m === "esc") { closeMenus(); return; }
        if (m.indexOf("{") === 0) {
          try { render(JSON.parse(m)); } catch (e) {}
        }
      } else if (m && typeof m === "object") render(m);
    });
  }
  send("ready");
})();
