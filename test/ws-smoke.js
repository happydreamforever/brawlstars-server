// Chat websocket smoke test: two clients join, relay + presence + history.
const URL = 'ws://127.0.0.1:8187/?chat=1&playerId=';

function client(id, name, cups) {
  return new Promise((resolve, reject) => {
    const ws = new WebSocket(URL + id);
    const frames = [];
    const done = new Promise(res => { ws._close = res; });
    ws.onopen = () => {
      ws.send(JSON.stringify({ type: 'join', playerName: name, cups, avatarId: 0, avatarBrawler: 1, lang: 'en' }));
      resolve({ ws, frames, done });
    };
    ws.onmessage = e => frames.push(JSON.parse(e.data));
    ws.onerror = e => reject(new Error('socket error'));
  });
}

const sleep = ms => new Promise(r => setTimeout(r, ms));

(async () => {
  const a = await client('player-A', 'Alice', 1200);
  await sleep(300);
  const b = await client('player-B', 'Bob', 800);
  await sleep(300);
  a.ws.send(JSON.stringify({ type: 'message', text: 'hello from Alice' }));
  b.ws.send(JSON.stringify({ type: 'message', text: 'дурак filter test' }));
  await sleep(500);
  b.ws.close();
  await sleep(500);

  const aChat = a.frames.filter(f => f.playerId === 'player-A' && f.text === 'hello from Alice');
  const bChat = a.frames.filter(f => f.playerId === 'player-B');
  const history = a.frames.find(f => f.type === 'history');
  const online = a.frames.filter(f => f.type === 'online').map(f => f.count);
  const sys = a.frames.filter(f => f.playerId === 'system').map(f => f.text);
  const filtered = bChat.find(f => f.text.includes('*****'));

  console.log('A sees own message relayed:', aChat.length === 1);
  console.log('B message filtered server-side:', !!filtered);
  console.log('history envelope on join:', !!history);
  console.log('online counts seen by A:', JSON.stringify(online));
  console.log('system messages:', JSON.stringify(sys));
  console.log('chat line shape:', JSON.stringify(aChat[0] || null));

  a.ws.close();
  await sleep(300);
  process.exit(0);
})().catch(e => { console.error('FAIL', e); process.exit(1); });
