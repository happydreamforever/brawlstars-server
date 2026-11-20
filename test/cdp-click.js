// Dispatch a real mouse click into the Unity canvas via CDP.
// usage: node cdp-click.js <x> <y>
const http = require('http');
const x = parseFloat(process.argv[2] || '0');
const y = parseFloat(process.argv[3] || '0');

function getJson(path) {
  return new Promise((resolve, reject) => {
    http.get({ host: '127.0.0.1', port: 9223, path }, res => {
      let d = '';
      res.on('data', c => d += c);
      res.on('end', () => resolve(JSON.parse(d)));
    }).on('error', reject);
  });
}

(async () => {
  const targets = await getJson('/json');
  const page = targets.find(t => t.type === 'page');
  const ws = new WebSocket(page.webSocketDebuggerUrl);
  let id = 0;
  const send = (method, params) => new Promise(res => {
    const mid = ++id;
    const on = e => {
      const m = JSON.parse(e.data);
      if (m.id === mid) { ws.removeEventListener('message', on); res(m); }
    };
    ws.addEventListener('message', on);
    ws.send(JSON.stringify({ id: mid, method, params }));
  });
  ws.onopen = async () => {
    await send('Input.dispatchMouseEvent', { type: 'mouseMoved', x, y, button: 'none' });
    await send('Input.dispatchMouseEvent', { type: 'mousePressed', x, y, button: 'left', buttons: 1, clickCount: 1 });
    await new Promise(r => setTimeout(r, 150));
    await send('Input.dispatchMouseEvent', { type: 'mouseReleased', x, y, button: 'left', buttons: 0, clickCount: 1 });
    console.log(`clicked ${x},${y}`);
    process.exit(0);
  };
})().catch(e => { console.error(e.message); process.exit(1); });
