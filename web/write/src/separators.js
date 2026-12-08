// Milkdown puts a blank line between a rewritten block and its untouched
// neighbours. Notes often have none ("## Tasks" directly followed by "- [ ] …"),
// so ticking a task would add a blank line nobody asked for. This pass puts
// the original tight seam back, but only where it can't change the meaning:
// the block on each side of the seam must be the same kind as before.

const kindOf = (line) => {
  if (line == null) return null;
  if (/^\s*$/.test(line)) return 'blank';
  if (/^ {0,3}#{1,6}(\s|$)/.test(line)) return 'heading';
  if (/^\s*([-*+]|\d{1,9}[.)])(\s|$)/.test(line)) return 'list';
  if (/^ {0,3}>/.test(line)) return 'quote';
  if (/^ {0,3}(```|~~~)/.test(line)) return 'fence';
  if (/^\s*\|/.test(line)) return 'table';
  return 'para';
};
const blank = (line) => kindOf(line) === 'blank';

/** @param {string} before the text Milkdown started from  @param {string} after what it produced */
export function keepTightSeams(before, after) {
  if (before === after) return after;
  const a = before.split('\n'), b = after.split('\n');
  let p = 0;
  while (p < a.length && p < b.length && a[p] === b[p]) p++;
  let s = 0;
  while (s < a.length - p && s < b.length - p && a[a.length - 1 - s] === b[b.length - 1 - s]) s++;
  const oldMid = a.slice(p, a.length - s), newMid = b.slice(p, b.length - s);
  if (!oldMid.length || !newMid.length) return after; // a pure insertion/deletion: leave Milkdown's spacing

  // Seam above the change.
  if (p > 0 && blank(newMid[0]) && !blank(oldMid[0]) && !blank(a[p - 1])) {
    const firstNew = newMid.find((l) => !blank(l));
    const k = kindOf(oldMid[0]);
    const above = kindOf(a[p - 1]);
    if (k === kindOf(firstNew) && (k !== 'para' || above === 'heading')) newMid.splice(0, newMid.indexOf(firstNew));
  }
  // Seam below the change.
  if (s > 0 && blank(newMid.at(-1)) && !blank(oldMid.at(-1)) && !blank(a[a.length - s])) {
    let last = newMid.length - 1;
    while (last >= 0 && blank(newMid[last])) last--;
    const below = kindOf(a[a.length - s]);
    if (last >= 0 && kindOf(oldMid.at(-1)) === kindOf(newMid[last]) && below !== 'para')
      newMid.splice(last + 1);
  }
  return [...b.slice(0, p), ...newMid, ...b.slice(b.length - s)].join('\n');
}
