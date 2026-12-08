// Every formatting action Write mode offers, by name: used by the host
// (Ctrl+B...), the / menu, the selection bubble and the table toolbar.

import { editorViewCtx, schemaCtx, commandsCtx } from '@milkdown/kit/core';
import {
  toggleStrongCommand, toggleEmphasisCommand, toggleInlineCodeCommand,
  wrapInHeadingCommand, wrapInBlockquoteCommand, wrapInBulletListCommand,
  wrapInOrderedListCommand, turnIntoTextCommand, insertHrCommand,
  createCodeBlockCommand, setLinkCommand, removeLinkCommand,
} from '@milkdown/kit/preset/commonmark';
import {
  toggleStrikethroughCommand, insertTableCommand, toggleTaskListCommand,
  addRowAfterCommand, addRowBeforeCommand, addColAfterCommand, addColBeforeCommand,
} from '@milkdown/kit/preset/gfm';
import { undoCommand, redoCommand } from '@milkdown/kit/plugin/history';
import { deleteRow, deleteColumn, deleteTable, isInTable } from '@milkdown/kit/prose/tables';
import { TextSelection } from '@milkdown/kit/prose/state';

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
    if (simple[name]) return commands.call(simple[name].key, arg);
    if (prose[name]) return prose[name](view.state, view.dispatch);
    switch (name) {
      case 'link':
        return arg ? commands.call(setLinkCommand.key, { href: arg }) : false;
      case 'table':
        return commands.call(insertTableCommand.key, { row: 3, col: 3 });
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
