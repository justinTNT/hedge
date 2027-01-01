module Server.Worker

open Fable.Core
open Fable.Core.JsInterop
open Hedge.Workers
open Hedge.Router
open Server.Env

// Read-only archive: just the generated API routes + the generic admin. No
// OAuth, no guest/comment routes, no Open Graph rewriter (yet).
[<ExportDefault>]
let exports = Hedge.Site.createWorker {
    Routes = fun request env ctx ->
        Server.Routes.dispatch (Server.Composition.bind (env :?> Env)) request ctx
    Admin = Some (fun request env route ->
        Hedge.Admin.handleRequest Server.AdminConfig.adminConfig request (env :?> Env) route)
    OAuth = None
    // No guest identity/comments on this deployment (acquires no GUEST_SECRET requirement).
    GuestSession = None
    AllowGuestUploads = false
    Mounts = []
    BlobServing = { PrivatePrefixes = [] }
    Scheduled = None
}
