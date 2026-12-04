'use strict';
/*
  ui.js: отрисовка карты на canvas, ввод мыши, боковые панели, модальные окна,
  сохранение/загрузка, привязка кнопок. Требует core.js, map.js, logic.js.
*/
var CE = (typeof globalThis !== 'undefined') ? (globalThis.CE = globalThis.CE || {}) : {};

CE.UI = {};

(function () {
  const UI = CE.UI;
  UI.state = null;
  UI.view = { scale: 1, ox: 0, oy: 0 };
  UI.selHex = -1;
  UI.selArmy = -1;
  UI.tab = 'province';
  UI.hoverHex = -1;
  UI.modalLocked = false;
  UI._colorIdx = 0;
  UI._edgeCache = null;

  let canvas, ctx, dpr = 1;
  let toastTimer = null;
  let dragInfo = null;

  const SAVE_SLOT = 'ce_save_v1';
  const AUTO_SLOT = 'ce_auto_v1';

  const $ = function (s) { return document.querySelector(s); };
  const esc = function (s) {
    return String(s).replace(/&/g, '&amp;').replace(/</g, '&lt;')
      .replace(/>/g, '&gt;').replace(/"/g, '&quot;');
  };
  const safeGet = function (k) { try { return localStorage.getItem(k); } catch (e) { return null; } };
  const safeSet = function (k, v) { try { localStorage.setItem(k, v); return true; } catch (e) { return false; } };

  const playerId = function () { return 0; };
  const findArmy = function (id) {
    for (const a of UI.state.armies) if (a.id === id) return a;
    return null;
  };

  // --------------------------------------------------------------- Инициализация
  UI.init = function () {
    canvas = $('#map');
    ctx = canvas.getContext('2d');
    window.addEventListener('resize', function () { UI.resize(); });
    bindTopbar();
    bindTabs();
    bindMap();
    bindKeys();
    bindDelegates();
    $('#file-import').addEventListener('change', function (e) {
      const f = e.target.files && e.target.files[0];
      if (!f) return;
      const reader = new FileReader();
      reader.onload = function () { UI.loadFromString(String(reader.result), 'Сохранение загружено из файла'); };
      reader.readAsText(f);
      e.target.value = '';
    });
    UI.showStart();
  };

  UI.resize = function () {
    if (!canvas) return;
    const wrap = $('#mapwrap');
    dpr = window.devicePixelRatio || 1;
    canvas.width = Math.max(1, Math.round(wrap.clientWidth * dpr));
    canvas.height = Math.max(1, Math.round(wrap.clientHeight * dpr));
    UI.draw();
  };

  UI.fitView = function () {
    const S = UI.state;
    if (!S) return;
    const wrap = $('#mapwrap');
    const sx = wrap.clientWidth / S.worldW, sy = wrap.clientHeight / S.worldH;
    UI.view.scale = CE.clamp(Math.min(sx, sy) * 0.98, 0.3, 4);
    UI.view.ox = (wrap.clientWidth - S.worldW * UI.view.scale) / 2;
    UI.view.oy = (wrap.clientHeight - S.worldH * UI.view.scale) / 2;
    UI.draw();
  };

  // --------------------------------------------------------------- Отрисовка
  function polyPath(c, h) {
    const p = h.corners;
    c.moveTo(p[0], p[1]);
    for (let k = 1; k < 6; k++) c.lineTo(p[k * 2], p[k * 2 + 1]);
    c.closePath();
  }

  function rrPath(c, x, y, w, h, r) {
    c.beginPath();
    c.moveTo(x + r, y);
    c.arcTo(x + w, y, x + w, y + h, r);
    c.arcTo(x + w, y + h, x, y + h, r);
    c.arcTo(x, y + h, x, y, r);
    c.arcTo(x, y, x + w, y, r);
    c.closePath();
  }

  function drawStar(x, y, r, fill, stroke, lw) {
    ctx.beginPath();
    for (let i = 0; i < 10; i++) {
      const ang = -Math.PI / 2 + i * Math.PI / 5;
      const rad = (i % 2 === 0) ? r : r * 0.45;
      const px = x + rad * Math.cos(ang), py = y + rad * Math.sin(ang);
      if (i === 0) ctx.moveTo(px, py); else ctx.lineTo(px, py);
    }
    ctx.closePath();
    ctx.fillStyle = fill; ctx.fill();
    ctx.strokeStyle = stroke; ctx.lineWidth = lw; ctx.stroke();
  }

  UI._rgbCache = {};
  function countryRgb(id) {
    const S = UI.state;
    if (id < 0 || id >= S.countries.length) return [95, 100, 108];
    if (!UI._rgbCache[id]) UI._rgbCache[id] = CE.hexToRgb(S.countries[id].color);
    return UI._rgbCache[id];
  }

  const TERRAIN_TINT = [[122, 160, 90], [46, 93, 52], [107, 90, 62], [112, 112, 122]];

  function hexFill(h) {
    const base = (h.owner >= 0) ? countryRgb(h.owner) : [95, 100, 108];
    let col = CE.mixRgb(base, TERRAIN_TINT[h.terrain] || TERRAIN_TINT[0], 0.16);
    const t = ((h.dev - 1) / 12) * 0.5;
    col = CE.mixRgb(col, [255, 250, 228], t * 0.55);
    return CE.rgbStr(col);
  }

  function edgePoints() {
    if (UI._edgeCache) return UI._edgeCache;
    const S = UI.state;
    const map = {};
    for (const pair of S.edges) {
      const i = pair[0], j = pair[1];
      const hi = S.hexes[i], hj = S.hexes[j];
      if (!hi.land && !hj.land) { map[i + ':' + j] = null; continue; }
      const land = hi.land ? hi : hj;
      const water = hi.land ? hj : hi;
      const midx = (land.x + water.x) / 2, midy = (land.y + water.y) / 2;
      const lim = (CE.HEX_SIZE * 0.8) * (CE.HEX_SIZE * 0.8);
      const cs = [];
      for (let k = 0; k < 6; k++) {
        const x = land.corners[k * 2], y = land.corners[k * 2 + 1];
        const d = (x - midx) * (x - midx) + (y - midy) * (y - midy);
        if (d < lim) cs.push(x, y);
      }
      map[i + ':' + j] = (cs.length === 4) ? cs : null;
    }
    UI._edgeCache = map;
    return map;
  }

  UI.draw = function () {
    if (!ctx) return;
    const S = UI.state;
    const W = canvas.width / dpr, H = canvas.height / dpr;
    ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
    const g = ctx.createLinearGradient(0, 0, 0, H);
    g.addColorStop(0, '#15395a'); g.addColorStop(1, '#0b2033');
    ctx.fillStyle = g; ctx.fillRect(0, 0, W, H);
    if (!S) { ctx.setTransform(1, 0, 0, 1, 0, 0); return; }

    const v = UI.view;
    const inv = 1 / v.scale;
    ctx.setTransform(dpr * v.scale, 0, 0, dpr * v.scale, dpr * v.ox, dpr * v.oy);

    // 1) Заливка провинций
    for (const h of S.hexes) {
      if (!h.land) continue;
      ctx.beginPath(); polyPath(ctx, h);
      ctx.fillStyle = hexFill(h);
      ctx.fill();
    }

    // 2) Подсветка достижимых целей выбранной армии
    if (UI.selArmy >= 0) {
      const a = findArmy(UI.selArmy);
      if (a && !a.moved && a.owner === playerId()) {
        for (const t of CE.reachableHexes(S, a)) {
          const h = S.hexes[t.idx];
          ctx.beginPath(); polyPath(ctx, h);
          ctx.fillStyle = (t.kind === 'attack') ? 'rgba(235,70,55,0.26)' : 'rgba(95,225,125,0.22)';
          ctx.fill();
          ctx.strokeStyle = (t.kind === 'attack') ? 'rgba(255,105,90,0.9)' : 'rgba(125,240,155,0.85)';
          ctx.lineWidth = 2 * inv;
          ctx.stroke();
        }
      }
    }

    // 3) Границы и побережья
    const cache = edgePoints();
    for (const pair of S.edges) {
      const i = pair[0], j = pair[1];
      const pts = cache[i + ':' + j];
      if (!pts) continue;
      const hi = S.hexes[i], hj = S.hexes[j];
      let color, wdt;
      if (hi.land && hj.land) {
        if (hi.owner === hj.owner && hi.owner >= 0) { color = 'rgba(255,255,255,0.10)'; wdt = 1; }
        else { color = 'rgba(6,10,16,0.92)'; wdt = 2.4; }
      } else { color = '#0a1e30'; wdt = 2; }
      ctx.strokeStyle = color;
      ctx.lineWidth = wdt * inv;
      ctx.beginPath();
      ctx.moveTo(pts[0], pts[1]);
      ctx.lineTo(pts[2], pts[3]);
      ctx.stroke();
    }

    // 4) Названия провинций (при достаточном зуме)
    if (v.scale >= 0.8) {
      ctx.font = Math.max(8, 8 * inv) + 'px system-ui, sans-serif';
      ctx.textAlign = 'center'; ctx.textBaseline = 'middle';
      ctx.fillStyle = 'rgba(8,14,20,0.72)';
      for (const h of S.hexes) {
        if (!h.land) continue;
        ctx.fillText(h.name, h.x, h.y - CE.HEX_SIZE * 0.72);
      }
    }

    // 5) Столицы
    for (const h of S.hexes) {
      if (!h.land || h.capital < 0) continue;
      drawStar(h.x, h.y - CE.HEX_SIZE * 0.3, 6.5, '#ffd76a', '#3a2c07', 1.2 * inv);
    }

    // 6) Армии
    ctx.textAlign = 'center'; ctx.textBaseline = 'middle';
    for (const a of S.armies) {
      const h = S.hexes[a.hex];
      if (!h || !h.land) continue;
      const troops = CE.armyTroops(a);
      if (troops <= 0) continue;
      const c = S.countries[a.owner];
      const fs = Math.max(8.5, 8 * inv);
      ctx.font = '700 ' + fs + 'px system-ui, sans-serif';
      const label = CE.fmt.k(troops);
      const tw = ctx.measureText(label).width;
      const bw = tw + fs * 1.5, bh = fs * 1.6;
      const bx = h.x - bw / 2, by = h.y + bh * 0.15;
      ctx.globalAlpha = a.moved ? 0.5 : 1;
      ctx.fillStyle = 'rgba(8,12,18,0.88)';
      rrPath(ctx, bx, by, bw, bh, bh / 2);
      ctx.fill();
      ctx.strokeStyle = c ? c.color : '#888';
      ctx.lineWidth = 1.5 * inv;
      ctx.stroke();
      ctx.fillStyle = '#fff';
      ctx.fillText(label, h.x, by + bh / 2 + fs * 0.06);
      ctx.globalAlpha = 1;
    }

    // 7) Наведение и выделение
    if (UI.hoverHex >= 0 && S.hexes[UI.hoverHex] && S.hexes[UI.hoverHex].land && UI.hoverHex !== UI.selHex) {
      ctx.beginPath(); polyPath(ctx, S.hexes[UI.hoverHex]);
      ctx.strokeStyle = 'rgba(255,255,255,0.8)';
      ctx.lineWidth = 1.7 * inv;
      ctx.stroke();
    }
    if (UI.selHex >= 0 && S.hexes[UI.selHex] && S.hexes[UI.selHex].land) {
      ctx.beginPath(); polyPath(ctx, S.hexes[UI.selHex]);
      ctx.strokeStyle = '#ffd76a';
      ctx.lineWidth = 2.6 * inv;
      ctx.stroke();
    }
    ctx.setTransform(1, 0, 0, 1, 0, 0);
  };

  // --------------------------------------------------------------- Ввод
  function screenToWorld(cx, cy) {
    const rect = canvas.getBoundingClientRect();
    const v = UI.view;
    return { x: (cx - rect.left - v.ox) / v.scale, y: (cy - rect.top - v.oy) / v.scale };
  }

  function bindMap() {
    canvas.addEventListener('wheel', function (e) {
      e.preventDefault();
      const rect = canvas.getBoundingClientRect();
      const sx = e.clientX - rect.left, sy = e.clientY - rect.top;
      const v = UI.view;
      const wx = (sx - v.ox) / v.scale, wy = (sy - v.oy) / v.scale;
      const f = (e.deltaY < 0) ? 1.13 : 1 / 1.13;
      v.scale = CE.clamp(v.scale * f, 0.3, 4);
      v.ox = sx - wx * v.scale;
      v.oy = sy - wy * v.scale;
      UI.draw();
    }, { passive: false });

    canvas.addEventListener('mousedown', function (e) {
      dragInfo = { x: e.clientX, y: e.clientY, ox: UI.view.ox, oy: UI.view.oy, btn: e.button, moved: false };
    });

    window.addEventListener('mousemove', function (e) {
      if (dragInfo) {
        const dx = e.clientX - dragInfo.x, dy = e.clientY - dragInfo.y;
        if (Math.abs(dx) + Math.abs(dy) > 4) dragInfo.moved = true;
        if (dragInfo.moved) {
          UI.view.ox = dragInfo.ox + dx;
          UI.view.oy = dragInfo.oy + dy;
          UI.hideTooltip();
          UI.draw();
        }
        return;
      }
      if (!UI.state || !canvas) return;
      const rect = canvas.getBoundingClientRect();
      if (e.clientX < rect.left || e.clientX > rect.right || e.clientY < rect.top || e.clientY > rect.bottom) {
        if (UI.hoverHex !== -1) { UI.hoverHex = -1; UI.draw(); }
        UI.hideTooltip();
        return;
      }
      const w = screenToWorld(e.clientX, e.clientY);
      const idx = CE.worldToHex(UI.state, w.x, w.y);
      if (idx !== UI.hoverHex) { UI.hoverHex = idx; UI.draw(); }
      if (idx >= 0 && UI.state.hexes[idx].land) UI.showTooltip(e.clientX, e.clientY, idx);
      else UI.hideTooltip();
    });

    window.addEventListener('mouseup', function (e) {
      if (!dragInfo) return;
      const d = dragInfo;
      dragInfo = null;
      if (d.btn === 0 && !d.moved) UI.mapClick(e);
      else if (d.btn === 2 && !d.moved) {
        UI.selHex = -1; UI.selArmy = -1;
        renderAll();
      }
    });

    canvas.addEventListener('contextmenu', function (e) { e.preventDefault(); });
  }

  UI.mapClick = function (e) {
    const S = UI.state;
    if (!S) return;
    const w = screenToWorld(e.clientX, e.clientY);
    const idx = CE.worldToHex(S, w.x, w.y);
    if (idx < 0 || !S.hexes[idx].land) {
      UI.selHex = -1; UI.selArmy = -1;
      renderAll();
      return;
    }
    // Клик по цели: переместить выбранную армию
    if (UI.selArmy >= 0) {
      const a = findArmy(UI.selArmy);
      if (a && a.owner === playerId() && !a.moved && idx !== a.hex) {
        const reach = CE.reachableHexes(S, a);
        const t = reach.find(function (x) { return x.idx === idx; });
        if (t) {
          const res = CE.moveArmy(S, a.id, idx);
          UI.afterAction(res);
          if (res.ok) {
            UI.selHex = idx;
            const na = CE.armyOf(S, idx, playerId());
            UI.selArmy = (na && !na.moved) ? na.id : -1;
          }
          renderAll();
          return;
        }
      }
    }
    UI.selHex = idx;
    const own = CE.armyOf(S, idx, playerId());
    UI.selArmy = (own && !own.moved) ? own.id : -1;
    renderAll();
  };

  UI.showTooltip = function (cx, cy, idx) {
    const S = UI.state, h = S.hexes[idx];
    const tt = $('#tooltip'), wrap = $('#mapwrap');
    const rect = wrap.getBoundingClientRect();
    const owner = h.owner >= 0 ? S.countries[h.owner] : null;
    const troops = CE.troopsIn(S, idx);
    let html = '<b>' + esc(h.name) + '</b><br>';
    html += (owner ? '<span style="color:' + owner.color + '">●</span> ' + esc(owner.name) : '—')
      + ' · ' + CE.TERRAIN[h.terrain].icon + ' ' + CE.TERRAIN[h.terrain].name;
    html += '<br>Застройка: ' + h.dev;
    if (h.capital >= 0) html += ' · 👑 столица';
    if (troops > 0) html += '<br>Войска: ' + CE.fmt.k(troops);
    tt.innerHTML = html;
    tt.classList.remove('hidden');
    let lx = cx - rect.left + 15, ly = cy - rect.top + 13;
    if (lx + 250 > rect.width) lx = cx - rect.left - 255;
    if (ly + 95 > rect.height) ly = cy - rect.top - 95;
    tt.style.left = Math.max(2, lx) + 'px';
    tt.style.top = Math.max(2, ly) + 'px';
  };

  UI.hideTooltip = function () {
    const tt = $('#tooltip');
    if (tt) tt.classList.add('hidden');
  };

  // --------------------------------------------------------------- Панели
  function renderAll() {
    renderTop();
    renderPanel();
    UI.draw();
  }
  UI.renderAll = renderAll;

  function renderTop() {
    const S = UI.state;
    if (!S) return;
    const p = S.countries[playerId()];
    $('#tb-dot').style.background = p.color;
    $('#tb-cname').textContent = p.name;
    $('#tb-leader').textContent = '· ' + p.leader;
    $('#tb-gold').textContent = CE.fmt.money(p.treasury);
    const net = CE.incomeOf(S, 0) - CE.upkeepOf(S, 0);
    const incEl = $('#tb-income');
    incEl.textContent = (net >= 0 ? '+' : '−') + CE.fmt.money(Math.abs(net)) + '/ход';
    incEl.style.color = net >= 0 ? '#7bd88f' : '#ff8f7a';
    $('#tb-troops').textContent = CE.fmt.k(CE.totalTroops(S, 0));
    $('#tb-res').textContent = Math.floor(p.research);
    const t = p.currentTech ? CE.TECHS.find(function (x) { return x.id === p.currentTech; }) : null;
    $('#tb-tech').textContent = t ? '· «' + t.name + '» ' + Math.floor(100 * p.research / t.cost) + '%' : '· не выбрана';
    $('#tb-year').textContent = CE.yearOf(S) + ' · ход ' + S.turn;
    $('#tb-prov').textContent = CE.provincesOf(S, 0).length + ' / ' + S.landCount;
    const tr = $('#tax-range');
    if (document.activeElement !== tr) tr.value = Math.round(p.taxRate * 100);
    $('#tb-tax').textContent = Math.round(p.taxRate * 100) + '%';
  }

  function renderPanel() {
    const el = $('#panel');
    if (!UI.state) { el.innerHTML = ''; return; }
    if (UI.tab === 'province') el.innerHTML = provincePanel();
    else if (UI.tab === 'countries') el.innerHTML = countriesPanel();
    else if (UI.tab === 'tech') el.innerHTML = techPanel();
    else el.innerHTML = logPanel();
  }

  function provincePanel() {
    const S = UI.state;
    if (UI.selHex < 0) {
      return '<div class="sect"><h3>Провинция</h3>'
        + '<p class="muted">Кликните по провинции на карте.<br><br>'
        + 'Зелёная подсветка — куда может пойти выбранная армия. '
        + 'Красная — где бой (нужна война или это повстанцы).</p></div>';
    }
    const h = S.hexes[UI.selHex];
    if (!h.land) {
      return '<div class="sect"><h3>Море</h3><p class="muted">Открытая вода. В этой версии армии по морю не ходят.</p></div>';
    }
    const owner = h.owner >= 0 ? S.countries[h.owner] : null;
    let html = '';
    html += '<div class="ownerline">'
      + (owner ? '<span class="dot" style="background:' + owner.color + '"></span>' : '')
      + (owner ? esc(owner.name) : 'Без владельца') + (h.capital >= 0 ? ' 👑' : '')
      + '</div>';
    html += '<div class="big" style="margin:2px 0 6px">' + esc(h.name) + '</div>';
    html += '<div class="kv"><span class="k">Местность</span><span>' + CE.TERRAIN[h.terrain].icon + ' ' + CE.TERRAIN[h.terrain].name + (h.coastal ? ' · побережье' : '') + '</span></div>';
    html += '<div class="kv"><span class="k">Культура</span><span>' + (h.culture >= 0 && S.countries[h.culture] ? esc(S.countries[h.culture].name) : '—') + '</span></div>';
    const isRebelProv = owner && owner.isRebel;
    const cap = isRebelProv ? null : CE.devCapOf(S, h.owner >= 0 ? h.owner : 0);
    html += '<div class="kv"><span class="k">Застройка</span><span>' + h.dev + (cap ? ' / ' + cap : '') + '</span></div>';
    html += '<div class="bar"><i style="width:' + Math.round(h.dev / (cap ? cap : 10) * 100) + '%"></i></div>';
    if (owner && !isRebelProv && h.culture >= 0 && h.culture !== owner.id) {
      html += '<p class="warn">⚠ Иностранная провинция: растёт недовольство, возможно восстание.</p>';
    }
    if (isRebelProv) html += '<p class="warn">🔥 Провинция у повстанцев.</p>';

    // Войска в провинции
    const armies = CE.armiesIn(S, UI.selHex);
    if (armies.length) {
      html += '<div class="sect" style="margin-top:12px"><h3>Войска в провинции</h3>';
      for (const a of armies) {
        const c = S.countries[a.owner];
        const mine = a.owner === playerId();
        const parts = a.units.map(function (u) { return CE.UNITS[u.t].icon + ' ' + CE.fmt.k(u.n); }).join(' · ');
        html += '<div class="armyline ' + (mine ? 'mine' : '') + ' ' + (a.moved ? 'moved' : '') + '">'
          + '<span class="dot" style="background:' + c.color + '"></span>'
          + '<span class="grow">' + parts + '<br><span class="muted">' + esc(c.name) + ' · ' + CE.fmt.k(CE.armyTroops(a)) + ' всего'
          + (a.moved ? ' · уже действовала' : '') + '</span></span></div>';
      }
      html += '</div>';
    }

    const p = S.countries[playerId()];
    if (owner && owner.id === playerId()) {
      html += '<div class="sect"><h3>Приказы</h3>';
      html += '<div class="muted" style="margin-bottom:5px">Набор войск:</div>';
      for (const key of CE.UNIT_KEYS) {
        const u = CE.UNITS[key];
        const c1 = CE.unitCost(S, 0, key, 1000), c5 = CE.unitCost(S, 0, key, 5000);
        html += '<div class="btnrow">'
          + '<button class="btn small" data-act="recruit" data-type="' + key + '" data-n="1000" ' + (p.treasury < c1 ? 'disabled' : '') + ' title="' + esc(u.desc) + '">' + u.icon + ' ' + u.name + ' +1к · ' + c1 + '</button>'
          + '<button class="btn small" data-act="recruit" data-type="' + key + '" data-n="5000" ' + (p.treasury < c5 ? 'disabled' : '') + '>+5к · ' + c5 + '</button>'
          + '</div>';
      }
      if (h.builtTurn === S.turn) html += '<p class="muted">🏗️ Строительство: уже строилось в этом ходу.</p>';
      else if (cap && h.dev >= cap) html += '<p class="muted">🏗️ Застройка достигла потолка.</p>';
      else {
        const cost = CE.buildCost(S, 0, UI.selHex);
        html += '<div class="btnrow"><button class="btn" data-act="build" ' + (p.treasury < cost ? 'disabled' : '') + '>🏗️ Сооружения +1 (ур. ' + (h.dev + 1) + ') · ' + cost + ' зол.</button></div>';
      }
      if (h.capital !== playerId()) {
        html += '<div class="btnrow"><button class="btn" data-act="capital">👑 Сделать столицей</button></div>';
      }
      html += '</div>';

      const own = CE.armyOf(S, UI.selHex, playerId());
      if (own && !own.moved) {
        const reach = CE.reachableHexes(S, own);
        if (reach.length) {
          html += '<div class="sect"><h3>Приказ армии (' + CE.fmt.k(CE.armyTroops(own)) + ')</h3>'
            + '<p class="muted">Кликните по подсвеченному гексу на карте или выберите цель:</p><div class="targetlist">';
          for (const t of reach) {
            const th = S.hexes[t.idx];
            const to = th.owner >= 0 ? S.countries[th.owner] : null;
            html += '<div class="targetrow"><span>' + (t.kind === 'attack' ? '⚔️' : '➡️') + '</span>'
              + '<span class="grow">' + esc(th.name) + (to ? ' · <span style="color:' + to.color + '">' + esc(to.name) + '</span>' : '')
              + (th.capital >= 0 ? ' 👑' : '') + '</span>'
              + '<button class="btn small" data-act="goto" data-idx="' + t.idx + '">' + (t.kind === 'attack' ? 'Атака' : 'Идти') + '</button></div>';
          }
          html += '</div></div>';
        }
      } else if (own && own.moved) {
        html += '<p class="muted">Армия в провинции уже действовала в этом ходу.</p>';
      }
    } else if (owner) {
      if (owner.isRebel) {
        html += '<p class="warn">Атакуйте повстанцев любой своей армией — объявлять войну не нужно.</p>';
      } else if (CE.atWar(S, playerId(), owner.id)) {
        html += '<p class="warn">⚔️ С государством идёт война — армия может атаковать эту провинцию.</p>';
      } else {
        html += '<p class="muted">Для атаки нужна война: вкладка «Государства» → «Объявить войну».</p>';
      }
    }
    return html;
  }

  function countriesPanel() {
    const S = UI.state;
    let html = '<div class="sect"><h3>Державы мира</h3><table class="ctable">';
    const list = S.countries.filter(function (c) { return !c.isRebel; }).slice().sort(function (a, b) {
      return (b.alive ? 1 : 0) - (a.alive ? 1 : 0)
        || CE.provincesOf(S, b.id).length - CE.provincesOf(S, a.id).length;
    });
    for (const c of list) {
      const provs = CE.provincesOf(S, c.id).length;
      const troops = CE.totalTroops(S, c.id);
      const dead = !c.alive;
      const me = c.id === playerId();
      html += '<tr class="' + (dead ? 'dead' : '') + '">'
        + '<td><span class="dot" style="background:' + c.color + '"></span></td>'
        + '<td class="cname">' + esc(c.name) + (me ? ' <span class="muted">(вы)</span>' : '')
        + (dead ? '<br><span class="muted">пало в ' + (S.startYear + Math.max(0, c.eliminatedTurn - 1)) + ' г.</span>' : '')
        + '</td>'
        + '<td>' + provs + ' 🗺</td>'
        + '<td>' + (dead ? '—' : CE.fmt.k(troops) + ' 🪖') + '</td>';
      if (me && !dead) {
        html += '<td>💰 ' + CE.fmt.money(c.treasury) + '</td><td></td>';
      } else if (dead) {
        html += '<td>—</td><td></td>';
      } else {
        const rel = S.countries[playerId()].relations[c.id] || 0;
        const rc = rel < -15 ? 'rel-neg' : (rel > 15 ? 'rel-pos' : 'rel-zero');
        html += '<td class="' + rc + '">' + (CE.atWar(S, playerId(), c.id) ? '⚔️' : ((rel > 0 ? '+' : '') + rel)) + '</td><td></td>';
      }
      html += '</tr>';
      if (!dead && !me) {
        if (CE.atWar(S, playerId(), c.id)) {
          const ws = S.countries[playerId()].ws[c.id] || 0;
          const wt = S.countries[playerId()].warTurns[c.id] || 0;
          html += '<tr><td colspan="4" style="padding:2px 6px 9px">'
            + '<div class="muted">Счёт войны: <b class="' + (ws >= 25 ? 'rel-pos' : (ws <= -25 ? 'rel-neg' : '')) + '">' + ws + '</b> / 25 · ходов на войне: ' + wt + '</div>'
            + '<div class="bar ' + (ws >= 0 ? 'green' : 'red') + '" style="max-width:190px"><i style="width:' + Math.min(100, Math.abs(ws) / 25 * 100) + '%"></i></div>'
            + '<div class="btnrow"><button class="btn small" data-act="peacemenu" data-to="' + c.id + '">🕊️ Мир…</button></div>'
            + '</td></tr>';
        } else {
          html += '<tr><td colspan="4" style="padding:0 6px 9px"><div class="btnrow">'
            + '<button class="btn small danger" data-act="war" data-to="' + c.id + '">⚔️ Объявить войну</button>'
            + '</div></td></tr>';
        }
      }
    }
    html += '</table></div>';
    const rebProvs = CE.provincesOf(S, S.rebelId).length;
    if (rebProvs > 0) {
      html += '<div class="sect"><p class="warn">🔥 Повстанцы: ' + rebProvs + ' провинций, ' + CE.fmt.k(CE.totalTroops(S, S.rebelId)) + ' войск. '
        + 'Мир с ними невозможен — только боевое подавление.</p></div>';
    }
    html += '<p class="muted">Отношения со временем восстанавливаются к нулю. Объявление войны их ухудшает. '
      + 'Счёт войны растёт от захватов провинций: 25+ очков открывает «Условия победителя» в мирных переговорах.</p>';
    return html;
  }

  function techPanel() {
    const S = UI.state;
    const p = S.countries[playerId()];
    let html = '<div class="sect"><h3>Исследования</h3>';
    html += '<div class="kv"><span class="k">Очки</span><span>' + Math.floor(p.research) + ' (+' + CE.researchOf(S, 0).toFixed(1).replace('.', ',') + '/ход)</span></div>';
    if (p.currentTech) {
      const t = CE.TECHS.find(function (x) { return x.id === p.currentTech; });
      const pct = Math.min(100, Math.floor(100 * p.research / t.cost));
      html += '<div class="kv"><span class="k">Изучается</span><span>«' + esc(t.name) + '» — ' + pct + '%</span></div>'
        + '<div class="bar"><i style="width:' + pct + '%"></i></div>';
    } else {
      html += '<p class="muted">Текущая технология не выбрана — выберите её в дереве ниже.</p>';
    }
    html += '</div><div class="sect"><h3>Дерево технологий</h3>';
    for (const t of CE.TECHS) {
      const done = !!p.techs[t.id];
      const cur = p.currentTech === t.id;
      const prereqOk = t.prereq.every(function (x) { return p.techs[x]; });
      const cls = done ? 'done' : (prereqOk ? '' : 'locked');
      html += '<div class="techitem ' + cls + '">'
        + '<div class="tname">' + (done ? '✅' : (prereqOk ? '🔓' : '🔒')) + ' ' + esc(t.name)
        + (cur ? ' <span class="sub">· изучается…</span>' : '') + '</div>'
        + '<div class="tdesc">' + esc(t.desc) + '</div>'
        + '<div class="tmeta">Стоимость: ' + t.cost
        + (t.prereq.length ? ' · требуется: ' + t.prereq.map(function (x) {
          const pt = CE.TECHS.find(function (y) { return y.id === x; });
          return esc(pt ? pt.name : x);
        }).join(', ') : '') + '</div>';
      if (!done && prereqOk && !cur) {
        html += '<div class="btnrow"><button class="btn small" data-act="research" data-id="' + t.id + '">Изучать</button></div>';
      }
      html += '</div>';
    }
    html += '</div>';
    return html;
  }

  function logPanel() {
    const S = UI.state;
    const entries = S.log.slice().reverse();
    let html = '<div class="sect"><h3>Хроника (' + S.log.length + ')</h3>';
    if (!entries.length) html += '<p class="muted">Пока тихо.</p>';
    for (const e of entries) {
      html += '<div class="log-entry ' + (e.cls || 'info') + '"><span class="log-t">' + (S.startYear + e.t - 1) + '</span>' + esc(e.text) + '</div>';
    }
    html += '</div>';
    return html;
  }

  // --------------------------------------------------------------- Действия из панелей
  UI.afterAction = function (res) {
    if (res && !res.ok && res.why) UI.toast(res.why);
  };

  function guardOver() {
    const S = UI.state;
    if (S && S.gameOver) { UI.toast('Партия окончена — см. окно итогов'); return true; }
    return false;
  }

  UI.panelAction = function (ds) {
    const S = UI.state;
    if (!S) return;
    if (guardOver()) return;
    const act = ds.act;
    if (act === 'recruit') {
      UI.afterAction(CE.recruit(S, 0, UI.selHex, ds.type, +ds.n));
    } else if (act === 'build') {
      UI.afterAction(CE.build(S, 0, UI.selHex));
    } else if (act === 'capital') {
      UI.afterAction(CE.setCapital(S, 0, UI.selHex));
    } else if (act === 'goto') {
      const idx = +ds.idx;
      const res = CE.moveArmy(S, UI.selArmy, idx);
      UI.afterAction(res);
      if (res.ok) {
        UI.selHex = idx;
        const na = CE.armyOf(S, idx, 0);
        UI.selArmy = (na && !na.moved) ? na.id : -1;
      }
    } else if (act === 'research') {
      UI.afterAction(CE.setResearch(S, 0, ds.id));
    } else if (act === 'war') {
      UI.warModal(+ds.to);
      return;
    } else if (act === 'peacemenu') {
      UI.peaceModal(+ds.to);
      return;
    }
    renderAll();
  };

  // --------------------------------------------------------------- Модальные окна
  UI.modal = function (html, locked) {
    $('#modal').innerHTML = html;
    $('#overlay').classList.remove('hidden');
    UI.modalLocked = !!locked;
  };
  UI.closeModal = function () {
    $('#overlay').classList.add('hidden');
    UI.modalLocked = false;
  };

  UI.toast = function (msg) {
    const t = $('#toast');
    t.textContent = msg;
    t.classList.remove('hidden');
    if (toastTimer) clearTimeout(toastTimer);
    toastTimer = setTimeout(function () { t.classList.add('hidden'); }, 2800);
  };

  UI.showStart = function () {
    const hasAuto = !!safeGet(AUTO_SLOT);
    const hasSave = !!safeGet(SAVE_SLOT);
    UI.modal(
      '<h1>👑 Венец Империй</h1>'
      + '<p>Оригинальная <b>пошаговая стратегия</b> о государствах и провинциях: захват провинций, экономика, налоги, дипломатия, война и мир, дерево технологий, восстания на оккупированных землях.</p>'
      + '<p class="muted">Работает на любом ПК в браузере — даже офлайн. Полностью open-source (MIT), все названия и код оригинальные.</p>'
      + '<div class="mrow">'
      + (hasAuto ? '<button class="btn primary" data-act="continue-auto">▶ Продолжить</button>' : '')
      + '<button class="btn ' + (hasAuto ? '' : 'primary') + '" data-act="newgame">🎮 Новая игра</button>'
      + (hasSave ? '<button class="btn" data-act="load-save">💾 Загрузить сохранение</button>' : '')
      + '<button class="btn" data-act="rules">📖 Правила</button>'
      + '</div>'
      + '<p class="muted" style="margin-top:14px">v' + CE.VERSION + '</p>'
    );
  };

  UI.settingsModal = function () {
    UI._colorIdx = 0;
    let sw = '';
    for (let i = 0; i < CE.COLORS.length; i++) {
      sw += '<button class="swatch ' + (i === UI._colorIdx ? 'sel' : '') + '" data-act="pickcolor" data-i="' + i + '" style="background:' + CE.COLORS[i] + '" title="Цвет ' + (i + 1) + '"></button>';
    }
    UI.modal(
      '<h2>Новая игра</h2>'
      + '<div class="field"><label>Название вашей страны</label><input type="text" id="f-name" maxlength="24" placeholder="Случайное"></div>'
      + '<div class="frow">'
      + '<div class="field"><label>Размер карты</label><select id="f-size">'
      + '<option value="small">Малая</option><option value="medium" selected>Средняя</option><option value="large">Большая</option>'
      + '</select></div>'
      + '<div class="field"><label>Число государств</label><select id="f-countries">'
      + '<option value="4">4</option><option value="5" selected>5</option><option value="6">6</option><option value="7">7</option>'
      + '</select></div>'
      + '</div>'
      + '<div class="frow">'
      + '<div class="field"><label>Начальный год</label><select id="f-year">'
      + '<option value="1800">1800</option><option value="1900" selected>1900</option><option value="1936">1936</option><option value="2026">2026</option>'
      + '</select></div>'
      + '<div class="field"><label>Сложность</label><select id="f-diff">'
      + '<option value="easy">Лёгкая</option><option value="normal" selected>Обычная</option><option value="hard">Сложная</option>'
      + '</select></div>'
      + '</div>'
      + '<div class="field"><label>Цвет страны</label><div class="swatches">' + sw + '</div></div>'
      + '<div class="field"><label>Семя карты (число или текст; пусто — случайное)</label><input type="text" id="f-seed" placeholder="Например: 12345"></div>'
      + '<div class="mrow"><button class="btn primary" data-act="start">⚔️ Начать игру</button><button class="btn" data-act="closemodal">Назад</button></div>'
    );
  };

  UI.startFromForm = function () {
    const nameEl = $('#f-name');
    const seedEl = $('#f-seed');
    const name = nameEl ? nameEl.value.trim() : '';
    const seedStr = seedEl ? seedEl.value.trim() : '';
    let seed;
    if (seedStr) {
      if (/^\d+$/.test(seedStr)) seed = parseInt(seedStr, 10) >>> 0;
      else { seed = 0; for (let i = 0; i < seedStr.length; i++) seed = (seed * 31 + seedStr.charCodeAt(i)) >>> 0; }
    }
    const settings = {
      size: $('#f-size').value,
      countries: +$('#f-countries').value,
      startYear: +$('#f-year').value,
      difficulty: $('#f-diff').value,
      playerName: name || undefined,
      playerColorIdx: UI._colorIdx,
      seed: seed
    };
    UI.newGame(settings);
  };

  UI.newGame = function (settings) {
    let S;
    try { S = CE.newGame(settings); }
    catch (err) { UI.toast('Ошибка генерации карты: ' + err.message); return; }
    UI.state = S;
    UI.selHex = -1; UI.selArmy = -1; UI.tab = 'province'; UI.hoverHex = -1;
    UI._edgeCache = null; UI._rgbCache = {};
    UI.closeModal();
    UI.startPlay();
    UI.toast('📜 ' + CE.yearOf(S) + ' год. Ваш ход, ' + S.countries[0].name + '!');
  };

  UI.startPlay = function () {
    document.querySelectorAll('.tab').forEach(function (b) {
      b.classList.toggle('active', b.dataset.tab === UI.tab);
    });
    UI.resize();
    UI.fitView();
    renderAll();
  };

  UI.loadFromString = function (str, msg) {
    let S;
    try { S = CE.deserialize(str); }
    catch (e) { UI.toast('Не удалось загрузить сохранение: ' + e.message); return; }
    UI.state = S;
    UI.selHex = -1; UI.selArmy = -1; UI.hoverHex = -1;
    UI._edgeCache = null; UI._rgbCache = {};
    UI.closeModal();
    UI.startPlay();
    if (msg) UI.toast(msg);
    if (S.offers && S.offers.length) UI.processOffers();
    else if (S.gameOver) UI.gameOverModal();
  };

  UI.doSave = function () {
    const S = UI.state;
    if (!S) return;
    if (safeSet(SAVE_SLOT, CE.serialize(S))) UI.toast('💾 Игра сохранена');
    else UI.toast('Не удалось сохранить (хранилище недоступно)');
  };

  UI.doAutosave = function () {
    const S = UI.state;
    if (!S) return;
    safeSet(AUTO_SLOT, CE.serialize(S));
  };

  UI.doExport = function () {
    const S = UI.state;
    if (!S) return;
    try {
      const blob = new Blob([CE.serialize(S)], { type: 'application/json' });
      const a = document.createElement('a');
      a.href = URL.createObjectURL(blob);
      a.download = 'venec-imperiy-seed' + S.seed + '-turn' + S.turn + '.json';
      document.body.appendChild(a);
      a.click();
      a.remove();
      setTimeout(function () { URL.revokeObjectURL(a.href); }, 4000);
      UI.toast('Файл сохранения скачан');
    } catch (e) { UI.toast('Экспорт не удался: ' + e.message); }
  };

  UI.menuModal = function () {
    const hasSave = !!safeGet(SAVE_SLOT);
    UI.modal(
      '<h2>☰ Меню</h2>'
      + '<div class="mrow" style="flex-direction:column">'
      + '<button class="btn" data-act="save">💾 Сохранить игру</button>'
      + '<button class="btn" data-act="load" ' + (hasSave ? '' : 'disabled') + '>📂 Загрузить сохранение</button>'
      + '<button class="btn" data-act="export">⬇️ Скачать сохранение (.json)</button>'
      + '<button class="btn" data-act="import">⬆️ Загрузить сохранение из файла</button>'
      + '<button class="btn" data-act="rules">📖 Правила</button>'
      + '<button class="btn" data-act="newgame">🎮 Новая игра</button>'
      + '<button class="btn primary" data-act="closemodal">✖ Закрыть</button>'
      + '</div>'
    );
  };

  UI.rulesModal = function () {
    UI.modal(
      '<h2>📖 Правила</h2>'
      + '<ul>'
      + '<li><b>Цель:</b> захватить ' + Math.round(60) + '% всех провинций мира или ликвидировать все другие государства.</li>'
      + '<li><b>Ход:</b> вы набираете войска, строите провинции, перемещаете армии, ведёте исследования и дипломатию, затем жмёте «Конец хода».</li>'
      + '<li><b>Бои</b> происходят автоматически при перемещении армии в вражескую провинцию. Атаковать можно только соседа: свою провинцию → соседняя. Исход зависит от численности, типов войск, застройки, местности и технологий.</li>'
      + '<li><b>Экономика:</b> доход зависит от застройки, местности и ставки налогов. Высокие налоги дают золото, но провоцируют недовольство. Армии требуют содержания.</li>'
      + '<li><b>Восстания:</b> оккупированные иностранцы и недовольные подданные могут поднять мятеж — провинция уходит к повстанцам.</li>'
      + '<li><b>Война и мир:</b> объявляйте войну на вкладке «Государства». Захваты дают счёт войны; при 25+ очках можно диктовать «Условия победителя» (провинция + репарации).</li>'
      + '<li><b>Технологии:</b> очки исследований копятся автоматически от застройки провинций. Выбирайте, что изучать, на вкладке «Технологии».</li>'
      + '<li><b>Горячие клавиши:</b> <b>E</b> — конец хода, колесо мыши — зум, перетаскивание — панорама, ПКМ — снять выделение.</li>'
      + '</ul>'
      + '<div class="mrow"><button class="btn primary" data-act="closemodal">Понятно</button></div>'
    );
  };

  UI.warModal = function (toId) {
    const S = UI.state;
    const c = S.countries[toId];
    const rel = S.countries[0].relations[toId] || 0;
    UI.modal(
      '<h2>⚔️ Объявление войны</h2>'
      + '<p>Вы собираетесь объявить войну государству <b style="color:' + c.color + '">' + esc(c.name) + '</b> (лидер ' + esc(c.leader) + ').</p>'
      + '<p class="muted">Текущие отношения: ' + rel + '. Объявление войны ухудшит их на 25 и может подтолкнуть соседей к союзу против вас. Армии смогут атаковать его провинции.</p>'
      + '<div class="mrow"><button class="btn danger" data-act="confirmwar" data-to="' + toId + '">Объявить войну</button>'
      + '<button class="btn" data-act="closemodal">Отмена</button></div>'
    );
  };

  UI.peaceModal = function (toId) {
    const S = UI.state;
    const c = S.countries[toId];
    const ws = S.countries[0].ws[toId] || 0;
    const wt = S.countries[0].warTurns[toId] || 0;
    const canCont = ws >= 25;
    UI.modal(
      '<h2>🕊️ Мирные переговоры с ' + esc(c.name) + '</h2>'
      + '<p class="muted">Счёт войны: ' + ws + ' / 25 · ходов на войне: ' + wt + '</p>'
      + '<div class="mrow" style="flex-direction:column">'
      + '<button class="btn" data-act="peace" data-to="' + toId + '" data-terms="sq">Белый мир — статус-кво, без уступок</button>'
      + '<button class="btn" data-act="peace" data-to="' + toId + '" data-terms="contingent" ' + (canCont ? '' : 'disabled title="Нужен счёт войны ≥ 25"') + '>Условия победителя — 1 провинция + репарации (нужен счёт ≥ 25; сейчас ' + ws + ')</button>'
      + '<button class="btn" data-act="closemodal">Отмена</button>'
      + '</div>'
    );
  };

  UI.processOffers = function () {
    const S = UI.state;
    if (!S || !S.offers || !S.offers.length) return;
    if (S.gameOver) return;
    UI.offerModal(S.offers[0]);
  };

  UI.offerModal = function (o) {
    const S = UI.state;
    const F = S.countries[o.from];
    const termsText = o.terms === 'contingent'
      ? 'Условия победителя: одна ваша приграничная провинция переходит к противнику + репарации до 150 зол.'
      : 'Белый мир: статус-кво, без репараций и территориальных уступок.';
    UI.modal(
      '<h2>🕊️ Мирное предложение</h2>'
      + '<p>Государство <b style="color:' + F.color + '">' + esc(F.name) + '</b> предлагает закончить войну.</p>'
      + '<p>' + termsText + '</p>'
      + '<div class="mrow">'
      + '<button class="btn primary" data-act="offer" data-id="' + o.id + '" data-acc="1">Принять мир</button>'
      + '<button class="btn danger" data-act="offer" data-id="' + o.id + '" data-acc="0">Отклонить и воевать дальше</button>'
      + '</div>',
      true
    );
  };

  UI.gameOverModal = function () {
    const S = UI.state;
    const go = S.gameOver;
    if (!go) return;
    const p = S.countries[0];
    const mine = CE.provincesOf(S, 0).length;
    UI.modal(
      '<h2>' + (go.win ? '🏆 ' : '💀 ') + go.title + '!</h2>'
      + '<p>' + go.text + '</p>'
      + '<p class="muted">Год ' + CE.yearOf(S) + ' · провинций: ' + mine + ' / ' + S.landCount + ' · войск: ' + CE.fmt.k(CE.totalTroops(S, 0)) + ' · технологий: ' + Object.keys(p.techs).length + '</p>'
      + '<div class="mrow">'
      + (go.win ? '<button class="btn" data-act="continue-sandbox">Продолжить партию</button>' : '')
      + '<button class="btn primary" data-act="newgame">Новая игра</button>'
      + '</div>',
      true
    );
  };

  UI.modalAction = function (ds) {
    const S = UI.state;
    const act = ds.act;
    if (act === 'newgame') { UI.settingsModal(); return; }
    if (act === 'start') { UI.startFromForm(); return; }
    if (act === 'pickcolor') {
      UI._colorIdx = +ds.i;
      document.querySelectorAll('.swatch').forEach(function (el) {
        el.classList.toggle('sel', +el.dataset.i === UI._colorIdx);
      });
      return;
    }
    if (act === 'closemodal') {
      if (UI.modalLocked) { UI.toast('Сначала выберите действие'); return; }
      if (!UI.state) return; // стартовое окно нельзя просто закрыть
      UI.closeModal();
      return;
    }
    if (act === 'rules') { UI.rulesModal(); return; }
    if (act === 'continue-auto' || act === 'load' || act === 'load-save') {
      const slot = (act === 'continue-auto') ? AUTO_SLOT : SAVE_SLOT;
      const str = safeGet(slot);
      if (str) UI.loadFromString(str, 'Загрузка завершена');
      else UI.toast('Сохранение не найдено');
      return;
    }
    if (act === 'save') { UI.doSave(); return; }
    if (act === 'export') { UI.doExport(); return; }
    if (act === 'import') { $('#file-import').click(); return; }
    if (!S) return;
    if (act === 'confirmwar') {
      const res = CE.declareWar(S, 0, +ds.to);
      UI.closeModal();
      UI.afterAction(res);
      renderAll();
      return;
    }
    if (act === 'peace') {
      const to = +ds.to;
      const res = CE.requestPeace(S, 0, to, ds.terms);
      UI.closeModal();
      if (res.ok && res.queued) UI.toast('Предложение мира отправлено');
      else if (res.ok && res.accepted) UI.toast('🕊️ Мир заключён');
      else if (res.declined) UI.toast(S.countries[to].name + ' отклонило условия мира');
      else if (res.why) UI.toast(res.why);
      renderAll();
      return;
    }
    if (act === 'offer') {
      CE.answerOffer(S, +ds.id, ds.acc === '1');
      UI.modalLocked = false;
      UI.closeModal();
      renderAll();
      if (S.gameOver) UI.gameOverModal();
      else UI.processOffers();
      return;
    }
    if (act === 'continue-sandbox') {
      S.gameOver = null;
      UI.modalLocked = false;
      UI.closeModal();
      UI.toast('Партия продолжается');
      return;
    }
  };

  // --------------------------------------------------------------- Привязки
  function bindTopbar() {
    $('#btn-endturn').addEventListener('click', function () { UI.endTurnClick(); });
    $('#btn-menu').addEventListener('click', function () { if (UI.state) UI.menuModal(); else UI.showStart(); });
    $('#tax-range').addEventListener('input', function (e) {
      const S = UI.state;
      if (!S) return;
      S.countries[0].taxRate = (+e.target.value) / 100;
      renderTop();
    });
  }

  UI.endTurnClick = function () {
    const S = UI.state;
    if (!S) return;
    if (S.gameOver) { UI.gameOverModal(); return; }
    UI.selArmy = -1;
    CE.endTurn(S);
    UI.doAutosave();
    renderAll();
    if (S.gameOver) UI.gameOverModal();
    else UI.processOffers();
  };

  function bindTabs() {
    document.querySelectorAll('.tab').forEach(function (b) {
      b.addEventListener('click', function () {
        UI.tab = b.dataset.tab;
        document.querySelectorAll('.tab').forEach(function (x) { x.classList.toggle('active', x === b); });
        renderPanel();
      });
    });
  }

  function bindKeys() {
    window.addEventListener('keydown', function (e) {
      if (e.key === 'Escape') {
        if (!UI.modalLocked && UI.state) UI.closeModal();
        return;
      }
      if (!$('#overlay').classList.contains('hidden')) return;
      const tag = (document.activeElement && document.activeElement.tagName) || '';
      if (tag === 'INPUT' || tag === 'SELECT' || tag === 'TEXTAREA') return;
      if (e.key === 'e' || e.key === 'E' || e.key === 'у' || e.key === 'У') {
        UI.endTurnClick();
      }
    });
  }

  function bindDelegates() {
    $('#panel').addEventListener('click', function (e) {
      const el = e.target.closest('[data-act]');
      if (!el) return;
      UI.panelAction(el.dataset);
    });
    $('#modal').addEventListener('click', function (e) {
      const el = e.target.closest('[data-act]');
      if (!el) return;
      UI.modalAction(el.dataset);
    });
    $('#overlay').addEventListener('mousedown', function (e) {
      if (e.target === $('#overlay') && !UI.modalLocked && UI.state) UI.closeModal();
    });
  }
})();

if (typeof document !== 'undefined') {
  if (document.readyState === 'loading') {
    document.addEventListener('DOMContentLoaded', function () { CE.UI.init(); });
  } else {
    CE.UI.init();
  }
}