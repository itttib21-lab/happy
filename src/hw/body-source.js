// Box2D -> 3D body specs.
//
// Happy Wheels (and the JS remake) keeps the level in a Box2D world: static bodies for
// ramps/spikes/walls, dynamic ones for crates, wrecking balls, mines and the rider. This
// module walks that world defensively (there are several Box2D ports in the wild, and the
// game is obfuscated) and returns plain specs. Nothing here mutates the game world.

const CIRCLE = 0, POLY = 1;

function call(obj, names) {
  if (!obj) return undefined;
  for (const n of names) {
    const v = obj[n];
    if (typeof v === 'function') return v.call(obj);
    if (v !== undefined) return v;
  }
  return undefined;
}

export function getPos(body) {
  const p = call(body, ['GetPosition', 'GetWorldCenter', 'm_xf', 'xf', 'p', 'pos']);
  if (p && typeof p.x === 'number' && typeof p.y === 'number') return p;
  const wc = call(body, ['GetWorldCenter']);
  if (wc && typeof wc.x === 'number') return wc;
  return { x: 0, y: 0 };
}

export function getAngle(body) {
  const a = call(body, ['GetAngle', 'angle', 'a']);
  if (typeof a === 'number') return a;
  const xf = body?.m_xf || body?.xf;
  if (xf && typeof xf.angle === 'number') return xf.angle;
  const rot = xf?.q;
  if (rot && typeof rot.s === 'number' && typeof rot.c === 'number') return 2 * Math.atan2(rot.s, rot.c);
  return 0;
}

export function isStatic(body) {
  const t = call(body, ['GetType', 'type', 'm_type']);
  if (typeof t === 'number') return t === 0; // b2_staticBody
  if (body?.isStatic === true) return true;
  const m = call(body, ['GetMass', 'm_mass']);
  if (typeof m === 'number') return m <= 0.0001;
  return false;
}

function eachFixture(body, fn) {
  const list = call(body, ['GetFixtureList', 'm_fixtureList', 'fixtures', 'm_fixtures']);
  if (!list) return;
  if (Array.isArray(list)) { for (const f of list) fn(f); return; }
  let f = list;
  let guard = 0;
  while (f && guard++ < 64) {
    fn(f);
    f = call(f, ['GetNext', 'm_next', 'next']);
    if (f && f === list) break;
  }
}

function shapeVertices(shape) {
  const raw = call(shape, ['GetVertices', 'm_vertices', 'vertices', 'GetVertexList']);
  if (!raw) return null;
  const out = [];
  if (Array.isArray(raw)) {
    for (const v of raw) if (v && typeof v.x === 'number') out.push({ x: v.x, y: v.y });
  } else if (typeof raw === 'object' && typeof raw.length === 'number') {
    for (let i = 0; i < raw.length; i++) out.push({ x: raw[i].x, y: raw[i].y });
  }
  const count = call(shape, ['GetVertexCount', 'm_vertexCount', 'vertexCount']);
  if (typeof count === 'number' && out.length > count) out.length = count;
  return out.length >= 3 ? out : null;
}

// One spec per fixture (a body can be a chassis + two circles, etc.)
export function specsFromBody(body, opts = {}) {
  const pos = getPos(body);
  const angle = getAngle(body);
  const stat = isStatic(body);
  const specs = [];
  let i = 0;
  eachFixture(body, (fixture) => {
    const shape = call(fixture, ['GetShape', 'm_shape', 'shape']) || fixture;
    const type = call(shape, ['GetType', 'm_type', 'type']);
    const radius = call(shape, ['m_radius', 'radius']);
    const verts = shapeVertices(shape);
    const isCircle = type === 1 || (!verts && typeof radius === 'number' && radius > 0);
    if (isCircle && typeof radius === 'number' && radius > 0) {
      specs.push({ type: 'circle', radius, pos, angle, static: stat, index: i++ });
    } else if (verts) {
      specs.push({ type: 'poly', verts, pos, angle, static: stat, index: i++ });
    }
  });
  return specs;
}

// Enumerate the whole world. Supports b2World's linked list, GetBodyList(), and plain
// arrays (the local demo world, mocks, and other Box2D ports).
export function bodiesOf(world) {
  const out = [];
  if (!world) return out;
  const list = call(world, ['GetBodyList', 'm_bodyList', 'bodies', 'm_bodies']);
  if (!list) return out;
  if (Array.isArray(list)) {
    for (const b of list) if (b) out.push(b);
    return out;
  }
  let b = list;
  let guard = 0;
  const seen = new Set();
  while (b && guard++ < 6000) {
    if (seen.has(b)) break;
    seen.add(b);
    out.push(b);
    b = call(b, ['GetNext', 'm_next', 'next']);
  }
  return out;
}

// Distance from a point to a segment, used to catch walls / floors that are not boxes.
export function segmentDistance(px, py, ax, ay, bx, by) {
  const dx = bx - ax, dy = by - ay;
  const len2 = dx * dx + dy * dy;
  let t = len2 > 0 ? ((px - ax) * dx + (py - ay) * dy) / len2 : 0;
  t = Math.max(0, Math.min(1, t));
  const cx = ax + dx * t, cy = ay + dy * t;
  return Math.hypot(px - cx, py - cy);
}

// Nearest static surface in a direction: used for the "how close is the wall" probe
// and for placing the camera against geometry instead of inside it.
export function probeSurface(specs, x, y, angle, maxDist = 1.2) {
  const dx = Math.cos(angle), dy = Math.sin(angle);
  let best = maxDist;
  for (const s of specs) {
    if (!s.static) continue;
    if (s.type === 'poly') {
      const c = Math.cos(s.angle), sn = Math.sin(s.angle);
      const pts = s.verts.map((v) => ({
        x: s.pos.x + v.x * c - v.y * sn,
        y: s.pos.y + v.x * sn + v.y * c,
      }));
      for (let i = 0; i < pts.length; i++) {
        const a = pts[i], b = pts[(i + 1) % pts.length];
        const hit = raySegment(x, y, dx, dy, a.x, a.y, b.x, b.y);
        if (hit != null && hit < best) best = hit;
      }
    }
  }
  return best;
}

function raySegment(px, py, dx, dy, ax, ay, bx, by) {
  const ex = bx - ax, ey = by - ay;
  const den = dx * ey - dy * ex;
  if (Math.abs(den) < 1e-9) return null;
  const t = ((ax - px) * ey - (ay - py) * ex) / den;
  const u = ((ax - px) * dy - (ay - py) * dx) / den;
  if (t < 0 || u < 0 || u > 1) return null;
  return t;
}

export { CIRCLE, POLY };
