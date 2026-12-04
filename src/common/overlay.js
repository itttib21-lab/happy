// Mod-owned screens that replace the whole window: boot / fallback, the "no world yet"
// card and the crash card. Kept out of Hud so each screen can be styled on its own.

const CSS = `
.fpm-screen{position:fixed;inset:0;z-index:2147483200;display:grid;place-items:center;
  background:radial-gradient(ellipse at 50% 30%,#1c1610 0%,#07060a 70%);
  font-family:"Trebuchet MS",Tahoma,Verdana,sans-serif;color:#f6ecd6;padding:24px;overflow:auto}
.fpm-frame{width:min(96vw,720px);background:#14100bf7;border:4px solid #000;
  box-shadow:12px 12px 0 #0000;box-shadow:10px 10px 0 #000;padding:26px 28px}
.fpm-kicker{font-size:11px;letter-spacing:.3em;color:#ffd24a;opacity:.9;margin-bottom:6px}
.fpm-title{margin:0;font-size:34px;letter-spacing:.04em;line-height:1.05}
.fpm-title em{color:#ff5a43;font-style:normal}
.fpm-sub{margin:10px 0 0;font-size:13px;line-height:1.6;opacity:.82;max-width:58ch}
.fpm-list{margin:18px 0 0;padding:0;list-style:none;font-size:12.5px;line-height:1.7;opacity:.9}
.fpm-list li:before{content:"— ";color:#ffd24a}
.fpm-rowline{display:flex;align-items:center;justify-content:space-between;gap:12px;padding:9px 0;border-bottom:1px solid #ffffff14}
.fpm-rowline label{font-size:13px}
.fpm-rowline small{display:block;opacity:.5;font-size:10px;letter-spacing:.06em;margin-top:2px}
.fpm-rowline input[type=range]{width:170px;accent-color:#ffd24a}
.fpm-rowline input[type=checkbox]{width:18px;height:18px;accent-color:#ffd24a}
.fpm-rowline select{background:#241a0e;color:#f6ecd6;border:1px solid #000;padding:4px 6px;font:inherit;font-size:12px}
.fpm-val{display:inline-block;width:42px;text-align:right;font-size:12px;opacity:.8}
.fpm-btn{background:#ffd24a;color:#1a1206;border:2px solid #000;box-shadow:3px 3px 0 #000;
  font:700 13px/1 "Trebuchet MS",Tahoma,sans-serif;letter-spacing:.1em;padding:10px 16px;cursor:pointer}
.fpm-btn:active{transform:translate(2px,2px);box-shadow:1px 1px 0 #000}
.fpm-btn.ghost{background:#2a2013;color:#f6ecd6}
.fpm-btn.blood{background:#c8402c;color:#fff}
.fpm-actions{display:flex;gap:10px;flex-wrap:wrap;margin-top:20px}
.fpm-cols{display:flex;gap:10px;margin-top:22px;justify-content:flex-end;flex-wrap:wrap}
.fpm-note{margin-top:14px;font-size:11px;line-height:1.6;opacity:.55}
.fpm-menu{position:fixed;inset:0;z-index:2147483400;display:grid;place-items:center;background:#000000aa;padding:20px;
  font-family:"Trebuchet MS",Tahoma,Verdana,sans-serif;color:#f6ecd6}
.fpm-menu-inner{width:min(94vw,660px);max-height:88vh;overflow:auto;background:#14100bf7;border:4px solid #000;
  box-shadow:10px 10px 0 #000;padding:22px 24px}
.fpm-menu h1{margin:0 0 2px;font-size:20px;letter-spacing:.16em;color:#ffd24a}
.fpm-menu .sub{font-size:11px;letter-spacing:.2em;opacity:.55;margin-bottom:14px}
.fpm-keys{margin-top:18px;font-size:12px;line-height:1.9;opacity:.9}
.fpm-keys div{display:flex;justify-content:space-between;gap:10px;border-bottom:1px solid #ffffff10;padding:5px 0}
kbd{display:inline-block;min-width:20px;padding:1px 6px;margin:0 2px;border-radius:4px;background:#eee2c6;color:#20180c;
  font:700 11px/1.5 "Trebuchet MS",Tahoma,sans-serif;text-align:center}
`;

const KEYS = [
  ['Газ', '<kbd>W</kbd><kbd>↑</kbd>'],
  ['Тормоз / назад', '<kbd>S</kbd><kbd>↓</kbd>'],
  ['Наклон (вилли)', '<kbd>A</kbd><kbd>D</kbd>'],
  ['Прыжок', '<kbd>Пробел</kbd>'],
  ['Вид от первого лица', '<kbd>V</kbd>'],
  ['Меню мода', '<kbd>F2</kbd>'],
  ['Рестарт', '<kbd>R</kbd>'],
];

function ensureCss() {
  if (document.getElementById('fpm-screen-css')) return;
  const s = document.createElement('style');
  s.id = 'fpm-screen-css';
  s.textContent = CSS;
  document.head.appendChild(s);
}

export class Overlay {
  constructor() {
    ensureCss();
    this.el = null;
  }

  close() {
    if (this.el) { this.el.remove(); this.el = null; }
  }

  // Boot / status card. `state` decides the buttons.
  showCard({ kicker = 'HAPPY WHEELS · МОД', title = '', sub = '', points = [], actions = [], note = '', id = 'fpm-screen' }) {
    this.close();
    this.el = document.createElement('div');
    this.el.className = 'fpm-screen';
    this.el.id = id;
    this.el.innerHTML = `
      <div class="fpm-frame">
        <div class="fpm-kicker">${kicker}</div>
        <h1 class="fpm-title">${title}</h1>
        <p class="fpm-sub">${sub}</p>
        ${points.length ? `<ul class="fpm-list">${points.map((p) => `<li>${p}</li>`).join('')}</ul>` : ''}
        <div class="fpm-actions"></div>
        ${note ? `<div class="fpm-note">${note}</div>` : ''}
      </div>`;
    const box = this.el.querySelector('.fpm-actions');
    for (const a of actions) {
      const b = document.createElement('button');
      b.className = 'fpm-btn' + (a.style === 'ghost' ? ' ghost' : a.style === 'blood' ? ' blood' : '');
      b.textContent = a.label;
      b.onclick = () => a.onClick?.();
      this._handlers = this._handlers || new Map();
      this._handlers.set(b, a.hotkey || null);
      box.appendChild(b);
    }
    document.documentElement.appendChild(this.el);
    return this.el;
  }

  showCrash({ title = 'ВСМЯТКУ', sub = '', stats = [], onRestart, onMenu }) {
    this.close();
    this.el = document.createElement('div');
    this.el.className = 'fpm-screen';
    this.el.innerHTML = `
      <div class="fpm-frame">
        <div class="fpm-kicker">КРАШ-КАМЕРА</div>
        <h1 class="fpm-title">${title}</h1>
        <p class="fpm-sub">${sub}</p>
        <ul class="fpm-list">${stats.map((s) => `<li>${s}</li>`).join('')}</ul>
        <div class="fpm-actions">
          <button class="fpm-btn blood" id="fpm-again">ЕЩЁ РАЗ <kbd>R</kbd></button>
          <button class="fpm-btn ghost" id="fpm-crash-menu">МЕНЮ <kbd>Esc</kbd></button>
        </div>
      </div>`;
    this.el.querySelector('#fpm-again').onclick = () => { this.close(); onRestart?.(); };
    this.el.querySelector('#fpm-crash-menu').onclick = () => { this.close(); onMenu?.(); };
    document.documentElement.appendChild(this.el);
    return this.el;
  }

  // Mod menu. `entries` are already-built setting rows from Settings#entries().
  showMenu({ entries, onClose, onApply, onReset, footer = '' }) {
    ensureCss();
    this.menu = document.createElement('div');
    this.menu.className = 'fpm-menu';
    this.menu.innerHTML = `
      <div class="fpm-menu-inner">
        <h1>FIRST PERSON 3D</h1>
        <div class="sub">МОД ДЛЯ HAPPY WHEELS · НАСТРОЙКИ</div>
        <div class="fpm-list-body"></div>
        <div class="fpm-keys">
          ${KEYS.map(([k, v]) => `<div><span>${k}</span><span>${v}</span></div>`).join('')}
        </div>
        <div class="fpm-cols">
          <button class="fpm-btn ghost" id="fpm-reset">СБРОС</button>
          <button class="fpm-btn" id="fpm-apply">ЗАКРЫТЬ</button>
        </div>
        ${footer ? `<div class="fpm-note">${footer}</div>` : ''}
      </div>`;
    const list = this.menu.querySelector('.fpm-list-body');
    for (const row of entries) list.appendChild(row);
    this.menu.querySelector('#fpm-apply').onclick = () => { this.closeMenu(); onClose?.(true); };
    this.menu.querySelector('#fpm-reset').onclick = () => { onReset?.(); for (const r of list.children) r._refresh?.(); };
    if (onApply) onApply(this.menu);
    document.documentElement.appendChild(this.menu);
    // clicking the dimmed background closes the menu
    this.menu.addEventListener('mousedown', (e) => {
      if (e.target === this.menu) { this.closeMenu(); onClose?.(false); }
    });
    return this.menu;
  }

  closeMenu() {
    if (this.menu) { this.menu.remove(); this.menu = null; }
  }

  get menuVisible() { return !!this.menu; }

  // Wire a global hotkey to the matching action on the current card.
  get cardId() { return this.el ? 'card' : null; }

  hotkey(code) {
    const map = { KeyR: 0, Escape: 1 };
    const idx = map[code];
    if (idx == null || !this._handlers) return false;
    const buttons = [...this._handlers.keys()];
    const target = buttons.find((b) => this._handlers.get(b) === code) || buttons[idx];
    if (!target) return false;
    target.click();
    return true;
  }
}
