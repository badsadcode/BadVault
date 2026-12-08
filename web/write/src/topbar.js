// The fixed formatting toolbar along the top of Write mode: a button for every
// action, for people who'd rather not learn Markdown syntax (bubble, / menu and
// shortcuts still work). Each button runs a named command from commands.js and
// lights up when the caret is in that formatting; pressing a lit button turns it off.

import { Plugin } from '@milkdown/kit/prose/state';
import { undoDepth, redoDepth } from '@milkdown/kit/prose/history';
import { CALLOUTS, formatState, linkAt } from './commands.js';

const svg = (body) =>
  `<svg viewBox="0 0 24 24" width="16" height="16" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round">${body}</svg>`;

const ICONS = {
  undo: svg('<path d="M9 14 4 9l5-5"/><path d="M4 9h10.5a5.5 5.5 0 0 1 0 11H11"/>'),
  redo: svg('<path d="m15 14 5-5-5-5"/><path d="M20 9H9.5a5.5 5.5 0 0 0 0 11H13"/>'),
  bullets: svg('<path d="M9 6h11M9 12h11M9 18h11"/><circle cx="4.5" cy="6" r=".6"/><circle cx="4.5" cy="12" r=".6"/><circle cx="4.5" cy="18" r=".6"/>'),
  numbers: svg('<path d="M10 6h10M10 12h10M10 18h10"/><path d="M4 4h1.5v4.5"/><path d="M4 14.5a1.5 1.5 0 0 1 3 .3c-.3 1.2-3 2-3 3.7h3"/>'),
  tasks: svg('<rect x="3" y="4" width="6" height="6" rx="1"/><path d="m4.6 7 1 1 1.9-2"/><rect x="3" y="14" width="6" height="6" rx="1"/><path d="M13 7h8M13 17h8"/>'),
  quote: svg('<path d="M4 6v12"/><path d="M9 8h11M9 12h11M9 16h7"/>'),
  callout: svg('<rect x="3" y="4" width="18" height="16" rx="2.5"/><path d="M12 8v5M12 16.5v.01"/>'),
  codeblock: svg('<rect x="3" y="4" width="18" height="16" rx="2.5"/><path d="m10 9.5-2.5 2.5 2.5 2.5M14 9.5l2.5 2.5-2.5 2.5"/>'),
  link: svg('<path d="M10 14a4 4 0 0 0 5.7 0l3-3a4 4 0 0 0-5.7-5.7l-1 1"/><path d="M14 10a4 4 0 0 0-5.7 0l-3 3a4 4 0 0 0 5.7 5.7l1-1"/>'),
  image: svg('<rect x="3" y="4" width="18" height="16" rx="2.5"/><circle cx="9" cy="10" r="1.6"/><path d="m21 16-5-5-9 9"/>'),
  table: svg('<rect x="3" y="4" width="18" height="16" rx="2.5"/><path d="M3 10h18M3 15h18M9.5 10v10M15 10v10"/>'),
  rule: svg('<path d="M3 12h18"/><path d="M7 6.5h10M7 17.5h10" opacity=".35"/>'),
  find: svg('<circle cx="11" cy="11" r="6.5"/><path d="m20 20-4.2-4.2"/>'),
  chevron: '<svg viewBox="0 0 24 24" width="10" height="10" fill="none" stroke="currentColor" stroke-width="3" stroke-linecap="round"><path d="m6 9 6 6 6-6"/></svg>',
};

const cap = (s) => s[0].toUpperCase() + s.slice(1);

// id: what the button does (see press()); title: tooltip, with the shortcut so it can be learned.
const GROUPS = [
  [
    { id: 'undo', html: ICONS.undo, title: 'Undo (Ctrl+Z)' },
    { id: 'redo', html: ICONS.redo, title: 'Redo (Ctrl+Y)' },
  ],
  [
    { id: 'text', html: 'Text', title: 'Normal text (Ctrl+0)', cls: 'wide' },
    { id: 'h1', html: '<b>H1</b>', title: 'Big heading (Ctrl+1)' },
    { id: 'h2', html: '<b>H2</b>', title: 'Medium heading (Ctrl+2)' },
    { id: 'h3', html: '<b>H3</b>', title: 'Small heading (Ctrl+3)' },
  ],
  [
    { id: 'bold', html: '<b>B</b>', title: 'Bold (Ctrl+B)', mark: 'strong' },
    { id: 'italic', html: '<i>I</i>', title: 'Italic (Ctrl+I)', mark: 'emphasis' },
    { id: 'strike', html: '<s>S</s>', title: 'Strikethrough (Ctrl+Shift+X)', mark: 'strike_through' },
    { id: 'code', html: '<code>&lt;/&gt;</code>', title: 'Inline code (Ctrl+`)', mark: 'inlineCode' },
  ],
  [
    { id: 'bullets', html: ICONS.bullets, title: 'Bullet list' },
    { id: 'numbers', html: ICONS.numbers, title: 'Numbered list' },
    { id: 'tasks', html: ICONS.tasks, title: 'Checklist' },
  ],
  [
    { id: 'quote', html: ICONS.quote, title: 'Quote' },
    { id: 'callout', html: ICONS.callout + ICONS.chevron, title: 'Callout box (tip, warning…)', menu: true },
    { id: 'codeblock', html: ICONS.codeblock, title: 'Code block' },
  ],
  [
    { id: 'link', html: ICONS.link, title: 'Web link (Ctrl+K)' },
    { id: 'wikilink', html: '<span class="bv-tb-wiki">[[ ]]</span>', title: 'Link to another note' },
    { id: 'image', html: ICONS.image, title: 'Insert image…' },
    { id: 'table', html: ICONS.table, title: 'Insert table' },
    { id: 'rule', html: ICONS.rule, title: 'Divider line' },
  ],
  [
    { id: 'find', html: ICONS.find, title: 'Find and replace (Ctrl+F)' },
  ],
];

// Inside a table the list and block groups (which can't go in a cell) make room for the
// table's own buttons, so nothing has to float over the text.
const NOT_IN_TABLE = new Set([3, 4]);
const TABLE_GROUPS = [
  [
    { id: 'rowAbove', html: '↥ Row', title: 'Insert row above', cls: 'wide' },
    { id: 'rowBelow', html: '↧ Row', title: 'Insert row below', cls: 'wide' },
    { id: 'colLeft', html: '↤ Col', title: 'Insert column left', cls: 'wide' },
    { id: 'colRight', html: '↦ Col', title: 'Insert column right', cls: 'wide' },
  ],
  [
    { id: 'deleteRow', html: '✕ Row', title: 'Delete row', cls: 'wide danger' },
    { id: 'deleteCol', html: '✕ Col', title: 'Delete column', cls: 'wide danger' },
    { id: 'deleteTable', html: '✕ Table', title: 'Delete table', cls: 'wide danger' },
  ],
];
// Buttons that do nothing useful in a table cell.
const OFF_IN_TABLE = ['h1', 'h2', 'h3', 'table', 'rule'];

/**
 * opts.run(name, arg): run a named command. opts.onImage(): ask the host for a picture.
 * opts.onFind(): open the find bar.
 * Returns { plugin, openLink() }. The bar shows while <body> has the bv-has-toolbar class.
 */
export function createTopBar({ run, onImage, onFind }) {
  const bar = document.createElement('div');
  bar.id = 'toolbar';
  bar.className = 'bv-toolbar';
  bar.setAttribute('role', 'toolbar');
  const row = document.createElement('div');
  row.className = 'bv-toolbar-row';
  bar.appendChild(row);

  const buttons = new Map();
  const groups = []; // { el, kind: 'always' | 'notInTable' | 'table' }
  const layout = [
    ...GROUPS.slice(0, 5).map((items, i) => ({ items, kind: NOT_IN_TABLE.has(i) ? 'notInTable' : 'always' })),
    ...TABLE_GROUPS.map((items) => ({ items, kind: 'table' })),
    ...GROUPS.slice(5).map((items) => ({ items, kind: 'always' })),
  ];
  layout.forEach(({ items, kind }, i) => {
    const groupEl = document.createElement('span');
    groupEl.className = 'bv-tb-group';
    groupEl.dataset.kind = kind;
    if (i) groupEl.appendChild(Object.assign(document.createElement('span'), { className: 'bv-bar-sep' }));
    row.appendChild(groupEl);
    groups.push({ el: groupEl, kind });
    for (const item of items) {
      const b = document.createElement('button');
      b.type = 'button';
      b.className = 'bv-bar-btn bv-tb-btn' + (item.cls ? ' ' + item.cls : '');
      b.innerHTML = item.html;
      b.title = item.title;
      b.setAttribute('aria-label', item.title);
      b.dataset.cmd = item.id;
      // mousedown + preventDefault: the editor keeps its selection and focus.
      b.addEventListener('mousedown', (e) => { e.preventDefault(); if (e.button === 0) press(item.id, b); });
      groupEl.appendChild(b);
      buttons.set(item.id, { el: b, item });
    }
  });

  // One small dropdown at a time (callout types, link editor).
  const drop = document.createElement('div');
  drop.className = 'bv-popup bv-tb-drop';
  drop.hidden = true;
  bar.appendChild(drop);

  let view = null;

  function closeDrop(refocus = true) {
    if (drop.hidden) return;
    drop.hidden = true;
    drop.innerHTML = '';
    buttons.forEach(({ el }) => el.classList.remove('open'));
    if (refocus) view?.focus();
  }

  function openDrop(anchor) {
    drop.hidden = false;
    anchor.classList.add('open');
    const a = anchor.getBoundingClientRect(), r = bar.getBoundingClientRect();
    const left = Math.min(a.left - r.left, Math.max(0, r.width - drop.offsetWidth - 8));
    drop.style.left = Math.max(4, left) + 'px';
    drop.style.top = a.bottom - r.top + 4 + 'px';
  }

  function calloutMenu(anchor) {
    drop.innerHTML = '';
    drop.className = 'bv-popup bv-tb-drop bv-tb-menu';
    for (const type of CALLOUTS) {
      const rowEl = document.createElement('div');
      rowEl.className = 'bv-popup-row';
      rowEl.innerHTML = `<span class="bv-callout-dot bv-callout-${type}"></span><span class="bv-popup-label">${cap(type)}</span>`;
      rowEl.addEventListener('mousedown', (e) => { e.preventDefault(); closeDrop(); run('callout', type); view?.focus(); });
      drop.appendChild(rowEl);
    }
    openDrop(anchor);
  }

  /** The link editor: URL (and the text to show, when nothing is selected). */
  function linkBox(anchor) {
    if (!view) return;
    const st = formatState(view.state);
    const { empty } = view.state.selection;
    drop.innerHTML = '';
    drop.className = 'bv-popup bv-tb-drop bv-tb-link';
    const field = (label, value, placeholder) => {
      const wrap = document.createElement('label');
      wrap.className = 'bv-tb-field';
      wrap.innerHTML = `<span>${label}</span>`;
      const input = document.createElement('input');
      input.className = 'bv-bar-input';
      input.value = value;
      input.placeholder = placeholder;
      input.spellcheck = false;
      wrap.appendChild(input);
      drop.appendChild(wrap);
      return input;
    };
    let text = null;
    if (empty) {
      const current = st.href ? currentLinkText(view.state) : '';
      text = field('Text', current, 'What the link says');
    }
    const url = field('Link', st.href ?? '', 'https://… or a file');
    const actions = document.createElement('div');
    actions.className = 'bv-tb-actions';
    const apply = Object.assign(document.createElement('button'), { type: 'button', className: 'bv-tb-ok', textContent: st.href ? 'Update' : 'Add link' });
    actions.appendChild(apply);
    if (st.href) {
      const remove = Object.assign(document.createElement('button'), { type: 'button', className: 'bv-tb-remove', textContent: 'Remove link' });
      remove.addEventListener('click', () => { closeDrop(); run('removeLink'); });
      actions.appendChild(remove);
    }
    drop.appendChild(actions);

    const commit = () => {
      const href = normaliseHref(url.value.trim());
      if (!href) { url.focus(); return; }
      const label = text?.value.trim() || undefined;
      closeDrop();
      run('setLink', { href, text: label });
    };
    apply.addEventListener('click', commit);
    drop.addEventListener('keydown', (e) => {
      if (e.key === 'Enter') { e.preventDefault(); commit(); }
      if (e.key === 'Escape') { e.preventDefault(); closeDrop(); }
    });
    openDrop(anchor);
    (text && !text.value ? text : url).focus();
  }

  function press(id, el) {
    if (!view) return;
    const st = formatState(view.state);
    if (!drop.hidden && el.classList.contains('open')) { closeDrop(); return; }
    closeDrop(false);
    switch (id) {
      case 'text': run('paragraph'); break;
      case 'h1': case 'h2': case 'h3': run('toggleHeading', Number(id[1])); break;
      case 'bullets': case 'numbers': case 'tasks': run('list', id); break;
      case 'quote': run('toggleQuote'); break;
      case 'codeblock': run('toggleCodeblock'); break;
      case 'callout':
        if (st.callout) { run('toggleQuote'); break; }
        calloutMenu(el); return;
      case 'link': linkBox(el); return;
      case 'image': onImage?.(); return;
      case 'find': onFind?.(); return;
      default: run(id);
    }
    view.focus();
  }

  function refresh(state) {
    const st = formatState(state);
    const on = {
      text: st.block === 'paragraph' && !st.list && !st.quote && !st.callout && !st.table,
      h1: st.block === 'h1', h2: st.block === 'h2', h3: st.block === 'h3',
      bullets: st.list === 'bullets', numbers: st.list === 'numbers', tasks: st.list === 'tasks',
      quote: st.quote, callout: st.callout, codeblock: st.block === 'codeblock',
      link: st.marks.link,
    };
    for (const [id, { el, item }] of buttons) {
      el.classList.toggle('on', item.mark ? st.marks[item.mark] : !!on[id]);
    }
    buttons.get('undo').el.disabled = undoDepth(state) === 0;
    buttons.get('redo').el.disabled = redoDepth(state) === 0;
    // Inside a code block only plain text makes sense.
    const inCode = st.block === 'codeblock';
    for (const id of ['bold', 'italic', 'strike', 'code', 'link', 'wikilink', 'image', 'table'])
      buttons.get(id).el.disabled = inCode;
    // In a table: show the table's buttons in place of lists and blocks.
    for (const g of groups) g.el.hidden = g.kind === 'table' ? !st.table : g.kind === 'notInTable' && st.table;
    if (st.table) for (const id of OFF_IN_TABLE) buttons.get(id).el.disabled = true;
  }

  // Clicking anywhere else closes a dropdown.
  document.addEventListener('mousedown', (e) => { if (!drop.hidden && !bar.contains(e.target)) closeDrop(false); }, true);

  // The page's top padding follows the bar's height (it wraps in narrow windows).
  if (typeof ResizeObserver !== 'undefined')
    new ResizeObserver(() => document.documentElement.style.setProperty('--toolbar-h', bar.offsetHeight + 'px')).observe(bar);

  document.body.prepend(bar);

  const plugin = new Plugin({
    view(v) {
      view = v;
      // Reloading the note (bv.load -> replaceAll) destroys and rebuilds plugin views; destroy()
      // takes the bar off the page, so put it back.
      if (!bar.isConnected) document.body.prepend(bar);
      refresh(v.state);
      return { update(v2) { view = v2; refresh(v2.state); }, destroy() { bar.remove(); } };
    },
  });

  return {
    plugin,
    element: bar,
    /** Ctrl+K with nothing selected: open the link editor from the toolbar. */
    openLink() {
      if (!document.body.classList.contains('bv-has-toolbar')) return false;
      closeDrop(false);
      linkBox(buttons.get('link').el);
      return true;
    },
  };
}

function currentLinkText(state) {
  const r = linkAt(state);
  return r ? state.doc.textBetween(r.from, r.to) : '';
}

/** "example.com" -> "https://example.com"; leaves schemes, anchors and relative paths alone. */
export function normaliseHref(href) {
  if (!href) return '';
  if (/^[a-z][\w+.-]*:/i.test(href) || /^[#/.]/.test(href)) return href;
  return /^[^\s/]+\.[a-z]{2,}(\/|$)/i.test(href) ? 'https://' + href : href;
}
