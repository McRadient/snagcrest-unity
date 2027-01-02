// Sample ticket endpoint for your game's server. Node 18 or newer, no dependencies.
//
//   SNAGCREST_REPORT_KEY=sc_sec_... ALLOWED_BUILDS=1.0.3 node server.mjs
//
// The game calls POST /snagcrest-ticket with the player's login. This server checks it and asks
// SnagCrest for a one-use ticket. The report key stays here. Serve it over HTTPS.
import http from 'node:http';
import { pathToFileURL } from 'node:url';

// REPLACE THIS with your own login check. Return { id, name } for a signed-in player, or null.
// It must come from your session store or platform (Steam, EOS, ...), never from what the game
// claims. As written it refuses everyone unless DEMO_LOGINS is set, which is for testing only:
//   DEMO_LOGINS='{"test-token":{"id":"player-1","name":"Rhea"}}'
export async function playerFromLogin(token) {
  const demo = JSON.parse(process.env.DEMO_LOGINS || '{}');
  return Object.hasOwn(demo, token) ? demo[token] : null;
}

const INSTALL_ID = /^in\.[0-9a-f]{32}$/;

export function createTicketServer({
  reportKey,
  builds,
  api = 'https://stepflow-backend.onrender.com/ingest/v1',
  login = playerFromLogin,
  perMinute = 5,
}) {
  if (!reportKey?.startsWith('sc_sec_')) throw new Error('Set SNAGCREST_REPORT_KEY to your report key (sc_sec_...)');
  if (!builds?.length) throw new Error('Set ALLOWED_BUILDS to the builds you ship, for example 1.0.3,1.0.4');
  const recent = new Map(); // player id -> times of recent tickets, so one player can't use up your allowance

  return http.createServer(async (req, res) => {
    const reply = (status, body) => {
      res.writeHead(status, { 'Content-Type': 'application/json', 'Cache-Control': 'no-store' });
      res.end(JSON.stringify(body));
    };
    try {
      if (req.method !== 'POST' || req.url !== '/snagcrest-ticket') return reply(404, { error: 'not found' });

      const auth = req.headers.authorization || '';
      const player = auth.startsWith('Bearer ') ? await login(auth.slice(7)) : null;
      if (!player) return reply(401, { error: 'not signed in' });

      let raw = '';
      for await (const chunk of req) {
        raw += chunk;
        if (raw.length > 2000) return reply(413, { error: 'too large' });
      }
      let body;
      try { body = JSON.parse(raw) || {}; } catch { return reply(400, { error: 'bad JSON' }); }
      if (!builds.includes(body.build_id)) return reply(400, { error: 'unknown build' });

      const now = Date.now();
      const times = (recent.get(player.id) || []).filter((t) => now - t < 60_000);
      if (times.length >= perMinute) return reply(429, { error: 'too many requests' });
      recent.set(player.id, [...times, now]);

      const answer = await fetch(`${api}/tickets`, {
        method: 'POST',
        headers: { Authorization: `Bearer ${reportKey}`, 'Content-Type': 'application/json' },
        body: JSON.stringify({
          build_id: body.build_id,
          player: { id: player.id, name: player.name }, // from your login check, not from the game
          // Ties the ticket to the player's install. The SDK has none if enrolment failed.
          ...(INSTALL_ID.test(body.install_id) ? { install_id: body.install_id } : {}),
        }),
        signal: AbortSignal.timeout(4000), // the SDK stops waiting after 5 s
      });
      const data = await answer.json().catch(() => ({}));
      if (!answer.ok || !data.ticket) {
        console.error('SnagCrest gave no ticket:', answer.status, data.code || '');
        return reply(502, { error: 'no ticket' });
      }
      return reply(200, { ticket: data.ticket });
    } catch (err) {
      console.error('ticket request failed:', err.message);
      if (!res.headersSent) reply(502, { error: 'no ticket' });
    }
  });
}

if (process.argv[1] && import.meta.url === pathToFileURL(process.argv[1]).href) {
  const port = Number(process.env.PORT) || 8787;
  createTicketServer({
    reportKey: process.env.SNAGCREST_REPORT_KEY,
    builds: (process.env.ALLOWED_BUILDS || '').split(',').map((b) => b.trim()).filter(Boolean),
    ...(process.env.SNAGCREST_API ? { api: process.env.SNAGCREST_API } : {}),
  }).listen(port, () => console.log(`ticket server on port ${port}`));
}
