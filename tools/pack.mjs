// Packs mods/happy-wheels-first-person into dist/first-person-3d-v<version>.zip
// The zip layout is what the HWML / JHWML loaders expect:
//   <mod-id>/mod.json
//   <mod-id>/web/main.js
import fs from 'node:fs';
import path from 'node:path';
import zlib from 'node:zlib';

const ROOT = path.resolve(import.meta.dirname, '..');
const MOD_DIR = path.join(ROOT, 'mods', 'happy-wheels-first-person');
const DIST = path.join(ROOT, 'release');

const mod = JSON.parse(fs.readFileSync(path.join(MOD_DIR, 'mod.json'), 'utf8'));
const outName = `first-person-3d-v${mod.version}.zip`;

// CRC32
const table = (() => {
  const t = new Uint32Array(256);
  for (let n = 0; n < 256; n++) {
    let c = n;
    for (let k = 0; k < 8; k++) c = c & 1 ? 0xedb88320 ^ (c >>> 1) : c >>> 1;
    t[n] = c >>> 0;
  }
  return t;
})();

function crc32(buf) {
  let c = 0xffffffff;
  for (let i = 0; i < buf.length; i++) c = table[(c ^ buf[i]) & 0xff] ^ (c >>> 8);
  return (c ^ 0xffffffff) >>> 0;
}

function walk(dir, base = '') {
  const out = [];
  for (const entry of fs.readdirSync(dir, { withFileTypes: true })) {
    const rel = base ? `${base}/${entry.name}` : entry.name;
    const full = path.join(dir, entry.name);
    if (entry.isDirectory()) out.push(...walk(full, rel));
    else if (!/\.(psd|zip|log)$/i.test(entry.name)) out.push({ rel, full });
  }
  return out;
}

const files = walk(MOD_DIR).sort((a, b) => a.rel.localeCompare(b.rel));
if (!files.some((f) => f.rel === 'mod.json')) throw new Error('mod.json missing');
if (!files.some((f) => f.rel === 'web/main.js')) throw new Error('web/main.js missing — run npm run build');

const chunks = [];
const central = [];
let offset = 0;
const now = new Date();
const dosTime = ((now.getHours() << 11) | (now.getMinutes() << 5) | (now.getSeconds() / 2)) & 0xffff;
const dosDate = (((now.getFullYear() - 1980) << 9) | ((now.getMonth() + 1) << 5) | now.getDate()) & 0xffff;

for (const f of files) {
  const name = `${mod.id}/${f.rel}`;
  const nameBuf = Buffer.from(name, 'utf8');
  const data = fs.readFileSync(f.full);
  const packed = zlib.deflateRawSync(data, { level: 9 });
  const crc = crc32(data);

  const local = Buffer.alloc(30);
  local.writeUInt32LE(0x04034b50, 0);
  local.writeUInt16LE(20, 4);          // version needed
  local.writeUInt16LE(0x0800, 6);      // UTF-8 flag
  local.writeUInt16LE(8, 8);           // deflate
  local.writeUInt16LE(dosTime, 10);
  local.writeUInt16LE(dosDate, 12);
  local.writeUInt32LE(crc, 14);
  local.writeUInt32LE(packed.length, 18);
  local.writeUInt32LE(data.length, 22);
  local.writeUInt16LE(nameBuf.length, 26);
  local.writeUInt16LE(0, 28);
  chunks.push(local, nameBuf, packed);

  const cen = Buffer.alloc(46);
  cen.writeUInt32LE(0x02014b50, 0);
  cen.writeUInt16LE(20, 4);
  cen.writeUInt16LE(20, 6);
  cen.writeUInt16LE(0x0800, 8);
  cen.writeUInt16LE(8, 10);
  cen.writeUInt16LE(dosTime, 12);
  cen.writeUInt16LE(dosDate, 14);
  cen.writeUInt32LE(crc, 16);
  cen.writeUInt32LE(packed.length, 20);
  cen.writeUInt32LE(data.length, 24);
  cen.writeUInt16LE(nameBuf.length, 28);
  cen.writeUInt32LE(offset, 42);
  central.push(cen, nameBuf);

  offset += local.length + nameBuf.length + packed.length;
}

const cenBuf = Buffer.concat(central);
const end = Buffer.alloc(22);
end.writeUInt32LE(0x06054b50, 0);
end.writeUInt16LE(files.length, 8);
end.writeUInt16LE(files.length, 10);
end.writeUInt32LE(cenBuf.length, 12);
end.writeUInt32LE(offset, 16);

fs.mkdirSync(DIST, { recursive: true });
const out = path.join(DIST, outName);
fs.writeFileSync(out, Buffer.concat([...chunks, cenBuf, end]));
const kb = (fs.statSync(out).size / 1024).toFixed(0);
console.log(`packed ${path.relative(ROOT, out)} (${kb} KB, ${files.length} files)`);
