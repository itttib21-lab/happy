// The mod's 3D world.
//
// Everything it draws comes from `specs` (Box2D fixtures: polygons + circles) and
// `terrain.height(x, z)`. Nothing is Happy Wheels specific: inside the game the specs
// come from body-source.js walking the live Box2D world, in the demo they come from the
// local level. That is why the same renderer serves both.

import * as THREE from 'three';
import { meshForSpec, disposeGeometry } from '../hw/bodies.js';

const UP = new THREE.Vector3(0, 1, 0);
const eul = new THREE.Euler();

const SKIES = {
  day: { top: 0x4f8fd0, bottom: 0xd8ecf7, fog: 0xbfe0f2, sun: 0xfff2d6, sunI: 2.6, hemi: 1.15, ground: 0x7ba05b },
  dusk: { top: 0x2a3566, bottom: 0xf3a06b, fog: 0x6e5b74, sun: 0xffb27a, sunI: 2.0, hemi: 0.85, ground: 0x6d6a4f },
  overcast: { top: 0x8a99a8, bottom: 0xd6dee4, fog: 0xc3ccd2, sun: 0xe8eef2, sunI: 1.4, hemi: 1.35, ground: 0x71806a },
};

export class SceneWorld {
  constructor({ scene, terrain }) {
    this.scene = scene;
    this.terrain = terrain;
    this.entries = new Array(0);
    this.meshes = new Map();
    this.depth = 3.4;
    this.shadows = true;
    this.fogEnabled = true;
    this.skyName = 'day';
    this.treeScatterKey = '';
    this.groundSpan = 300;

    this.buildEnvironment();
    this.buildGround();
    this.buildScatter();
    this.buildDust();
  }

  buildEnvironment() {
    const { scene } = this;
    scene.background = null;

    this.hemi = new THREE.HemisphereLight(0xcfe6ff, 0x5d5340, 1.15);
    scene.add(this.hemi);

    this.sun = new THREE.DirectionalLight(0xfff2d6, 2.6);
    this.sun.position.set(46, 70, 32);
    this.sun.castShadow = true;
    this.sun.shadow.mapSize.set(2048, 2048);
    const c = this.sun.shadow.camera;
    c.near = 1; c.far = 240;
    c.left = -42; c.right = 42; c.top = 42; c.bottom = -42;
    this.sun.shadow.bias = -0.0006;
    this.sun.shadow.normalBias = 0.035;
    scene.add(this.sun);
    scene.add(this.sun.target);

    this.skyMat = new THREE.ShaderMaterial({
      side: THREE.BackSide,
      depthWrite: false,
      depthTest: false,
      uniforms: {
        top: { value: new THREE.Color(SKIES.day.top) },
        bottom: { value: new THREE.Color(SKIES.day.bottom) },
      },
      vertexShader: 'varying vec3 vp; void main(){ vp = position; gl_Position = projectionMatrix * modelViewMatrix * vec4(position, 1.0); }',
      fragmentShader: 'uniform vec3 top; uniform vec3 bottom; varying vec3 vp; void main(){ float h = normalize(vp).y * 0.5 + 0.5; gl_FragColor = vec4(mix(bottom, top, pow(clamp(h,0.0,1.0), 0.75)), 1.0); }',
    });
    this.sky = new THREE.Mesh(new THREE.SphereGeometry(600, 32, 20), this.skyMat);
    this.sky.renderOrder = -1;
    this.sky.frustumCulled = false;
    scene.add(this.sky);

    scene.fog = new THREE.Fog(SKIES.day.fog, 55, 230);
  }

  buildGround() {
    const seg = 190;
    const geo = new THREE.PlaneGeometry(this.groundSpan, this.groundSpan, seg, seg);
    geo.rotateX(-Math.PI / 2);
    const count = geo.attributes.position.count;
    geo.setAttribute('color', new THREE.BufferAttribute(new Float32Array(count * 3), 3));
    geo.boundingSphere = new THREE.Sphere(new THREE.Vector3(), 1e6);
    this.groundGeo = geo;
    this.groundMat = new THREE.MeshStandardMaterial({ color: 0xffffff, vertexColors: true, roughness: 0.96, metalness: 0 });
    this.ground = new THREE.Mesh(geo, this.groundMat);
    this.ground.receiveShadow = true;
    this.ground.frustumCulled = false;
    this.scene.add(this.ground);
    this.groundOrigin = { x: NaN, z: NaN };
  }

  buildScatter() {
    const trunkGeo = new THREE.CylinderGeometry(0.06, 0.1, 1, 6);
    trunkGeo.translate(0, 0.5, 0);
    const pineGeo = new THREE.ConeGeometry(1, 1, 7);
    pineGeo.translate(0, 0.5, 0);
    const rockGeo = new THREE.DodecahedronGeometry(1, 0);

    this.trunkMat = new THREE.MeshStandardMaterial({ color: 0x5a4128, roughness: 0.95 });
    this.leafMat = new THREE.MeshStandardMaterial({ color: 0x33683c, roughness: 0.9, flatShading: true });
    this.rockMat = new THREE.MeshStandardMaterial({ color: 0x7b7468, roughness: 0.95, flatShading: true });

    const cap = 520;
    this.trunks = new THREE.InstancedMesh(trunkGeo, this.trunkMat, cap);
    this.canopy = new THREE.InstancedMesh(pineGeo, this.leafMat, cap);
    this.rocks = new THREE.InstancedMesh(rockGeo, this.rockMat, cap / 2);
    for (const m of [this.trunks, this.canopy, this.rocks]) {
      m.castShadow = true;
      m.receiveShadow = true;
      m.frustumCulled = false;
      m.count = 0;
      this.scene.add(m);
    }
  }

  buildDust() {
    const N = 200;
    const g = new THREE.BufferGeometry();
    this.dustPos = new Float32Array(N * 3);
    this.dustVel = new Float32Array(N * 3);
    this.dustLife = new Float32Array(N);
    for (let i = 0; i < N; i++) this.dustPos[i * 3 + 1] = -999;
    g.setAttribute('position', new THREE.BufferAttribute(this.dustPos, 3));
    this.dust = new THREE.Points(g, new THREE.PointsMaterial({
      color: 0xd8c39a, size: 0.15, transparent: true, opacity: 0.5, depthWrite: false, sizeAttenuation: true,
    }));
    this.dust.frustumCulled = false;
    this.scene.add(this.dust);
    this.dustCursor = 0;
  }

  setSky(name) {
    const s = SKIES[name] || SKIES.day;
    this.skyName = name;
    this.skyMat.uniforms.top.value.setHex(s.top);
    this.skyMat.uniforms.bottom.value.setHex(s.bottom);
    this.scene.fog.color.setHex(s.fog);
    this.sun.color.setHex(s.sun);
    this.sun.intensity = s.sunI;
    this.hemi.intensity = s.hemi;
    this.groundMat.userData.tint = s.ground;
  }

  setDepth(d) {
    if (d === this.depth) return;
    this.depth = d;
    this.rebuildAll();
  }

  // Rebuild from scratch (used by the depth slider and by a level change).
  rebuildAll() {
    const specs = this.specs;
    for (const [, e] of this.meshes) { this.scene.remove(e.mesh); disposeGeometry(e.mesh); }
    this.meshes.clear();
    this.rebuildCount = -1;
    if (specs) this.setSpecs(specs);
  }

  setShadows(on) {
    this.shadows = on;
    this.sun.castShadow = !!on;
  }

  setFog(on) {
    this.fogEnabled = on;
    this.scene.fog = on ? new THREE.Fog(SKIES[this.skyName].fog, 55, 230) : null;
  }

  // ------------------------------------------------------------------ specs
  // `specs` is a stable array; entries may change (a body can be destroyed or a fixture
  // rebuilt) so this diffs by identity of the spec object and rebuilds meshes cheaply.
  setSpecs(specs) {
    if (specs === this.specs && this.rebuildCount === specs.length) return;
    this.specs = specs;
    // remove meshes whose spec disappeared
    const alive = new Set(specs);
    for (const [key, entry] of this.meshes) {
      if (!alive.has(entry.spec)) {
        this.scene.remove(entry.mesh);
        disposeGeometry(entry.mesh);
        this.meshes.delete(key);
        entry.mesh.userData.hit = null;
      }
    }
    for (const spec of specs) {
      let entry = this.meshes.get(spec);
      const style = spec.style && STYLE[spec.style] ? spec.style : detectStyle(spec);
      if (entry && entry.style !== style) {
        this.scene.remove(entry.mesh);
        disposeGeometry(entry.mesh);
        this.meshes.delete(spec);
        entry = null;
      }
      if (!entry) {
        const mesh = meshForSpec(spec, { depth: this.depth, styleKey: style, style: STYLE[style] || {} });
        mesh.castShadow = this.shadows;
        mesh.receiveShadow = true;
        this.scene.add(mesh);
        entry = { mesh, spec, style };
        this.meshes.set(spec, entry);
      }
      entry.mesh.visible = !spec.hidden;
    }
    this.rebuildCount = specs.length;
  }

  // ------------------------------------------------------------------ update
  update(cameraX, cameraY, t) {
    const specs = this.specs;
    if (specs) {
      for (const entry of this.meshes.values()) {
        const spec = entry.spec;
        const b = spec.body;
        if (b && b.destroyed) { entry.mesh.visible = false; continue; }
        if (b) {
          entry.mesh.position.set(b.pos.x, b.pos.y, spec.z || 0);
          entry.mesh.rotation.z = b.angle;
        } else if (spec.read) {
          const p = spec.read();
          entry.mesh.position.set(p.x, p.y, p.z || 0);
          entry.mesh.rotation.z = p.angle || 0;
        }
        entry.mesh.visible = !spec.hidden;
      }
    }
    this.updateGround(cameraX);
    this.updateDust(1 / 60);
    this.sun.position.set(cameraX + 42, 68, 30);
    this.sun.target.position.set(cameraX, 0, 0);
    this.sun.target.updateMatrixWorld();
    this.sky.position.set(cameraX, cameraY - 20, 0);
  }

  // The level itself is the floor: fixtures are extruded into 3D and you ride on them.
  // The plane underneath is just the "dirt" you see through the gaps, so it sits at the
  // lowest surface around the camera and never z-fights with the level.
  updateGround(cx) {
    const moved = !Number.isFinite(this.groundOrigin.x) || Math.abs(cx - this.groundOrigin.x) > 4;
    if (!moved) return;
    this.groundOrigin.x = cx;

    let low = Infinity;
    for (let dx = -46; dx <= 46; dx += 6) {
      const x = cx + dx;
      const list = this.terrain.surfacesAt ? this.terrain.surfacesAt(x) : [this.terrain.height(x)];
      for (const y of list) if (y < low) low = y;
    }
    if (!Number.isFinite(low)) {
      low = typeof this.terrain.floorY === 'number' ? this.terrain.floorY : 0;
    }
    const groundY = low - 0.35;

    const p = this.groundGeo.attributes.position;
    const col = this.groundGeo.attributes.color;
    const tint = this.groundMat.userData.tint ?? 0x7ba05b;
    const base = new THREE.Color(tint);
    for (let i = 0; i < p.count; i++) {
      p.setY(i, 0);
      const lx = p.getX(i), lz = p.getZ(i);
      const n = 0.5 + 0.5 * Math.sin((cx + lx) * 1.7) * Math.cos(lz * 2.3);
      const shade = 0.72 + n * 0.4;
      col.setXYZ(i, base.r * shade, base.g * shade, base.b * shade);
    }
    p.needsUpdate = true;
    col.needsUpdate = true;
    this.groundGeo.computeVertexNormals();
    this.ground.position.set(cx, groundY, 0);
  }

  scatterTrees(focusX, trees, rocks) {
    if (!trees) return;
    const key = Math.round(focusX / 30) + ':' + trees.length + ':' + (rocks ? rocks.length : 0);
    if (key === this.treeScatterKey) return;
    this.treeScatterKey = key;

    const t = this.terrain;
    const m = new THREE.Matrix4();
    const q = new THREE.Quaternion();
    const pos = new THREE.Vector3();
    const scl = new THREE.Vector3();
    const WINDOW = 115;
    let ti = 0, ri = 0;

    for (const tr of trees) {
      if (Math.abs(tr.x - focusX) > WINDOW) continue;
      if (ti >= this.trunks.capacity) break;
      const gy = t.height(tr.x, tr.z);
      q.identity();
      pos.set(tr.x, gy, tr.z);
      scl.set(1, tr.h * 0.45, 1);
      m.compose(pos, q, scl);
      this.trunks.setMatrixAt(ti, m);

      pos.set(tr.x, gy + tr.h * 0.35, tr.z);
      q.setFromAxisAngle(UP, tr.x * 0.7 + tr.z * 0.4);
      const w = tr.kind === 'pine' ? 0.75 : 1.15;
      scl.set(w, tr.h * 1.1, w);
      m.compose(pos, q, scl);
      this.canopy.setMatrixAt(ti, m);
      ti++;
    }
    if (rocks) {
      for (const r of rocks) {
        if (Math.abs(r.x - focusX) > WINDOW) continue;
        if (ri >= this.rocks.capacity) break;
        const gy = t.height(r.x, r.z);
        pos.set(r.x, gy + r.r * 0.3, r.z);
        q.setFromAxisAngle(UP, r.x * 2.3 + r.z);
        scl.set(r.r, r.r * 0.55, r.r * 0.9);
        m.compose(pos, q, scl);
        this.rocks.setMatrixAt(ri++, m);
      }
    }
    this.trunks.count = ti;
    this.canopy.count = ti;
    this.rocks.count = ri;
    this.trunks.instanceMatrix.needsUpdate = true;
    this.canopy.instanceMatrix.needsUpdate = true;
    this.rocks.instanceMatrix.needsUpdate = true;
  }

  emitDust(x, y, z, amount = 2) {
    for (let k = 0; k < amount; k++) {
      const i = (this.dustCursor = (this.dustCursor + 1) % this.dustLife.length);
      this.dustPos[i * 3] = x + (Math.random() - 0.5) * 0.3;
      this.dustPos[i * 3 + 1] = y + 0.03;
      this.dustPos[i * 3 + 2] = z + (Math.random() - 0.5) * 0.4;
      this.dustVel[i * 3] = (Math.random() - 0.5) * 0.9;
      this.dustVel[i * 3 + 1] = 0.5 + Math.random();
      this.dustVel[i * 3 + 2] = (Math.random() - 0.5) * 0.9;
      this.dustLife[i] = 0.5 + Math.random() * 0.45;
    }
  }

  updateDust(dt) {
    for (let i = 0; i < this.dustLife.length; i++) {
      if (this.dustLife[i] <= 0) continue;
      this.dustLife[i] -= dt;
      this.dustPos[i * 3] += this.dustVel[i * 3] * dt;
      this.dustPos[i * 3 + 1] += this.dustVel[i * 3 + 1] * dt;
      this.dustPos[i * 3 + 2] += this.dustVel[i * 3 + 2] * dt;
      this.dustVel[i * 3 + 1] -= 2.4 * dt;
      if (this.dustLife[i] <= 0) this.dustPos[i * 3 + 1] = -999;
    }
    this.dust.geometry.attributes.position.needsUpdate = true;
  }

  dispose() {
    for (const [, e] of this.meshes) { this.scene.remove(e.mesh); disposeGeometry(e.mesh); }
    this.meshes.clear();
  }
}

// Guess a material from the fixture shape: Happy Wheels levels do not tag their bodies,
// so the shape is the only hint we get for free.
function detectStyle(spec) {
  if (spec.type === 'circle') {
    if (spec.radius > 0.55) return 'ball';
    return 'hazard';
  }
  const n = spec.verts.length;
  if (n === 3) return 'spike';
  if (n >= 5) return 'wood';
  const xs = spec.verts.map((v) => Math.abs(v.x));
  const ys = spec.verts.map((v) => Math.abs(v.y));
  const tall = Math.max(...ys) > Math.max(...xs) * 1.6;
  return tall ? 'metal' : 'wood';
}

const STYLE = {
  wood: { bevel: 0.03 },
  metal: { bevel: 0.015 },
  crate: { bevel: 0.025 },
  spike: { spike: true, bevel: 0 },
  ball: { thin: false },
  hazard: { thin: true },
  pad: { bevel: 0.02 },
};

export { SKIES, detectStyle };
