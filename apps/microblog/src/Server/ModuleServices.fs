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
open Content.Server.Author
open Server.Env

/// Build the author resolver from the app's Server.Identity: ensure the guest + anonymous
/// identity exist (one batch), then return the active (claimed) identity or the anon fallback —
/// exactly the flow the module used to run inline against Identity.Server.
let private authorResolver (db: D1Database) : AuthorResolver =
    { ResolveAuthor = fun (req: AuthorRequest) ->
        promise {
            let! _ =
                db.batch([|
                    Identity.Server.ensureGuestStmt db req.GuestId req.Now
                    Identity.Server.ensureAnonymousStmt db req.FallbackIdentityId req.GuestId req.AuthorName req.Now
                |])
            let! active = Identity.Server.activeFor db req.GuestId
            return
                { IdentityId = active |> Option.map (fun i -> i.Id) |> Option.defaultValue req.FallbackIdentityId
                  Picture = active |> Option.map (fun i -> i.Picture) |> Option.defaultValue "" }
        } }

/// The blog module's Services, adapted from this app's Env + request (the request supplies the
/// guest-session audience; the guest service is deferred so it costs nothing on a read).
let blog (env: Env) (request: WorkerRequest) : Blog.Services.Services =
    { DB = env.DB
      Blobs = env.BLOBS
      Events = env.EVENTS
      AdminKey = env.ADMIN_KEY
      Author = authorResolver env.DB
      // Bearer-first (Capacitor POC), else the signed cookie. A web request carries no bearer, so this
      // is identical to the cookie-only service; a native client's Authorization: Bearer resolves here.
      Guest = Hedge.MobileSession.service (Server.GuestConfig.mobileDeps env) (fun () -> Server.GuestConfig.deps env request)
      NewId = newId
      Now = epochNow
      CaptureEnabled = true }

/// The site dispatch (blog only) — moved here from Worker.fs so the Worker stays site-agnostic.
let dispatch (env: Env) (request: WorkerRequest) (ctx: ExecutionContext) : JS.Promise<WorkerResponse> option =
    Server.Routes.dispatch (Blog.Composition.bind (blog env request)) request ctx

/// Identity lifecycle HTTP (/api/auth/{identities,disconnect,revert,activate}), through the composed
/// IdentityHttp module's generated routes. Who may call each write, and how much they may send, is said
/// where the module binds its handlers (IdentityHttp.Composition), so nothing is guarded here. Every
/// other path is None: the framework's own /api/auth routes fall through untouched.
let identityHttp (env: Env) (request: WorkerRequest) (ctx: ExecutionContext) : JS.Promise<WorkerResponse> option =
    IdentityHttp.RouteContract.dispatch (IdentityHttp.Composition.bind (Server.Handlers.writeDeps env)) request ctx

/// The most a code exchange may carry: a one-time code and its verifier.
let [<Literal>] private mobileBodyCap = 24000

/// Mobile bearer-session HTTP (/api/mobile/{bootstrap,me,exchange,signout}) through the composed
/// MobileHttp module's generated routes. The browser-OAuth /api/mobile/return redirect and the
/// /api/mobile/blobs multipart upload stay hand-wired in Worker.fs. Every other path is None. The handler
/// bodies are this app's (Server.Handlers.mobile* close over Server.GuestConfig / Server.AttributionPolicy /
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
