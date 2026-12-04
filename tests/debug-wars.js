'use strict';
/* Отладка: почему ИИ не воюет. Запуск: node tests/debug-wars.js */
const fs = require('fs');
const path = require('path');
const vm = require('vm');
const root = path.join(__dirname, '..');
const ctx = vm.createContext({ console });
for (const f of ['js/core.js', 'js/map.js', 'js/logic.js']) {
  vm.runInContext(fs.readFileSync(path.join(root, f), 'utf8'), ctx, { filename: f });
}
vm.runInContext(`
const S = CE.newGame({ size: 'small', seed: 7, countries: 4, allAI: true });
console.log('start relations:', S.countries.map(c => c.name + '(aggr ' + c.aggr.toFixed(2) + '): ' +
  JSON.stringify(c.relations)).join(' | '));
let declareAttempts = 0;
const failReasons = {};
const origDeclare = CE.declareWar;
CE.declareWar = function (S2, a, b) {
  declareAttempts++;
  const r = origDeclare(S2, a, b);
  if (!r.ok) failReasons[r.why] = (failReasons[r.why] || 0) + 1;
  return r;
};
for (let t = 0; t < 250; t++) {
  CE.endTurn(S);
  if (t % 25 === 0 || t === 249) {
    const techs = S.countries.map(c => Object.keys(c.techs).length).join(',');
    const rels = [];
    for (let i = 0; i < S.countries.length; i++) {
      for (let j = i + 1; j < S.countries.length; j++) {
        if (S.countries[i].isRebel || S.countries[j].isRebel) continue;
        rels.push(i + '-' + j + ':' + Math.round(S.countries[i].relations[j] || 0));
      }
    }
    const wars = S.countries.map(c => c.wars.length).join(',');
    console.log('t' + S.turn, '| techs:', techs, '| wars:', wars, '| rels:', rels.join(' '),
      '| declareAttempts:', declareAttempts, JSON.stringify(failReasons));
  }
}
`, ctx, { filename: 'debug.js' });