import { defineConfig } from 'vite';
import { resolve } from 'path';

import { hedgeSite } from '../../packages/hedge/tools/platform-build.mjs';

// One build serves every site this app deploys. A site's title, logo, slug, stylesheet, features
// and base path are its wrangler vars (wrangler.toml), read by the Worker when a request arrives
// (Hedge.Site), so nothing about a site is decided here. The one thing still chosen at build
// time is code: HEDGE_SITE=idealist compiles the idealist variant, which has a page of its own.

export default defineConfig({
  plugins: [hedgeSite()],
  build: {
    outDir: '_site',
    rollupOptions: {
      input: {
        main: resolve(__dirname, 'index.html'),
        admin: resolve(__dirname, 'admin.html'),
        rhyming: resolve(__dirname, 'rhyming.html'),
        // The curator page is an idealist-only surface (its client consumes Alerts.ClientGen, compiled
        // only on idealist). Include it as a build input only there, so other tenants don't reference a
        // curator bundle that isn't built.
        ...(process.env.HEDGE_SITE === 'idealist' ? { curator: resolve(__dirname, 'curator.html') } : {})
      }
    }
  },
  publicDir: false,
  server: {
    port: 3030,
    host: true,
    allowedHosts: true,
    watch: {
      ignored: ['!**/dist/**']
    },
    proxy: {
      '/api': {
        target: 'http://localhost:8787',
        changeOrigin: true,
        ws: true
      },
      '/blobs': {
        target: 'http://localhost:8787',
        changeOrigin: true
      }
    }
  }
});
