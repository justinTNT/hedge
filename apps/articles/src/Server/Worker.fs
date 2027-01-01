module Server.Worker

open Fable.Core
open Fable.Core.JsInterop
open Hedge.Workers
open Hedge.Router
open Server.Env

[<ExportDefault>]
let exports = Hedge.Site.createWorker {
    Routes = fun request env ctx ->
        let e = env :?> Env
        // Identity lifecycle (/api/auth/{identities,disconnect,revert,activate}) — typed, generated dispatch
        // through the composed IdentityHttp module, which binds each write with its rule and limit. None (fall through)
        // for every other path, including the framework-owned /api/auth/* routes.
        match Server.ModuleServices.identityHttp e request ctx with
        | Some p -> Some p
        | None ->
        // C3: ModuleServices.dispatch binds each composed module's handler record from `env`
        // and composes their (Server.Env-free) dispatches — site-selected (justat vs ndct).
        match Server.ModuleServices.dispatch e request ctx with
        | Some p -> Some p
        | None -> Server.Meta.handleRequest request e
    Admin = Some (fun request env route ->
        Hedge.Admin.handleRequest Server.AdminConfig.adminConfig request (env :?> Env) route)
    // Sign-in and signed guest cookies are the identity module's, over this site's Services
    // (Server.IdentityConfig): the same value its routes and the content modules' guest checks are bound
    // from, so there is one policy for this app. The guest session is bound per request (its audience
    // is the host) and is independent of sign-in.
    OAuth = Some (fun env -> Identity.Services.oauth (Server.IdentityConfig.identity (env :?> Env)))
    GuestSession = Some (fun env request -> Identity.Services.guests (Server.IdentityConfig.identity (env :?> Env)) request)
    AllowGuestUploads = true
    // No path-mounts: the unified shell (Stage 2) hosts blog at /blog in-document, so
    // GET /blog[/*] falls through to the single-page-application asset fallback (the
    // shell's index.html — see wrangler.toml [assets] not_found_handling), which routes
    // blog in-SPA. /api/blog/* is still dispatched by Server.Routes above; live comments
    // ride the shared /api/events DO. Meta.fs reserves "blog" so it is never mistaken for
    // an article slug. (ndct composes no blog module, so /blog simply 404s→SPA there.)
    Mounts = []
    // C4: the default build composes blog (whose snapshot HTML uses "archive/"), so deny that
    // public prefix — even though capture is disabled here (no such keys written), it's the
    // correct policy. CP-D: this literal must equal Blog.Snapshots.privatePrefix. Unlike microblog
    // (which references it directly), this Worker is site-shared and ndct composes NO blog module,
    // so Blog.Snapshots isn't in scope in the ndct build — hence the literal, not the constant.
    BlobServing = { PrivatePrefixes = [ "archive/" ] }
    // No cron on articles (C6 alerts is idealist-only, on microblog).
    Scheduled = None
}
