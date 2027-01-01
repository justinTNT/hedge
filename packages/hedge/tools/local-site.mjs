// Disposable workerd host. Use the app’s own toolchain, schema and asset config.
import { existsSync, readFileSync } from 'node:fs';
import { createRequire } from 'node:module';
import { resolve } from 'node:path';
import { isDeepStrictEqual } from 'node:util';

export function previewManifest(app) {
  const file = resolve(app, 'dist/manifest.json');
  try {
    const manifest = JSON.parse(readFileSync(file, 'utf8'));
    if (Array.isArray(manifest?.plans)) return manifest;
  } catch {
    // Missing and unreadable artifacts have the same fix.
  }
  throw new Error('Missing or invalid dist/manifest.json. Run npm run build with Hedge.Platform.createWorker.');
}

export function previewPlan({ plans }, id) {
  const plan = id ? plans.find(p => p.id === id) : plans.at(-1);
  if (!plan) throw new Error('Choose a declared plan from ' + plans.map(p => p.id).join(', '));
  return plan;
}

export function previewAdmission({ admission }, choice = admission[0]) {
  if (!admission.includes(choice)) throw new Error('Choose a declared admission setting from ' + admission.join(', '));
  return choice;
}

// Only the local preview wrapper answers this probe. The actual entry module
// (including any Worker-only imports) runs in workerd, never in the build.
const probe = 'https://hedge.invalid/__manifest';
function previewEntry(main, app) {
  const entry = JSON.stringify(resolve(app, main));
  return { stdin: { resolveDir: app, contents: `
    import worker from ${entry};
    export * from ${entry};
    export default {
      ...worker,
      fetch(request, env, ctx) {
        if (request.url === '${probe}') return Response.json(worker.manifest ?? null);
        return worker.fetch(request, env, ctx);
      },
    };
  ` } };
}

export function localSite(app, manifest, handleStructuredLogs) {
  const require = createRequire(resolve(app, 'package.json'));
  const { Miniflare, convertV4MiniflareOptions } = require('miniflare');
  const { buildSync } = require('esbuild');
  const { unstable_getMiniflareWorkerOptions, unstable_splitSqlQuery } = require('wrangler');

  // esbuild supplies a single ESM script. Wrangler's module discovery rules
  // apply to unbundled sources and cannot be converted for this script.
  const { workerOptions, main, define, externalWorkers } =
    unstable_getMiniflareWorkerOptions(resolve(app, 'wrangler.toml'));
  if (externalWorkers.length) throw new Error('Preview supports a single local Worker.');
  delete workerOptions.modulesRules;
  const bundle = buildSync({
    ...(manifest ? previewEntry(main, app) : { entryPoints: [main] }),
    absWorkingDir: app, bundle: true, write: false, format: 'esm',
    define, external: ['node:*', 'cloudflare:*'],
  });

  async function withSite(bindings, run) {
    const mf = new Miniflare(convertV4MiniflareOptions({
      host: '127.0.0.1', port: 8796, cf: false, telemetry: { enabled: false },
      ...workerOptions, handleStructuredLogs, modules: true, script: bundle.outputFiles[0].text,
      bindings: { ...workerOptions.bindings, ...bindings },
    }));
    try {
      await mf.ready;
      if (manifest) {
        const response = await mf.dispatchFetch(probe);
        if (!response.ok || !isDeepStrictEqual(await response.json(), manifest)) {
          throw new Error('dist/manifest.json differs from the Worker manifest. Check Worker.fs uses PlatformConfig.platform and rebuild.');
        }
      }
      // Hedge generates one schema for the app's primary DB. Other bindings
      // start empty, just like a new local Wrangler session.
      const schema = resolve(app, 'schema.sql');
      if (workerOptions.d1Databases?.DB && existsSync(schema)) {
        const db = await mf.getD1Database('DB');
        for (const sql of unstable_splitSqlQuery(readFileSync(schema, 'utf8'))) {
          await db.prepare(sql).run();
        }
      }
      await run();
    } finally {
      await mf.dispose();
    }
  }
  return withSite;
}
