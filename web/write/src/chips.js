// Wiki links, #tags and callout markers stay plain text in the document (so the
// Markdown round-trips untouched) and are just *drawn* as chips with
// ProseMirror decorations.

import { Plugin, PluginKey } from '@milkdown/kit/prose/state';
import { Decoration, DecorationSet } from '@milkdown/kit/prose/view';

const WIKI = /(!?)\[\[([^\[\]\n|#]*)(#[^\[\]\n|]*)?(?:\|([^\[\]\n]*))?\]\]/g;
const TAG = /(^|[\s(])#([\p{L}\p{N}_\-]+(?:\/[\p{L}\p{N}_\-]+)*)/gu;
const CALLOUT = /^\[!([A-Za-z-]+)\]([+-]?)/;

export const chipsKey = new PluginKey('bv-chips');

export function findChips(doc) {
  const decos = [];
  doc.descendants((node, pos, parent) => {
    if (!node.isTextblock) return true;
    if (node.type.name === 'code_block') return false;
    // Text runs; skip inline code marks.
    let offset = pos + 1;
    let text = '';
    const runs = [];
    node.forEach((child, childOffset) => {
      if (child.isText && !child.marks.some((m) => m.type.name === 'inlineCode' || m.type.name === 'link'))
        runs.push({ from: offset + childOffset, text: child.text });
    });
    for (const run of runs) {
      text = run.text;
      for (const m of text.matchAll(WIKI)) {
        const from = run.from + m.index, to = from + m[0].length;
        const target = (m[2] + (m[3] ?? '')).trim();
        decos.push(Decoration.inline(from, to, {
          class: m[1] ? 'bv-chip bv-wiki bv-embed' : 'bv-chip bv-wiki',
          'data-kind': 'wiki', 'data-target': target,
          title: target,
        }));
      }
      for (const m of text.matchAll(TAG)) {
        if (/^\d+$/.test(m[2])) continue; // "#1" is an issue number, not a tag
        const from = run.from + m.index + m[1].length, to = from + 1 + m[2].length;
        decos.push(Decoration.inline(from, to, {
          class: 'bv-chip bv-tag', 'data-kind': 'tag', 'data-target': m[2],
        }));
      }
    }
    // Callout marker: first text of the first paragraph of a blockquote.
    if (parent?.type.name === 'blockquote' && parent.firstChild === node && runs[0] && runs[0].from === pos + 1) {
      const m = CALLOUT.exec(runs[0].text);
      if (m) decos.push(Decoration.inline(runs[0].from, runs[0].from + m[0].length, {
        class: `bv-callout-marker bv-callout-${m[1].toLowerCase()}`, 'data-callout': m[1].toLowerCase(),
      }));
    }
    return false;
  });
  return decos;
}

export function chipsPlugin(onOpen) {
  return new Plugin({
    key: chipsKey,
    state: {
      init: (_, state) => DecorationSet.create(state.doc, findChips(state.doc)),
      apply: (tr, set) => (tr.docChanged ? DecorationSet.create(tr.doc, findChips(tr.doc)) : set),
    },
    props: {
      decorations(state) { return chipsKey.getState(state); },
      handleClick(view, pos, event) {
        const el = event.target instanceof Element ? event.target.closest('[data-kind]') : null;
        if (!el) return false;
        // Plain click puts the caret in to edit; Ctrl+click follows (like Edit mode).
        if (!(event.ctrlKey || event.metaKey)) return false;
        onOpen(el.getAttribute('data-kind'), el.getAttribute('data-target'), true);
        return true;
      },
    },
  });
}
