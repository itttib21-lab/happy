// Rider + vehicle for the playable demo. Deliberately reads like the real thing:
// a chassis, two wheels, a heavy head on a ragdoll body — which is exactly why the
// first-person camera is at head height and why crashing hands control to the ragdoll.

import { V2, Body, makeBox, makeCircle } from './physics.js';

const RIDER_KINDS = {
  bicycle: {
    name: 'Bicycle Guy',
    wheelR: 0.36,
    wheelBase: 1.15,
    wheelMass: 3.2,
    chassisHx: 0.5,
    chassisHy: 0.09,
    chassisMass: 22,
    torque: 46,
    brake: 30,
    maxSpin: 34,
    seatY: 0.92,
  },
  segway: {
    name: 'Segway Guy',
    wheelR: 0.27,
    wheelBase: 0.66,
    wheelMass: 2.6,
    chassisHx: 0.3,
    chassisHy: 0.42,
    chassisMass: 26,
    torque: 34,
    brake: 26,
    maxSpin: 30,
    seatY: 0.55,
  },
  wheelchair: {
    name: 'Wheelchair Guy',
    wheelR: 0.42,
    wheelBase: 0.86,
    wheelMass: 4.0,
    chassisHx: 0.42,
    chassisHy: 0.3,
    chassisMass: 30,
    torque: 26,
    brake: 22,
    maxSpin: 22,
    seatY: 0.75,
  },
};

export class Rider {
  constructor(world, x, kind = 'bicycle') {
    this.world = world;
    this.kind = kind;
    this.cfg = RIDER_KINDS[kind] || RIDER_KINDS.bicycle;
    this.crashed = false;
    this.crashTimer = 0;
    this.dead = false;
    this.speed = 0;
    this.airTime = 0;
    this.contacts = 0;
    this.lean = 0;       // smoothed lean angle, drives camera roll
    this.pitch = 0;      // smoothed body pitch, drives camera pitch
    this.distance = 0;
    this.maxDistance = 0;
    this.respawns = 0;
    this.crashImpulse = 0;
    this.spawn(x);
  }

  spawn(x) {
    const c = this.cfg;
    const w = this.world;
    // clean old bodies
    for (const b of this.owned || []) w.remove(b);
    this.owned = [];

    const gy = w.terrain.height(x);
    const baseY = gy + c.wheelR + 0.02;

    this.rear = makeCircle({ x: x - c.wheelBase / 2, y: baseY, r: c.wheelR, mass: c.wheelMass, tag: 'wheel', friction: 1.1, restitution: 0.15 });
    this.front = makeCircle({ x: x + c.wheelBase / 2, y: baseY, r: c.wheelR, mass: c.wheelMass, tag: 'wheel', friction: 1.1, restitution: 0.15 });
    this.chassis = makeBox({
      x: x,
      y: baseY + c.chassisHy + 0.28,
      hx: c.chassisHx,
      hy: c.chassisHy,
      mass: c.chassisMass,
      tag: 'chassis',
      friction: 0.5,
      restitution: 0.05,
    });

    // rider: torso, head, upper/lower legs (all light so the head carries momentum)
    const seat = new V2(x, this.chassis.pos.y + c.chassisHy);
    this.torso = makeBox({ x: seat.x + 0.03, y: seat.y + 0.4, hx: 0.17, hy: 0.3, mass: 8.5, tag: 'torso' });
    this.head = makeCircle({ x: seat.x + 0.06, y: seat.y + 0.86, r: 0.19, mass: 6.2, tag: 'head' });
    this.legL = makeBox({ x: seat.x - 0.18, y: seat.y + 0.04, hx: 0.1, hy: 0.24, mass: 2.2, tag: 'leg' });
    this.legR = makeBox({ x: seat.x + 0.18, y: seat.y + 0.04, hx: 0.1, hy: 0.24, mass: 2.2, tag: 'leg' });
    this.armL = makeBox({ x: seat.x - 0.24, y: seat.y + 0.52, hx: 0.08, hy: 0.2, mass: 1.4, tag: 'arm' });
    this.armR = makeBox({ x: seat.x + 0.28, y: seat.y + 0.52, hx: 0.08, hy: 0.2, mass: 1.4, tag: 'arm' });
    this.parts = [this.rear, this.front, this.chassis, this.torso, this.head, this.legL, this.legR, this.armL, this.armR];
    for (const b of this.parts) { w.add(b); this.owned.push(b); }

    // axles + body joints
    this.joints = [
      w.addDistanceJoint(this.chassis, new V2(-c.wheelBase / 2, -c.chassisHy - 0.06), this.rear, new V2(0, 0), 0.0, { stiffness: 1 }),
      w.addDistanceJoint(this.chassis, new V2(c.wheelBase / 2, -c.chassisHy - 0.06), this.front, new V2(0, 0), 0.0, { stiffness: 1 }),
      w.addDistanceJoint(this.chassis, new V2(0, c.chassisHy * 0.4), this.torso, new V2(0, -0.28), 0.03),
      w.addDistanceJoint(this.torso, new V2(0, 0.3), this.head, new V2(0, -0.17), 0.02),
      w.addDistanceJoint(this.torso, new V2(-0.12, 0.1), this.legL, new V2(0, 0.22), 0.0),
      w.addDistanceJoint(this.torso, new V2(0.12, 0.1), this.legR, new V2(0, 0.22), 0.0),
      w.addDistanceJoint(this.torso, new V2(-0.16, 0.24), this.armL, new V2(0, 0.18), 0.0),
      w.addDistanceJoint(this.torso, new V2(0.16, 0.24), this.armR, new V2(0, 0.18), 0.0),
    ];
    // keep torso glued to the seat while riding (it is the "seat belt")
    this.seatJoint = this.joints[2];

    // Stiffen the rig so the rider stands instead of folding while riding.
    for (const b of [this.torso, this.head, this.legL, this.legR, this.armL, this.armR]) b.ridingDamp = 0.82;

    this.crashed = false;
    this.dead = false;
    this.crashTimer = 0;
    this.airTime = 0;
    this.spin = 0;
    this.startX = x;
  }

  restart() {
    this.respawns++;
    this.spawn(this.startX);
  }

  get alive() { return !this.crashed; }

  speedNow() { return Math.hypot(this.rear.vel.x, this.rear.vel.y); }

  // --------------- controls ------------------------------------------------
  update(dt, input) {
    const before = this.impactProbe ? { ...this.impactProbe } : null;
    this.impactProbe = {
      headVy: this.head.vel.y,
      headSpeed: Math.hypot(this.head.vel.x, this.head.vel.y),
      headY: this.head.pos.y - this.world.terrain.height(this.head.pos.x),
      torsoContact: this.torso.hasContact,
      torsoSpeed: Math.hypot(this.torso.vel.x, this.torso.vel.y),
    };
    const c = this.cfg;
    const w = this.world;

    if (!this.crashed) {
      const throttle = (input.forward ? 1 : 0) - (input.back ? 1 : 0);
      const leanIn = (input.leanFwd ? 1 : 0) - (input.leanBack ? 1 : 0);

      // Arcade drive: Happy Wheels does not model a gearbox either — the rider pushes
      // the vehicle along. Wheel spin is kept for the look (and for the dust).
      const maxSpeed = 17;
      if (throttle !== 0 && Math.abs(this.chassis.vel.x) < maxSpeed) {
        const accel = throttle * (this.chassis.mass + 20) * 8.2;
        this.chassis.vel.x += accel * dt * this.chassis.invMass * 4.2;
      }
      if (throttle !== 0) {
        this.rear.angVel -= throttle * c.torque * dt * this.rear.invMass * 2.2;
        this.front.angVel -= throttle * c.torque * dt * this.front.invMass * 0.8;
      }
      if (input.brake) {
        this.chassis.vel.x *= 1 - Math.min(1, 3.4 * dt);
        const f = 1 - Math.min(1, c.brake * dt);
        this.rear.angVel *= f;
        this.front.angVel *= f;
        this.chassis.vel.x *= 0.995;
      }
      // clamp wheel spin
      this.rear.angVel = clamp(this.rear.angVel, -c.maxSpin, c.maxSpin);
      this.front.angVel = clamp(this.front.angVel, -c.maxSpin, c.maxSpin);

      // balance assist + lean: torque the chassis, rider follows
      const angleErr = this.chassis.angle;
      const bal = -angleErr * 26 - this.chassis.angVel * 6.5;
      const wheelie = leanIn * 30;
      this.chassis.angVel += (bal + wheelie) * dt;

      // squat on the bike so it stays on its wheels rather than tipping
      if (Math.abs(this.chassis.angle) < 1.1) {
        const target = this.chassis.pos.y;
        const restY = w.terrain.height(this.chassis.pos.x) + c.wheelR + c.chassisHy + 0.22;
        if (target < restY - 0.02) this.chassis.vel.y += (restY - target) * 8 * dt;
      }

      // arms respond to steering (visual only)
      const steer = (input.forward ? 1 : 0) * 0.03 + leanIn * 0.05;
      this.torso.angVel -= steer * dt * 2;

      if (input.jump && this.airTime < 0.05 && this.contacts > 0) {
        this.chassis.vel.y += 6.4;
        this.velBoost = 0.15;
      }
    } else {
      this.crashTimer += dt;
      // ragdoll: no assist, just damping on limbs
      for (const b of [this.torso, this.head, this.legL, this.legR, this.armL, this.armR]) {
        b.vel.x *= 1 - 0.35 * dt;
        b.angVel *= 1 - 0.8 * dt;
      }
    }

    // joints: drop the seat belt on crash so the ragdoll is free
    if (this.crashed && this.seatJoint && !this.seatJoint.destroyed) this.seatJoint.destroyed = true;

    // --- measure ---------------------------------------------------------
    this.contacts = [this.rear, this.front].filter((b) => b.hasContact).length;
    this.airTime = this.contacts ? 0 : this.airTime + dt;
    const vx = this.chassis.vel.x;
    this.speed = Math.abs(vx);
    this.distance += vx * dt;
    this.maxDistance = Math.max(this.maxDistance, this.distance);

    // lean & pitch for the camera, smoothed so it does not jitter
    const targetLean = clamp(this.chassis.angle * 1.25, -1.1, 1.1);
    this.lean += (targetLean - this.lean) * Math.min(1, dt * 9);
    const targetPitch = clamp(this.torso.angle * 0.9 - vx * 0.006, -0.6, 0.6);
    this.pitch += (targetPitch - this.pitch) * Math.min(1, dt * 8);

    if (!this.crashed) this.checkCrash(before);
  }

  // Called immediately after the physics step with the pre-step head velocity, because
  // the solver has already cancelled the impact by the time we look at it.
  checkCrash(before) {
    const t = this.world.terrain;
    const head = this.head;
    if (before) {
      const headNow = head.pos.y - t.height(head.pos.x);
      const descending = before.headY - headNow > 0.0005;
      // head reached the ground this step at speed -> that is a Happy Wheels death
      if (descending && headNow < head.radius + 0.07 && before.headSpeed > 5.5) {
        return this.crash(before.headSpeed, 'head');
      }
      if (before.torsoContact && before.torsoSpeed > 8) return this.crash(before.torsoSpeed, 'torso');
    }
    // neck stretched too far (head separated from shoulders)
    const dx = head.pos.x - this.torso.pos.x;
    const dy = head.pos.y - this.torso.pos.y;
    if (Math.hypot(dx, dy) > 0.95) return this.crash(8, 'neck');
    // torso hit ground hard
    if (this.torso.hasContact && Math.hypot(this.torso.vel.x, this.torso.vel.y) > 9) return this.crash(9, 'torso');
    // upside down for a while
    if (Math.abs(this.chassis.angle) > 1.9 && this.speed < 2) {
      this.upsideDown = (this.upsideDown || 0) + 1 / 60;
      if (this.upsideDown > 0.7) return this.crash(4, 'flip');
    } else this.upsideDown = 0;
    // below the terrain (fell through)
    if (this.head.pos.y < t.height(this.head.pos.x) - 1.2) return this.crash(6, 'fall');
  }

  crash(impact, reason = 'head') {
    if (this.crashed) return;
    this.crashReason = reason;
    this.crashed = true;
    this.dead = true;
    this.crashTimer = 0;
    this.crashImpulse = impact;
    this.deaths = (this.deaths || 0) + 1;
    // scatter limbs
    for (const b of [this.head, this.armL, this.armR, this.legL, this.legR]) {
      b.vel.x += (Math.random() - 0.5) * 6 * Math.min(2, impact / 6);
      b.vel.y += 2 + Math.random() * 4;
      b.angVel += (Math.random() - 0.5) * 12;
    }
    // break the seat belt and the arm joints
    for (const j of this.joints) {
      if (j === this.seatJoint) continue;
      if (j.a.tag === 'torso' || j.a.tag === 'head' || j.a.tag === 'leg' || j.a.tag === 'arm') j.destroyed = true;
      else if (j.b.tag === 'head' || j.b.tag === 'leg' || j.b.tag === 'arm') j.destroyed = true;
    }
  }

  // world position of the eyes (meters) and the body orientation
  eye() {
    const h = this.head;
    const t = this.torso;
    return {
      x: h.pos.x + Math.cos(h.angle) * 0.03,
      y: h.pos.y + 0.02,
      angle: h.angle,
      torsoAngle: t.angle,
      lean: this.lean,
      pitch: this.pitch,
      speed: this.speed,
      air: this.airTime,
      dead: this.crashed,
      forward: Math.sign(this.chassis.vel.x) || 1,
    };
  }
}

function clamp(v, a, b) { return v < a ? a : v > b ? b : v; }
export { RIDER_KINDS, clamp };
