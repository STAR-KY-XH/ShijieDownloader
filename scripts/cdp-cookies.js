// 通过 Edge 的 CDP 端口读取已解密的 Cookie，导出 Netscape cookies.txt
// 用法: node cdp-cookies.js <port> <outFile>
const port = process.argv[2] || '9333';
const out = process.argv[3] || 'G:\\大肥鱼\\downloader\\cookies.txt';
const fs = require('fs');

function getVersionUrl() {
  return `http://127.0.0.1:${port}/json/version`;
}

async function main() {
  const res = await fetch(getVersionUrl());
  const info = await res.json();
  const wsUrl = info.webSocketDebuggerUrl;
  if (!wsUrl) throw new Error('no webSocketDebuggerUrl');
  const ws = new WebSocket(wsUrl);
  let id = 0;
  const pending = new Map();
  ws.addEventListener('message', (ev) => {
    let msg;
    try { msg = JSON.parse(ev.data); } catch { return; }
    if (msg.id && pending.has(msg.id)) {
      const { resolve, reject } = pending.get(msg.id);
      pending.delete(msg.id);
      if (msg.error) reject(new Error(JSON.stringify(msg.error)));
      else resolve(msg.result);
    }
  });
  const send = (method, params) => new Promise((resolve, reject) => {
    const mid = ++id;
    pending.set(mid, { resolve, reject });
    ws.send(JSON.stringify({ id: mid, method, params: params || {} }));
  });

  await new Promise((resolve, reject) => {
    ws.addEventListener('open', resolve, { once: true });
    ws.addEventListener('error', () => reject(new Error('ws error')), { once: true });
  });

  const cookies = (await send('Storage.getCookies', {})).cookies || [];
  const want = cookies.filter(c => /(^|\.)(youtube\.com|google\.com|googlevideo\.com|youtu\.be)$/i.test(c.domain) ||
    /(^|\.)(youtube\.com|google\.com)$/i.test(c.domain));

  const lines = ['# Netscape HTTP Cookie File', '# created by dafeiyu CDP exporter', ''];
  let n = 0;
  for (const c of want) {
    if (!c.name) continue;
    const domain = c.domain;
    const sub = domain.startsWith('.') ? 'TRUE' : 'FALSE';
    const expires = c.session || !c.expires || c.expires < 0 ? 0 : Math.floor(c.expires);
    const secure = c.secure ? 'TRUE' : 'FALSE';
    const prefix = c.httpOnly ? '#HttpOnly_' : '';
    lines.push([prefix + domain, sub, c.path || '/', secure, expires,
      encodeURIComponent(c.name).replace(/%2F/g, '/'), c.value].join('\t'));
    n++;
  }
  fs.writeFileSync(out, lines.join('\n') + '\n', 'utf8');
  const doms = {};
  for (const c of want) { const d = c.domain.replace(/^\./, ''); doms[d] = (doms[d] || 0) + 1; }
  console.log(`cookies total=${cookies.length} exported=${n} -> ${out}`);
  console.log('domains: ' + JSON.stringify(doms));
  ws.close();
}

main().catch(e => { console.error('FAILED: ' + e.message); process.exit(1); });
