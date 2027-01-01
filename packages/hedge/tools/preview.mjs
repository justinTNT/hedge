// Loopback only. Nothing persists after Ctrl-C.
import { randomBytes } from 'node:crypto';
import { localSite, previewAdmission, previewManifest, previewPlan } from './local-site.mjs';
import { origin, startPlatform } from './local-platform.mjs';

const manifest = previewManifest(process.cwd());
const plan = previewPlan(manifest, process.argv[2]);
const admission = previewAdmission(manifest, process.argv[3]);
const withSite = localSite(process.cwd(), manifest);
const stop = new Promise(resolve => {
  process.once('SIGINT', resolve);
  process.once('SIGTERM', resolve);
});
const platform = await startPlatform(plan, admission);
try {
  const visitors = admission === 'app-own' ? {
    GUEST_SECRET: randomBytes(32).toString('hex'),
    OAUTH_SECRET: randomBytes(32).toString('hex'),
    EMAIL_PROVIDER: 'stub',
  } : {};
  await withSite({ ...platform.bindings, ...visitors }, async () => {
    console.log('Hedge preview on plan ' + plan.id);
    console.log('Admission: ' + admission);
    const roles = admission === 'app-matched' ? ['owner', 'signed-in', 'anonymous'] : ['owner', 'anonymous'];
    for (const role of roles) console.log(origin + '/_hedge/' + role);
    await stop;
  });
} finally {
  await platform.close();
}
