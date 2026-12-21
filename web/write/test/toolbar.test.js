import { describe, it, expect, afterEach } from 'vitest';
import { TextSelection } from '@milkdown/kit/prose/state';
import { createEditor } from '../src/editor.js';
import { formatState } from '../src/commands.js';
import { createTopBar, normaliseHref } from '../src/topbar.js';

// jsdom has no layout: once the toolbar focuses the editor, ProseMirror measures
// ranges to scroll the caret into view.
if (!Range.prototype.getClientRects) Range.prototype.getClientRects = () => [];
if (!Range.prototype.getBoundingClientRect)
  Range.prototype.getBoundingClientRect = () => ({ top: 0, left: 0, right: 0, bottom: 0, width: 0, height: 0 });

let live;
afterEach(async () => { await live?.destroy(); live = null; document.body.innerHTML = ''; document.body.className = ''; });

async function open(markdown, extra = {}) {
  const root = document.createElement('div');
  document.body.appendChild(root);
  live = await createEditor(root, { markdown, ...extra });
  return live;
}

/** Caret right after `text` (inside whichever textblock contains it). */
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

const state = (ed) => formatState(ed.view().state);

describe('formatState', () => {
  it('knows headings, lists, quotes, callouts and marks', async () => {
    const ed = await open('## Title\n\n- one\n- [ ] task\n\n1. first\n\n> quoted\n\n> [!tip] Hint\n> body\n\nSome **bold** here.\n');
    caretAfter(ed, 'Tit'); expect(state(ed).block).toBe('h2');
    caretAfter(ed, 'one'); expect(state(ed).list).toBe('bullets');
    caretAfter(ed, 'task'); expect(state(ed).list).toBe('tasks');
    caretAfter(ed, 'first'); expect(state(ed).list).toBe('numbers');
    caretAfter(ed, 'quoted'); expect(state(ed)).toMatchObject({ quote: true, callout: false });
    caretAfter(ed, 'Hint'); expect(state(ed)).toMatchObject({ quote: false, callout: true });
    caretAfter(ed, 'bol'); expect(state(ed).marks.strong).toBe(true);
    caretAfter(ed, 'Some'); expect(state(ed).marks.strong).toBe(false);
  });
});

describe('toggles', () => {
  it('heading on, then the same heading again turns it back into text', async () => {
    const ed = await open('Plain line\n');
    caretAfter(ed, 'Plain');
    ed.command('toggleHeading', 2);
    expect(ed.getMarkdown()).toBe('## Plain line\n');
    ed.command('toggleHeading', 2);
    expect(ed.getMarkdown()).toBe('Plain line\n');
  });

  it('lists: on, switch type, off', async () => {
    const ed = await open('Item\n');
    caretAfter(ed, 'Item');
    ed.command('list', 'bullets');
    expect(ed.getMarkdown()).toBe('- Item\n');
    ed.command('list', 'numbers');
    expect(ed.getMarkdown()).toBe('1. Item\n');
    ed.command('list', 'numbers');
    expect(ed.getMarkdown()).toBe('Item\n');
  });

  it('a heading becomes a list item (as text) instead of nothing happening', async () => {
    const ed = await open('## Idea\n');
    caretAfter(ed, 'Idea');
    ed.command('list', 'bullets');
    expect(ed.getMarkdown()).toBe('- Idea\n');
  });

  it('checklist on and off', async () => {
    const ed = await open('Buy milk\n');
    caretAfter(ed, 'Buy');
    ed.command('list', 'tasks');
    expect(ed.getMarkdown()).toBe('- [ ] Buy milk\n');
    ed.command('list', 'tasks');
    expect(ed.getMarkdown()).toBe('Buy milk\n');
  });

  it('turning a callout off drops its [!type] marker', async () => {
    const ed = await open('> [!tip] Hint\n');
    caretAfter(ed, 'Hint');
    ed.command('toggleQuote');
    expect(ed.getMarkdown()).toBe('Hint\n');
  });

  // Found by hand: with several paragraphs only the caret's paragraph was unwrapped, which left
  // half a callout behind (marker gone, rest still quoted).
  it('turning a multi-paragraph callout off unwraps the whole box, wherever the caret is', async () => {
    const md = '> [!warning] Careful with these ideas\n>\n> Second paragraph.\n';
    for (const where of ['Careful', 'Second']) {
      const ed = await open(md);
      caretAfter(ed, where);
      ed.command('toggleQuote');
      expect(ed.getMarkdown(), where).toBe('Careful with these ideas\n\nSecond paragraph.\n');
      await live.destroy(); live = null;
    }
  });

  it('turning a multi-paragraph quote off unwraps all of it', async () => {
    const ed = await open('> One.\n>\n> Two.\n');
    caretAfter(ed, 'Two');
    ed.command('toggleQuote');
    expect(ed.getMarkdown()).toBe('One.\n\nTwo.\n');
  });

  it('quote on and off', async () => {
    const ed = await open('Wise words\n');
    caretAfter(ed, 'Wise');
    ed.command('toggleQuote');
    expect(ed.getMarkdown()).toBe('> Wise words\n');
    ed.command('toggleQuote');
    expect(ed.getMarkdown()).toBe('Wise words\n');
  });
});

describe('links and images', () => {
  it('links the selection', async () => {
    const ed = await open('Visit the site today.\n');
    ed.select('the site');
    ed.command('setLink', { href: 'https://example.com' });
    expect(ed.getMarkdown()).toBe('Visit [the site](https://example.com) today.\n');
  });

  it('inserts a new link with its own text when nothing is selected', async () => {
    const ed = await open('See:\n');
    caretAfter(ed, 'See:');
    ed.command('setLink', { href: 'https://example.com', text: 'this page' });
    expect(ed.getMarkdown()).toBe('See:[this page](https://example.com)\n');
  });

  it('time links go in one after another, spaced, and never change the one before', async () => {
    const ed = await open('See\n');
    caretAfter(ed, 'See');
    expect(ed.command('insertLink', { href: 'talk.mp4#t=5', text: '0:05' })).toBe(true);
    ed.command('insertLink', { href: '../C%23%20%281%29.mp4#t=754', text: '12:34' });
    ed.insertText(' then this');
    expect(ed.getMarkdown()).toBe('See [0:05](talk.mp4#t=5) [12:34](../C%23%20%281%29.mp4#t=754) then this\n');
  });

  it('a time link leaves selected text and a surrounding link alone', async () => {
    const ed = await open('Go [there](https://a.com) now.\n');
    ed.select('now');
    ed.command('insertLink', { href: 'a.mp4#t=1', text: '0:01' });
    expect(ed.getMarkdown()).toBe('Go [there](https://a.com) now [0:01](a.mp4#t=1).\n');
    caretAfter(ed, 'the');
    ed.command('insertLink', { href: 'a.mp4#t=2', text: '0:02' });
    expect(ed.getMarkdown()).toBe('Go [there](https://a.com) [0:02](a.mp4#t=2) now [0:01](a.mp4#t=1).\n');
  });

  it('a time link starts an empty note, and is plain text in a code block', async () => {
    const ed = await open('');
    ed.command('insertLink', { href: 'a.mp4#t=1', text: '0:01' });
    expect(ed.getMarkdown().trim()).toBe('[0:01](a.mp4#t=1)');
    await ed.destroy();
    const code = await open('```\nx\n```\n');
    caretAfter(code, 'x');
    code.command('insertLink', { href: 'a.mp4#t=1', text: '0:01' });
    expect(code.getMarkdown()).toBe('```\nx[0:01](a.mp4#t=1)\n```\n');
  });

  it('changes and removes the link under the caret', async () => {
    const ed = await open('Go [there](https://a.com) now.\n');
    caretAfter(ed, 'the');
    expect(state(ed).href).toBe('https://a.com');
    ed.command('setLink', { href: 'https://b.com' });
    expect(ed.getMarkdown()).toBe('Go [there](https://b.com) now.\n');
    caretAfter(ed, 'the');
    ed.command('removeLink');
    expect(ed.getMarkdown()).toBe('Go there now.\n');
  });

  it('a table goes after the line, keeps selected text and puts the caret in the first cell', async () => {
    const ed = await open('Hello there.\n');
    ed.select('there');
    ed.command('table');
    expect(state(ed).table).toBe(true);
    const md = ed.getMarkdown();
    expect(md.startsWith('Hello there.\n\n|')).toBe(true);   // nothing deleted
    expect(md.split('\n').filter((l) => l.startsWith('|')).length).toBe(4);   // header, rule, 2 rows
  });

  it('a table replaces an empty line instead of leaving it behind', async () => {
    const ed = await open('Above.\n\nBelow.\n');
    caretAfter(ed, 'Above.');
    ed.view().dispatch(ed.view().state.tr.split(ed.view().state.selection.from));   // Enter: empty line
    ed.command('table');
    expect(state(ed).table).toBe(true);
    expect(ed.getMarkdown().startsWith('Above.\n\n|')).toBe(true);
  });

  it('inserts an image', async () => {
    const ed = await open('Before.\n');
    caretAfter(ed, 'Before.');
    ed.command('image', { src: 'Attachments/My%20pic.png', alt: 'My pic' });
    expect(ed.getMarkdown()).toBe('Before.![My pic](Attachments/My%20pic.png)\n');
  });

  it('normaliseHref adds https:// only to bare domains', () => {
    expect(normaliseHref('example.com')).toBe('https://example.com');
    expect(normaliseHref('example.com/a b')).toBe('https://example.com/a b');
    expect(normaliseHref('mailto:x@y.z')).toBe('mailto:x@y.z');
    expect(normaliseHref('#heading')).toBe('#heading');
    expect(normaliseHref('Notes/file.md')).toBe('Notes/file.md');
  });
});

describe('toolbar', () => {
  async function withBar(markdown) {
    let ed;
    const images = [], sketches = [];
    const bar = createTopBar({ run: (n, a) => ed.command(n, a), onImage: () => images.push(1), onSketch: () => sketches.push(1) });
    document.body.classList.add('bv-has-toolbar');
    ed = await open(markdown, { plugins: [bar.plugin] });
    const btn = (id) => document.querySelector(`.bv-toolbar [data-cmd="${id}"]`);
    const press = (id) => btn(id).dispatchEvent(new MouseEvent('mousedown', { bubbles: true, cancelable: true, button: 0 }));
    return { ed, btn, press, images, sketches };
  }

  it('has a button for every basic action', async () => {
    const { btn } = await withBar('Hi\n');
    for (const id of ['undo', 'redo', 'text', 'h1', 'h2', 'h3', 'bold', 'italic', 'strike', 'code',
      'bullets', 'numbers', 'tasks', 'quote', 'callout', 'codeblock', 'link', 'wikilink', 'image', 'table', 'rule'])
      expect(btn(id), id).toBeTruthy();
  });

  it('buttons light up for the formatting under the caret', async () => {
    const { ed, btn } = await withBar('## Head\n\nSome **bold** text.\n');
    caretAfter(ed, 'Hea');
    expect(btn('h2').classList.contains('on')).toBe(true);
    expect(btn('bold').classList.contains('on')).toBe(false);
    caretAfter(ed, 'bol');
    expect(btn('bold').classList.contains('on')).toBe(true);
    expect(btn('text').classList.contains('on')).toBe(true);
  });

  it('pressing buttons formats, and undo greys out until there is something to undo', async () => {
    const { ed, btn, press } = await withBar('Plain\n');
    expect(btn('undo').disabled).toBe(true);
    caretAfter(ed, 'Pla');
    press('h1');
    expect(ed.getMarkdown()).toBe('# Plain\n');
    expect(btn('undo').disabled).toBe(false);
    press('h1');
    expect(ed.getMarkdown()).toBe('Plain\n');
  });

  it('the callout button offers the types and inserts the chosen one', async () => {
    const { ed, press } = await withBar('Careful now\n');
    caretAfter(ed, 'Careful');
    press('callout');
    const rows = [...document.querySelectorAll('.bv-tb-menu .bv-popup-row')];
    expect(rows.map((r) => r.textContent)).toContain('Warning');
    rows.find((r) => r.textContent === 'Warning').dispatchEvent(new MouseEvent('mousedown', { bubbles: true, cancelable: true }));
    expect(ed.getMarkdown()).toBe('> [!warning] Careful now\n');
  });

  it('the link button asks for text and address when nothing is selected', async () => {
    const { ed, press } = await withBar('Read:\n');
    caretAfter(ed, 'Read:');
    press('link');
    const [text, url] = document.querySelectorAll('.bv-tb-link input');
    text.value = 'the docs';
    url.value = 'milkdown.dev';
    url.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter', bubbles: true, cancelable: true }));
    expect(ed.getMarkdown()).toBe('Read:[the docs](https://milkdown.dev)\n');
  });

  // Found by the smoke test: reloading the note (an edit made in Edit mode, or the file changed
  // on disk) rebuilds the plugin views, and the toolbar used to vanish with them.
  it('survives the note being reloaded from outside', async () => {
    const { ed } = await withBar('First version\n');
    ed.setMarkdown('Second version\n');
    expect(document.querySelector('.bv-toolbar')).toBeTruthy();
    expect(document.querySelectorAll('.bv-toolbar').length).toBe(1);
  });

  it('the image button asks the host for a picture', async () => {
    const { press, images } = await withBar('Hi\n');
    press('image');
    expect(images.length).toBe(1);
  });

  it('the sketch button asks BadVault for a drawing, not in a code block', async () => {
    const { press, btn, sketches, ed } = await withBar('Hi\n\n```\ncode\n```\n');
    press('sketch');
    expect(sketches.length).toBe(1);
    caretAfter(ed, 'code');
    ed.view().dispatch(ed.view().state.tr);
    expect(btn('sketch').disabled).toBe(true);
  });
});
