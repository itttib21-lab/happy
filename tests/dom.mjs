// End-to-end DOM test of the demo page: real entry point, real three.js scene graph,
// stub WebGL renderer. Catches UI wiring, the frame loop, settings and input.
// Requires jsdom + a demo bundle (npm run build:demo).
import { JSDOM } from 'jsdom';
import fs from 'node:fs';
import path from 'node:path';

const ROOT = path.resolve(import.meta.dirname, '..');
const bundle = path.join(ROOT, 'dist', 'demo.bundle.js');
if (!fs.existsSync(bundle)) {
  console.log('dom: run "npm run build:demo" first — skipped');
  process.exit(0);
}

const html = fs.readFileSync(path.join(ROOT, 'demo', 'index.html'), 'utf8');
const dom = new JSDOM(html, { url: 'https://preview.example/?level=spike-factory-3d' });
const { window } = dom;
const set = (k, v) => { try { Object.defineProperty(global, k, { value: v, configurable: true, writable: true }); } catch (e) { global[k] = v; } };
for (const k of ['window', 'document', 'navigator', 'HTMLElement', 'location', 'Event']) set(k, k === 'window' ? window : window[k]);
set('devicePixelRatio', 1); set('innerWidth', 1280); set('innerHeight', 720);
set('performance', { now: () => Date.now() });
set('requestAnimationFrame', () => 1);
set('addEventListener', window.addEventListener.bind(window));
set('removeEventListener', window.removeEventListener.bind(window));
set('localStorage', window.localStorage);
set('URLSearchParams', window.URLSearchParams);

// Swap the WebGL renderer for a stub: jsdom has no GL, everything else runs for real.
const code = fs.readFileSync(bundle, 'utf8');
const marker = 'var WebGLRenderer = class {';
const idx = code.indexOf(marker);
if (idx < 0) throw new Error('renderer class not found in the demo bundle');
let depth = 1;
let i = idx + marker.length;
for (; i < code.length && depth > 0; i++) {
  if (code[i] === '{') depth++;
  else if (code[i] === '}') depth--;
}
const stub = `var WebGLRenderer = class {
  constructor(){ this.domElement = document.createElement('canvas');
    this.shadowMap = { enabled:false, needsUpdate:false, type:0 }; this.info = {}; }
  setPixelRatio(){} setSize(){} render(){ this.calls = (this.calls||0)+1; } dispose(){}
};`;
new Function(code.slice(0, idx) + stub + code.slice(i))();

const app = window.__FPM__?.app;
if (!app) throw new Error('demo did not boot');
const play = [...document.querySelectorAll('.fpm-btn')].find((b) => b.textContent.includes('ПОЕХАЛИ'));
if (!play) throw new Error('start button missing');
play.click();
for (let i = 0; i < 200; i++) app.frame(performance.now() + i * 16);
if (!(app.renderer.calls > 180)) throw new Error('frame loop did not render');
if (app.view.world.meshes.size < 40) throw new Error('level was not mirrored into 3D');

app.toggleMenu();
const rows = document.querySelectorAll('.fpm-menu .fpm-row').length;
if (rows < 8) throw new Error(`settings menu incomplete (${rows} rows)`);
app.settings.set('fov', 100);
app.settings.set('depth', 6);
app.settings.set('sky', 'dusk');
app.toggleMenu();

window.dispatchEvent(new window.KeyboardEvent('keydown', { code: 'KeyW' }));
for (let i = 0; i < 180; i++) app.frame(performance.now() + 4000 + i * 16);
const kmh = Number(document.querySelector('#fpm-kmh').textContent);
if (!(kmh > 0)) throw new Error('throttle did not move the rider');
window.dispatchEvent(new window.KeyboardEvent('keydown', { code: 'KeyV' }));
if (app.view.enabled) throw new Error('V did not switch the view off');

console.log(`dom: ${app.renderer.calls} frames, ${app.view.world.meshes.size} meshes, ${rows} settings, ${kmh} km/h`);
console.log('dom: all checks passed');
process.exit(0);
