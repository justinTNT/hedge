# Hedge: Hamlet on Edge

F# full-stack on Cloudflare Workers. Shared types, shared codecs, one language
edge to edge — and a code generator that turns your domain model into the SQL
schema, JSON codecs, typed client API, router bindings, and a generic admin.

You author the model (`Domain.fs`, `Api.fs`) and the handlers; Gen writes the
plumbing. The same F# compiles to JS on both ends via Fable, so the wire contract
is a type, not a convention.

## Repository layout

This is a monorepo: one framework, many apps.

```
packages/
├── hedge/            # THE FRAMEWORK
│   ├── src/Hedge/    # Interface (the [<Table>] type system + wrapper types),
│   │                 #   Schema, Validate, Codec, Router, Workers, OAuth,
│   │                 #   Admin (schema-driven CRUD), EventHub/Events (WS)
│   ├── src/Admin/    # Generic admin client + admin.css baseline
│   ├── src/Gen/      # The code generator (its files listed in Gen.props) + Scaffold.fs
│   ├── src/Client/   # Shared client helpers: Api.fs (HTTP), GuestSession.fs
│   └── tools/        # check_sql.py (SQL-vs-schema drift checker)
├── modules/          # Composable content modules (shared across apps)
│   ├── blog/         #   comment-threaded items (darwin.news, justat /blog)
│   └── articles/     #   long-form posts (justat, ndct)
├── rich-text/        # Shared TipTap/ProseMirror rich-text editor + viewer
└── hedge-extension/  # Browser-extension publishing tooling

apps/                 # One dir per app; each composes the framework (+ modules)
├── microblog/        #   the GOLDEN MODEL — reference impl + test fixture
├── articles/         #   justat.at + ndct (articles, justat also mounts blog)
├── music/  basewatch/  archive/  pathname/
```

Each app is authored + generated + wiring:

```
apps/<app>/
├── src/Models/       # Domain.fs, Api.fs, Ws.fs          ← you author
├── src/Server/       # Handlers.fs, Composition.fs (authored) + generated/ (Db, AdminGen, RouteContract, Routes)
├── src/Codecs/       # generated/Codecs.fs
├── src/Client/       # App.fs (authored) + generated/ClientGen.fs
├── gen-modules.json  # which modules this app composes
├── schema.sql        # Gen-emitted composed schema
└── wrangler.toml  package.json  vite.config.js  index.html
```

## Start here

**microblog** is the golden model — the reference implementation the framework is
validated against. It composes modules (`apps/microblog/gen-modules.json` lists them), so
its model lives in one: to understand Hedge, read `packages/modules/blog/src/Models/Domain.fs`
(the model), then that module's `src/Server/Handlers.fs`, then run `npm run gen` in
`apps/microblog` and look at what appears under the `generated/` folders.

## Quick start

There is no root build; work inside an app directory.

```bash
dotnet tool restore          # once, at the repo root
cd apps/microblog
npm install

npm run dev                  # client + server + gen watchers (concurrently)
npm run gen                  # regenerate schema.sql + generated/ from the model
npm run migrate              # diff the model against a live D1 -> a migration
bash check-sql.sh            # verify hand-written SQL against the schema(s)
npm run deploy               # build + wrangler deploy (per-env: deploy:<env>)
```

Remote D1 migrations are never applied automatically — `migrate` writes the
migration for review; you apply it deliberately.

A migration discards nothing it was not asked to. A field renamed in the model looks,
from the database, exactly like one field deleted and another added, so `migrate`
writes nothing until it is told which:

```bash
npm run migrate -- --rename blog_items.owner_note=owner_comment   # the values stay, under the new name
npm run migrate -- --drop blog_items.legacy                       # the values go
```

It names the column and prints the options when it stops. (A renamed *type* is not
covered: the new table is created empty and the old one is left alone, untouched.)

## Modules & composition

A site is composed as `[identity] + one or more content modules`, listed in the
app's `gen-modules.json`. Gen prefixes each module's tables/routes (e.g. `blog_`,
`/api/blog`) so several modules coexist in one app and one D1. justat.at is the
worked example: `articles` at the root + a `blog` mounted at `/blog`, one deploy,
one database. See `notes/MODULES.md`.

On the client, a content module is a pure **hosted component** (feed/item/comments +
its hosted surface); the **host** owns the router, the one identity authority
(`Content.Identity`/`IdentityView`), the chrome, and the injected typed API client. A
host is either the multi-module **shell** (justat.at) or an app-level **single-module
host** (darwin.news, ndct). See `notes/UNIFIED-SHELL.md` §0.

## Deeper docs

- `notes/MONOREPO.md` — framework-vs-app boundary, the golden-model discipline
- `notes/MODULES.md` — module composition, the justat merge, mounting styles
- `notes/ROADMAP.md` — where this is going

## Stack

| Layer   | Library                | Purpose                              |
|---------|------------------------|--------------------------------------|
| Model   | Hedge.Interface + Gen  | `[<Table>]` types → schema/codecs/API |
| Shared  | Thoth.Json             | Type-safe JSON codecs (the contract) |
| Client  | Feliz + Elmish         | React with the F# Elm architecture   |
| Server  | Fable → Workers        | Edge functions over D1 / R2 / KV     |
| Build   | Fable + Vite           | F# → JS for both client and server   |

## Why Thoth + Fetch instead of Fable.Remoting?

Fable.Remoting's server needs the .NET CLR — it doesn't compile to JS. Workers
need pure Fable → JS on both ends, so Hedge uses Thoth codecs + fetch wrappers for
the same type-safe serialization without a runtime dependency. The wrapper cost is
small and now shared (`packages/hedge/src/Client/Api.fs`), and Gen writes the typed
API surface (`generated/ClientGen.fs`) on top of it: a `Client` record over an injected
transport, plus a `Requests` record (each endpoint's wire request, for caches and
offline outboxes). Codecs also gain an `Images` module collecting every `Image` a
response carries, when a surface has any. See `notes/HEDGE-offline.md`.
