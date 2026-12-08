// Find and replace inside Write mode (Ctrl+F / Ctrl+H / the toolbar's magnifier).
//
// Matches are found in the document's text blocks (paragraphs, headings, cells, code blocks),
// so formatting never gets in the way: "bold move" is found in "**bold** move". Replacing goes
// through ProseMirror, so it keeps the formatting of the text it replaces and is one undo step.
// The find bar floats at the top right; the matches are highlighted while it is open.

import { Plugin, PluginKey, TextSelection } from '@milkdown/kit/prose/state';
import { Decoration, DecorationSet } from '@milkdown/kit/prose/view';

export const findKey = new PluginKey('bv-find');

/**
 * Every match of query in doc: [{ from, to }] in document order. Inline nodes that aren't text
 * (images, line breaks) count as characters that never match, so positions map exactly.
 */
export function findMatches(doc, query, caseSensitive = false) {
  if (!query) return [];
  const fold = (s) => (caseSensitive ? s : s.toLowerCase());
  const needle = fold(query);
  const out = [];
  doc.descendants((node, pos) => {
    if (!node.isTextblock) return true;
    let text = '';
    node.forEach((child) => { text += child.isText ? child.text : '￼'.repeat(child.nodeSize); });
    const hay = fold(text);
    if (hay.length !== text.length) return false; // a letter whose lower case has another length: skip, never mis-highlight
    for (let i = hay.indexOf(needle); i >= 0; i = hay.indexOf(needle, i + needle.length))
      out.push({ from: pos + 1 + i, to: pos + 1 + i + needle.length });
    return false;
  });
  return out;
}

const EMPTY = { query: '', caseSensitive: false, matches: [], current: -1 };

function findPlugin() {
  return new Plugin({
    key: findKey,
    state: {
      init: () => EMPTY,
      apply(tr, prev) {
        const meta = tr.getMeta(findKey);
        if (!meta && !tr.docChanged) return prev;
        const query = meta?.query ?? prev.query;
        const caseSensitive = meta?.caseSensitive ?? prev.caseSensitive;
        const matches = findMatches(tr.doc, query, caseSensitive);
        let current = meta && 'current' in meta ? meta.current : prev.current;
        // "near": the first match at or after this position (wrapping round to the first).
        if (meta?.near != null) current = matches.findIndex((m) => m.from >= meta.near);
        if (!matches.length) current = -1;
        else if (current < 0 || current >= matches.length) current = 0;
        return { query, caseSensitive, matches, current };
      },
    },
    props: {
      decorations(state) {
        const { matches, current } = findKey.getState(state);
        if (!matches.length) return null;
        return DecorationSet.create(state.doc, matches.map((m, i) =>
          Decoration.inline(m.from, m.to, { class: i === current ? 'bv-find-match bv-find-current' : 'bv-find-match' })));
      },
    },
  });
}

const button = (html, title, cls = '') => {
  const b = document.createElement('button');
  b.type = 'button';
  b.className = 'bv-find-btn' + (cls ? ' ' + cls : '');
  b.innerHTML = html;
  b.title = title;
  b.setAttribute('aria-label', title);
  return b;
};

/** Returns { plugin, open(replace), close(), next(), prev(), isOpen(), element }. */
export function createFind() {
  let view = null;
  let origin = 0; // where the search started: the first match after this is the current one

  const bar = document.createElement('div');
  bar.className = 'bv-find';
  bar.hidden = true;
  bar.innerHTML = `
    <div class="bv-find-row">
      <input class="bv-find-input" type="text" placeholder="Find" spellcheck="false" aria-label="Find">
      <span class="bv-find-count"></span>
    </div>
    <div class="bv-find-row bv-find-replace" hidden>
      <input class="bv-replace-input" type="text" placeholder="Replace with" spellcheck="false" aria-label="Replace with">
    </div>`;
  const [findRow, replaceRow] = bar.querySelectorAll('.bv-find-row');
  const input = bar.querySelector('.bv-find-input');
  const replaceInput = bar.querySelector('.bv-replace-input');
  const count = bar.querySelector('.bv-find-count');
  const caseBtn = button('Aa', 'Match case', 'case');
  const prevBtn = button('↑', 'Previous match (Shift+Enter, Shift+F3)');
  const nextBtn = button('↓', 'Next match (Enter, F3)');
  const replaceToggle = button('⇄', 'Show replace (Ctrl+H)');
  const closeBtn = button('✕', 'Close (Esc)');
  findRow.append(caseBtn, prevBtn, nextBtn, replaceToggle, closeBtn);
  const replaceBtn = button('Replace', 'Replace this match', 'wide');
  const allBtn = button('All', 'Replace every match', 'wide');
  replaceRow.append(replaceBtn, allBtn);

  const st = () => (view ? findKey.getState(view.state) : EMPTY);
  let note = ''; // a one-off message ("Replaced 4") until the next search

  function refresh() {
    const { query, matches, current, caseSensitive } = st();
    caseBtn.classList.toggle('on', caseSensitive);
    caseBtn.setAttribute('aria-pressed', String(caseSensitive));
    replaceToggle.classList.toggle('on', !replaceRow.hidden);
    count.textContent = note || (!query ? '' : matches.length ? `${current + 1} of ${matches.length}` : 'No results');
    count.classList.toggle('none', !note && !!query && !matches.length);
    for (const b of [prevBtn, nextBtn, replaceBtn, allBtn]) b.disabled = !matches.length;
  }

  function search(extra = {}) {
    if (!view) return;
    note = '';
    view.dispatch(view.state.tr.setMeta(findKey, { query: input.value, ...extra }));
    showCurrent();
  }

  /** Select the current match in the editor and scroll to it (focus stays where it is). */
  function showCurrent() {
    const { matches, current } = st();
    const m = matches[current];
    if (m && view) view.dispatch(view.state.tr.setSelection(TextSelection.create(view.state.doc, m.from, m.to)).scrollIntoView());
    refresh();
  }

  function step(dir) {
    const { matches, current } = st();
    if (!view || !matches.length) return;
    note = '';
    view.dispatch(view.state.tr.setMeta(findKey, { current: (current + dir + matches.length) % matches.length }));
    showCurrent();
  }

  function replaceOne() {
    const { matches, current } = st();
    const m = matches[current];
    if (!view || !m) return;
    view.dispatch(view.state.tr.insertText(replaceInput.value, m.from, m.to).setMeta(findKey, { near: m.from + replaceInput.value.length }));
    showCurrent();
  }

  function replaceAll() {
    const { matches } = st();
    if (!view || !matches.length) return;
    const tr = view.state.tr;
    for (let i = matches.length - 1; i >= 0; i--) tr.insertText(replaceInput.value, matches[i].from, matches[i].to);
    view.dispatch(tr);
    note = `Replaced ${matches.length}`;
    refresh();
  }

  function open(replace = false) {
    if (!view) return;
    if (!bar.isConnected) document.body.appendChild(bar);
    const { from, to, $from } = view.state.selection;
    const picked = from < to && $from.sameParent(view.state.selection.$to) ? view.state.doc.textBetween(from, to) : '';
    if (picked && picked.length <= 200 && !picked.includes('\n')) input.value = picked;
    if (replace) replaceRow.hidden = false;
    bar.hidden = false;
    document.body.classList.add('bv-finding');
    origin = from;
    search({ near: origin, caseSensitive: st().caseSensitive });
    (replace && input.value ? replaceInput : input).focus();
    (replace && input.value ? replaceInput : input).select();
  }

  function close(focusEditor = true) {
    if (bar.hidden) return;
    bar.hidden = true;
    document.body.classList.remove('bv-finding');
    if (view) view.dispatch(view.state.tr.setMeta(findKey, { query: '' }));
    if (focusEditor) view?.focus();
  }

  const stop = (e) => { e.preventDefault(); e.stopPropagation(); };
  input.addEventListener('input', () => search({ near: origin }));
  input.addEventListener('keydown', (e) => {
    if (e.key === 'Enter') { stop(e); step(e.shiftKey ? -1 : 1); }
  });
  replaceInput.addEventListener('keydown', (e) => {
    if (e.key === 'Enter') { stop(e); if (e.ctrlKey) replaceAll(); else replaceOne(); }
  });
  bar.addEventListener('keydown', (e) => {
    if (e.key === 'Escape') { stop(e); close(); }
  });
  // mousedown + preventDefault keeps the typing focus in the find box.
  const click = (b, fn) => b.addEventListener('mousedown', (e) => { e.preventDefault(); if (e.button === 0 && !b.disabled) fn(); });
  click(caseBtn, () => search({ caseSensitive: !st().caseSensitive, near: origin }));
  click(prevBtn, () => step(-1));
  click(nextBtn, () => step(1));
  click(replaceToggle, () => { replaceRow.hidden = !replaceRow.hidden; refresh(); if (!replaceRow.hidden) replaceInput.focus(); });
  click(closeBtn, () => close());
  click(replaceBtn, replaceOne);
  click(allBtn, replaceAll);

  const plugin = new Plugin({
    ...findPlugin().spec,
    view(v) {
      view = v;
      // Reloading the note rebuilds plugin views; the bar stays (and searches the new text).
      if (!bar.hidden) queueMicrotask(() => search({ near: origin }));
      return {
        update(v2, prev) { view = v2; if (!bar.hidden && v2.state.doc !== prev.doc) { note = ''; refresh(); } },
        destroy() { if (view === v) view = null; },
      };
    },
  });

  return {
    plugin,
    element: bar,
    open,
    close,
    next: () => step(1),
    prev: () => step(-1),
    isOpen: () => !bar.hidden,
    /** F3 with the bar closed searches again for the last thing searched. */
    hasQuery: () => !!input.value,
  };
}
