module Server.Worker

open Fable.Core
open Hedge.Workers
open Hedge.Router
open Server.Env

/// The most an import's body may weigh, in bytes. The largest election there has been (the
/// Commonwealth's of 2022: 155 contests, 1,235 candidates) is a third of a megabyte as it is sent.
let [<Literal>] private importBodyCap = 2000000

/// Everything under /api/import/ is for whoever holds the admin key, and carries a body the
/// generated route reads whole and decodes. So the key is asked for first, before any of the body
/// is read, and the body is then read up to the cap: what Hedge asks of a private route
/// (packages/hedge/README.md). It goes by the prefix, so an import added later is held to it
/// without being named here. Each import still checks the key itself, so one reached any other
/// way is refused all the same.
let private routes (request: WorkerRequest) (env: Env) (ctx: ExecutionContext) : JS.Promise<WorkerResponse> option =
    match parseRoute request with
    | POST path when path.StartsWith "/api/import/" ->
        if not (Server.Access.holdsAdminKey request env) then
            Some (promise { return unauthorized () })
        else
            Some (boundedPost importBodyCap (fun bounded -> Server.Routes.dispatch bounded env ctx) request)
    | _ -> Server.Routes.dispatch request env ctx

[<ExportDefault>]
let exports = createWorker {
    Routes = fun request env ctx -> routes request (env :?> Env) ctx
    Admin = Some (fun request env route ->
        Hedge.Admin.handleRequest Server.AdminConfig.adminConfig request (env :?> Env) route)
    OAuth = None
    // No guest identity/comments by default; wire Server.GuestConfig.deps (and a GUEST_SECRET
    // binding) when the app adds guest commenting/uploads.
    GuestSession = None
    AllowGuestUploads = false
    Mounts = []
    BlobServing = { PrivatePrefixes = [] }
    // No cron handler by default; set to Some to run a scheduled job (needs a [triggers] block).
    Scheduled = None
}
