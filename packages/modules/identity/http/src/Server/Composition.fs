module IdentityHttp.Composition

// Bind the identity module's HTTP handlers over the host's WriteDeps into the generated
// IdentityHttp.RouteContract.Handlers record: the one authored place that closes each typed, decoded
// endpoint over the shared Identity.Handlers cores. The host (Server.ModuleServices) builds the WriteDeps
// (app DB + guest-write authorizer + attribution policy) and hands bind's result to the generated dispatch.
//
// Who may call each write, and how much they may send, is said here (Hedge.Access), so no host guards
// these paths itself: an accepted guest, asked of the request before its body is read (a bearer that is
// present but invalid is refused, with no falling back to the cookie), and at most `maxBytes`. The cores
// are handed that guest and check that the identity named is theirs before changing anything.

open IdentityHttp.RouteContract

/// The most an identity write may carry: an identity id, a flag, a display name.
let [<Literal>] private maxBytes = 24000

let bind (deps: Identity.Handlers.WriteDeps) : Handlers =
    let guest = Hedge.Access.guest deps.RequireGuest
    { getIdentities = fun () request _ctx -> Identity.Handlers.getIdentitiesDecoded deps request
      disconnect =
        Hedge.Access.bind guest maxBytes (fun who req _request _ctx ->
            // Preserve the historical fallback: an absent or blank display name becomes "Anonymous".
            let fallbackName = match req.name with Some n when n <> "" -> n | _ -> "Anonymous"
            Identity.Handlers.disconnectDecoded deps who req.identityId fallbackName)
      revert = Hedge.Access.bind guest maxBytes (fun who req _request _ctx -> Identity.Handlers.switchDecoded deps who req.identityId req.merge)
      activate = Hedge.Access.bind guest maxBytes (fun who req _request _ctx -> Identity.Handlers.switchDecoded deps who req.identityId req.merge) }
