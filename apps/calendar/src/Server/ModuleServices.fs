module Server.ModuleServices

// The one place that knows BOTH this app's Env / identity layer AND the calendar module's Services:
// it adapts the environment into the module's capabilities, composes the site dispatch, and dispatches
// the identity lifecycle HTTP through the composed IdentityHttp module. The module itself stays
// ignorant of the app.

open Fable.Core
open Hedge.Workers
open Hedge.Router
open Server.Env

/// The calendar module's viewer resolver: the shared Content.Server.Viewer contract over this app's
/// guest-write authorizer and the identity module's signed-in lookup (a live guest whose ACTIVE
/// identity is a provider account, not the anonymous fallback). No cookie → guest before the signing
/// policy is bound, so a public read works on a deployment that has not configured GUEST_SECRET yet.
let private viewer (env: Env) : Content.Server.Viewer.ViewerResolver =
    if env.Instance.Admission = Some Hedge.Manifest.OwnerOnly then Content.Server.Viewer.guestOnly
    else Identity.Content.viewer (Identity.Services.require (Server.IdentityConfig.identity env)) env.DB

/// The calendar module's Services, adapted from this app's Env.
let calendar (env: Env) : Calendar.Services.Services =
    { DB = env.DB
      Viewer = viewer env
      Facets = Models.Site.calendarFacets
      Derived = Calendar.Services.noDerived
      NewId = newId
      Now = epochNow }

/// The site dispatch: the composed calendar module over Services bound from `env`. Who may write
/// an entry, and how much one may carry, is said where the module binds its handlers
/// (Calendar.Composition), so none of the module's paths is guarded here. On a site whose admission
/// is owner-only the viewer is always a guest (`viewer` above), so that rule refuses every write.
///
/// The one route answered here is the framework's guest upload, which this app turns on per site:
/// images in entries are the site feature "entryImages".
let dispatch (env: Env) (request: WorkerRequest) (ctx: ExecutionContext) : JS.Promise<WorkerResponse> option =
    match parseRoute request with
    | POST "/api/blobs/guest" ->
        Some (Hedge.Platform.requireFeature "entryImages" env.Instance (fun () ->
            guestUpload (Identity.Services.require (Server.IdentityConfig.identity env)) env.BLOBS request))
    | _ -> Server.Routes.dispatch (Calendar.Composition.bind (calendar env)) request ctx

/// Identity lifecycle HTTP (/api/auth/{identities,disconnect,revert,activate}), through the composed
/// IdentityHttp module's generated routes. Who may call each write, and how much they may send, is said
/// where the module binds its handlers (IdentityHttp.Composition), so nothing is guarded here. Every
/// other path is None: the framework's own /api/auth routes fall through untouched.
let identityHttp (env: Env) (request: WorkerRequest) (ctx: ExecutionContext) : JS.Promise<WorkerResponse> option =
    IdentityHttp.RouteContract.dispatch (IdentityHttp.Composition.bind (Server.IdentityConfig.identity env)) request ctx
