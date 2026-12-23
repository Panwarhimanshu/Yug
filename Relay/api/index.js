// Yug's phone link. It serves the phone app and passes messages between the phone and the PC.
// It decides nothing: pairing, cookies and passkeys are all checked by Yug on the PC.
// Runs on Vercel as is, or on any server with "node server.js" (AWS, a VPS).
import { createHash, randomBytes, timingSafeEqual } from 'node:crypto';
import { readFileSync } from 'node:fs';
import { join } from 'node:path';

const env = process.env;
const url = env.KV_REST_API_URL || env.UPSTASH_REDIS_REST_URL, token = env.KV_REST_API_TOKEN || env.UPSTASH_REDIS_REST_TOKEN;
const ROUTES = new Set(['register', 'pair', 'state', 'subscribe', 'unsubscribe', 'seen', 'dismiss', 'cancel', 'review', 'approve']);
const FILES = { 'app.webmanifest': 'application/manifest+json', 'sw.js': 'text/javascript; charset=utf-8', 'icon-180.png': 'image/png', 'icon-192.png': 'image/png', 'icon-512.png': 'image/png' };
const file = name => readFileSync(join(process.cwd(), 'app', name));
const wait = ms => new Promise(done => setTimeout(done, ms));

// ---- Storage: free Upstash Redis, or memory when one server runs it all ----
async function redis(...commands) {
  const r = await fetch(url + '/pipeline', { method: 'POST', headers: { Authorization: 'Bearer ' + token, 'Content-Type': 'application/json' }, body: JSON.stringify(commands) });
  if (!r.ok) throw Error('Database ' + r.status);
  return (await r.json()).map(x => { if (x.error) throw Error(x.error); return x.result; });
}
const memory = { queue: [], replies: new Map() };
const store = url ? {
  async push(job) { const [size] = await redis(['LLEN', 'yug:q']); if (size >= 30) return false; await redis(['RPUSH', 'yug:q', JSON.stringify(job)], ['EXPIRE', 'yug:q', 90]); return true; },
  async pull() { const [jobs] = await redis(['LPOP', 'yug:q', 10]); return (jobs || []).map(j => JSON.parse(j)); },
  async reply(r) { await redis(['SET', 'yug:r:' + r.id, JSON.stringify(r), 'EX', 90]); },
  async take(id) { const [r] = await redis(['GETDEL', 'yug:r:' + id]); return r && JSON.parse(r); }
} : {
  async push(job) { if (memory.queue.length >= 30) return false; memory.queue.push(job); return true; },
  async pull() { return memory.queue.splice(0, 10); },
  async reply(r) { memory.replies.set(r.id, r); setTimeout(() => memory.replies.delete(r.id), 90000).unref(); },
  async take(id) { const r = memory.replies.get(id); memory.replies.delete(id); return r; }
};

const hash = s => createHash('sha256').update(s).digest();
function fromPc(request) {
  const key = (env.YUG_KEY || '').trim();
  return key.length >= 40 && timingSafeEqual(hash(request.headers.get('authorization') || ''), hash('Bearer ' + key));
}
const base = { 'Cache-Control': 'no-store', 'Referrer-Policy': 'no-referrer', 'X-Content-Type-Options': 'nosniff', 'Strict-Transport-Security': 'max-age=31536000' };
const json = (value, status = 200, more = {}) => new Response(typeof value === 'string' ? value : JSON.stringify(value), { status, headers: { ...base, 'Content-Type': 'application/json; charset=utf-8', ...more } });
function route(request) {
  const u = new URL(request.url), p = u.searchParams.get('p');   // vercel.json passes the path as ?p=
  return (p ?? u.pathname).replace(/^\/+/, '');
}

export async function GET(request) {
  const path = route(request);
  if (path === '') {
    const nonce = randomBytes(24).toString('hex');
    return new Response(file('Mobile.html').toString('utf8').replaceAll('YUG_NONCE', nonce), { headers: { ...base, 'Content-Type': 'text/html; charset=utf-8',
      'Content-Security-Policy': `default-src 'none'; style-src 'nonce-${nonce}'; script-src 'nonce-${nonce}'; connect-src 'self'; img-src 'self'; manifest-src 'self'; worker-src 'self'; frame-ancestors 'none'; base-uri 'none'; form-action 'none'` } });
  }
  if (Object.hasOwn(FILES, path)) return new Response(file(path), { headers: { ...base, 'Content-Type': FILES[path] } });
  return json({ error: 'Not found' }, 404);
}

export async function POST(request) {
  const path = route(request);
  if (!(request.headers.get('content-type') || '').startsWith('application/json')) return json({ error: 'Not allowed' }, 403);
  const body = await request.text();
  if (path === 'pc/pull' || path === 'pc/reply') {
    if (!fromPc(request)) return json({ error: 'Wrong key' }, 401);
    if (path === 'pc/pull') return json(await store.pull());
    await store.reply(JSON.parse(body));
    return json({ ok: true });
  }
  if (!ROUTES.has(path) || body.length > 60000) return json({ error: 'Not allowed' }, 403);
  const job = { id: randomBytes(18).toString('hex'), path: '/' + path, body, cookie: (request.headers.get('cookie') || '').slice(0, 2000), agent: (request.headers.get('user-agent') || '').slice(0, 300), origin: request.headers.get('origin') || '' };
  if (!await store.push(job)) return json({ error: 'Yug is busy or your PC is offline. Try again in a minute.' }, 200);
  const until = Date.now() + (path === 'state' ? 25000 : 52000);
  for (let pause = 350; Date.now() < until; pause = Math.min(1000, pause + 50)) {
    await wait(pause);
    const r = await store.take(job.id);
    if (r) return json(r.body || '{}', r.status, r.cookie ? { 'Set-Cookie': r.cookie } : {});
  }
  return json({ error: 'Your PC didn’t answer. Check that it is awake with Yug running and phone access on, then reopen Yug here.' });
}
