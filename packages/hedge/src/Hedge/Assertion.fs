module Hedge.Assertion

open System.Text.RegularExpressions
open Fable.Core
open Fable.Core.JsInterop
open Thoth.Json
open Hedge.Workers

type Role = Owner | SignedIn

type Caller = {
    UserId: string
    Email: string option
    Role: Role
}

// Keep the wire representation separate from the app's union. Seconds must
// survive the Fable boundary without Int32 truncation.
type Claims = {
    iss: string; aud: string; sub: string; iat: float; exp: float
    email: string; role: string; plan: string; capabilities: string array
}

let private decoder =
    Decode.object (fun get ->
        { iss = get.Required.Field "iss" Decode.string
          aud = get.Required.Field "aud" Decode.string
          sub = get.Required.Field "sub" Decode.string
          iat = get.Required.Field "iat" Decode.float
          exp = get.Required.Field "exp" Decode.float
          email = get.Required.Field "email" Decode.string
          role = get.Required.Field "role" Decode.string
          plan = get.Required.Field "plan" Decode.string
          capabilities = get.Required.Field "capabilities" (Decode.array Decode.string) })

let internal slug = Regex(@"^[a-z](?:[a-z0-9-]{0,61}[a-z0-9])?$")
let private token = Regex(@"^[A-Za-z0-9._~-]{1,128}$")
let private email = Regex(@"^(?=[^@]{1,64}@)[a-z0-9!#$%&'*+/=?^_`{|}~-]+(?:\.[a-z0-9!#$%&'*+/=?^_`{|}~-]+)*@[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?(?:\.[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?)+$")
let private https = Regex(@"^https://[A-Za-z0-9](?:[A-Za-z0-9-]{0,61}[A-Za-z0-9])?(?:\.[A-Za-z0-9](?:[A-Za-z0-9-]{0,61}[A-Za-z0-9])?)*(?::[0-9]{1,5})?(?:[/?#][\x21-\x7E]*)?$")

[<Emit("URL.canParse($0)")>]
let private urlValid (s: string) : bool = jsNative
// Whole seconds, up to the last one of the year 9999.
[<Emit("Number.isSafeInteger($0) && $0 >= 0 && $0 <= 253402300799")>]
let private seconds (s: float) : bool = jsNative
[<Emit("Number.isFinite($0)")>]
let private finite (s: float) : bool = jsNative

let decodeClaims value =
    match Decode.fromValue "" decoder value with
    | Ok c when c.iss.Length <= 2048 && https.IsMatch c.iss && urlValid c.iss
                && not (c.iss.EndsWith("/") || c.iss.Contains("?") || c.iss.Contains("#"))
                && c.email.Length <= 254 && slug.IsMatch c.aud && token.IsMatch c.sub && email.IsMatch c.email
                && seconds c.iat && seconds c.exp && c.exp > c.iat
                && (c.role = "owner" || c.role = "signed-in") && slug.IsMatch c.plan
                && Array.forall (fun (name: string) -> slug.IsMatch name) c.capabilities -> Some c
    | _ -> None

[<Emit("Uint8Array.from($0, c => c.charCodeAt(0))")>]
let private bytes (binary: string) : obj = jsNative
[<Emit("new TextDecoder('utf-8', {fatal:true}).decode($0)")>]
let private utf8 (data: obj) : string = jsNative
[<Emit("crypto.subtle.importKey('jwk', $0, {name:'ECDSA', namedCurve:'P-256'}, false, ['verify'])")>]
let private importKey (jwk: obj) : JS.Promise<obj> = jsNative
[<Emit("crypto.subtle.verify({name:'ECDSA', hash:'SHA-256'}, $0, $1, new TextEncoder().encode($2))")>]
let private verifySignature (key: obj) (signature: obj) (input: string) : JS.Promise<bool> = jsNative
[<Emit("$1 in $0")>]
let private has (value: obj) (name: string) : bool = jsNative

let private part = Regex("^[A-Za-z0-9_-]+$")
let private coordinate = Regex("^[A-Za-z0-9_-]{43}$")

let private matches (pattern: Regex) (value: obj) =
    match value with
    | :? string as s -> pattern.IsMatch s
    | _ -> false

let private compact (assertion: string) =
    let json = base64urlDecode >> bytes >> utf8 >> JS.JSON.parse
    try
        match assertion.Split('.') with
        | [| h; p; s |] when part.IsMatch h && part.IsMatch p && part.IsMatch s ->
            Some (json h, json p, base64urlDecode s, h + "." + p)
        | _ -> None
    with _ -> None

let private checkHeader (header: obj) =
    if isNull header || header?alg <> "ES256" then Error "wrong-alg"
    elif header?typ <> "saasaas-assertion+jwt" then Error "wrong-typ"
    elif not (matches token header?kid) then Error "no-kid"
    elif has header "crit" then Error "critical-extension"
    else Ok (header?kid : string)

// Validate the whole set, but import only the named point. Ignore extra JWK
// fields as the v1 schema does. A bad future point mustn't break today's key.
let private signingKey (env: obj) (kid: string) =
    let valid (k: obj) =
        k?kty = "EC" && k?crv = "P-256" && not (has k "d")
        && k?alg = "ES256" && k?``use`` = "sig" && matches token k?kid
        && matches coordinate k?x && matches coordinate k?y
    try
        let keys: obj array =
            match (env?SAASAAS_ASSERTION_KEYS : obj) with
            | :? string as text -> (JS.JSON.parse text)?keys
            | _ -> [||]
        if JS.Constructors.Array.isArray keys && Array.forall valid keys
           && (Array.distinctBy (fun k -> k?kid : string) keys).Length = keys.Length then
            keys |> Array.tryFind (fun k -> k?kid = kid)
                 |> Option.map (fun k -> box {| kty = "EC"; crv = "P-256"; x = k?x; y = k?y |})
        else None
    with _ -> None

let private checkClaims now (env: obj) payload =
    match decodeClaims payload with
    | None -> Error "bad-claims"
    | Some c when c.iss <> env?SAASAAS_ISSUER -> Error "wrong-issuer"
    | Some c when c.aud <> env?SAASAAS_INSTANCE_ID -> Error "wrong-audience"
    // Every comparison with NaN is false, so an unreadable clock is refused by name.
    | Some c when not (finite now) || c.iat > now + 30. -> Error "issued-in-the-future"
    | Some c when now >= c.exp + 30. -> Error "expired"
    | Some c when c.exp - c.iat > 60. -> Error "lifetime-too-long"
    | Some c -> Ok c

let private tryImport jwk =
    importKey jwk |> Promise.map Some |> Promise.catch (fun _ -> None)

let verifyAt now assertion env =
    promise {
        match compact assertion with
        | None -> return Error "not-compact"
        | Some (header, payload, signature, input) ->
            match checkHeader header with
            | Error reason -> return Error reason
            | Ok kid ->
                match signingKey env kid with
                | None -> return Error "unknown-kid"
                | Some jwk ->
                    let! key = tryImport jwk
                    match key with
                    | None -> return Error "unusable-key"
                    | Some _ when signature.Length <> 64 -> return Error "bad-signature"
                    | Some key ->
                        let! valid = verifySignature key (bytes signature) input |> Promise.catch (fun _ -> false)
                        if valid then return checkClaims now env payload
                        else return Error "bad-signature"
    }

let verify assertion env =
    promise {
        let! result = verifyAt (float (epochNow ())) assertion env
        return Result.toOption result
    }

let caller (claims: Claims) =
    { UserId = claims.sub; Email = Some claims.email
      Role = if claims.role = "owner" then Owner else SignedIn }

type Decision = Granted | Forbidden | Unauthorized

let internal configured env = has env "SAASAAS_INSTANCE_ID"

// Only Platform registers scoped bindings. Ordinary Router and Site workers
// retain their own key policy even if their bindings include platform names.
let internal managed: obj = emitJsExpr () "new WeakSet()"
let internal standaloneAccess: obj = emitJsExpr () "new WeakMap()"

let requireOwner (env: obj) (legacy: unit -> bool) =
    if managed?has(env) then
        match (env?Caller : Caller option) with
        | Some c when c.Role = Owner -> Granted
        | Some _ -> Forbidden
        | None -> Unauthorized
    elif legacy () then Granted
    else Unauthorized
