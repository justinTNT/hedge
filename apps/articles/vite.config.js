import { defineConfig } from 'vite';
import { resolve } from 'path';

import { hedgeSite } from '../../packages/hedge/tools/platform-build.mjs';

// What a composition decides. HEDGE_SITE picks the F# files a site compiles (ndct composes no
// blog), so a composition is a build of its own: which client starts, and whether the blog
// mount's styles are bundled. A site's settings (title, slug, stylesheet, logo, locale) are not
// build inputs: the Worker reads them from the site's vars when a request arrives (Hedge.Site).
const composesBlog = process.env.HEDGE_SITE !== 'ndct';

function composition() {
  return {
    name: 'articles-composition',
    transformIndexHtml: {
      order: 'pre',
      handler(html) {
        return html
          .replace('__CLIENT_MAIN__', composesBlog ? 'Shell/Main.js' : 'Articles/Main.js')
          .replace('__BLOG_STYLES__', composesBlog ? '<link rel="stylesheet" href="./styles/blog-mount.css">' : '');
      },
    },
  };
}

export default defineConfig({
  plugins: [composition(), hedgeSite()],
  build: {
    outDir: '_site',
    rollupOptions: {
      // The unified shell (Stage 2) hosts blog in-document, so there is no separate
      // blog bundle — index.html (shell) + admin.html are the only entries.
      input: {
        main: resolve(__dirname, 'index.html'),
        admin: resolve(__dirname, 'admin.html')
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
