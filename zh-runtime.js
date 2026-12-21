/* Runtime Chinese translation for dynamically rendered wiki content. */
(() => {
  /* GitHub Pages subpath shim: keep clean-URL navigation inside this repo. */
  const BASE = '/Melvor-idle-2-Wiki-';
  const withBase = u => (typeof u === 'string' && u.startsWith('/') && !u.startsWith(BASE + '/') && u !== BASE)
    ? BASE + u : u;
  for (const method of ['pushState', 'replaceState']) {
    const original = history[method].bind(history);
    history[method] = (state, title, url) => original(state, title, url == null ? url : withBase(url));
  }
  document.addEventListener('click', e => {
    const a = e.target && e.target.closest && e.target.closest('a[href^="/"]');
    if (!a || e.defaultPrevented || e.metaKey || e.ctrlKey || e.shiftKey) return;
    const href = a.getAttribute('href');
    if (!href || href.startsWith(BASE + '/') || href.startsWith('//')) return;
    a.setAttribute('href', withBase(href));
  }, true);

  const map = window.ZH_MAP || {};
  const keys = Object.keys(map).filter(k => k.length >= 3);
  if (!keys.length) return;

  /* Prefix trie for fast longest-match lookup (a 10k-alternative RegExp is far too slow). */
  const prefixes = new Set();
  for (const k of keys) {
    for (let i = 1; i <= k.length; i++) prefixes.add(k.slice(0, i));
  }
  const isWord = c => !!c && /[A-Za-z0-9]/.test(c);
  const tr = s => {
    if (!s || !s.trim()) return s;
    let out = '', i = 0;
    while (i < s.length) {
      let pref = '', j = i, best = '', bestLen = 0;
      while (j < s.length) {
        const next = pref + s[j];
        if (!prefixes.has(next)) break;
        pref = next;
        j++;
        if (j - i >= 3 && map[pref] !== undefined) { best = pref; bestLen = j - i; }
      }
      if (best && !isWord(s[i - 1]) && !isWord(s[i + bestLen])) {
        out += map[best];
        i += bestLen;
      } else {
        out += s[i];
        i++;
      }
    }
    return out;
  };

  const skip = new Set(['SCRIPT', 'STYLE', 'SVG', 'MATH', 'TEMPLATE']);
  const attrs = ['alt', 'title', 'placeholder', 'aria-label', 'aria-description', 'content', 'value'];
  function node(n) {
    if (n.nodeType === 3) {
      if (n.parentNode && skip.has(n.parentNode.nodeName)) return;
      const out = tr(n.nodeValue);
      if (out !== n.nodeValue) n.nodeValue = out;
    } else if (n.nodeType === 1) {
      if (skip.has(n.nodeName)) return;
      for (const a of attrs) { const v = n.getAttribute(a); if (v) { const o = tr(v); if (o !== v) n.setAttribute(a, o); } }
    }
  }
  function walk(root) {
    if (!root) return;
    const w = document.createTreeWalker(root, NodeFilter.SHOW_TEXT | NodeFilter.SHOW_ELEMENT, null);
    let n; while ((n = w.nextNode())) node(n);
  }
  walk(document.documentElement);
  const mo = new MutationObserver(ms => {
    for (const m of ms) {
      if (m.type === 'characterData') node(m.target);
      else if (m.type === 'childList') {
        for (const n of m.addedNodes) {
          if (n.nodeType === 1) walk(n);
          else if (n.nodeType === 3 && n.parentNode) node(n);
        }
      }
    }
  });
  mo.observe(document.body, { childList: true, subtree: true, characterData: true });
  document.documentElement.lang = 'zh-CN';
})();
