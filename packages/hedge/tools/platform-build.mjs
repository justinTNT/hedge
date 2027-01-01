import { existsSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { createRequire } from 'node:module';
import { join } from 'node:path';
import { bootstrap, defaults, mount, siteFeatures, stylesheet } from '../lib/tenant.mjs';

// The stock Gen/Scaffold.fs hash-to-localStorage bootstrap is for owner-key sites only.
const keyScript = /<script data-hedge-owner-key>[\s\S]*?<\/script>/g;
const escapeHtml = value => value.replaceAll('&', '&amp;').replaceAll('<', '&lt;')
  .replaceAll('>', '&gt;').replaceAll('"', '&quot;');

// Inspect the exported call, never execute the Worker or its imports in Node.
// Fable inlines Platform.createWorker's member check, leaving Platform.build.
// Only a known ordinary constructor may silently omit the manifest.
function joined(body) {
  const imports = new Map();
  const values = new Map();
  let entry;
  for (const node of body) {
    if (node.type === 'ImportDeclaration') {
      for (const spec of node.specifiers) {
        if (spec.type === 'ImportSpecifier') {
          imports.set(spec.local.name, node.source.value + '#' + spec.imported.name);
        }
      }
    }
    const decl = node.type === 'ExportNamedDeclaration' ? node.declaration : node;
    if (decl?.type === 'VariableDeclaration' && decl.kind === 'const') {
      for (const item of decl.declarations) values.set(item.id.name, item.init);
    }
    if (node.type === 'ExportDefaultDeclaration') entry = node.declaration;
  }
  const call = entry?.type === 'Identifier' ? values.get(entry.name) : entry;
  const ctor = call?.type === 'CallExpression' && imports.get(call.callee.name);
  if (/\/Hedge\/(Site|Router)\.js#createWorker$/.test(ctor)) return false;
  if (!ctor || !ctor.endsWith('/Hedge/Platform.js#build')) {
    throw new Error('Cannot determine manifest for src/Server/Worker.fs. Export a direct call to Hedge.Platform.createWorker or Hedge.Site.createWorker.');
  }
  if (imports.get(call.arguments[0]?.name) !== './PlatformConfig.js#platform') {
    throw new Error('In src/Server/Worker.fs pass PlatformConfig.platform directly to Hedge.Platform.createWorker so the manifest agrees with the Worker.');
  }
  return true;
}

async function readDeclaration(root, parse) {
  const worker = join(root, 'dist/server/Worker.js');
  if (!existsSync(worker)) {
    // An ordinary site can be bundled before its server.
    if (!existsSync(join(root, 'dist/server/PlatformConfig.js'))) return;
    throw new Error('Missing dist/server/Worker.js. Run npm run build before building the site.');
  }
  if (!joined(parse(readFileSync(worker, 'utf8')).body)) return;

  const { buildSync } = createRequire(join(root, 'package.json'))('esbuild');
  const result = buildSync({
    stdin: {
      resolveDir: join(root, 'dist/server'),
      contents: `
        import { platform } from './PlatformConfig.js';
        import { compile } from './packages/hedge/src/Hedge/Manifest.js';
        import { previewFeatures } from './packages/hedge/src/Hedge/Instance.js';
        const { manifest, plans } = compile(platform);
        export default { manifest, features: env => previewFeatures(platform, plans, env) };
      `,
    },
    bundle: true, write: false, format: 'esm', logLevel: 'silent',
  });
  const url = 'data:text/javascript;base64,' + Buffer.from(result.outputFiles[0].contents).toString('base64');
  const declaration = (await import(/* @vite-ignore */ url)).default;
  if (!declaration?.manifest) throw new Error('PlatformConfig.platform produced no manifest.');
  return declaration;
}

// A site's settings reach its pages when the Worker serves them (lib/tenant.mjs). Two places have
// no Worker in front of the page, and there the same settings are written into the HTML instead:
// Vite's dev server, and a build made with HEDGE_BAKE=1 for a shell that is bundled into a phone
// app. They are the settings the Worker would have had: the package's defaults, under the site's
// wrangler vars, under whatever the environment names.
const baked = process.env.HEDGE_BAKE === '1';

// The site's vars as wrangler reads them from the app's wrangler.toml: the top-level ones, or
// those of the environment CLOUDFLARE_ENV names (the variable `wrangler dev` itself goes by, so
// the dev server and the Worker beside it are the same site). Wrangler does the reading.
function siteVars(root) {
  if (!existsSync(join(root, 'wrangler.toml'))) return {};
  const { unstable_readConfig } = createRequire(join(root, 'package.json'))('wrangler');
  const { vars } = unstable_readConfig({ config: join(root, 'wrangler.toml') }, { hideWarnings: true });
  return Object.fromEntries(Object.entries(vars ?? {}).filter(([, value]) => typeof value === 'string'));
}

export function hedgeSite() {
  let root, settings, parse;
  return [{
    name: 'hedge-platform',
    configResolved(config) {
      root = config.root;
      if (config.command === 'build' && !baked) return;
      const pkg = JSON.parse(readFileSync(join(root, 'package.json'), 'utf8'));
      settings = { ...defaults(pkg), ...siteVars(root) };
    },
    buildStart() {
      parse = source => this.parse(source);
    },
    transformIndexHtml: {
      order: 'pre',
      handler(html) {
        // Vite applies its own base to root-relative links after this hook.
        return html.replaceAll('__BASE__', '');
      },
    },
    async writeBundle() {
      const file = join(root, 'dist/manifest.json');
      rmSync(file, { force: true });
      try {
        const manifest = (await readDeclaration(root, parse))?.manifest;
        if (manifest) writeFileSync(file, JSON.stringify(manifest, null, 2) + '\n');
      } catch (error) {
        this.error('Cannot build dist/manifest.json from PlatformConfig.fs. ' + error.message);
      }
    },
  }, {
    name: 'hedge-dev-settings',
    apply: (_, { command }) => command === 'serve' || baked,
    config({ server, root: at }, { command }) {
      if (command !== 'serve') return;
      const base = mount(process.env.BASE_PATH ?? siteVars(at ?? process.cwd()).BASE_PATH);
      if (!base) return;
      // Vite matches proxies before it removes the development base.
      const proxy = {};
      for (const [path, target] of Object.entries(server?.proxy ?? {})) {
        if (!path.startsWith('/')) continue;
        const options = typeof target === 'string' ? { target, changeOrigin: true } : target;
        proxy[base + path] = { ...options, rewrite(url) {
          const local = url.slice(base.length);
          return options.rewrite ? options.rewrite(local) : local;
        } };
      }
      return { base: base + '/', server: { proxy } };
    },
    // Inject after Vite's own HTML substitutions. Settings are data, never templates.
    async transformIndexHtml(html, ctx) {
      const env = { ...settings, ...process.env };
      const declaration = 'SAASAAS_INSTANCE_ID' in env && await readDeclaration(root, parse);
      const managed = Boolean(declaration);
      const features = declaration ? declaration.features(env) : siteFeatures(env);
      // The same three kinds of page as the Worker's render: the two shells are dressed, and any
      // other HTML file is the app's own page and is only handed the settings.
      const admin = ctx.filename.endsWith('admin.html');
      const site = ctx.filename.endsWith('index.html');
      if (admin && managed) html = html.replace(keyScript, '');
      if (site && env.SITE_SLUG) {
        html = html.replace('<body>', () => '<body class="tenant-' + escapeHtml(env.SITE_SLUG) + '">');
      }
      const sheet = site ? stylesheet(env.SITE_STYLESHEET) : '';
      if (sheet) {
        html = html.replace('</head>', () => '<link rel="stylesheet" href="' + mount(env.BASE_PATH) + sheet + '"></head>');
      }
      if (admin || site) {
        html = html.replace(/<title>[^<]*<\/title>/, () => '<title>' + escapeHtml(admin ? env.ADMIN_TITLE : env.SITE_TITLE) + '</title>');
      }
      return html.replace('<head>', () => '<head>' + bootstrap(env, features, managed));
    },
  }];
}
