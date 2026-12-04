// Headless sanity checks for the ride model: acceleration, braking, hills, crashes, NaN
// safety. No browser, no WebGL — pure physics and data plumbing.
import assert from 'node:assert/strict';
import { Terrain } from '../src/demo/terrain.js';
import { World } from '../src/demo/physics.js';
import { Rider } from '../src/demo/rider.js';
import { RideEngine } from '../src/hw/engine.js';
import { FixtureTerrain } from '../src/hw/heights.js';
import { levels, levelHappyGreenHills } from '../src/hw/levels.js';

const DT = 1 / 60;
const input = { forward: false, back: false, leanFwd: false, leanBack: false, brake: false, jump: false };

function sim(seconds, controls = {}, terrain = new Terrain()) {
  const world = new World(terrain);
  const rider = new Rider(world, -10, 'bicycle');
  const n = Math.round(seconds / DT);
  const trace = [];
  for (let i = 0; i < n; i++) {
    Object.assign(input, controls);
    world.step(DT);
    rider.update(DT, input);
    trace.push({ x: rider.chassis.pos.x, y: rider.chassis.pos.y, v: rider.speed, crashed: rider.crashed });
  }
  return { terrain, world, rider, trace };
}

// 1. idle: settles on the ground, does not fall through, does not explode
{
  const { rider, world } = sim(3);
  const y = rider.chassis.pos.y;
  assert.ok(Number.isFinite(y), 'chassis y finite');
  assert.ok(y > world.terrain.height(rider.chassis.pos.x) + 0.05, 'sits above ground');
  assert.ok(y < world.terrain.height(rider.chassis.pos.x) + 2.2, 'settles, does not fly');
  assert.equal(rider.crashed, false, 'idle rider survives');
}

// 2. throttle: gains speed, travels forward, stays upright
{
  const { rider } = sim(6, { forward: true });
  assert.ok(rider.speed > 4, `accelerates (${rider.speed.toFixed(2)} m/s)`);
  assert.ok(rider.speed < 40, 'speed is sane');
  assert.ok(rider.distance > 8, `travels (${rider.distance.toFixed(1)} m)`);
  assert.ok(Math.abs(rider.chassis.angle) < 1.2, 'bike stays roughly upright');
}

// 3. brake slows the bike down
{
  const flat = new Terrain();
  flat.hills = false;
  const world = new World(flat);
  const rider = new Rider(world, -10, 'bicycle');
  for (let i = 0; i < 180; i++) { Object.assign(input, { forward: true }); world.step(DT); rider.update(DT, input); }
  const before = rider.speed;
  for (let i = 0; i < 120; i++) { Object.assign(input, { forward: false, brake: true }); world.step(DT); rider.update(DT, input); }
  assert.ok(rider.speed < before, `brake slows (${before.toFixed(2)} -> ${rider.speed.toFixed(2)})`);
}

// 4. head-first landing kills the rider
{
  const flat = new Terrain();
  flat.hills = false;
  const world = new World(flat);
  const rider = new Rider(world, -10, 'bicycle');
  for (const j of rider.joints) j.destroyed = true;
  rider.head.pos.y = 3.0;
  rider.head.vel.y = -22;
  let crashed = false;
  for (let i = 0; i < 60; i++) { world.step(DT); rider.update(DT, input); crashed ||= rider.crashed; }
  assert.equal(crashed, true, 'hard head impact crashes');
  assert.ok(['head', 'neck', 'torso'].includes(rider.crashReason), `reason plausible (${rider.crashReason})`);
}

// 5. riding into the first ramp is survivable (the fun part must survive)
{
  const { rider } = sim(5, { forward: true });
  assert.equal(rider.crashed, false, 'riding down the opening hill is safe');
}

// 6. every built-in level is rideable and has real geometry
{
  const seen = new Set();
  for (const level of levels()) {
    assert.ok(level.shapes.length > 20, `${level.id}: has geometry`);
    assert.ok(level.finishX > level.startX, `${level.id}: finish is ahead of the start`);
    const terrain = new FixtureTerrain(level);
    const h0 = terrain.height(level.startX);
    assert.ok(Number.isFinite(h0), `${level.id}: start ground is finite`);
    assert.ok(Math.abs(h0 - level.floorAtStart) < 1.6, `${level.id}: start ground matches the level (${h0.toFixed(2)})`);
    for (const s of level.shapes) {
      assert.ok(Number.isFinite(s.pos.x) && Number.isFinite(s.pos.y), `${level.id}: spec is finite`);
      if (s.type === 'poly') for (const v of s.verts) assert.ok(Number.isFinite(v.x) && Number.isFinite(v.y));
      seen.add(s.type);
    }
  }
  assert.ok(seen.has('poly') && seen.has('circle'), 'both fixture types exist across levels');
}

// 7. engine: no NaN, rider advances, frame() contract holds
{
  for (const level of levels()) {
    const engine = new RideEngine({ levelId: level.id });
    let maxX = -Infinity;
    for (let i = 0; i < 60 * 12; i++) {
      engine.setInput({ forward: true });
      engine.update(DT);
      const f = engine.frame();
      if (i % 30 === 0) {
        assert.ok(f.specs.length > 10, 'specs are mirrored');
        assert.ok(Number.isFinite(f.eye.x) && Number.isFinite(f.eye.y), 'eye is finite');
        assert.ok(Number.isFinite(f.speed), 'speed is finite');
        assert.ok(f.trees.length > 10 && f.rocks.length > 10, 'scatter data present');
        maxX = Math.max(maxX, f.eye.x);
      }
    }
    assert.ok(maxX > level.startX + 5, `${level.id}: rider actually moves (${maxX.toFixed(1)})`);
  }
}

// 8. restart puts the rider back at the start
{
  const engine = new RideEngine({ levelId: 'happy-green-hills-3d' });
  for (let i = 0; i < 240; i++) { engine.setInput({ forward: true }); engine.update(DT); }
  engine.restart();
  const f = engine.frame();
  assert.ok(Math.abs(f.eye.x - engine.level.startX) < 6, 'restart returns to the start');
  assert.equal(f.crashed, false, 'restart clears the crash');
}

console.log('sanity: all checks passed');
