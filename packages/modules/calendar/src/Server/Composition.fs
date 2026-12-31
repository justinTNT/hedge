module Calendar.Composition

// Bind the calendar module's handlers over a Services into the generated RouteContract.Handlers
// record — the one authored place that closes each handler over the host's capabilities. The host
// builds the Services (its Server.ModuleServices) and hands bind's result to the site dispatch.
//
// Who may write an entry, and how much one may carry, is said here (Hedge.Access): the generated
// dispatch asks it of the request before any body is read, so no host guards these paths itself.

open Calendar.RouteContract
open Calendar.Services

/// An entry may carry a rich-text body (Calendar.Handlers allows 60,000 characters of one).
let [<Literal>] private entryBytes = 64000

let bind (services: Services) : Handlers =
    // An entry is written by someone signed in: a viewer whose active identity is a provider account
    // (Services.Viewer). A guest session alone is not enough. The handler is handed that identity's
    // id, which is the owner key of every entry it may touch.
    let signedIn : Hedge.Access.Rule<string> =
        fun request ->
            promise {
                let! viewer = services.Viewer request
                return
                    match viewer.IdentityId with
                    | Some owner -> Hedge.Access.Admitted (owner, viewer.Replacement)
                    | None ->
                        Hedge.Access.Refused
                            (Hedge.Router.withReplacementCookie viewer.Replacement (Hedge.Router.unauthorized ()))
            }
    { getEntries = fun query request _ctx -> Calendar.Handlers.getEntries query request services
      saveEntry = Hedge.Access.bind signedIn entryBytes (fun owner req _request _ctx -> Calendar.Handlers.saveEntry owner req services)
      deleteEntry = Hedge.Access.bind signedIn entryBytes (fun owner req _request _ctx -> Calendar.Handlers.deleteEntry owner req services) }
