// Wiki links, #tags and callout markers stay plain text in the document (so the
// Markdown round-trips untouched) and are just *drawn* as chips with
// ProseMirror decorations.

import { Plugin, PluginKey } from '@milkdown/kit/prose/state';
import { Decoration, DecorationSet } from '@milkdown/kit/prose/view';

const WIKI = /(!?)\[\[([^\[\]\n|#]*)(#[^\[\]\n|]*)?(?:\|([^\[\]\n]*))?\]\]/g;
const TAG = /(^|[\s(])#([\p{L}\p{N}_\-]+(?:\/[\p{L}\p{N}_\-]+)*)/gu;
const CALLOUT = /^\[!([A-Za-z-]+)\]([+-]?)/;

export const chipsKey = new PluginKey('bv-chips');

/** isMissing(target) says whether a [[link]] points at a note that doesn't exist (drawn dimmed). */
export function findChips(doc, isMissing = () => false) {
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
        const missing = !m[1] && isMissing(m[2].trim());
        decos.push(Decoration.inline(from, to, {
          class: (m[1] ? 'bv-chip bv-wiki bv-embed' : 'bv-chip bv-wiki') + (missing ? ' bv-missing' : ''),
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
      if (m) {
        const type = m[1].toLowerCase();
        decos.push(Decoration.inline(runs[0].from, runs[0].from + m[0].length, {
          class: `bv-callout-marker bv-callout-${type}`, 'data-callout': type,
        }));
        // The first line is the title: bold, and the soft break after it shows as a real line
        // break (Milkdown draws soft breaks as a space). Display only; the text is untouched.
        let breakAt = -1;
        node.forEach((child, childOffset) => {
          if (breakAt < 0 && child.type.name === 'hardbreak') breakAt = pos + 1 + childOffset;
        });
        const titleFrom = runs[0].from + m[0].length, titleTo = breakAt >= 0 ? breakAt : pos + node.nodeSize - 1;
        if (titleTo > titleFrom) decos.push(Decoration.inline(titleFrom, titleTo, { class: 'bv-callout-title' }));
        if (breakAt >= 0) decos.push(Decoration.inline(breakAt, breakAt + 1, { class: 'bv-callout-break' }));
        // The whole blockquote becomes a callout box.
        const $q = doc.resolve(pos);
        const qPos = $q.before($q.depth);
        decos.push(Decoration.node(qPos, qPos + parent.nodeSize, { class: `bv-callout bv-callout-${type}`, 'data-callout': type }));
      }
    }
    return false;
  });
  return decos;
}

/** Dispatch tr.setMeta(chipsKey, true) to redraw (e.g. the note list changed). */
export function chipsPlugin(onOpen, isMissing) {
  return new Plugin({
    key: chipsKey,
    state: {
      init: (_, state) => DecorationSet.create(state.doc, findChips(state.doc, isMissing)),
      apply: (tr, set) => (tr.docChanged || tr.getMeta(chipsKey) ? DecorationSet.create(tr.doc, findChips(tr.doc, isMissing)) : set),
    },
    props: {
      decorations(state) { return chipsKey.getState(state); },
      // Double-click on a ![[picture.png]] or a picture itself: BadVault's Sketchpad opens it.
      handleDoubleClick(view, pos, event) {
        const el = event.target instanceof Element ? event.target.closest('.bv-embed, img') : null;
        const targetOf = (x) => (x.tagName === 'IMG' ? x.getAttribute('src') : x.getAttribute('data-target').split('#')[0].trim()) ?? '';
        const target = el ? targetOf(el) : '';
        const wiki = el?.tagName !== 'IMG';
        if (!/\.(png|jpe?g|gif|webp|bmp)$/i.test(target) || /^(https?|data):/i.test(target)) return false;
        const same = [...view.dom.querySelectorAll(wiki ? '.bv-embed' : 'img')].filter((x) => targetOf(x) === target);
        onOpen('picture', { target, wiki, nth: same.indexOf(el) }, false);
        return true;
      },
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
