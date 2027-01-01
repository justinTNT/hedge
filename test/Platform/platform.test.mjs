import { guestUpload, isHttps } from './dist/packages/hedge/src/Hedge/Router.js';
import { BridgePolicy, configFor, keyringFrom, RequireResult } from './dist/packages/hedge/src/Hedge/GuestSession.js';

import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { randomUUID } from 'node:crypto';
import { verifyAt } from './dist/packages/hedge/src/Hedge/Assertion.js';
import { build, hasFeature, requireFeature } from './dist/packages/hedge/src/Hedge/Platform.js';
import { createWorker } from './dist/packages/hedge/src/Hedge/Site.js';
import { platform, Plan, Capability } from './dist/PlatformConfig.js';
import { adminConfig } from './dist/AdminConfig.js';
import { signer } from '../../packages/hedge/tools/local-platform.mjs';
import { defaults } from '../../packages/hedge/lib/tenant.mjs';

test('hedge defaults preserve an empty theme and the top-level display name', () => {
  const pkg = { name: 'demo', displayName: 'Demo site' };
  const ordinary = defaults(pkg);
  assert.equal(ordinary.SITE_SLUG, 'demo');
  assert.equal(ordinary.SITE_LOGO, '/public/logo.png');
  assert.equal(ordinary.SITE_FEATURES, '');
  const hedge = { slug: '', logo: '', features: ['entryImages', 'extra'] };
  assert.deepEqual(defaults({ ...pkg, hedge }), {
    ...ordinary, SITE_TITLE: 'Demo site', SITE_SLUG: '', SITE_LOGO: '', SITE_FEATURES: 'entryImages,extra',
  });
});

const fixture = name => readFileSync(new URL('fixtures/assertion-' + name + '.json', import.meta.url), 'utf8');
const { issuer, instanceId, cases } = JSON.parse(fixture('tokens'));
const trust = {
  SAASAAS_INSTANCE_ID: instanceId, SAASAAS_ISSUER: issuer, SAASAAS_ASSERTION_KEYS: fixture('keys'),
};
for (const { name, token, verifyAt: now, expect } of cases) {
  test('assertion / ' + name, async () => {
    const result = await verifyAt(now, token, trust);
    if (expect.kind === 'refused') {
      assert.equal(result.tag, 1);
      assert.equal(result.fields[0], expect.reason);
    } else {
      assert.equal(result.tag, 0);
      const claims = JSON.parse(Buffer.from(token.split('.')[1], 'base64url'));
      assert.deepEqual({ ...result.fields[0] }, claims);
    }
  });
}

const pro = signer({ id: 'pro', capabilities: ['catalogue-export'] });
const verdict = async (now, iss) => {
  const token = pro.issue({ iss, iat: 1000, exp: 1060 });
  const result = await verifyAt(now, token, { ...pro.bindings, SAASAAS_ISSUER: iss });
  return result.tag === 0 ? 'accepted' : result.fields[0];
};

test('an issuer is printable ASCII, also when the instance was told the same one', async () => {
  for (const path of ['/\u00e9', '/a\u00e9b', '/\u0001', '/\u007f']) {
    assert.equal(await verdict(1040, 'https://platform.invalid' + path), 'bad-claims', JSON.stringify(path));
  }
  for (const path of ['', '/plain', '/a/!~']) {
    assert.equal(await verdict(1040, 'https://platform.invalid' + path), 'accepted', path);
  }
});

test('a clock that is not a finite number lets no token in', async () => {
  for (const now of [NaN, Infinity, -Infinity]) {
    assert.equal(await verdict(now, 'https://platform.invalid'), 'issued-in-the-future', String(now));
  }
  for (const [now, expected] of [[969, 'issued-in-the-future'], [970, 'accepted'], [1040, 'accepted'], [1089, 'accepted'], [1090, 'expired']]) {
    assert.equal(await verdict(now, 'https://platform.invalid'), expected, String(now));
  }
});

test('a time after the last second of the year 9999 is refused', async () => {
  const last = 253402300799;
  for (const [iat, exp, expected] of [
    [last - 60, last, 'accepted'], [last - 59, last + 1, 'bad-claims'], [last + 1, last + 61, 'bad-claims'],
    [Number.MAX_SAFE_INTEGER - 60, Number.MAX_SAFE_INTEGER, 'bad-claims'],
  ]) {
    const result = await verifyAt(iat, pro.issue({ iat, exp }), pro.bindings);
    assert.equal(result.tag === 0 ? 'accepted' : result.fields[0], expected, String(exp));
  }
});

const url = 'https://music.invalid/api/test';
const assertion = token => ({ 'X-SaaSaaS-Assertion': token });

function probe() {
  const calls = [];
  const worker = build(platform, adminConfig, admin => ({
    Admin: (req, env, route) => admin(req)(env)(route),
    Routes: async (_, env) => { calls.push(env); return new Response(); },
    Scheduled: async (_, env) => { calls.push(env); },
  }));
  return {
    calls, worker,
    async request(bindings, headers = {}, status = 200, target = url) {
      const response = await worker.fetch(new Request(target, { headers }), bindings, {});
      assert.equal(response.status, status);
    },
    cron: bindings => worker.scheduled({}, bindings, {}),
  };
}

test('the instance id alone disables the owner key, including with missing or broken keys', async () => {
  const { request, calls } = probe();
  const key = randomUUID();
  const headers = { 'X-Admin-Key': key };
  const standalone = { ADMIN_KEY: key, SAASAAS_ASSERTION_KEYS: 'unused' };
  await request(standalone, headers);
  assert.equal(calls[0].Caller.Role.toString(), 'Owner');
  assert.equal(calls[0].Instance.Plan, undefined);
  assert.equal([...calls[0].Instance.Capabilities].length, 1);
  for (const keys of [undefined, 'bad', '{}', [pro.bindings.SAASAAS_ASSERTION_KEYS]]) {
    const env = { ...pro.bindings, ADMIN_KEY: key };
    if (keys === undefined) delete env.SAASAAS_ASSERTION_KEYS;
    else env.SAASAAS_ASSERTION_KEYS = keys;
    await request(env, headers);
    const scoped = calls.at(-1);
    assert.equal(scoped.Caller, undefined);
    assert.equal(scoped.ADMIN_KEY, undefined);
    assert.equal(scoped.Instance.Plan.toString(), 'Pro');
    await request(env, headers, 401, 'https://music.invalid/api/admin/types');
    await request(env, { ...headers, ...assertion(pro.issue()) }, 401);
  }
  assert.equal(calls.length, 5);
});

test('an invalid assertion never reaches a public handler', async () => {
  const { request, calls } = probe();
  for (const value of ['', 'bad', pro.issue() + ', ' + pro.issue()]) {
    await request(pro.bindings, assertion(value), 401);
  }
  assert.equal(calls.length, 0);
});

test('missing or undeclared admission stops all routes and skips scheduled work', async t => {
  const { worker, calls, cron } = probe();
  const log = t.mock.method(console, 'error', () => {});
  const missing = { ...pro.bindings };
  delete missing.SAASAAS_ADMISSION;
  for (const env of [missing, { ...pro.bindings, SAASAAS_ADMISSION: 'app-matched' }]) {
    for (const [path, method, headers] of [
      ['/', 'GET'], ['/api/test', 'GET', assertion(pro.issue())],
      ['/api/auth/me', 'GET'], ['/api/admin/types', 'GET', assertion('bad')],
      ['/api/blobs', 'POST'], ['/api/test', 'OPTIONS'],
    ]) {
      const response = await worker.fetch(new Request(new URL(path, url), { method, headers }), env, {});
      assert.equal(response.status, 503, path);
      assert.match(response.headers.get('Content-Type'), /^text\/plain/);
      assert.equal(await response.text(), 'Invalid instance admission');
    }
    assert.equal(log.mock.callCount(), 0);
    await cron(env);
    assert.equal(log.mock.callCount(), 1);
    assert.match(log.mock.calls[0].arguments[0], /SAASAAS_ADMISSION/);
    log.mock.resetCalls();
  }
  assert.deepEqual(calls, []);
});

test('a verified Pro assertion overrides Free bindings only for its own request', async () => {
  const { request, calls } = probe();
  const env = Object.freeze({
    ...pro.bindings, SAASAAS_PLAN: 'free', SAASAAS_PLAN_CAPABILITIES: '', SITE_FEATURES: 'catalogueDownload',
  });
  await request(env, assertion(pro.issue()));
  await request(env);
  assert.deepEqual(calls.map(s => s.Caller?.Role.toString()), ['Owner', undefined]);
  assert.deepEqual(calls.map(s => s.Instance.Plan.toString()), ['Pro', 'Free']);
  assert.deepEqual(calls.map(s => hasFeature('catalogueDownload', s.Instance)), [true, false]);
});

test('ordinary sites and joined sites share the package default and respect an empty override', async () => {
  const { request, calls, cron } = probe();
  const ordinary = createWorker({
    Routes: async (_, env) => { calls.push(env); return new Response(); },
    Scheduled: async (_, env) => { calls.push(env); },
  });
  for (const settings of [{}, { SITE_FEATURES: '' }]) {
    const expected = settings.SITE_FEATURES ?? 'catalogueDownload';
    await ordinary.fetch(new Request(url), settings, {});
    await ordinary.scheduled({}, settings, {});
    await request({ ...pro.bindings, ...settings });
    await cron({ ...pro.bindings, ...settings });
    assert.equal(calls.length, 4);
    for (const scoped of calls) assert.equal(scoped.SITE_FEATURES, expected);
    calls.length = 0;
  }
});

test('signed plan takes precedence, unknown plans and malformed capability lists allow nothing', async () => {
  const { request, calls, cron } = probe();
  const future = { ...pro.bindings, SAASAAS_PLAN: 'future' };
  await request(future);
  await cron(future);
  await request(pro.bindings, assertion(pro.issue({ plan: 'future' })));
  for (const env of calls) {
    assert.equal(env.Instance.Plan, undefined);
    assert.deepEqual([...env.Instance.Capabilities], []);
  }
  for (const value of ['catalogue-export, bad', ['catalogue-export'], undefined]) {
    await request({ ...pro.bindings, SAASAAS_PLAN_CAPABILITIES: value });
    assert.deepEqual([...calls.at(-1).Instance.Capabilities], []);
  }
  await request(future, assertion(pro.issue()));
  const { Instance, Caller } = calls.at(-1);
  assert.ok(Instance.Plan instanceof Plan);
  assert.ok([...Instance.Capabilities][0] instanceof Capability);
  assert.equal(Caller.Role.toString(), 'Owner');
  assert.equal('Capabilities' in Caller || 'Plan' in Caller, false);
});

for (const wants of [false, true]) {
  for (const allows of [false, true]) {
    test(`feature / site ${wants}, plan ${allows}, same for public, signed-in, owner and cron`, async () => {
      const { request, calls, cron } = probe();
      const plan = allows ? { id: 'pro', capabilities: ['catalogue-export'] } : { id: 'free', capabilities: [] };
      const local = signer(plan);
      const env = Object.freeze({
        ...local.bindings, SITE_LOCALE: 'en-AU',
        SITE_FEATURES: wants ? 'extra, catalogueDownload ' : 'extra',
      });
      await request(env);
      await request(env, assertion(local.issue()));
      await request(env, assertion(local.issue({ role: 'signed-in', sub: 'visitor' })));
      await cron(env);
      assert.equal(calls.length, 4);
      assert.deepEqual(calls.map(s => s.Caller?.Role.toString()), [undefined, 'Owner', 'SignedIn', undefined]);
      for (const scoped of calls) {
        assert.notEqual(scoped, env);
        assert.equal(scoped.SITE_TITLE, 'Music');
        assert.equal(scoped.SITE_LOCALE, env.SITE_LOCALE);
        assert.equal(scoped.SITE_FEATURES, env.SITE_FEATURES);
        assert.equal(scoped.Instance.Managed, true);
        assert.equal(scoped.Instance.Admission.toString(), 'OwnerOnly');
        assert.equal(hasFeature('extra', scoped.Instance), true);
        assert.equal(hasFeature('catalogueDownload', scoped.Instance), wants && allows);
        assert.equal(hasFeature('catalogue-export', scoped.Instance), false);
        const run = () => {
          assert.ok(wants && allows);
          return Promise.resolve(new Response(null, { status: 204 }));
        };
        const response = await requireFeature('catalogueDownload', scoped.Instance, run);
        assert.equal(response.status, wants && allows ? 204 : 403);
      }
    });
  }
}

test('standalone public pages and cron use only the site list', async () => {
  const { request, calls, cron } = probe();
  for (const enabled of [false, true]) {
    const env = { SITE_FEATURES: enabled ? 'catalogueDownload' : '' };
    await request(env);
    await cron(env);
    for (const { Instance, Caller } of calls.slice(-2)) {
      assert.equal(Caller, undefined);
      assert.equal(Instance.Managed, false);
      assert.equal(Instance.Admission, undefined);
      assert.equal(Instance.Plan, undefined);
      assert.ok([...Instance.Capabilities][0] instanceof Capability);
      assert.equal(hasFeature('catalogueDownload', Instance), enabled);
    }
  }
});

test('owner-only closes framework and app guest routes before binding guest secrets', async () => {
  const { worker, calls } = probe();
  for (const [method, path] of [
    ['GET', '/api/auth/me'], ['GET', '/api/auth/identities'], ['POST', '/api/auth/activate'],
    ['GET', '/api/auth/github/login'], ['POST', '/api/blobs/guest'],
  ]) {
    const req = new Request(new URL(path, url), { method, headers: assertion(pro.issue()) });
    const response = await worker.fetch(req, pro.bindings, {});
    assert.equal(response.status, 404);
    assert.equal(response.headers.has('Set-Cookie'), false);
  }
  assert.deepEqual(calls, []);
});

test('both guest upload paths require a cookie before multipart parsing', async () => {
  const makeRequest = () => new Request(new URL('/api/blobs/guest', url), { method: 'POST', body: 'unread' });
  const req = makeRequest();
  const response = await guestUpload(async () => new RequireResult(1, []), {}, req);
  assert.equal(response.status, 401);
  assert.equal(req.bodyUsed, false);
  const worker = createWorker({
    AllowGuestUploads: true, GuestSession: () => ({ Now: () => 0 }),
    Routes: () => assert.fail('automatic guest uploads must still precede app routing'),
  });
  assert.equal((await worker.fetch(makeRequest(), {}, {})).status, 401);
});

test('email links and completion keep the public origin and a validated mount, once', async () => {
  const secret = randomUUID();
  const stateSecret = randomUUID();
  let link;
  let destination;
  const worker = createWorker({
    GuestSession: (_, req) => ({
      Config: configFor('k1', secret, new URL(req.url).hostname, keyringFrom('')),
      Bridge: new BridgePolicy(0, []), Now: () => Math.floor(Date.now() / 1000),
      NewGuestId: randomUUID, Secure: isHttps(req),
    }),
    OAuth: () => ({
      Secret: stateSecret,
      SendEmail: async msg => {
        link = new URL(msg.Text.split(/\s+/)[2]);
        return { tag: 0 };
      },
      OnOAuthComplete: async () => ({ RedirectUrl: destination }),
    }),
  });
  for (const [base, prefix, path] of [
    ['/club/', '/club', '/auth/claim?x=1'], ['/club', '/club', '/club/next'],
    ['//bad.invalid', '', '/auth/claim'], ['/club', '/club', '/clubhouse'],
  ]) {
    destination = path;
    const env = { BASE_PATH: base };
    const origin = 'https://site.invalid:8795';
    const sent = await worker.fetch(new Request(origin + prefix + '/api/auth/email', {
      method: 'POST', body: JSON.stringify({ email: [randomUUID(), 'example.invalid'].join('@') }),
    }), env, {});
    assert.equal(sent.status, 200);
    assert.equal(link.origin + link.pathname, origin + prefix + '/api/auth/email/verify');
    const cookie = sent.headers.get('Set-Cookie');
    assert.match(cookie, /; Secure/);
    const verified = await worker.fetch(new Request(link, { headers: { cookie: cookie.split(';')[0] } }), env, {});
    assert.equal(verified.status, 302);
    assert.equal(verified.headers.get('Location'), path.startsWith('/club/') ? path : prefix + path);
  }
});
