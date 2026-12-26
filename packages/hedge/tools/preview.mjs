// Loopback only. Nothing persists after Ctrl-C.
import { localSite, previewManifest, previewPlan } from './local-site.mjs';
import { origin, startPlatform } from './local-platform.mjs';

const manifest = previewManifest(process.cwd());
const plan = previewPlan(manifest, process.argv[2]);
const withSite = localSite(process.cwd(), manifest);
const stop = new Promise(resolve => {
  process.once('SIGINT', resolve);
  process.once('SIGTERM', resolve);
});
const platform = await startPlatform(plan);
try {
  await withSite(platform.bindings, async () => {
    console.log('Hedge preview on plan ' + plan.id);
    for (const role of ['owner', 'member', 'anonymous']) console.log(origin + '/_hedge/' + role);
    await stop;
  });
} finally {
  await platform.close();
}
