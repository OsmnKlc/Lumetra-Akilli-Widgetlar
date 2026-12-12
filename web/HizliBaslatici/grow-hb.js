/* grow-fix (HB): keep --grow-idle-b = bottom of the idle pill (+ its shadow room) so the idle clip shows exactly the pill */
(function () {
  var pill = document.getElementById('pill'), wrap = document.getElementById('wrap');
  if (!pill || !wrap) return;
  function upd() {
    if (!document.body.classList.contains('idle')) return;
    var r = pill.getBoundingClientRect();
    document.documentElement.style.setProperty('--grow-idle-b', Math.ceil(r.bottom + 8) + 'px');
  }
  new MutationObserver(upd).observe(document.body, { attributes: true, attributeFilter: ['class'] });
  window.addEventListener('resize', upd);
  setTimeout(upd, 100); setTimeout(upd, 800);
})();
