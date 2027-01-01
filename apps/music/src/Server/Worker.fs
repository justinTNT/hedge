module Server.Worker

open Fable.Core
open Hedge.Workers
open Hedge.Router
open Server.Env

[<ExportDefault>]
let exports = Hedge.Platform.createWorker PlatformConfig.platform AdminConfig.adminConfig <| fun admin -> {
    Routes = fun request env ctx ->
        Server.Routes.dispatch (Server.Composition.bind (env :?> Env)) request ctx
    Admin = Some admin
    OAuth = None
    // No guest identity/comments on this deployment (acquires no GUEST_SECRET requirement).
    GuestSession = None
    AllowGuestUploads = false
    Mounts = []
    BlobServing = { PrivatePrefixes = [] }
    Scheduled = None
}
