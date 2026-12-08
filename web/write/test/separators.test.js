import { describe, it, expect } from 'vitest';
import { keepTightSeams } from '../src/separators.js';

describe('keepTightSeams', () => {
  it('restores a heading directly followed by a list', () => {
    expect(keepTightSeams('## Tasks\n- [ ] a\n- [ ] b\n\nNext\n', '## Tasks\n\n- [x] a\n- [ ] b\n\nNext\n'))
      .toBe('## Tasks\n- [x] a\n- [ ] b\n\nNext\n');
  });
  it('restores the seam below a list followed by a heading', () => {
    expect(keepTightSeams('- a\n- b\n## H\n', '- a!\n- b\n\n## H\n')).toBe('- a!\n- b\n## H\n');
  });
  it('keeps the blank line when the block changed kind (would merge paragraphs)', () => {
    expect(keepTightSeams('text\n- item\n', 'text\n\nitem\n')).toBe('text\n\nitem\n');
  });
  it('keeps the blank line for a paragraph after a paragraph-like line', () => {
    expect(keepTightSeams('Term\nmore\n', 'Term\n\nmore!\n')).toBe('Term\n\nmore!\n');
  });
  it('leaves pure insertions alone', () => {
    expect(keepTightSeams('# A\n# B\n', '# A\n\nnew\n\n# B\n')).toBe('# A\n\nnew\n\n# B\n');
  });
  it('works with crlf', () => {
    expect(keepTightSeams('## T\r\n- a\r\n', '## T\r\n\r\n- a!\r\n')).toBe('## T\r\n- a!\r\n');
  });
});
