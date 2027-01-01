module Server.AdminTablesCommon

// What admin exposes on every site of this host. A generated table is in admin only when it is
// named here or in the site's AdminTables file: adding one to a model or to a module exposes nothing.
// An entry can narrow its operations, e.g. `{ Server.AdminGen.identity with SupportedOps = [ OpList; OpRead ] }`.

open Hedge.Admin

let tables : AdminTable list = [
    Server.AdminGen.guest
    Server.AdminGen.identity
    Articles.AdminGen.post
    Articles.AdminGen.comment
]
