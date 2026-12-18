// One popup, three triggers:
//   /        the block menu (headings, lists, callouts, table...)
//   [[       note names, for wiki links
//   #tag     existing tags
// Matching and choosing are plain functions (tested in jsdom); the popup is a
// small absolutely-positioned list drawn by the plugin view.

import { Plugin, PluginKey } from '@milkdown/kit/prose/state';
import { CALLOUTS } from './commands.js';
import * as icons from './icons.js';
import { svg } from './topbar.js';

export const suggestKey = new PluginKey('bv-suggest');

const cap = (s) => s[0].toUpperCase() + s.slice(1);

export const SLASH_ITEMS = [
  { id: 'paragraph', label: 'Text', hint: 'Plain paragraph', icon: '¶', keys: 'text paragraph plain' },
  { id: 'h1', label: 'Heading 1', hint: '#', icon: 'H1', keys: 'heading title h1' },
  { id: 'h2', label: 'Heading 2', hint: '##', icon: 'H2', keys: 'heading subtitle h2' },
  { id: 'h3', label: 'Heading 3', hint: '###', icon: 'H3', keys: 'heading h3' },
  { id: 'bullets', label: 'Bullet list', hint: '-', svg: icons.bulletListIcon, keys: 'bullet list unordered ul' },
  { id: 'numbers', label: 'Numbered list', hint: '1.', svg: icons.numberedListIcon, keys: 'numbered ordered list ol' },
  { id: 'tasks', label: 'Task list', hint: '- [ ]', svg: icons.checklistIcon, keys: 'task todo checkbox check list' },
  { id: 'quote', label: 'Quote', hint: '>', svg: icons.quoteIcon, keys: 'quote blockquote' },
  ...CALLOUTS.map((t) => ({ id: 'callout', arg: t, label: `Callout: ${cap(t)}`, hint: `> [!${t}]`, svg: icons.calloutIcon, keys: `callout admonition ${t}` })),
  { id: 'codeblock', label: 'Code block', hint: '```', svg: icons.codeBlockIcon, keys: 'code block fence snippet' },
  { id: 'table', label: 'Table', hint: '3 × 3', svg: icons.tableIcon, keys: 'table grid' },
  { id: 'rule', label: 'Divider', hint: '---', svg: icons.dividerIcon, keys: 'divider rule hr line separator' },
  { id: 'wikilink', label: 'Link to note', hint: '[[ ]]', svg: icons.wikiLinkIcon, keys: 'link note wiki' },
  { id: 'properties', label: 'Properties', hint: 'frontmatter', icon: '≡', keys: 'properties frontmatter yaml metadata' },
];

const SLASH = /(?:^|\s)\/([\p{L}\p{N} ]{0,24})$/u;
const WIKI = /\[\[([^\[\]\n|#]*)$/;
const TAG = /(?:^|[\s(])#([\p{L}\p{N}_\-/]+)$/u;

/** What the caret is in the middle of typing, if it's one of our triggers. */
export function findTrigger(state) {
  const sel = state.selection;
  if (!sel.empty) return null;
  const $pos = sel.$from;
  const block = $pos.parent;
  if (!block.isTextblock || block.type.name === 'code_block') return null;
  if ($pos.marks().some((m) => m.type.name === 'inlineCode')) return null;
  const before = block.textBetween(0, $pos.parentOffset, undefined, '￼');
  const at = $pos.pos;
  let m;
  if ((m = WIKI.exec(before))) return { kind: 'wiki', query: m[1], from: at - m[1].length, to: at };
  if ((m = SLASH.exec(before)) && !/ {2}|^ /.test(m[1])) return { kind: 'slash', query: m[1], from: at - m[1].length - 1, to: at };
  if ((m = TAG.exec(before)) && !/^\d+$/.test(m[1])) return { kind: 'tag', query: m[1], from: at - m[1].length, to: at };
  return null;
}

function rank(list, query, text, shortestFirst = true) {
  const q = query.trim().toLowerCase();
  if (!q) return list.slice();
  const scored = [];
  for (const item of list) {
    const t = text(item).toLowerCase();
    const i = t.indexOf(q);
    if (i < 0) {
      // all words present?
      if (q.split(/\s+/).every((w) => t.includes(w))) scored.push([item, 3]);
      continue;
    }
    scored.push([item, i === 0 ? 0 : /[\s/\-_]/.test(t[i - 1]) ? 1 : 2]);
  }
  return scored.sort((a, b) => a[1] - b[1] || (shortestFirst ? text(a[0]).length - text(b[0]).length : 0)).map((x) => x[0]);
}

/** The popup's rows for a trigger. vault = { notes: string[], tags: string[] } */
export function itemsFor(trigger, vault) {
  if (!trigger) return [];
  if (trigger.kind === 'slash')
    return rank(SLASH_ITEMS, trigger.query, (i) => `${i.label} ${i.keys}`, false).slice(0, 12);
  if (trigger.kind === 'wiki') {
    const notes = rank(vault.notes ?? [], trigger.query, (n) => n).slice(0, 8)
      .map((n) => ({ id: 'note', label: n, value: n, svg: icons.wikiLinkIcon }));
    const q = trigger.query.trim();
    if (q && !(vault.notes ?? []).some((n) => n.toLowerCase() === q.toLowerCase()))
      notes.push({ id: 'note', label: `New note “${q}”`, value: q, icon: '+', hint: 'create on Ctrl+click' });
    return notes;
  }
  if (trigger.kind === 'tag')
    return rank(vault.tags ?? [], trigger.query, (t) => t)
      .filter((t) => t.toLowerCase() !== trigger.query.toLowerCase()).slice(0, 8)
      .map((t) => ({ id: 'tag', label: '#' + t, value: t, icon: '#' }));
  return [];
}

/**
 * Apply a chosen row. runCommand(name, arg) runs an editor command; onSpecial
 * handles things outside the document (properties).
 */
export function choose(view, trigger, item, runCommand, onSpecial) {
  const { state } = view;
  if (trigger.kind === 'wiki') {
    const closed = state.doc.textBetween(trigger.to, Math.min(trigger.to + 2, state.selection.$from.end())) === ']]';
    const tr = state.tr.insertText(item.value + (closed ? '' : ']]'), trigger.from, trigger.to);
    view.dispatch(tr.scrollIntoView());
    return;
  }
  if (trigger.kind === 'tag') {
    // No trailing space (it ended up saved at line ends); "close" keeps the popup from
    // reopening while the caret still sits at the end of the tag.
    view.dispatch(state.tr.insertText(item.value, trigger.from, trigger.to).setMeta(suggestKey, { close: true }).scrollIntoView());
    return;
  }
  // slash: remove "/query", then run the block command on what's left.
  // Also eat the space before "/" so "Todo /task" leaves "Todo", not "Todo ".
  const from = trigger.from > state.selection.$from.start() && state.doc.textBetween(trigger.from - 1, trigger.from) === ' ' ? trigger.from - 1 : trigger.from;
  view.dispatch(state.tr.delete(from, trigger.to));
  if (item.id === 'properties') onSpecial?.('properties');
  else runCommand(item.id, item.arg);
}

/** The plugin: state = { trigger, items, index, closedAt } */
export function suggestPlugin({ getVault, runCommand, onSpecial }) {
  let popup = null;

  const close = (view) => view.dispatch(view.state.tr.setMeta(suggestKey, { close: true }));

  return new Plugin({
    key: suggestKey,
    state: {
      init: () => ({ trigger: null, items: [], index: 0, closedFrom: -1 }),
      apply(tr, prev, _old, state) {
        const meta = tr.getMeta(suggestKey);
        const trigger = findTrigger(state);
        let closedFrom = prev.closedFrom;
        if (meta?.close && prev.trigger) closedFrom = prev.trigger.from;   // Esc: stay closed for this trigger
        if (trigger?.from !== closedFrom) closedFrom = -1;                  // moved on: forget the dismissal
        if (!trigger || trigger.from === closedFrom) return { trigger: null, items: [], index: 0, closedFrom };
        const items = itemsFor(trigger, getVault());
        let index = meta?.index ?? (prev.trigger?.from === trigger.from && prev.trigger.kind === trigger.kind ? prev.index : 0);
        index = Math.max(0, Math.min(index, items.length - 1));
        return { trigger, items, index, closedFrom };
      },
    },
    props: {
      handleKeyDown(view, event) {
        const s = suggestKey.getState(view.state);
        if (!s.trigger || !s.items.length) return false;
        const move = (d) => view.dispatch(view.state.tr.setMeta(suggestKey, { index: (s.index + d + s.items.length) % s.items.length }));
        switch (event.key) {
          case 'ArrowDown': move(1); return true;
          case 'ArrowUp': move(-1); return true;
          case 'Enter':
          case 'Tab':
            choose(view, s.trigger, s.items[s.index], runCommand, onSpecial);
            return true;
          case 'Escape': close(view); return true;
          default: return false;
        }
      },
    },
    view(view) {
      popup = document.createElement('div');
      popup.className = 'bv-popup bv-suggest';
      popup.hidden = true;
      popup.addEventListener('mousedown', (e) => {
        e.preventDefault(); // keep the editor's selection
        const row = e.target instanceof Element ? e.target.closest('[data-index]') : null;
        const s = suggestKey.getState(view.state);
        if (row && s.trigger) choose(view, s.trigger, s.items[Number(row.dataset.index)], runCommand, onSpecial);
      });
      document.body.appendChild(popup);
      return {
        update(view) {
          const s = suggestKey.getState(view.state);
          if (!s.trigger || !s.items.length) { popup.hidden = true; return; }
          popup.innerHTML = '';
          if (s.trigger.kind === 'slash') {
            const head = document.createElement('div');
            head.className = 'bv-popup-head';
            head.textContent = s.trigger.query ? `Blocks matching “${s.trigger.query}”` : 'Turn into…';
            popup.appendChild(head);
          }
          s.items.forEach((item, i) => {
            const row = document.createElement('div');
            row.className = 'bv-popup-row' + (i === s.index ? ' active' : '');
            row.dataset.index = String(i);
            const icon = document.createElement('span'); icon.className = 'bv-popup-icon';
            if (item.svg) icon.innerHTML = svg(item.svg); else icon.textContent = item.icon ?? '';
            const label = document.createElement('span'); label.className = 'bv-popup-label'; label.textContent = item.label;
            row.append(icon, label);
            if (item.hint) { const h = document.createElement('span'); h.className = 'bv-popup-hint'; h.textContent = item.hint; row.append(h); }
            popup.appendChild(row);
          });
          popup.hidden = false;
          placeBelow(view, popup, s.trigger.from);
          popup.querySelector('.active')?.scrollIntoView?.({ block: 'nearest' });
        },
        destroy() { popup.remove(); },
      };
    },
  });
}

/** Put a popup just under position pos (flipping above when there's no room). */
export function placeBelow(view, el, pos) {
  let c;
  try { c = view.coordsAtPos(pos); } catch { return; } // jsdom has no layout
  const pad = 6;
  el.style.left = Math.max(8, Math.min(c.left + window.scrollX, window.scrollX + innerWidth - el.offsetWidth - 8)) + 'px';
  const below = c.bottom + pad, above = c.top - pad - el.offsetHeight;
  el.style.top = (below + el.offsetHeight > innerHeight && above > 0 ? above : below) + window.scrollY + 'px';
}
