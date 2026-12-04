// Declarative settings. The same definitions drive the demo page, the in-game mod menu
// and the localStorage key, so values never drift between them.

const DEFAULTS = {
  enabled: true,
  fov: 74,
  near: 0.05,
  headBob: true,
  eyeHeight: 0.04,
  depth: 3.4,
  rollUp: 0.7,
  shake: 1,
  shadows: true,
  fog: true,
  invertSteer: false,
  sensitivity: 1,
  showHud: true,
  ragdollCam: true,
  sky: 'day',
};

export class Settings {
  constructor({ key = 'hw-fpm', onChange, storage = null } = {}) {
    this.key = key;
    this.onChange = onChange || (() => {});
    this.storage = storage || safeStorage();
    this.values = { ...DEFAULTS };
    this.defs = [];
    this._load();
  }

  define(def) {
    const d = {
      type: def.type || (def.min != null ? 'range' : 'bool'),
      label: def.label || def.key,
      hint: def.hint || '',
      min: def.min ?? 0,
      max: def.max ?? 1,
      step: def.step ?? 0.01,
      value: def.value,
      key: def.key,
      options: def.options || null,
    };
    if (this.values[d.key] === undefined) this.values[d.key] = d.value ?? (d.type === 'bool' ? false : d.min);
    this.defs.push(d);
    return d;
  }

  get(k) { return this.values[k]; }

  set(k, v) {
    if (this.values[k] === v) return;
    this.values[k] = v;
    this._save();
    this.onChange(k, v, this.values);
  }

  keys() { return this.defs.map((d) => d.key); }
  all() { return { ...this.values }; }

  reset() {
    this.values = { ...DEFAULTS };
    for (const d of this.defs) this.values[d.key] = d.value ?? this.values[d.key];
    this._save();
    for (const d of this.defs) this.onChange(d.key, this.values[d.key], this.values);
  }

  entries() {
    const out = [];
    for (const d of this.defs) {
      const row = document.createElement('div');
      row.className = 'fpm-row';
      row.dataset.k = d.key;
      const label = document.createElement('label');
      label.innerHTML = `${escapeHtml(d.label)}${d.hint ? `<small>${escapeHtml(d.hint)}</small>` : ''}`;
      row.appendChild(label);

      if (d.type === 'bool') {
        const cb = document.createElement('input');
        cb.type = 'checkbox';
        cb.checked = !!this.values[d.key];
        cb.onchange = () => this.set(d.key, cb.checked);
        row.appendChild(cb);
        d.refresh = () => { cb.checked = !!this.values[d.key]; };
      } else if (d.type === 'select') {
        const sel = document.createElement('select');
        for (const o of d.options) {
          const opt = document.createElement('option');
          opt.value = o.value;
          opt.textContent = o.label;
          sel.appendChild(opt);
        }
        sel.value = this.values[d.key];
        sel.onchange = () => this.set(d.key, sel.value);
        row.appendChild(sel);
        d.refresh = () => { sel.value = this.values[d.key]; };
      } else {
        const wrap = document.createElement('span');
        wrap.style.cssText = 'display:flex;align-items:center;gap:8px';
        const r = document.createElement('input');
        r.type = 'range';
        r.min = d.min; r.max = d.max; r.step = d.step;
        r.value = this.values[d.key];
        const val = document.createElement('span');
        val.className = 'fpm-val';
        val.textContent = fmt(this.values[d.key], d.step);
        r.oninput = () => {
          const v = Number(r.value);
          val.textContent = fmt(v, d.step);
          this.set(d.key, v);
        };
        wrap.append(r, val);
        row.appendChild(wrap);
        d.refresh = () => { r.value = this.values[d.key]; val.textContent = fmt(this.values[d.key], d.step); };
      }
      out.push(row);
    }
    return out;
  }

  _save() {
    try { this.storage?.setItem(this.key, JSON.stringify(this.values)); } catch (e) { /* private mode */ }
  }

  _load() {
    try {
      const raw = this.storage?.getItem(this.key);
      if (raw) Object.assign(this.values, JSON.parse(raw));
    } catch (e) { /* ignore corrupt data */ }
  }
}

function fmt(v, step) {
  if (step >= 1) return String(Math.round(v));
  return Number(v).toFixed(step < 0.1 ? 2 : 1);
}

function escapeHtml(s) {
  return String(s).replace(/[&<>"]/g, (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;' }[c]));
}

function safeStorage() {
  try {
    const k = '__fpm_probe__';
    window.localStorage.setItem(k, '1');
    window.localStorage.removeItem(k);
    return window.localStorage;
  } catch (e) {
    const mem = new Map();
    return {
      getItem: (k) => (mem.has(k) ? mem.get(k) : null),
      setItem: (k, v) => mem.set(k, String(v)),
      removeItem: (k) => mem.delete(k),
    };
  }
}

export { DEFAULTS };
