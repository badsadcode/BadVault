// YAML frontmatter is kept out of Milkdown entirely: we split it off before
// parsing and glue it back on, byte for byte, when serialising.

const FM = /^(﻿?---[ \t]*\r?\n[\s\S]*?\r?\n(?:---|\.\.\.)[ \t]*(?:\r?\n|$))/;

/** @returns {{ frontmatter: string, body: string }} */
export function splitFrontmatter(markdown) {
  const m = FM.exec(markdown);
  if (!m) return { frontmatter: '', body: markdown };
  return { frontmatter: m[1], body: markdown.slice(m[1].length) };
}

export function joinFrontmatter(frontmatter, body) {
  return frontmatter + body;
}

/** The YAML text between the fences, for display. */
export function frontmatterYaml(frontmatter) {
  return frontmatter
    .replace(/^﻿?---[ \t]*\r?\n/, '')
    .replace(/\r?\n(?:---|\.\.\.)[ \t]*(?:\r?\n)?$/, '');
}
