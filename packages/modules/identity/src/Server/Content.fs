module Identity.Content

// The identity module adapted to the two contracts a content module asks its host for
// (packages/content-server): who wrote this comment (Content.Server.Author) and who is looking
// (Content.Server.Viewer). Every host that composes identity beside a content module adapted it the
// same way, in its own Server.ModuleServices; this is that adapter, once.
//
// Opt-in (identity.content.server.props): it is the one identity file that knows content-server, so a
// host with identity and no content module does not compile it, and the rest of the module still
// knows nothing of content.

open Fable.Core
open Hedge.Workers
open Hedge.GuestSession
open Content.Server.Author

/// The author of a new comment. One batch ensures the guest's row and, unless the guest already has
/// an active identity, makes its anonymous one; the author is then the guest's active identity, else
/// the anonymous one the content module named.
let authorResolver (db: D1Database) : AuthorResolver =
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

/// Who is looking: the guest the host's write rule accepts (`require`), if its active identity is a
/// provider account and not the anonymous fallback. A request with no cookie is a guest before
/// `require` is asked, so a public read works on a deployment with no GUEST_SECRET yet.
let viewer (require: WorkerRequest -> JS.Promise<RequireResult>) (db: D1Database) : Content.Server.Viewer.ViewerResolver =
    Content.Server.Viewer.resolve require (Identity.Server.signedIn db)
