module Blog.Composition

// C3 — bind the blog module's handlers over a Services into the generated
// RouteContract.Handlers record. The one authored place that closes each handler over the
// host's capabilities; the app builds the Services (Server.ModuleServices) and hands bind's
// result to the site dispatch.
//
// Who may call each write, and how much they may send, is said here (Hedge.Access): the generated
// dispatch asks it of the request before any body is read, so no host guards these paths itself.

open Blog.RouteContract
open Blog.Services

/// A comment is rich text someone typed.
let [<Literal>] private commentBytes = 64000
/// An item carries its extract, which can be the text of a whole article.
let [<Literal>] private itemBytes = 1000000
/// A snapshot is a page as the browser rendered it. The Worker holds it several times over while
/// it is cleaned, so this is as much for the Worker's memory as against the sender.
let [<Literal>] private snapshotBytes = 8000000

let bind (services: Services) : Handlers =
    // Authoring is the owner's: the request carries the admin key (X-Admin-Key).
    let owner = Hedge.Access.owner (Hedge.Access.holdsKey services.AdminKey)
    // Capture is the owner's too, on a host that has it on. Where it is off the endpoint is not
    // there at all: a 404, whoever asks.
    let capture : Hedge.Access.Rule<unit> =
        fun request ->
            if services.CaptureEnabled then owner request
            else Promise.lift (Hedge.Access.Refused (Hedge.Router.notFound ()))
    // A comment is written by a guest whose session is accepted. One is never made on this path.
    let guest = Hedge.Access.guest services.Guest.Require
    { getItemsByTag = fun id query -> Blog.Handlers.getItemsByTag id query services
      getTags = fun () -> Blog.Handlers.getTags services
      getItem = fun id -> Blog.Handlers.getItem id services
      submitItem = Hedge.Access.bind owner itemBytes (fun () req _request ctx -> Blog.Handlers.submitItem req services ctx)
      submitComment = Hedge.Access.bind guest commentBytes (fun who req _request ctx -> Blog.Handlers.submitComment who req services ctx)
      submitSnapshot = Hedge.Access.bind capture snapshotBytes (fun () req _request _ctx -> Blog.Snapshots.capture req services)
      getFeed = fun query -> Blog.Handlers.getFeed query services }
