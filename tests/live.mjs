// In-game path test: boots the real built mod bundle against a fake HWMod + fake Box2D
// world, confirms it mirrors bodies, hides the 2D canvas, and never steps the physics.
// Requires jsdom (dev dependency).
import { JSDOM } from 'jsdom';
import fs from 'node:fs';
import path from 'node:path';
const dom = new JSDOM('<!doctype html><html><head></head><body><canvas id="game"></canvas></body></html>', { url: 'https://preview.example/' });
const { window } = dom;
const set = (k, v) => { try { Object.defineProperty(global, k, { value: v, configurable: true, writable: true }); } catch (e) { global[k] = v; } };
for (const k of ['window','document','navigator','HTMLElement','location','Event']) set(k, k === 'window' ? window : window[k]);
set('devicePixelRatio', 1); set('innerWidth', 1280); set('innerHeight', 720);
set('performance', { now: () => Date.now() });
set('requestAnimationFrame', () => 1);
set('addEventListener', window.addEventListener.bind(window));
set('removeEventListener', window.removeEventListener.bind(window));
set('localStorage', window.localStorage);
set('KeyboardEvent', window.KeyboardEvent);
set('setTimeout', setTimeout);
set('console', console);

// ---- fake Pixi / Box2D / HWMod -------------------------------------------------
class Vec { constructor(x, y) { this.x = x; this.y = y; } }
class Q { constructor(a) { this.angle = a; } }
class Body {
  constructor(kind, x, y, verts) { this.kind = kind; this.x = x; this.y = y; this.verts = verts; this.next = null; this.shapeCache = null; }
  GetPosition() { return new Vec(this.x, this.y); }
  GetAngle() { return this.angle || 0; }
  GetType() { return this.kind === 'static' ? 0 : 2; }
  IsActive() { return true; }
  GetFixtureList() {
    if (!this.fixture) {
      const self = this;
      this.fixture = {
        m_next: null,
        GetShape() {
          return {
            m_type: self.verts ? 2 : 1,
            m_radius: 0.5,
            m_vertexCount: self.verts ? self.verts.length : 0,
            m_vertices: self.verts || [],
          };
        },
        GetNext() { return null; },
      };
    }
    return this.fixture;
  }
}
const ground = new Body('static', 0, 0, [new Vec(-60, 0), new Vec(120, 0), new Vec(120, -2), new Vec(-60, -2)]);
const box = new Body('static', 10, 2, [new Vec(-1, -1), new Vec(1, -1), new Vec(1, 1), new Vec(-1, 1)]);
let head = ground; ground.next = box; box.next = null;
const world = { m_bodyList: head, Step() { throw new Error('mod must never step the world'); } };

const focus = { GetWorldCenter: () => new Vec(3.0, 1.4), GetAngle: () => 0.2 };
const character = { cameraFocus: focus, dead: false };
const session = { character, m_world: world, iteration: 1 };
const listeners = {};
const hw = {
  version: '1.0.0', game: '1.99.3', mods: [],
  on(ev, fn) { (listeners[ev] = listeners[ev] || []).push(fn); },
  off() {},
  session: () => session,
  character: () => character,
  world: () => world,
  pixi: () => ({ raw: { stage: { children: [] } } }),
  log() {},
};
window.HWMod = hw;

// jsdom has no WebGL: replace three's WebGLRenderer through the module graph is not
// possible from here, so stub the canvas context enough for three to construct.
window.HTMLCanvasElement.prototype.getContext = () => null;
global.HTMLCanvasElement = window.HTMLCanvasElement;

// require the built bundle (IIFE) inside the jsdom-ish globals
const ROOT = path.resolve(import.meta.dirname, '..');
const MOD = path.join(ROOT, 'mods', 'happy-wheels-first-person', 'web', 'main.js');
if (!fs.existsSync(MOD)) {
  console.log('live: build the mod first (npm run build) — skipped');
  process.exit(0);
}
const code = fs.readFileSync(MOD, 'utf8');

// jsdom has no WebGL, so the WebGLRenderer construction is expected to fail. We assert
// that everything up to that point ran (SDK check, settings, listener wiring) and that the
// failure is the known WebGL one, not our code.
// three's real renderer needs WebGL. Replace the class in the bundle with a stub so the
// entire mod boot () runs for real: settings, events, tick handler, camera, level mirror.
const stubRenderer = `class {
  constructor(){ this.domElement = document.createElement('canvas');
    this.shadowMap = { enabled:false, needsUpdate:false, type:0 }; this.info = {}; }
  setPixelRatio(){} setSize(){} render(){ this.calls = (this.calls||0)+1; } dispose(){}
}`;
const needle = /var WebGLRenderer = class \{$/m;
const idx = code.search(needle);
if (idx < 0) throw new Error('WebGLRenderer class not found in bundle');
const start = idx + 'var WebGLRenderer = class {'.length;
// find the matching closing brace of the class by scanning
let depth = 1, i = start;
for (; i < code.length && depth > 0; i++) {
  const ch = code[i];
  if (ch === '{') depth++;
  else if (ch === '}') depth--;
}
const patchedCode = code.slice(0, idx) + 'var WebGLRenderer = ' + stubRenderer + ';' + code.slice(i);
let error = null;
try { new Function(patchedCode)(); } catch (e) { error = e; }
console.log('boot error:', error ? error.message : 'none');
if (error && !/WebGL|getContext/i.test(error.message)) throw error;
const events = Object.keys(listeners);
console.log('subscribed events:', events.join(', ') || 'none');
if (error) throw error;
for (const ev of ['session', 'tick', 'death', 'finish', 'menu']) {
  if (!events.includes(ev)) throw new Error('missing event: ' + ev);
}
// play a session: emit session then drive ticks
const live = window.__FPM_LIVE__;
if (!live) throw new Error('mod did not expose its state');
for (const fn of listeners.session || []) fn(session);
if (!live.isActive()) throw new Error('mod did not activate on session');
let calls = 0;
for (let i = 0; i < 90; i++) {
  focus.GetWorldCenter = () => new Vec(3 + i * 0.08, 1.4 + Math.sin(i / 10) * 0.2);
  for (const fn of listeners.tick || []) fn({ session, character, world });
  calls++;
}
const canvas = document.getElementById('fpm-canvas');
if (!canvas) throw new Error('3D canvas missing');
if (canvas.style.display !== 'block') throw new Error('3D canvas not shown');
const game = document.getElementById('game');
if (game.style.visibility !== 'hidden') throw new Error('game canvas not hidden while mod is on');
if (!live.view.world.meshes.size) throw new Error('level was not mirrored from Box2D bodies');
console.log('mirrored fixtures:', live.view.world.meshes.size, '| ticks:', calls, '| km/h readout:', document.querySelector('#fpm-kmh').textContent);
// toggle off restores the game
window.dispatchEvent(new KeyboardEvent('keydown', { code: 'KeyV' }));
if (live.isActive()) throw new Error('V did not switch the mod off');
if (game.style.visibility === 'hidden') throw new Error('game canvas not restored');
// death path: the crash camera runs, then the screen goes back to the game
window.dispatchEvent(new KeyboardEvent('keydown', { code: 'KeyV' }));
if (!live.isActive()) throw new Error('V did not switch the mod back on');
character.dead = true;
for (const fn of listeners.death || []) fn(character);
for (const fn of listeners.tick || []) fn({ session, character, world });
if (!live.isActive()) throw new Error('mod left the 3D view too early after death');
await new Promise((r) => setTimeout(r, 6500));
if (live.isActive()) throw new Error('mod did not hand the screen back after the death cam');
if (game.style.visibility === 'hidden') throw new Error('game canvas still hidden after death');
// restart brings it back
character.dead = false;
for (const fn of listeners.restart || []) fn(session);
for (const fn of listeners.tick || []) fn({ session, character, world });
if (!live.isActive()) throw new Error('mod did not come back after restart');
// Escape hands the screen back for the game's pause menu
window.dispatchEvent(new KeyboardEvent('keydown', { code: 'Escape' }));
if (live.isActive()) throw new Error('Escape did not hand the screen back');
console.log('death/restart/pause handoff: ok');
console.log('live test done');
