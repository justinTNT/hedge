module Server.AdminConfig

open Hedge.Admin
open Server.Env

/// Listed for the admin to look at, and nothing more.
let private readOnly (table: AdminTable) : AdminTable =
    { table with SupportedOps = [ OpList; OpRead ] }

/// What the admin shows, and what may be done to each. A table Gen makes is in the admin only if
/// it is listed here, and the list binds whoever holds the key.
///
/// Portraits are the admin's to add, put right and delete: Models.Domain says what each of those
/// does to the import. Everything else is the import's. It comes from the commissions' figures
/// through the checks in scripts/, so an edit made here would skip those checks and be replaced
/// by the next import.
let adminConfig : AdminConfig<Env> =
    { Tables =
        [ readOnly Server.AdminGen.jurisdiction
          readOnly Server.AdminGen.election
          readOnly Server.AdminGen.partyResult
          readOnly Server.AdminGen.contest
          readOnly Server.AdminGen.candidate
          readOnly Server.AdminGen.seatResult
          Server.AdminGen.portrait ]
      GetDb = fun env -> env.DB
      Authorize = Hedge.Admin.ownerKey Server.Access.holdsAdminKey }
