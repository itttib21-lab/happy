// Built-in levels for the mod.
//
// A Happy Wheels level is a flat list of Box2D fixtures. These are hand-drawn in the same
// coordinate space (meters, y up) and serialised the way HWorld (src/hw/world.js) expects,
// so the 3D mirror, the ground probe and the demo all read them identically.

const P = (...pts) => pts.map(([x, y]) => ({ x, y }));

function box(x, y, hx, hy, style = 'wood', angle = 0) {
  return {
    type: 'poly',
    verts: P([-hx, -hy], [hx, -hy], [hx, hy], [-hx, hy]),
    pos: { x, y },
    angle,
    style,
  };
}

function circle(x, y, r, style = 'ball') {
  return { type: 'circle', radius: r, pos: { x, y }, angle: 0, style };
}

function spikes(x, y, n, len = 0.42, h = 0.6) {
  const out = [];
  for (let i = 0; i < n; i++) {
    out.push({
      type: 'poly',
      verts: P([-len / 2, 0], [len / 2, 0], [0, h]),
      pos: { x: x + i * len, y },
      angle: 0,
      style: 'spike',
    });
  }
  return out;
}

// a smooth chain of static segments, so hills are rideable instead of stair-stepped
function hill(points, style = 'wood') {
  const out = [];
  for (let i = 0; i < points.length - 1; i++) {
    const [x1, y1] = points[i];
    const [x2, y2] = points[i + 1];
    const cx = (x1 + x2) / 2;
    const cy = (y1 + y2) / 2;
    const len = Math.hypot(x2 - x1, y2 - y1);
    const ang = Math.atan2(y2 - y1, x2 - x1);
    out.push(box(cx, cy, len / 2, 0.35, style, ang));
  }
  return out;
}

// ---------------------------------------------------------------- level 1
export function levelHappyGreenHills() {
  const shapes = [];

  // rolling start: long, gentle, forgiving
  const pts = [];
  for (let x = -50; x <= 34; x += 3) {
    pts.push([x, 0.4 + Math.sin((x + 50) * 0.055) * 1.4 + Math.sin(x * 0.021) * 0.8]);
  }
  pts.push([40, -2.2]);
  shapes.push(...hill(pts));

  // first ramp + gap
  shapes.push(...hill([[40, -2.2], [46, -0.4], [49, 0.2]], 'metal'));
  shapes.push(...spikes(44, -2.0, 8, 0.42, 0.7));
  shapes.push(...hill([[54, -1.6], [62, 0.6], [68, 0.2]]));

  // plank bridge with one missing plank
  for (let i = 0; i < 11; i++) {
    if (i === 5) continue;
    shapes.push(box(70 + i * 1.5, 2.4, 0.65, 0.14, 'wood'));
  }
  shapes.push(box(69.2, 1.9, 0.4, 0.5, 'metal'));
  shapes.push(box(84.8, 1.9, 0.4, 0.5, 'metal'));

  // the big drop
  shapes.push(...hill([[86, 0.2], [92, -6.5], [104, -7.4]]));
  shapes.push(...spikes(95, -7.0, 9, 0.44, 0.9));

  // loop supports
  for (let i = 0; i < 14; i++) {
    const a = (i / 14) * Math.PI * 1.35 - 0.2;
    shapes.push(box(118 + Math.cos(a) * 7, -6.4 + Math.sin(a) * 7, 0.4, 0.3, 'metal', a + Math.PI / 2));
  }

  // finish table
  shapes.push(...hill([[132, -4.0], [140, 0.6], [152, 1.0]]));
  shapes.push(box(142, 4.2, 0.35, 3.6, 'metal'));
  shapes.push(box(158, 4.2, 0.35, 3.6, 'metal'));
  shapes.push(box(150, 7.6, 16.4, 0.35, 'wood'));
  shapes.push({
    type: 'poly',
    verts: P([-7, 0], [7, 0], [7, 3], [-7, 3]),
    pos: { x: 150, y: 5.2 },
    angle: 0,
    style: 'finish',
  });

  shapes.push(circle(30, 9, 1.1, 'ball'));
  shapes.push(circle(112, 8, 1.4, 'ball'));

  return {
    id: 'happy-green-hills-3d',
    name: 'Happy Green Hills — 3D',
    author: 'arena',
    startX: -46,
    startY: 3.0,
    finishX: 150,
    finishY: 9.0,
    floorAtStart: 0.4,
    bounds: { minX: -70, maxX: 180, minY: -40, maxY: 40 },
    shapes,
  };
}

// ---------------------------------------------------------------- level 2
export function levelSpikeFactory() {
  const shapes = [];
  shapes.push(box(-22, 0.4, 18, 0.4, 'metal'));
  shapes.push(box(-4, 0.4, 3, 0.4, 'metal'));

  for (let r = 0; r < 4; r++) {
    const x = 2 + r * 20;
    shapes.push(box(x, 0.4, 6, 0.4, 'metal'));
    shapes.push(...spikes(x - 5, 0.8, 10, 0.42, 0.9 + r * 0.1));
    shapes.push(box(x + 8, 1.6, 1.5, 0.3, 'wood'));
  }

  // conveyor of rollers
  for (let i = 0; i < 13; i++) shapes.push(circle(86 - i * 2.4, 1.7, 0.55, 'metal'));

  // crusher corridor
  shapes.push(box(104, 0.4, 8, 0.4, 'metal'));
  shapes.push(box(104, 13, 3.2, 5, 'metal'));
  shapes.push(...spikes(100, 0.9, 9, 0.42, 1.1));

  shapes.push(box(124, 1.0, 9, 0.6, 'metal'));
  shapes.push(box(124, 9, 8, 0.4, 'wood'));
  shapes.push({
    type: 'poly',
    verts: P([-5, 0], [5, 0], [5, 2], [-5, 2]),
    pos: { x: 124, y: 9.4 },
    angle: 0,
    style: 'finish',
  });

  return {
    id: 'spike-factory-3d',
    name: 'Spike Factory — 3D',
    author: 'arena',
    startX: -30,
    startY: 2.2,
    finishX: 124,
    finishY: 11.4,
    floorAtStart: 0.8,
    bounds: { minX: -50, maxX: 150, minY: -20, maxY: 40 },
    shapes,
  };
}

// ---------------------------------------------------------------- level 3
export function levelRooftops() {
  const shapes = [];
  let x = -30;
  let y = 4;
  for (let i = 0; i < 11; i++) {
    const w = 8 + (i % 3) * 2;
    shapes.push(box(x + w / 2, y, w / 2, 0.5, 'wood'));
    shapes.push(box(x + w / 2 + 1.4, y + 1.4, 1.1, 0.9, 'metal'));
    x += w + 3.4;
    y += i % 3 === 0 ? -1.6 : 1.0;
  }

  // crane
  shapes.push(box(40, y + 7, 0.5, 7, 'metal'));
  shapes.push(box(49, y + 14, 9.5, 0.4, 'metal'));
  shapes.push(circle(58, y + 9.6, 1.5, 'ball'));
  shapes.push(box(58, y + 12.4, 0.1, 2.6, 'metal'));

  shapes.push(box(118, 6, 11, 0.5, 'wood'));
  shapes.push({
    type: 'poly',
    verts: P([-5, 0], [5, 0], [5, 2], [-5, 2]),
    pos: { x: 118, y: 6.5 },
    angle: 0,
    style: 'finish',
  });

  return {
    id: 'rooftops-3d',
    name: 'Rooftops — 3D',
    author: 'arena',
    startX: -26,
    startY: 6.2,
    finishX: 118,
    finishY: 8.6,
    floorAtStart: 4.5,
    bounds: { minX: -50, maxX: 150, minY: -20, maxY: 60 },
    shapes,
  };
}

// ---------------------------------------------------------------- level 4
export function levelConstruction() {
  const shapes = [];
  // a builder's site: girders, a lift, a gap, then the lunch table
  shapes.push(...hill([[-40, 0.5], [-30, 0.6], [-22, 1.2]], 'metal'));
  shapes.push(box(-18, 1.6, 2.4, 0.3, 'wood', 0.2));
  shapes.push(box(-12, 2.4, 2.0, 0.3, 'wood', -0.15));
  shapes.push(box(-6, 3.2, 1.6, 0.3, 'wood', 0.1));

  // girders over a pit
  for (let i = 0; i < 6; i++) {
    shapes.push(box(2 + i * 6, 4.6 + Math.sin(i) * 1.2, 2.6, 0.22, 'metal'));
  }
  shapes.push(...spikes(-4, -4.0, 22, 0.5, 2.2));
  shapes.push(box(0, -4.6, 40, 0.4, 'metal'));

  // crates to hit
  shapes.push(box(40, 6.0, 0.6, 0.6, 'crate'));
  shapes.push(box(42, 6.6, 0.6, 0.6, 'crate'));

  // ramp to the finish scaffold
  shapes.push(...hill([[46, 5.4], [56, 8.4], [64, 9.0]], 'wood'));
  shapes.push(box(70, 9.2, 6, 0.4, 'wood'));
  shapes.push(box(76, 6.6, 0.35, 2.6, 'metal'));
  shapes.push(box(87, 6.6, 0.35, 2.6, 'metal'));
  shapes.push(box(81.5, 12.4, 8.5, 0.35, 'metal'));
  shapes.push({
    type: 'poly',
    verts: P([-4.5, 0], [4.5, 0], [4.5, 2.2], [-4.5, 2.2]),
    pos: { x: 81.5, y: 9.6 },
    angle: 0,
    style: 'finish',
  });

  return {
    id: 'construction-3d',
    name: 'Construction — 3D',
    author: 'arena',
    startX: -36,
    startY: 2.2,
    finishX: 81.5,
    finishY: 11.8,
    floorAtStart: 0.6,
    bounds: { minX: -50, maxX: 110, minY: -20, maxY: 40 },
    shapes,
  };
}

export function levels() {
  return [levelHappyGreenHills(), levelSpikeFactory(), levelRooftops(), levelConstruction()];
}

export function levelById(id) {
  const all = levels();
  return all.find((l) => l.id === id) || all[0];
}
