// Builds the mod's single web script: mods/happy-wheels-first-person/web/main.js
// three.js is bundled (the game has no module loader and no network access for CDN).
import { build } from 'esbuild';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import path from 'node:path';

const ROOT = path.resolve(import.meta.dirname, '..');
const OUT = path.join(ROOT, 'mods', 'happy-wheels-first-person', 'web');
const pkg = JSON.parse(await readFile(path.join(ROOT, 'package.json'), 'utf8'));

await mkdir(OUT, { recursive: true });

const banner = `/*! First Person 3D v${pkg.version} — Happy Wheels mod.
 * Needs JHWML / window.HWMod. Never steps the physics world; renders the level in 3D. */`;

await build({
  entryPoints: [path.join(ROOT, 'src', 'hw', 'main.js')],
  bundle: true,
  format: 'iife',
  platform: 'browser',
  target: ['chrome100', 'edge100'],
  minify: false,
  sourcemap: false,
  legalComments: 'none',
  banner: { js: banner },
  outfile: path.join(OUT, 'main.js'),
  logLevel: 'warning',
});

const main = await readFile(path.join(OUT, 'main.js'), 'utf8');
await writeFile(path.join(OUT, 'main.js'), main);

const kb = (Buffer.byteLength(main) / 1024).toFixed(0);
console.log(`built ${path.relative(ROOT, path.join(OUT, 'main.js'))} (${kb} KB)`);
