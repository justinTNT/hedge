module BoundaryFixtures.Runtime
open Fable.Core
open Hedge.Workers
open Hedge.Router
open Hedge.Admin
open Hedge.Schema
/// Through the site's dispatch, with the record the generated Composition stub binds: what a new
/// app runs.
let site request ctx =
    Server.Routes.dispatch (Server.Composition.bind {Marker="fixture"}) request ctx |> Option.get
/// The contract on its own, with a record bound by hand: what a host does with a module's.
let contract request ctx =
    let env:Server.Env.Env = {Marker="fixture"}
    let handlers:Server.RouteContract.Handlers = {
        readPublic = fun () -> Server.Handlers.readPublic env
        readPrivate = fun () request ctx -> Server.Handlers.privateRequest request env ctx
        by = fun id request ctx -> Server.Handlers.by id request env ctx
        query = fun q request ctx -> Server.Handlers.query q request env ctx
        both = fun id q request ctx -> Server.Handlers.both id q request env ctx
        submit = Server.Handlers.submit env
        rules = Server.Handlers.rules env
        ping = fun () request ctx -> Server.Handlers.ping request env ctx
    }
    Server.RouteContract.dispatch handlers request ctx |> Option.get
let private table = {
    Name="Protected";Table="protected";Schema=schema "Protected" [fieldWith "Id" FString [PrimaryKey]]
    SelectAll="SELECT id FROM protected";SelectOne="SELECT id FROM protected WHERE id=?"
    Insert="";HasCreateTs=false;HasUpdateTs=false;Update="";Delete=""
    MutableFields=[];SupportedOps=[OpList;OpRead]
}
/// A resource the admin may write, for what a failed write answers.
let private editable = {
    Name="Editable";Table="editable"
    Schema=schema "Editable" [fieldWith "Id" FString [PrimaryKey]; field "Title" FString]
    SelectAll="SELECT id, title FROM editable";SelectOne="SELECT id, title FROM editable WHERE id=?"
    Insert="INSERT INTO editable (id, title) VALUES (?, ?)";HasCreateTs=false;HasUpdateTs=false
    Update="UPDATE editable SET title=? WHERE id=?";Delete="DELETE FROM editable WHERE id=?"
    MutableFields=["Title"];SupportedOps=[OpList;OpRead;OpCreate;OpUpdate;OpDelete]
}
let admin request db =
    let access =
        match getHeader request "X-Test-Access" with
        | "owner" -> AdminOwner
        | "reader" -> AdminSubject ((fun _ op -> op=OpList),Some "renewed-cookie")
        | _ -> AdminAnonymous None
    let config:AdminConfig<D1Database> = {
        // "Queue" is a second resource over Editable's table and schema, under its own name and with
        // a narrower ceiling: the shape of Calendar's approval queue over Entry.
        Tables=[table;{table with Name="Hidden";SupportedOps=[]};editable
                {editable with Name="Queue";SupportedOps=[OpList;OpRead;OpUpdate]}];GetDb=id
        Authorize=fun _ _ -> promise {return access}
    }
    handleRequest config request db (parseRoute request) |> Option.get

/// A worker with nothing configured and nothing bound: what an app with no event hub, no admin
/// and no routes of its own serves.
let private bareWorker =
    createWorker { Routes=(fun _ _ _ -> None);Admin=None;OAuth=None;GuestSession=None;AllowGuestUploads=false
                   Mounts=[];BlobServing={PrivatePrefixes=[]};Scheduled=None }
let bare (request: WorkerRequest) (env: obj) : JS.Promise<WorkerResponse> = bareWorker.fetch request env (unbox null)

let subscribeCredentials changed = Client.AdminCredential.subscribe changed

// --- Access: who may call a POST, and how much they may send ---
// One handler, bound under whichever rule the test names (X-Test-Rule), with a limit of 32 bytes.
// It answers with who it was handed, the note it was sent, and a header of the request it was
// given (which is the request as it came, its body read).
let private noteOf (text: string) : Result<string, string> =
    Thoth.Json.Decode.fromString (Thoth.Json.Decode.field "note" Thoth.Json.Decode.string) text
// The note's rules, as a generated validator would apply them: trimmed, and not empty.
let private noteRules (note: string) : Result<string, Hedge.Validate.ValidationError list> =
    let trimmed = note.Trim()
    if trimmed = "" then Error [ { Field = "Note"; Message = "is required" } ] else Ok trimmed
let private told (who: string) (note: string) (request: WorkerRequest) (_ctx: ExecutionContext) : JS.Promise<WorkerResponse> =
    promise {
        return okJson (Thoth.Json.Encode.toString 0 (Thoth.Json.Encode.object [
            "who", Thoth.Json.Encode.string who; "note", Thoth.Json.Encode.string note
            "rule", Thoth.Json.Encode.string (getHeader request "X-Test-Rule") ]))
    }
let mutable private asked = 0
/// How often the "counted" rule has been asked since the last reset.
let accessAsked () = asked
let accessReset () = asked <- 0
let access (request: WorkerRequest) : JS.Promise<WorkerResponse> =
    let says = getHeader request "X-Test-Says"
    let bound : Hedge.Access.Bound<string> =
        match getHeader request "X-Test-Rule" with
        | "anyone" -> Hedge.Access.bind Hedge.Access.anyone 32 (fun () -> told "anyone")
        | "counted" ->
            let rule : Hedge.Access.Rule<unit> =
                fun _ -> promise { asked <- asked + 1; return Hedge.Access.Admitted ((), None) }
            Hedge.Access.bind rule 32 (fun () -> told "counted")
        | "lapsed" ->
            // Admitted when the request began; the right has gone by the time the body is in.
            let asks = ref 0
            let rule : Hedge.Access.Rule<unit> =
                fun _ -> promise {
                    asks.Value <- asks.Value + 1
                    return (if asks.Value = 1 then Hedge.Access.Admitted ((), None) else Hedge.Access.Refused (unauthorized ())) }
            Hedge.Access.bind rule 32 (fun () -> told "lapsed")
        | "guest" ->
            let require _ = promise {
                return (match says with
                        | "accepted" -> Hedge.GuestSession.Accepted { GuestId = "g1"; Replacement = None }
                        | "renewed" -> Hedge.GuestSession.Accepted { GuestId = "g1"; Replacement = Some "session=renewed" }
                        | _ -> Hedge.GuestSession.Rejected) }
            Hedge.Access.bind (Hedge.Access.guest require) 32 (fun guest -> told ("guest " + guest.GuestId))
        | "role" ->
            let subject : Hedge.AccessControl.Subject = { Provider = "google"; ProviderUserId = "u1" }
            let authorize (name: string) _ = promise {
                return (match says with
                        | "holds" -> Hedge.AccessControl.Authorized (subject, Some "session=renewed")
                        | "lacks" -> Hedge.AccessControl.Forbidden (subject, Some "session=renewed")
                        | _ -> Hedge.AccessControl.AuthRequired (Some ("asked=" + name))) }
            Hedge.Access.bind (Hedge.Access.role authorize "curator") 32 (fun who -> told ("curator " + who.ProviderUserId))
        | _ -> Hedge.Access.bind (Hedge.Access.owner (Hedge.Access.holdsKey says)) 32 (fun () -> told "owner")
    Hedge.Access.runValidated noteOf noteRules bound request (unbox null)

// --- Mobile bearer-session resolution (Capacitor POC) ---
// A fake hash lookup that resolves ONLY the hash of `validToken` to `guestId` (unknown/expired -> None).
let private mobileDeps (validHash: string) (guestId: string) : Hedge.MobileSession.Deps =
    { LookupByHash = fun h -> promise { return (if h = validHash then Some guestId else None) } }

/// resolve: valid bearer -> "valid:<gid>", present-but-bad -> "invalid", no header -> "no-bearer".
let mobileResolve request (validToken: string) (guestId: string) : JS.Promise<string> =
    promise {
        let! validHash = Hedge.MobileSession.sha256Hex validToken
        match! Hedge.MobileSession.resolve (mobileDeps validHash guestId) request with
        | Hedge.MobileSession.NoBearer -> return "no-bearer"
        | Hedge.MobileSession.Valid g -> return "valid:" + g
        | Hedge.MobileSession.Invalid -> return "invalid"
    }

/// requireGuestOrBearer with a cookie fallback that ALWAYS accepts "COOKIE-GID": a valid bearer wins,
/// a bad bearer must REJECT without consulting the cookie (fail closed), a missing bearer falls back.
let mobileRequire request (validToken: string) (guestId: string) : JS.Promise<string> =
    promise {
        let! validHash = Hedge.MobileSession.sha256Hex validToken
        let cookieResolve _ = promise { return Hedge.GuestSession.Accepted { GuestId = "COOKIE-GID"; Replacement = None } }
        match! Hedge.MobileSession.requireGuestOrBearer (mobileDeps validHash guestId) cookieResolve request with
        | Hedge.GuestSession.Accepted a -> return "accepted:" + a.GuestId
        | Hedge.GuestSession.Rejected -> return "rejected"
    }

/// A bearer-resolved session run through the SHARED role tail (roleFromRequired) — the SAME policy the
/// cookie path uses. Fake grant is "curator" for a non-anonymous subject; `provider=""` means no active
/// identity, `provider="anonymous"` is the shared anon subject (never a role).
let mobileRole request (validToken: string) (guestId: string) (provider: string) (role: string) : JS.Promise<string> =
    promise {
        let! validHash = Hedge.MobileSession.sha256Hex validToken
        let! outcome = Hedge.MobileSession.resolve (mobileDeps validHash guestId) request
        let required =
            match outcome with
            | Hedge.MobileSession.Valid g -> Hedge.GuestSession.Accepted { GuestId = g; Replacement = None }
            | _ -> Hedge.GuestSession.Rejected
        let activeSubject gid =
            promise { return (if gid = guestId && provider <> "" then Some ({ Provider = provider; ProviderUserId = "u1" } : Hedge.AccessControl.Subject) else None) }
        let hasGrant (p: string) (_: string) (r: string) = promise { return (p = provider && r = "curator" && provider <> "anonymous") }
        match! Hedge.AccessControl.roleFromRequired activeSubject hasGrant role required with
        | Hedge.AccessControl.Authorized _ -> return "authorized"
        | Hedge.AccessControl.Forbidden _ -> return "forbidden"
        | Hedge.AccessControl.AuthRequired _ -> return "auth-required"
    }
