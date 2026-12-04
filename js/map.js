'use strict';
/*
  map.js: процедурная генерация мира (континент, провинции-гексы, рельеф),
  рёбра карты и расстановка стартовых государств.
*/
var CE = (typeof globalThis !== 'undefined') ? (globalThis.CE = globalThis.CE || {}) : {};

CE.MAP_SIZES = {
  small: { cols: 26, rows: 15, label: 'Малая' },
  medium: { cols: 34, rows: 20, label: 'Средняя' },
  large: { cols: 42, rows: 25, label: 'Большая' }
};

CE.worldDims = function (cols, rows) {
  const S = CE.HEX_SIZE;
  return {
    w: CE.SQ3 * S * (cols + 0.5) + 2 * CE.PAD,
    h: 1.5 * S * (rows - 1) + 2 * S + 2 * CE.PAD
  };
};

CE.generateWorld = function (opts) {
  const cols = opts.cols, rows = opts.rows, seed = (opts.seed >>> 0);
  const N = cols * rows;
  const dims = CE.worldDims(cols, rows);
  let world = null, last = null;

  for (let attempt = 0; attempt < 10 && !world; attempt++) {
    const sd = (seed + attempt * 7919) >>> 0;
    const rng = CE.mulberry32(sd);

    // Поля возвышенности и влажности
    const elev = new Float32Array(N), moist = new Float32Array(N);
    for (let r = 0; r < rows; r++) {
      for (let c = 0; c < cols; c++) {
        const i = r * cols + c;
        const p = CE.hexCenter(c, r);
        const nx = p.x * 0.0042, ny = p.y * 0.0060;
        const rx = (p.x - dims.w / 2) / (dims.w * 0.52);
        const ry = (p.y - dims.h / 2) / (dims.h * 0.52);
        const rr = Math.sqrt(rx * rx + ry * ry);
        const fall = CE.clamp((rr - 0.60) / 0.40, 0, 1);
        elev[i] = CE.fbm(nx, ny, sd, 4) * 0.95 + 0.08 - fall * fall * 0.62;
        moist[i] = CE.fbm(nx * 1.7 + 31.3, ny * 1.7 + 17.7, sd + 555, 3);
      }
    }

    // Подбор порога суши
    let thresh = 0.56, landMask = null, landCount = 0, cc = 0;
    for (let t = 0; t < 5; t++) {
      landMask = new Uint8Array(N);
      landCount = 0;
      for (let i = 0; i < N; i++) {
        if (elev[i] > thresh) { landMask[i] = 1; landCount++; }
      }
      const ratio = landCount / N;
      if (ratio > 0.50) { thresh += 0.05; continue; }
      if (ratio < 0.30) { thresh -= 0.05; continue; }
      cc = CE.largestCC(landMask, cols, rows);
      if (cc < landCount * 0.72) { thresh += 0.03; continue; }
      break;
    }
    if (!landMask) {
      landMask = new Uint8Array(N);
      for (let i = 0; i < N; i++) landMask[i] = elev[i] > thresh ? 1 : 0;
      landCount = 0;
      for (let i = 0; i < N; i++) landCount += landMask[i];
    }

    const cand = { landMask, landCount, thresh, cc, sd, elev, moist, cols, rows, dims, rng };
    const ok = landCount > 60 && cc >= landCount * 0.65;
    if (ok) world = CE._buildWorld(cand);
    if (!world) last = cand;
  }
  if (!world) world = CE._buildWorld(last); // крайний случай — принимаем что есть
  return world;
};

CE.largestCC = function (landMask, cols, rows) {
  const N = cols * rows;
  const seen = new Uint8Array(N);
  let best = 0;
  const stack = [];
  for (let i = 0; i < N; i++) {
    if (!landMask[i] || seen[i]) continue;
    let size = 0;
    stack.length = 0; stack.push(i); seen[i] = 1;
    while (stack.length) {
      const cur = stack.pop(); size++;
      const col = cur % cols, row = (cur - col) / cols;
      const nbs = CE.neighborsIn(cols, rows, col, row);
      for (const nb of nbs) {
        const j = nb[1] * cols + nb[0];
        if (landMask[j] && !seen[j]) { seen[j] = 1; stack.push(j); }
      }
    }
    if (size > best) best = size;
  }
  return best;
};

CE._buildWorld = function (cand) {
  const { cols, rows, landMask, thresh, sd, elev, moist, dims } = cand;
  const rng = CE.mulberry32((sd ^ 0x5eed) >>> 0);
  const N = cols * rows;
  const hexes = new Array(N);

  for (let r = 0; r < rows; r++) {
    for (let c = 0; c < cols; c++) {
      const i = r * cols + c;
      const p = CE.hexCenter(c, r);
      const land = landMask[i] === 1;
      let terrain = 0;
      if (land) {
        const e = elev[i];
        if (e > thresh + 0.13) terrain = 3;
        else if (e > thresh + 0.06) terrain = 2;
        else terrain = moist[i] > 0.58 ? 1 : 0;
      }
      // прибрежность
      let coastal = false;
      const nbs = CE.neighborsIn(cols, rows, c, r);
      if (nbs.length < 6) coastal = true;
      else {
        for (const nb of nbs) {
          if (!landMask[nb[1] * cols + nb[0]]) { coastal = true; break; }
        }
      }
      hexes[i] = {
        i: i, col: c, row: r, x: p.x, y: p.y,
        corners: CE.hexCorners(p.x, p.y),
        neighbors: nbs.map(nb => nb[1] * cols + nb[0]),
        land: land ? 1 : 0,
        terrain: terrain,
        coastal: coastal ? 1 : 0,
        dev: 1,
        owner: -1,      // -1 = вода/не назначено
        culture: -1,    // страна-источник культуры (для восстаний)
        capital: -1,    // id страны, если здесь столица
        name: land ? CE.Names.province(rng) : '',
        builtTurn: -99
      };
    }
  }

  // уникальные рёбра (топология статична)
  const edges = [];
  const seenE = new Set();
  for (let i = 0; i < N; i++) {
    for (const j of hexes[i].neighbors) {
      const key = i < j ? i + ':' + j : j + ':' + i;
      if (!seenE.has(key)) { seenE.add(key); edges.push([i, j]); }
    }
  }

  let landCount = 0;
  for (let i = 0; i < N; i++) landCount += hexes[i].land;

  return {
    cols: cols, rows: rows, seed: sd,
    worldW: dims.w, worldH: dims.h,
    hexes: hexes, edges: edges, landCount: landCount
  };
};

// ------------------------------------------------------------------ Расстановка государств
CE.planCountries = function (world, nCountries, rng) {
  const cols = world.cols, rows = world.rows;
  const land = [];
  for (let i = 0; i < world.hexes.length; i++) if (world.hexes[i].land) land.push(i);

  let n = Math.max(2, Math.min(nCountries, Math.floor(land.length / 4)));
  if (land.length < 12) n = 2;

  // Столицы: алгоритм самой дальней точки
  const capitals = [];
  let first = land[Math.floor(rng() * land.length) % land.length];
  capitals.push(first);
  while (capitals.length < n) {
    let bestI = -1, bestD = -1;
    for (const i of land) {
      if (capitals.indexOf(i) >= 0) continue;
      let dmin = Infinity;
      const h = world.hexes[i];
      for (const cIdx of capitals) {
        const ch = world.hexes[cIdx];
        const d = (h.x - ch.x) * (h.x - ch.x) + (h.y - ch.y) * (h.y - ch.y);
        if (d < dmin) dmin = d;
      }
      if (dmin > bestD) { bestD = dmin; bestI = i; }
    }
    if (bestI < 0) break;
    capitals.push(bestI);
  }
  n = capitals.length;

  // Цели роста
  const base = Math.floor(land.length / n);
  const targets = [];
  for (let i = 0; i < n; i++) targets.push(Math.max(3, Math.round(base * (0.7 + rng() * 0.6))));

  const owner = new Int16Array(world.hexes.length).fill(-1);
  const provs = [];
  const queues = [];
  for (let i = 0; i < n; i++) {
    owner[capitals[i]] = i;
    provs.push([capitals[i]]);
    queues.push([capitals[i]]);
  }

  // Round-robin рост
  let progress = true, guard = 0;
  while (progress && guard++ < 500) {
    progress = false;
    for (let ci = 0; ci < n; ci++) {
      while (provs[ci].length < targets[ci] && queues[ci].length) {
        const h = queues[ci].shift();
        for (const nb of world.hexes[h].neighbors) {
          if (world.hexes[nb].land && owner[nb] === -1) {
            owner[nb] = ci;
            provs[ci].push(nb);
            queues[ci].push(nb);
            progress = true;
            if (provs[ci].length >= targets[ci]) break;
          }
        }
      }
    }
  }

  // Незанятые сушу (острова, анклавы) — многоисточниковый BFS от владельцев
  const unassigned = [];
  for (const i of land) if (owner[i] === -1) unassigned.push(i);
  if (unassigned.length) {
    let frontier = [];
    for (const i of land) if (owner[i] >= 0) frontier.push(i);
    const distTo = new Int16Array(world.hexes.length).fill(-1);
    let q = frontier.slice();
    for (const i of q) distTo[i] = owner[i];
    while (q.length) {
      const next = [];
      for (const cur of q) {
        for (const nb of world.hexes[cur].neighbors) {
          if (!world.hexes[nb].land) continue;
          if (distTo[nb] !== -1) continue;
          distTo[nb] = distTo[cur];
          if (owner[nb] === -1) { owner[nb] = distTo[nb]; next.push(nb); }
          else next.push(nb);
        }
      }
      q = next;
    }
    // Оставшиеся необслуженные компоненты (острова) — ближащей стране по столичной дистанции
    const remaining = unassigned.filter(i => owner[i] === -1);
    if (remaining.length) {
      const seenR = new Set();
      for (const start of remaining) {
        if (seenR.has(start)) continue;
        // компонента
        const comp = [];
        const stack = [start];
        seenR.add(start);
        while (stack.length) {
          const cur = stack.pop();
          comp.push(cur);
          for (const nb of world.hexes[cur].neighbors) {
            if (world.hexes[nb].land && owner[nb] === -1 && !seenR.has(nb)) {
              seenR.add(nb); stack.push(nb);
            }
          }
        }
        let cx = 0, cy = 0;
        for (const i of comp) { cx += world.hexes[i].x; cy += world.hexes[i].y; }
        cx /= comp.length; cy /= comp.length;
        let bestC = 0, bestD = Infinity;
        for (let ci = 0; ci < n; ci++) {
          const ch = world.hexes[capitals[ci]];
          const d = (ch.x - cx) * (ch.x - cx) + (ch.y - cy) * (ch.y - cy);
          if (d < bestD) { bestD = d; bestC = ci; }
        }
        for (const i of comp) owner[i] = bestC;
      }
    }
  }

  // Имена и лидеры
  const names = [], leaders = [];
  const usedNames = new Set();
  for (let i = 0; i < n; i++) {
    let nm = '';
    let tries = 0;
    do { nm = CE.Names.country(rng); tries++; } while (usedNames.has(nm) && tries < 50);
    usedNames.add(nm);
    names.push(nm);
    leaders.push(CE.Names.leader(rng));
  }

  // Итоговый список провинций собираем из массива владельца (рост + BFS + острова)
  const provinces = [];
  for (let i = 0; i < n; i++) provinces.push([]);
  for (let i = 0; i < owner.length; i++) {
    if (owner[i] >= 0 && owner[i] < n) provinces[owner[i]].push(i);
  }

  return { capitals: capitals, provinces: provinces, names: names, leaders: leaders, count: n };
};