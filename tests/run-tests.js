'use strict';
/* Запускает js/core.js, js/map.js, js/logic.js в изолированном контексте node
   и прогоняет интеграционные тесты tests/tests.js (без DOM и canvas). */
const fs = require('fs');
const path = require('path');
const vm = require('vm');

const root = path.join(__dirname, '..');
const sandbox = { console };
const ctx = vm.createContext(sandbox);

for (const f of ['js/core.js', 'js/map.js', 'js/logic.js']) {
  const code = fs.readFileSync(path.join(root, f), 'utf8');
  try {
    vm.runInContext(code, ctx, { filename: f });
  } catch (e) {
    console.error('LOAD ERROR in ' + f + ': ' + e.stack);
    process.exit(1);
  }
}

try {
  const testCode = fs.readFileSync(path.join(__dirname, 'tests.js'), 'utf8');
  vm.runInContext(testCode, ctx, { filename: 'tests.js' });
} catch (e) {
  console.error('TEST FAILURE: ' + (e && e.stack || e));
  process.exit(1);
}