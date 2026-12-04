// First-person camera rig.
//
// Happy Wheels is a 2.5D game: the physics is flat (x right, y up) and the picture is drawn
// from the side. This mod keeps that flat world and puts the eye inside the rider's head, so
// depth is ours to invent. The mapping that makes it readable:
//
//   2D (x, y)      ->  3D (x, y, z)     z = depth (the "into the screen" axis)
//   chassis angle  ->  camera roll      (your neck follows the bike)
//   torso angle    ->  camera pitch     (you look up / down the road)
//   moving on the ground -> head bob, fov kick, dust
//   hard landing   ->  shake
//   crashed rider  ->  tumbling ragdoll camera
//
// The camera is deliberately not a free-fly cam: it is anchored in the body, so the view
// moves exactly as much as the rider does. That is the whole mod.

import * as THREE from 'three';

const clamp = (v, a, b) => (v < a ? a : v > b ? b : v);
const smooth = (a, b, t) => a + (b - a) * clamp(t, 0, 1);

export class FirstPersonCamera {
  constructor({ camera, terrain }) {
    this.camera = camera;
    this.terrain = terrain;
    this.opts = {
      fov: 74, headBob: true, eyeHeight: 0.04, rollUp: 0.7,
      sensitivity: 1, shake: 1, smooth: 1,
    };
    this.roll = 0;
    this.pitch = 0;
    this.bobPhase = 0;
    this.shake = 0;
    this.spin = 0;
    this.fall = 0;
    this.z = 0;
    this.lookYaw = 0;
    this.lookPitch = 0;
    this.speed = 0;
    this.fov = this.opts.fov;
    this.baseFov = this.opts.fov;
  }

  setOptions(o) {
    Object.assign(this.opts, o);
    if (o.fov) {
      this.camera.fov = o.fov;
      this.camera.updateProjectionMatrix();
    }
  }

  reset() {
    this.roll = 0; this.pitch = 0; this.shake = 0; this.z = 0;
    this.lookYaw = 0; this.lookPitch = 0; this.spin = 0; this.fall = 0; this.bobPhase = 0;
  }

  addShake(amount) {
    this.shake = Math.min(1.4, this.shake + amount * (this.opts.shake ?? 1));
  }

  // `eye` = { x, y, angle, torsoAngle, lean, pitch, speed, air, dead }
  update(dt, eye, flags = {}) {
    const cam = this.camera;
    const speed = eye.speed || 0;
    const moving = clamp(speed / 7, 0, 1);
    const ragdoll = eye.dead && flags.ragdoll !== false;
    const k = this.opts.smooth ?? 1;

    // --- neck: the bike's roll becomes your head roll ---------------------
    const lean = this.opts.invertSteer ? -(eye.lean || 0) : (eye.lean || 0);
    this.roll = smooth(this.roll, -lean * (this.opts.rollUp ?? 0.7), dt * 9 * k);

    // --- pitch: torso pitch + looking up the road --------------------------
    const air = eye.air ?? 0;
    const targetPitch = (eye.pitch || 0) * 0.7 + (air > 0.15 ? -0.1 : 0) - moving * 0.03;
    this.pitch = smooth(this.pitch, targetPitch, dt * 8 * k);

    // --- bob ---------------------------------------------------------------
    if (this.opts.headBob && !eye.dead) this.bobPhase += dt * (4.2 + speed * 2.4);
    const bobAmp = this.opts.headBob && !eye.dead ? 0.011 * moving : 0;
    const bobY = Math.sin(this.bobPhase * 2) * bobAmp;
    const bobX = Math.cos(this.bobPhase) * bobAmp * 0.7;

    // --- shake -------------------------------------------------------------
    this.shake = Math.max(0, this.shake - dt * 2.4);
    const sh = this.shake * 0.05;
    const shakeX = (Math.random() - 0.5) * sh;
    const shakeY = (Math.random() - 0.5) * sh;

    // --- position ----------------------------------------------------------
    let px = eye.x + bobX + shakeX;
    let py = eye.y + (this.opts.eyeHeight || 0) + bobY + shakeY;
    let pz = this.z;

    if (ragdoll) {
      this.spin += dt * 1.9;
      this.fall += dt;
      py += Math.sin(this.fall * 3) * 0.035;
      pz += Math.sin(this.fall * 0.9) * 0.07;
    }

    // ground: height field + the level floor, whichever is higher
    let groundY = 0;
    try { groundY = this.terrain ? this.terrain.height(px, pz) : 0; } catch (e) { groundY = 0; }
    if (this.terrain && Number.isFinite(this.terrain.floorY)) groundY = Math.max(groundY, this.terrain.floorY);
    py = Math.max(py, groundY + 0.14);
    cam.position.set(px, py, pz);

    // --- rotation ----------------------------------------------------------
    let slope = [0, 0];
    try { slope = this.terrain ? this.terrain.slope(px, pz) : [0, 0]; } catch (e) { slope = [0, 0]; }
    const slopePitch = Math.atan2(slope[0] || 0, 1) * 0.5;

    const yaw = this.lookYaw + (ragdoll ? Math.sin(this.spin) * 0.5 : 0);
    const pitch = -this.pitch + this.lookPitch - slopePitch + (ragdoll ? Math.cos(this.spin) * 0.35 : 0);
    const roll = this.roll + (ragdoll ? Math.sin(this.spin * 0.9) * 0.7 : 0);
    cam.rotation.set(pitch, yaw, roll, 'YXZ');

    // --- fov: helmet-cam kick with speed ----------------------------------
    const targetFov = (this.opts.fov || 74) + moving * 7;
    this.fov = smooth(this.fov, targetFov, dt * 4 * k);
    if (Math.abs(cam.fov - this.fov) > 0.01) {
      cam.fov = this.fov;
      cam.updateProjectionMatrix();
    }
  }
}

export { clamp, smooth };
