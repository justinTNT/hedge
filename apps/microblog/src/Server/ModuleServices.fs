module Server.ModuleServices

// C3 — the single place that adapts this app's environment into each content module's Services,
// and (C6) composes the site dispatch + cron. It is the only server file that knows BOTH the app's
// Env / Server.Identity AND a module's Services type, so the module itself stays ignorant of the
// app. This is the DEFAULT (blog-only) variant — every microblog tenant except idealist;
// ModuleServices.idealist.fs is the blog+alerts superset. Both expose `blog`/`dispatch`/`scheduled`
// so Worker.fs is site-agnostic (selected by HEDGE_SITE in Server.fsproj).

open Fable.Core
open Hedge.Workers
open Hedge.Router
open Hedge.GuestSession
open Server.Env

/// The blog module's Services, adapted from this app's Env. The guest check's signing policy is built
/// only when a write asks, so a read never fails for want of a secret. `mounted` is the names of the
/// pages this site mounts beside the items, which the Worker knows. The request is taken only so
/// this has the idealist variant's shape (which the site-agnostic Worker calls); the guest check reads
/// the request it is given.
let blog (mounted: Set<string>) (env: Env) (_request: WorkerRequest) : Blog.Services.Services =
    { DB = env.DB
      Blobs = env.BLOBS
      Events = env.EVENTS
      AdminKey = env.ADMIN_KEY
      Author = Identity.Content.authorResolver env.DB
      // This site's write rule (Server.IdentityConfig): the native app's bearer first, else the signed
      // cookie. A web request carries no bearer, so for it this is the cookie alone.
      Guest = Identity.Services.guestService (Server.IdentityConfig.identity env)
      NewId = newId
      Now = epochNow
      CaptureEnabled = true
      MountedNames = mounted }

/// The site dispatch (blog only) — moved here from Worker.fs so the Worker stays site-agnostic.
let dispatch (mounted: Set<string>) (env: Env) (request: WorkerRequest) (ctx: ExecutionContext) : JS.Promise<WorkerResponse> option =
    Server.Routes.dispatch (Blog.Composition.bind (blog mounted env request)) request ctx

/// Identity lifecycle HTTP (/api/auth/{identities,disconnect,revert,activate}), through the composed
/// IdentityHttp module's generated routes. Who may call each write, and how much they may send, is said
/// where the module binds its handlers (IdentityHttp.Composition), so nothing is guarded here. Every
/// other path is None: the framework's own /api/auth routes fall through untouched.
let identityHttp (env: Env) (request: WorkerRequest) (ctx: ExecutionContext) : JS.Promise<WorkerResponse> option =
    IdentityHttp.RouteContract.dispatch (IdentityHttp.Composition.bind (Server.IdentityConfig.identity env)) request ctx

/// The most a code exchange may carry: a one-time code and its verifier.
let [<Literal>] private mobileBodyCap = 24000

/// Mobile bearer-session HTTP (/api/mobile/{bootstrap,me,exchange,signout}) through the composed
/// MobileHttp module's generated routes. The browser-OAuth /api/mobile/return redirect and the
/// /api/mobile/blobs multipart upload stay hand-wired in Worker.fs. Every other path is None. The handler
/// bodies are this app's (Server.Handlers.mobile* close over Server.IdentityConfig / Server.AttributionPolicy /
/// Identity.Mobile), so the generated Handlers record is bound here rather than by a module-side Composition.
///
/// bootstrap and signout carry no body and me is a GET, so nothing is read for them. exchange carries one:
/// anyone may send it, up to `mobileBodyCap`, because what proves the caller is in the body itself (the
/// one-time code and its PKCE verifier), which the handler checks once it is decoded. The old bearer, if
/// sent, only names the anonymous content to merge.
let mobileHttp (env: Env) (request: WorkerRequest) (ctx: ExecutionContext) : JS.Promise<WorkerResponse> option =
    let handlers : MobileHttp.RouteContract.Handlers =
        { bootstrap = fun () _req _ctx -> Server.Handlers.mobileBootstrap env
          me = fun () req _ctx -> Server.Handlers.mobileMe req env
          exchange =
            Hedge.Access.bind Hedge.Access.anyone mobileBodyCap (fun () r req _ctx ->
                Server.Handlers.mobileExchange r.code r.verifier req env)
          signout = fun () req _ctx -> Server.Handlers.mobileSignout req env }
    MobileHttp.RouteContract.dispatch handlers request ctx

/// No cron on the default microblog tenants (idealist runs the alerts cron — see the .idealist variant).
let scheduled : (ScheduledController -> obj -> ExecutionContext -> JS.Promise<unit>) option = None

/// Pages of this site's own beyond the ones every site has: none.
let mounts : Mount list = []
