const {createServer} = require('node:http');
const {readFile} = require('node:fs/promises');
const path = require('node:path');
const assets = new Set(require('./stage-firebase.cjs'));
const root = path.resolve(__dirname, '..');
const host = process.env.HOST || '0.0.0.0';
const port = Number(process.env.PORT || 3000);
const type = {
  '.html':'text/html; charset=utf-8', '.js':'text/javascript; charset=utf-8',
  '.css':'text/css; charset=utf-8', '.json':'application/json; charset=utf-8',
  '.png':'image/png', '.svg':'image/svg+xml',
};

const server = createServer(async (req, res) => {
  res.setHeader('Cache-Control', 'no-store');
  res.setHeader('X-Content-Type-Options', 'nosniff');
  // The preview runs without Firebase. Do not send test records to the live book.
  res.setHeader('Content-Security-Policy', "connect-src 'self'; frame-src 'self'; form-action 'self'");
  if (req.method !== 'GET' && req.method !== 'HEAD') {
    res.writeHead(405, {Allow:'GET, HEAD'}).end();
    return;
  }
  const pathname = (req.url || '').split('?')[0];
  const file = pathname === '/' ? 'index.html' : pathname.slice(1);
  if (!pathname.startsWith('/') || !assets.has(file)) {
    res.writeHead(404).end('Not found');
    return;
  }
  let bytes;
  try { bytes = await readFile(path.join(root, file)); }
  catch { res.writeHead(404).end('Not found'); return; }
  res.writeHead(200, {
    'Content-Type': type[path.extname(file)] || 'application/octet-stream',
    'Content-Length': bytes.length,
  }).end(req.method === 'HEAD' ? undefined : bytes);
});
server.on('error', error => { console.error(error.message); process.exitCode = 1; });
server.listen(port, host, () => {
  const address = server.address();
  console.log(`Puppy Record Book preview: http://localhost:${address.port}/ (no live sync)`);
});
