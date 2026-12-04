// Mini physics used by the playable demo (not by the real Happy Wheels mod).
// Planar rigid bodies with convex polygon colliders, sequential impulses, a 2D
// distance-joint solver for ragdoll limbs, and a ground height field. This is a
// simplified take on the model Happy Wheels itself is built on (Box2D).

const EPS = 1e-6;

export class V2 {
  constructor(x = 0, y = 0) {
    this.x = x;
    this.y = y;
  }
  static add(a, b) { return new V2(a.x + b.x, a.y + b.y); }
  static sub(a, b) { return new V2(a.x - b.x, a.y - b.y); }
  static mul(a, s) { return new V2(a.x * s, a.y * s); }
  static dot(a, b) { return a.x * b.x + a.y * b.y; }
  static rot(a, ang) {
    const c = Math.cos(ang), s = Math.sin(ang);
    return new V2(a.x * c - a.y * s, a.x * s + a.y * c);
  }
}

function boxVerts(hx, hy) {
  return [new V2(-hx, -hy), new V2(hx, -hy), new V2(hx, hy), new V2(-hx, hy)];
}

export class Body {
  constructor(opts = {}) {
    this.pos = opts.pos ? opts.pos.clone?.() ?? new V2(opts.pos.x, opts.pos.y) : new V2();
    this.angle = opts.angle || 0;
    this.vel = new V2();
    this.angVel = 0;
    this.force = new V2();
    this.torque = 0;
    this.mass = opts.mass || 0;
    this.invMass = this.mass > 0 ? 1 / this.mass : 0;
    this.inertia = opts.inertia || 0;
    this.invInertia = this.inertia > 0 ? 1 / this.inertia : 0;
    this.restitution = opts.restitution ?? 0.05;
    this.friction = opts.friction ?? 0.7;
    this.verts = opts.verts || boxVerts(0.3, 0.3);
    this.radius = opts.radius || 0; // circle radius (wheels)
    this.isCircle = !!opts.radius;
    this.tag = opts.tag || 'body';
    this.isGround = !!opts.isGround;
    this.owner = opts.owner || null;
    this.awake = true;
    this.destroyed = false;
    this.hasContact = false; // set by ground solver, used for dust / friction
  }

  get inertiaCircle() { return 0.5 * this.mass * this.radius * this.radius; }

  applyImpulse(ix, iy, px = this.pos.x, py = this.pos.y) {
    this.vel.x += ix * this.invMass;
    this.vel.y += iy * this.invMass;
    this.angVel += ((px - this.pos.x) * iy - (py - this.pos.y) * ix) * this.invInertia;
  }

  addForce(fx, fy, px = this.pos.x, py = this.pos.y) {
    this.force.x += fx;
    this.force.y += fy;
    this.torque += (px - this.pos.x) * fy - (py - this.pos.y) * fx;
  }

  worldVerts() {
    const c = Math.cos(this.angle), s = Math.sin(this.angle);
    return this.verts.map((v) => new V2(
      this.pos.x + v.x * c - v.y * s,
      this.pos.y + v.x * s + v.y * c,
    ));
  }
}

export function makeBox({ x, y, hx, hy, angle = 0, mass = 0, tag = 'box', friction = 0.7, restitution = 0.05 }) {
  const w = hx * 2, h = hy * 2;
  const inertia = mass > 0 ? (mass * (w * w + h * h)) / 12 : 0;
  return new Body({ pos: new V2(x, y), angle, mass, inertia, tag, friction, restitution, verts: boxVerts(hx, hy) });
}

// Kinematic body: no mass, but it is moved by hand and collides with the ground.
export function makeKinematicBox({ x, y, hx, hy, angle = 0, tag = 'kinematic' }) {
  const b = makeBox({ x, y, hx, hy, angle, mass: 0, tag });
  b.kinematic = true;
  b.isGround = false;
  return b;
}

export function makeCircle({ x, y, r, mass = 0, tag = 'circle', friction = 0.9, restitution = 0.2 }) {
  const body = new Body({ pos: new V2(x, y), radius: r, mass, tag, friction, restitution, verts: [] });
  body.inertia = body.inertiaCircle;
  body.invInertia = body.inertia > 0 ? 1 / body.inertia : 0;
  return body;
}

// Ground body: infinite plane at y=0. Terrain displacement is applied by the
// ground solver, so the Body itself is only here so riders can share one height field.
export class World {
  constructor(terrain) {
    this.terrain = terrain;
    this.bodies = [];
    this.joints = [];
    this.gravity = -19.5;
    this.time = 0;
    this.stepCount = 0;
    this.contacts = 0;
    this.groundBody = new Body({ pos: new V2(), isGround: true, mass: 0, tag: 'ground' });
    this.bodies.push(this.groundBody);
  }

  add(body) {
    this.bodies.push(body);
    return body;
  }

  remove(body) {
    body.destroyed = true;
    const i = this.bodies.indexOf(body);
    if (i >= 0) this.bodies.splice(i, 1);
  }

  addDistanceJoint(bodyA, anchorA, bodyB, anchorB, rest = null, opts = {}) {
    const joint = {
      a: bodyA,
      b: bodyB,
      la: anchorA.clone?.() ?? new V2(anchorA.x, anchorA.y),
      lb: anchorB.clone?.() ?? new V2(anchorB.x, anchorB.y),
      rest: rest ?? null,
      stiffness: opts.stiffness ?? 1,
      kind: opts.kind || 'distance',
      destroyed: false,
    };
    this.joints.push(joint);
    return joint;
  }

  wakeAll() {
    for (const b of this.bodies) b.awake = true;
  }

  step(dt) {
    const h = 1 / 60;
    const steps = Math.min(3, Math.max(1, Math.round(dt / h)));
    const sub = dt / steps;
    for (let i = 0; i < steps; i++) this.substep(sub);
  }

  substep(dt) {
    this.time += dt;
    this.stepCount++;
    const bodies = this.bodies;
    const t = this.terrain;

    // --- integrate forces (gravity + user forces) -------------------------
    for (const b of bodies) {
      if (b.mass <= 0 || b.destroyed) continue;
      b.vel.x += (b.force.x * b.invMass + 0) * dt;
      b.vel.y += (b.force.y * b.invMass + this.gravity) * dt;
      b.angVel += b.torque * b.invInertia * dt;
      b.force.x = 0;
      b.force.y = 0;
      b.torque = 0;
    }

    // --- position integration + ground contact ---------------------------
    const iters = 6;
    for (let it = 0; it < iters; it++) {
      for (const b of bodies) {
        if (b.mass <= 0 || b.destroyed) continue;
        this.solveGround(b, dt, it);
      }
      for (const b of bodies) if (b._solvedThisStep) { } // no-op: keep the loop order readable
      // joints
      for (const j of this.joints) {
        if (j.destroyed) continue;
        this.solveDistance(j, dt);
      }
      if (it === 0) for (const b of bodies) b._jnAcc = 0;
    }

    for (const b of bodies) {
      if (b.destroyed) continue;
      const pinned = b.mass <= 0 && b.isGround !== true;
      if (b.mass <= 0) continue;
      b.pos.x += b.vel.x * dt;
      b.pos.y += b.vel.y * dt;
      b.angle += b.angVel * dt;
      // cheap damping so things settle
      b.vel.x *= 0.999;
      b.angVel *= 0.998;
    }

    // clamp to avoid explosions after extreme crashes
    for (const b of bodies) {
      if (b.mass <= 0) continue;
      const v = Math.hypot(b.vel.x, b.vel.y);
      if (v > 90) { b.vel.x *= 90 / v; b.vel.y *= 90 / v; }
      if (Math.abs(b.angVel) > 45) b.angVel = Math.sign(b.angVel) * 45;
    }
  }

  // Ground contact against the height field's local tangent plane.
  // Normal impulses accumulate over the iterations so Coulomb friction has a sane
  // budget; the tangential mass matrix includes the rotational term (that term is
  // what makes a wheel roll instead of sliding, and leaving it out makes bikes
  // shoot backwards — the classic 2D vehicle bug).
  solveGround(body, dt, iter) {
    const t = this.terrain;
    let pen = 0;
    let px = 0;

    if (body.isCircle) {
      const gy = t.height(body.pos.x);
      pen = gy + body.radius - body.pos.y;
      if (pen <= 0) return;
      px = body.pos.x;
    } else {
      let deepest = 0, at = 0;
      for (const v of body.verts) {
        const wx = body.pos.x + (v.x * Math.cos(body.angle) - v.y * Math.sin(body.angle));
        const wy = body.pos.y + (v.x * Math.sin(body.angle) + v.y * Math.cos(body.angle));
        const d = t.height(wx) - wy;
        if (d > deepest) { deepest = d; at = wx; }
      }
      if (deepest <= 0) return;
      pen = deepest;
      px = at;
    }

    body.hasContact = true;
    this.contacts++;

    const [sx] = t.slope(px);
    const n = new V2(-sx, 1);
    const nl = Math.hypot(n.x, n.y) || 1;
    n.x /= nl;
    n.y /= nl;
    const tng = new V2(-n.y, n.x);

    // contact point on the surface, and the arm from the center of mass
    let cpx, cpy;
    if (body.isCircle) {
      cpx = body.pos.x - n.x * body.radius;
      cpy = body.pos.y - n.y * body.radius;
    } else {
      cpx = px;
      cpy = t.height(px);
    }
    const rx = cpx - body.pos.x;
    const ry = cpy - body.pos.y;

    // positional correction, spread over iterations (only near the surface)
    const corr = Math.min(pen, 0.8) * 0.35 / (iter + 1);
    body.pos.x += n.x * corr;
    body.pos.y += n.y * corr;

    const vpx = body.vel.x - body.angVel * ry;
    const vpy = body.vel.y + body.angVel * rx;
    const vn = vpx * n.x + vpy * n.y;

    const rn = rx * n.y - ry * n.x;
    const kn = body.invMass + rn * rn * body.invInertia;
    if (kn <= 0) return;

    let jn = 0;
    if (vn < 0) {
      const e = vn < -3.5 ? body.restitution : 0;
      jn = (-(1 + e) * vn) / kn;
      body.applyImpulse(n.x * jn, n.y * jn, cpx, cpy);
      body._jnAcc = (body._jnAcc || 0) + jn;
    }
    // support budget: this step's normal impulse plus what gravity demands,
    // so a resting wheel still gets friction
    const support = Math.abs(this.gravity) * body.mass * dt;
    const maxF = body.friction * Math.max(body._jnAcc || 0, support, jn);

    // tangential slip
    const vt = vpx * tng.x + vpy * tng.y;
    const rt = rx * tng.y - ry * tng.x;
    const kt = body.invMass + rt * rt * body.invInertia;
    if (kt > 0 && maxF > 0) {
      let jt = -vt / kt;
      if (jt > maxF) jt = maxF;
      else if (jt < -maxF) jt = -maxF;
      body.applyImpulse(tng.x * jt, tng.y * jt, cpx, cpy);
    }

    if (body.isCircle) body.angVel *= 0.997;
  }

  // PBD-style distance joint: remove relative velocity along the link, then correct
  // the length. Pure positional projection is far more stable than a stiff spring at
  // 60 Hz, and it is what keeps ragdoll limbs attached instead of exploding.
  solveDistance(joint, dt) {
    const a = joint.a, b = joint.b;
    if (a.destroyed || b.destroyed) return;
    if (a.mass <= 0 && b.mass <= 0) return;
    const pa = V2.add(a.pos, V2.rot(joint.la, a.angle));
    const pb = V2.add(b.pos, V2.rot(joint.lb, b.angle));
    const d = V2.sub(pb, pa);
    const len = Math.hypot(d.x, d.y) || 1e-6;
    const n = new V2(d.x / len, d.y / len);
    const rest = joint.rest ?? 0;
    const C = len - rest;

    const ra = V2.sub(pa, a.pos);
    const rb = V2.sub(pb, b.pos);

    // velocity projection along the link
    const rel = V2.sub(
      new V2(b.vel.x - b.angVel * rb.y, b.vel.y + b.angVel * rb.x),
      new V2(a.vel.x - a.angVel * ra.y, a.vel.y + a.angVel * ra.x),
    );
    const vn = V2.dot(rel, n);
    const wsum = a.invMass + b.invMass;
    if (wsum <= 0) return;
    const j = -vn / wsum * (joint.stiffness ?? 1);
    if (a.mass > 0) { a.vel.x -= n.x * j * a.invMass; a.vel.y -= n.y * j * a.invMass; }
    if (b.mass > 0) { b.vel.x += n.x * j * b.invMass; b.vel.y += n.y * j * b.invMass; }

    // length correction, clamped so a bad frame cannot teleport anything
    if (Math.abs(C) > 1e-4) {
      const corr = Math.max(-0.35, Math.min(0.35, C * 0.5));
      if (a.mass > 0) { a.pos.x += n.x * corr * (a.invMass / wsum); a.pos.y += n.y * corr * (a.invMass / wsum); }
      if (b.mass > 0) { b.pos.x -= n.x * corr * (b.invMass / wsum); b.pos.y -= n.y * corr * (b.invMass / wsum); }
    }
  }
}
