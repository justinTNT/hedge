module Hedge.Router

open Fable.Core
open Fable.Core.JsInterop
open Thoth.Json
open Hedge.Workers
open Hedge.Validate
open Hedge.OAuth
open Hedge.GuestSession

/// Minimal router for Workers.
/// Pattern matches on method + path to dispatch to handlers.

/// The URL pathname keeps percent-encoding (e.g. %20 for a space), but R2 keys
/// are stored decoded — decode before looking a blob up so they match.
[<Emit("decodeURIComponent($0)")>]
let private decodeUri (s: string) : string = jsNative

type Route =
    | GET of string
    | POST of string
    | PUT of string
    | DELETE of string
    | OPTIONS of string

type RouteMatch =
    | Exact of string
    | WithParam of prefix: string * param: string

[<Emit("new URL($0)")>]
let private createUrl (url: string) : obj = jsNative

let parseRoute (request: WorkerRequest) : Route =
    let url = createUrl request.url
    let path : string = url?pathname
    match request.method with
    | "GET" -> GET path
    | "POST" -> POST path
    | "PUT" -> PUT path
    | "DELETE" -> DELETE path
    | "OPTIONS" -> OPTIONS path
    | _ -> GET path  // fallback

let matchPath (pattern: string) (path: string) : RouteMatch option =
    if pattern.Contains(":id") then
        let idIdx = pattern.IndexOf(":id")
        let prefix = pattern.Substring(0, idIdx)
        let suffix = pattern.Substring(idIdx + 3)
        if path.StartsWith(prefix) && path.EndsWith(suffix) then
            let paramLen = path.Length - prefix.Length - suffix.Length
            if paramLen > 0 then
                let param = path.Substring(prefix.Length, paramLen)
                Some (WithParam (prefix, param))
            else None
        else None
    elif pattern = path then
        Some (Exact path)
    else None

// The old unsigned guest resolver (GuestContext/resolveGuest/guestCookieValue — a raw arbitrary-id
// cookie) is gone: every reader/writer now goes through the signed policy Hedge.GuestSession, bound
// per app via WorkerConfig.GuestSession and the modules' Services.Guest. No authenticated route
// accepts an arbitrary client-supplied guest id any more.

[<Emit("$0.ASSETS.fetch($1)")>]
let private fetchFromAssets (env: obj) (request: WorkerRequest) : JS.Promise<WorkerResponse> = jsNative

/// Where a mounted view lives: on its own host, or under a path prefix of the
/// main host. Path mounts are the composition primitive for merged sites
/// (e.g. a blog module at /blog); host mounts for a distinct subdomain.
type MountOn =
    | OnHost of string
    | OnPath of string

/// A mounted view: matching requests are served the `Shell` HTML asset (its own
/// client entry) from ASSETS instead of index.html. One deploy, one D1, multiple
/// client views — the composition primitive.
///
/// `When` gates the mount per-request against the raw `env`, so one shared worker
/// binary can mount a module for some deployments and not others (mounts are
/// inherently per-env). Unconditional mounts pass `fun _ -> true`.
type Mount = { On: MountOn; Shell: string; When: obj -> bool }

[<Emit("new URL($0.url).hostname")>]
let private requestHost (request: WorkerRequest) : string = jsNative

/// Serve a specific shell asset (e.g. "/rhyming.html") for this request's origin.
[<Emit("$0.ASSETS.fetch(new Request(new URL($2, $1.url)))")>]
let private fetchShell (env: obj) (request: WorkerRequest) (shell: string) : JS.Promise<WorkerResponse> = jsNative


/// Response helpers
let jsonResponse (body: string) (status: int) : WorkerResponse =
    let options = createObj [
        "status" ==> status
        "headers" ==> createObj [
            "Content-Type" ==> "application/json"
            "Access-Control-Allow-Origin" ==> "*"
        ]
    ]
    WorkerResponse.create(body, options)

let okJson body = jsonResponse body 200

/// Answer 200 with an endpoint's declared Response. `encode` is that endpoint's generated encoder
/// (Encode.<endpoint>Response), so the body is the type the client's generated decoder reads and
/// a key cannot be misspelt or left out. A refusal, a redirect, a cookie or a stream is still a
/// WorkerResponse the handler makes itself.
let answer (encode: 'res -> JsonValue) (value: 'res) : WorkerResponse =
    okJson (Encode.toString 0 (encode value))

let jsonResponseWithCookie (body: string) (status: int) (cookie: string) : WorkerResponse =
    let options = createObj [
        "status" ==> status
        "headers" ==> createObj [
            "Content-Type" ==> "application/json"
            "Access-Control-Allow-Origin" ==> "*"
            "Set-Cookie" ==> cookie
        ]
    ]
    WorkerResponse.create(body, options)

let okJsonWithCookie body cookie = jsonResponseWithCookie body 200 cookie
let unauthorized () = jsonResponse """{"error":"Unauthorized"}""" 401
let forbidden () = jsonResponse """{"error":"Forbidden"}""" 403
let notFound () = jsonResponse """{"error":"Not found"}""" 404
/// 413 for an over-cap request body — returned by the bounded-JSON-body guard before generated dispatch.
let payloadTooLarge () = jsonResponse """{"error":"Request body too large"}""" 413

[<Emit("(function(r,c){ var h = new Headers(r.headers); if (!h.has('Set-Cookie')) { h.append('Set-Cookie', c); return new Response(r.body, { status: r.status, headers: h }); } return r; })($0,$1)")>]
let private attachCookieIfAbsent (resp: WorkerResponse) (cookie: string) : WorkerResponse = jsNative

/// Send a renewed or rotated session back with a response, whoever made it: the handler's own answer,
/// or one made before the handler ran (Hedge.Access's 413 for a body over its limit, its 400 for one
/// that does not decode), so a session needing renewal isn't left on its old credential. Adds the
/// replacement as a Set-Cookie only when there is one AND the response doesn't already carry a cookie,
/// so it is safe to wrap any response with.
let withReplacementCookie (replacement: string option) (resp: WorkerResponse) : WorkerResponse =
    match replacement with
    | Some c -> attachCookieIfAbsent resp c
    | None -> resp
let badRequest msg =
    let body = Encode.object [ "error", Encode.string msg ] |> Encode.toString 0
    jsonResponse body 400
/// The value a client put into a path as one part (Hedge.Http.pathPart). None when the part is not a
/// valid encoding.
let pathValue (part: string) : string option =
    try Some (decodeUri part) with _ -> None

/// Hand a generated handler the value of its path argument. A part that is not a valid encoding is a
/// malformed request, whichever handler it was for. The framework's own routes (sign-in, blobs, admin)
/// read their paths themselves and do not come through here.
let withPathValue (part: string) (handle: string -> JS.Promise<WorkerResponse>) : JS.Promise<WorkerResponse> =
    match pathValue part with
    | Some value -> handle value
    | None -> promise { return badRequest "Malformed path" }

let serverError msg =
    let body = Encode.object [ "error", Encode.string msg ] |> Encode.toString 0
    jsonResponse body 500

/// GET /admin/logout — clears the browser's stored admin key, then returns to
/// the key prompt. The admin SPA is a static asset and the key lives in
/// localStorage, so the worker can't clear it directly; instead it serves a
/// tiny page that does, then redirects to /admin (which now shows the login
/// field, the key being empty). This is the sign-out for tenants without the
/// browser extension (articles, music) — there's no other way to swap keys.
let logoutResponse () : WorkerResponse =
    let body =
        "<!doctype html><meta charset=\"utf-8\"><title>Signed out</title>"
        + "<script>try{localStorage.removeItem('adminKey')}catch(e){}"
        + "location.replace('/admin')</script>"
        + "<noscript>Signed out. <a href=\"/admin\">Continue</a></noscript>"
    let options = createObj [
        "status" ==> 200
        "headers" ==> createObj [
            "Content-Type" ==> "text/html; charset=utf-8"
            "Cache-Control" ==> "no-store"
        ]
    ]
    WorkerResponse.create(body, options)

/// 302 redirect, attaching Set-Cookie only when there is one to set. Guest bootstrap/renewal/adoption
/// yields a replacement cookie sometimes (fresh/renewed/adopted) and None when the existing signed
/// credential is still good — re-setting it needlessly is avoided.
let redirectResponseOpt (url: string) (cookie: string option) : WorkerResponse =
    let headers = [ "Location" ==> url ]
    let headers = match cookie with Some c -> headers @ [ "Set-Cookie" ==> c ] | None -> headers
    let options = createObj [
        "status" ==> 302
        "headers" ==> createObj headers
    ]
    WorkerResponse.create("", options)

let redirectResponse (url: string) (cookie: string) : WorkerResponse = redirectResponseOpt url (Some cookie)

let corsPreflightResponse () : WorkerResponse =
    let options = createObj [
        "status" ==> 204
        "headers" ==> createObj [
            "Access-Control-Allow-Origin" ==> "*"
            "Access-Control-Allow-Methods" ==> "GET, POST, PUT, DELETE, OPTIONS"
            "Access-Control-Allow-Headers" ==> "Content-Type, X-Admin-Key"
        ]
    ]
    WorkerResponse.create("", options)

let validationErrorResponse (errors: ValidationError list) =
    let body =
        Encode.object [
            "errors", Encode.list (errors |> List.map (fun e ->
                Encode.object [
                    "field", Encode.string e.Field
                    "message", Encode.string e.Message
                ]))
        ] |> Encode.toString 0
    jsonResponse body 422

// ============================================================
// createWorker — framework entry point
// ============================================================

/// Outcome of a completed OAuth round trip.
type OAuthComplete = {
    RedirectUrl: string
    /// Set when the provider account is already known to a different guest.
    /// The browser is re-cookied to that guest, so a second machine joins the
    /// existing identity set rather than starting a parallel one.
    AdoptGuestId: string option
}

type OAuthConfig = {
    Secret: string
    /// Bespoke (non-OIDC) providers: github, facebook. Name → client id/secret.
    Providers: Map<string, {| ClientId: string; ClientSecret: string |}>
    /// Config-driven OpenID Connect providers (google, microsoft, linkedin, or any issuer). Name →
    /// registration (preset / explicit endpoints / issuer-discovery + creds). Resolved to a
    /// ProviderConfig at login/callback via Hedge.Oidc.toProviderConfig.
    OidcProviders: Map<string, Hedge.Oidc.OidcRegistration>
    /// Called by /api/auth/me. App resolves guest → JSON string (or None for anon).
    ResolveIdentity: D1Database -> string -> JS.Promise<string option>
    OnOAuthComplete: D1Database -> R2Bucket -> string -> obj -> string -> JS.Promise<OAuthComplete>
    /// Passwordless email magic-link sender. None ⇒ email sign-in is off (routes 404, UI omits it). The
    /// from-address is baked into the sender closure (Email.selectSender), so it isn't a field here.
    SendEmail: Hedge.Email.EmailSender option
}

/// The part of an OAuthConfig that a deployment sets and no host writes: the secret that signs
/// sign-in state and email links, the providers it holds credentials for, and its email sender. The
/// rest of the config is the two hooks, which an identity layer provides.
type SignIn = {
    Secret: string
    Providers: Map<string, {| ClientId: string; ClientSecret: string |}>
    OidcProviders: Map<string, Hedge.Oidc.OidcRegistration>
    SendEmail: Hedge.Email.EmailSender option
}

/// A deployment's sign-in settings, read off the Worker env under the framework's names: OAUTH_SECRET;
/// <NAME>_CLIENT_ID and <NAME>_CLIENT_SECRET for GITHUB (a bespoke provider) and for GOOGLE, MICROSOFT
/// and LINKEDIN (OpenID Connect presets); the email sender as Hedge.Email.senderFromEnv reads it. A
/// provider with no credentials is named here and offered nowhere: /api/auth/providers leaves it out
/// and its login is refused. So which providers a site has is which secrets it holds, and dropping
/// one is deleting a secret. A host that wants other providers, or other names, fills the record itself.
let signInFromEnv (env: obj) : SignIn =
    let preset (name: string) (clientId: string) (clientSecret: string) : string * Hedge.Oidc.OidcRegistration =
        name, { Preset = Some name; Issuer = None; AuthorizeUrl = None; TokenUrl = None; UserinfoUrl = None; Scopes = None
                ClientId = clientId; ClientSecret = clientSecret }
    { Secret = env?OAUTH_SECRET
      Providers = Map.ofList [ "github", {| ClientId = env?GITHUB_CLIENT_ID; ClientSecret = env?GITHUB_CLIENT_SECRET |} ]
      OidcProviders =
        Map.ofList [
            preset "google" env?GOOGLE_CLIENT_ID env?GOOGLE_CLIENT_SECRET
            preset "microsoft" env?MICROSOFT_CLIENT_ID env?MICROSOFT_CLIENT_SECRET
            preset "linkedin" env?LINKEDIN_CLIENT_ID env?LINKEDIN_CLIENT_SECRET
        ]
      SendEmail = Hedge.Email.senderFromEnv env }

/// Resolve a login provider name to its (config, creds) — bespoke first, then an OIDC registration
/// (which discovers/builds its ProviderConfig). None when unknown or missing credentials.
let internal resolveOAuthProvider (oauth: OAuthConfig) (name: string)
    : JS.Promise<(OAuth.ProviderConfig * {| ClientId: string; ClientSecret: string |}) option> =
    promise {
        let present (s: string) = not (isNull (box s)) && s <> ""
        match OAuth.providers.TryFind name, oauth.Providers.TryFind name with
        | Some cfg, Some creds when present creds.ClientId && present creds.ClientSecret -> return Some (cfg, creds)
        | _ ->
            match oauth.OidcProviders.TryFind name with
            | Some reg when present reg.ClientId && present reg.ClientSecret ->
                let! cfg = Hedge.Oidc.toProviderConfig name reg
                return Some (cfg, {| ClientId = reg.ClientId; ClientSecret = reg.ClientSecret |})
            | _ -> return None
    }

/// C4 — which R2 key prefixes are PRIVATE: objects under them are never served through the
/// generic public /blobs/ route (a feature owns a dedicated, isolated route for them, e.g.
/// blog's snapshot archive). The public route decodes the key once, then denies any whole
/// private-prefix match. A content feature supplies its prefix; the consuming app configures
/// the policy. `{ PrivatePrefixes = [] }` = nothing private (the default for apps without such
/// a feature; the framework knows no feature-specific directory name).
type BlobServingPolicy = { PrivatePrefixes: string list }

type WorkerConfig = {
    Routes: WorkerRequest -> obj -> ExecutionContext -> JS.Promise<WorkerResponse> option
    Admin: (WorkerRequest -> obj -> Route -> JS.Promise<WorkerResponse> option) option
    OAuth: (obj -> OAuthConfig) option
    /// Signed-guest-cookie policy, bound per request from env (audience = request host). `None` for
    /// deployments with no guest identity (they acquire no secret requirement). Built LAZILY inside
    /// each guest route so a missing/short GUEST_SECRET fails only guest operations, not content
    /// reads. Independent of OAuth: a host with no providers still issues/verifies signed guests.
    GuestSession: (obj -> WorkerRequest -> Hedge.GuestSession.Deps) option
    /// Public comment-image uploads are separate from session support. Authenticated/private
    /// contribution hosts leave this false and own their upload routes.
    AllowGuestUploads: bool
    /// Extra client views mounted on other hosts of this same deploy (default []).
    Mounts: Mount list
    /// R2 key prefixes never served through the public /blobs/ route (C4). See BlobServingPolicy.
    BlobServing: BlobServingPolicy
    /// Cron handler (C6). `None` ⇒ inert — the `scheduled` export fires nothing without a
    /// `[triggers]` crons block in wrangler.toml. A generic hook: the framework carries no
    /// knowledge of what any deployment schedules.
    Scheduled: (ScheduledController -> obj -> ExecutionContext -> JS.Promise<unit>) option
}

/// A host with a per-request upload switch leaves AllowGuestUploads false
/// and calls this from Routes after its guard. Keep the same cookie, size,
/// MIME, renewal and ownership policy as the always-enabled route.
let guestUpload (require: WorkerRequest -> JS.Promise<RequireResult>) (blobs: R2Bucket) request =
    promise {
        let! required = require request
        match required with
        | Rejected -> return unauthorized ()
        | Accepted a -> return! handleGuestBlobUpload request blobs a.GuestId a.Replacement
    }

let isHttps (request: WorkerRequest) = ((createUrl request.url)?protocol |> unbox<string>) = "https:"

// Site has already stripped its validated mount for routing. Preserve it
// for outbound auth URLs. Plain Router workers have no such mount.
let private publicBase (env: obj) (request: WorkerRequest) =
    let origin: string = (createUrl request.url)?origin
    origin + (Option.ofObj (env?HedgeMount: string) |> Option.defaultValue "")

let private callback env request provider =
    sprintf "%s/api/auth/%s/callback" (publicBase env request) provider

let private completionPath (env: obj) (path: string) =
    let prefix = Option.ofObj (env?HedgeMount: string) |> Option.defaultValue ""
    if path.StartsWith("/") && not (path.StartsWith("//")) && path <> prefix
       && not (path.StartsWith(prefix + "/")) && not (path.StartsWith(prefix + "?"))
       && not (path.StartsWith(prefix + "#")) then prefix + path
    else path

/// Includes identity lifecycle routes dispatched by the host.
let internal isGuestRoute request =
    match parseRoute request with
    | GET path | POST path | PUT path | DELETE path ->
        path.StartsWith("/api/auth/") || path = "/api/blobs/guest"
    | OPTIONS _ -> false

let createWorker (config: WorkerConfig) =
    {| fetch = fun (request: WorkerRequest) (env: obj) (ctx: ExecutionContext) ->
        promise {
            let route = parseRoute request

            // 1. CORS preflight
            match route with
            | OPTIONS _ ->
                return corsPreflightResponse ()
            | _ ->

            // 1b. Admin sign-out: clear the stored key, bounce to /admin.
            match route with
            | GET path when matchPath "/admin/logout" path = Some (Exact "/admin/logout") ->
                return logoutResponse ()
            | _ ->

            // 2. Admin routes
            match config.Admin |> Option.bind (fun f -> f request env route) with
            | Some p -> return! p
            | None ->

            // 3. Auth routes (/api/auth/*)
            let oauthCfg = config.OAuth |> Option.map (fun f -> f env)

            match route with
            | GET path when matchPath "/api/auth/me" path = Some (Exact "/api/auth/me") ->
                match config.GuestSession with
                | None ->
                    // No guest identity configured on this deployment → anonymous, no cookie set.
                    return okJson """{"guest":null}"""
                | Some guestOf ->
                    // Bootstrap: verify the signed cookie, mint a fresh signed guest if none is
                    // acceptable, renew if due. resolveOrBootstrap carries the replacement (if any).
                    let! boot = resolveOrBootstrap (guestOf env request) (readCookie request)
                    let attach body =
                        let response =
                            match boot.Replacement with
                            | Some c -> okJsonWithCookie body c
                            | None -> okJson body
                        response?headers?set("Cache-Control", "private, no-store") |> ignore
                        response
                    if boot.IsNew then
                        // A brand-new guest is not revealed to the client — identity is established
                        // but the id stays in the httpOnly cookie only (unchanged /api/auth/me shape).
                        return attach """{"guest":null}"""
                    else
                        match oauthCfg with
                        | Some oauth ->
                            let db : D1Database = env?DB
                            let! identityJson = oauth.ResolveIdentity db boot.GuestId
                            match identityJson with
                            | Some json ->
                                return attach (sprintf """{"guest":{"guestId":"%s","identity":%s}}""" boot.GuestId json)
                            | None ->
                                return attach """{"guest":null}"""
                        | None ->
                            return attach """{"guest":null}"""
            | _ ->

            // Browser logout is a same-origin POST, separate from account disconnection.
            match route with
            | POST path when path = "/api/auth/logout" ->
                let url = createUrl request.url
                let origin : string = url?origin
                if getHeader request "Origin" <> origin then
                    return jsonResponse "{\"error\":\"Same-origin request required\"}" 403
                else
                    let secure = isHttps request
                    let response = okJsonWithCookie "{\"ok\":true}" (expiredCookie secure)
                    response?headers?set("Cache-Control", "no-store") |> ignore
                    return response
            | _ ->

            // Which providers can actually complete a login: known to the
            // framework AND carrying credentials. Clients render their sign-in
            // options from this, so dropping a provider is deleting a secret
            // rather than a redeploy.
            match route with
            | GET path when matchPath "/api/auth/providers" path = Some (Exact "/api/auth/providers") ->
                let configured =
                    match oauthCfg with
                    | None -> []
                    | Some oauth ->
                        let hasCreds (id: string) (secret: string) =
                            not (isNull id) && id <> "" && not (isNull secret) && secret <> ""
                        // Bespoke (github/facebook): known to the framework AND carrying credentials.
                        let bespoke =
                            oauth.Providers |> Map.toList
                            |> List.filter (fun (name, creds) ->
                                OAuth.providers.ContainsKey name && hasCreds creds.ClientId creds.ClientSecret)
                            |> List.map fst
                        // Config-driven OIDC (google/microsoft/linkedin/…): any registration with creds.
                        let oidc =
                            oauth.OidcProviders |> Map.toList
                            |> List.filter (fun (_, reg) -> hasCreds reg.ClientId reg.ClientSecret)
                            |> List.map fst
                        // Passwordless email is a pseudo-provider, listed only when a sender is configured.
                        let email = if oauth.SendEmail.IsSome then [ "email" ] else []
                        bespoke @ oidc @ email
                let body =
                    configured
                    |> List.map (sprintf "\"%s\"")
                    |> String.concat ","
                    |> sprintf """{"providers":[%s]}"""
                return okJson body
            | _ ->

            match route, oauthCfg with
            | GET path, Some oauth when matchPath "/api/auth/:id/login" path |> Option.isSome ->
                let providerName = match (matchPath "/api/auth/:id/login" path).Value with WithParam (_, p) -> p | Exact _ -> ""
                let! resolved = resolveOAuthProvider oauth providerName
                match resolved with
                | Some (providerCfg, creds) ->
                    match config.GuestSession with
                    | None -> return serverError "Guest signing is not configured"
                    | Some guestOf ->
                        // Bootstrap the guest (mint a signed one if none), then bind its id into the
                        // HMAC-signed OAuth state so the callback can require the same subject.
                        let! boot = resolveOrBootstrap (guestOf env request) (readCookie request)
                        let returnTo = getQueryParam request.url "returnTo"
                        let returnTo = OAuth.safeReturnPath returnTo
                        let! state = OAuth.generateState oauth.Secret boot.GuestId returnTo
                        let redirectUri = callback env request providerName
                        let authUrl = OAuth.generateAuthUrl providerCfg creds.ClientId redirectUri state
                        return redirectResponseOpt authUrl boot.Replacement
                | _ ->
                    return badRequest (sprintf "Unknown provider: %s" providerName)

            | GET path, Some oauth when matchPath "/api/auth/:id/callback" path |> Option.isSome ->
                let providerName = match (matchPath "/api/auth/:id/callback" path).Value with WithParam (_, p) -> p | Exact _ -> ""
                let! resolved = resolveOAuthProvider oauth providerName
                match resolved with
                | Some (providerCfg, creds) ->
                    match config.GuestSession with
                    | None -> return serverError "Guest signing is not configured"
                    | Some guestOf ->
                        let deps = guestOf env request
                        // The callback must run under an accepted (signed / bridge-upgraded) credential
                        // — never sign a callback's unverified subject. It is not a bootstrap route.
                        let! required = requireGuest deps (readCookie request)
                        let providerError = getQueryParam request.url "error"
                        let code = getQueryParam request.url "code"
                        let stateParam = getQueryParam request.url "state"
                        if not (isNull providerError) && providerError <> "" then
                            // The provider redirected back with an error instead of a code (denied consent,
                            // an unauthorized scope, a not-yet-approved product, …). Surface it so the
                            // failure is diagnosable rather than the opaque "Missing code parameter".
                            let desc = getQueryParam request.url "error_description"
                            return badRequest (sprintf "%s login failed: %s%s" providerName providerError (if isNull desc || desc = "" then "" else " — " + desc))
                        elif isNull code || code = "" then
                            return badRequest "Missing code parameter"
                        elif isNull stateParam || stateParam = "" then
                            return badRequest "Missing state parameter"
                        else
                            let! stateResult = OAuth.verifyState oauth.Secret stateParam
                            match stateResult with
                            | Error err ->
                                return badRequest (sprintf "Invalid state: %s" err)
                            | Ok (stateGuestId, returnTo) ->
                                match required with
                                | Rejected ->
                                    // In-flight login whose guest cookie expired or fell to a cutover
                                    // between start and callback — the flow must be restarted.
                                    return badRequest "Session expired during login; please retry"
                                | Accepted a ->
                                    if stateGuestId <> a.GuestId then
                                        return badRequest "State mismatch"
                                    else
                                        let redirectUri = callback env request providerName
                                        let! accessToken = OAuth.exchangeCode providerCfg code redirectUri creds.ClientId creds.ClientSecret
                                        let! userInfo = OAuth.fetchUserinfo providerCfg accessToken
                                        // OIDC requires a subject; reject a missing/empty provider_user_id
                                        // rather than resolve everyone to the shared ("provider","") account.
                                        if System.String.IsNullOrEmpty userInfo.ProviderUserId then
                                            return badRequest (sprintf "%s did not return a user identifier" providerName)
                                        else
                                            let db : D1Database = env?DB
                                            let blobs : R2Bucket = env?BLOBS
                                            let! completion = oauth.OnOAuthComplete db blobs a.GuestId (box userInfo) returnTo
                                            // Adoption is the privileged re-sign: issue a signed cookie for
                                            // the adopted subject, but only after OnOAuthComplete's verified
                                            // provider-ownership check. Otherwise carry any renewal cookie.
                                            let! cookie =
                                                match completion.AdoptGuestId with
                                                | Some adopted -> promise { let! c = adopt deps adopted in return Some c }
                                                | None -> promise { return a.Replacement }
                                            return redirectResponseOpt (completionPath env completion.RedirectUrl) cookie
                | _ ->
                    return badRequest (sprintf "Unknown provider: %s" providerName)

            // Passwordless email magic-link. POST requests a link bound to THIS browser's guest; GET
            // verifies it under the SAME guest and joins the OAuth callback's adopt/merge/activate path.
            // ABUSE NOTE: POST can be driven by any client, so enabling email also enables sending mail to
            // arbitrary addresses. Put a rate limit in front of it before enabling a real sender —
            // Cloudflare WAF rate-limiting on /api/auth/email (by IP) and/or Turnstile is the edge control;
            // a per-email+IP D1 throttle is the server-side follow-up (see the auth plan's deferred list).
            | POST path, Some oauth when matchPath "/api/auth/email" path = Some (Exact "/api/auth/email") ->
                match oauth.SendEmail, config.GuestSession with
                | Some sendEmail, Some guestOf ->
                    // Anyone may ask, so what they may send is small: an address and a path to return to.
                    let! bodyText = readBodyCapped request 4096
                    if isNull (box bodyText) then return payloadTooLarge () else
                    // Guard the parse: a malformed body is a 400, not a 500.
                    let parsed = try Some (JS.JSON.parse bodyText) with _ -> None
                    match parsed with
                    | None -> return badRequest "Invalid request body"
                    | Some p ->
                        let emailRaw : string = p?email
                        if isNull (box emailRaw) || emailRaw.Trim() = "" then
                            return badRequest "Missing email"
                        else
                            // Normalize (dedup is exact-string on (provider, provider_user_id)) and validate:
                            // must have '@', no '|' (the token delimiter), no whitespace (space/tab/newline).
                            let email = emailRaw.Trim().ToLowerInvariant()
                            if not (email.Contains "@") || email.Contains "|" || email |> Seq.exists System.Char.IsWhiteSpace then
                                return badRequest "Invalid email"
                            else
                                let returnToRaw : string = p?returnTo
                                let returnTo = OAuth.safeReturnPath returnToRaw
                                // Bind the link to this browser's guest (bootstrapping one if needed) so verify
                                // can require the same guest — the CSRF/adoption protection the OAuth state gives.
                                let! boot = resolveOrBootstrap (guestOf env request) (readCookie request)
                                let! token = Hedge.Email.generateEmailToken oauth.Secret boot.GuestId email returnTo 900
                                let link = sprintf "%s/api/auth/email/verify?token=%s" (publicBase env request) (JS.encodeURIComponent token)
                                let msg : Hedge.Email.EmailMessage =
                                    {| To = email
                                       Subject = "Your sign-in link"
                                       Html = sprintf "<p>Click to sign in:</p><p><a href=\"%s\">Sign in</a></p><p>This link expires in 15 minutes and opens in this browser. If you didn't request it, ignore this email.</p>" link
                                       Text = sprintf "Sign in: %s\n\nThis link expires in 15 minutes and opens in this browser. If you didn't request it, ignore this email." link |}
                                let! sent = sendEmail msg
                                match sent with
                                | Ok () ->
                                    let body = """{"sent":true}"""
                                    return (match boot.Replacement with Some c -> okJsonWithCookie body c | None -> okJson body)
                                | Error e ->
                                    JS.console.error ("magic-link send failed: " + e)
                                    return serverError "Could not send sign-in email"
                | _ -> return notFound ()

            | GET path, Some oauth when matchPath "/api/auth/email/verify" path = Some (Exact "/api/auth/email/verify") ->
                match oauth.SendEmail, config.GuestSession with
                | Some _, Some guestOf ->
                    let token = getQueryParam request.url "token"
                    if isNull token || token = "" then return badRequest "Missing token"
                    else
                        let! verified = Hedge.Email.verifyEmailToken oauth.Secret token
                        match verified with
                        | Error err -> return badRequest (sprintf "Invalid sign-in link: %s" err)
                        | Ok v ->
                            let deps = guestOf env request
                            // Require the SAME guest the link was issued to (the OAuth-state analogue). A link
                            // opened in a different browser carries a different guest and is refused — without
                            // this, opening an attacker's link in a victim's browser would move the victim's
                            // identities into the attacker's guest via OnOAuthComplete's adoption.
                            let! required = requireGuest deps (readCookie request)
                            match required with
                            | Rejected -> return badRequest "Sign-in session expired; request a new link"
                            | Accepted a ->
                                if a.GuestId <> v.GuestId then
                                    return badRequest "Open the sign-in link in the same browser you requested it from"
                                else
                                    let localPart = let at = v.Email.IndexOf '@' in if at > 0 then v.Email.Substring(0, at) else v.Email
                                    let userInfo : OAuth.UserInfo =
                                        { Name = localPart; PictureUrl = ""; Email = Some v.Email
                                          ProviderUserId = v.Email; Provider = "email" }
                                    let db : D1Database = env?DB
                                    let blobs : R2Bucket = env?BLOBS
                                    let! completion = oauth.OnOAuthComplete db blobs a.GuestId (box userInfo) v.ReturnTo
                                    let! cookie =
                                        match completion.AdoptGuestId with
                                        | Some adopted -> promise { let! c = adopt deps adopted in return Some c }
                                        | None -> promise { return a.Replacement }
                                    return redirectResponseOpt (completionPath env completion.RedirectUrl) cookie
                | _ -> return notFound ()

            | _ ->

            // 4. WebSocket upgrade
            match route with
            | GET path when matchPath "/api/events" path = Some (Exact "/api/events")
                          && isWebSocketUpgrade request ->
                let events : DurableObjectNamespace = env?EVENTS
                // Which events to listen to: the topic, the same word the publishing side uses
                // (Hedge.Events.broadcast). What a topic is belongs to whoever publishes on it (a
                // blog item's id, say). `itemId` is the name this parameter had when Blog was the
                // only publisher; a client already out (a cached page, a shell bundled into a
                // phone app) still sends it, so it is read when there is no `topic`.
                let named (key: string) =
                    match getQueryParam request.url key with
                    | v when isNull v || v = "" -> None
                    | v -> Some v
                let topic = named "topic" |> Option.orElseWith (fun () -> named "itemId")
                // An app that binds no event hub has no such route. (Without this the lookup
                // below threw on the missing binding and the visitor got a 500.)
                if isNull (box events) then
                    return notFound ()
                else
                    match topic with
                    | None -> return badRequest "Missing topic query parameter"
                    | Some topic ->
                        let doId = events.idFromName(topic)
                        return! events.get(doId).fetch(request)
            | _ ->

            // 5. Blob routes
            match route with
            | POST path when matchPath "/api/blobs" path = Some (Exact "/api/blobs") ->
                let legacy () =
                    let provided = getHeader request "X-Admin-Key"
                    provided <> "" && provided = env?ADMIN_KEY
                match Assertion.requireOwner env legacy with
                | Assertion.Granted ->
                    let blobs : R2Bucket = env?BLOBS
                    return! handleBlobUpload request blobs
                | Assertion.Forbidden -> return forbidden ()
                | Assertion.Unauthorized -> return unauthorized ()
            | POST "/api/blobs/guest" when config.AllowGuestUploads ->
                match config.GuestSession with
                | None -> return unauthorized ()
                | Some guestOf ->
                    return! guestUpload (fun r -> requireGuest (guestOf env r) (readCookie r)) env?BLOBS request
            | GET path when path.StartsWith("/blobs/") ->
                let blobs : R2Bucket = env?BLOBS
                let key = decodeUri (path.Substring(7))
                // C4: objects under a configured PRIVATE prefix (e.g. blog's "archive/" snapshot
                // HTML) must NEVER be served through this generic public route (raw bytes, no
                // isolation) — only via the feature's own dedicated route. Check AFTER decoding,
                // so an encoded key (…/archive%2F…) can't slip past. This route runs before
                // config.Routes, so an app-level guard cannot cover it; the policy does. The
                // framework knows no feature directory name — the app configures the prefixes.
                if config.BlobServing.PrivatePrefixes |> List.exists (fun p -> key.StartsWith(p)) then
                    return notFound ()
                else
                    return! handleBlobServe key blobs
            | _ ->

            // 6. App routes (generated)
            match config.Routes request env ctx with
            | Some p -> return! p
            | None ->

            // 7. SPA fallback — delegate to Cloudflare Assets for non-API GET.
            //    A mounted host is served its own shell; everything else the default.
            match route with
            | GET path ->
                let matches (m: Mount) =
                    m.When env &&
                    match m.On with
                    | OnHost h -> requestHost request = h
                    | OnPath p -> path = p || path.StartsWith(p + "/")
                match config.Mounts |> List.tryFind matches with
                | Some m -> return! fetchShell env request m.Shell
                | None -> return! fetchFromAssets env request
            | _ ->
                return notFound ()
        }
       // Literal 3-arg lambda (like fetch) so Fable emits an uncurried scheduled(c,e,ctx); a
       // point-free value would bind only the controller. Inert unless config.Scheduled is Some AND
       // wrangler.toml declares a [triggers] crons block (C6).
       scheduled = fun (controller: ScheduledController) (env: obj) (ctx: ExecutionContext) ->
        promise {
            match config.Scheduled with
            | Some handler -> return! handler controller env ctx
            | None -> return ()
        }
    |}
