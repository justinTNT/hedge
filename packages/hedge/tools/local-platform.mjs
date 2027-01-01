import { generateKeyPairSync, randomUUID, sign } from 'node:crypto';
import { once } from 'node:events';
import { createServer, request } from 'node:http';

export const origin = 'http://127.0.0.1:8795';
export const site = 'http://127.0.0.1:8796';
const fixture = role => ({
  role, sub: 'preview-' + role, email: [role, 'example.invalid'].join('@'),
});
const owner = { ...fixture('owner'), iss: 'https://platform.invalid', aud: 'local-preview' };
const signedIn = fixture('signed-in');
const encode = value => Buffer.from(JSON.stringify(value)).toString('base64url');

export function signer(plan, kid = randomUUID(), admission = 'owner-only') {
  const { publicKey, privateKey } = generateKeyPairSync('ec', { namedCurve: 'P-256' });
  const jwk = { ...publicKey.export({ format: 'jwk' }), kid, alg: 'ES256', use: 'sig' };
  return {
    kid,
    bindings: {
      SAASAAS_ASSERTION_KEYS: JSON.stringify({ keys: [jwk] }),
      SAASAAS_INSTANCE_ID: owner.aud,
      SAASAAS_ISSUER: owner.iss,
      SAASAAS_ADMISSION: admission,
      SAASAAS_PLAN: plan.id,
      SAASAAS_PLAN_CAPABILITIES: plan.capabilities.join(','),
    },
    issue(changes = {}, header = {}) {
      const iat = Math.floor(Date.now() / 1000);
      const claims = {
        ...owner, iat, exp: iat + 60, plan: plan.id, capabilities: plan.capabilities, ...changes,
      };
      const input = encode({ alg: 'ES256', typ: 'saasaas-assertion+jwt', kid, ...header }) + '.' + encode(claims);
      const signature = sign('sha256', Buffer.from(input), { key: privateKey, dsaEncoding: 'ieee-p1363' });
      return input + '.' + signature.toString('base64url');
    },
  };
}

// The harness receives the public bindings directly. Signing stays in this process.
export async function startPlatform(plan, admission = 'owner-only', publicOrigin = origin) {
  // A fixed test origin can model TLS termination and a mapped hostname.
  // Keep the listener and upstream on loopback and reject all other hosts.
  const host = new URL(publicOrigin).host;
  const issuer = signer(plan, undefined, admission);
  const roles = new Map([
    ['/_hedge/owner', 'owner-test'], ['/_hedge/signed-in', 'signed-in-test'], ['/_hedge/anonymous', ''],
  ]);
  const server = createServer((req, res) => {
    if (req.headers.host !== host || !req.url.startsWith('/')) {
      res.writeHead(403).end();
      return;
    }
    if (req.method === 'GET' && roles.has(req.url)) {
      const value = roles.get(req.url);
      res.writeHead(303, {
        'Set-Cookie': 'saasaas_session=' + value + '; Path=/; HttpOnly; SameSite=Strict' +
          (value ? '' : '; Max-Age=0'),
        'Cache-Control': 'no-store', Location: value === 'owner-test' ? '/admin' : '/',
      }).end();
      return;
    }
    const headers = { ...req.headers };
    delete headers['x-saasaas-assertion'];
    delete headers['x-admin-key'];
    // Same transport metadata as Miniflare.dispatchFetch. Never accept
    // client overrides. The Worker needs only request.url and Host.
    for (const name of Object.keys(headers)) {
      if (name.startsWith('mf-')) delete headers[name];
    }
    headers['mf-original-url'] = publicOrigin + req.url;
    delete headers.connection;
    delete headers['keep-alive'];
    const cookies = (headers.cookie ?? '').split(';').map(c => c.trim());
    const sessions = cookies.filter(c => c.startsWith('saasaas_session='));
    const rest = cookies.filter(c => !c.startsWith('saasaas_session=')).join('; ');
    if (rest) headers.cookie = rest;
    else delete headers.cookie;

    const session = sessions.length === 1 ? sessions[0] : '';
    if (session === 'saasaas_session=owner-test' || (admission === 'app-matched' && session === 'saasaas_session=signed-in-test')) {
      const unsafe = !['GET', 'HEAD', 'OPTIONS'].includes(req.method);
      if (unsafe && (headers.origin !== publicOrigin ||
          (headers['sec-fetch-site'] && headers['sec-fetch-site'] !== 'same-origin'))) {
        res.writeHead(403).end();
        return;
      }
      headers['x-saasaas-assertion'] = issuer.issue(session.endsWith('signed-in-test')
        ? signedIn : {});
    }
    // An early denial may close the socket with an unread multipart body.
    // Use a new upstream connection per request, including consecutive denials.
    const upstream = request(site, { agent: false, method: req.method, path: req.url, headers }, reply => {
      delete reply.headers.connection;
      delete reply.headers['keep-alive'];
      res.writeHead(reply.statusCode, reply.headers);
      reply.pipe(res);
    });
    upstream.on('error', err => {
      console.error('Site connection failed', err.code);
      if (!res.headersSent) res.writeHead(502).end();
      else res.destroy();
    });
    req.pipe(upstream);
  });
  server.listen(8795, '127.0.0.1');
  await once(server, 'listening');
  return {
    ...issuer,
    async close() {
      const closed = once(server, 'close');
      server.close();
      server.closeAllConnections();
      await closed;
    },
  };
}
