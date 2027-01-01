module Identity.Services

// What the identity module asks of the host that composes it, and the module bound over it. Each
// host used to write these bindings itself (a GuestConfig.fs), the same text over its own Env type.
//
// A host fills one Services record: what its deployment sets (read off the env under the framework's
// names, Hedge.GuestSession.fromEnv, or filled by hand) and the few things a site decides. Everything
// else here follows from it. Like the rest of identity.server.props this names no content module and
// no app Env.

open Fable.Core
open Hedge.Workers
open Hedge.GuestSession

type Services =
    { DB: D1Database
      /// How this deployment signs guest cookies.
      Guests: Settings
      /// A native client's bearer, where the host lets one stand for its guest on a write
      /// (Identity.Mobile.bearer); None is the cookie alone.
      Bearer: Hedge.MobileSession.Deps option }

/// The guest-session policy for this request: the framework's, over this module's guest table. It is
/// what the Worker hands the framework (WorkerConfig.GuestSession) and what every guest check here is
/// made with. Fails closed on a missing or short secret, so build it only where a guest is asked for.
let guests (services: Services) (request: WorkerRequest) : Deps =
    depsFor services.Guests (Identity.Server.legacy services.DB) request

/// Who is making this write: the bearer's guest where the host accepts a bearer and the request
/// carries one (one that is present and not valid is refused, with no falling back to the cookie),
/// else the signed cookie's. Never makes a guest: that is the bootstrap path's job (/api/auth/me).
let require (services: Services) (request: WorkerRequest) : JS.Promise<RequireResult> =
    let byCookie (req: WorkerRequest) = requireGuest (guests services req) (readCookie req)
    match services.Bearer with
    | Some bearer -> Hedge.MobileSession.requireGuestOrBearer bearer byCookie request
    | None -> byCookie request

/// `require` as the capability a content module holds (its Services.Guest). Nothing is bound until a
/// write asks, so a read on a deployment with no GUEST_SECRET does not fail.
let guestService (services: Services) : Service =
    { Require = require services }
