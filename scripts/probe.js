process.env.HTTPS_PROXY = 'http://127.0.0.1:7890';
process.env.NODE_USE_ENV_PROXY = '1';
(async () => {
  const t0 = Date.now();
  try {
    const r = await fetch('https://www.youtube.com/watch?v=Ol1cH-NrVUs', {
      headers: { 'user-agent': 'Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/126.0 Safari/537.36' },
    });
    console.log('watch page status:', r.status, 'in', Date.now() - t0, 'ms');
  } catch (e) {
    console.log('watch fetch error:', e.message, 'in', Date.now() - t0, 'ms');
  }
  // googlevideo 直连探测
  try {
    const r2 = await fetch('https://rr2---sn-ipoxu-umbee.googlevideo.com/', { headers: { 'user-agent': 'okhttp' } });
    console.log('googlevideo status:', r2.status);
  } catch (e) {
    console.log('googlevideo error:', e.message);
  }
})();
