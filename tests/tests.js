'use strict';
/* Интеграционные тесты игровой логики (запускаются в vm-контексте node). */
function assert(cond, msg) { if (!cond) throw new Error('ASSERT: ' + msg); }

function checkInvariants(S, where) {
  where = where || '';
  const seenArmyHex = new Set();
  for (const h of S.hexes) {
    if (!h.land) {
      assert(h.owner === -1, where + ': water has owner ' + h.owner);
      continue;
    }
    assert(h.owner >= 0 && h.owner < S.countries.length, where + ': land owner bad ' + h.owner);
    assert(Number.isFinite(h.dev) && h.dev >= 0, where + ': dev bad');
  }
  for (const a of S.armies) {
    assert(a.owner >= 0 && a.owner < S.countries.length, where + ': army owner bad');
    const h = S.hexes[a.hex];
    assert(h && h.land, where + ': army on water/out');
    assert(a.owner === h.owner, where + ': army ' + a.owner + ' in hex owned by ' + h.owner);
    const key = a.owner + ':' + a.hex;
    assert(!seenArmyHex.has(key), where + ': duplicate army stack ' + key);
    seenArmyHex.add(key);
    for (const u of a.units) assert(Number.isFinite(u.n) && u.n >= 0, where + ': unit n bad');
  }
  for (const c of S.countries) {
    assert(Number.isFinite(c.treasury) && c.treasury >= 0, where + ': treasury bad ' + c.name);
    assert(c.taxRate >= 0 && c.taxRate <= 1, where + ': taxRate bad');
    if (c.wars) {
      for (const e of c.wars) {
        assert(S.countries[e].wars.indexOf(c.id) >= 0, where + ': war asymmetric ' + c.id + '-' + e);
      }
    }
    let caps = 0;
    for (const h of S.hexes) if (h.land && h.capital === c.id) caps++;
    assert(caps <= 1, where + ': multiple capitals for ' + c.id);
    if (c.capitalIdx >= 0) {
      assert(S.hexes[c.capitalIdx].capital === c.id, where + ': capitalIdx mismatch ' + c.id);
    }
  }
}

// --------------------------------------------------------------- 1) Генерация карты
(function testMapgen() {
  for (const size of ['small', 'medium', 'large']) {
    const sz = CE.MAP_SIZES[size];
    for (const seed of [1, 42, 1337, 999999]) {
      const w = CE.generateWorld({ cols: sz.cols, rows: sz.rows, seed: seed });
      assert(w.landCount > 40, size + '/' + seed + ': land too small ' + w.landCount);
      const ratio = w.landCount / (w.cols * w.rows);
      assert(ratio > 0.2 && ratio < 0.62, size + '/' + seed + ': ratio ' + ratio.toFixed(2));
      for (const h of w.hexes) {
        for (const nb of h.neighbors) {
          assert(w.hexes[nb].neighbors.indexOf(h.i) >= 0, 'asymmetric neighbors ' + h.i + '<->' + nb);
        }
      }
    }
  }
  console.log('OK mapgen');
})();

// --------------------------------------------------------------- 2) Полные симуляции (все за ИИ)
(function testSimulations() {
  const configs = [
    { size: 'small', seed: 7, countries: 4 },
    { size: 'medium', seed: 2024, countries: 5 },
    { size: 'medium', seed: 31337, countries: 6 },
    { size: 'large', seed: 555, countries: 5 }
  ];
  for (const cfg of configs) {
    const S = CE.newGame({ size: cfg.size, seed: cfg.seed, countries: cfg.countries, allAI: true, difficulty: 'normal', startYear: 1900 });
    checkInvariants(S, 'start');
    let turns = 0;
    while (!S.gameOver && turns < 250) {
      CE.endTurn(S);
      turns++;
      if (turns % 10 === 0) checkInvariants(S, 't' + turns);
    }
    checkInvariants(S, 'end');
    // сериализация
    const S2 = CE.deserialize(CE.serialize(S));
    assert(S2.turn === S.turn, 'serialize roundtrip');
    assert(S2.hexes.length === S.hexes.length, 'serialize hexes');
    const counts = S.countries.map(c => c.id + ':' + CE.provincesOf(S, c.id).length).join(' ');
    const warDecls = S.stats ? S.stats.wars : 0;
    const peaces = S.stats ? S.stats.peaces : 0;
    console.log('OK sim', cfg.size, cfg.seed, '->', turns, 'turns;',
      S.gameOver ? (S.gameOver.win ? 'victory: ' + S.gameOver.title : 'defeat') : 'ongoing;',
      '| wars:', warDecls, 'peaces:', peaces, '|', counts);
    if (cfg.size !== 'large') {
      assert(warDecls >= 1, 'AI должен хотя бы раз воевать за 250 ходов (' + cfg.size + '/' + cfg.seed + ')');
    }
  }
})();

// --------------------------------------------------------------- 3) Действия игрока
(function testPlayerActions() {
  const S = CE.newGame({ size: 'small', seed: 11, countries: 4, startYear: 1900 });
  const p = S.countries[0];
  assert(p.isPlayer && !p.isAI, 'player flags');
  assert(S.countries[1].isAI, 'ai flags');

  // Столица и армия есть
  assert(p.capitalIdx >= 0 && S.hexes[p.capitalIdx].owner === 0, 'capital');
  const capArmy = CE.armyOf(S, p.capitalIdx, 0);
  assert(capArmy && CE.armyTroops(capArmy) >= 12000, 'capital army');

  // Набор войск
  const t0 = p.treasury;
  let res = CE.recruit(S, 0, p.capitalIdx, 'inf', 5000);
  assert(res.ok, 'recruit ok: ' + res.why);
  assert(p.treasury === t0 - res.cost, 'recruit cost');
  assert(CE.armyTroops(CE.armyOf(S, p.capitalIdx, 0)) === 17000, 'recruit merged');

  // Строительство (пополняем казну для детерминированности)
  p.treasury += 2000;
  const h = S.hexes[p.capitalIdx];
  const dev0 = h.dev;
  res = CE.build(S, 0, p.capitalIdx);
  assert(res.ok, 'build ok: ' + res.why);
  assert(h.dev === dev0 + 1, 'dev grew');
  res = CE.build(S, 0, p.capitalIdx);
  assert(!res.ok, 'build twice blocked');

  // Смена столицы
  const oldCap = p.capitalIdx;
  const own = CE.provincesOf(S, 0).filter(x => x !== oldCap);
  res = CE.setCapital(S, 0, own[0]);
  assert(res.ok, 'capital move: ' + res.why);
  assert(S.hexes[own[0]].capital === 0 && S.hexes[oldCap].capital === -1, 'capital flags');
  assert(p.capitalIdx === own[0], 'capitalIdx');
  CE.setCapital(S, 0, oldCap); // вернуть
  assert(S.hexes[oldCap].capital === 0 && p.capitalIdx === oldCap, 'capital restored');

  // Исследования
  res = CE.setResearch(S, 0, 'academy');
  assert(res.ok, 'research set');
  assert(p.currentTech === 'academy', 'currentTech');
  res = CE.setResearch(S, 0, 'mechanized');
  assert(!res.ok, 'prereq enforced');

  // Перемещение армии в соседнюю свою провинцию
  let moved = false;
  for (const nb of S.hexes[p.capitalIdx].neighbors) {
    if (S.hexes[nb].land && S.hexes[nb].owner === 0 && nb !== p.capitalIdx) {
      const a2 = CE.armyOf(S, p.capitalIdx, 0);
      res = CE.moveArmy(S, a2.id, nb);
      assert(res.ok, 'move ok: ' + res.why);
      assert(S.hexes[nb].owner === 0 && CE.armyOf(S, nb, 0), 'army arrived');
      moved = true;
      break;
    }
  }
  assert(moved, 'found a friendly neighbor to move into');

  // Ходы
  for (let i = 0; i < 15; i++) { CE.endTurn(S); checkInvariants(S, 'player t' + i); }
  assert(p.research > 0 || p.techs['academy'], 'research progresses');
  console.log('OK player actions');
})();

// --------------------------------------------------------------- 4) Война, бой, мир
(function testWar() {
  const S = CE.newGame({ size: 'small', seed: 23, countries: 4, allAI: false, difficulty: 'normal' });
  // Найдём две соседние страны
  let a = -1, b = -1;
  outer:
  for (const h of S.hexes) {
    if (!h.land || h.owner < 0 || h.owner === S.rebelId) continue;
    for (const nb of h.neighbors) {
      const h2 = S.hexes[nb];
      if (h2.land && h2.owner >= 0 && h2.owner !== h.owner && h2.owner !== S.rebelId) {
        a = h.owner; b = h2.owner;
        break outer;
      }
    }
  }
  assert(a >= 0, 'found adjacent countries');

  let res = CE.declareWar(S, a, b);
  assert(res.ok, 'war declared');
  assert(CE.atWar(S, a, b) && CE.atWar(S, b, a), 'war symmetric');

  // Усиливаем армию a на границе и атакуем провинцию b
  const provsB = CE.provincesOf(S, b);
  assert(provsB.length, 'enemy has provinces');
  let srcHex = -1;
  outer2:
  for (const h of S.hexes) {
    if (!h.land || h.owner !== a) continue;
    for (const nb of h.neighbors) {
      if (S.hexes[nb].owner === b) { srcHex = h.i; break outer2; }
    }
  }
  assert(srcHex >= 0, 'border between a and b exists');
  CE.addArmy(S, a, srcHex, 'cav', 50000); // подкрепление
  const attacker = CE.armyOf(S, srcHex, a);
  assert(attacker, 'attacker exists');
  attacker.moved = 0;
  const targetIdx = S.hexes[srcHex].neighbors.find(nb => S.hexes[nb].owner === b);
  assert(targetIdx >= 0, 'target adjacent');
  const before = CE.provincesOf(S, b).length;
  res = CE.moveArmy(S, attacker.id, targetIdx);
  assert(res.ok, 'attack move: ' + res.why);
  assert(res.battle, 'battle happened');
  assert(['win', 'lose', 'capture'].indexOf(res.battle.result) >= 0, 'battle result ' + res.battle.result);
  if (res.battle.result !== 'lose') {
    assert(S.hexes[targetIdx].owner === a, 'province captured');
    assert(CE.provincesOf(S, b).length === before - 1 || S.hexes[targetIdx].capital >= 0, 'enemy lost province or it was capital');
    assert((S.countries[a].ws[b] || 0) > 0, 'war score grew');
  }
  checkInvariants(S, 'war');

  // Мир: если в войне участвует человек (страна 0) — предложение ИИ должно стать offer
  if (a === 0 || b === 0) {
    const ai = (a === 0) ? b : a;
    const r2 = CE.requestPeace(S, ai, 0, 'sq'); // ИИ -> игроку
    assert(r2.ok && r2.queued, 'offer queued: ' + JSON.stringify(r2));
    assert(S.offers.length >= 1, 'offer exists');
    const r3 = CE.answerOffer(S, S.offers[0].id, true);
    assert(r3.ok && r3.accepted, 'offer accepted');
    assert(!CE.atWar(S, 0, ai), 'war ended after accepted offer');
  }

  // Мир ИИ<->ИИ решается немедленно (с повтором на случай 10% отказа)
  let x = -1, y = -1;
  for (const c of S.countries) {
    if (c.isRebel || c.id === 0 || !c.alive) continue;
    if (x < 0) x = c.id;
    else if (y < 0) { y = c.id; break; }
  }
  if (x >= 0 && y >= 0 && !CE.atWar(S, x, y)) {
    const r5 = CE.declareWar(S, x, y);
    assert(r5.ok, 'second war declared');
    let done = false;
    for (let k = 0; k < 8 && !done; k++) {
      const r6 = CE.requestPeace(S, x, y, 'sq');
      if (!r6.ok && r6.declined) continue;
      assert(r6.ok, 'ai vs ai peace: ' + JSON.stringify(r6));
      done = true;
    }
    assert(!CE.atWar(S, x, y), 'ai war ended');
  }
  checkInvariants(S, 'peace');
  console.log('OK war & peace');
})();

// --------------------------------------------------------------- 5) Восстания и повстанцы
(function testRebels() {
  const S = CE.newGame({ size: 'small', seed: 77, countries: 4, allAI: true });
  // Принудительно оккупировем провинции: передадим часть страны 1 стране 0 и прогоним ходы
  const provs1 = CE.provincesOf(S, 1);
  for (let k = 0; k < Math.min(6, provs1.length); k++) {
    const h = S.hexes[provs1[k]];
    h.owner = 0; // оккупация без боя
    const g = CE.armyOf(S, h.i, 1);
    if (g) { const i = S.armies.indexOf(g); if (i >= 0) S.armies.splice(i, 1); }
  }
  let sawRebel = false;
  for (let t = 0; t < 120 && !S.gameOver; t++) {
    CE.endTurn(S);
    if (CE.provincesOf(S, S.rebelId).length > 0) { sawRebel = true; break; }
  }
  checkInvariants(S, 'rebels');
  console.log('OK rebellions (sawRebel=' + sawRebel + ')');
})();

console.log('ALL TESTS PASSED');