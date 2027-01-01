module Hedge.GuestSession

// Shared guest-session policy — the ONE implementation of "who is this guest, and what cookie do we
// set back", built on the signed envelope (Hedge.GuestCookie) plus injected app primitives (DB
// legacy lookups, clock, id generation). Lives at the Hedge layer because Hedge.Router's own auth
// handlers (/api/auth/me, OAuth) consume it as well as the content modules' comment/upload handlers;
// content-server (Author.fs) sits above Hedge, so the policy can't live there. Apps bind the Deps
// once and expose the module-facing `Service` via their Services record; nobody downstream parses
// the cookie, reads a secret, or hard-codes the policy. A future identity module can move this
// implementation while keeping the contract.

open Fable.Core
open Fable.Core.JsInterop
open Hedge.Workers
open Hedge.GuestCookie

/// Remembered-guest lifetime and renewal threshold (seconds).
let [<Literal>] LifetimeSeconds = 31536000          // 365 days
let [<Literal>] RenewWithinSeconds = 2592000        // renew a still-valid credential with < 30 days left
let [<Literal>] private CookieName = "hedge_guest"

/// Per-deployment migration policy for unsigned legacy cookies.
type BridgePolicy =
    /// Exposed deployment: unsigned legacy values never authorize (fresh subject on bootstrap).
    | HardCutover
    /// Private deployment: an eligible *anonymous* legacy cookie upgrades in place until endsAt.
    | Bridge of endsAtEpoch: int

/// App-bound primitives, injected so the policy stays pure + fixture-testable.
type Deps =
    { Config: Config
      Bridge: BridgePolicy
      /// Set the Secure cookie attribute (production; false for local HTTP dev).
      Secure: bool
      Now: unit -> int
      NewGuestId: unit -> string
      /// Is this legacy value an eligible existing guest? (a non-deleted guest row created before
      /// migration start whose stored session value matches). App-provided DB lookup — an unknown
      /// value must return false (never conjure a matching row).
      LegacyEligible: string -> JS.Promise<bool>
      /// Does this legacy guest have a linked (claimed) identity? Linked guests do NOT auto-upgrade
      /// — they re-login via verified OAuth adoption; only anonymous guests bridge.
      LegacyHasLinkedIdentity: string -> JS.Promise<bool> }

/// An authorized guest for a write: its subject id + an optional replacement Set-Cookie header.
type Authorized = { GuestId: string; Replacement: string option }

/// Outcome for a WRITE path (comment/upload/identity mutation). Reading never creates a guest.
type RequireResult =
    | Accepted of Authorized
    /// No acceptable credential — reject before side effects; the client must establish a session.
    | Rejected

/// Outcome for a BOOTSTRAP path (/api/auth/me, OAuth start): always a subject; a fresh signed one
/// is minted when nothing acceptable was presented.
type BootstrapResult = { GuestId: string; IsNew: bool; Replacement: string option }

/// Build a validated signing Config, failing CLOSED on weak/missing configuration (work order:
/// "Guest-enabled deployments fail closed on missing signing configuration"; ">= 32 random bytes;
/// no fallback to an admin key, OAuth secret, empty key, or committed development constant"). The
/// >= 32 check is on the raw string length: a hex/base64-encoded 32-byte secret is longer still, so
/// this is a floor, never a false pass. Apps call this from their bound deps builder; it throws when
/// the secret is absent/short so the misconfiguration is loud rather than silently unsigned.
let configFor (keyId: string) (secret: string) (audience: string) (previous: (SigningKey * int) list) : Config =
    if isNull (box secret) || secret.Length < 32 then
        failwith "guest signing: GUEST_SECRET missing or shorter than 32 bytes (fail closed)"
    if isNull (box keyId) || keyId = "" then failwith "guest signing: key id missing"
    if isNull (box audience) || audience = "" then failwith "guest signing: audience missing"
    { Active = { KeyId = keyId; Secret = secret }; Audience = audience; Previous = previous }

/// Sign out this browser without moving/deleting provider identities or changing other devices.
let expiredCookie (secure: bool) : string =
    sprintf "%s=; Path=/; HttpOnly; SameSite=Lax; Max-Age=0%s" CookieName (if secure then "; Secure" else "")

/// Parse a GUEST_KEYRING value into retiring (previous) signing keys for graceful rotation (Slice G).
/// The value is a JSON array of { "keyId": string, "secret": >=32 chars, "retireAt": epoch-seconds }:
/// each entry is a PREVIOUS key that still VERIFIES until retireAt but never signs (issue always uses
/// the active key), so a rolled key keeps existing cookies valid while the session policy re-signs them
/// onto the active key on use. Absent/blank -> [] (single-secret deployments are unchanged; packaging
/// key rotation never forces a rotation or session reset). Present-but-malformed, or a weak/missing
/// entry secret -> throws, matching configFor's fail-closed stance (a loud misconfiguration, never a
/// silently-weak keyring). The ACTIVE key is configFor's own secret and is never listed here.
let keyringFrom (value: string) : (SigningKey * int) list =
    if isNull (box value) || value.Trim() = "" then []
    else
        let parsed : obj =
            try JS.JSON.parse value
            with _ -> failwith "guest signing: GUEST_KEYRING is not valid JSON (fail closed)"
        // Anything but an array is refused here, by name. An object (the shape an early design note
        // gave, {"active":…,"keys":{…}}) or a number was refused before too, but further down and
        // with a bare "not iterable", which told whoever was rotating a key nothing about why.
        if not (JS.Constructors.Array.isArray parsed) then
            failwith "guest signing: GUEST_KEYRING must be a JSON array of retiring keys (fail closed)"
        let arr : obj[] = unbox parsed
        [ for entry in arr ->
            let keyId : string = entry?keyId
            let secret : string = entry?secret
            if isNull (box keyId) || keyId = "" then
                failwith "guest signing: GUEST_KEYRING entry missing keyId (fail closed)"
            if isNull (box secret) || secret.Length < 32 then
                failwith "guest signing: GUEST_KEYRING entry secret missing or shorter than 32 bytes (fail closed)"
            // retireAt is an epoch integer; a missing/garbage value yields a key that never satisfies
            // `now < retireAt` in keyFor, so it stays inert (fails safe, never authorizes) rather than open.
            let retireAt : int = entry?retireAt
            { KeyId = keyId; Secret = secret }, retireAt ]

/// Read the raw `hedge_guest` cookie value from a request (transport only — interpretation is the
/// policy's job, in `verify`). The single point that names the cookie for reading; issuing names it
/// in `cookieHeader`. Consumers never touch the cookie themselves.
let readCookie (request: WorkerRequest) : string option =
    parseCookie CookieName (getCookieHeader request)

/// The one place cookie attributes are formatted. Secure is set in production.
let cookieHeader (secure: bool) (token: string) : string =
    sprintf "%s=%s; Path=/; HttpOnly; SameSite=Lax; Max-Age=%d%s"
        CookieName token LifetimeSeconds (if secure then "; Secure" else "")

let private issueHeader (deps: Deps) (now: int) (guestId: string) : JS.Promise<string> =
    promise {
        let! token = issue deps.Config now LifetimeSeconds guestId
        return cookieHeader deps.Secure token
    }

/// WRITE path: verify the cookie; never create a guest. A valid signed credential is accepted
/// (renewed if due). An eligible *anonymous* legacy cookie under an active bridge is accepted with a
/// signed replacement (upgrade-in-place). Everything else — expired, invalid, missing, ineligible
/// or linked legacy, or any legacy under hard cutover — is rejected.
let requireGuest (deps: Deps) (cookieValue: string option) : JS.Promise<RequireResult> =
    promise {
        let now = deps.Now()
        let! v = verify deps.Config now cookieValue
        match v with
        | Signed (claims, keyId) ->
            // Graceful key rotation: a credential still valid under a RETIRING (non-active) key is
            // re-signed onto the active key on use, so cookies migrate off a retiring key well before
            // its retirement epoch — no reset when the old key finally drops out of the keyring. Also
            // re-sign on the ordinary time-based renewal. issue always signs with Config.Active.
            let onRetiringKey = keyId <> deps.Config.Active.KeyId
            if onRetiringKey || needsRenewal RenewWithinSeconds now claims then
                let! repl = issueHeader deps now claims.GuestId
                return Accepted { GuestId = claims.GuestId; Replacement = Some repl }
            else
                return Accepted { GuestId = claims.GuestId; Replacement = None }
        | Legacy raw ->
            match deps.Bridge with
            | Bridge endsAt when now < endsAt ->
                let! eligible = deps.LegacyEligible raw
                if not eligible then return Rejected
                else
                    let! linked = deps.LegacyHasLinkedIdentity raw
                    if linked then return Rejected        // linked identities recover via re-login
                    else
                        let! repl = issueHeader deps now raw
                        return Accepted { GuestId = raw; Replacement = Some repl }
            | _ -> return Rejected
        | Expired | Invalid | Missing -> return Rejected
    }

/// BOOTSTRAP path: like requireGuest, but mint a fresh signed guest when nothing is acceptable, so
/// the caller always has a subject (with a replacement cookie to set).
let resolveOrBootstrap (deps: Deps) (cookieValue: string option) : JS.Promise<BootstrapResult> =
    promise {
        let! r = requireGuest deps cookieValue
        match r with
        | Accepted a -> return { GuestId = a.GuestId; IsNew = false; Replacement = a.Replacement }
        | Rejected ->
            let now = deps.Now()
            let gid = deps.NewGuestId()
            let! repl = issueHeader deps now gid
            return { GuestId = gid; IsNew = true; Replacement = Some repl }
    }

/// OAuth adoption: issue a signed credential (Set-Cookie header) for the verified adopted subject.
/// This is the privileged operation that binds a subject returned by the OAuth flow.
let adopt (deps: Deps) (guestId: string) : JS.Promise<string> =
    issueHeader deps (deps.Now()) guestId

/// The minimal, module-facing capability: resolve a write's guest straight from the request. A
/// content module holds this in its Services and calls it with the request; it never reads the
/// cookie, a secret, or the signing key, and there is no arbitrary Sign(guestId) here.
type Service = { Require: WorkerRequest -> JS.Promise<RequireResult> }

/// Build the module-facing service from a DEFERRED deps builder. The thunk runs (and its
/// fail-closed `configFor` validation fires) only when `Require` is actually called on a write —
/// never at service construction — so a feed read that builds Services but never comments does not
/// trip on a missing secret. Bind audience/DB adapters per request inside the thunk.
let service (getDeps: unit -> Deps) : Service =
    { Require = fun request -> requireGuest (getDeps ()) (readCookie request) }

// ---- A deployment bound to the policy ----
//
// Every host that has guests bound this policy the same way, each over its own Env type. That binding
// is here, once. What a deployment sets is the Settings record: `fromEnv` fills it from the Worker env
// under the names given below, and a host that keeps its configuration otherwise fills the record
// itself, whole or one field over `fromEnv`'s.

/// What a deployment sets for guest signing.
type Settings =
    { /// GUEST_SECRET: the key that signs (and verifies) guest cookies. At least 32 random bytes, bound
      /// as a secret, independent of OAUTH_SECRET. Absent or short, every guest operation fails closed
      /// (`configFor`); a read that needs no guest still works.
      Secret: string
      /// GUEST_KEY_ID: that key's id; blank is "k1". A rotation sets a NEW id here beside the new
      /// secret and lists the old id and secret in the keyring. The active id is looked up first, so
      /// leaving it equal to a retiring key's id would shadow that key and reject its cookies.
      KeyId: string
      /// GUEST_KEYRING: the keys still accepted but no longer signing, as `keyringFrom` reads them;
      /// blank is none.
      Keyring: string
      /// GUEST_MIGRATION_START and GUEST_BRIDGE_UNTIL, in epoch seconds: the legacy bridge
      /// (notes/GUEST-COOKIES-rollout-worksheet.md). An unsigned cookie of a guest made before the
      /// start upgrades in place until the end, and only when both are set and the end is still
      /// ahead. Anything else, blank included, is a hard cutover: the default, and the only safe
      /// setting for a deployment that ever exposed a guest id (in an upload key, say).
      MigrationStart: string
      BridgeUntil: string
      /// Whether this request's cookie is marked Secure.
      Secure: WorkerRequest -> bool }

/// The settings as the framework names them on the Worker env. The cookie is Secure everywhere but
/// on a deployment whose ENVIRONMENT is "development" (local HTTP).
let fromEnv (env: obj) : Settings =
    let environment : string = env?ENVIRONMENT
    let secure = environment <> "development"
    { Secret = env?GUEST_SECRET
      KeyId = env?GUEST_KEY_ID
      Keyring = env?GUEST_KEYRING
      MigrationStart = env?GUEST_MIGRATION_START
      BridgeUntil = env?GUEST_BRIDGE_UNTIL
      Secure = fun _ -> secure }

/// The storage half of the legacy bridge, which only the deployment's guest table can answer.
type Legacy =
    { /// Is this unsigned value the stored session value of a guest that is not deleted and was made
      /// before the migration began (epoch seconds)? An unknown value is false.
      Eligible: string -> int -> JS.Promise<bool>
      /// Has that guest a claimed identity? Then it signs in again; only anonymous guests upgrade.
      HasLinkedIdentity: string -> JS.Promise<bool> }

/// For a deployment that has no unsigned guests to carry over: nobody is eligible.
let noLegacy : Legacy =
    { Eligible = fun _ _ -> Promise.lift false
      HasLinkedIdentity = fun _ -> Promise.lift false }

[<Emit("new URL($0.url).hostname")>]
let private hostOf (request: WorkerRequest) : string = jsNative

let private blank (s: string) = isNull (box s) || s = ""

/// An epoch a deployment set: blank, or anything that is not a whole number of seconds, is None.
let private epoch (s: string) : int option =
    if blank s then None
    else match System.Int32.TryParse s with | true, n -> Some n | _ -> None

/// The policy for this request, from what the deployment sets. The audience is the request's host:
/// the cookie is host-only, so that is stable per deployment and is one more thing a cookie must
/// match. Fails closed as `configFor` does, so build it only where a guest operation asks for it.
let depsFor (settings: Settings) (legacy: Legacy) (request: WorkerRequest) : Deps =
    let now = epochNow ()
    let migrationStart = epoch settings.MigrationStart |> Option.defaultValue 0
    let bridge =
        match epoch settings.BridgeUntil with
        | Some endsAt when now < endsAt && migrationStart > 0 -> Bridge endsAt
        | _ -> HardCutover
    { Config =
        configFor (if blank settings.KeyId then "k1" else settings.KeyId) settings.Secret (hostOf request)
            (keyringFrom settings.Keyring)
      Bridge = bridge
      Secure = settings.Secure request
      Now = epochNow
      NewGuestId = newId
      // The start bounds eligibility to guests made before it. With no start set it is 0, so nothing
      // was made before it and nothing is eligible. The policy asks only under a Bridge.
      LegacyEligible = fun value -> legacy.Eligible value migrationStart
      LegacyHasLinkedIdentity = legacy.HasLinkedIdentity }
