import { describe, it, expect, afterEach } from 'vitest';
import { TextSelection } from '@milkdown/kit/prose/state';
import { createEditor } from '../src/editor.js';
import { suggestKey, findTrigger, itemsFor, choose } from '../src/suggest.js';
import { chipsKey } from '../src/chips.js';

let live;
afterEach(async () => { await live?.destroy(); live = null; document.body.innerHTML = ''; });

async function open(markdown, extra = {}) {
  const root = document.createElement('div');
  document.body.appendChild(root);
  live = await createEditor(root, { markdown, ...extra });
  return live;
}

/** Put the caret at the end of the textblock containing `text`. */
function caretAfter(ed, text) {
  const view = ed.view();
  let at = -1;
  view.state.doc.descendants((n, pos) => {
    if (at >= 0) return false;
    if (n.isTextblock && n.textContent.includes(text)) { at = pos + 1 + n.textContent.indexOf(text) + text.length; return false; }
    return true;
  });
  view.dispatch(view.state.tr.setSelection(TextSelection.create(view.state.doc, at)));
}

function type(ed, text) {
  const view = ed.view();
  view.dispatch(view.state.tr.insertText(text));
}

const popup = (ed) => suggestKey.getState(ed.view().state);

function pick(ed, label) {
  const s = popup(ed);
  const item = s.items.find((i) => i.label === label);
  expect(item, `${label} in ${s.items.map((i) => i.label)}`).toBeTruthy();
  choose(ed.view(), s.trigger, item, (n, a) => ed.command(n, a));
}

describe('slash menu', () => {
  it('opens on / and filters', async () => {
    const ed = await open('One.\n\nTwo\n');
    caretAfter(ed, 'Two');
    type(ed, ' /hea');
    expect(popup(ed).trigger).toMatchObject({ kind: 'slash', query: 'hea' });
    expect(popup(ed).items[0].label).toBe('Heading 1');
  });

  it('turns an empty line into a heading', async () => {
    const ed = await open('One.\n\nTwo\n');
    caretAfter(ed, 'Two');
    type(ed, ' /h2');
    pick(ed, 'Heading 2');
    expect(ed.getMarkdown()).toBe('One.\n\n## Two\n');
  });

  it('makes a callout', async () => {
    const ed = await open('One.\n\nIdea\n');
    caretAfter(ed, 'Idea');
    type(ed, ' /tip');
    pick(ed, 'Callout: Tip');
    type(ed, ' text');
    expect(ed.getMarkdown()).toBe('One.\n\n> [!tip] Idea text\n');
  });

  it('inserts a table', async () => {
    const ed = await open('Before.\n\n\n');
    const view = ed.view();
    // a new empty paragraph after "Before."
    caretAfter(ed, 'Before.');
    view.dispatch(view.state.tr.split(view.state.selection.from));
    type(ed, '/table');
    pick(ed, 'Table');
    const md = ed.getMarkdown();
    expect(md).toMatch(/^Before\.\n\n\|.*\|\n\| *:?-+:? *\|/);
    expect(md.split('\n').filter((l) => l.startsWith('|')).length).toBe(4); // header, rule, 2 rows
  });

  it('a task list', async () => {
    const ed = await open('Todo\n');
    caretAfter(ed, 'Todo');
    type(ed, ' /task');
    pick(ed, 'Task list');
    expect(ed.getMarkdown()).toBe('- [ ] Todo\n');
  });

  it('Escape closes it until you type a new trigger', async () => {
    const ed = await open('x\n');
    caretAfter(ed, 'x');
    type(ed, ' /h');
    const view = ed.view();
    view.dispatch(view.state.tr.setMeta(suggestKey, { close: true }));
    expect(popup(ed).trigger).toBeNull();
    type(ed, '1');
    expect(popup(ed).trigger).toBeNull();
  });

  it('isn\'t triggered inside a word or a URL', async () => {
    const ed = await open('see\n');
    caretAfter(ed, 'see');
    type(ed, ' and/or');
    expect(popup(ed).trigger).toBeNull();
  });
});

describe('[[ and # completion', () => {
  const vault = { notes: ['Bad Ideas Backlog', 'Welcome', 'Game Idea'], tags: ['badvault', 'roblox/scripting', 'ideas'] };

  it('suggests notes and closes the link', async () => {
    const ed = await open('Link: \n');
    ed.setVault(vault);
    caretAfter(ed, 'Link:');
    type(ed, ' [[bad');
    expect(popup(ed).items.map((i) => i.label)).toContain('Bad Ideas Backlog');
    pick(ed, 'Bad Ideas Backlog');
    expect(ed.getMarkdown()).toBe('Link: [[Bad Ideas Backlog]]\n');
  });

  it('offers to link a note that doesn\'t exist yet', async () => {
    const ed = await open('x\n');
    ed.setVault(vault);
    caretAfter(ed, 'x');
    type(ed, ' [[Brand New');
    pick(ed, 'New note “Brand New”');
    expect(ed.getMarkdown()).toBe('x [[Brand New]]\n');
  });

  it('suggests tags', async () => {
    const ed = await open('x\n');
    ed.setVault(vault);
    caretAfter(ed, 'x');
    type(ed, ' #rob');
    pick(ed, '#roblox/scripting');
    // No trailing space saved, and the popup doesn't reopen on the finished tag.
    expect(ed.getMarkdown()).toBe('x #roblox/scripting\n');
    expect(popup(ed).trigger).toBeNull();
    type(ed, ' more');
    expect(ed.getMarkdown()).toBe('x #roblox/scripting more\n');
  });

  it('dims links to notes that don\'t exist', async () => {
    const ed = await open('[[Welcome]] and [[Nope]]\n');
    ed.setVault(vault);
    const decos = chipsKey.getState(ed.view().state).find();
    const classes = decos.map((d) => d.type.attrs.class);
    expect(classes.filter((c) => c.includes('bv-missing')).length).toBe(1);
  });
});

describe('formatting and tables', () => {
  it('links the selection', async () => {
    const ed = await open('Visit the site today.\n');
    ed.select('the site');
    ed.command('link', 'https://example.com');
    expect(ed.getMarkdown()).toBe('Visit [the site](https://example.com) today.\n');
  });

  it('wraps the selection as a wiki link', async () => {
    const ed = await open('See Game Idea now.\n');
    ed.select('Game Idea');
    ed.command('wikilink');
    expect(ed.getMarkdown()).toBe('See [[Game Idea]] now.\n');
  });

  it('adds a row to an existing table and keeps other blocks', async () => {
    const md = 'Intro.\n\n| A | B |\n| --- | --- |\n| 1 | 2 |\n\nOutro.\n';
    const ed = await open(md);
    caretAfter(ed, '1');
    ed.command('rowBelow');
    const out = ed.getMarkdown();
    expect(out.startsWith('Intro.\n\n')).toBe(true);
    expect(out.endsWith('\n\nOutro.\n')).toBe(true);
    expect(out.split('\n').filter((l) => l.startsWith('|')).length).toBe(4);
  });

  // GFM tables can't have a body row above the header: inserting one there used
  // to split the note into two tables (found by hand in the real app).
  it('"row above" in the header row keeps one table', async () => {
    const md = 'Intro.\n\n| A | B |\n| --- | --- |\n| 1 | 2 |\n\nOutro.\n';
    const ed = await open(md);
    caretAfter(ed, 'A');
    ed.command('rowAbove');
    const out = ed.getMarkdown();
    const tableLines = out.split('\n').filter((l) => l.startsWith('|'));
    expect(tableLines.filter((l) => /^\|\s*:?-/.test(l)).length).toBe(1); // one separator = one table
    expect(tableLines.length).toBe(4);
    expect(out.startsWith('Intro.\n\n| A | B |')).toBe(true);
  });

  it('"delete row" in the header row keeps one table', async () => {
    const md = '| A | B |\n| --- | --- |\n| 1 | 2 |\n| 3 | 4 |\n';
    const ed = await open(md);
    caretAfter(ed, 'A');
    ed.command('deleteRow');
    const tableLines = ed.getMarkdown().split('\n').filter((l) => l.startsWith('|'));
    expect(tableLines.filter((l) => /^\|\s*:?-/.test(l)).length).toBe(1);
  });

  it('the table bar hides when focus leaves the editor', async () => {
    const ed = await open('| A | B |\n| --- | --- |\n| 1 | 2 |\n');
    const view = ed.view();
    view.focus();
    caretAfter(ed, '1');
    const bar = document.querySelector('.bv-tablebar');
    expect(bar.hidden).toBe(false);
    const other = document.body.appendChild(document.createElement('input'));
    other.focus(); // e.g. the Properties box
    await new Promise((r) => setTimeout(r, 0));
    expect(bar.hidden).toBe(true);
  });

  it('callout boxes get a class', async () => {
    const ed = await open('> [!warning] Careful\n> body\n');
    const decos = chipsKey.getState(ed.view().state).find();
    expect(decos.some((d) => d.type.attrs?.class === 'bv-callout bv-callout-warning')).toBe(true);
  });

  it('a callout title is bold on its own line, the body is not', async () => {
    const ed = await open('> [!tip] First moves\n> Press **Ctrl+P** to jump.\n');
    const html = ed.view().dom.innerHTML;
    expect(html).toContain('<span class="bv-callout-title"> First moves</span>');
    expect(html).toMatch(/data-type="hardbreak"[^>]*class="bv-callout-break"/);
    expect(ed.getMarkdown()).toBe('> [!tip] First moves\n> Press **Ctrl+P** to jump.\n');   // display only
  });
});

describe('properties', () => {
  it('setFrontmatter changes only the frontmatter', async () => {
    let dirty = 0;
    const ed = await open('---\ntitle: A\n---\n# Body\n', { onDirty: () => dirty++ });
    const before = dirty; // (Milkdown may touch heading ids right after loading)
    ed.setFrontmatter('---\ntitle: B\n---\n');
    expect(dirty).toBe(before + 1);
    expect(ed.getMarkdown()).toBe('---\ntitle: B\n---\n# Body\n');
  });
});

describe('triggers (pure)', () => {
  it('itemsFor ranks prefix matches first', () => {
    const items = itemsFor({ kind: 'wiki', query: 'idea' }, { notes: ['Bad Ideas Backlog', 'Idea Pile', 'Game Idea'] });
    expect(items[0].label).toBe('Idea Pile');
  });
});

describe('double-click on a picture', () => {
  const dbl = (ed, el) => ed.view().someProp('handleDoubleClick', (f) => f(ed.view(), 1, { target: el }));

  it('asks for the Sketchpad, and says which one', async () => {
    const got = [];
    const ed = await open('![[a.png]] and ![[a.png|200]] ![[Note]]\n\n![x](pics/My%20pic.jpg)\n\n![w](https://web.site/b.png)\n', { onLink: (kind, target) => got.push([kind, target]) });
    const chips = ed.view().dom.querySelectorAll('.bv-embed');
    expect(dbl(ed, chips[1])).toBe(true);
    expect(dbl(ed, chips[2])).toBeFalsy(); // a note
    const imgs = ed.view().dom.querySelectorAll('img[src]');
    expect(dbl(ed, [...imgs].find((i) => i.getAttribute('src').startsWith('pics')))).toBe(true);
    expect(dbl(ed, [...imgs].find((i) => i.getAttribute('src').startsWith('https')))).toBeFalsy();
    expect(got).toEqual([
      ['picture', { target: 'a.png', wiki: true, nth: 1 }],
      ['picture', { target: 'pics/My%20pic.jpg', wiki: false, nth: 0 }],
    ]);
  });
});
