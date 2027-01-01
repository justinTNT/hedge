module Server.AdminConfig

open Hedge.Workers
open Hedge.Admin
open Server.Env

/// Everything admin-generic — the AdminTable type and the schema-driven CRUD —
/// lives in Hedge.Admin. This module just wires the app in: which generated tables
/// admin exposes (this site's Server.AdminTables; one not named there is not in admin),
/// how to reach the D1 database, and how to authorise a request against this app's admin key.
let adminConfig : AdminConfig<Env> =
    { Tables = Server.AdminTables.tables
      GetDb = fun env -> env.DB
      Authorize = Hedge.Admin.ownerKey (fun request env ->
        let key = getHeader request "X-Admin-Key"
        key <> "" && key = env.ADMIN_KEY) }
