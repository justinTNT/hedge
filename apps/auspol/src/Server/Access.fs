module Server.Access

open Hedge.Workers
open Server.Env

/// Whether a request carries this site's admin key. The one answer for the admin, for each import,
/// and for the check the worker makes before it reads an import's body. With no key set, nobody
/// holds it.
let holdsAdminKey (request: WorkerRequest) (env: Env) : bool =
    let key = getHeader request "X-Admin-Key"
    key <> "" && key = env.ADMIN_KEY
