import { describe, it, expect, afterEach } from 'vitest';
import { readFileSync, readdirSync } from 'node:fs';
import { join, dirname } from 'node:path';
import { fileURLToPath } from 'node:url';
import { createEditor } from '../src/editor.js';

const dir = join(dirname(fileURLToPath(import.meta.url)), 'corpus');
const files = readdirSync(dir).filter((f) => f.endsWith('.md'));
const read = (f) => readFileSync(join(dir, f), 'utf8');

let live;
afterEach(async () => { await live?.destroy(); live = null; document.body.innerHTML = ''; });

async function open(markdown, onChange) {
  const root = document.createElement('div');
  document.body.appendChild(root);
  live = await createEditor(root, { markdown, onDirty: onChange });
  return live;
}

/** What changed, as [start, endInOld, endInNew]. */
function diffRange(a, b) {
  let s = 0;
  while (s < a.length && s < b.length && a[s] === b[s]) s++;
  let ea = a.length, eb = b.length;
  while (ea > s && eb > s && a[ea - 1] === b[eb - 1]) { ea--; eb--; }
  return [s, ea, eb];
}

/** Insert text at the end of the n-th textblock that isn't a code block. */
function typeInto(ed, n, text) {
  const view = ed.view();
  let i = 0, at = -1;
  view.state.doc.descendants((node, pos) => {
    if (at >= 0) return false;
    if (node.isTextblock && node.type.name !== 'code_block' && node.textContent.length) {
      if (i++ === n) { at = pos + node.nodeSize - 1; return false; }
    }
    return true;
  });
  if (at < 0) return false;
  view.dispatch(view.state.tr.insertText(text, at));
  return true;
}

describe.each(files)('%s', (file) => {
  const original = read(file);

  it('round-trips untouched', async () => {
    const ed = await open(original);
    expect(ed.getMarkdown()).toBe(original);
  });

  // Editing a paragraph that uses [ref][r1] inlines the link (tested below).
  it.skipIf(file === 'edge-references.md')('a one-block edit changes only that block', async () => {
    const ed = await open(original);
    let blocks = 0;
    ed.view().state.doc.descendants((n) => { if (n.isTextblock && n.type.name !== 'code_block' && n.textContent.length) blocks++; return true; });
    for (const n of [0, Math.floor(blocks / 2), blocks - 1]) {
      ed.setMarkdown(original);
      await ed.destroy();
      const ed2 = await open(original);
      if (!typeInto(ed2, n, ' EDIT')) continue;
      const out = ed2.getMarkdown();
      expect(out).toContain(' EDIT');
      const [s, ea, eb] = diffRange(original, out);
      const removed = original.slice(s, ea);
      const added = out.slice(s, eb);
      // The change is just our typing (perhaps plus re-escaping inside the same line).
      expect(removed.replace(/\r/g, '')).not.toMatch(/\n\s*\n/);
      expect(added.replace(' EDIT', '').length).toBeLessThanOrEqual(removed.length + 2);
    }
  });
});

describe('vault syntax survives edits', () => {
  it('keeps wiki links, callouts and tags unescaped in edited blocks', async () => {
    const md = '> [!tip] Title\n> See [[Some Note|alias]] and #tag/sub, snake_case ok.\n\nOther block.\n';
    const ed = await open(md);
    typeInto(ed, 0, '!');
    expect(ed.getMarkdown()).toBe('> [!tip] Title\n> See [[Some Note|alias]] and #tag/sub, snake_case ok.!\n\nOther block.\n');
  });

  it('frontmatter is preserved and editing the body keeps it', async () => {
    const md = '---\na: 1\n---\n# Head\n\ntext\n';
    const ed = await open(md);
    expect(ed.frontmatter).toBe('---\na: 1\n---\n');
    typeInto(ed, 1, '!');
    expect(ed.getMarkdown()).toBe('---\na: 1\n---\n# Head\n\ntext!\n');
  });

  it('reports changes and setMarkdown is silent', async () => {
    let dirty = 0;
    const ed = await open('hello\n', () => dirty++);
    ed.setMarkdown('bye\n');
    expect(dirty).toBe(0);
    expect(ed.getMarkdown()).toBe('bye\n');
    typeInto(ed, 0, '!');
    expect(dirty).toBe(1);
    expect(ed.getMarkdown()).toBe('bye!\n');
  });

  it('a reference link in an edited paragraph becomes inline, target kept', async () => {
    const md = 'See [ref][r1] here.\n\n[r1]: https://example.com/ref "T"\n\nOther [use][r1].\n';
    const ed = await open(md);
    typeInto(ed, 0, '!');
    const out = ed.getMarkdown();
    expect(out).toContain('[ref](https://example.com/ref "T")');
    // Still used by the untouched paragraph, so the definition stays.
    expect(out).toContain('[r1]: https://example.com/ref "T"');
    expect(out).toContain('Other [use][r1].');
  });

  it('crlf files stay crlf after an edit', async () => {
    const md = 'one\r\n\r\n- a\r\n- b\r\n';
    const ed = await open(md);
    typeInto(ed, 1, '!');
    expect(ed.getMarkdown()).toBe('one\r\n\r\n- a!\r\n- b\r\n');
  });
});

describe('tight seams', () => {
  it('ticking a task under a heading adds no blank line', async () => {
    const md = '## Tasks\n- [ ] one\n- [ ] two\n\nAfter.\n';
    const ed = await open(md);
    const view = ed.view();
    let at = -1;
    view.state.doc.descendants((n, pos) => { if (at < 0 && n.type.name === 'list_item') at = pos; return at < 0; });
    view.dispatch(view.state.tr.setNodeMarkup(at, undefined, { ...view.state.doc.nodeAt(at).attrs, checked: true }));
    expect(ed.getMarkdown()).toBe('## Tasks\n- [x] one\n- [ ] two\n\nAfter.\n');
  });
});

describe('several edits over time', () => {
  it('each burst is preserved against the latest text', async () => {
    const md = '## A\n- [ ] one\n\nMiddle *para*.\n\n## B\n- [ ] two\n';
    const ed = await open(md);
    const tick = (nth) => {
      const view = ed.view();
      let i = 0, at = -1;
      view.state.doc.descendants((n, pos) => { if (at < 0 && n.type.name === 'list_item' && i++ === nth) at = pos; return at < 0; });
      view.dispatch(view.state.tr.setNodeMarkup(at, undefined, { ...view.state.doc.nodeAt(at).attrs, checked: true }));
    };
    tick(0);
    expect(ed.getMarkdown()).toBe('## A\n- [x] one\n\nMiddle *para*.\n\n## B\n- [ ] two\n');
    tick(1);
    expect(ed.getMarkdown()).toBe('## A\n- [x] one\n\nMiddle *para*.\n\n## B\n- [x] two\n');
    // Undo still works across a rebase.
    ed.command('undo');
    expect(ed.getMarkdown()).toBe('## A\n- [x] one\n\nMiddle *para*.\n\n## B\n- [ ] two\n');
  });
});

describe('commands', () => {
  it('bold wraps the selected text and nothing else changes', async () => {
    const md = '# Title\n\nA vault is just a folder. More.\n\n- list\n';
    const ed = await open(md);
    expect(ed.select('A vault is just a folder.')).toBe(true);
    ed.command('bold');
    expect(ed.getMarkdown()).toBe('# Title\n\n**A vault is just a folder.** More.\n\n- list\n');
  });
});
