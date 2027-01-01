module Server.Worker

open Fable.Core
open Fable.Core.JsInterop
open Hedge.Workers
open Hedge.Router
open Server.Env

[<ExportDefault>]
let exports = createWorker {
    Routes = fun request env ctx ->
        let e = env :?> Env
        // Identity lifecycle (/api/auth/{identities,disconnect,revert,activate}) first; None falls through
        // for every other path, including the framework-owned /api/auth/* routes.
        match Server.ModuleServices.identityHttp e request ctx with
        | Some p -> Some p
        | None -> Server.ModuleServices.dispatch e request ctx
    Admin = Some (fun request env route ->
        Hedge.Admin.handleRequest Server.AdminConfig.adminConfig request (env :?> Env) route)
    // Sign-in and signed guest cookies are the identity module's, over this site's Services
    // (Server.IdentityConfig): the same value its routes and the content modules' guest checks are bound
    // from, so there is one policy for this app. The guest session is bound per request (its audience
    // is the host) and is independent of sign-in.
    OAuth = Some (fun env -> Identity.Services.oauth (Server.IdentityConfig.identity (env :?> Env)))
    GuestSession = Some (fun env request -> Identity.Services.guests (Server.IdentityConfig.identity (env :?> Env)) request)
    // Personal entries may carry images: the guest-gated, raster-only, size-capped /api/blobs/guest.
    AllowGuestUploads = true
    Mounts = []
    BlobServing = { PrivatePrefixes = [] }
    Scheduled = None
}
