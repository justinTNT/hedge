# Articles styles

Each Articles site is styled by **one** tenant stylesheet — its own visual
choices — on top of the shared base. A build carries every tenant file; a
site's pages link only its own, the one its `SITE_STYLESHEET` var names
(`wrangler.toml`), added by the Worker after the shared styles when it serves
the page. Mirrors `apps/microblog/styles/`.

## Two independent axes

- **`HEDGE_SITE`** selects *composition* + client entry: default/justat boots
  the unified shell (articles + blog in one document); `ndct` boots the articles
  standalone entry (no blog). It does **not** pick a theme.
- **The site's vars** select *presentation* (`SITE_SLUG`, `SITE_STYLESHEET`: this
  base + one tenant file). They do **not** change which modules are composed.

They're orthogonal: a site with no stylesheet named never silently borrows a theme
from the composition, and choosing a theme never changes the modules. The first is
a build input (a build per composition); the second is read when a request arrives.

## Layout

```
styles/
  README.md
  base.css           shared layout + presentation defaults (public site)
  admin.css          admin.html's set (just the framework admin sheet, bundled)
  tenants/
    justat.css       justat.at        (wood-frame two-column; system fonts)
    ndct.css         nowdochemtrails.net (Massively hero; Merriweather/Source Sans)
```

- **base.css** owns the shared public-site defaults and `@import`s the library
  identity + comments component CSS (single source — no copies).
- **admin.css** is `admin.html`'s complete set — the framework admin stylesheet,
  `@import`ed from the library. No tenant stylesheet or font ever enters it.
- **tenants/`<slug>`.css** owns only that deployment's typography, colours,
  branding, textures, and deliberate overrides, all under `body.tenant-<slug>`.
  Tenant-specific font imports live here (only ndct pulls Google Fonts; justat is
  system-font). Tenant image textures stay in `public/justat/` + `public/ndct/`
  and are referenced by absolute `url(/public/…)`.

## Selection

A site is a wrangler environment, and two of its vars select its styling:

| var               | does                                                        |
| ----------------- | ----------------------------------------------------------- |
| `SITE_SLUG`       | stamps `tenant-<slug>` on the public `<body>`               |
| `SITE_STYLESHEET` | names the tenant file, e.g. `/styles/tenants/justat.css`    |

A site with no `SITE_STYLESHEET` renders on base.css alone. One that names a
file the build does not have is stopped before it is deployed: `deploy:justat`
and `deploy:ndct` run `npm run check:site`.

Adding a tenant = drop a `tenants/<slug>.css` file and name it in that site's
vars. No Vite edit, no base edit, no other tenant edit.

## Commands (from `apps/articles`)

```sh
CLOUDFLARE_ENV=justat HEDGE_SITE=justat npm run dev   # shell, as justat.at: its theme, title and features
CLOUDFLARE_ENV=ndct   HEDGE_SITE=ndct   npm run dev   # ndct standalone, as nowdochemtrails.net
npm run dev                                           # shell, shared-only (the top-level vars name no site)
```

`CLOUDFLARE_ENV` is wrangler's own variable, so Vite's dev server and the
`wrangler dev` beside it are the same site. Switching it (or `HEDGE_SITE`)
requires restarting the dev server. Editing the site's tenant file (or base.css)
hot-reloads normally.

## Override order & cascade

Vite bundles `base.css` (and the blog mount's styles where the blog is composed);
the site's `tenants/<slug>.css` is a separate file, linked after it, so tenant
rules come after base and win. Tenant rules (`body.tenant-<slug> …`) also
out-specify the base `.class` rules, so appearance doesn't depend on load order. Comment presentation comes from the
shared `comments.css` (via base) + articles' own `.comment-*` in base + tenant
colour tweaks.

## Customising a tenant

See [notes/CSS-CUSTOMISATION.md](../../../notes/CSS-CUSTOMISATION.md) — the
authoritative guide to the semantic tokens (`--font-body`, `--font-head`,
`--accent`) and the stable selector hooks. Articles content lives under the
`.article-content` root and is owned by `packages/modules/articles/articles.css`;
the blog mount (justat) renders under `.blog-content` from the blog module.
