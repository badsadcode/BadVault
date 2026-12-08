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
  toggleStrikethroughCommand, insertTableCommand, toggleTaskListCommand,
  addRowAfterCommand, addRowBeforeCommand, addColAfterCommand, addColBeforeCommand,
} from '@milkdown/kit/preset/gfm';
import { undoCommand, redoCommand } from '@milkdown/kit/plugin/history';
import { deleteRow, deleteColumn, deleteTable, isInTable } from '@milkdown/kit/prose/tables';
import { TextSelection } from '@milkdown/kit/prose/state';
import { lift } from '@milkdown/kit/prose/commands';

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
        return commands.call(insertTableCommand.key, { row: 3, col: 3 });
      case 'image': // arg: { src, alt }
        return commands.call(insertImageCommand.key, arg);
      case 'setLink': // arg: { href, text? }
        return setLink(view, arg ?? {});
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

function removeLink(view) {
  const r = linkAt(view.state);
  if (!r) return false;
  view.dispatch(view.state.tr.removeMark(r.from, r.to, view.state.schema.marks.link));
  return true;
}

/** Quote on/off. Turning a callout off also drops its "[!type]" marker. */
function toggleQuote(view, commands) {
  const st = formatState(view.state);
  if (!st.quote && !st.callout) return commands.call(wrapInBlockquoteCommand.key);
  if (st.callout) {
    const { $from } = view.state.selection;
    for (let d = $from.depth; d > 0; d--) {
      if ($from.node(d).type.name !== 'blockquote') continue;
      const first = $from.node(d).firstChild;
      const m = CALLOUT_RE.exec(first?.textContent ?? '');
      if (m) { const at = $from.start(d) + 1; view.dispatch(view.state.tr.delete(at, at + m[0].length)); }
      break;
    }
  }
  return lift(view.state, view.dispatch);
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
