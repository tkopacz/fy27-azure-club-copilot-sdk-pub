// Minimalny klient AHP (JSON-RPC po WebSocket) dla konsultanta L2: uwierzytelnienie zapieczętowanym tokenem,
// lista sesji, utworzenie sesji i wysłanie tury. Służy do weryfikacji hosta AHP z przykładu 3 bez VS Code.
//
// Użycie: node ahp-client.mjs <url> <token-polaczenia> <token-ahp> <lista|utworz|dolacz> [idSesji] [tekst...]
// Wymaga Node 22+ (globalny WebSocket) i `npm install` (tweetnacl, blakejs).
import nacl from 'tweetnacl';
import { blake2b } from 'blakejs';

const [, , url, connToken, ahpToken, command = 'lista', sessionId, ...rest] = process.argv;
const text = rest.join(' ');
const RESOURCE = 'https://copilot.github.com/hosting/authentication';

if (!url || !connToken || !ahpToken) {
  console.error('Użycie: node ahp-client.mjs <url> <token-polaczenia> <token-ahp> <lista|utworz|dolacz> [idSesji] [tekst...]');
  process.exit(2);
}

const b64u = (u8) => Buffer.from(u8).toString('base64url');
const fromB64 = (s) => new Uint8Array(Buffer.from(s, 'base64'));

// Koperta "sealed box" (x25519 + blake2b jako nonce) wymagana przez uwierzytelnienie hosta AHP.
function seal(msg, pk) {
  const e = nacl.box.keyPair();
  const nonce = blake2b(new Uint8Array([...e.publicKey, ...pk]), undefined, 24);
  return new Uint8Array([...e.publicKey, ...nacl.box(msg, nonce, pk, e.secretKey)]);
}

const ws = new WebSocket(`${url}?tkn=${connToken}`);
let nextId = 0;
const waiting = new Map();
const actions = [];
const call = (method, params) => new Promise((resolve, reject) => {
  const id = ++nextId;
  waiting.set(id, { resolve, reject });
  ws.send(JSON.stringify({ jsonrpc: '2.0', id, method, params }));
});
const log = (...a) => console.log(...a);
const short = (o, n = 600) => JSON.stringify(o).slice(0, n);

ws.onmessage = (e) => {
  const m = JSON.parse(String(e.data));
  if (m.id !== undefined && waiting.has(m.id)) {
    const w = waiting.get(m.id); waiting.delete(m.id);
    if (m.error) w.reject(new Error(short(m.error))); else w.resolve(m.result);
  } else if (m.method) {
    actions.push(m);
    if (process.env.AHP_VERBOSE) log('<<', short(m, 300));
  }
};
ws.onclose = () => { log('ZAMKNIĘTO'); };
try {
  await new Promise((res, rej) => { ws.onopen = res; ws.onerror = () => rej(new Error('połączenie WebSocket odrzucone')); });
} catch (err) {
  log('ODRZUCONO', err.message);
  process.exit(3);
}
log('POŁĄCZONO');

const init = await call('initialize', { channel: 'ahp-root://', protocolVersions: ['1.0.0', '0.9.0'], clientId: 'konsultant-' + Date.now(), initialSubscriptions: ['ahp-root://'], clientInfo: { name: 'ahp-klient', version: '1' } });
log('PROTOKÓŁ', init.protocolVersion);
const challenge = init._meta['copilot.authChallenge'].challenge;
const key = init.snapshots[0].state._meta['copilot.encryptionKeys'].find((k) => k.use === 'auth-token' && k.algorithm === 'x25519-sealedbox');
const nonce = Buffer.from(crypto.getRandomValues(new Uint8Array(16))).toString('hex');
const plain = JSON.stringify({ cty: 'text', ctx: { purpose: 'auth-token', resource: RESOURCE, connection: { challenge, nonce, issuedAt: Math.floor(Date.now() / 1000) } }, value: ahpToken });
const token = `copilot-sealed.v1.${key.keyId}.${b64u(seal(new TextEncoder().encode(plain), fromB64(key.publicKey)))}`;
try {
  await call('authenticate', { channel: 'ahp-root://', resource: RESOURCE, token, expiresIn: 3000 });
  log('UWIERZYTELNIONO');
} catch (err) {
  log('ODRZUCONO', err.message);
  process.exit(3);
}

const sessions = await call('listSessions', { channel: 'ahp-root://' });
log('SESJE', sessions.items.map((s) => s.resource).join(', ') || '(brak)');

if (command === 'lista') process.exit(0);

const uri = `ahp-session:/${sessionId}`;
if (command === 'utworz') {
  await call('createSession', { channel: uri, provider: 'copilot' });
  log('UTWORZONO', uri);
}
const snap = await call('subscribe', { channel: uri });
const state = snap.snapshot?.state ?? snap.snapshot;
log('SUBSKRYPCJA', short(snap, 500));
const chat = state?.defaultChat ?? state?.chats?.[0]?.resource;
log('CZAT', chat);
if (chat && text) {
  await call('subscribe', { channel: chat });
  await call('dispatchAction', {
    channel: chat, clientSeq: 1,
    action: { type: 'chat/turnStarted', turnId: crypto.randomUUID(), startedAt: new Date().toISOString(), message: { text, origin: { kind: 'user' } } },
  });
  log('WYSŁANO', text);
  await new Promise((r) => setTimeout(r, Number(process.env.AHP_CZEKAJ ?? 45000)));
  const responseCount = actions.filter((a) => short(a).includes('responsePart') || short(a).includes('turnComplete')).length;
  log('AKCJE', actions.length, 'odpowiedzi', responseCount);
  for (const a of actions.slice(-8)) log('  ', short(a, 300));
}
process.exit(0);
