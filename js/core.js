'use strict';
/*
  «Венец Империй» (Crown of Empires) — оригинальная open-source пошаговая стратегия.
  core.js: ГСЧ, шум, геометрия гексов, справочники (юриты, технологии, местность),
  генераторы названий и форматирование.

  Весь код и все названия — оригинальные, лицензия MIT.
  Проект не связан с какими-либо существующими играми или студиями.
*/
var CE = (typeof globalThis !== 'undefined') ? (globalThis.CE = globalThis.CE || {}) : {};

CE.VERSION = '1.0.0';
CE.HEX_SIZE = 26;   // радиус гекса в мировых координатах
CE.PAD = 44;        // отступ карты
CE.SQ3 = Math.sqrt(3);

// ------------------------------------------------------------------ ГСЧ и шум
CE.mulberry32 = function (seed) {
  let a = seed >>> 0;
  return function () {
    a |= 0; a = (a + 0x6D2B79F5) | 0;
    let t = Math.imul(a ^ (a >>> 15), 1 | a);
    t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t;
    return ((t ^ (t >>> 14)) >>> 0) / 4294967296;
  };
};

CE.hash2 = function (x, y, seed) {
  let h = (seed >>> 0) ^ Math.imul(x | 0, 374761393) ^ Math.imul(y | 0, 668265263);
  h = Math.imul(h ^ (h >>> 13), 1274126177);
  h ^= h >>> 16;
  return (h >>> 0) / 4294967296;
};

CE._smooth = function (t) { return t * t * (3 - 2 * t); };

CE.valueNoise = function (x, y, seed) {
  const xi = Math.floor(x), yi = Math.floor(y);
  const u = CE._smooth(x - xi), v = CE._smooth(y - yi);
  const a = CE.hash2(xi, yi, seed), b = CE.hash2(xi + 1, yi, seed);
  const c = CE.hash2(xi, yi + 1, seed), d = CE.hash2(xi + 1, yi + 1, seed);
  return a + (b - a) * u + (c - a) * v + (a - b - c + d) * u * v;
};

CE.fbm = function (x, y, seed, octaves) {
  let amp = 1, f = 1, sum = 0, norm = 0;
  for (let i = 0; i < (octaves || 4); i++) {
    sum += amp * CE.valueNoise(x * f, y * f, seed + i * 1013);
    norm += amp; amp *= 0.5; f *= 2;
  }
  return sum / norm;
};

CE.clamp = function (v, a, b) { return v < a ? a : (v > b ? b : v); };
CE.lerp = function (a, b, t) { return a + (b - a) * t; };

// ------------------------------------------------------------------ Геометрия гексов (pointy-top, odd-r offset)
CE.hexCenter = function (col, row) {
  const S = CE.HEX_SIZE;
  return {
    x: CE.SQ3 * S * (col + 0.5 * (row & 1)) + CE.PAD,
    y: 1.5 * S * row + CE.PAD + S
  };
};

// Плоский массив [x0,y0,x1,y1,...] — 6 вершин по часовой стрелке
CE.hexCorners = function (x, y) {
  const S = CE.HEX_SIZE, pts = [];
  for (let i = 0; i < 6; i++) {
    const a = Math.PI / 180 * (60 * i - 30);
    pts.push(x + S * Math.cos(a), y + S * Math.sin(a));
  }
  return pts;
};

CE.NEIGH_EVEN = [[1, 0], [0, -1], [-1, -1], [-1, 0], [-1, 1], [0, 1]];
CE.NEIGH_ODD = [[1, 0], [1, -1], [0, -1], [-1, 0], [0, 1], [1, 1]];

CE.neighborsIn = function (cols, rows, col, row) {
  const dirs = (row & 1) ? CE.NEIGH_ODD : CE.NEIGH_EVEN;
  const out = [];
  for (let k = 0; k < 6; k++) {
    const c = col + dirs[k][0], r = row + dirs[k][1];
    if (c >= 0 && c < cols && r >= 0 && r < rows) out.push([c, r]);
  }
  return out;
};

CE.worldToHex = function (world, x, y) {
  const S = CE.HEX_SIZE;
  const py = (y - CE.PAD - S) / (1.5 * S);
  const px = (x - CE.PAD) / (CE.SQ3 * S);
  const r0 = Math.round(py);
  let best = -1, bd = Infinity;
  for (let dr = -1; dr <= 1; dr++) {
    const r = r0 + dr;
    if (r < 0 || r >= world.rows) continue;
    for (let dc = -1; dc <= 1; dc++) {
      const c = Math.round(px - 0.5 * (r & 1)) + dc;
      if (c < 0 || c >= world.cols) continue;
      const ctr = CE.hexCenter(c, r);
      const d = (ctr.x - x) * (ctr.x - x) + (ctr.y - y) * (ctr.y - y);
      if (d < bd) { bd = d; best = r * world.cols + c; }
    }
  }
  return best;
};

// ------------------------------------------------------------------ Справочники
CE.UNITS = {
  inf: { key: 'inf', name: 'Пехота', icon: '🪖', cost: 55, upkeep: 1.2, atk: 1.0, def: 1.35, desc: 'Недорогие, держат оборону.' },
  cav: { key: 'cav', name: 'Кавалерия', icon: '🐎', cost: 95, upkeep: 2.0, atk: 1.65, def: 0.9, desc: 'Мощные атакующие удары.' },
  arty: { key: 'arty', name: 'Артиллерия', icon: '💣', cost: 150, upkeep: 3.2, atk: 1.25, def: 0.75, siege: true, desc: 'Ломает укреплённую оборону.' }
};
CE.UNIT_KEYS = ['inf', 'cav', 'arty'];

CE.TERRAIN = [
  { key: 'plains', name: 'Равнина', icon: '🌾', income: 1.0, def: 0.0 },
  { key: 'forest', name: 'Лес', icon: '🌲', income: 0.85, def: 0.15 },
  { key: 'hills', name: 'Холмы', icon: '⛰️', income: 0.7, def: 0.3 },
  { key: 'mount', name: 'Горы', icon: '🏔️', income: 0.5, def: 0.5 }
];

CE.COLORS = ['#d64541', '#3b7dd8', '#3aa655', '#e8a33d', '#9b59b6', '#18a999', '#e05a9e', '#8d6e63'];
CE.REBEL_COLOR = '#7a7a7a';

// Технологии. fx-ключи см. CE.baseFx().
CE.TECHS = [
  { id: 'conscription', name: 'Мобилизация', cost: 28, prereq: [], desc: 'Наём войск дешевле на 15%.', fx: { recruitCost: 0.85 } },
  { id: 'construction', name: 'Строительство', cost: 28, prereq: [], desc: 'Сооружения дешевле на 20%.', fx: { buildCost: 0.8 } },
  { id: 'academy', name: 'Академия наук', cost: 40, prereq: [], desc: 'Очки исследований +30%.', fx: { research: 1.3 } },
  { id: 'infdoc', name: 'Пехотная доктрина', cost: 50, prereq: ['conscription'], desc: 'Пехота: атака и защита +15%.', fx: { infAtk: 1.15, infDef: 1.15 } },
  { id: 'cavcharge', name: 'Кавалерийский натиск', cost: 50, prereq: ['conscription'], desc: 'Кавалерия: атака +25%.', fx: { cavAtk: 1.25 } },
  { id: 'artillery', name: 'Артиллерия', cost: 60, prereq: ['academy'], desc: 'Арта: атака +25%, сильный осадный бонус.', fx: { artyAtk: 1.25, siege: 1.5 } },
  { id: 'forts', name: 'Фортификации', cost: 55, prereq: [], desc: 'Оборона всех провинций +20%.', fx: { fort: 1.2 } },
  { id: 'industry', name: 'Индустриализация', cost: 80, prereq: ['academy'], desc: 'Доход +20%, потолок застройки +2.', fx: { income: 1.2, devCap: 2 } },
  { id: 'admin', name: 'Администрация', cost: 65, prereq: ['construction'], desc: 'Шанс восстаний вдвое ниже.', fx: { rebel: 0.5 } },
  { id: 'mechanized', name: 'Механизация', cost: 95, prereq: ['cavcharge', 'industry'], desc: 'Армии ходят на 2 гекса, атака всех +10%.', fx: { moveRange: 1, atkAll: 1.1 } },
  { id: 'reforms', name: 'Реформы', cost: 90, prereq: ['admin'], desc: 'Доход +10%, недовольство ниже.', fx: { income: 1.1, rebel: 0.75 } },
  { id: 'ideology', name: 'Идеология', cost: 105, prereq: ['reforms'], desc: 'Атака всех +10%, отношения восстанавливаются быстрее.', fx: { atkAll: 1.1, drift: 0.5 } }
];

CE.baseFx = function () {
  return {
    recruitCost: 1, buildCost: 1, research: 1,
    infAtk: 1, infDef: 1, cavAtk: 1, artyAtk: 1,
    fort: 1, income: 1, devCap: 0, rebel: 1,
    moveRange: 0, atkAll: 1, siege: 1, drift: 1
  };
};

CE.applyFx = function (fx, f) {
  for (const k in f) {
    if (k === 'devCap' || k === 'moveRange') fx[k] = (fx[k] || 0) + f[k];
    else fx[k] = fx[k] * f[k];
  }
};

CE.DIFFICULTIES = {
  easy: { key: 'easy', name: 'Лёгкая', ai: 0.85, aggr: 0.7 },
  normal: { key: 'normal', name: 'Обычная', ai: 1.0, aggr: 1.0 },
  hard: { key: 'hard', name: 'Сложная', ai: 1.2, aggr: 1.35 }
};

// ------------------------------------------------------------------ Названия (оригинальные, генеративные)
CE.Names = {
  _pick: function (rng, arr) { return arr[Math.floor(rng() * arr.length) % arr.length]; },
  country: function (rng) {
    const A = ['Ара', 'Вер', 'Дра', 'Ка', 'Кла', 'Мон', 'Нов', 'Оль', 'Пел', 'Рос', 'Син', 'Тар', 'Уль', 'Фер', 'Чер', 'Ша', 'Юж', 'Яр', 'Вал', 'Гель', 'Лит', 'Мер', 'Нор', 'Ост', 'Пер', 'Рум', 'Слав', 'Тив', 'Эст', 'Иль'];
    const B = ['ия', 'ания', 'стан', 'град', 'ель', 'ария', 'езия', 'овия', 'ум', 'анция'];
    return this._pick(rng, A) + this._pick(rng, B);
  },
  province: function (rng) {
    const A = ['Кра', 'Нов', 'Вер', 'Стар', 'Бел', 'Чёр', 'Зел', 'Сре', 'Зап', 'Вос', 'Юж', 'Сев', 'Лес', 'Гор', 'Реч', 'Поле', 'Дра', 'Кам', 'Янтар', 'Жем', 'Злат', 'Сере', 'Вет', 'Гром', 'Тих', 'Дуб', 'Быль', 'Свет'];
    const B = ['ция', 'град', 'ово', 'ево', 'ица', 'овка', 'ск', 'поль', 'ярь', 'овь', 'ине', 'бург', 'доль', 'горье', 'ствие', 'авль', 'ань', 'овы'];
    return this._pick(rng, A) + this._pick(rng, B);
  },
  leader: function (rng) {
    const F = ['Александр', 'Дмитрий', 'Сергей', 'Игорь', 'Олег', 'Виктор', 'Павел', 'Роман', 'Артём', 'Борис', 'Глеб', 'Ярослав', 'Фёдор', 'Матвей', 'Тимофей'];
    const L = ['Ковалёв', 'Мельник', 'Волков', 'Лебедев', 'Соколов', 'Кузнецов', 'Павлов', 'Громов', 'Зимин', 'Орлов', 'Ворошилов', 'Дьяков', 'Северин', 'Южин', 'Камский'];
    return this._pick(rng, F) + ' ' + this._pick(rng, L);
  }
};

// ------------------------------------------------------------------ Форматирование
CE.fmt = {
  money: function (n) {
    return String(Math.round(n)).replace(/\B(?=(\d{3})+(?!\d))/g, ' ');
  },
  k: function (n) {
    if (n < 1000) return String(Math.round(n));
    const v = Math.round(n / 100) / 10;
    return (String(v).replace('.', ',') + 'k');
  },
  pct: function (x) { return Math.round(x * 100) + '%'; }
};

// Цвет: #rrggbb -> [r,g,b]
CE.hexToRgb = function (hexcol) {
  const h = hexcol.replace('#', '');
  return [parseInt(h.slice(0, 2), 16), parseInt(h.slice(2, 4), 16), parseInt(h.slice(4, 6), 16)];
};

CE.mixRgb = function (rgb, target, t) {
  return [
    Math.round(CE.lerp(rgb[0], target[0], t)),
    Math.round(CE.lerp(rgb[1], target[1], t)),
    Math.round(CE.lerp(rgb[2], target[2], t))
  ];
};

CE.rgbStr = function (rgb) { return 'rgb(' + rgb[0] + ',' + rgb[1] + ',' + rgb[2] + ')'; };