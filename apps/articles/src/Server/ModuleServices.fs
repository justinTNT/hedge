module Server.ModuleServices

// C3 — adapts this app's Env into each composed content module's Services and composes their
// generated dispatches into one site dispatch. This is the DEFAULT (justat: articles + blog);
// ndct (articles-only) uses ModuleServices.ndct.fs. Both expose `dispatch` with the same
// signature, so the shared Worker stays site-agnostic (mirrors AttributionPolicy.fs / .ndct.fs).
// It is the one place that knows both the app's Env / Server.Identity and the modules' Services.

open Fable.Core
open Hedge.Workers
open Hedge.Router
open Hedge.GuestSession
open Server.Env

// The guest check each module gets is the identity module's, over this site's Services. Its signing
// policy is built only when a write asks, so a missing GUEST_SECRET fails only a comment write, not a
// feed read.
let private articles (env: Env) : Articles.Services.Services =
    { DB = env.DB; Events = env.EVENTS; Author = Identity.Content.authorResolver env.DB
      Guest = Identity.Services.guestService (Server.IdentityConfig.identity env); NewId = newId; Now = epochNow }

let private blog (env: Env) : Blog.Services.Services =
    // Justat keeps snapshot capture DISABLED (CaptureEnabled = false → POST /api/blog/snapshot
    // returns 404, no write; the /archive route is not mounted below).
    { DB = env.DB; Blobs = env.BLOBS; Events = env.EVENTS; AdminKey = env.ADMIN_KEY
      Author = Identity.Content.authorResolver env.DB; Guest = Identity.Services.guestService (Server.IdentityConfig.identity env)
      NewId = newId; Now = epochNow; CaptureEnabled = false
      // Blog's items are addressed under /blog here, and this host mounts nothing beside them.
      MountedNames = Set.empty }

/// Compose every composed content module's dispatch (articles + blog) over records bound from
/// `env`, in the order the generated site Routes expects (articles then blog).
let dispatch (env: Env) (request: WorkerRequest) (ctx: ExecutionContext) : JS.Promise<WorkerResponse> option =
    Server.Routes.dispatch (Articles.Composition.bind (articles env)) (Blog.Composition.bind (blog env)) request ctx

/// Identity lifecycle HTTP (/api/auth/{identities,disconnect,revert,activate}), through the composed
/// IdentityHttp module's generated routes. Who may call each write, and how much they may send, is said
/// where the module binds its handlers (IdentityHttp.Composition), so nothing is guarded here. Every
/// other path is None: the framework's own /api/auth routes fall through untouched.
let identityHttp (env: Env) (request: WorkerRequest) (ctx: ExecutionContext) : JS.Promise<WorkerResponse> option =
    IdentityHttp.RouteContract.dispatch (IdentityHttp.Composition.bind (Server.IdentityConfig.identity env)) request ctx
