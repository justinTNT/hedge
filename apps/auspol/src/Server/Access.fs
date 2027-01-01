module Server.Access

open Hedge.Workers
open Server.Env

/// Whether a request carries this site's admin key. The one answer for the admin and for every
/// import. With no key set, nobody holds it.
let holdsAdminKey (request: WorkerRequest) (env: Env) : bool =
    Hedge.Access.holdsKey env.ADMIN_KEY request = Hedge.Assertion.Granted

/// The rule every import is bound under (Server.Handlers): for whoever holds the admin key. The
/// generated route asks it before any of an import's body is read.
let keyHolder (env: Env) : Hedge.Access.Rule<unit> =
    Hedge.Access.owner (Hedge.Access.holdsKey env.ADMIN_KEY)

/// The most an import's body may weigh, in bytes. The largest election there has been (the
/// Commonwealth's of 2022: 155 contests, 1,235 candidates) is a third of a megabyte as it is sent.
let [<Literal>] importBytes = 2000000
