// Glue between a data source and the 3D view: three.js renderer, first-person camera,
// mirrored level. Both entry points use exactly this class:
//   - src/demo-main.js  (standalone playable page)
//   - src/hw/main.js    (inside Happy Wheels, fed by the live Box2D world)

import * as THREE from 'three';
import { FirstPersonCamera } from './camera.js';
import { SceneWorld } from './scene-world.js';
import { meshForSpec, disposeGeometry } from '../hw/bodies.js';

export class FirstPersonView {
  constructor({ scene, camera, renderer, terrain }) {
    this.scene = scene;
    this.camera = camera;
    this.renderer = renderer;
    this.terrain = terrain;
    this.enabled = true;
    this.clock = 0;
    this.speed = 0;
    this.dead = false;
    this.wasDead = false;
    this.lastAir = 0;
    this.opts = {
      fov: 74, depth: 3.4, headBob: true, eyeHeight: 0.04, rollUp: 0.7,
      shake: 1, shadows: true, fog: true, sky: 'day', ragdollCam: true, invertSteer: false,
    };

    this.world = new SceneWorld({ scene, terrain });
    this.cam = new FirstPersonCamera({ camera, terrain });
    this.cam.opts = this.opts;
    this.buildHeadLayer();
    this.buildRiderProxy();
  }

  // ------------------------------------------------------------ head layer
  // Inside the rider's skull: hands on the bars, the front wheel under the chin.
  buildHeadLayer() {
    const cam = this.camera;
    const skin = new THREE.MeshStandardMaterial({ color: 0xd7a078, roughness: 0.8 });
    const glove = new THREE.MeshStandardMaterial({ color: 0x24272c, roughness: 0.75 });
    const frame = new THREE.MeshStandardMaterial({ color: 0xd2452f, roughness: 0.35, metalness: 0.6 });
    const tyre = new THREE.MeshStandardMaterial({ color: 0x191a1d, roughness: 0.95 });
    const rim = new THREE.MeshStandardMaterial({ color: 0xc9ced6, roughness: 0.3, metalness: 0.85 });
    this.materials = { skin, glove, frame, tyre, rim };

    const bar = new THREE.Mesh(new THREE.CylinderGeometry(0.017, 0.017, 0.52, 8), frame);
    bar.rotation.z = Math.PI / 2;
    bar.position.set(0, -0.285, -0.36);
    cam.add(bar);

    this.hands = [];
    for (const side of [-1, 1]) {
      const g = new THREE.Group();
      const palm = new THREE.Mesh(new THREE.SphereGeometry(0.052, 12, 9), glove);
      palm.scale.set(1.25, 0.72, 1.05);
      g.add(palm);
      const thumb = new THREE.Mesh(new THREE.CapsuleGeometry(0.016, 0.05, 3, 6), glove);
      thumb.rotation.x = 1.1;
      thumb.position.set(side * 0.03, -0.015, 0.02);
      g.add(thumb);
      g.position.set(side * 0.205, -0.285, -0.36);
      g.rotation.set(0, -side * 0.16, side * 0.22);
      cam.add(g);
      this.hands.push(g);

      const arm = new THREE.Mesh(new THREE.CapsuleGeometry(0.048, 0.3, 4, 9), skin);
      arm.position.set(side * 0.235, -0.4, -0.15);
      arm.rotation.set(0.95, 0, side * 0.2);
      cam.add(arm);
    }

    const nose = new THREE.Mesh(new THREE.CylinderGeometry(0.03, 0.045, 0.55, 8), frame);
    nose.position.set(0, -0.6, -0.6);
    nose.rotation.x = 1.02;
    cam.add(nose);

    this.wheelGroup = new THREE.Group();
    const wheel = new THREE.Mesh(new THREE.TorusGeometry(0.235, 0.055, 9, 22), tyre);
    wheel.rotation.y = Math.PI / 2;
    this.wheelGroup.add(wheel);
    for (let i = 0; i < 4; i++) {
      const spoke = new THREE.Mesh(new THREE.CylinderGeometry(0.008, 0.008, 0.44, 4), rim);
      spoke.rotation.x = (i * Math.PI) / 4;
      this.wheelGroup.add(spoke);
    }
    this.wheelGroup.position.set(0, -0.82, -0.92);
    cam.add(this.wheelGroup);

    for (const side of [-1, 1]) {
      const shoe = new THREE.Mesh(new THREE.BoxGeometry(0.11, 0.07, 0.23), glove);
      shoe.position.set(side * 0.165, -1.0, -0.58);
      cam.add(shoe);
    }

    this.headLayer = [bar, ...this.hands, this.wheelGroup];
  }

  // ------------------------------------------------------- rider in the world
  // In game the real rider keeps rendering (it is the game's own sprite), so this proxy
  // is only shown in the demo, where there is no sprite at all.
  buildRiderProxy() {
    const g = new THREE.Group();
    const mat = new THREE.MeshStandardMaterial({ color: 0x2a2d33, roughness: 0.8 });
    const body = new THREE.Mesh(new THREE.BoxGeometry(0.38, 0.55, 0.3), mat);
    body.position.y = -0.15;
    const head = new THREE.Mesh(new THREE.SphereGeometry(0.19, 14, 10), new THREE.MeshStandardMaterial({ color: 0xe0b48c, roughness: 0.75 }));
    head.position.y = 0.22;
    const wheelF = new THREE.Mesh(new THREE.TorusGeometry(0.24, 0.05, 8, 18), new THREE.MeshStandardMaterial({ color: 0x141517, roughness: 0.9 }));
    wheelF.rotation.y = Math.PI / 2;
    const wheelR = wheelF.clone();
    g.add(body, head, wheelF, wheelR);
    g.visible = false;
    this.riderProxy = g;
    this.scene.add(g);
  }

  // ------------------------------------------------------------------ options
  setEnabled(on) {
    this.enabled = on;
    if (this.renderer?.domElement) this.renderer.domElement.style.display = on ? 'block' : 'none';
    this.world.sky.visible = on;
    this.world.ground.visible = on;
    this.world.trunks.visible = on;
    this.world.canopy.visible = on;
    this.world.rocks.visible = on;
    this.world.dust.visible = on;
    for (const e of this.world.meshes.values()) e.mesh.visible = on;
    if (this.riderProxy) this.riderProxy.visible = on && this.proxyWanted;
    for (const c of this.camera.children) if (c.isMesh || c.isGroup) c.visible = on;
  }

  setOption(key, value) {
    this.opts[key] = value;
    if (key === 'fov') { this.cam.setOptions({ fov: value }); }
    if (key === 'shadows') this.world.setShadows(value);
    if (key === 'fog') this.world.setFog(value);
    if (key === 'depth') this.world.setDepth(value);
    if (key === 'sky') this.world.setSky(value);
  }

  // ------------------------------------------------------------------ sync
  // data: {
  //   eye: { x, y, angle, torsoAngle, lean, pitch, speed, air, dead },
  //   specs: [Box2D-derived fixtures],
  //   trees, rocks, contacts, airTime, crashed, wheelAngle,
  //   follow: { x, y },   // for the third-person fallback / ragdoll
  // }
  sync(data, dt = 1 / 60) {
    if (!this.enabled) return;
    const eye = data.eye;
    this.speed = data.speed ?? eye.speed ?? 0;
    this.dead = !!data.crashed;

    if (data.specs) this.world.setSpecs(data.specs);
    this.proxyWanted = !!data.showProxy;
    if (this.riderProxy) this.riderProxy.visible = !!data.showProxy;

    // dust from the wheel contact point
    if (!this.dead && data.contacts > 0 && this.speed > 2.5 && Math.random() < 0.45) {
      this.world.emitDust(eye.x - 0.35, (data.follow?.y ?? eye.y), 0, 1);
    }
    if (this.dead && !this.wasDead) {
      this.cam.addShake(1.0 * (this.opts.shake ?? 1));
      this.world.emitDust(eye.x, eye.y, 0, 14);
    }
    if (!this.dead && (data.airTime ?? 0) > 0.1 && this.lastAir <= 0.1) {
      this.cam.addShake(0.05 * (this.opts.shake ?? 1));
    }
    this.wasDead = this.dead;
    this.lastAir = data.airTime ?? 0;

    // third person (or a crashed rider) is handled by the game itself;
    // here we only ever drive the first-person eye.
    this.cam.update(dt, eye, { ragdoll: this.opts.ragdollCam !== false });
    if (data.wheelAngle != null) this.wheelGroup.rotation.x = -data.wheelAngle;

    // hands breathe with the ride
    const t = (this.clock += dt);
    const bob = Math.sin(t * 9) * 0.004 * Math.min(1, this.speed / 6);
    if (this.hands[0]) this.hands[0].position.y = -0.285 + bob;
    if (this.hands[1]) this.hands[1].position.y = -0.285 + bob * 0.8;

    if (this.riderProxy && data.showProxy && data.follow) {
      this.riderProxy.position.set(data.follow.x, data.follow.y + 0.4, 0);
      this.riderProxy.rotation.z = data.follow.angle || 0;
    }

    this.world.update(eye.x, eye.y, t);
    this.world.scatterTrees(eye.x, data.trees, data.rocks);

    // the ground may not be a height field in game (levels are made of fixtures)
    if (this.terrain && data.groundY != null) {
      this.terrain.floorY = data.groundY;
    }
  }

  render(dt = 1 / 60) {
    if (!this.enabled) return;
    // the eye must be current before anything else is drawn
    this.camera.updateMatrixWorld(true);
    this.renderer.render(this.scene, this.camera);
  }

  dispose() {
    this.world.dispose();
    if (this.riderProxy) {
      this.scene.remove(this.riderProxy);
      this.riderProxy.traverse((o) => { if (o.geometry) disposeGeometry(o); });
    }
    if (this.renderer?.domElement) this.renderer.domElement.remove();
  }
}

export { meshForSpec };
