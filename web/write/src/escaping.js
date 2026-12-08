// mdast-util-to-markdown is (rightly) paranoid and backslash-escapes anything
// that *could* be markup. In a vault that turns [[Wiki links]] into
// \[\[Wiki links]] and callouts into > \[!tip]. We undo the escapes that are
// safe to undo for our dialect; everything else keeps the default escaping.

/** Wrap the text handler so wiki links, callout markers and #tags stay readable. */
export function minimalText(inner) {
  return (node, parent, state, info) => {
    const out = inner ? inner(node, parent, state, info) : state.safe(node.value, info);
    return unescapeVault(out, node.value ?? '');
  };
}

export function unescapeVault(out, raw) {
  let s = out;
  // [[wiki]] and ![[embed]]
  if (raw.includes('[[')) s = s.replace(/\\\[\\\[/g, '[[').replace(/\\\[(?=\[)/g, '[');
  // [!callout]
  if (raw.includes('[!')) s = s.replace(/\\\[!/g, '[!');
  // #tag at the start of a line is escaped as \#tag (it would be a heading if
  // followed by a space, but "#tag" never is).
  s = s.replace(/(^|\n)\\#(?=[^\s#])/g, '$1#');
  // snake_case_words: underscores inside words can't start emphasis.
  s = s.replace(/(?<=[\p{L}\p{N}])\\_(?=[\p{L}\p{N}])/gu, '_');
  return s;
}
