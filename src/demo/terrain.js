// Terrain height field for the demo. In Happy Wheels the ground is whatever static
// Box2D fixtures the level has, so in game the height field is replaced by a floor
// probe (src/hw/heights.js). The 3D view only needs `height(x, z)` and `slope(x, z)`.

export class Terrain {
  constructor() {
    this.hills = true;
    this.scale = 1;
    // A coarse analytic hill set is plenty: the 3D view samples it under the ground grid.
  }

  height(x, z = 0) {
    if (!this.hills) return 0;
    const h =
      1.8 * Math.sin(x * 0.031 + 0.7) * Math.cos(z * 0.043 - 0.4) +
      0.7 * Math.sin(x * 0.083 - 1.9) * Math.sin(z * 0.071 + 0.3) +
      0.22 * Math.sin(x * 0.23 + z * 0.19) +
      0.09 * Math.cos(x * 0.41 - z * 0.37 + 2.0);
    return h * this.scale;
  }

  slope(x, z = 0) {
    if (!this.hills) return [0, 0];
    const e = 0.05;
    const dx = (this.height(x + e, z) - this.height(x - e, z)) / (2 * e);
    const dz = (this.height(x, z + e) - this.height(x, z - e)) / (2 * e);
    return [dx, dz];
  }
}

// Flat height field keeps a demo level honest when hills are switched off.
export class FlatTerrain extends Terrain {
  height() { return 0; }
  slope() { return [0, 0]; }
}
