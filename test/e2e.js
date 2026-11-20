#!/usr/bin/env node
// Instrumented headless E2E: boots the WebGL client in headless Chrome (persistent
// profile for UnityCache), waits for the test bridge, drives chat + promo through
// unityInstance.SendMessage, asserts against the server, prints PASS/FAIL summary.
//
// usage: node test/e2e.js [--url http://127.0.0.1:8187/] [--fresh-profile]
const http = require('http');
const { spawn, execSync } = require('child_process');
const fs = require('fs');
const path = require('path');

const args = process.argv.slice(2);
const opt = k => { const i = args.indexOf(k); return i >= 0 ? args[i + 1] : null; };
const BASE_URL = opt('--url') || 'http://127.0.0.1:8187/';
const CDP_PORT = 9224;
const PROFILE = path.join(__dirname, 'chrome-profile');
if (args.includes('--fresh-profile')) fs.rmSync(PROFILE, { recursive: true, force: true });

const results = [];
const check = (name, ok, detail) => { results.push({ name, ok, detail }); console.log(`${ok ? 'PASS' : 'FAIL'}  ${name}${detail ? '  — ' + detail : ''}`); };

const sleep = ms => new Promise(r => setTimeout(r, ms));

function cdpGet(p) {
  return new Promise((resolve, reject) => {
    http.get({ host: '127.0.0.1', port: CDP_PORT, path: p }, res => {
      let d = '';
      res.on('data', c => d += c);
      res.on('end', () => resolve(JSON.parse(d)));
    }).on('error', reject);
  });
}

function adminStats() {
  return new Promise((resolve, reject) => {
    http.get({ host: '127.0.0.1', port: 8187, path: '/admin/stats', headers: { 'X-Admin-Key': 'local-dev-admin-key' } }, res => {
      let d = '';
      res.on('data', c => d += c);
      res.on('end', () => resolve(JSON.parse(d)));
    }).on('error', reject);
  });
}

// Simple second-player websocket client (node >= 21 has native WebSocket).
function secondPlayer(id) {
  return new Promise((resolve, reject) => {
    const url = BASE_URL.replace(/^http/, 'ws') + '?chat=1&playerId=' + id;
    const ws = new WebSocket(url);
    const frames = [];
    ws.onopen = () => {
      ws.send(JSON.stringify({ type: 'join', playerName: 'E2E-Peer', cups: 10, avatarId: 0, avatarBrawler: 1, lang: 'en' }));
      resolve({ ws, frames });
    };
    ws.onmessage = e => { try { frames.push(JSON.parse(e.data)); } catch { } };
    ws.onerror = () => reject(new Error('peer socket error'));
  });
}

async function waitPredicate(fn, timeoutMs, pollMs = 3000, label = '') {
  const deadline = Date.now() + timeoutMs;
  let lastErr = null;
  while (Date.now() < deadline) {
    try {
      const v = await fn();
      if (v) return v;
    } catch (e) { lastErr = e; }
    await sleep(pollMs);
  }
  throw new Error('timeout: ' + label + (lastErr ? ' last=' + lastErr.message : ''));
}

async function main() {
  // kill leftover test chrome
  try { execSync('pkill -f "remote-debugging-port=922[4]" || true'); await sleep(2000); } catch { }

  console.log('[e2e] launching headless chrome, profile=' + PROFILE);
  const chrome = spawn('google-chrome', [
    '--headless=new', '--no-sandbox', '--disable-gpu',
    '--enable-unsafe-swiftshader', '--use-gl=angle', '--use-angle=swiftshader',
    '--disable-background-timer-throttling', '--disable-renderer-backgrounding',
    '--autoplay-policy=no-user-gesture-required',
    '--remote-debugging-port=' + CDP_PORT,
    '--user-data-dir=' + PROFILE,
    '--window-size=1280,800',
    BASE_URL,
  ], { stdio: 'ignore', detached: true });
  chrome.unref();

  let cdpWs;
  let msgId = 0;
  const pending = new Map();

  await waitPredicate(async () => {
    const t = await cdpGet('/json');
    return t.find(x => x.type === 'page');
  }, 30000, 1000, 'chrome CDP');

  const page = (await cdpGet('/json')).find(x => x.type === 'page');
  cdpWs = new WebSocket(page.webSocketDebuggerUrl);
  await new Promise(r => { cdpWs.onopen = r; });

  cdpWs.onmessage = e => {
    const m = JSON.parse(e.data);
    if (m.id && pending.has(m.id)) { pending.get(m.id)(m); pending.delete(m.id); }
  };
  const send = (method, params = {}) => new Promise(res => {
    const id = ++msgId;
    pending.set(id, res);
    cdpWs.send(JSON.stringify({ id, method, params }));
  });

  // install log collector before any page script runs
  await send('Page.enable');
  await send('Page.addScriptToEvaluateOnNewDocument', {
    source: `window.__tlogs=[];window.__tlog=m=>{window.__tlogs.push(String(m));};`
  });
  await send('Runtime.enable');
  await send('Page.reload');

  const evalJs = async expr => {
    const r = await send('Runtime.evaluate', { expression: expr, returnByValue: true });
    if (r.result && r.result.exceptionDetails) throw new Error('eval failed: ' + JSON.stringify(r.result.exceptionDetails).slice(0, 200));
    return r.result ? r.result.result : {};
  };
  const logs = async () => (await evalJs('JSON.stringify(window.__tlogs||[])')).value ? JSON.parse((await evalJs('JSON.stringify(window.__tlogs||[])')).value) : [];

  console.log('[e2e] waiting for hook + menu (cold wasm compile can take several minutes)...');
  await waitPredicate(async () => (await logs()).includes('hook_installed'), 120000, 2000, 'hook_installed');

  await waitPredicate(async () => (await logs()).some(l => l.startsWith('menu_ready')), 20 * 60000, 5000, 'menu_ready');
  check('client boots to menu', true);

  check('chat socket connects', await waitPredicate(async () => (await logs()).some(l => l.startsWith('chat_connected')), 60000, 2000, 'chat_connected').then(l => l, () => null) !== null,
    (await logs()).find(l => l.startsWith('chat_connected')));

  // second player joins and listens
  const peer = await secondPlayer('e2e-peer');
  await sleep(1500);

  const statsBefore = await adminStats();

  // game client sends a message through the real socket
  const payload = JSON.stringify({ type: 'message', text: 'e2e-hello' });
  await evalJs(`unityInstance.SendMessage('RecoveredTestHook','TestChatSend','${payload.replace(/'/g, "\\'")}')`);
  await sleep(2000);

  const relayed = peer.frames.find(f => f.playerId && f.text === 'e2e-hello');
  check('game message relayed to second client', !!relayed, relayed ? `from=${relayed.playerName}` : 'not received');

  const statsAfter = await adminStats();
  check('server counted the message', statsAfter.chat.totalMessages === statsBefore.chat.totalMessages + 1,
    `before=${statsBefore.chat.totalMessages} after=${statsAfter.chat.totalMessages}`);

  const inbound = (await logs()).find(l => l.startsWith('chat_msg:') && l.includes('E2E-Peer'));
  check('game client receives inbound chat', !!inbound, inbound ? inbound.slice(0, 90) : null);

  // promo: success, then already-used, then expired
  const redeem = async code => {
    const before = (await logs()).length;
    await evalJs(`unityInstance.SendMessage('RecoveredTestHook','TestRedeem','${code}')`);
    await waitPredicate(async () => (await logs()).slice(before).some(l => l.startsWith('promo_resp:')), 30000, 1500, 'promo_resp:' + code)
      .catch(() => null);
    const line = (await logs()).slice(before).find(l => l.startsWith('promo_resp:'));
    try { return JSON.parse(line.slice('promo_resp:'.length)); } catch { return { raw: line }; }
  };

  const ok1 = await redeem('BRAWL2026');
  check('promo BRAWL2026 redeems', ok1 && ok1.success === true, JSON.stringify(ok1).slice(0, 100));
  const ok2 = await redeem('BRAWL2026');
  check('promo replay rejected (ERROR_ALREADY_USED)', ok2 && ok2.errorCode === 'ERROR_ALREADY_USED', JSON.stringify(ok2).slice(0, 100));
  const ok3 = await redeem('EXPIRED-OLD');
  check('promo expired rejected (ERROR_PROMO_EXPIRED)', ok3 && ok3.errorCode === 'ERROR_PROMO_EXPIRED', JSON.stringify(ok3).slice(0, 100));
  const ok4 = await redeem('NOT-A-CODE');
  check('promo unknown rejected (ERROR_INVALID_PROMO_CODE)', ok4 && ok4.errorCode === 'ERROR_INVALID_PROMO_CODE', JSON.stringify(ok4).slice(0, 100));

  peer.ws.close();
  const failed = results.filter(r => !r.ok);
  console.log(`\n[e2e] ${results.length - failed.length}/${results.length} checks passed`);
  try { execSync('pkill -f "remote-debugging-port=922[4]" || true'); } catch { }
  process.exit(failed.length ? 1 : 0);
}

main().catch(e => {
  console.error('[e2e] ABORT:', e.message);
  try { execSync('pkill -f "remote-debugging-port=922[4]" || true'); } catch { }
  process.exit(2);
});
