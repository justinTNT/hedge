module Server.ModuleServices

// C3 — the ndct (articles-only) variant of ModuleServices. Same module name + `dispatch`
// signature as ModuleServices.fs (justat: articles + blog), selected by HEDGE_SITE in
// Server.fsproj, so the shared Worker is site-agnostic. Blog is not composed on ndct, so no
// blog Services builder here (Blog.Services isn't compiled).

open Fable.Core
open Hedge.Workers
open Hedge.Router
open Hedge.GuestSession
open Server.Env

let private articles (env: Env) (request: WorkerRequest) : Articles.Services.Services =
    { DB = env.DB; Events = env.EVENTS; Author = Identity.Content.authorResolver env.DB
      Guest = Hedge.GuestSession.service (fun () -> Server.GuestConfig.deps env request)
      NewId = newId; Now = epochNow }

let dispatch (env: Env) (request: WorkerRequest) (ctx: ExecutionContext) : JS.Promise<WorkerResponse> option =
    Server.Routes.dispatch (Articles.Composition.bind (articles env request)) request ctx

/// Identity lifecycle HTTP (/api/auth/{identities,disconnect,revert,activate}), through the composed
/// IdentityHttp module's generated routes. Who may call each write, and how much they may send, is said
/// where the module binds its handlers (IdentityHttp.Composition), so nothing is guarded here. Every
/// other path is None: the framework's own /api/auth routes fall through untouched.
let identityHttp (env: Env) (request: WorkerRequest) (ctx: ExecutionContext) : JS.Promise<WorkerResponse> option =
    IdentityHttp.RouteContract.dispatch (IdentityHttp.Composition.bind (Server.Handlers.writeDeps env)) request ctx
