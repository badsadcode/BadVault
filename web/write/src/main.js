// The Write mode page inside WebView2. BadVault (C#) drives it through
// window.bv.* via ExecuteScriptAsync; the page answers with postMessage.
//
//   host -> page  bv.load(markdown, baseHref)   bv.setTheme(vars, isDark, fontSize)
//                 bv.command(name)  bv.insertText(text)  bv.flush() -> markdown|null  bv.focus()
//                 bv.scrollToHeading(text)  bv.setVault({notes, tags})
//                 bv.setToolbar(show)  bv.insertImage(src, alt)  bv.insertLink(href, text)
//                 bv.find(replace)  bv.setFocus({on, dim, typewriter, columnChars})
//                 bv.escape() -> whether the page used the Esc (closed a menu or the find bar)
//   page -> host  {type:'ready'} {type:'change', markdown} {type:'link', kind, target}
//                 {type:'key', key}  (shortcuts the page doesn't own)
//                 {type:'pickImage'}  (toolbar: ask for a picture; host answers with bv.insertImage)
//                 {type:'picture', target, wiki, nth}  (double-click on a picture: open it in the Sketchpad)
//                 {type:'sketch'}     (toolbar: open BadVault's Sketchpad; the drawing comes back as ![[…]] text)

import { createEditor } from './editor.js';
import { propertiesBox } from './properties.js';
import { createTopBar } from './topbar.js';
import { createFind } from './find.js';
import { createFocus } from './focus.js';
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

const find = createFind();
const focusMode = createFocus();
const topbar = createTopBar({
  run: (name, arg) => ed?.command(name, arg),
  onImage: () => post({ type: 'pickImage' }),
  onSketch: () => post({ type: 'sketch' }),
  onFind: () => find.open(false),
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
        onLink: (kind, target) => post(kind === 'picture' ? { type: 'picture', ...target } : { type: 'link', kind, target }),
        onSpecial: (name) => { if (name === 'properties') props.create(); },
        plugins: [topbar.plugin, find.plugin, focusMode.plugin],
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
  /** A video's time link: at the caret, without taking the keyboard from the video. */
  insertLink(href, text) { return ed ? !!ed.command('insertLink', { href, text }) : false; },
  setToolbar(show) { document.body.classList.toggle('bv-has-toolbar', !!show); },
  focus() { if (!find.isOpen()) ed?.focus(); },
  find(replace) { find.open(!!replace); },
  setFocus(options) { focusMode.set(options); },
  /**
   * In Focus mode Esc means "leave Focus", but only once nothing in the page wants it:
   * BadVault asks first. Closes the find bar, or offers the key to whatever has the focus
   * (the / menu, the link box...); true if something used it.
   */
  escape() {
    const esc = (target) => !target.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', code: 'Escape', keyCode: 27, bubbles: true, cancelable: true }));
    if (find.isOpen()) { find.close(); return true; }
    // The [[ / # / "/" menu: the editor closes it on Esc.
    if (document.querySelector('.bv-suggest:not([hidden])') && ed) { esc(ed.view().dom); return true; }
    // Typing in a popup (link box, toolbar menu) or the Properties box.
    const active = document.activeElement;
    if (active instanceof Element && active.closest('.bv-popup, #frontmatter')) return esc(active);
    return false;
  },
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

// Find: Ctrl+F, Ctrl+H (with replace), F3 / Shift+F3 for the next / previous match.
document.addEventListener('keydown', (e) => {
  const k = e.key.toLowerCase();
  if (e.ctrlKey && !e.shiftKey && !e.altKey && (k === 'f' || k === 'h')) { e.preventDefault(); find.open(k === 'h'); }
  else if (e.key === 'F3' && !e.ctrlKey && !e.altKey) {
    e.preventDefault();
    if (find.isOpen()) e.shiftKey ? find.prev() : find.next();
    else if (find.hasQuery()) find.open(false);
  }
});

// Never navigate away by dropping a file onto the page.
window.addEventListener('dragover', (e) => e.preventDefault());
window.addEventListener('drop', (e) => { if (!root.contains(e.target)) e.preventDefault(); });
window.addEventListener('blur', () => { if (pending) sendNow(); });

post({ type: 'ready' });
