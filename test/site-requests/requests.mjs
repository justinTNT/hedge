// The assertions of test/site-requests/run.sh. Arguments: which site, its origin, the app directory.
import assert from 'node:assert/strict';
import {readFileSync, readdirSync} from 'node:fs';
import {join} from 'node:path';

const [which, origin, app] = process.argv.slice(2);
const name = JSON.parse(readFileSync(join(app, 'package.json'), 'utf8')).name;
const bundle = readdirSync(join(app, '_site', 'assets')).find(f => /^main-.*\.js$/.test(f));
const site = {
  scaffolded: {base: '', title: name[0].toUpperCase() + name.slice(1), admin: name[0].toUpperCase() + name.slice(1) + ' Admin', slug: name, features: ''},
  mounted: {base: '/st', title: 'Smoke Site', admin: 'Smoke Desk', slug: 'smoke', features: 'bigText', sheet: '/site-requests.css', label: 'About this site'},
}[which];
const get = (path, init) => fetch(origin + site.base + path, {redirect: 'manual', ...init});
const settings = html => Object.fromEntries([...html.matchAll(/window\.([A-Z_]+)=("(?:[^"\\]|\\.)*"|true|false);/g)].map(m => [m[1], JSON.parse(m[2])]));

// The shell, rendered for this site at the time of the request.
const home = await get('/');
assert.equal(home.status, 200, 'home');
assert.match(home.headers.get('content-type'), /^text\/html/);
assert.equal(home.headers.get('cache-control'), 'private, no-store');
const html = await home.text();
assert.equal(html.match(/<title>([^<]*)<\/title>/)[1], site.title, 'the page title is the site\'s');
assert.match(html, new RegExp('<body[^>]*class="[^"]*\\btenant-' + site.slug + '\\b'), 'the body carries the site\'s class');
const given = settings(html);
assert.equal(given.BASE_PATH, site.base);
assert.equal(given.SITE_TITLE, site.title);
assert.equal(given.SITE_SLUG, site.slug);
assert.equal(given.SITE_FEATURES, site.features);
assert.equal(given.HEDGE_MANAGED_SIGN_IN, false);
assert.ok(!html.includes('__SITE_TITLE__') && !html.includes('__BASE__'), 'no placeholder reaches a reader');
// A setting reaches the page by being named SITE_*, and nothing else in the environment does.
assert.equal(given.SITE_INFO_LABEL, site.label, 'a setting the site named SITE_* is handed over');
assert.ok(!html.includes('not-for-any-page') && !('PRIVATE_NOTE' in given) && !('ADMIN_KEY' in given), 'nothing else is');
// The site's own stylesheet comes after the shared ones, so it overrides them.
const sheets = [...html.matchAll(/<link[^>]*rel="stylesheet"[^>]*href="([^"]*)"/g)].map(m => m[1]);
if (site.sheet) assert.equal(sheets.at(-1), site.base + site.sheet, 'the site\'s stylesheet is the last one');
else assert.ok(!sheets.some(s => s.endsWith('/site-requests.css')), 'no stylesheet is added for a site that names none');

// What the page loads is addressed under the site's base path, and is there.
const sources = [...html.matchAll(/<(?:script|link)[^>]*\s(?:src|href)="(\/[^"]*)"/g)].map(m => m[1]);
assert.ok(sources.length > 0, 'the shell loads something');
for (const source of sources) {
  assert.ok(source.startsWith(site.base + '/'), source + ' is under the base path');
  const asset = await fetch(origin + source);
  assert.equal(asset.status, 200, source);
  assert.doesNotMatch(asset.headers.get('content-type') ?? '', /^text\/html/, source + ' is not the shell');
}
assert.ok(sources.some(s => s.endsWith('/assets/' + bundle)), 'the client bundle is among them');

// A client route is the shell again; the admin shell has its own title and no site class.
const deep = await get('/some/client/route');
assert.equal(deep.status, 200);
assert.equal((await deep.text()).match(/<title>([^<]*)<\/title>/)[1], site.title);
for (const path of ['/admin', '/admin/', '/admin.html']) {
  const admin = await get(path);
  assert.equal(admin.status, 200, path);
  const page = await admin.text();
  assert.equal(page.match(/<title>([^<]*)<\/title>/)[1], site.admin, path);
  assert.doesNotMatch(page, /tenant-/, path);
  assert.match(page, /data-hedge-owner-key/, 'an owner-key site keeps its key script');
}

// A page that is the app's own keeps the title and styling it was written with; it is handed the
// settings, and its addresses are put under the base path.
const own = await get('/own-page.html');
assert.equal(own.status, 200);
const ownHtml = await own.text();
assert.equal(ownHtml.match(/<title>([^<]*)<\/title>/)[1], 'Its own title');
assert.doesNotMatch(ownHtml, /class="[^"]*tenant-|<link[^>]*site-requests\.css/, 'neither the site\'s class nor its stylesheet');
assert.equal(settings(ownHtml).SITE_TITLE, site.title);
assert.match(ownHtml, new RegExp('<script src="' + site.base + '/lib/guest-session\\.js">'));

// A site under a base path owns nothing at the root of its host: a reader there is sent to it.
if (site.base) {
  const root = await fetch(origin + '/', {redirect: 'manual'});
  assert.equal(root.status, 302);
  assert.equal(root.headers.get('location'), site.base + '/');
}

// The API is reached under the base path too: this is the admin API refusing a caller with no key.
const types = await get('/api/admin/types');
assert.equal(types.status, 401);
assert.deepEqual(await types.json(), {error: 'Unauthorized'});
// The pure parts of the renderer, which node can run: what counts as a site's stylesheet.
const {stylesheet} = await import(new URL('../../packages/hedge/lib/tenant.mjs', import.meta.url));
for (const good of ['/styles/tenants/wtfail.css', '/site.css']) assert.equal(stylesheet(good), good);
for (const bad of ['//elsewhere.example/x.css', 'https://elsewhere.example/x.css', '/a/../b.css', '/x.css?y', '/x.js', '', undefined]) {
  assert.equal(stylesheet(bad), '', String(bad));
}
console.log('  ' + which + ': ' + sources.length + ' assets, title "' + site.title + '", base "' + site.base + '"');
