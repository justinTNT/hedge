# Microblog styles

Each Microblog site is styled by **one** tenant stylesheet — its own visual
choices — on top of the shared base. One build serves every site, so the build
carries every tenant file; a site's pages link only its own, the one its
`SITE_STYLESHEET` var names (`wrangler.toml`), added by the Worker after the
shared styles when it serves the page.

## Layout

```
styles/
  README.md          this file
  base.css           shared layout + presentation defaults (public site)
  admin.css          admin.html's own dependency set (framework admin + chrome + app admin)
  tenants/
    darwinnews.css   darwin.news       (the shared default look — intentionally near-empty)
    usbase.css       usba.se
    mtmuse.css       mtmu.se
    wtfail.css       wt.fail
    idealist.css     id-ea.li/st
    ntaidc.css       nt-ai-dc.info
    nonukes.css      archive.ntne.ws
```

- **base.css** owns everything shared by the public site: reset, feed, extract
  cards, day dividers, comments, tags, avatars, nav/login, mobile. It also
  `@import`s the shared identity control CSS from the library
  (`packages/content-client/identity.css`) — do not copy that file. A
  deployment with **no** tenant selected renders on base.css alone.
- **admin.css** is `admin.html`'s complete, self-contained set: the framework
  admin stylesheet (`@import`ed from the library), the small shared chrome the
  admin markup uses, and Microblog's `.admin-*` rules. It never loads a tenant
  stylesheet or a tenant font.
- **tenants/`<slug>`.css** owns only that deployment's typography, colours,
  branding, and deliberate overrides. Tenant-specific font imports live here
  too (only usbase + mtmuse pull Google Fonts). Everything is scoped under
  `body.tenant-<slug>` so it can only affect its own site.

## Selection

A site is a wrangler environment, and two of its vars select its styling:

| var               | does                                                        |
| ----------------- | ----------------------------------------------------------- |
| `SITE_SLUG`       | stamps `tenant-<slug>` on the public `<body>`               |
| `SITE_STYLESHEET` | names the tenant file, e.g. `/styles/tenants/usbase.css`    |

A site with no `SITE_STYLESHEET` renders on base.css alone. One that names a
file the build does not have is stopped before it is deployed: every `deploy*`
script runs `npm run check:site`.

Adding a tenant = drop a `tenants/<slug>.css` file and name it in that site's
vars. No Vite edit, no base edit, no other tenant edit. A new theme does not
itself provision a deployment (that's the wrangler env + DB).

## Commands (run from `apps/microblog`)

```sh
npm run dev                          # dev as darwin.news (the top-level vars)
CLOUDFLARE_ENV=usbase npm run dev    # dev as usba.se: its theme, title, logo and features
npm run build                        # the one build, for every site
```

`CLOUDFLARE_ENV` is wrangler's own variable, so Vite's dev server and the
`wrangler dev` beside it are the same site. Switching it requires
**restarting** the dev server (it's read at startup). Editing the site's tenant
file (or base.css) hot-reloads normally.

## Override order & cascade

Vite bundles `base.css`; the site's `tenants/<slug>.css` is a separate file,
linked after it, so tenant rules come after base and win. Tenant selectors are
`body.tenant-<slug> …`, which
also out-specify the base `.class` rules, so appearance does not depend on load
order for those. The one equal-specificity area is the dormant `html.dark …`
block in base.css: Microblog does not toggle `html.dark` today, but if it ever
does, the tenant theme (loaded last) wins — the intended precedence.

Do **not** move the intentionally per-deployment content look (extract cards,
day dividers, the red default) out of base into a "shared" abstraction beyond
what's here — tenants differ by design (darwin's red cards vs mtmuse's slate).

## Customising a tenant

See [notes/CSS-CUSTOMISATION.md](../../../notes/CSS-CUSTOMISATION.md) — the
authoritative guide to the semantic tokens (`--font-body`, `--font-head`,
`--accent`) and the stable selector hooks. Blog content lives under the
`.blog-content` root and is owned by `packages/modules/blog/blog.css`.
