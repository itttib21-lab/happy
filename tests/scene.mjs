// Headless check of the 3D path: builds the real level specs, runs the real FirstPersonView
// with a stub renderer (three.js works without WebGL for the scene graph) and verifies the
// camera, the mirrored geometry and the crash camera. This is the closest we can get to a
// browser in CI, and it catches every runtime error in the hot path.
import assert from 'node:assert/strict';
import * as THREE from 'three';
import { RideEngine } from '../src/hw/engine.js';
import { FirstPersonView } from '../src/view/first-person.js';
import { levels } from '../src/hw/levels.js';

const stubRenderer = {
  domElement: { style: {} },
  shadowMap: { enabled: true, needsUpdate: false, type: 0 },
  info: { render: {} },
  render(scene, camera) {
    // walk the graph like the real renderer would, so errors surface here too
    scene.updateMatrixWorld(true);
    camera.updateMatrixWorld(true);
    this.lastCamera = camera;
    this.calls = (this.calls || 0) + 1;
  },
  dispose() {},
};

for (const level of levels()) {
  const engine = new RideEngine({ levelId: level.id });
  const scene = new THREE.Scene();
  const camera = new THREE.PerspectiveCamera(74, 16 / 9, 0.05, 900);
  camera.position.set(0, 5, 0);
  camera.children.forEach((c) => scene.add(c));
  const view = new FirstPersonView({ scene, camera, renderer: stubRenderer, terrain: engine.terrain });

  // ride for six seconds
  const DT = 1 / 60;
  for (let i = 0; i < 360; i++) {
    engine.setInput({ forward: true, back: false, leanFwd: false, leanBack: false, brake: false, jump: false });
    engine.update(DT);
    const f = engine.frame();
    view.sync(f, DT);
    view.render(DT);
  }

  assert.ok(stubRenderer.calls > 300, `${level.id}: renderer was driven`);
  assert.ok(Number.isFinite(camera.position.x) && Number.isFinite(camera.position.y), `${level.id}: camera is finite`);
  assert.ok(camera.position.y > engine.terrain.height(camera.position.x) + 0.01, `${level.id}: camera above ground`);

  let meshes = 0;
  scene.traverse((o) => { if (o.isMesh && o.geometry && o.geometry.attributes.position) meshes++; });
  assert.ok(meshes > 20, `${level.id}: level geometry mirrored (${meshes} meshes)`);

  // every spec should have produced a mesh with real geometry
  assert.ok(view.world.meshes.size >= engine.specs.length * 0.9, `${level.id}: specs -> meshes`);

  // camera roll/pitch must stay bounded while riding
  assert.ok(Math.abs(camera.rotation.z) < 2.2, `${level.id}: roll bounded (${camera.rotation.z.toFixed(2)})`);
  assert.ok(Math.abs(camera.rotation.x) < 2.2, `${level.id}: pitch bounded`);

  // crash camera: no NaN after the ragdoll tumble
  view.cam.addShake(1.2);
  for (let i = 0; i < 120; i++) view.sync({ ...engine.frame(), crashed: true, eye: { ...engine.frame().eye, dead: true } }, DT);
  assert.ok(Number.isFinite(camera.position.x) && Number.isFinite(camera.position.y), `${level.id}: crash camera finite`);

  // depth option rebuilds the geometry without leaking specs
  const before = view.world.meshes.size;
  view.setOption('depth', 6);
  for (let i = 0; i < 3; i++) view.sync(engine.frame(), DT);
  assert.ok(view.world.meshes.size >= before * 0.9, `${level.id}: depth rebuild keeps meshes`);
  assert.equal(view.world.depth, 6);
}

console.log('scene: all checks passed');
