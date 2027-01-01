module Articles.Composition

// C3 — bind the articles module's handlers over a Services into the generated
// RouteContract.Handlers record (mirrors Blog.Composition). Who may comment, and how much a
// comment may carry, is said here (Hedge.Access): the generated dispatch asks it of the request
// before any body is read.

open Articles.RouteContract
open Articles.Services

/// A comment is rich text someone typed.
let [<Literal>] private commentBytes = 64000

let bind (services: Services) : Handlers =
    // A comment is written by a guest whose session is accepted. One is never made on this path.
    let guest = Hedge.Access.guest services.Guest.Require
    { getPost = fun id -> Articles.Handlers.getPost id services
      submitComment = Hedge.Access.bind guest commentBytes (fun who req _request ctx -> Articles.Handlers.submitComment who req services ctx)
      getFeed = fun query -> Articles.Handlers.getFeed query services }
