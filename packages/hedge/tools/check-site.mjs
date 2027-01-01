// Before a site is deployed: the files its settings name are in the build.
//
//   node ../../packages/hedge/tools/check-site.mjs [environment]     (from the app's directory)
//
// A site's stylesheet and logo are named in its wrangler vars and looked up when a page is
// served, so a name that is wrong would not stop a build or a deploy: the site would go out
// without its styling, or with a broken logo. This stops the deploy instead. It reads only
// wrangler.toml and the built _site.
import { existsSync } from 'node:fs';
import { createRequire } from 'node:module';
import { join } from 'node:path';
import { stylesheet } from '../lib/tenant.mjs';

const root = process.cwd();
const env = process.argv[2] || undefined;
const { unstable_readConfig } = createRequire(join(root, 'package.json'))('wrangler');
const config = unstable_readConfig({ config: join(root, 'wrangler.toml'), env }, { hideWarnings: true });
const vars = config.vars ?? {};
const site = join(root, config.assets?.directory ?? '_site');
const label = env ? 'environment "' + env + '"' : 'the default environment';

const problems = [];
const built = (name, value) => {
  if (!existsSync(join(site, value))) problems.push(name + ' = "' + value + '", and the build has no such file');
};
if ('SITE_STYLESHEET' in vars) {
  if (!stylesheet(vars.SITE_STYLESHEET)) problems.push('SITE_STYLESHEET = "' + vars.SITE_STYLESHEET + '" is not a path to a .css file under the site');
  else built('SITE_STYLESHEET', vars.SITE_STYLESHEET);
}
if (typeof vars.SITE_LOGO === 'string' && vars.SITE_LOGO) built('SITE_LOGO', vars.SITE_LOGO);

if (problems.length) {
  console.error('check-site: ' + label + ' would be deployed broken:');
  for (const problem of problems) console.error('  ' + problem);
  process.exit(1);
}
console.log('check-site: ' + label + ' names files the build has.');
