// The Properties box: the note's YAML frontmatter, editable.
//
// Simple frontmatter (one "key: value" per line) gets a row per property.
// Anything fancier (nested maps, block lists, comments) is edited as raw
// YAML. Either way only the line you change is rewritten.

const LINE = /^([A-Za-z0-9_][\w .\-]*?)([ \t]*:[ \t]*)(.*)$/;

/** Split "---\n...\n---\n" into its fences and YAML body. */
export function splitFences(frontmatter) {
  const m = /^(﻿?---[ \t]*\r?\n)([\s\S]*?)(\r?\n?)((?:---|\.\.\.)[ \t]*(?:\r?\n|$))$/.exec(frontmatter);
  if (!m) return null;
  return { open: m[1], yaml: m[2], gap: m[3], close: m[4] };
}

export function joinFences(f, yaml) {
  // An empty body still needs the newline before the closing fence.
  return f.open + yaml + (yaml && !f.gap ? (f.open.endsWith('\r\n') ? '\r\n' : '\n') : f.gap) + f.close;
}

/** [{ key, sep, value, line }] when every line is "key: value"; otherwise null. */
export function parseSimple(yaml) {
  if (!yaml.trim()) return [];
  const rows = [];
  const lines = yaml.split(/\n/);
  for (let i = 0; i < lines.length; i++) {
    const raw = lines[i].replace(/\r$/, '');
    if (!raw.trim()) continue;
    const m = LINE.exec(raw);
    if (!m || /^\s/.test(raw) || raw.trimStart().startsWith('#')) return null;
    if (m[3] === '' || m[3] === '|' || m[3] === '>') {
      // a block value follows on indented lines: not simple
      if (i + 1 < lines.length && /^\s+\S/.test(lines[i + 1])) return null;
    }
    rows.push({ key: m[1], sep: m[2], value: m[3], line: i });
  }
  return rows;
}

/** Set one row's value, leaving every other byte alone. */
export function setValue(yaml, row, value) {
  const lines = yaml.split('\n');
  const cr = lines[row.line].endsWith('\r') ? '\r' : '';
  lines[row.line] = row.key + (row.sep.includes(' ') || !value ? row.sep : row.sep + ' ') + value + cr;
  return lines.join('\n');
}

export function removeRow(yaml, row) {
  const lines = yaml.split('\n');
  lines.splice(row.line, 1);
  return lines.join('\n');
}

export function addRow(yaml, key, value = '') {
  const eol = yaml.includes('\r\n') ? '\r\n' : '\n';
  const line = `${key}: ${value}`.trimEnd();
  return yaml ? yaml.replace(/(\r?\n)?$/, (m) => eol + line + (m || '')) : line;
}

const EMPTY = '---\n---\n';

/**
 * The box. host: { get(): frontmatter string, set(frontmatter), open? }
 * Returns { render() } to redraw after the note changes.
 */
export function propertiesBox(root, host) {
  let raw = false;
  let focusKey = null; // after adding a property, put the caret in its value

  function commit(yaml, f) {
    host.set(joinFences(f, yaml));
  }

  function render() {
    const fm = host.get();
    root.hidden = !fm;
    root.innerHTML = '';
    if (!fm) return;
    const f = splitFences(fm);
    const summary = document.createElement('summary');
    summary.textContent = 'Properties';
    root.appendChild(summary);
    if (!f) { const pre = document.createElement('pre'); pre.textContent = fm; root.appendChild(pre); return; }
    const rows = raw ? null : parseSimple(f.yaml);

    if (!rows) {
      const ta = document.createElement('textarea');
      ta.className = 'bv-props-raw';
      ta.spellcheck = false;
      ta.value = f.yaml;
      ta.rows = Math.max(2, f.yaml.split('\n').length);
      ta.addEventListener('input', () => { ta.rows = Math.max(2, ta.value.split('\n').length); });
      ta.addEventListener('change', () => commit(ta.value.replace(/\r?\n/g, f.open.endsWith('\r\n') ? '\r\n' : '\n'), f));
      root.appendChild(ta);
    } else {
      const table = document.createElement('div');
      table.className = 'bv-props';
      rows.forEach((row) => {
        const k = document.createElement('div'); k.className = 'bv-prop-key'; k.textContent = row.key;
        const v = document.createElement('input'); v.className = 'bv-prop-value'; v.value = row.value; v.spellcheck = false;
        v.addEventListener('change', () => commit(setValue(f.yaml, row, v.value), f));
        v.addEventListener('keydown', (e) => { if (e.key === 'Enter') { e.preventDefault(); v.blur(); } });
        const x = document.createElement('button'); x.className = 'bv-prop-del'; x.type = 'button'; x.textContent = '✕'; x.title = 'Remove ' + row.key;
        x.addEventListener('click', () => commit(removeRow(f.yaml, row), f));
        table.append(k, v, x);
        if (row.key === focusKey) { focusKey = null; queueMicrotask(() => v.focus()); }
      });
      root.appendChild(table);
      const add = document.createElement('div');
      add.className = 'bv-prop-add';
      const name = document.createElement('input');
      name.placeholder = '+ Add property';
      name.spellcheck = false;
      // Enter or Tab adds the property and moves on to its value (Tab used to
      // fall through to "Edit as YAML" and drop the name).
      name.addEventListener('keydown', (e) => {
        if (e.key !== 'Enter' && !(e.key === 'Tab' && !e.shiftKey)) return;
        const key = name.value.trim().replace(/:.*$/, '');
        if (!key && e.key === 'Tab') return;
        e.preventDefault();
        if (key) { focusKey = key; commit(addRow(f.yaml, key), f); }
      });
      add.appendChild(name);
      root.appendChild(add);
    }
    const toggle = document.createElement('button');
    toggle.type = 'button';
    toggle.className = 'bv-props-toggle';
    toggle.textContent = rows ? 'Edit as YAML' : (parseSimple(f.yaml) ? 'Edit as list' : '');
    toggle.hidden = !toggle.textContent;
    toggle.addEventListener('click', () => { raw = !raw; render(); });
    root.appendChild(toggle);
  }

  return {
    render,
    /** Give a note without frontmatter an empty Properties box. */
    create() {
      if (!host.get()) host.set(EMPTY);
      root.open = true;
      render();
      root.querySelector('.bv-prop-add input, textarea')?.focus();
    },
  };
}
