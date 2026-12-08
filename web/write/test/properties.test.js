import { describe, it, expect } from 'vitest';
import { splitFences, joinFences, parseSimple, setValue, removeRow, addRow } from '../src/properties.js';

describe('properties', () => {
  const fm = '---\ntitle: Hello\ntags: [a, b]\nmood:   grumpy\n---\n';

  it('splits and joins fences byte for byte', () => {
    const f = splitFences(fm);
    expect(f.yaml).toBe('title: Hello\ntags: [a, b]\nmood:   grumpy');
    expect(joinFences(f, f.yaml)).toBe(fm);
  });

  it('edits one value and keeps the rest', () => {
    const f = splitFences(fm);
    const rows = parseSimple(f.yaml);
    expect(rows.map((r) => r.key)).toEqual(['title', 'tags', 'mood']);
    expect(joinFences(f, setValue(f.yaml, rows[0], 'Bye'))).toBe('---\ntitle: Bye\ntags: [a, b]\nmood:   grumpy\n---\n');
    expect(joinFences(f, setValue(f.yaml, rows[2], 'happy'))).toBe('---\ntitle: Hello\ntags: [a, b]\nmood:   happy\n---\n');
  });

  it('adds and removes rows', () => {
    const f = splitFences(fm);
    const rows = parseSimple(f.yaml);
    expect(joinFences(f, removeRow(f.yaml, rows[1]))).toBe('---\ntitle: Hello\nmood:   grumpy\n---\n');
    expect(joinFences(f, addRow(f.yaml, 'status'))).toBe('---\ntitle: Hello\ntags: [a, b]\nmood:   grumpy\nstatus:\n---\n');
  });

  it('nested yaml is not "simple"', () => {
    expect(parseSimple('aliases:\n  - Thing\ntitle: x')).toBeNull();
    expect(parseSimple('# comment\ntitle: x')).toBeNull();
  });

  it('crlf and empty frontmatter', () => {
    const crlf = '---\r\na: 1\r\n---\r\n';
    const f = splitFences(crlf);
    const rows = parseSimple(f.yaml);
    expect(joinFences(f, setValue(f.yaml, rows[0], '2'))).toBe('---\r\na: 2\r\n---\r\n');
    const empty = splitFences('---\n---\n');
    expect(empty.yaml).toBe('');
    expect(joinFences(empty, addRow('', 'title', 'New'))).toBe('---\ntitle: New\n---\n');
  });
});
