// The Write mode page inside WebView2. BadVault (C#) drives it through
// window.bv.* via ExecuteScriptAsync; the page answers with postMessage.
//
//   host -> page  bv.load(markdown, baseHref)   bv.setTheme(vars, isDark, fontSize)
//                 bv.command(name)  bv.insertText(text)  bv.flush() -> markdown|null  bv.focus()
//                 bv.scrollToHeading(text)  bv.setVault({notes, tags})
//                 bv.setToolbar(show)  bv.insertImage(src, alt)
//   page -> host  {type:'ready'} {type:'change', markdown} {type:'link', kind, target}
//                 {type:'key', key}  (shortcuts the page doesn't own)
//                 {type:'pickImage'}  (toolbar: ask for a picture; host answers with bv.insertImage)

import { createEditor } from './editor.js';
import { propertiesBox } from './properties.js';
import { createTopBar } from './topbar.js';
import './write.css';

const post = (msg) => window.chrome?.webview?.postMessage(msg);
const root = document.getElementById('editor');
const fmBox = document.getElementById('frontmatter');

let ed = null;
let pendingVault = null;
let pending = null;      // debounce timer
let firstDirty = 0;      // when the current unsent burst started
const IDLE_MS = 250, MAX_WAIT_MS = 1500;

function sendNow() {
  clearTimeout(pending); pending = null; firstDirty = 0;
  if (!ed) return null;
  const markdown = ed.getMarkdown();
  post({ type: 'change', markdown });
  return markdown;
}

function onDirty() {
  const now = Date.now();
  if (!firstDirty) firstDirty = now;
  clearTimeout(pending);
  pending = setTimeout(sendNow, now - firstDirty > MAX_WAIT_MS ? 0 : IDLE_MS);
}

const props = propertiesBox(fmBox, {
  get: () => ed?.frontmatter ?? '',
  set: (fm) => { ed?.setFrontmatter(fm); props.render(); },
});
const showFrontmatter = () => props.render();

const topbar = createTopBar({
  run: (name, arg) => ed?.command(name, arg),
  onImage: () => post({ type: 'pickImage' }),
});
document.body.classList.add('bv-has-toolbar');

window.bv = {
  async load(markdown, baseHref) {
    if (baseHref) document.getElementById('base').href = baseHref;
    if (pending) sendNow();
    if (ed) ed.setMarkdown(markdown);
    else {
      ed = await createEditor(root, {
        markdown,
        onDirty,
        onLink: (kind, target) => post({ type: 'link', kind, target }),
        onSpecial: (name) => { if (name === 'properties') props.create(); },
        plugins: [topbar.plugin],
      });
      if (pendingVault) ed.setVault(pendingVault);
    }
    showFrontmatter();
  },
  setTheme(vars, isDark, fontSize) {
    const s = document.documentElement.style;
    for (const [k, v] of Object.entries(vars)) s.setProperty(k, v);
    if (fontSize) s.setProperty('--font-size', fontSize + 'px');
    document.documentElement.classList.toggle('light', !isDark);
  },
  setVault(v) { if (ed) ed.setVault(v); else pendingVault = v; },
  /** Send any pending change right away; returns the markdown, or null if nothing was pending. */
  flush() { return pending ? sendNow() : null; },
  command(name) { if (ed) { ed.command(name); ed.focus(); } },
  select(text) { return ed ? ed.select(text) : false; },
  insertText(text) { if (ed) { ed.insertText(text); ed.focus(); } },
  insertImage(src, alt) { if (ed) { ed.command('image', { src, alt: alt ?? '' }); ed.focus(); } },
  setToolbar(show) { document.body.classList.toggle('bv-has-toolbar', !!show); },
  focus() { ed?.focus(); },
  scrollToHeading(text) {
    const want = text.trim().toLowerCase();
    for (const h of root.querySelectorAll('h1,h2,h3,h4,h5,h6'))
      if (h.textContent.trim().toLowerCase() === want) { h.scrollIntoView({ block: 'start', behavior: 'smooth' }); return; }
  },
};

// Links: Ctrl+click follows (plain click edits, like any editor).
root.addEventListener('click', (e) => {
  const a = e.target instanceof Element ? e.target.closest('a[href]') : null;
  if (!a || !(e.ctrlKey || e.metaKey)) return;
  e.preventDefault();
  post({ type: 'link', kind: 'url', target: a.getAttribute('href') });
}, true);

// Ctrl+K: link the selection (the bubble's link box), or with nothing selected
// open the toolbar's link editor to type both the text and the address.
document.addEventListener('keydown', (e) => {
  if (!(e.ctrlKey && !e.shiftKey && !e.altKey && e.key.toLowerCase() === 'k')) return;
  const btn = document.querySelector('.bv-bubble:not([hidden]) [data-cmd="link"]');
  if (btn) { e.preventDefault(); btn.dispatchEvent(new MouseEvent('mousedown', { bubbles: true, cancelable: true })); }
  else if (root.contains(document.activeElement) && topbar.openLink()) e.preventDefault();
});

// Never navigate away by dropping a file onto the page.
window.addEventListener('dragover', (e) => e.preventDefault());
window.addEventListener('drop', (e) => { if (!root.contains(e.target)) e.preventDefault(); });
window.addEventListener('blur', () => { if (pending) sendNow(); });

post({ type: 'ready' });
