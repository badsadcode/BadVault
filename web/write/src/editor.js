// BadVault Write mode: a Milkdown editor that edits Markdown "in place".
//
// The golden rule: the .md file is the truth. Milkdown's preserve-source mode
// reuses the original text of every block the user didn't touch, so opening a
// note and closing it again changes nothing, and typing in one paragraph only
// rewrites that paragraph.

import {
  Editor, rootCtx, defaultValueCtx, editorViewCtx, preserveSourceCtx,
  remarkStringifyOptionsCtx, editorViewOptionsCtx, prosePluginsCtx,
} from '@milkdown/kit/core';
import { commonmark } from '@milkdown/kit/preset/commonmark';
import { gfm } from '@milkdown/kit/preset/gfm';
import { history } from '@milkdown/kit/plugin/history';
import { clipboard } from '@milkdown/kit/plugin/clipboard';
import { getMarkdown, replaceAll, setMarkdownSource } from '@milkdown/kit/utils';
import { Plugin, TextSelection } from '@milkdown/kit/prose/state';
import { splitFrontmatter, joinFrontmatter } from './frontmatter.js';
import { chipsPlugin, chipsKey } from './chips.js';
import { runCommand } from './commands.js';
import { suggestPlugin } from './suggest.js';
import { bubblePlugin, tableBarPlugin } from './toolbars.js';
import { minimalText } from './escaping.js';
import { keepTightSeams } from './separators.js';

/**
 * @param {HTMLElement} root
 * onDirty fires synchronously after every user change; call getMarkdown() (it
 * serialises, so debounce it) to get the new text.
 * onSpecial(name) handles / menu items that live outside the document ("properties").
 * @param {{ markdown: string, onDirty?: () => void, onLink?: (kind: string, target: string, ctrl: boolean) => void,
 *           onSpecial?: (name: string) => void }} opts
 */
export async function createEditor(root, opts) {
  let { frontmatter, body } = splitFrontmatter(opts.markdown ?? '');
  let lastMarkdown = opts.markdown ?? '';
  let silent = 0;
  /** Note names and tags for autocomplete and missing-link dimming. */
  let vault = { notes: [], tags: [] };
  let known = new Set();
  const isMissing = (target) => known.size > 0 && !known.has(target.split('/').pop().replace(/\.md$/i, '').toLowerCase());
  const run = (name, arg) => runCommand(editor, name, arg);
  // Click a task's checkbox (drawn with ::before, left of the item) to tick it.
  const taskPlugin = new Plugin({
    props: {
      handleDOMEvents: {
        mousedown(view, event) {
          const li = event.target instanceof Element ? event.target.closest('li[data-item-type="task"]') : null;
          if (!li || event.clientX >= li.getBoundingClientRect().left) return false;
          const $pos = view.state.doc.resolve(view.posAtDOM(li, 0));
          for (let d = $pos.depth; d > 0; d--) {
            const node = $pos.node(d);
            if (node.type.name !== 'list_item') continue;
            view.dispatch(view.state.tr.setNodeMarkup($pos.before(d), undefined, { ...node.attrs, checked: !node.attrs.checked }));
            event.preventDefault();
            return true;
          }
          return false;
        },
      },
    },
  });
  const dirtyPlugin = new Plugin({
    view: () => ({
      update(view, prev) {
        if (!silent && view.state.doc !== prev.doc) opts.onDirty?.();
      },
    }),
  });

  const editor = await Editor.make()
    .config((ctx) => {
      ctx.set(rootCtx, root);
      ctx.set(defaultValueCtx, body);
      ctx.set(preserveSourceCtx, true);
      ctx.update(remarkStringifyOptionsCtx, (o) => ({
        ...o,
        bullet: '-',
        emphasis: '*',
        strong: '*',
        rule: '-',
        fence: '`',
        fences: true,
        listItemIndent: 'one',
        handlers: { ...o.handlers, text: minimalText(o.handlers?.text) },
      }));
      // scrollMargin: keep the caret clear of the fixed toolbar when scrolling to it.
      ctx.update(editorViewOptionsCtx, (o) => ({ ...o, attributes: { class: 'bv-write', spellcheck: 'true' }, scrollMargin: { top: 90, bottom: 40, left: 5, right: 5 } }));
    })
    .use(commonmark)
    .use(gfm)
    .use(history)
    .use(clipboard)
    .config((ctx) => {
      ctx.update(prosePluginsCtx, (ps) => [
        ...ps, dirtyPlugin, taskPlugin,
        suggestPlugin({ getVault: () => vault, runCommand: run, onSpecial: (n) => opts.onSpecial?.(n) }),
        bubblePlugin(run), tableBarPlugin(run),
        chipsPlugin((kind, target, ctrl) => opts.onLink?.(kind, target, ctrl), isMissing),
        ...(opts.plugins ?? []),
      ]);
    })
    .create();

  function current() {
    // Compare against the body as loaded: Milkdown's own source is that text too.
    const next = keepTightSeams(body, editor.action(getMarkdown()));
    if (next !== body) {
      // From now on this text is "the source": later edits are preserved against it.
      body = next;
      silent++;
      try { editor.action(setMarkdownSource(body)); } finally { silent--; }
    }
    const md = joinFrontmatter(frontmatter, body);
    lastMarkdown = md;
    return md;
  }

  return {
    editor,
    /** The whole note, frontmatter included. Untouched notes come back byte-identical. */
    getMarkdown: current,
    get frontmatter() { return frontmatter; },
    /** Load new text (e.g. the file changed in Edit mode). Resets Write mode's undo. */
    setMarkdown(markdown) {
      if (markdown === lastMarkdown) return;
      ({ frontmatter, body } = splitFrontmatter(markdown));
      lastMarkdown = markdown;
      silent++;
      try { editor.action(replaceAll(body, true)); } finally { silent--; }
    },
    command(name, arg) { return run(name, arg); },
    /** Note names and tags (from BadVault) for [[ and # completion. */
    setVault(v) {
      vault = { notes: v.notes ?? [], tags: v.tags ?? [] };
      known = new Set(vault.notes.map((n) => n.toLowerCase()));
      const view = this.view();
      view.dispatch(view.state.tr.setMeta(chipsKey, true));
    },
    /** Replace the frontmatter (Properties box). Counts as a change. */
    setFrontmatter(fm) {
      if (fm === frontmatter) return;
      frontmatter = fm;
      opts.onDirty?.();
    },
    /** Type text at the caret (replacing the selection), as if the user had. */
    insertText(text) {
      const view = this.view();
      view.dispatch(view.state.tr.insertText(text).scrollIntoView());
    },
    /** Select the first occurrence of text (within one block). Returns whether it was found. */
    select(text) {
      const view = this.view();
      let found = null;
      view.state.doc.descendants((node, pos) => {
        if (found) return false;
        if (!node.isTextblock) return true;
        // textContent positions map 1:1 onto positions for text-only blocks; walk children to be exact.
        node.forEach((child, childOffset) => {
          if (found || !child.isText) return;
          const i = child.text.indexOf(text);
          if (i >= 0) found = pos + 1 + childOffset + i;
        });
        return false;
      });
      if (found == null) return false;
      view.dispatch(view.state.tr.setSelection(TextSelection.create(view.state.doc, found, found + text.length)));
      return true;
    },
    view() { return editor.action((ctx) => ctx.get(editorViewCtx)); },
    focus() { this.view().focus(); },
    destroy() { return editor.destroy(); },
  };
}
