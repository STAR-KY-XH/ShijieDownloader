const fs = require("fs");
const https = require("https");
const zlib = require("zlib");
const url = process.argv[2];
const out = process.argv[3];
function go(u, depth) {
  return new Promise((res) => {
    const req = https.get(u, { headers: { "User-Agent": "Mozilla/5.0" } }, (r) => {
      if (r.statusCode >= 300 && r.statusCode < 400 && r.headers.location && depth < 10) { r.resume(); return res(go(r.headers.location, depth + 1)); }
      if (r.statusCode !== 200) { r.resume(); return res({ ok: false, err: "HTTP " + r.statusCode }); }
      const total = parseInt(r.headers["content-length"] || "0", 10);
      const ws = fs.createWriteStream(out);
      let got = 0, mark = 0;
      r.on("data", (c) => { got += c.length; if (got >= mark) { mark = got + 10 * 1024 * 1024; console.log("progress " + (got / 1048576).toFixed(1) + "MB / " + (total / 1048576).toFixed(1) + "MB"); } });
      r.on("end", () => ws.end(() => res({ ok: true, bytes: got })));
      r.on("error", (e) => { ws.destroy(); res({ ok: false, err: e.message }); });
      r.pipe(ws);
    });
    req.on("error", (e) => res({ ok: false, err: e.code || e.message }));
    req.setTimeout(300000, () => req.destroy(new Error("timeout")));
  });
}
(async () => { const r = await go(url, 0); console.log(JSON.stringify(r)); })().catch((e) => console.log("ERR " + e.message));
