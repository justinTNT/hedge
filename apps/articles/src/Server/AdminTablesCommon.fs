module Server.AdminTablesCommon

// What admin exposes on every site of this host. A generated table is in admin only when it is
// named here or in the site's AdminTables file: adding one to a model or to a module exposes nothing.
// Two deliberate limits, the same as Microblog's:
//   - Identity: read-only (no Create/Update/Delete: an account changes by signing in, not in a form).
//   - Guest: not listed at all (no generic guest-row administration).

open Hedge.Admin

let tables : AdminTable list = [
    { Server.AdminGen.identity with
        SupportedOps = [ OpList; OpRead ] }
    Articles.AdminGen.post
    Articles.AdminGen.comment
]
