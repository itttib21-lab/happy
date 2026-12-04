// The mod's "ride" engine for its built-in levels.
//
// It mirrors what the game does each frame: advance the rider, read the eye point, and
// hand the 3D view a flat list of Box2D-style fixture specs. Inside Happy Wheels the same
// view is fed by the live game world instead (see engine-live.js), so both paths share
// every line of rendering code.

import { World, makeBox } from '../demo/physics.js';
import { Rider } from '../demo/rider.js';
import { levelById } from './levels.js';
import { FixtureTerrain } from './heights.js';

const input = { forward: false, back: false, leanFwd: false, leanBack: false, brake: false, jump: false };

export class RideEngine {
  constructor({ levelId = 'happy-green-hills-3d', kind = 'bicycle' } = {}) {
    this.level = levelById(levelId);
    this.terrain = new FixtureTerrain(this.level);
    this.world = new World(this.terrain);
    this.rider = new Rider(this.world, this.level.startX, kind);
    this.placeAtStart();
    this.time = 0;
    this.finishCooldown = 0;
    this.finished = false;

    // decorative scatter for the 3D view (trees on the hillsides)
    this.trees = [];
    this.rocks = [];
    for (let i = 0; i < 240; i++) {
      const x = -60 + i * 1.3;
      const side = i % 2 ? 1 : -1;
      this.trees.push({
        x,
        z: side * (7 + (i % 6) * 5 + Math.sin(i * 2.7) * 2),
        h: 2.0 + ((i * 29) % 100) / 38,
        kind: i % 3 === 0 ? 'pine' : 'bush',
      });
    }
    for (let i = 0; i < 90; i++) {
      this.rocks.push({
        x: -60 + i * 3.1 + Math.cos(i) * 1.4,
        z: (i % 2 ? 1 : -1) * (6 + (i % 5) * 4),
        r: 0.3 + ((i * 17) % 10) / 20,
      });
    }
    this.specs = [];
    this.refreshSpecs();
    this.spawnCrates();
  }

  // A handful of dynamic bodies near the start: they prove the mirror reads live bodies
  // (the game has crates, mines and barrels all over its levels).
  spawnCrates() {
    this.crates = [];
    for (let i = 0; i < 4; i++) {
      const x = this.level.startX + 7 + i * 0.95;
      const y = this.terrain.height(x) + 0.5 + i * 0.02;
      const b = makeBox({ x, y, hx: 0.32, hy: 0.32, mass: 2.4, tag: 'crate', friction: 0.6 });
      this.world.add(b);
      this.crates.push(b);
      this.specs.push({
        type: 'poly',
        verts: [{ x: -0.32, y: -0.32 }, { x: 0.32, y: -0.32 }, { x: 0.32, y: 0.32 }, { x: -0.32, y: 0.32 }],
        pos: { x, y },
        angle: 0,
        static: false,
        style: 'crate',
        body: b,
      });
    }
  }

  // Lift the whole rig so the wheels sit on the level's start platform.
  placeAtStart() {
    const r = this.rider;
    const ground = this.terrain.height(this.level.startX);
    const lowest = Math.min(r.rear.pos.y, r.front.pos.y);
    const dy = ground + this.level.startY - lowest;
    for (const b of r.parts) {
      b.pos.y += dy;
      b.vel.x = 0;
      b.vel.y = 0;
      b.angVel = 0;
    }
    r.chassis.angle = 0;
  }

  refreshSpecs() {
    const specs = [];
    for (const s of this.level.shapes) {
      specs.push({
        type: s.type,
        verts: s.verts,
        radius: s.radius,
        pos: s.pos,
        angle: s.angle || 0,
        static: true,
        style: s.style,
        transparent: s.style === 'finish',
      });
    }
    this.specs = specs;
  }

  setInput(next) {
    Object.assign(input, next);
  }

  restart() {
    this.rider.restart();
    this.placeAtStart();
    for (const c of this.crates || []) {
      c.pos.y = this.terrain.height(c.pos.x) + 0.5;
      c.vel.x = 0; c.vel.y = 0; c.angle = 0; c.angVel = 0;
    }
    this.finished = false;
    this.crashedAt = 0;
  }

  update(dt) {
    const t = this.terrain;
    // the height field follows the rider so stacked surfaces resolve near him
    t.refY = this.rider.chassis.pos.y;
    this.time += dt;
    // fixed sub-steps keep the physics stable regardless of the display refresh rate
    const step = 1 / 60;
    this.acc = (this.acc || 0) + dt;
    let guard = 0;
    while (this.acc >= step && guard++ < 4) {
      this.world.step(step);
      this.rider.update(step, input);
      this.acc -= step;
    }
    // the finish gate: crossing its x while not crashed
    if (!this.finished && !this.rider.crashed && this.rider.chassis.pos.x > this.level.finishX - 1.0
      && Math.abs(this.rider.chassis.pos.y - this.level.finishY) < 5) {
      this.finished = true;
    }
  }

  // what the 3D view consumes
  frame() {
    const r = this.rider;
    const eye = r.eye();
    return {
      specs: this.specs,
      eye,
      speed: r.speed,
      crashed: r.crashed,
      crashReason: r.crashReason,
      airTime: r.airTime,
      contacts: r.contacts,
      wheelAngle: r.front ? r.front.angle : 0,
      trees: this.trees,
      rocks: this.rocks,
      groundY: this.terrain.height(eye.x),
      follow: { x: r.chassis.pos.x, y: r.chassis.pos.y, angle: r.chassis.angle },
      showProxy: true,
      progress: (r.chassis.pos.x - this.level.startX) / (this.level.finishX - this.level.startX),
      finished: this.finished,
      levelName: this.level.name,
    };
  }
}

export { input };
