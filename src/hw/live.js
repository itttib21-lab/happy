// The in-game path: drive the 3D view from the live Happy Wheels world.
//
// This file never steps physics and never writes to the game world. It only reads:
//   - the rider's camera focus      (eye position)
//   - the rider body angle          (roll)
//   - the Box2D static/dynamic bodies (level geometry -> 3D meshes)
//   - the player's input, for lean and speed
//
// Everything is wrapped in try/catch: Happy Wheels is obfuscated and a game update can
// rename things. When a probe fails the mod degrades (no roll of the bike, fewer bodies)
// instead of throwing into the game's frame loop.

import { specsFromBody, bodiesOf, getPos, getAngle, isStatic } from './body-source.js';

const MAX_SPECS = 1400;

function safe(fn, fallback) {
  try {
    const v = fn();
    return v === undefined || v === null ? fallback : v;
  } catch (e) {
    return fallback;
  }
}

export class LiveRider {
  constructor(hw) {
    this.hw = hw;
    this.lastX = 0;
    this.lastY = 0;
    this.speed = 0;
    this.lean = 0;
    this.pitch = 0;
    this.dead = false;
    this.air = 0;
    this.contacts = 0;
    this.eye = { x: 0, y: 0, angle: 0, torsoAngle: 0, lean: 0, pitch: 0, speed: 0, air: 0, dead: false };
    this.specCache = new Map();
    this.now = 0;
  }

  // Called on every game render tick. `session` is the live session object.
  read(session, dt) {
    this.now += dt;
    const character = session?.character || session?.m_character || null;
    const focus = safe(() => character?.cameraFocus, null);

    let x = this.eye.x;
    let y = this.eye.y;
    if (focus) {
      const c = safe(() => focus.GetWorldCenter?.(), null) || safe(() => focus.GetPosition?.(), null);
      if (c && typeof c.x === 'number') { x = c.x; y = c.y; }
    }
    // Fallback: the character's own body, or its sprite position.
    if (!focus || (x === undefined)) {
      const p = safe(() => session?.m_world?.GetBodyList?.(), null);
      if (p) { const bp = getPos(p); x = bp.x; y = bp.y; }
    }

    const vx = (x - this.lastX) / Math.max(dt, 1e-3);
    const vy = (y - this.lastY) / Math.max(dt, 1e-3);
    this.speed += (Math.hypot(vx, vy) - this.speed) * Math.min(1, dt * 8);
    this.lastX = x;
    this.lastY = y;

    // Angle of the rider body (Box2D angle) drives the camera roll.
    let angle = 0;
    if (focus) angle = safe(() => getAngle(focus), 0);
    // Box2D angles wrap; fold to [-pi, pi] so the roll does not snap.
    angle = Math.atan2(Math.sin(angle), Math.cos(angle));
    this.lean += (Math.max(-1.1, Math.min(1.1, angle)) - this.lean) * Math.min(1, dt * 8);

    const dead = !!safe(() => character?.dead || character?.isDead, false);
    if (dead && !this.dead) this.deathAt = this.now;
    this.dead = dead;

    // A rider that keeps going up is airborne; contact is inferred from the vertical
    // motion when the game does not expose it.
    const air = Math.abs(vy) > 3 && Math.abs(vx) < 2 ? 1 : Math.max(0, this.air - dt);
    this.air = safe(() => (character?.inAir ? 1 : 0), air);
    this.contacts = this.air > 0.05 ? 0 : 1;

    // The eye sits a little above the reported focus, because the focus is usually the
    // rider's chest/seat. Clamped: a 3D camera should not float.
    const eyeHeight = safe(() => character?.eyeOffset, 0.42);
    Object.assign(this.eye, {
      x, y: y + (Number.isFinite(eyeHeight) ? 0 : 0.42),
      angle, torsoAngle: 0,
      lean: this.lean,
      pitch: Math.max(-0.6, Math.min(0.6, this.lean * 0.4)),
      speed: this.speed,
      air: this.air,
      dead: this.dead,
    });
    return this.eye;
  }

  // Box2D world -> fixture specs, cached per body so the renderer's diffing stays cheap.
  specs(world) {
    const bodies = safe(() => bodiesOf(world), []);
    const out = [];
    let count = 0;
    for (const b of bodies) {
      if (count >= MAX_SPECS) break;
      if (safe(() => b.IsActive?.(), true) === false) continue;
      const cacheKey = b;
      let entry = this.specCache.get(cacheKey);
      const pos = safe(() => getPos(b), null);
      const angle = safe(() => getAngle(b), 0);
      const stat = safe(() => isStatic(b), false);
      if (!entry) {
        const raw = safe(() => specsFromBody(b), []);
        entry = raw.filter((s) => s.type === 'circle' || (s.verts && s.verts.length >= 3));
        entry.forEach((s) => {
          if (s.type === 'poly' && s.verts.length > 8) s.verts = convexHull(s.verts);
          s.static = stat;
          s.style = guessStyle(s);
          s.cache = b;
        });
        this.specCache.set(cacheKey, entry);
      }
      for (const s of entry) {
        // live transform, so anything that moves in game moves in 3D
        s.pos = pos || s.pos;
        s.angle = angle;
        s.hidden = false;
        out.push(s);
        count++;
      }
    }
    // forget bodies the game destroyed (box2d reuses memory, so keys can repeat)
    if (this.specCache.size > 3000) this.specCache.clear();
    return out;
  }
}

// A Box2D polygon fixture is already convex; this only guards against odd shapes.
function convexHull(points) {
  const pts = points.slice().sort((a, b) => (a.x === b.x ? a.y - b.y : a.x - b.x));
  const cross = (o, a, b) => (a.x - o.x) * (b.y - o.y) - (a.y - o.y) * (b.x - o.x);
  const lower = [];
  for (const p of pts) {
    while (lower.length >= 2 && cross(lower[lower.length - 2], lower[lower.length - 1], p) <= 0) lower.pop();
    lower.push(p);
  }
  const upper = [];
  for (let i = pts.length - 1; i >= 0; i--) {
    const p = pts[i];
    while (upper.length >= 2 && cross(upper[upper.length - 2], upper[upper.length - 1], p) <= 0) upper.pop();
    upper.push(p);
  }
  upper.pop();
  lower.pop();
  return lower.concat(upper);
}

function guessStyle(spec) {
  if (spec.type === 'circle') return spec.radius > 0.6 ? 'ball' : 'hazard';
  if (spec.verts.length === 3) return 'spike';
  const ys = spec.verts.map((v) => Math.abs(v.y));
  const xs = spec.verts.map((v) => Math.abs(v.x));
  if (Math.max(...ys) > Math.max(...xs) * 1.8) return 'metal';
  return 'wood';
}

export { safe, convexHull };
