module Server.Worker

open Fable.Core
open Hedge.Workers
open Hedge.Router
open Server.Env

[<ExportDefault>]
let exports = Hedge.Site.createWorker {
    Routes = fun request env ctx ->
        Server.Routes.dispatch (Server.Composition.bind (env :?> Env)) request ctx
    Admin = Some (fun request env route ->
        Hedge.Admin.handleRequest Server.AdminConfig.adminConfig request (env :?> Env) route)
    OAuth = None
    // No guest identity/comments by default. An app that adds guest commenting or uploads binds a
    // GUEST_SECRET and gives the policy here: Identity.Services.guests once it composes the identity
    // module, or Hedge.GuestSession.depsFor (Hedge.GuestSession.fromEnv env) Hedge.GuestSession.noLegacy.
    GuestSession = None
    AllowGuestUploads = false
    Mounts = []
    BlobServing = { PrivatePrefixes = [] }
    // No cron handler by default; set to Some to run a scheduled job (needs a [triggers] block).
    Scheduled = None
}
