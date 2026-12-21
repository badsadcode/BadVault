// Every formatting action Write mode offers, by name: used by the host
// (Ctrl+B...), the / menu, the selection bubble and the table toolbar.

import { editorViewCtx, schemaCtx, commandsCtx } from '@milkdown/kit/core';
import {
  toggleStrongCommand, toggleEmphasisCommand, toggleInlineCodeCommand,
  wrapInHeadingCommand, wrapInBlockquoteCommand, wrapInBulletListCommand,
  wrapInOrderedListCommand, turnIntoTextCommand, insertHrCommand,
  createCodeBlockCommand, setLinkCommand, removeLinkCommand,
  insertImageCommand, liftListItemCommand,
} from '@milkdown/kit/preset/commonmark';
import {
  toggleStrikethroughCommand, toggleTaskListCommand,
  addRowAfterCommand, addRowBeforeCommand, addColAfterCommand, addColBeforeCommand,
} from '@milkdown/kit/preset/gfm';
import { undoCommand, redoCommand } from '@milkdown/kit/plugin/history';
import { deleteRow, deleteColumn, deleteTable, isInTable } from '@milkdown/kit/prose/tables';
import { TextSelection } from '@milkdown/kit/prose/state';
import { liftTarget } from '@milkdown/kit/prose/transform';

const simple = {
  bold: toggleStrongCommand,
  italic: toggleEmphasisCommand,
  code: toggleInlineCodeCommand,
  strike: toggleStrikethroughCommand,
  quote: wrapInBlockquoteCommand,
  bullets: wrapInBulletListCommand,
  numbers: wrapInOrderedListCommand,
  tasks: toggleTaskListCommand,
  paragraph: turnIntoTextCommand,
  rule: insertHrCommand,
  codeblock: createCodeBlockCommand,
  unlink: removeLinkCommand,
  undo: undoCommand,
  redo: redoCommand,
  rowAbove: addRowBeforeCommand,
  rowBelow: addRowAfterCommand,
  colLeft: addColBeforeCommand,
  colRight: addColAfterCommand,
};

const prose = { deleteRow, deleteCol: deleteColumn, deleteTable };

export const CALLOUTS = ['note', 'tip', 'info', 'warning', 'danger', 'quote'];

/** Run a named command. arg: heading level, link href, callout type... Returns whether it ran. */
export function runCommand(editor, name, arg) {
  return editor.action((ctx) => {
    const commands = ctx.get(commandsCtx);
    const view = ctx.get(editorViewCtx);
    const m = /^h([1-6])$/.exec(name);
    if (m) return commands.call(wrapInHeadingCommand.key, Number(m[1]));
    // A GFM table can't have a row above its header (it would serialise as two
    // tables), so "row above" in the header inserts the first body row instead.
    if (name === 'rowAbove' && inHeaderRow(view.state)) return commands.call(addRowAfterCommand.key);
    if (simple[name]) return commands.call(simple[name].key, arg);
    if (prose[name]) return prose[name](view.state, view.dispatch);
    switch (name) {
      case 'link':
        return arg ? commands.call(setLinkCommand.key, { href: arg }) : false;
      case 'table':
        return insertTable(view, ctx.get(schemaCtx));
      case 'image': // arg: { src, alt }
        return commands.call(insertImageCommand.key, arg);
      case 'setLink': // arg: { href, text? }
        return setLink(view, arg ?? {});
      case 'insertLink': // arg: { href, text }
        return insertLink(view, arg ?? {});
      case 'removeLink':
        return removeLink(view);
      // On/off versions for the toolbar: pressing an active button turns it off.
      case 'toggleHeading': { // arg: level
        const st = formatState(view.state);
        if (st.block === 'h' + arg) return commands.call(turnIntoTextCommand.key);
        return commands.call(wrapInHeadingCommand.key, Number(arg));
      }
      case 'toggleCodeblock':
        return formatState(view.state).block === 'codeblock'
          ? commands.call(turnIntoTextCommand.key) : commands.call(createCodeBlockCommand.key);
      case 'toggleQuote':
        return toggleQuote(view, commands);
      case 'list': // arg: 'bullets' | 'numbers' | 'tasks'
        return setList(view, commands, arg);
      case 'callout':
        return insertCallout(view, ctx.get(schemaCtx), arg || 'note');
      case 'wikilink': {
        // Wrap the selection as [[selection]], or start an empty one.
        const { from, to, empty } = view.state.selection;
        const text = view.state.doc.textBetween(from, to, ' ');
        const tr = view.state.tr.insertText(`[[${text}]]`, from, to);
        const caret = empty ? from + 2 : from + text.length + 4;
        view.dispatch(tr.setSelection(TextSelection.create(tr.doc, caret)));
        return true;
      }
      default:
        return false;
    }
  });
}

export function inTable(state) {
  return isInTable(state);
}

/** Whether a mark (strong, emphasis, strike_through, inlineCode, link) is on at the selection. */
export function markActive(state, name) {
  const { from, to, empty, $from } = state.selection;
  const type = state.schema.marks[name];
  if (!type) return false;
  return empty ? !!type.isInSet(state.storedMarks || $from.marks()) : state.doc.rangeHasMark(from, to, type);
}

/**
 * What formatting the caret is in, for lighting up toolbar buttons.
 * block: 'paragraph' | 'h1'..'h6' | 'codeblock'; list: null | 'bullets' | 'numbers' | 'tasks'.
 */
export function formatState(state) {
  const { $from } = state.selection;
  const parent = $from.parent;
  const block = parent.type.name === 'heading' ? 'h' + parent.attrs.level
    : parent.type.name === 'code_block' ? 'codeblock' : 'paragraph';
  let list = null, quote = false, callout = false, table = false;
  for (let d = $from.depth; d > 0; d--) {
    const n = $from.node(d), name = n.type.name;
    if (!list && name === 'list_item' && n.attrs.checked != null) list = 'tasks';
    if (!list && name === 'bullet_list') list = 'bullets';
    if (!list && name === 'ordered_list') list = 'numbers';
    if (name === 'blockquote' && !quote) { quote = true; callout = CALLOUT_RE.test(n.firstChild?.textContent ?? ''); }
    if (name === 'table') table = true;
  }
  const marks = {};
  for (const m of ['strong', 'emphasis', 'strike_through', 'inlineCode', 'link']) marks[m] = markActive(state, m);
  return { block, list, quote: quote && !callout, callout, table, marks, href: linkAt(state)?.mark.attrs.href ?? null };
}

const CALLOUT_RE = /^\[!\w+\][+-]?\s?/;

/** The link around an empty caret (adjacent text nodes with the same link merged), or null. */
export function linkAt(state) {
  const { $from, empty, from, to } = state.selection;
  const type = state.schema.marks.link;
  if (!type) return null;
  if (!empty) {
    let found = null;
    state.doc.nodesBetween(from, to, (n) => { found ??= type.isInSet(n.marks); });
    return found ? { from, to, mark: found } : null;
  }
  // Runs of adjacent text nodes carrying the same link; pick the one the caret touches.
  const base = $from.start();
  const runs = [];
  $from.parent.forEach((child, offset) => {
    const mark = type.isInSet(child.marks);
    const a = base + offset, b = a + child.nodeSize;
    const last = runs[runs.length - 1];
    if (mark && last && last.to === a && last.mark.eq(mark)) last.to = b;
    else if (mark) runs.push({ from: a, to: b, mark });
  });
  return runs.find((r) => r.from <= $from.pos && $from.pos <= r.to) ?? null;
}

/** Link the selection, change the link under the caret, or insert a new linked text. */
function setLink(view, { href, text }) {
  if (!href) return false;
  const { state } = view;
  const type = state.schema.marks.link;
  const mark = type.create({ href });
  const { from, to, empty } = state.selection;
  let tr = state.tr;
  if (!empty) {
    tr = tr.removeMark(from, to, type).addMark(from, to, mark);
  } else if (linkAt(state)) {
    const r = linkAt(state);
    const current = state.doc.textBetween(r.from, r.to);
    if (text && text !== current) tr = tr.replaceWith(r.from, r.to, state.schema.text(text, [mark]));
    else tr = tr.removeMark(r.from, r.to, type).addMark(r.from, r.to, mark);
  } else {
    const label = text || href;
    tr = tr.replaceSelectionWith(state.schema.text(label, [...state.selection.$from.marks().filter((m) => m.type !== type), mark]), false);
    tr = tr.removeStoredMark(type);
  }
  view.dispatch(tr.scrollIntoView());
  return true;
}

/**
 * Put a new link at the caret (BadVault's video time links). Unlike setLink it never changes what's there: with text
 * selected it goes after it, inside another link behind that one, and it keeps a space from the word before.
 */
function insertLink(view, { href, text }) {
  if (!href) return false;
  const { state } = view;
  const { $to } = state.selection;
  if (!$to.parent.isTextblock) return false;
  const label = text || href;
  if ($to.parent.type.spec.code) {
    view.dispatch(state.tr.insertText(`[${label}](${href})`, $to.pos).scrollIntoView());
    return true;
  }
  const type = state.schema.marks.link;
  const caret = state.apply(state.tr.setSelection(TextSelection.create(state.doc, $to.pos)));
  const at = linkAt(caret)?.to ?? $to.pos;
  const start = $to.start();
  const before = at > start ? state.doc.textBetween(at - 1, at, '', ' ') : '';
  const nodes = [state.schema.text(label, [type.create({ href })])];
  if (before && !/\s/.test(before)) nodes.unshift(state.schema.text(' '));
  const end = at + nodes.reduce((n, node) => n + node.nodeSize, 0);
  const tr = state.tr.insert(at, nodes);
  tr.setSelection(TextSelection.create(tr.doc, end)).removeStoredMark(type);
  view.dispatch(tr.scrollIntoView());
  return true;
}

function removeLink(view) {
  const r = linkAt(view.state);
  if (!r) return false;
  view.dispatch(view.state.tr.removeMark(r.from, r.to, view.state.schema.marks.link));
  return true;
}

/**
 * Quote on/off. Off unwraps the whole box (every paragraph, not just the caret's, which used to
 * leave half a callout behind); a callout also loses its "[!type]" marker. One undo step.
 */
function toggleQuote(view, commands) {
  const st = formatState(view.state);
  if (!st.quote && !st.callout) return commands.call(wrapInBlockquoteCommand.key);
  const { $from } = view.state.selection;
  let d = $from.depth;
  while (d > 0 && $from.node(d).type.name !== 'blockquote') d--;
  if (d === 0) return false;
  const start = $from.before(d);
  const tr = view.state.tr;
  if (st.callout) {
    const m = CALLOUT_RE.exec($from.node(d).firstChild?.textContent ?? '');
    if (m) tr.delete(start + 2, start + 2 + m[0].length);   // blockquote > paragraph > text
  }
  // Lift all of the blockquote's children out at once (keeps the caret where it was in the text).
  const quote = tr.doc.nodeAt(start);
  const range = tr.doc.resolve(start + 1).blockRange(tr.doc.resolve(start + quote.nodeSize - 1));
  const target = range && liftTarget(range);
  if (target == null) return false;
  view.dispatch(tr.lift(range, target).scrollIntoView());
  return true;
}

/** Make the block a bullet / numbered / task list, switch list type, or (same type again) back to text. */
function setList(view, commands, kind) {
  const was = formatState(view.state).list;
  if (was === 'tasks') commands.call(toggleTaskListCommand.key);   // task -> plain item
  if (was) commands.call(liftListItemCommand.key);                  // item -> paragraph
  if (was === kind) return true;
  // A list item has to start with a paragraph: a heading or code block becomes text first.
  if (formatState(view.state).block !== 'paragraph') commands.call(turnIntoTextCommand.key);
  if (kind === 'tasks') return commands.call(toggleTaskListCommand.key);
  return commands.call((kind === 'numbers' ? wrapInOrderedListCommand : wrapInBulletListCommand).key);
}

function inHeaderRow(state) {
  const { $from } = state.selection;
  for (let d = $from.depth; d > 0; d--) {
    if ($from.node(d).type.name === 'table_header_row') return true;
  }
  return false;
}

/**
 * A 3×3 table (header + 2 rows) after the current block, or in its place if that block is an
 * empty paragraph; the caret goes into the first header cell. (Milkdown's insertTableCommand
 * replaced the selection, deleting selected text, and left the caret outside the table.)
 */
function insertTable(view, schema) {
  const { state } = view;
  const { $from } = state.selection;
  const n = schema.nodes;
  const cells = (type) => [0, 1, 2].map(() => type.createAndFill());
  const table = n.table.create(null, [
    n.table_header_row.create(null, cells(n.table_header)),
    n.table_row.create(null, cells(n.table_cell)),
    n.table_row.create(null, cells(n.table_cell)),
  ]);
  if ($from.depth < 1) return false;
  const top = $from.node(1);   // the top-level block the caret is in
  const replace = top.type === n.paragraph && top.content.size === 0;
  const at = replace ? $from.before(1) : $from.after(1);
  const tr = replace ? state.tr.replaceWith(at, $from.after(1), table) : state.tr.insert(at, table);
  // table > header row > first header cell > its paragraph
  view.dispatch(tr.setSelection(TextSelection.create(tr.doc, at + 4)).scrollIntoView());
  return true;
}

/** Turn the current block into "> [!type] " (or wrap it, keeping its text as the callout title). */
function insertCallout(view, schema, type) {
  const { state } = view;
  const { $from } = state.selection;
  const block = $from.parent;
  if (!block.isTextblock || $from.depth < 1) return false;
  const start = $from.before(), end = $from.after();
  const marker = `[!${type}] `;
  const para = schema.nodes.paragraph.create(null, [schema.text(marker), ...block.content.content]);
  const quote = schema.nodes.blockquote.create(null, para);
  const tr = state.tr.replaceWith(start, end, quote);
  // Caret after the marker (inside blockquote > paragraph).
  const caret = start + 2 + marker.length + block.content.size;
  view.dispatch(tr.setSelection(TextSelection.create(tr.doc, Math.min(caret, tr.doc.content.size))).scrollIntoView());
  return true;
}
