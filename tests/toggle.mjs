// Regression guard for settings-driven activation: 'enabled' toggles must actually
// switch the 3D view on and off from the menu, not only from the V key.
import { JSDOM } from 'jsdom';
import fs from 'node:fs';
import path from 'node:path';

const ROOT = path.resolve(import.meta.dirname, '..');
const MOD = path.join(ROOT, 'mods', 'happy-wheels-first-person', 'web', 'main.js');
if (!fs.existsSync(MOD)) { console.log('toggle: build the mod first — skipped'); process.exit(0); }

const dom = new JSDOM('<!doctype html><html><head></head><body><canvas id="game"></canvas></body></html>', { url: 'https://preview.example/' });
const { window } = dom;
const set = (k, v) => { try { Object.defineProperty(global, k, { value: v, configurable: true, writable: true }); } catch (e) { global[k] = v; } };
for (const k of ['window', 'document', 'navigator', 'HTMLElement', 'location', 'Event']) set(k, k === 'window' ? window : window[k]);
set('devicePixelRatio', 1); set('innerWidth', 1280); set('innerHeight', 720);
set('performance', { now: () => Date.now() });
set('requestAnimationFrame', () => 1);
set('addEventListener', window.addEventListener.bind(window));
set('removeEventListener', window.removeEventListener.bind(window));
set('localStorage', window.localStorage);
set('KeyboardEvent', window.KeyboardEvent);

const listeners = {};
const session = {
  character: { cameraFocus: { GetWorldCenter: () => ({ x: 1, y: 1.2 }), GetAngle: () => 0 }, dead: false },
  m_world: { m_bodyList: null },
};
window.HWMod = {
  version: '1.0.0', game: '1.99.3', mods: [],
  on(e, fn) { (listeners[e] = listeners[e] || []).push(fn); },
  off() {}, log() {},
  session: () => session, character: () => session.character, world: () => session.m_world,
  pixi: () => null,
};

const code = fs.readFileSync(MOD, 'utf8');
const marker = 'var WebGLRenderer = class {';
const idx = code.indexOf(marker);
let depth = 1, i = idx + marker.length;
for (; i < code.length && depth > 0; i++) { if (code[i] === '{') depth++; else if (code[i] === '}') depth--; }
const stub = `var WebGLRenderer = class { constructor(){ this.domElement = document.createElement('canvas');
  this.shadowMap = { enabled:false, needsUpdate:false, type:0 }; this.info = {}; }
  setPixelRatio(){} setSize(){} render(){} dispose(){} };`;
new Function(code.slice(0, idx) + stub + code.slice(i))();

const live = window.__FPM_LIVE__;
if (!live) throw new Error('mod did not boot');
for (const fn of listeners.session || []) fn(session);
if (!live.isActive()) throw new Error('mod did not start on a session');

// menu toggle: turning the mod off in settings must switch the view off
live.settings.set('enabled', false);
if (live.isActive()) throw new Error('settings toggle off did not disable the mod');
live.settings.set('enabled', true);
if (!live.isActive()) throw new Error('settings toggle on did not re-enable the mod');

// V key round trip
window.dispatchEvent(new KeyboardEvent('keydown', { code: 'KeyV' }));
if (live.isActive()) throw new Error('V did not disable');
window.dispatchEvent(new KeyboardEvent('keydown', { code: 'KeyV' }));
if (!live.isActive()) throw new Error('V did not re-enable');

console.log('toggle: all checks passed');
process.exit(0);
