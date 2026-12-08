// Focus mode inside Write (Ctrl+Shift+F11): the same promises as in the source editor:
// a centred column, bigger text, everything but the paragraph you're in dimmed, and
// typewriter scrolling (the line you're typing on stays in the middle of the screen).
// BadVault switches it on with bv.setFocus({ on, dim, typewriter, columnChars }).

import { Plugin, PluginKey } from '@milkdown/kit/prose/state';
import { Decoration, DecorationSet } from '@milkdown/kit/prose/view';

export const focusKey = new PluginKey('bv-focus');

const isList = (node) => node.type.name === 'bullet_list' || node.type.name === 'ordered_list';

/**
 * Node decorations that dim everything except the block(s) the selection is in.
 * In a list only the caret's own item stays bright, so a long list still focuses.
 */
export function dimDecorations(state) {
  const { $from, $to } = state.selection;
  const first = $from.index(0), last = $to.index(0);
  const decos = [];
  state.doc.forEach((node, offset, i) => {
    if (i < first || i > last) { decos.push(Decoration.node(offset, offset + node.nodeSize, { class: 'bv-dim' })); return; }
    if (!isList(node) || first !== last || $from.depth < 2 || $to.depth < 2 || $from.index(1) !== $to.index(1)) return;
    const item = $from.index(1);
    node.forEach((child, childOffset, j) => {
      const at = offset + 1 + childOffset;
      if (j !== item) decos.push(Decoration.node(at, at + child.nodeSize, { class: 'bv-dim' }));
    });
  });
  return decos;
}

/** Returns { plugin, set(options), get() }. */
export function createFocus() {
  let opts = { on: false, dim: true, typewriter: true, columnChars: 72 };
  let view = null;

  /** Typewriter scrolling: put the caret's line in the middle of the window. */
  function centre(v) {
    if (!opts.on || !opts.typewriter || !v) return;
    let c;
    try { c = v.coordsAtPos(v.state.selection.head); } catch { return; }
    const delta = (c.top + c.bottom) / 2 - window.innerHeight / 2;
    if (Math.abs(delta) > 2) window.scrollBy({ top: delta, behavior: 'instant' });
  }

  const plugin = new Plugin({
    key: focusKey,
    props: {
      decorations(state) {
        return opts.on && opts.dim ? DecorationSet.create(state.doc, dimDecorations(state)) : null;
      },
    },
    view(v) {
      view = v;
      return {
        update(v2, prev) {
          view = v2;
          const moved = v2.state.selection !== prev.selection || v2.state.doc !== prev.doc;
          // After ProseMirror's own scrolling, so ours wins.
          if (moved && v2.hasFocus()) requestAnimationFrame(() => centre(v2));
        },
        destroy() { if (view === v) view = null; },
      };
    },
  });

  return {
    plugin,
    get: () => ({ ...opts }),
    set(next) {
      opts = { ...opts, ...next };
      const body = document.body;
      body.classList.toggle('bv-focus', !!opts.on);
      body.classList.toggle('bv-typewriter', !!(opts.on && opts.typewriter));
      document.documentElement.style.setProperty('--focus-col', String(Math.min(160, Math.max(40, opts.columnChars || 72))));
      if (view) view.dispatch(view.state.tr.setMeta(focusKey, true)); // redraw the dimming
      if (opts.on) requestAnimationFrame(() => centre(view));
    },
  };
}
