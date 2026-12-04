// Entry point inside Happy Wheels (JHWML / window.HWMod).
//
// Behaviour:
//   * on 'session' (a real level) it turns the 3D first-person view on;
//   * on 'tick' (after the game draws) it reads the live Box2D world and renders 3D;
//   * on 'menu' / 'death' / 'finish' it falls back to the game's own camera so the user
//     never loses the game's UI or the replay camera;
//   * V toggles the mod, F2 opens its settings, R restarts the level through the game.
//
// It never steps the world, never adds bodies and never touches the game's camera object.

import * as THREE from 'three';
import { FirstPersonView } from '../view/first-person.js';
import { LiveRider, safe } from './live.js';
import { Hud } from '../common/hud.js';
import { Overlay } from '../common/overlay.js';
import { Settings } from '../common/settings.js';

const MOD_ID = 'happy-wheels-first-person';

export function boot() {
  const hw = window.HWMod;
  if (!hw) {
    console.warn(`[${MOD_ID}] window.HWMod is missing: run a current JHWML launcher.`);
    return null;
  }

  const settings = new Settings({
    key: `hw-${MOD_ID}`,
    onChange: (k, v) => apply(k, v),
  });
  settings.define({ key: 'enabled', label: 'Мод включён', type: 'bool', value: true, hint: 'V — быстрый тумблер' });
  settings.define({ key: 'autoStart', label: 'Включать в уровне', type: 'bool', value: true, hint: 'выключать в меню' });
  settings.define({ key: 'fov', label: 'Угол обзора', min: 55, max: 110, step: 1, value: 74 });
  settings.define({ key: 'headBob', label: 'Тряска головы', type: 'bool', value: true });
  settings.define({ key: 'eyeOffset', label: 'Высота глаз', min: -0.2, max: 1.2, step: 0.02, value: 0.35, hint: 'над точкой камеры игры' });
  settings.define({ key: 'depth', label: 'Толщина мира', min: 1, max: 8, step: 0.2, value: 3.4, hint: 'экструзия Box2D' });
  settings.define({ key: 'rollUp', label: 'Крен шеи', min: 0, max: 1.2, step: 0.05, value: 0.7 });
  settings.define({ key: 'shake', label: 'Тряска ударов', min: 0, max: 2, step: 0.1, value: 1 });
  settings.define({ key: 'shadows', label: 'Тени', type: 'bool', value: true });
  settings.define({ key: 'fog', label: 'Туман', type: 'bool', value: true });
  settings.define({ key: 'sky', label: 'Небо', type: 'select', value: 'day', options: [
    { value: 'day', label: 'День' }, { value: 'dusk', label: 'Закат' }, { value: 'overcast', label: 'Пасмурно' },
  ] });
  settings.define({ key: 'hideSprite', label: 'Прятать 2D-райдера', type: 'bool', value: true, hint: 'виден мир, не спрайт' });
  settings.define({ key: 'showHud', label: 'Интерфейс мода', type: 'bool', value: true });
  settings.define({ key: 'debug', label: 'Отладка', type: 'bool', value: false });

  // ---------------------------------------------------------------- renderer
  const renderer = new THREE.WebGLRenderer({ antialias: true, alpha: true, powerPreference: 'high-performance' });
  renderer.setPixelRatio(Math.min(devicePixelRatio || 1, 2));
  renderer.setSize(innerWidth, innerHeight);
  renderer.shadowMap.enabled = true;
  renderer.shadowMap.type = THREE.PCFSoftShadowMap;
  const canvas = renderer.domElement;
  Object.assign(canvas.style, {
    position: 'fixed', inset: '0', width: '100%', height: '100%',
    display: 'none', zIndex: '2147482990', pointerEvents: 'none',
  });
  canvas.id = 'fpm-canvas';
  document.body.appendChild(canvas);

  const scene = new THREE.Scene();
  const camera = new THREE.PerspectiveCamera(settings.get('fov'), innerWidth / innerHeight, 0.05, 900);

  // In game the floor comes from the level fixtures; the height field only keeps the
  // camera above the lowest surface it knows about.
  const terrain = {
    floorY: 0,
    height(x) { return this.floorY; },
    slope() { return [0, 0]; },
  };

  const view = new FirstPersonView({ scene, camera, renderer, terrain });
  const rider = new LiveRider(hw);
  const hud = new Hud({ mode: 'ingame', onSettings: () => openMenu() });
  const overlay = new Overlay();

  let active = false;
  let session = null;
  let lastSessionKey = null;
  let crashCardShown = false;
  let spriteHidden = [];
  let frameCount = 0;
  let fps = 60;
  let fpsAcc = 0;
  let fpsFrames = 0;
  let lastTime = performance.now();
  let finished = false;
  let deathHandBack = 0;

  hud.root.style.display = 'none';

  function apply(k, v) {
    if (k === 'enabled') {
      if (v) { if (session) setActive(true); }
      else setActive(false);
      return;
    }
    if (k === 'showHud') { hud.setHudVisible(v); hud.root.style.display = v ? '' : 'none'; return; }
    if (k === 'eyeOffset' || k === 'autoStart' || k === 'hideSprite' || k === 'debug') return;
    view.setOption(k, v);
  }
  for (const key of settings.keys()) if (key !== 'enabled' && key !== 'showHud') apply(key, settings.get(key));

  // ---------------------------------------------------------------- activation
  function getGameCanvas() {
    // never grab our own canvas: the game's canvas is every other one
    const all = document.querySelectorAll('canvas');
    for (const c of all) if (c !== canvas) return c;
    return null;
  }

  // Happy Wheels draws its pause/death UI into the same canvas as the level, so the mod
  // hands the screen back whenever the player needs the game's own UI.
  function handBackToGame(reason) {
    if (!active) return;
    setActive(false);
    hud.toast(reason || 'Игровой экран. <b>V</b> — вернуть 3D.', 3200);
    setTimeout(() => { if (!active && settings.get('enabled') && session) hud.toast('3D вернётся после рестарта уровня.', 2600); }, 3200);
  }

  function setActive(on) {
    if (on === active) return;
    active = on;
    if (on) {
      canvas.style.display = 'block';
      hud.root.style.display = settings.get('showHud') ? '' : 'none';
      view.setEnabled(true);
      terrain.floorY = 0;
      hideGameCanvas(true);
      hud.toast('3D от первого лица. <b>V</b> — классический вид, <b>F2</b> — настройки.', 3200);
    } else {
      canvas.style.display = 'none';
      view.setEnabled(false);
      hideGameCanvas(false);
      hud.root.style.display = 'none';
      overlay.close();
    }
  }

  // The game keeps drawing its own (2D) frame underneath. We hide it instead of letting
  // it flash through, and restore it the moment the mod is off or unloaded.
  function hideGameCanvas(hide) {
    const gameCanvas = getGameCanvas();
    if (!gameCanvas) return;
    if (hide) {
      gameCanvas.dataset.fpmPrevVisibility = gameCanvas.style.visibility || '';
      gameCanvas.style.visibility = 'hidden';
    } else {
      gameCanvas.style.visibility = gameCanvas.dataset.fpmPrevVisibility || '';
    }
  }

  function hideRiderSprites(hide) {
    if (!settings.get('hideSprite')) return;
    if (hide) {
      const stage = safe(() => hw.pixi()?.raw?.stage, null);
      if (!stage) return;
      spriteHidden = [];
      stage.children?.forEach?.((child) => {
        if (child && child.visible !== false) {
          spriteHidden.push(child);
          child.visible = false;
        }
      });
    } else {
      for (const c of spriteHidden) c.visible = true;
      spriteHidden = [];
    }
  }

  // ---------------------------------------------------------------- menu
  function openMenu() {
    if (overlay.menuVisible) { overlay.closeMenu(); return; }
    overlay.showMenu({
      entries: settings.entries(),
      onClose: () => {},
      onReset: () => settings.reset(),
      footer: `HWMod ${safe(() => hw.version, '?')} · игра ${safe(() => hw.game, '?')} · `
        + 'мод не трогает физику: он только рисует 3D по телам Box2D',
    });
  }

  // ---------------------------------------------------------------- events
  hw.on('menu', () => {
    session = null;
    crashCardShown = false;
    finished = false;
    overlay.close();
    resetRider();
    if (settings.get('autoStart')) setActive(false);
  });

  hw.on('session', (s) => {
    session = s;
    crashCardShown = false;
    finished = false;
    overlay.close();
    resetRider();
    lastSessionKey = null;
    if (settings.get('enabled') && settings.get('autoStart')) setActive(true);
    else if (settings.get('enabled') && active) setActive(true);
  });

  hw.on('character', () => {
    resetRider();
  });

  hw.on('restart', () => {
    crashCardShown = false;
    finished = false;
    clearTimeout(deathHandBack);
    overlay.close();
    resetRider();
    if (settings.get('enabled') && settings.get('autoStart')) setActive(true);
    hud.toast('Рестарт. Погнали.');
  });

  hw.on('death', () => {
    if (!active) return;
    crashCardShown = false;
    hud.toast('Всмятку. Краш-камера ещё немного, потом отдам экран игре.', 2400);
    clearTimeout(deathHandBack);
    deathHandBack = setTimeout(() => { if (active) handBackToGame('Экран смерти — за игрой. <b>V</b> — снова 3D.'); }, 6000);
  });

  hw.on('finish', () => {
    if (!active || finished) return;
    finished = true;
    overlay.showCard({
      kicker: 'ФИНИШ',
      title: 'ДОЕХАЛ <em>ЖИВЫМ</em>',
      sub: 'Вид от первого лица довёл тебя до конца. В Happy Wheels это редкость.',
      actions: [
        { label: 'ПРОДОЛЖИТЬ', onClick: () => { overlay.close(); setActive(true); } },
        { label: 'КЛАССИЧЕСКИЙ ВИД', style: 'ghost', onClick: () => { overlay.close(); setActive(false); } },
      ],
    });
  });

  function resetRider() {
    rider.lastX = 0;
    rider.lastY = 0;
    rider.speed = 0;
    rider.lean = 0;
    rider.dead = false;
    rider.specCache.clear();
  }

  // ---------------------------------------------------------------- tick
  let lastTick = 0;
  hw.on('tick', (info) => {
    const now = performance.now();
    const dt = Math.min(0.05, (now - (lastTick || now)) / 1000) || 1 / 60;
    lastTick = now;
    if (!active) return;

    const s = info?.session || session || hw.session();
    if (!s) return;
    session = s;

    fpsAcc += dt; fpsFrames++;
    if (fpsAcc > 0.4) { fps = fpsFrames / fpsAcc; fpsAcc = 0; fpsFrames = 0; }

    const character = safe(() => s.character, null);
    const world = safe(() => s.m_world, null) || safe(() => hw.world(), null);

    const eye = rider.read(s, dt);

    // A session usually lives at a different scale than 3D world units (the game works in
    // metres, so this is 1:1 — but expose it for odd levels).
    const specs = rider.specs(world);

    // Keep the floor sane: the lowest static fixture under the camera.
    let floor = Infinity;
    for (const sp of specs) {
      if (!sp.static) continue;
      if (sp.type === 'poly') {
        const c = Math.cos(sp.angle || 0), sn = Math.sin(sp.angle || 0);
        for (let i = 0; i < sp.verts.length; i++) {
          const a = sp.verts[i];
          const b = sp.verts[(i + 1) % sp.verts.length];
          const ax = sp.pos.x + a.x * c - a.y * sn;
          const ay = sp.pos.y + a.x * sn + a.y * c;
          const bx = sp.pos.x + b.x * c - b.y * sn;
          const by = sp.pos.y + b.x * sn + b.y * c;
          if ((ax - eye.x) * (bx - eye.x) > 0) continue;
          const t = (eye.x - ax) / (bx - ax || 1e-6);
          const y = ay + (by - ay) * t;
          if (y <= eye.y && y < floor) floor = y;
        }
      }
    }
    if (Number.isFinite(floor)) terrain.floorY = floor;

    const dead = !!safe(() => character?.dead, false);
    view.sync({
      specs,
      eye: { ...eye, y: eye.y + (settings.get('eyeOffset') || 0) },
      speed: rider.speed,
      crashed: dead,
      airTime: rider.air,
      contacts: rider.contacts,
      trees: null,
      rocks: null,
      groundY: Number.isFinite(floor) ? floor : 0,
      showProxy: false,
    }, dt);

    camera.aspect = innerWidth / innerHeight;
    camera.updateProjectionMatrix();
    view.render(dt);

    hud.update({
      speed: rider.speed,
      ride: character ? 'rider' : 'level',
      contacts: rider.contacts,
      air: rider.air,
      dead,
    });
    if (settings.get('debug')) {
      hud.setDebug(`fps ${fps.toFixed(0)}  bodies ${specs.length}\n`
        + `eye ${eye.x.toFixed(1)} ${eye.y.toFixed(2)}  v ${(rider.speed * 3.6).toFixed(0)} km/h  ${dead ? 'dead' : 'alive'}`);
    } else hud.setDebug('');

    // crash card, once the ragdoll has had a moment
    if (dead && !crashCardShown) {
      crashCardShown = true;
      setTimeout(() => {
        if (!active || !crashCardShown) return;
        overlay.showCrash({
          title: 'ВСМЯТКУ',
          sub: 'Камера пережила райдера. Ненадолго.',
          stats: ['<kbd>R</kbd> — рестарт уровня', '<kbd>V</kbd> — классический вид'],
          onRestart: () => { overlay.close(); clearTimeout(deathHandBack); restartLevel(); },
          onMenu: () => { overlay.close(); handBackToGame('Игровой экран. <b>V</b> — снова 3D.'); },
        });
      }, 1000);
    }
    frameCount++;
  });

  function restartLevel() {
    // Use the game's own restart if it exposes it; otherwise ask the SDK for a reload.
    const done = safe(() => {
      const s = hw.session();
      const c = hw.controller();
      if (c?.sessionController?.restartLevel) { c.sessionController.restartLevel(); return true; }
      if (s?.restart) { s.restart(); return true; }
      return false;
    }, false);
    if (!done) hud.toast('Рестарт: <b>Esc</b> → Restart (мод не нашёл кнопку в этой версии).', 5000);
    resetRider();
  }

  // ---------------------------------------------------------------- keys
  const onKeyDown = (e) => {
    if (e.code === 'F2') { e.preventDefault(); openMenu(); return; }
    if (e.code === 'Escape') {
      if (overlay.menuVisible) { overlay.closeMenu(); return; }
      // the game's own pause menu lives in its canvas: give it back
      if (active) { handBackToGame('Пауза — экран у игры. <b>V</b> — снова 3D.'); }
      return;
    }
    if (e.code === 'KeyV') {
      const on = !active;
      clearTimeout(deathHandBack);
      settings.set('enabled', on); // apply() flips the view
      return;
    }
    if (e.code === 'KeyH') { settings.set('showHud', !settings.get('showHud')); return; }
    if (e.code === 'KeyR' && active && session) { restartLevel(); }
  };
  addEventListener('keydown', onKeyDown, true);

  const onResize = () => {
    renderer.setSize(innerWidth, innerHeight);
    camera.aspect = innerWidth / innerHeight;
    camera.updateProjectionMatrix();
  };
  addEventListener('resize', onResize);

  // ---------------------------------------------------------------- cleanup
  hw.__fpmDispose = () => {
    clearTimeout(deathHandBack);
    removeEventListener('keydown', onKeyDown, true);
    removeEventListener('resize', onResize);
    hideGameCanvas(false);
    hideRiderSprites(false);
    view.dispose();
    renderer.dispose();
    canvas.remove();
    hud.root.remove();
    overlay.close();
    overlay.closeMenu();
  };

  hw.log(`[${MOD_ID}] ready on game ${safe(() => hw.game, '?')}; press F2 for settings`);
  window.__FPM_LIVE__ = { hw, view, rider, settings, hud, overlay, setActive, isActive: () => active };
  return window.__FPM_LIVE__;
}

// Auto-boot when the SDK is already there (the loader injects it before mod scripts).
if (window.HWMod) {
  boot();
} else {
  addEventListener('hwmod:ready', () => boot(), { once: true });
}
