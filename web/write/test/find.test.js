import { describe, it, expect, afterEach } from 'vitest';
import { TextSelection } from '@milkdown/kit/prose/state';
import { createEditor } from '../src/editor.js';
import { createFind, findMatches, findKey } from '../src/find.js';
import { createFocus, dimDecorations } from '../src/focus.js';

// jsdom has no layout (see toolbar.test.js).
if (!Range.prototype.getClientRects) Range.prototype.getClientRects = () => [];
if (!Range.prototype.getBoundingClientRect)
  Range.prototype.getBoundingClientRect = () => ({ top: 0, left: 0, right: 0, bottom: 0, width: 0, height: 0 });

let live;
afterEach(async () => { await live?.destroy(); live = null; document.body.innerHTML = ''; document.body.className = ''; });

async function open(markdown, plugins = []) {
  const root = document.createElement('div');
  document.body.appendChild(root);
  live = await createEditor(root, { markdown, plugins });
  return live;
}

async function withFind(markdown) {
  const find = createFind();
  const ed = await open(markdown, [find.plugin]);
  const bar = find.element;
  const q = (sel) => bar.querySelector(sel);
  const type = (sel, text) => { q(sel).value = text; q(sel).dispatchEvent(new Event('input', { bubbles: true })); };
  const key = (sel, k, extra = {}) => q(sel).dispatchEvent(new KeyboardEvent('keydown', { key: k, bubbles: true, cancelable: true, ...extra }));
  const press = (b) => b.dispatchEvent(new MouseEvent('mousedown', { bubbles: true, cancelable: true, button: 0 }));
  const count = () => q('.bv-find-count').textContent;
  const selected = () => { const { from, to } = ed.view().state.selection; return ed.view().state.doc.textBetween(from, to); };
  return { ed, find, bar, q, type, key, press, count, selected };
}

describe('findMatches', () => {
  it('finds text across formatting, ignoring case unless asked', async () => {
    const ed = await open('A **bold** move. Bold again.\n\n## Bold heading\n');
    const doc = ed.view().state.doc;
    expect(findMatches(doc, 'bold move').length).toBe(1);
    expect(findMatches(doc, 'bold').length).toBe(3);
    expect(findMatches(doc, 'Bold', true).length).toBe(2);
    expect(findMatches(doc, '').length).toBe(0);
  });

  it('maps positions exactly past images and line breaks', async () => {
    const ed = await open('one ![pic](a.png) two\\\nthree two\n');
    const doc = ed.view().state.doc;
    for (const m of findMatches(doc, 'two')) expect(doc.textBetween(m.from, m.to)).toBe('two');
    expect(findMatches(doc, 'two').length).toBe(2);
  });
});

describe('find bar', () => {
  it('opens with the selection, counts, and steps through matches with Enter / Shift+Enter', async () => {
    const t = await withFind('cat dog cat bird cat\n');
    t.ed.select('dog');
    t.find.open();
    expect(t.bar.hidden).toBe(false);
    expect(t.q('.bv-find-input').value).toBe('dog');
    expect(t.count()).toBe('1 of 1');
    t.type('.bv-find-input', 'cat');
    expect(t.count()).toBe('2 of 3');            // the first match after where the search started
    t.key('.bv-find-input', 'Enter');
    expect(t.count()).toBe('3 of 3');
    t.key('.bv-find-input', 'Enter');
    expect(t.count()).toBe('1 of 3');            // wraps round
    t.key('.bv-find-input', 'Enter', { shiftKey: true });
    expect(t.count()).toBe('3 of 3');
    expect(t.selected()).toBe('cat');
    expect(document.querySelectorAll('.bv-find-current').length).toBe(1);
  });

  it('says so when nothing matches, and match case narrows', async () => {
    const t = await withFind('Apple apple\n');
    t.find.open();
    t.type('.bv-find-input', 'zebra');
    expect(t.count()).toBe('No results');
    t.type('.bv-find-input', 'Apple');
    expect(t.count()).toMatch(/of 2$/);
    t.press(t.q('.bv-find-btn.case'));
    expect(t.count()).toBe('1 of 1');
  });

  it('replaces one match at a time, keeping its formatting', async () => {
    const t = await withFind('Say **hello** and hello.\n');
    t.ed.select('Say');
    t.find.open(true);
    t.type('.bv-find-input', 'hello');
    t.q('.bv-replace-input').value = 'goodbye';
    t.key('.bv-replace-input', 'Enter');
    expect(t.ed.getMarkdown()).toBe('Say **goodbye** and hello.\n');
    expect(t.count()).toBe('1 of 1');
    t.key('.bv-replace-input', 'Enter');
    expect(t.ed.getMarkdown()).toBe('Say **goodbye** and goodbye.\n');
    expect(t.count()).toBe('No results');
  });

  it('replaces all in one undo step', async () => {
    const t = await withFind('x and x and x\n');
    t.find.open(true);
    t.type('.bv-find-input', 'x');
    t.q('.bv-replace-input').value = 'y';
    t.press([...t.bar.querySelectorAll('.bv-find-btn')].find((b) => b.textContent === 'All'));
    expect(t.ed.getMarkdown()).toBe('y and y and y\n');
    expect(t.count()).toBe('Replaced 3');
    t.ed.command('undo');
    expect(t.ed.getMarkdown()).toBe('x and x and x\n');
  });

  it('Esc closes the bar and clears the highlights', async () => {
    const t = await withFind('find me\n');
    t.find.open();
    t.type('.bv-find-input', 'me');
    expect(document.querySelectorAll('.bv-find-match').length).toBe(1);
    t.key('.bv-find-input', 'Escape');
    expect(t.bar.hidden).toBe(true);
    expect(findKey.getState(t.ed.view().state).query).toBe('');
    expect(document.querySelectorAll('.bv-find-match').length).toBe(0);
  });

  it('keeps searching the new text when the note is reloaded', async () => {
    const t = await withFind('alpha\n');
    t.find.open();
    t.type('.bv-find-input', 'beta');
    expect(t.count()).toBe('No results');
    t.ed.setMarkdown('beta beta\n');
    await Promise.resolve();
    expect(findKey.getState(t.ed.view().state).matches.length).toBe(2);
  });
});

describe('focus mode', () => {
  const caretIn = (ed, text) => {
    const view = ed.view();
    let at = -1;
    view.state.doc.descendants((n, pos) => {
      if (at < 0 && n.isTextblock && n.textContent.includes(text)) at = pos + 1 + n.textContent.indexOf(text);
      return at < 0;
    });
    view.dispatch(view.state.tr.setSelection(TextSelection.create(view.state.doc, at)));
  };

  it('dims every block except the one with the caret', async () => {
    const ed = await open('First.\n\nSecond.\n\nThird.\n');
    caretIn(ed, 'Second');
    const dimmed = dimDecorations(ed.view().state).map((d) => ed.view().state.doc.textBetween(d.from, d.to));
    expect(dimmed).toEqual(['First.', 'Third.']);
  });

  it('in a list only the caret item stays bright', async () => {
    const ed = await open('Intro.\n\n- one\n- two\n- three\n');
    caretIn(ed, 'two');
    const dimmed = dimDecorations(ed.view().state).map((d) => ed.view().state.doc.textBetween(d.from, d.to));
    expect(dimmed).toEqual(['Intro.', 'one', 'three']);
  });

  it('switching on dims the page and sets the column; off undoes it', async () => {
    const focus = createFocus();
    const ed = await open('A.\n\nB.\n', [focus.plugin]);
    caretIn(ed, 'B');
    focus.set({ on: true, dim: true, typewriter: true, columnChars: 64 });
    expect(document.body.classList.contains('bv-focus')).toBe(true);
    expect(document.body.classList.contains('bv-typewriter')).toBe(true);
    expect(document.documentElement.style.getPropertyValue('--focus-col')).toBe('64');
    expect(document.querySelectorAll('.bv-dim').length).toBe(1);
    focus.set({ on: false });
    expect(document.body.classList.contains('bv-focus')).toBe(false);
    expect(document.querySelectorAll('.bv-dim').length).toBe(0);
    expect(ed.getMarkdown()).toBe('A.\n\nB.\n');   // dimming never touches the text
  });

  it('dimming can be switched off on its own', async () => {
    const focus = createFocus();
    await open('A.\n\nB.\n', [focus.plugin]);
    focus.set({ on: true, dim: false });
    expect(document.querySelectorAll('.bv-dim').length).toBe(0);
  });
});
