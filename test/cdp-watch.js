// Attach to Chrome CDP, print console + exceptions from the Unity page.
const http = require('http');

function getJson(path) {
  return new Promise((resolve, reject) => {
    http.get({ host: '127.0.0.1', port: 9223, path }, res => {
      let d = '';
      res.on('data', c => d += c);
      res.on('end', () => { try { resolve(JSON.parse(d)); } catch (e) { reject(e); } });
    }).on('error', reject);
  });
}

(async () => {
  const targets = await getJson('/json');
  const page = targets.find(t => t.type === 'page');
  if (!page) { console.error('no page target'); process.exit(1); }
  const ws = new WebSocket(page.webSocketDebuggerUrl);
  let id = 0;
  const send = (method, params) => ws.send(JSON.stringify({ id: ++id, method, params }));
  ws.onopen = () => {
    send('Runtime.enable');
    send('Log.enable');
    console.log('[cdp] attached');
  };
  ws.onmessage = e => {
    const m = JSON.parse(e.data);
    if (m.method === 'Runtime.consoleAPICalled') {
      const text = m.params.args.map(a => a.value ?? a.description ?? '').join(' ');
      console.log(`[console.${m.params.type}] ${text}`.slice(0, 500));
    } else if (m.method === 'Runtime.exceptionThrown') {
      const d = m.params.exceptionDetails;
      console.log('[exception] ' + ((d.exception && d.exception.description) || d.text).slice(0, 800));
    } else if (m.method === 'Log.entryAdded') {
      const en = m.params.entry;
      console.log(`[log.${en.level}] ${en.source}: ${en.text}`.slice(0, 500));
    }
  };
  ws.onclose = () => { console.log('[cdp] detached'); process.exit(0); };
})().catch(e => { console.error(e.message); process.exit(1); });
