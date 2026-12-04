'use strict';
/*
  logic.js: состояние игры, экономические и военные правила, дипломатия,
  восстания, 처리 хода и искусственный интеллект.
  Файл не обращается к DOM — годится для серверных/тестовых прогонов (node).
*/
var CE = (typeof globalThis !== 'undefined') ? (globalThis.CE = globalThis.CE || {}) : {};

// ------------------------------------------------------------------ Утилиты состояния
CE.yearOf = function (S) { return S.startYear + S.turn - 1; };

CE.log = function (S, text, cls) {
  S.log.push({ t: S.turn, text: text, cls: cls || 'info' });
  if (S.log.length > 400) S.log.splice(0, S.log.length - 400);
};

CE.country = function (S, id) { return S.countries[id]; };

CE.isHuman = function (S, id) {
  const c = S.countries[id];
  return !!c && c.isPlayer && !S.settings.allAI;
};

CE.provincesOf = function (S, cid) {
  const out = [];
  for (let i = 0; i < S.hexes.length; i++) {
    if (S.hexes[i].land && S.hexes[i].owner === cid) out.push(i);
  }
  return out;
};

CE.armyOf = function (S, hexIdx, owner) {
  for (const a of S.armies) if (a.hex === hexIdx && a.owner === owner) return a;
  return null;
};

CE.armiesIn = function (S, hexIdx) {
  return S.armies.filter(a => a.hex === hexIdx);
};

CE.troopsIn = function (S, hexIdx) {
  let t = 0;
  for (const a of S.armies) if (a.hex === hexIdx) for (const u of a.units) t += u.n;
  return t;
};

CE.troopsInOwned = function (S, hexIdx, cid) {
  let t = 0;
  for (const a of S.armies) if (a.hex === hexIdx && a.owner === cid) for (const u of a.units) t += u.n;
  return t;
};

CE.totalTroops = function (S, cid) {
  let t = 0;
  for (const a of S.armies) if (a.owner === cid) for (const u of a.units) t += u.n;
  return t;
};

CE.atWar = function (S, a, b) {
  return S.countries[a].wars.indexOf(b) >= 0;
};

CE.techFx = function (S, cid) {
  const fx = CE.baseFx();
  const c = S.countries[cid];
  for (const t of CE.TECHS) {
    if (c.techs[t.id]) CE.applyFx(fx, t.fx);
  }
  return fx;
};

CE.devCapOf = function (S, cid) { return 10 + CE.techFx(S, cid).devCap; };

CE.pickTech = function (c) {
  for (const t of CE.TECHS) {
    if (c.techs[t.id]) continue;
    let ok = true;
    for (const p of t.prereq) if (!c.techs[p]) { ok = false; break; }
    if (ok) return t;
  }
  return null;
};

CE.unitCost = function (S, cid, type, soldiers) {
  return Math.round(soldiers / 1000 * CE.UNITS[type].cost * CE.techFx(S, cid).recruitCost);
};

CE.buildCost = function (S, cid, hexIdx) {
  const h = S.hexes[hexIdx];
  return Math.round((35 + h.dev * 25) * CE.techFx(S, cid).buildCost);
};

CE.incomeOf = function (S, cid) {
  const c = S.countries[cid];
  const provs = CE.provincesOf(S, cid);
  if (c.isRebel) {
    let s = 0;
    for (const h of provs) s += S.hexes[h].dev * 0.5;
    return s;
  }
  const fx = CE.techFx(S, cid);
  let s = 0;
  for (const h of provs) {
    const hx = S.hexes[h];
    s += (1.2 + hx.dev * 1.1) * CE.TERRAIN[hx.terrain].income;
  }
  s *= (c.taxRate / 0.5) * fx.income;
  if (c.isAI) {
    const d = CE.DIFFICULTIES[S.settings.difficulty] || CE.DIFFICULTIES.normal;
    s *= d.ai;
  }
  return s;
};

CE.upkeepOf = function (S, cid) {
  let s = 0;
  for (const a of S.armies) {
    if (a.owner !== cid) continue;
    for (const u of a.units) s += u.n / 1000 * CE.UNITS[u.t].upkeep;
  }
  return s;
};

CE.researchOf = function (S, cid) {
  const c = S.countries[cid];
  if (c.isRebel) return 0;
  const fx = CE.techFx(S, cid);
  let s = 0;
  for (const h of CE.provincesOf(S, cid)) s += S.hexes[h].dev * 0.12;
  return s * fx.research;
};

CE.addArmy = function (S, owner, hexIdx, type, n) {
  let a = CE.armyOf(S, hexIdx, owner);
  if (a) {
    for (const u of a.units) {
      if (u.t === type) { u.n += n; return a; }
    }
    a.units.push({ t: type, n: n });
    return a;
  }
  a = { id: S.nextId++, owner: owner, hex: hexIdx, units: [{ t: type, n: n }], moved: 0 };
  S.armies.push(a);
  return a;
};

CE.mergeArmiesAt = function (S, hexIdx) {
  const list = CE.armiesIn(S, hexIdx);
  if (list.length < 2) return;
  const byOwner = {};
  for (const a of list) {
    if (!byOwner[a.owner]) byOwner[a.owner] = [];
    byOwner[a.owner].push(a);
  }
  for (const oid in byOwner) {
    const arr = byOwner[oid];
    if (arr.length < 2) continue;
    arr.sort((x, y) => x.id - y.id);
    const keeper = arr[0];
    let movedFlag = 0;
    for (let k = 1; k < arr.length; k++) {
      movedFlag = movedFlag || arr[k].moved;
      for (const u of arr[k].units) {
        let found = false;
        for (const ku of keeper.units) if (ku.t === u.t) { ku.n += u.n; found = true; break; }
        if (!found) keeper.units.push({ t: u.t, n: u.n });
      }
      const idx = S.armies.indexOf(arr[k]);
      if (idx >= 0) S.armies.splice(idx, 1);
    }
    if (movedFlag) keeper.moved = 1;
  }
};

// ------------------------------------------------------------------ Силы сторон
CE.attackPower = function (S, army) {
  const fx = CE.techFx(S, army.owner);
  let s = 0;
  for (const u of army.units) {
    let m = 1;
    if (u.t === 'inf') m = fx.infAtk;
    else if (u.t === 'cav') m = fx.cavAtk;
    else if (u.t === 'arty') m = fx.artyAtk;
    s += u.n / 1000 * CE.UNITS[u.t].atk * m;
  }
  return s * fx.atkAll;
};

CE.defensePower = function (S, hexIdx, defArmy) {
  if (!defArmy) return 0;
  const h = S.hexes[hexIdx];
  const fx = CE.techFx(S, defArmy.owner);
  const isRebel = defArmy.owner === S.rebelId;
  let base = 0;
  for (const u of defArmy.units) {
    let m = 1;
    if (u.t === 'inf') m = fx.infDef;
    base += u.n / 1000 * CE.UNITS[u.t].def * m;
  }
  base *= (1 + 0.04 * h.dev);
  // Бонусы обороны: местность, форты, столица; осада армии снижают их
  let artyShare = 0, total = 0;
  for (const u of defArmy.units) total += u.n;
  for (const u of defArmy.units) if (u.t === 'arty') artyShare += u.n;
  artyShare = total > 0 ? artyShare / total : 0;
  const atkFx = S._atkFxCache || null; // не используется; осад считается по атакующему отдельно
  let defBonus = CE.TERRAIN[h.terrain].def + (fx.fort - 1) + (h.capital >= 0 && h.capital !== S.rebelId ? 0.25 : 0);
  if (atkFx && atkFx.siege) {
    const div = 1 + atkFx.artyShare * 0.5 * (atkFx.siege - 1);
    defBonus = defBonus / div;
  }
  base *= (1 + defBonus);
  if (isRebel) base *= 0.85;
  return base;
};

// Вспомогательное: осадный контекст атакующей армии
CE.siegeContext = function (S, army) {
  const fx = CE.techFx(S, army.owner);
  let arty = 0, total = 0;
  for (const u of army.units) { total += u.n; if (u.t === 'arty') arty += u.n; }
  return { siege: fx.siege, artyShare: total > 0 ? arty / total : 0 };
};

CE.estimateDefense = function (S, hexIdx) {
  const list = CE.armiesIn(S, hexIdx);
  if (!list.length) return 0;
  // суммарная оборона всех армий в гексе (защитник может быть один)
  let def = 0;
  for (const a of list) def += CE.defensePower(S, hexIdx, a);
  return def;
};

// ------------------------------------------------------------------ Бой
CE.applyLosses = function (units, frac) {
  let any = false;
  for (const u of units) {
    u.n = Math.round(u.n * (1 - frac));
    if (u.n <= 0) { u.n = 0; any = true; }
  }
  if (any) {
    for (let i = units.length - 1; i >= 0; i--) if (units[i].n <= 0) units.splice(i, 1);
  }
};

CE.removeArmyIfEmpty = function (S, army) {
  if (!army.units.length) {
    const i = S.armies.indexOf(army);
    if (i >= 0) S.armies.splice(i, 1);
  }
};

CE.capitalCaptureCheck = function (S, hexIdx) {
  const h = S.hexes[hexIdx];
  if (h.capital < 0) return;
  const oc = S.countries[h.capital];
  h.capital = -1;
  if (!oc || !oc.alive) return;
  oc.capitalIdx = -1;
  let best = -1, bv = -1;
  for (const p of CE.provincesOf(S, oc.id)) {
    if (S.hexes[p].dev > bv) { bv = S.hexes[p].dev; best = p; }
  }
  if (best >= 0) {
    S.hexes[best].capital = oc.id;
    oc.capitalIdx = best;
    CE.log(S, `Столица государства ${oc.name} перенесена в «${S.hexes[best].name}».`, 'war');
  }
};

CE.addWarScore = function (S, winner, loser, pts) {
  const W = S.countries[winner], L = S.countries[loser];
  if (!W || !L) return;
  if (W.wars.indexOf(loser) < 0) return;
  W.ws[loser] = (W.ws[loser] || 0) + pts;
  L.ws[winner] = (L.ws[winner] || 0) - pts;
};

// resolveBattle: армия `army` атакует гекс targetIdx; originIdx — её прежний гекс.
CE.resolveBattle = function (S, army, targetIdx, originIdx) {
  const hex = S.hexes[targetIdx];
  const defOwner = hex.owner;
  const A = S.countries[army.owner], D = S.countries[defOwner];
  const defArmy = CE.armyOf(S, targetIdx, defOwner);
  const aName = A.name;
  if (S.stats) S.stats.battles++;

  if (!defArmy) {
    // Захват без боя
    hex.owner = army.owner;
    army.hex = targetIdx;
    CE.capitalCaptureCheck(S, targetIdx);
    if (defOwner !== S.rebelId) CE.addWarScore(S, army.owner, defOwner, 2 + hex.dev * 0.35);
    CE.log(S, `«${hex.name}» захвачена без боя: ${aName} → ${D.name}.`, 'war');
    CE.mergeArmiesAt(S, targetIdx);
    return { result: 'capture', casualties: 0 };
  }

  const atkCtx = CE.siegeContext(S, army);
  S._atkFxCache = atkCtx;
  const atk = CE.attackPower(S, army);
  const def = CE.defensePower(S, targetIdx, defArmy);
  S._atkFxCache = null;

  const jitter = 0.9 + Math.random() * 0.2;
  const rho = (atk * jitter) / Math.max(def, 0.001);
  const dName = D.name;

  if (rho >= 1) {
    // Атакующий побеждает
    const atkLoss = CE.clamp(0.45 / Math.pow(Math.max(rho, 0.01), 0.8), 0.12, 0.7);
    const defLoss = CE.clamp(0.55 + 0.4 * (1 - 1 / rho), 0.45, 0.93);
    const atkBefore = CE.armyTroops(army);
    const defBefore = CE.armyTroops(defArmy);
    CE.applyLosses(army.units, atkLoss);
    CE.applyLosses(defArmy.units, defLoss);
    const atkLost = atkBefore - CE.armyTroops(army);
    const defLost = defBefore - CE.armyTroops(defArmy);

    hex.owner = army.owner;
    army.hex = targetIdx;
    CE.capitalCaptureCheck(S, targetIdx);
    if (defOwner !== S.rebelId) CE.addWarScore(S, army.owner, defOwner, 2 + hex.dev * 0.35);
    CE.removeArmyIfEmpty(S, defArmy);
    if (defArmy.units.length) {
      // Отступивший гарнизон уходит в соседнюю свою провинцию, иначе гибнет
      let retreat = -1;
      for (const nb of hex.neighbors) {
        if (S.hexes[nb].land && S.hexes[nb].owner === defOwner) { retreat = nb; break; }
      }
      if (retreat >= 0) {
        defArmy.hex = retreat;
        CE.mergeArmiesAt(S, retreat);
      } else {
        const di = S.armies.indexOf(defArmy);
        if (di >= 0) S.armies.splice(di, 1);
      }
    }
    CE.mergeArmiesAt(S, targetIdx);
    CE.log(S, `⚔️ Битва за «${hex.name}»: ${aName} берёт провинцию. Потери: ~${CE.fmt.k(atkLost)} / ~${CE.fmt.k(defLost)}.`, 'war');
    return { result: 'win', casualties: atkLost + defLost };
  } else {
    // Атакующий отбит
    const atkLoss = CE.clamp(0.55 + 0.35 * (1 - rho), 0.5, 0.9);
    const defLoss = CE.clamp(0.18 + 0.22 * rho, 0.12, 0.4);
    const atkBefore = CE.armyTroops(army);
    const defBefore = CE.armyTroops(defArmy);
    CE.applyLosses(army.units, atkLoss);
    CE.applyLosses(defArmy.units, defLoss);
    const atkLost = atkBefore - CE.armyTroops(army);
    const defLost = defBefore - CE.armyTroops(defArmy);

    CE.removeArmyIfEmpty(S, army);
    if (army.units.length) {
      if (S.hexes[originIdx].owner === army.owner) army.hex = originIdx;
      else { const i = S.armies.indexOf(army); if (i >= 0) S.armies.splice(i, 1); army.units.length = 0; }
    }
    if (defOwner !== S.rebelId) CE.addWarScore(S, defOwner, army.owner, 1 + hex.dev * 0.2);
    CE.mergeArmiesAt(S, army.hex);
    CE.log(S, `🛡️ Атака на «${hex.name}» отбита: ${dName} удерживает провинцию. Потери: ~${CE.fmt.k(atkLost)} / ~${CE.fmt.k(defLost)}.`, 'war');
    return { result: 'lose', casualties: atkLost + defLost };
  }
};

CE.armyTroops = function (army) {
  let t = 0;
  for (const u of army.units) t += u.n;
  return t;
};

// ------------------------------------------------------------------ Действия стран
CE.recruit = function (S, cid, hexIdx, type, soldiers) {
  const h = S.hexes[hexIdx];
  if (!h.land || h.owner !== cid) return { ok: false, why: 'Провинция чужая' };
  if (!CE.UNITS[type]) return { ok: false, why: 'Неизвестный тип войск' };
  const cost = CE.unitCost(S, cid, type, soldiers);
  const c = S.countries[cid];
  if (c.treasury < cost) return { ok: false, why: 'Недостаточно золота' };
  c.treasury -= cost;
  CE.addArmy(S, cid, hexIdx, type, soldiers);
  if (CE.isHuman(S, cid)) {
    CE.log(S, `Набраны войска: ${CE.UNITS[type].name} ${CE.fmt.k(soldiers)} в «${h.name}» (−${CE.fmt.money(cost)} zł).`.replace(' zł', ' зол.'), 'eco');
  }
  return { ok: true, cost: cost };
};

CE.build = function (S, cid, hexIdx) {
  const h = S.hexes[hexIdx];
  if (!h.land || h.owner !== cid) return { ok: false, why: 'Провинция чужая' };
  if (h.builtTurn === S.turn) return { ok: false, why: 'Уже строилось в этом ходу' };
  const cap = CE.devCapOf(S, cid);
  if (h.dev >= cap) return { ok: false, why: 'Достигнут потолок застройки' };
  const cost = CE.buildCost(S, cid, hexIdx);
  const c = S.countries[cid];
  if (c.treasury < cost) return { ok: false, why: 'Недостаточно золота' };
  c.treasury -= cost;
  h.dev++;
  h.builtTurn = S.turn;
  if (CE.isHuman(S, cid)) CE.log(S, `Сооружения в «${h.name}» улучшены до ур. ${h.dev} (−${CE.fmt.money(cost)} зол.).`, 'eco');
  return { ok: true, cost: cost };
};

CE.setCapital = function (S, cid, hexIdx) {
  const h = S.hexes[hexIdx];
  if (!h.land || h.owner !== cid) return { ok: false, why: 'Провинция чужая' };
  if (h.capital === cid) return { ok: false, why: 'Это уже столица' };
  const c = S.countries[cid];
  for (const old of CE.provincesOf(S, cid)) {
    if (S.hexes[old].capital === cid) { S.hexes[old].capital = -1; break; }
  }
  h.capital = cid;
  c.capitalIdx = hexIdx;
  CE.log(S, `Столица перенесена в «${h.name}».`, CE.isHuman(S, cid) ? 'good' : 'info');
  return { ok: true };
};

CE.setResearch = function (S, cid, techId) {
  const t = CE.TECHS.find(x => x.id === techId);
  if (!t) return { ok: false, why: 'Нет такой технологии' };
  const c = S.countries[cid];
  if (c.techs[techId]) return { ok: false, why: 'Уже изучено' };
  for (const p of t.prereq) if (!c.techs[p]) return { ok: false, why: 'Не выполнены условия' };
  c.currentTech = techId;
  if (CE.isHuman(S, cid)) CE.log(S, `Начато исследование: «${t.name}».`, 'good');
  return { ok: true };
};

CE.declareWar = function (S, a, b) {
  const A = S.countries[a], B = S.countries[b];
  if (!A || !B || !A.alive || !B.alive) return { ok: false, why: 'Недопустимая цель' };
  if (A.isRebel || B.isRebel) return { ok: false, why: 'Повстанцы не ведут дипломатии' };
  if (CE.atWar(S, a, b)) return { ok: false, why: 'Уже идёт война' };
  A.wars.push(b); B.wars.push(a);
  A.ws[b] = 0; A.ws[a] = 0; B.ws[a] = 0; B.ws[b] = 0;
  A.warTurns[b] = 0; B.warTurns[a] = 0;
  A.relations[b] = Math.max(-100, (A.relations[b] || 0) - 25);
  B.relations[a] = Math.max(-100, (B.relations[a] || 0) - 25);
  if (S.stats) S.stats.wars++;
  CE.log(S, `⚔️ ${A.name} (лидер ${A.leader}) объявляет войну государству ${B.name}!`, 'war');
  return { ok: true };
};

// ------------------------------------------------------------------ Мир
CE.aiPeaceDecision = function (S, cId, otherId, terms) {
  const c = S.countries[cId];
  const myScore = c.ws[otherId] || 0;
  const wt = c.warTurns[otherId] || 0;
  if (terms === 'contingent') {
    return myScore <= -18 || wt >= 10;
  }
  if (Math.random() < 0.1) return false;
  return myScore <= 20 || wt >= 8 || c.treasury < 60;
};

CE.applyPeace = function (S, fromId, toId, terms) {
  const F = S.countries[fromId], T = S.countries[toId];
  if (S.stats) S.stats.peaces++;
  // Завершить войну
  F.wars = F.wars.filter(x => x !== toId);
  T.wars = T.wars.filter(x => x !== fromId);
  delete F.ws[toId]; delete T.ws[fromId];
  F.relations[toId] = Math.min(F.relations[toId] || 0, terms === 'contingent' ? -25 : -10);
  T.relations[fromId] = F.relations[toId];

  let text = `🕊️ Мирный договор между ${F.name} и ${T.name}.`;
  if (terms === 'contingent') {
    const repar = Math.min(150, Math.floor(T.treasury));
    T.treasury -= repar; F.treasury += repar;
    if (repar > 0) text += ` Репарации: ${CE.fmt.money(repar)} зол. в пользу ${F.name}.`;
    // Уступка провинции: граница T, примыкающая к F, не столица
    const fProvs = new Set(CE.provincesOf(S, fromId));
    let best = -1, bv = Infinity;
    for (const p of CE.provincesOf(S, toId)) {
      if (S.hexes[p].capital === toId) continue;
      let touches = false;
      for (const nb of S.hexes[p].neighbors) if (fProvs.has(nb)) { touches = true; break; }
      if (!touches) continue;
      const v = S.hexes[p].dev + (S.hexes[p].capital >= 0 ? 50 : 0);
      if (v < bv) { bv = v; best = p; }
    }
    if (best >= 0) {
      const h = S.hexes[best];
      // Гарнизон уходящей стороны распущен
      const gArr = CE.armiesIn(S, best).filter(a => a.owner === toId);
      for (const g of gArr) { const i = S.armies.indexOf(g); if (i >= 0) S.armies.splice(i, 1); }
      h.owner = fromId;
      text += ` Провинция «${h.name}» передана ${F.name}.`;
    } else {
      text += ' Территориальных уступок не потребовалось.';
    }
  }
  CE.log(S, text, 'good');
};

CE.requestPeace = function (S, fromId, toId, terms) {
  const F = S.countries[fromId], T = S.countries[toId];
  if (!F || !T) return { ok: false, why: 'Недопустимая цель' };
  if (F.isRebel || T.isRebel) return { ok: false, why: 'С повстанцами мир невозможен' };
  if (!CE.atWar(S, fromId, toId)) return { ok: false, why: 'Войны нет' };
  if (terms === 'contingent' && (F.ws[toId] || 0) < 25) {
    return { ok: false, why: 'Нужен счёт войны ≥ 25 для территориальных условий' };
  }
  if (CE.isHuman(S, toId)) {
    // ИИ предлагает мир игроку — ждём ответа в модальном окне
    const offer = { id: S.nextOffer++, from: fromId, to: toId, terms: terms, turn: S.turn };
    S.offers.push(offer);
    return { ok: true, queued: true };
  }
  const accept = CE.aiPeaceDecision(S, toId, fromId, terms);
  if (accept) {
    CE.applyPeace(S, fromId, toId, terms);
    return { ok: true, accepted: true };
  }
  CE.log(S, `${T.name} отклоняет условия мира от ${F.name}.`, 'info');
  return { ok: false, declined: true };
};

CE.answerOffer = function (S, offerId, accept) {
  const i = S.offers.findIndex(o => o.id === offerId);
  if (i < 0) return { ok: false };
  const o = S.offers[i];
  S.offers.splice(i, 1);
  if (accept) {
    CE.applyPeace(S, o.from, o.to, o.terms);
    return { ok: true, accepted: true };
  }
  const T = S.countries[o.from];
  CE.log(S, `Игрок отклоняет мирное предложение от ${T.name}.`, 'info');
  return { ok: true, accepted: false };
};

// ------------------------------------------------------------------ Ходы армий
CE.reachableHexes = function (S, army) {
  const depth = 1 + CE.techFx(S, army.owner).moveRange;
  const seen = new Map();
  seen.set(army.hex, 0);
  let frontier = [army.hex];
  const targets = [];
  for (let d = 1; d <= depth; d++) {
    const next = [];
    for (const cur of frontier) {
      for (const nb of S.hexes[cur].neighbors) {
        if (seen.has(nb)) continue;
        const h = S.hexes[nb];
        if (!h.land) continue;
        const o = h.owner;
        if (o === army.owner) {
          seen.set(nb, d);
          next.push(nb);
        } else if (o >= 0 && o !== army.owner) {
          const hostile = (o === S.rebelId) || CE.atWar(S, army.owner, o);
          if (hostile) {
            seen.set(nb, d);
            targets.push({ idx: nb, kind: 'attack' });
          }
        }
      }
    }
    frontier = next;
    if (!frontier.length) break;
  }
  for (const [idx, d] of seen) {
    if (idx !== army.hex && d >= 1) targets.push({ idx: idx, kind: 'move' });
  }
  return targets;
};

CE.moveArmy = function (S, armyId, toIdx) {
  let a = null;
  for (const x of S.armies) if (x.id === armyId) { a = x; break; }
  if (!a) return { ok: false, why: 'Армия не найдена' };
  if (a.moved) return { ok: false, why: 'Армия уже действовала в этом ходу' };
  if (toIdx === a.hex) return { ok: false, why: 'Армия уже здесь' };
  const reach = CE.reachableHexes(S, a);
  const tgt = reach.find(t => t.idx === toIdx);
  if (!tgt) return { ok: false, why: 'Цель недостижима' };
  const origin = a.hex;
  const toOwner = S.hexes[toIdx].owner;

  if (toOwner === a.owner) {
    a.hex = toIdx;
    a.moved = 1;
    CE.mergeArmiesAt(S, toIdx);
    if (CE.isHuman(S, a.owner)) CE.log(S, `Армия перемещена в «${S.hexes[toIdx].name}».`, 'info');
    return { ok: true, moved: true };
  }

  if (!(toOwner === S.rebelId || CE.atWar(S, a.owner, toOwner))) {
    return { ok: false, why: 'Между странами нет войны — атаковать нельзя' };
  }
  const res = CE.resolveBattle(S, a, toIdx, origin);
  if (S.armies.indexOf(a) >= 0) a.moved = 1;
  return { ok: true, battle: res };
};

CE.aiChooseUnit = function (S, c, budget) {
  const r = Math.random();
  const fx = CE.techFx(S, c.id);
  if (r < 0.6) return 'inf';
  if (r < 0.9) return fx.cavAtk > 1 ? 'cav' : 'inf';
  return fx.siege > 1.2 || c.treasury > budget * 3 ? 'arty' : 'cav';
};

// ------------------------------------------------------------------ ИИ
CE.aiTurn = function (S, cid) {
  const c = S.countries[cid];
  if (!c.alive) return;
  let myProv = CE.provincesOf(S, cid);
  if (!myProv.length) return;
  const diff = CE.DIFFICULTIES[S.settings.difficulty] || CE.DIFFICULTIES.normal;

  // 1) Налоги
  if (c.treasury < 80) c.taxRate = Math.min(0.75, c.taxRate + 0.04);
  else if (c.treasury > 900) c.taxRate = Math.max(0.35, c.taxRate - 0.04);

  // 2) Технологии
  if (!c.currentTech) {
    const t = CE.pickTech(c);
    if (t) c.currentTech = t.id;
  }

  const hostileNear = function (hidx) {
    for (const nb of S.hexes[hidx].neighbors) {
      const h2 = S.hexes[nb];
      if (!h2.land) continue;
      const o = h2.owner;
      if (o === cid || o < 0) continue;
      if (o === S.rebelId || CE.atWar(S, cid, o) || (c.relations[o] || 0) < -30) return true;
    }
    return false;
  };

  // 3) Строительство в тылу
  if (!c.wars.length && c.treasury > 240) {
    let best = -1, bv = -1;
    for (const h of myProv) {
      if (S.hexes[h].builtTurn === S.turn) continue;
      if (hostileNear(h)) continue;
      if (S.hexes[h].dev >= CE.devCapOf(S, cid)) continue;
      const v = S.hexes[h].dev;
      if (v > bv) { bv = v; best = h; }
    }
    if (best >= 0) CE.build(S, cid, best);
  }

  // 3.5) Приграничные трения: отношения медленно портятся
  {
    const neigh = new Set();
    for (const h of myProv) {
      for (const nb of S.hexes[h].neighbors) {
        const h2 = S.hexes[nb];
        if (!h2.land) continue;
        const o = h2.owner;
        if (o >= 0 && o !== cid && o !== S.rebelId && S.countries[o] && S.countries[o].alive && !S.countries[o].isRebel) neigh.add(o);
      }
    }
    if (neigh.size && Math.random() < 0.12 * c.aggr * diff.aggr) {
      const arr = Array.from(neigh);
      const nid = arr[Math.floor(Math.random() * arr.length) % arr.length];
      const drop = 6 + Math.floor(Math.random() * 7);
      c.relations[nid] = Math.max(-100, (c.relations[nid] || 0) - drop);
      S.countries[nid].relations[cid] = c.relations[nid];
    }
  }

  // 4) Рекрутинг
  const border = myProv.filter(h => {
    for (const nb of S.hexes[h].neighbors) {
      const h2 = S.hexes[nb];
      if (!h2.land) continue;
      const o = h2.owner;
      if (o === cid || o < 0) continue;
      if (o === S.rebelId || CE.atWar(S, cid, o) || (c.relations[o] || 0) < -30) return true;
    }
    return false;
  });

  if (c.wars.length && border.length) {
    let budget = c.treasury * 0.55;
    let guard = 0;
    while (budget > 60 && guard++ < 6) {
      let weakest = -1, wv = Infinity;
      for (const h of border) {
        const t = CE.troopsIn(S, h);
        if (t < wv) { wv = t; weakest = h; }
      }
      if (weakest < 0 || wv >= 16000) break;
      const type = CE.aiChooseUnit(S, c, budget);
      const cost = CE.unitCost(S, cid, type, 2000);
      if (cost > budget || cost > c.treasury) break;
      CE.recruit(S, cid, weakest, type, 2000);
      budget -= cost;
    }
  } else if (!c.wars.length) {
    // Мирное время: мобилизация на угрожающей границе или гарнизон столицы
    let threat = false;
    for (const nid in c.relations) {
      if (c.relations[nid] < -20 && S.countries[nid] && S.countries[nid].alive && !S.countries[nid].isRebel) { threat = true; break; }
    }
    if (threat && border.length && c.treasury > 200 && CE.totalTroops(S, cid) < 60000) {
      let weakest = -1, wv = Infinity;
      for (const h of border) {
        const t = CE.troopsInOwned(S, h, cid);
        if (t < wv) { wv = t; weakest = h; }
      }
      if (weakest >= 0 && wv < 10000) {
        CE.recruit(S, cid, weakest, 'inf', 2000);
      }
    } else if (c.capitalIdx >= 0 && c.treasury > 350 && CE.troopsIn(S, c.capitalIdx) < 8000) {
      CE.recruit(S, cid, c.capitalIdx, 'inf', 2000);
    }
  }

  // 5) Дипломатия
  for (const e of c.wars.slice()) {
    const my = c.ws[e] || 0, wt = c.warTurns[e] || 0;
    if (my >= 30 && wt >= 4) CE.requestPeace(S, cid, e, 'contingent');
    else if (my >= 15 && wt >= 6) CE.requestPeace(S, cid, e, 'sq');
    else if (my <= -25 && wt >= 5) CE.requestPeace(S, cid, e, 'sq');
  }
  if (c.wars.length < 2) {
    const neigh = new Set();
    for (const h of myProv) {
      for (const nb of S.hexes[h].neighbors) {
        const h2 = S.hexes[nb];
        if (!h2.land) continue;
        const o = h2.owner;
        if (o >= 0 && o !== cid && o !== S.rebelId) neigh.add(o);
      }
    }
    for (const nid of neigh) {
      const o = S.countries[nid];
      if (!o || !o.alive || o.isRebel) continue;
      if (CE.atWar(S, cid, nid)) continue;
      const rel = c.relations[nid] || 0;
      const myT = CE.totalTroops(S, cid), thT = CE.totalTroops(S, nid);
      const hate = rel < -30 && myT > thT * 1.15;
      const fury = rel <= -70;
      if ((hate || fury) && Math.random() < 0.05 * c.aggr * diff.aggr) {
        CE.declareWar(S, cid, nid);
        break;
      }
    }
  }

  // 6) Перемещение армий
  myProv = CE.provincesOf(S, cid);
  const armies = S.armies.filter(a => a.owner === cid && !a.moved);

  if (c.wars.length) {
    for (const a of armies) {
      if (S.armies.indexOf(a) < 0) continue;
      const reach = CE.reachableHexes(S, a);
      let bestIdx = -1, bestScore = -Infinity;
      const atkP = CE.attackPower(S, a);
      for (const tgt of reach) {
        if (tgt.kind !== 'attack') continue;
        const h = S.hexes[tgt.idx];
        const defP = CE.estimateDefense(S, tgt.idx);
        if (defP <= 0) {
          const sc = 10 + h.dev;
          if (sc > bestScore) { bestScore = sc; bestIdx = tgt.idx; }
          continue;
        }
        const ratio = atkP / defP;
        if (ratio < 0.9) continue;
        let sc = ratio * 4 + h.dev * 0.3;
        if (h.capital >= 0 && h.capital !== S.rebelId) sc += 6;
        if (ratio < 1.15) sc -= 3;
        if (sc > bestScore) { bestScore = sc; bestIdx = tgt.idx; }
      }
      if (bestIdx >= 0) CE.moveArmy(S, a.id, bestIdx);
    }
  } else {
    // Мирное время: концентрация армий на угрожаемых границах
    const candidates = [];
    for (const h of myProv) {
      for (const nb of S.hexes[h].neighbors) {
        const h2 = S.hexes[nb];
        if (!h2.land) continue;
        const o = h2.owner;
        if (o >= 0 && o !== cid && o !== S.rebelId && (c.relations[o] || 0) < -30) {
          candidates.push(h);
          break;
        }
      }
    }
    if (candidates.length && armies.length) {
      let best = -1, bv = Infinity;
      for (const h of candidates) {
        const t = CE.troopsInOwned(S, h, cid);
        if (t < bv) { bv = t; best = h; }
      }
      if (best >= 0 && bv < 6000) {
        armies.sort((x, y) => CE.attackPower(S, y) - CE.attackPower(S, x));
        for (const a of armies) {
          const reach = CE.reachableHexes(S, a);
          if (reach.some(t => t.idx === best && t.kind === 'move')) {
            CE.moveArmy(S, a.id, best);
            break;
          }
        }
      }
    }
  }
};

CE.rebelAI = function (S) {
  const r = S.countries[S.rebelId];
  const provs = CE.provincesOf(S, S.rebelId);
  r.alive = provs.length > 0;
  if (!provs.length) return;
  if (r.treasury > 150 && CE.totalTroops(S, S.rebelId) < 45000) {
    const h = provs[Math.floor(Math.random() * provs.length) % provs.length];
    const cost = CE.unitCost(S, S.rebelId, 'inf', 2000);
    if (r.treasury >= cost) CE.recruit(S, S.rebelId, h, 'inf', 2000);
  }
  if (Math.random() < 0.35) {
    const armies = S.armies.filter(a => a.owner === S.rebelId && !a.moved);
    armies.sort((x, y) => CE.attackPower(S, y) - CE.attackPower(S, x));
    for (const a of armies.slice(0, 2)) {
      const reach = CE.reachableHexes(S, a).filter(t => t.kind === 'attack');
      let best = -1, bs = -1;
      const atkP = CE.attackPower(S, a);
      for (const t of reach) {
        const h = S.hexes[t.idx];
        const defP = CE.estimateDefense(S, t.idx);
        if (defP <= 0) {
          if (h.dev > bs) { bs = h.dev; best = t.idx; }
          continue;
        }
        const ratio = atkP / defP;
        if (ratio > 0.9) {
          const sc = ratio + h.dev * 0.2;
          if (sc > bs) { bs = sc; best = t.idx; }
        }
      }
      if (best >= 0) { CE.moveArmy(S, a.id, best); break; }
    }
  }
};

// ------------------------------------------------------------------ Восстания
CE.bfsDistFromCapital = function (S, c) {
  const dist = new Int16Array(S.hexes.length).fill(99);
  if (c.capitalIdx < 0 || !S.hexes[c.capitalIdx] || S.hexes[c.capitalIdx].owner !== c.id) return dist;
  dist[c.capitalIdx] = 0;
  let q = [c.capitalIdx];
  let d = 0;
  while (q.length && d < 90) {
    d++;
    const next = [];
    for (const cur of q) {
      for (const nb of S.hexes[cur].neighbors) {
        if (dist[nb] !== 99) continue;
        if (!S.hexes[nb].land || S.hexes[nb].owner !== c.id) continue;
        dist[nb] = d;
        next.push(nb);
      }
    }
    q = next;
  }
  return dist;
};

CE.uprisings = function (S) {
  const distCache = {};
  for (const c of S.countries) {
    if (c.alive && !c.isRebel) distCache[c.id] = CE.bfsDistFromCapital(S, c);
  }
  for (const h of S.hexes) {
    if (!h.land || h.owner < 0 || h.owner === S.rebelId) continue;
    const c = S.countries[h.owner];
    if (!c || !c.alive) continue;
    const occupied = h.culture >= 0 && h.culture !== c.id;
    let risk = 0;
    if (occupied) {
      const d = Math.min(distCache[c.id][h.i], 8);
      risk += 0.009 * (1 + d * 0.07);
    }
    if (c.taxRate > 0.55) risk += (c.taxRate - 0.55) * 0.05;
    risk *= CE.techFx(S, c.id).rebel;
    if (risk > 0 && Math.random() < risk) {
      const oldOwner = c;
      h.owner = S.rebelId;
      // Гарнизон старой власти: отступает в соседнюю свою провинцию или гибнет
      const retreats = new Set();
      for (const arr of CE.armiesIn(S, h.i).slice()) {
        if (arr.owner !== oldOwner.id) continue;
        let retreat = -1;
        for (const nb of h.neighbors) {
          if (S.hexes[nb].land && S.hexes[nb].owner === oldOwner.id) { retreat = nb; break; }
        }
        if (retreat >= 0) {
          arr.hex = retreat;
          retreats.add(retreat);
        } else {
          const ai = S.armies.indexOf(arr);
          if (ai >= 0) S.armies.splice(ai, 1);
        }
      }
      for (const r of retreats) CE.mergeArmiesAt(S, r);
      if (S.stats) S.stats.rebellions++;
      CE.addArmy(S, S.rebelId, h.i, 'inf', 3000 + h.dev * 400);
      CE.log(S, `🔥 Восстание! Провинция «${h.name}» (${oldOwner.name}) возмущена и выходит из состава державы.`, 'war');
      if (h.capital >= 0) CE.capitalCaptureCheck(S, h.i);
    }
  }
};

// ------------------------------------------------------------------ Конец хода
CE.armyAttrition = function (S, cid, frac) {
  for (const a of S.armies) {
    if (a.owner !== cid) continue;
    CE.applyLosses(a.units, frac);
  }
};

CE.checkEliminations = function (S) {
  for (const c of S.countries) {
    if (c.isRebel || !c.alive) continue;
    if (CE.provincesOf(S, c.id).length > 0) continue;
    c.alive = false;
    c.eliminatedTurn = S.turn;
    // Удалить армии и завершить войны
    for (let i = S.armies.length - 1; i >= 0; i--) if (S.armies[i].owner === c.id) S.armies.splice(i, 1);
    for (const other of c.wars.slice()) {
      const O = S.countries[other];
      if (O) {
        O.wars = O.wars.filter(x => x !== c.id);
        delete O.ws[c.id];
      }
    }
    c.wars = [];
    CE.log(S, `💀 Государство ${c.name} пало и кануло в историю.`, 'war');
  }
  const r = S.countries[S.rebelId];
  r.alive = CE.provincesOf(S, S.rebelId).length > 0;
};

CE.checkVictory = function (S) {
  if (S.gameOver) return;
  const p = S.countries[0];
  if (!p.alive) {
    S.gameOver = {
      win: false, title: 'Поражение',
      text: `Государство «${p.name}» уничтожено. Империя пала под ударами врагов в ${CE.yearOf(S)} году.`
    };
    return;
  }
  const mine = CE.provincesOf(S, p.id).length;
  if (mine / S.landCount >= (S.settings.victoryShare || 0.6)) {
    S.gameOver = {
      win: true, title: 'Доминирование',
      text: `«${p.name}» контролирует ${CE.fmt.pct(mine / S.landCount)} всех провинций мира. Мир признал ваш венец!`
    };
    return;
  }
  const others = S.countries.filter(c => !c.isRebel && c.alive && c.id !== 0).length;
  const rebels = CE.provincesOf(S, S.rebelId).length;
  if (others === 0 && rebels === 0) {
    S.gameOver = {
      win: true, title: 'Полное завоевание',
      text: `Все государства ликвидированы, мятежи подавлены. «${p.name}» — единственный венец мира (${CE.yearOf(S)}).`
    };
  }
};

CE.endTurn = function (S) {
  if (S.gameOver) return;

  // 0) Долготы войн
  for (const c of S.countries) {
    if (!c.alive) continue;
    for (const e of c.wars) c.warTurns[e] = (c.warTurns[e] || 0) + 1;
  }

  // 1) Экономика и исследования
  for (const c of S.countries) {
    if (!c.alive) continue;
    const inc = CE.incomeOf(S, c.id);
    const up = CE.upkeepOf(S, c.id);
    c.treasury += inc - up;
    if (c.treasury < 0) {
      c.treasury = 0;
      if (inc < up) {
        CE.armyAttrition(S, c.id, 0.04);
        if (CE.isHuman(S, c.id)) CE.log(S, 'Казна пуста — армии несут потери от дезертирства (−4%).', 'eco');
      }
    }
    if (!c.isRebel) {
      c.research += CE.researchOf(S, c.id);
      if (c.currentTech) {
        const t = CE.TECHS.find(x => x.id === c.currentTech);
        if (t && c.research >= t.cost) {
          c.research -= t.cost;
          c.techs[t.id] = 1;
          c.currentTech = null;
          if (!c.isRebel) CE.log(S, `🔬 ${c.name}: изучена технология «${t.name}».`, c.isPlayer ? 'good' : 'info');
        }
      }
    }
  }

  // 2) Действия ИИ
  for (const c of S.countries) {
    if (c.alive && c.isAI) CE.aiTurn(S, c.id);
  }
  CE.rebelAI(S);

  // 3) Восстания и недовольство
  CE.uprisings(S);

  // 4) Пассивный рост застройки
  for (const h of S.hexes) {
    if (!h.land || h.owner < 0 || h.owner === S.rebelId) continue;
    const c = S.countries[h.owner];
    if (!c || !c.alive) continue;
    if (h.dev < CE.devCapOf(S, c.id) && Math.random() < 0.02) h.dev++;
  }

  // 5) Дрейф отношений
  for (let i = 0; i < S.countries.length; i++) {
    const A = S.countries[i];
    if (A.isRebel || !A.alive) continue;
    for (let j = i + 1; j < S.countries.length; j++) {
      const B = S.countries[j];
      if (B.isRebel || !B.alive) continue;
      let rel = A.relations[j] || 0;
      if (rel !== 0) {
        const fx = CE.techFx(S, A.id);
        const step = Math.min(Math.abs(rel), 0.12 * fx.drift);
        rel -= Math.sign(rel) * step;
        A.relations[j] = rel;
        B.relations[i] = rel;
      }
    }
  }

  // 6) Сброс флагов хода
  for (const a of S.armies) a.moved = 0;

  // 7) Ликвидации и победа
  CE.checkEliminations(S);
  S.turn++;
  CE.checkVictory(S);
};

// ------------------------------------------------------------------ Новая игра
CE.newGame = function (settings) {
  settings = settings || {};
  const sizeKey = settings.size || 'medium';
  const sz = CE.MAP_SIZES[sizeKey] || CE.MAP_SIZES.medium;
  const seed = (settings.seed >>> 0) || ((Math.random() * 1e9) >>> 0);
  const difficulty = CE.DIFFICULTIES[settings.difficulty] ? settings.difficulty : 'normal';
  const allAI = !!settings.allAI;

  const world = CE.generateWorld({ cols: sz.cols, rows: sz.rows, seed: seed });
  const rng = CE.mulberry32((seed ^ 0xA5A5A5) >>> 0);
  const plan = CE.planCountries(world, settings.countries || 5, rng);
  const diff = CE.DIFFICULTIES[difficulty];

  const S = {
    v: 1,
    seed: seed,
    turn: 1,
    startYear: settings.startYear || 1900,
    cols: world.cols,
    rows: world.rows,
    landCount: world.landCount,
    worldW: world.worldW,
    worldH: world.worldH,
    hexes: world.hexes,
    edges: world.edges,
    countries: [],
    armies: [],
    nextId: 1,
    nextOffer: 1,
    offers: [],
    log: [],
    stats: { wars: 0, peaces: 0, rebellions: 0, battles: 0 },
    gameOver: null,
    settings: {
      size: sizeKey, countries: plan.count,
      startYear: settings.startYear || 1900, difficulty: difficulty,
      seed: seed, playerName: settings.playerName || '',
      playerColorIdx: settings.playerColorIdx != null ? settings.playerColorIdx : 0,
      victoryShare: settings.victoryShare || 0.6,
      allAI: allAI
    }
  };

  // Цвета
  const pIdx = S.settings.playerColorIdx;
  const aiColors = CE.COLORS.filter((_, idx) => idx !== pIdx);

  for (let i = 0; i < plan.count; i++) {
    const isPlayer = (i === 0 && !allAI);
    const c = {
      id: i,
      name: (i === 0 && settings.playerName) ? settings.playerName : plan.names[i],
      leader: plan.leaders[i],
      color: isPlayer ? CE.COLORS[pIdx] : aiColors[i % aiColors.length],
      isPlayer: isPlayer,
      isAI: !isPlayer,
      isRebel: false,
      alive: true,
      treasury: Math.round(320 * (isPlayer ? 1 : diff.ai)),
      taxRate: 0.5,
      research: 0,
      currentTech: null,
      techs: {},
      wars: [],
      ws: {},
      warTurns: {},
      relations: {},
      aggr: 0.5 + rng(),
      capitalIdx: plan.capitals[i],
      eliminatedTurn: -1
    };
    S.countries.push(c);
  }

  // Повстанцы
  const rebelId = plan.count;

  // Исторические напряжённости: часть пар стран стартует с плохими отношениями
  for (let i = 0; i < plan.count; i++) {
    for (let j = i + 1; j < plan.count; j++) {
      if (rng() < 0.55) {
        const rel = -(15 + Math.floor(rng() * 41)); // от -15 до -55
        S.countries[i].relations[j] = rel;
        S.countries[j].relations[i] = rel;
      }
    }
  }

  S.rebelId = rebelId;
  S.countries.push({
    id: rebelId, name: 'Повстанцы', leader: '—', color: CE.REBEL_COLOR,
    isPlayer: false, isAI: true, isRebel: true, alive: true,
    treasury: 100, taxRate: 0, research: 0, currentTech: null, techs: {},
    wars: [], ws: {}, warTurns: {}, relations: {}, aggr: 1,
    capitalIdx: -1, eliminatedTurn: -1
  });

  // Владение и стартовое развитие
  for (let i = 0; i < plan.count; i++) {
    for (const h of plan.provinces[i]) {
      const hex = S.hexes[h];
      hex.owner = i;
      hex.culture = i;
      hex.dev = 1 + Math.floor(rng() * 3);
    }
    const cap = S.hexes[plan.capitals[i]];
    cap.capital = i;
    cap.dev = 4;
  }

  // Стартовые армии
  for (let i = 0; i < plan.count; i++) {
    CE.addArmy(S, i, plan.capitals[i], 'inf', 12000);
    let extra = 0;
    for (const h of plan.provinces[i]) {
      if (h === plan.capitals[i]) continue;
      if (extra >= 3) break;
      CE.addArmy(S, i, h, 'inf', 4000);
      extra++;
    }
  }

  CE.log(S, `📜 ${CE.yearOf(S)} год. Новая игра: карта «${CE.MAP_SIZES[sizeKey].label}», семя ${seed}, государств: ${plan.count}, сложность: ${diff.name}.`, 'good');
  return S;
};

// Сериализация (state уже «плоский», кроме Set/Map — их в state нет)
CE.serialize = function (S) {
  const copy = JSON.parse(JSON.stringify(S));
  return JSON.stringify(copy);
};

CE.deserialize = function (str) {
  const S = JSON.parse(str);
  if (!S || S.v !== 1 || !S.hexes || !S.countries) throw new Error('Сохранение не совместимо');
  return S;
};