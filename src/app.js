// Shared app shell: renderer, canvas, input, HUD, settings, menu, crash card and the
// frame loop. Both the demo page and the in-game mod use it — only the engine differs.

import * as THREE from 'three';
import { FirstPersonView } from './view/first-person.js';
import { Hud } from './common/hud.js';
import { Overlay } from './common/overlay.js';
import { Settings } from './common/settings.js';

const KEYMAP = {
  KeyW: 'forward', ArrowUp: 'forward',
  KeyS: 'back', ArrowDown: 'back',
  KeyA: 'leanFwd', KeyD: 'leanBack',
  Space: 'jump', ShiftLeft: 'brake', ShiftRight: 'brake',
};

const CRASH_LINES = {
  head: 'Голова встретилась с землёй. Земля не подвинулась.',
  neck: 'Шея сказала «хватит».',
  torso: 'Туловище не прошло краш-тест.',
  flip: 'Слишком долго колесом кверху.',
  fall: 'Выпал из мира. Бывает и хуже.',
  default: 'Краш-камера. Голова не выжила.',
};

export class App {
  constructor({ engine, mode = 'demo', canvasHost = document.body, fixedFov = 74, renderer = null } = {}) {
    this.engine = engine;
    this.mode = mode;
    this.started = false;
    this.paused = false;
    this.input = { forward: false, back: false, leanFwd: false, leanBack: false, brake: false, jump: false };
    this.crashShownAt = 0;

    this.renderer = renderer || this.createRenderer();
    this.renderer.setPixelRatio(Math.min(devicePixelRatio || 1, 2));
    this.renderer.setSize(innerWidth, innerHeight);
    this.renderer.shadowMap.enabled = true;
    this.renderer.shadowMap.type = THREE.PCFSoftShadowMap;
    this.renderer.domElement.className = 'fpm-canvas';
    Object.assign(this.renderer.domElement.style, {
      position: 'fixed', inset: '0', width: '100%', height: '100%', display: 'block', zIndex: '2147482990',
    });
    canvasHost.appendChild(this.renderer.domElement);

    this.scene = new THREE.Scene();
    this.camera = new THREE.PerspectiveCamera(fixedFov, innerWidth / innerHeight, 0.05, 900);
    this.terrain = engine.terrain;
    this.view = new FirstPersonView({ scene: this.scene, camera: this.camera, renderer: this.renderer, terrain: this.terrain });

    this.hud = new Hud({ mode, onSettings: () => this.toggleMenu() });
    this.overlay = new Overlay();
    this.settings = new Settings({
      key: `hw-fpm-${mode}`,
      onChange: (k, v, all) => this.applySetting(k, v, all),
    });
    this.defineSettings();
    this.attachInput();
    this.resize = this.resize.bind(this);
    addEventListener('resize', this.resize);

    this.last = performance.now();
    this.fpsAcc = 0;
    this.fpsFrames = 0;
    this.fps = 60;
    this.debug = false;
  }

  // Swappable so the headless test can run the whole app without a GPU.
  createRenderer() {
    return new THREE.WebGLRenderer({ antialias: true, alpha: true, powerPreference: 'high-performance' });
  }

  defineSettings() {
    const s = this.settings;
    s.define({ key: 'fov', label: 'Угол обзора', min: 55, max: 110, step: 1, value: 74, hint: 'что видно в шлеме' });
    s.define({ key: 'headBob', label: 'Тряска головы', type: 'bool', value: true, hint: 'раскачка на кочках' });
    s.define({ key: 'eyeHeight', label: 'Высота глаз', min: -0.05, max: 0.25, step: 0.01, value: 0.04, hint: 'чуть выше/ниже в черепе' });
    s.define({ key: 'depth', label: 'Толщина мира', min: 1, max: 8, step: 0.2, value: 3.4, hint: 'сколько 3D в 2D-уровне' });
    s.define({ key: 'rollUp', label: 'Крен шеи', min: 0, max: 1.2, step: 0.05, value: 0.7, hint: 'наклон в поворотах' });
    s.define({ key: 'shake', label: 'Тряска ударов', min: 0, max: 2, step: 0.1, value: 1 });
    s.define({ key: 'shadows', label: 'Тени', type: 'bool', value: true });
    s.define({ key: 'fog', label: 'Туман', type: 'bool', value: true });
    s.define({ key: 'ragdollCam', label: 'Краш-камера', type: 'bool', value: true, hint: 'кувыркаться после смерти' });
    s.define({ key: 'showHud', label: 'Интерфейс', type: 'bool', value: true });
    s.define({
      key: 'sky', label: 'Небо', type: 'select', value: 'day',
      options: [{ value: 'day', label: 'День' }, { value: 'dusk', label: 'Закат' }, { value: 'overcast', label: 'Пасмурно' }],
    });
    s.define({ key: 'invertSteer', label: 'Обратный крен', type: 'bool', value: false });
    for (const key of s.keys()) this.applySetting(key, s.get(key));
  }

  applySetting(k, v, all) {
    if (k === 'showHud') { this.hud.setHudVisible(v); return; }
    if (k === 'ragdollCam' || k === 'invertSteer') { this.view.opts[k] = v; this.view.cam.opts[k] = v; return; }
    this.view.setOption(k, v);
  }

  // ------------------------------------------------------------------ input
  attachInput() {
    this.onKeyDown = (e) => {
      if (e.code === 'F2') { e.preventDefault(); this.toggleMenu(); return; }
      if (e.code === 'Escape') {
        if (this.overlay.menuVisible) this.toggleMenu(false);
        return;
      }
      if (e.code === 'KeyR' && this.started) { this.restart(); return; }
      if (e.code === 'KeyH') { const on = !this.settings.get('showHud'); this.settings.set('showHud', on); this.hud.toast(on ? 'Интерфейс включён' : 'Интерфейс скрыт'); return; }
      if (e.code === 'KeyV') { this.toggleMod(); return; }
      const a = KEYMAP[e.code];
      if (a) {
        this.input[a] = true;
        if (a === 'jump' || a === 'forward' || a === 'back') e.preventDefault();
        this.engine.setInput?.(this.input);
      }
    };
    this.onKeyUp = (e) => {
      const a = KEYMAP[e.code];
      if (a) { this.input[a] = false; this.engine.setInput?.(this.input); }
    };
    addEventListener('keydown', this.onKeyDown);
    addEventListener('keyup', this.onKeyUp);
    addEventListener('blur', () => {
      for (const k in this.input) this.input[k] = false;
      this.engine.setInput?.(this.input);
    });
  }

  toggleMod() {
    const on = !this.view.enabled;
    this.view.setEnabled(on);
    this.hud.toast(on ? 'Вид от первого лица' : 'Классический вид');
  }

  toggleMenu(force) {
    if (this.overlay.menuVisible && force !== true) {
      this.overlay.closeMenu();
      return false;
    }
    this.overlay.showMenu({
      entries: this.settings.entries(),
      onClose: () => {},
      onReset: () => this.settings.reset(),
      footer: 'Настройки сохраняются автоматически. F2 — открыть/закрыть меню.',
    });
    return true;
  }

  restart() {
    this.engine.restart?.();
    this.view.cam.reset();
    this.crashShownAt = 0;
    this.hud.toast('Заново. Шею береги.');
  }

  resize() {
    this.camera.aspect = innerWidth / innerHeight;
    this.camera.updateProjectionMatrix();
    this.renderer.setSize(innerWidth, innerHeight);
  }

  setPaused(p) { this.paused = p; }

  // ------------------------------------------------------------------ loop
  start() {
    this.started = true;
    this.overlay.close();
    this.hud.setHudVisible(this.settings.get('showHud'));
    this.hud.toast('Вид от первого лица. <b>F2</b> — настройки, <b>R</b> — заново.', 3200);
    requestAnimationFrame(this.frame);
  }

  frame = (now) => {
    const dt = Math.min(0.05, Math.max(0.001, (now - (this.last || now)) / 1000));
    this.last = now;

    this.fpsAcc += dt; this.fpsFrames++;
    if (this.fpsAcc > 0.4) { this.fps = this.fpsFrames / this.fpsAcc; this.fpsAcc = 0; this.fpsFrames = 0; }

    if (!this.paused) {
      this.engine.update(dt);
      const f = this.engine.frame();
      this.view.sync(f, dt);
      this.view.render(dt);
      this.hud.update({
        speed: f.speed,
        ride: f.levelName || f.ride || '',
        contacts: f.contacts,
        air: f.airTime,
        dead: f.crashed,
      });
      if (this.debug) {
        this.hud.setDebug(`fps ${this.fps.toFixed(0)}  x ${f.eye.x.toFixed(1)}  y ${f.eye.y.toFixed(1)}\n`
          + `bodies ${f.specs ? f.specs.length : 0}  speed ${(f.speed * 3.6).toFixed(0)} km/h  ${f.crashed ? 'dead' : (f.airTime > 0.2 ? 'air' : 'ground')}`);
      } else this.hud.setDebug('');

      if (f.crashed && this.settings.get('ragdollCam') !== false) this.maybeCrashCard(f);
      if (f.finished) this.maybeFinish(f);
    }
    requestAnimationFrame(this.frame);
  };

  maybeCrashCard(f) {
    const now = performance.now();
    if (!this.crashShownAt) {
      this.crashShownAt = now;
      this.hud.toast(CRASH_LINES[f.crashReason] || CRASH_LINES.default, 2200);
      return;
    }
    if (now - this.crashShownAt > 900 && !this.overlay.cardId) {
      this.overlay.showCrash({
        title: 'ВСМЯТКУ',
        sub: CRASH_LINES[f.crashReason] || CRASH_LINES.default,
        stats: [
          `проехал ${Math.round(Math.max(0, f.progress || 0) * 100)}% трассы`,
          `рестарт: <kbd>R</kbd>`,
        ],
        onRestart: () => this.restart(),
        onMenu: () => this.toggleMenu(),
      });
      this.overlay.cardId = 'crash';
    }
  }

  maybeFinish(f) {
    if (this.finishedShown) return;
    this.finishedShown = true;
    this.overlay.showCard({
      kicker: 'ФИНИШ',
      title: 'ДОЕХАЛ <em>ЖИВЫМ</em>',
      sub: 'Для Happy Wheels это почти оскорбительно. Следующий уровень ждёт.',
      actions: [
        { label: 'ЕЩЁ РАЗ', onClick: () => { this.restart(); this.finishedShown = false; } },
        { label: 'МЕНЮ', style: 'ghost', onClick: () => { this.overlay.close(); this.toggleMenu(); this.finishedShown = false; } },
      ],
    });
  }

  dispose() {
    removeEventListener('keydown', this.onKeyDown);
    removeEventListener('keyup', this.onKeyUp);
    removeEventListener('resize', this.resize);
    this.view.dispose();
    this.renderer.dispose();
    this.hud.root.remove();
  }
}
