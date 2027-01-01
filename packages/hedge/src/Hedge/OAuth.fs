module Hedge.OAuth

open Fable.Core
open Fable.Core.JsInterop
open Hedge.Workers

/// Normalize a same-site absolute path before signing it or navigating to it. Never accept an
/// external/protocol-relative URL, backslash/control-character ambiguity or state delimiter.
[<Emit("""((value) => {
  if (typeof value !== 'string' || !value.startsWith('/') || value.startsWith('//') || /[\\\x00-\x20\x7f|]/.test(value)) return '/';
  try {
    const url = new URL(value, 'https://hedge.invalid');
    if (url.origin !== 'https://hedge.invalid' || url.pathname.startsWith('//')) return '/';
    return url.pathname + url.search + url.hash;
  } catch (_) { return '/'; }
})($0)""")>]
let private normalizeReturnPath (value: string) : string = jsNative

let safeReturnPath (value: string) : string = normalizeReturnPath value

/// Normalized user info from any OAuth provider.
type UserInfo = {
    Name: string
    PictureUrl: string
    Email: string option
    ProviderUserId: string
    Provider: string
}

/// Provider-specific OAuth configuration.
type ProviderConfig = {
    AuthorizeUrl: string
    TokenUrl: string
    UserinfoUrl: string
    Scopes: string
    ParseUserinfo: obj -> UserInfo
}

// Bespoke provider configs. google + microsoft moved to config-driven OIDC presets (Hedge.Oidc);
// github + facebook are NOT OpenID Connect (custom APIs), so they stay hand-coded here.
let private githubConfig : ProviderConfig = {
    AuthorizeUrl = "https://github.com/login/oauth/authorize"
    TokenUrl = "https://github.com/login/oauth/access_token"
    UserinfoUrl = "https://api.github.com/user"
    Scopes = "read:user user:email"
    ParseUserinfo = fun o ->
        { Name = o?name |> unbox<string> |> fun n -> if isNull n then o?login |> unbox<string> else n
          PictureUrl = o?avatar_url |> unbox<string>
          Email = let e : string = o?email |> unbox in if isNull e then None else Some e
          ProviderUserId = string (o?id |> unbox<int>)
          Provider = "github" }
}

let private facebookConfig : ProviderConfig = {
    AuthorizeUrl = "https://www.facebook.com/v18.0/dialog/oauth"
    TokenUrl = "https://graph.facebook.com/v18.0/oauth/access_token"
    UserinfoUrl = "https://graph.facebook.com/me?fields=id,name,picture.type(large),email"
    Scopes = "public_profile email"
    ParseUserinfo = fun o ->
        { Name = o?name |> unbox<string>
          PictureUrl =
            let pic = o?picture
            if isNull pic then "" else
            let data = pic?data
            if isNull data then "" else data?url |> unbox<string>
          Email = let e : string = o?email |> unbox in if isNull e then None else Some e
          ProviderUserId = o?id |> unbox<string>
          Provider = "facebook" }
}

/// Bespoke (non-OIDC) providers. OpenID Connect IdPs (google, microsoft, linkedin, …) are registered
/// per-host as config-driven `Hedge.Oidc.OidcRegistration`s instead of appearing here.
let providers : Map<string, ProviderConfig> =
    Map.ofList [
        "github", githubConfig
        "facebook", facebookConfig
    ]

// ============================================================
// State token — HMAC-signed, zero-storage
// ============================================================

/// Generate a signed state token: base64url(timestamp|guestId|returnTo|hmac)
let generateState (secret: string) (guestId: string) (returnTo: string) : JS.Promise<string> =
    promise {
        let timestamp = string (epochNow ())
        let payload = sprintf "%s|%s|%s" timestamp guestId returnTo
        let! hmac = hmacSha256 secret payload
        let token = sprintf "%s|%s" payload hmac
        return base64urlEncode token
    }

/// Verify a signed state token. Returns Ok (guestId, returnTo) or Error message.
let verifyState (secret: string) (state: string) : JS.Promise<Result<string * string, string>> =
    promise {
        try
            let decoded = base64urlDecode state
            let parts = decoded.Split('|')
            if parts.Length < 4 then return Error "Invalid state"
            else
                let timestamp = parts.[0]
                let guestId = parts.[1]
                let returnTo = parts.[2]
                let receivedHmac = parts.[3]
                let payload = sprintf "%s|%s|%s" timestamp guestId returnTo
                // Checked as the guest cookie's is (Hedge.Workers.hmacVerify): by WebCrypto, in
                // constant time, and a mac that is not hex fails without throwing.
                let! genuine = hmacVerify secret payload receivedHmac
                if not genuine then
                    return Error "Invalid state signature"
                else
                    let ts = int timestamp
                    let now = epochNow ()
                    if now - ts > 900 then
                        return Error "State token expired"
                    else
                        return Ok (guestId, returnTo)
        with _ ->
            return Error "Invalid state"
    }

// ============================================================
// OAuth protocol — auth URL, code exchange, userinfo fetch
// ============================================================

/// Build the authorization redirect URL for a provider.
let generateAuthUrl
    (provider: ProviderConfig)
    (clientId: string)
    (redirectUri: string)
    (state: string)
    : string =
    sprintf "%s?client_id=%s&redirect_uri=%s&scope=%s&state=%s&response_type=code"
        provider.AuthorizeUrl
        (JS.encodeURIComponent clientId)
        (JS.encodeURIComponent redirectUri)
        (JS.encodeURIComponent provider.Scopes)
        (JS.encodeURIComponent state)

/// Exchange an authorization code for an access token.
let exchangeCode
    (provider: ProviderConfig)
    (code: string)
    (redirectUri: string)
    (clientId: string)
    (clientSecret: string)
    : JS.Promise<string> =
    promise {
        let body =
            sprintf "grant_type=authorization_code&code=%s&redirect_uri=%s&client_id=%s&client_secret=%s"
                (JS.encodeURIComponent code)
                (JS.encodeURIComponent redirectUri)
                (JS.encodeURIComponent clientId)
                (JS.encodeURIComponent clientSecret)
        let options = createObj [
            "method" ==> "POST"
            "headers" ==> createObj [
                "Content-Type" ==> "application/x-www-form-urlencoded"
                "Accept" ==> "application/json"
            ]
            "body" ==> body
        ]
        let! response = fetchRaw provider.TokenUrl options
        if not response.ok then
            let! text = responseText response
            return failwith (sprintf "Token exchange failed (%d): %s" response.status text)
        else
        let! data = responseJson response
        let token : string = data?access_token |> unbox
        if isNull token || token = "" then
            return failwith (sprintf "No access_token in response")
        else
        return token
    }

/// Fetch and normalize user info from the provider.
let fetchUserinfo (provider: ProviderConfig) (accessToken: string) : JS.Promise<UserInfo> =
    promise {
        let options = createObj [
            "headers" ==> createObj [
                "Authorization" ==> sprintf "Bearer %s" accessToken
                "Accept" ==> "application/json"
                "User-Agent" ==> "Hedge"
            ]
        ]
        let! response = fetchRaw provider.UserinfoUrl options
        if not response.ok then
            let! text = responseText response
            return failwith (sprintf "Userinfo fetch failed (%d): %s" response.status text)
        else
        let! data = responseJson response
        return provider.ParseUserinfo data
    }
