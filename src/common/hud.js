// Persistent DOM overlay(s). Separate from the in-game mod menu markup so the boot
// overlay and the menu can be themed independently.

export const CSS = `
.fpm-root{position:fixed;inset:0;pointer-events:none;z-index:2147483000;
  font-family:"Trebuchet MS",Tahoma,Verdana,sans-serif;color:#f6ecd6;
  -webkit-font-smoothing:antialiased;user-select:none}
.fpm-root *{box-sizing:border-box}
.fpm-hud{position:absolute;inset:0;transition:opacity .18s ease}
.fpm-hud.hidden{opacity:0}
.fpm-vignette{position:absolute;inset:0;background:radial-gradient(ellipse at 50% 46%,transparent 42%,rgba(0,0,0,.5) 100%)}
.fpm-cross{position:absolute;left:50%;top:50%;width:6px;height:6px;margin:-3px 0 0 -3px;border-radius:50%;
  background:rgba(255,255,255,.78);box-shadow:0 0 0 2px rgba(0,0,0,.35)}
.fpm-speed{position:absolute;right:26px;bottom:22px;text-align:right;text-shadow:0 2px 0 #000}
.fpm-speed b{display:block;font-size:60px;line-height:.9;letter-spacing:-.02em;color:#ffe680;font-variant-numeric:tabular-nums}
.fpm-speed span{font-size:12px;letter-spacing:.24em;opacity:.8}
.fpm-top{position:absolute;left:22px;top:18px;display:flex;gap:10px;align-items:flex-start;flex-wrap:wrap}
.fpm-badge{background:#141008e8;border:2px solid #000;box-shadow:4px 4px 0 #000;padding:6px 10px;font-size:11px;letter-spacing:.14em;color:#f2cf6b}
.fpm-badge.dim{color:#cfc7b4;opacity:.85}
.fpm-meter{position:absolute;left:50%;bottom:20px;transform:translateX(-50%);display:flex;gap:14px;align-items:flex-end}
.fpm-meter div{font-size:10px;letter-spacing:.16em;opacity:.85;text-align:center}
.fpm-meter i{display:block;width:34px;height:5px;margin:5px auto 0;background:#00000066;border:1px solid #000}
.fpm-meter i.on{background:#7ce07c}
.fpm-toast{position:absolute;left:50%;top:15%;transform:translate(-50%,-6px);background:#1a1208ee;border:3px solid #000;
  box-shadow:5px 5px 0 #000;padding:10px 16px;font-size:14px;letter-spacing:.05em;opacity:0;
  transition:opacity .25s,transform .25s;max-width:min(80vw,620px);text-align:center;line-height:1.45}
.fpm-toast.show{opacity:1;transform:translate(-50%,0)}
.fpm-toast b,.fpm-toast kbd{color:#ffd24a}
kbd{display:inline-block;min-width:20px;padding:1px 6px;margin:0 2px;border-radius:4px;background:#eee2c6;color:#20180c;
  font:700 11px/1.5 "Trebuchet MS",Tahoma,sans-serif;text-align:center}
.fpm-gear{position:absolute;right:14px;top:14px;width:36px;height:36px;pointer-events:auto;background:#141008e8;color:#f6ecd6;
  border:2px solid #000;box-shadow:3px 3px 0 #000;font:700 15px/1 sans-serif;cursor:pointer;border-radius:0}
.fpm-debug{position:absolute;left:22px;bottom:20px;font:11px/1.5 ui-monospace,Menlo,Consolas,monospace;
  letter-spacing:.02em;color:#dff1c9;background:#0b120a99;padding:4px 8px;border:1px solid #00000055}
`;

export class Hud {
  constructor({ onSettings, mode = 'standalone' } = {}) {
    this.mode = mode;
    this.onSettings = onSettings;
    if (!document.getElementById('fpm-css')) {
      const s = document.createElement('style');
      s.id = 'fpm-css';
      s.textContent = CSS;
      document.head.appendChild(s);
    }
    this.root = document.createElement('div');
    this.root.className = 'fpm-root';
    this.root.innerHTML = `
      <div class="fpm-hud">
        <div class="fpm-vignette"></div>
        <div class="fpm-cross"></div>
        <div class="fpm-top">
          <div class="fpm-badge">FIRST PERSON 3D</div>
          <div class="fpm-badge dim" id="fpm-ride">—</div>
        </div>
        <div class="fpm-speed"><b id="fpm-kmh">0</b><span>КМ/Ч</span></div>
        <div class="fpm-meter">
          <div>КОЛЕСА<i id="fpm-wheels"></i></div>
          <div>ВОЗДУХ<i id="fpm-air"></i></div>
          <div>ЖИВ<i id="fpm-heart"></i></div>
        </div>
        <div class="fpm-toast" id="fpm-toast"></div>
        <div class="fpm-debug" id="fpm-debug" style="display:none"></div>
        <button class="fpm-gear" id="fpm-gear" title="Меню мода">⚙</button>
      </div>`;
    this.hud = this.root.querySelector('.fpm-hud');
    this.kmh = this.root.querySelector('#fpm-kmh');
    this.toastEl = this.root.querySelector('#fpm-toast');
    this.wheelsEl = this.root.querySelector('#fpm-wheels');
    this.airEl = this.root.querySelector('#fpm-air');
    this.heartEl = this.root.querySelector('#fpm-heart');
    this.rideEl = this.root.querySelector('#fpm-ride');
    this.debugEl = this.root.querySelector('#fpm-debug');
    this.root.querySelector('#fpm-gear').onclick = () => onSettings?.();
    this._toastTimer = 0;
    document.documentElement.appendChild(this.root);
  }

  setHudVisible(on) {
    this.hud.classList.toggle('hidden', !on);
  }

  toast(msg, ms = 2800) {
    this.toastEl.innerHTML = msg;
    this.toastEl.classList.add('show');
    clearTimeout(this._toastTimer);
    this._toastTimer = setTimeout(() => this.toastEl.classList.remove('show'), ms);
  }

  setDebug(text) {
    if (!text) { this.debugEl.style.display = 'none'; return; }
    this.debugEl.style.display = 'block';
    this.debugEl.textContent = text;
  }

  update(s) {
    this.kmh.textContent = String(Math.round((s.speed || 0) * 3.6));
    if (s.ride) this.rideEl.textContent = s.ride.toUpperCase();
    this.wheelsEl.className = s.contacts ? 'on' : '';
    this.airEl.className = (s.air || 0) > 0.35 ? 'on' : '';
    this.heartEl.className = s.dead ? '' : 'on';
  }
}
