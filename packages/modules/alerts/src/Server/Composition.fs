module Alerts.Composition

// C3 — bind the alerts module into the generated RouteContract.Handlers record. The curator surface
// (dedicated, guest-cookie-authorized) is composed into the host's site dispatch; the cron
// (Alerts.Cron.run) remains wired directly by the host as createWorker's Scheduled handler.

open Alerts.RouteContract
open Alerts.Services

/// Naming a post, or asking for the queue.
let [<Literal>] private commandBytes = 4096
/// A framing carries a title, a snippet and the owner's rich-text comment.
let [<Literal>] private framingBytes = 64000

let bind (services: Services) : Handlers =
    // The curator's surface. Who is a curator is the host's to say (services.AuthorizeCurator), asked
    // of the request before any body is read: nobody signed in is a 401, somebody who is not a
    // curator a 403, and a session the host renewed goes back either way.
    let curator : Hedge.Access.Rule<unit> =
        fun request ->
            promise {
                let! auth = services.AuthorizeCurator request
                return
                    match auth with
                    | Allowed renewal -> Hedge.Access.Admitted ((), renewal)
                    | AuthRequired renewal ->
                        Hedge.Access.Refused (Hedge.Router.withReplacementCookie renewal (Hedge.Router.unauthorized ()))
                    | Forbidden renewal ->
                        Hedge.Access.Refused (Hedge.Router.withReplacementCookie renewal (Hedge.Router.forbidden ()))
            }
    { queue = Hedge.Access.bind curator commandBytes (fun () _req _request _ctx -> Alerts.Curator.queue services)
      approve = Hedge.Access.bind curator commandBytes (fun () req _request _ctx -> Alerts.Curator.approve req services)
      dismiss = Hedge.Access.bind curator commandBytes (fun () req _request _ctx -> Alerts.Curator.dismiss req services)
      editFraming = Hedge.Access.bind curator framingBytes (fun () req _request _ctx -> Alerts.Curator.editFraming req services) }
