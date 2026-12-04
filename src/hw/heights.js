// Height field built from a level's static fixtures.
//
// Happy Wheels levels are made of Box2D fixtures, not a terrain function. The 3D view and
// the mod's own rider need two cheap queries: "how high is the ground at x" and "how steep
// is it here". Both come from ray-casting straight down onto the static polygons.

export class FixtureTerrain {
  constructor(level) {
    this.level = level || { shapes: [] };
    this.polys = [];
    this.floorY = level?.floorAtStart ?? 0;
    this.hills = true;
    for (const s of this.level.shapes || []) {
      if (s.type !== 'poly' || s.transparent) continue;
      const c = Math.cos(s.angle || 0), sn = Math.sin(s.angle || 0);
      const pts = s.verts.map((v) => ({
        x: s.pos.x + v.x * c - v.y * sn,
        y: s.pos.y + v.x * sn + v.y * c,
      }));
      if (pts.length < 2) continue;
      // skip the finish banner (it is a wall, not a floor)
      if (s.style === 'finish') continue;
      this.polys.push(pts);
    }
    this.cache = new Map();
  }

  // All surfaces crossing x. A level can stack them (bridge over a road), which a
  // height field cannot represent, so `height` picks the one nearest the reference
  // point (the rider's / camera's y) instead of blindly taking the topmost.
  surfacesAt(x) {
    const out = [];
    for (const pts of this.polys) {
      for (let i = 0; i < pts.length; i++) {
        const a = pts[i];
        const b = pts[(i + 1) % pts.length];
        if ((a.x - x) * (b.x - x) > 0) continue;
        const dx = b.x - a.x;
        const t = Math.abs(dx) < 1e-9 ? 0 : (x - a.x) / dx;
        if (t < 0 || t > 1) continue;
        out.push(a.y + (b.y - a.y) * t);
      }
    }
    return out.length ? out : [this.floorY];
  }

  height(x, z = 0) {
    const list = this.surfacesAt(x);
    const ref = (this.refY ?? this.floorY) + 0.35;
    let below = -Infinity;
    let lowest = Infinity;
    for (const y of list) {
      if (y < lowest) lowest = y;
      if (y <= ref && y > below) below = y;
    }
    return below === -Infinity ? lowest : below;
  }

  slope(x, z = 0) {
    const e = 0.12;
    const h1 = this.height(x + e, z);
    const h0 = this.height(x - e, z);
    return [(h1 - h0) / (2 * e), 0];
  }
}

// Build the default height field for a level id.
export function terrainFor(level) {
  return new FixtureTerrain(level);
}
