module Server.Handlers

// This app's own server handlers: the native app's bearer-session routes and the bespoke darwin.news
// `getRhymes` route over the composed blog module's tables. The identity handlers are the identity
// module's, bound over this site's Services (Server.IdentityConfig).

open Fable.Core
open Fable.Core.JsInterop
open Thoth.Json
open Hedge.Interface
open Hedge.Workers
open Hedge.Router
open Blog.Api
open Server.Env
open Blog.Codecs
open Blog.Db

// ---- Mobile bearer-session routes (Capacitor POC) ----

/// 30-day absolute mobile session lifetime (the plan's default; provider re-auth after).
let [<Literal>] private MobileSessionTtl = 2592000

/// POST /api/mobile/bootstrap — mint an ANONYMOUS mobile bearer session (Capacitor POC first launch)
/// so on-device commenting works before login. The app is cross-origin (capacitor://localhost), so no
/// same-origin gate; POC only — rate-limiting/abuse controls are a follow-up. Returns the opaque bearer
/// once; it authenticates only the fresh anonymous guest (possession is not proof of an identity).
let mobileBootstrap (env: Env) : JS.Promise<WorkerResponse> =
    promise {
        let now = epochNow ()
        do! Identity.Mobile.purgeExpired env.DB now
        let guestId = newId ()
        let! token = Identity.Mobile.mintSession env.DB guestId now MobileSessionTtl
        return okJson (sprintf """{"token":"%s"}""" token)
    }

/// GET /api/mobile/me — resolve the request's bearer to its guest's active identity (or null when
/// anonymous / no valid bearer). The bearer analogue of /api/auth/me for native clients.
let mobileMe (request: WorkerRequest) (env: Env) : JS.Promise<WorkerResponse> =
    promise {
        match! Hedge.MobileSession.resolve (Identity.Mobile.bearer env.DB) request with
        | Hedge.MobileSession.Valid guestId ->
            let! identityJson = Identity.Handlers.resolveIdentity env.DB guestId
            match identityJson with
            | Some json -> return okJson (sprintf """{"guest":{"guestId":"%s","identity":%s}}""" guestId json)
            | None -> return okJson """{"guest":null}"""     // a VALID anonymous session (no linked identity)
        // A present-but-unresolvable bearer (revoked/expired) or none at all is 401 — distinct from a
        // valid anon session — so the client clears the dead token and re-bootstraps instead of looping.
        | Hedge.MobileSession.Invalid | Hedge.MobileSession.NoBearer -> return unauthorized ()
    }

/// The app's registered custom scheme (POC). The one-time CODE (never a bearer) rides in the deeplink.
let [<Literal>] private MobileDeeplink = "wtfail://auth"

/// GET /api/mobile/return — the same-site landing after browser-OAuth. The system browser holds the
/// verified guest cookie here (set by the OAuth callback, which activated the identity because
/// ActivateOnReturn matches this path). Only that cookie authorises the handoff (a bearer is the
/// app's, and the app is not the browser that signed in), and only for a guest with an active
/// account: mint a one-time PKCE code bound to that guest + the app's challenge, then 302 to the
/// app's deeplink; the app exchanges the code (+ its verifier) for a bearer. A renewed cookie
/// rides on the redirect.
let mobileReturn (request: WorkerRequest) (env: Env) : JS.Promise<WorkerResponse> =
    promise {
        let challenge = getQueryParam request.url "challenge"
        let! authz =
            Hedge.GuestSession.requireGuest (Identity.Services.guests (Server.IdentityConfig.identity env) request) (Hedge.GuestSession.readCookie request)
        match authz with
        | Hedge.GuestSession.Accepted guest when not (isNull (box challenge)) && challenge <> "" ->
            let! subject = Identity.Server.activeSubject env.DB guest.GuestId
            match subject with
            | Some _ ->
                let! code = Identity.Mobile.mintCode env.DB guest.GuestId challenge (epochNow ())
                return redirectResponseOpt (sprintf "%s?code=%s" MobileDeeplink code) guest.Replacement
            | None -> return redirectResponseOpt (sprintf "%s?error=identity" MobileDeeplink) guest.Replacement
        | Hedge.GuestSession.Accepted guest ->
            return redirectResponseOpt (sprintf "%s?error=challenge" MobileDeeplink) guest.Replacement
        | Hedge.GuestSession.Rejected -> return redirectResponseOpt (sprintf "%s?error=session" MobileDeeplink) None
    }

/// POST /api/mobile/exchange {code, verifier} — the app trades its one-time code + PKCE verifier,
/// presenting its OLD anonymous bearer, for a verified bearer. Verifies the code and the PKCE proof,
/// MERGES the app's anonymous content into the verified identity (cross-guest reassign), rotates the
/// old anon session out, and mints the verified session. Takes the ALREADY-DECODED (code, verifier) from
/// the generated MobileHttp dispatch (which decodes the bounded body); authentication is the code + PKCE
/// proof below, AFTER the required-field check — the optional old bearer identifies content to merge, not
/// permission to sign in. The account is looked up again once the code is spent: one disconnected
/// since the browser's return does not sign the app in.
let mobileExchange (rawCode: string) (verifier: string) (request: WorkerRequest) (env: Env) : JS.Promise<WorkerResponse> =
    promise {
        if isNull (box rawCode) || rawCode = "" || isNull (box verifier) || verifier = "" then
            return badRequest "Missing code or verifier"
        else
            let now = epochNow ()
            // Consume + PKCE-verify atomically: None = bad/expired code OR wrong verifier (which does
            // NOT burn the code — see Identity.Mobile.consumeCode).
            let! consumed = Identity.Mobile.consumeCode env.DB now rawCode verifier
            match consumed with
            | None -> return unauthorized ()
            | Some verifiedGuestId ->
                let! subject = Identity.Server.activeSubject env.DB verifiedGuestId
                match subject with
                | None -> return unauthorized ()
                | Some _ ->
                    match Hedge.MobileSession.readBearer request with
                    | Some rawBearer ->
                        let! oldHash = Hedge.MobileSession.sha256Hex rawBearer
                        let! anonGuestId = Identity.Mobile.resolveByHash env.DB now oldHash
                        match anonGuestId with
                        | Some ag ->
                            do! Identity.Mobile.mergeAnonInto env.DB Server.AttributionPolicy.reassignStatements ag verifiedGuestId now
                            do! Identity.Mobile.revokeByHash env.DB oldHash
                        | None -> ()
                    | None -> ()
                    let! token = Identity.Mobile.mintSession env.DB verifiedGuestId now MobileSessionTtl
                    return okJson (sprintf """{"token":"%s"}""" token)
    }

/// POST /api/mobile/signout — revoke the presented bearer server-side (idempotent). The client reports
/// sign-out success only after this returns, so a replayed bearer no longer authenticates.
let mobileSignout (request: WorkerRequest) (env: Env) : JS.Promise<WorkerResponse> =
    promise {
        match Hedge.MobileSession.readBearer request with
        | Some rawBearer ->
            let! hash = Hedge.MobileSession.sha256Hex rawBearer
            do! Identity.Mobile.revokeByHash env.DB hash
        | None -> ()
        return okJson """{"ok":true}"""
    }

/// POST /api/mobile/blobs — bearer-authorized comment-image upload for the native app. The framework's
/// /api/blobs/guest is cookie-only, so this resolves the bearer (this site's write rule accepts one)
/// and reuses the shared upload handler with the resolved guest.
let mobileBlobUpload (request: WorkerRequest) (env: Env) : JS.Promise<WorkerResponse> =
    promise {
        match! Identity.Services.require (Server.IdentityConfig.identity env) request with
        | Hedge.GuestSession.Accepted a -> return! handleGuestBlobUpload request env.BLOBS a.GuestId a.Replacement
        | Hedge.GuestSession.Rejected -> return unauthorized ()
    }

// ---- darwin.news glue (app-specific) ----

let private toFeedItem (r: ItemRow) : GetFeed.FeedItem =
    { Id = r.Id
      Title = r.Title
      Slug = r.Slug
      Image = r.Image
      Extract = r.Extract |> Option.map RichContent
      OwnerComment = RichContent r.OwnerComment
      Timestamp = r.ArticleDate }



/// GET /api/rhymes — every `rhyme-*` tag with the items sharing it, for
/// rhyming.darwin.news. A bespoke darwin.news route (not a reflected endpoint): it
/// reads the composed blog module's tables (via Blog.Sql + the generated
/// Server.Db.Tables) and hand-builds the JSON with the blog FeedItem codec.
let getRhymes (env: Env) : JS.Promise<WorkerResponse> =
    promise {
        let! tagRes = env.DB.prepare(Sql.rhymeTags).all()
        let tags = tagRes.results |> Array.map (fun r -> rowStr r "name") |> Array.toList
        let groups = ResizeArray<string * GetFeed.FeedItem list>()
        for tag in tags do
            let! itemsRes = (bind (env.DB.prepare Blog.Sql.itemsByTag) [| box tag; box 12 |]).all()
            let items = itemsRes.results |> Array.map (parseItemRow >> toFeedItem) |> Array.toList
            // A rhyme needs at least a pair; skip empty/singleton tags.
            if List.length items >= 2 then groups.Add(tag, items)
        let body =
            Encode.object [
                "rhymes", Encode.list [
                    for (tag, items) in groups ->
                        Encode.object [
                            "tag", Encode.string tag
                            "items", Encode.list (List.map Encode.blogFeedItem items)
                        ]
                ]
            ] |> Encode.toString 0
        return okJson body
    }
