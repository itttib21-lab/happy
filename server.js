// Zero-build static server for the demo and the mod bundle.
// - /            -> demo/index.html
// - /three/*     -> three.js package (ES modules, no bundler needed)
// - /src/*       -> source modules (demo)
// - /mod/*       -> built mod bundle
import http from 'node:http';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const ROOT = path.dirname(fileURLToPath(import.meta.url));
const PORT = Number(process.env.PORT || 5173);
const HOST = process.env.HOST || '0.0.0.0';

const MIME = {
  '.html': 'text/html; charset=utf-8',
  '.js': 'text/javascript; charset=utf-8',
  '.mjs': 'text/javascript; charset=utf-8',
  '.css': 'text/css; charset=utf-8',
  '.json': 'application/json; charset=utf-8',
  '.png': 'image/png', '.jpg': 'image/jpeg', '.jpeg': 'image/jpeg', '.svg': 'image/svg+xml',
  '.ico': 'image/x-icon', '.woff': 'font/woff', '.woff2': 'font/woff2', '.wasm': 'application/wasm',
};

function send(res, status, body, headers = {}) {
  res.writeHead(status, { 'Cache-Control': 'no-store', ...headers });
  res.end(body);
}

function resolveFile(pathname) {
  let rel = pathname === '/' ? '/demo/index.html' : pathname;
  let base = ROOT;
  if (rel.startsWith('/three/')) { base = path.join(ROOT, 'node_modules', 'three'); rel = rel.slice(6); }
  else if (rel.startsWith('/mod/')) { base = path.join(ROOT, 'mods', 'happy-wheels-first-person', 'web'); rel = rel.slice(4); }
  else if (rel.startsWith('/src/') || rel.startsWith('/demo/')) base = ROOT;
  else return null;
  const full = path.normalize(path.join(base, rel));
  if (!full.startsWith(base + path.sep) && full !== base) return null;
  return full;
}

const server = http.createServer((req, res) => {
  const url = new URL(req.url || '/', 'http://x');
  let file;
  try { file = resolveFile(decodeURIComponent(url.pathname)); } catch (e) { return send(res, 400, 'Bad request'); }
  if (!file) return send(res, 404, 'Not found');
  fs.stat(file, (err, st) => {
    if (err || !st.isFile()) return send(res, 404, 'Not found');
    res.writeHead(200, {
      'Content-Type': MIME[path.extname(file).toLowerCase()] || 'application/octet-stream',
      'Content-Length': st.size,
      'Cache-Control': 'no-store',
      'Access-Control-Allow-Origin': '*',
    });
    fs.createReadStream(file).pipe(res);
  });
});

server.listen(PORT, HOST, () => console.log(`first-person demo on http://${HOST}:${PORT}`));
