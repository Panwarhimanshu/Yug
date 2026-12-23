// Runs the same relay on any computer: YUG_KEY=... node server.js   (put HTTPS in front, for example with Caddy)
import { createServer } from 'node:http';
import { GET, POST } from './api/index.js';

createServer(async (req, res) => {
  try {
    const chunks = []; let size = 0;
    for await (const c of req) { if ((size += c.length) > 400000) return res.writeHead(413).end(); chunks.push(c); }
    const handler = { GET, POST }[req.method];
    if (!handler) return res.writeHead(405).end();
    const target = new URL(req.url, 'http://localhost'); target.searchParams.delete('p');
    const answer = await handler(new Request(target, { method: req.method, headers: Object.entries(req.headers).map(([k, v]) => [k, String(v)]), body: req.method === 'POST' ? Buffer.concat(chunks) : undefined }));
    res.writeHead(answer.status, Object.fromEntries(answer.headers)).end(Buffer.from(await answer.arrayBuffer()));
  } catch (e) { console.error(e.message); if (!res.headersSent) res.writeHead(500); res.end(); }
}).listen(process.env.PORT || 3000, process.env.HOST || '127.0.0.1');
