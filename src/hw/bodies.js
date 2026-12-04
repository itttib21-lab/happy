// Turns raw spec objects from body-source.js into three.js meshes.

import * as THREE from 'three';

const PALETTE = {
  wood: { color: 0x9b6b3d, rough: 0.82, metal: 0.0 },
  crate: { color: 0xb08239, rough: 0.85, metal: 0.0 },
  metal: { color: 0x9aa4ad, rough: 0.42, metal: 0.65 },
  spike: { color: 0xc8d0d8, rough: 0.28, metal: 0.8 },
  ball: { color: 0x585d66, rough: 0.35, metal: 0.8 },
  hazard: { color: 0x353a41, rough: 0.5, metal: 0.4 },
  pad: { color: 0xc9a227, rough: 0.6, metal: 0.3 },
  rider: { color: 0xd2452f, rough: 0.5, metal: 0.2 },
};

const cache = new Map();

function materialFor(styleKey, colorOverride) {
  const key = `${styleKey}|${colorOverride ?? ''}`;
  if (cache.has(key)) return cache.get(key);
  const s = PALETTE[styleKey] || PALETTE.wood;
  const m = new THREE.MeshStandardMaterial({
    color: colorOverride != null ? new THREE.Color(colorOverride) : new THREE.Color(s.color),
    roughness: s.rough,
    metalness: s.metal,
    flatShading: false,
  });
  cache.set(key, m);
  return m;
}

// Extrude a 2D polygon (Box2D coords) along Z, with real caps.
export function polyGeometry(verts, depth, bevel = 0.02) {
  const shape = new THREE.Shape();
  shape.moveTo(verts[0].x, verts[0].y);
  for (let i = 1; i < verts.length; i++) shape.lineTo(verts[i].x, verts[i].y);
  shape.closePath();
  const g = new THREE.ExtrudeGeometry(shape, {
    depth,
    bevelEnabled: bevel > 0,
    bevelThickness: bevel,
    bevelSize: bevel,
    bevelSegments: 1,
    curveSegments: 2,
  });
  g.translate(0, 0, -depth / 2);
  g.computeVertexNormals();
  return g;
}

export function circleGeometry(radius, depth) {
  const g = new THREE.CylinderGeometry(radius, radius, depth, Math.max(8, Math.round(12 + radius * 8)));
  g.rotateX(Math.PI / 2);
  return g;
}

export function spikeGeometry(hx, hy, depth) {
  // Happy Wheels spike sets are thin isosceles triangles: build from the fixture box
  const g = new THREE.ConeGeometry(Math.max(hx, 0.06), hy * 2, 4, 1);
  g.rotateY(Math.PI / 4);
  g.scale(1, 1, Math.max(0.6, depth / (hy * 2)));
  return g;
}

export function meshForSpec(spec, { depth = 3.4, styleKey = 'wood', color = null, style = {} } = {}) {
  const mat = materialFor(styleKey, color);
  let geo;
  let mesh;
  if (spec.type === 'circle') {
    geo = circleGeometry(spec.radius, style.thin ? Math.min(depth, spec.radius * 2.4) : depth);
  } else if (style.spike) {
    // use the real triangle from the fixture; cone is only a fallback
    geo = spec.verts.length === 3
      ? polyGeometry(spec.verts, Math.min(depth, 0.5), 0)
      : spikeGeometry(0.14, 0.3, depth);
  } else {
    geo = polyGeometry(spec.verts, depth, style.bevel ?? 0.02);
  }
  mesh = new THREE.Mesh(geo, mat);
  mesh.castShadow = true;
  mesh.receiveShadow = true;
  mesh.userData.spec = spec;
  mesh.position.set(spec.pos.x, spec.pos.y, style.z || 0);
  mesh.rotation.z = spec.angle;
  return mesh;
}

export function disposeGeometry(mesh) {
  if (mesh?.geometry) mesh.geometry.dispose();
}

export { PALETTE };
