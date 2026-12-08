// The small floating bars: the selection bubble (format what you selected) and
// the table bar (rows/columns, shown while the caret is in a table).

import { Plugin, NodeSelection } from '@milkdown/kit/prose/state';
import { CellSelection } from '@milkdown/kit/prose/tables';
import { inTable, markActive } from './commands.js';

function button(bar, { id, arg, label, title, cls }, run) {
  const b = document.createElement('button');
  b.type = 'button';
  b.className = 'bv-bar-btn' + (cls ? ' ' + cls : '');
  b.innerHTML = label;
  b.title = title;
  b.dataset.cmd = id;
  b.addEventListener('mousedown', (e) => { e.preventDefault(); run(id, arg); });
  bar.appendChild(b);
  return b;
}

const sep = (bar) => bar.appendChild(Object.assign(document.createElement('span'), { className: 'bv-bar-sep' }));

const BUBBLE = [
  { id: 'bold', label: '<b>B</b>', title: 'Bold (Ctrl+B)', mark: 'strong' },
  { id: 'italic', label: '<i>I</i>', title: 'Italic (Ctrl+I)', mark: 'emphasis' },
  { id: 'strike', label: '<s>S</s>', title: 'Strikethrough (Ctrl+Shift+X)', mark: 'strike_through' },
  { id: 'code', label: '<code>&lt;/&gt;</code>', title: 'Inline code (Ctrl+`)', mark: 'inlineCode' },
  null,
  { id: 'link', label: '🔗', title: 'Link (Ctrl+K)', mark: 'link' },
  { id: 'wikilink', label: '[[ ]]', title: 'Make it a note link' },
  null,
  { id: 'h1', label: 'H1', title: 'Heading 1 (Ctrl+1)' },
  { id: 'h2', label: 'H2', title: 'Heading 2 (Ctrl+2)' },
  { id: 'quote', label: '❝', title: 'Quote' },
];

/** The selection bubble. runCommand(name, arg). */
export function bubblePlugin(runCommand) {
  return new Plugin({
    view(view) {
      const bar = document.createElement('div');
      bar.className = 'bv-popup bv-bar bv-bubble';
      bar.hidden = true;
      const buttons = [];
      const linkBox = document.createElement('input');
      linkBox.className = 'bv-bar-input';
      linkBox.placeholder = 'Paste or type a link, Enter';
      linkBox.hidden = true;

      const run = (id, arg) => {
        if (id === 'link') {
          if (markActive(view.state, 'link')) { runCommand('unlink'); return; }
          linkBox.hidden = false; linkBox.value = '';
          buttons.forEach((b) => (b.hidden = true));
          bar.querySelectorAll('.bv-bar-sep').forEach((s) => (s.hidden = true));
          setTimeout(() => linkBox.focus());
          return;
        }
        runCommand(id, arg);
      };
      for (const item of BUBBLE) {
        if (!item) { sep(bar); continue; }
        const b = button(bar, item, run);
        b.dataset.mark = item.mark ?? '';
        buttons.push(b);
      }
      bar.appendChild(linkBox);
      const endLink = (apply) => {
        const href = linkBox.value.trim();
        linkBox.hidden = true;
        buttons.forEach((b) => (b.hidden = false));
        bar.querySelectorAll('.bv-bar-sep').forEach((s) => (s.hidden = false));
        view.focus();
        if (apply && href) runCommand('link', /^[a-z][\w+.-]*:|^[#/.]/i.test(href) || !/\./.test(href) ? href : 'https://' + href);
      };
      linkBox.addEventListener('keydown', (e) => {
        if (e.key === 'Enter') { e.preventDefault(); endLink(true); }
        if (e.key === 'Escape') { e.preventDefault(); endLink(false); }
      });
      linkBox.addEventListener('blur', () => { if (!linkBox.hidden) endLink(false); });
      document.body.appendChild(bar);

      let mouseDown = false;
      const down = () => { mouseDown = true; };
      const up = () => { mouseDown = false; setTimeout(() => update(view), 0); };
      // Focus moving elsewhere (Properties box, host app) isn't a state change,
      // so ProseMirror won't call update(): check again once focus has settled.
      const blur = () => setTimeout(() => update(view), 0);
      view.dom.addEventListener('mousedown', down);
      view.dom.addEventListener('focusout', blur);
      document.addEventListener('mouseup', up);

      function update(view) {
        const { state } = view;
        const sel = state.selection;
        const show = !sel.empty && !mouseDown && !(sel instanceof CellSelection) && !(sel instanceof NodeSelection)
          && sel.$from.parent.type.name !== 'code_block' && view.hasFocus();
        if (!show) { if (linkBox.hidden) bar.hidden = true; return; }
        for (const b of buttons) b.classList.toggle('on', !!b.dataset.mark && markActive(state, b.dataset.mark));
        bar.hidden = false;
        try {
          const a = view.coordsAtPos(sel.from), z = view.coordsAtPos(sel.to);
          const mid = (Math.min(a.left, z.left) + Math.max(a.right, z.right)) / 2;
          bar.style.left = Math.max(8, Math.min(mid - bar.offsetWidth / 2, innerWidth - bar.offsetWidth - 8)) + scrollX + 'px';
          const top = a.top - bar.offsetHeight - 8;
          bar.style.top = (top > 4 ? top : z.bottom + 8) + scrollY + 'px';
        } catch { /* no layout (tests) */ }
      }
      return {
        update,
        destroy() {
          bar.remove();
          view.dom.removeEventListener('mousedown', down);
          view.dom.removeEventListener('focusout', blur);
          document.removeEventListener('mouseup', up);
        },
      };
    },
  });
}

const TABLE = [
  { id: 'rowAbove', label: '↥ Row', title: 'Insert row above' },
  { id: 'rowBelow', label: '↧ Row', title: 'Insert row below' },
  { id: 'colLeft', label: '↤ Col', title: 'Insert column left' },
  { id: 'colRight', label: '↦ Col', title: 'Insert column right' },
  null,
  { id: 'deleteRow', label: '✕ Row', title: 'Delete row', cls: 'danger' },
  { id: 'deleteCol', label: '✕ Col', title: 'Delete column', cls: 'danger' },
  { id: 'deleteTable', label: '✕ Table', title: 'Delete table', cls: 'danger' },
];

/** Row/column buttons above the table the caret is in. */
export function tableBarPlugin(runCommand) {
  return new Plugin({
    view(view) {
      const bar = document.createElement('div');
      bar.className = 'bv-popup bv-bar bv-tablebar';
      bar.hidden = true;
      for (const item of TABLE) item ? button(bar, item, (id) => { runCommand(id); view.focus(); }) : sep(bar);
      document.body.appendChild(bar);
      function update(view) {
        const { state } = view;
        // With the fixed toolbar on, the table buttons live there (topbar.js); this floating
        // bar is only for people who turned the toolbar off.
        const toolbarOn = document.body.classList.contains('bv-has-toolbar') && !document.body.classList.contains('bv-focus');
        if (toolbarOn || !view.hasFocus() || !inTable(state)) { bar.hidden = true; return; }
        const $from = state.selection.$from;
        let depth = $from.depth;
        while (depth > 0 && $from.node(depth).type.name !== 'table') depth--;
        const dom = depth > 0 ? view.nodeDOM($from.before(depth)) : null;
        bar.hidden = false;
        if (dom instanceof HTMLElement) {
          const r = dom.getBoundingClientRect();
          bar.style.left = Math.max(8, r.left) + scrollX + 'px';
          bar.style.top = Math.max(4, r.top - bar.offsetHeight - 6) + scrollY + 'px';
        }
      }
      // See the bubble: leaving the editor doesn't call update() by itself.
      const blur = () => setTimeout(() => update(view), 0);
      view.dom.addEventListener('focusout', blur);
      return {
        update,
        destroy() { bar.remove(); view.dom.removeEventListener('focusout', blur); },
      };
    },
  });
}
