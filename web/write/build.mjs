// Bundles Write mode into src/BadVault/Assets/ (committed, so building the app
// needs no Node). `node build.mjs --check` fails if the committed bundle is stale.
import { build } from 'esbuild';
import { readFileSync, writeFileSync, copyFileSync, mkdtempSync } from 'node:fs';
import { join } from 'node:path';
import { tmpdir } from 'node:os';
import { fileURLToPath } from 'node:url';

const check = process.argv.includes('--check');
const assets = fileURLToPath(new URL('../../src/BadVault/Assets/', import.meta.url));
const out = check ? mkdtempSync(join(tmpdir(), 'bvw-')) : assets;

await build({
  entryPoints: { 'write.bundle': 'src/main.js' },
  bundle: true, minify: true, format: 'iife', target: 'chrome110',
  outdir: out, legalComments: 'none', logLevel: 'warning',
});
if (!check) copyFileSync('write.html', join(assets, 'write.html'));

if (check) {
  for (const f of ['write.bundle.js', 'write.bundle.css']) {
    if (readFileSync(join(out, f), 'utf8') !== readFileSync(join(assets, f), 'utf8')) {
      console.error(`${f} is out of date: run "npm run build" in web/write and commit.`);
      process.exit(1);
    }
  }
  if (readFileSync('write.html', 'utf8') !== readFileSync(join(assets, 'write.html'), 'utf8')) {
    console.error('write.html is out of date: run "npm run build" in web/write.'); process.exit(1);
  }
  console.log('Write bundle is up to date.');
}
