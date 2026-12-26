module Hedge.Assertion

open System.Text.RegularExpressions
open Fable.Core
open Fable.Core.JsInterop
open Thoth.Json
open Hedge.Workers

type Role = Owner | Member

type Caller<'plan, 'cap when 'cap: comparison> = {
    UserId: string
    Email: string option
    Role: Role
    Plan: 'plan option
    Capabilities: Set<'cap>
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
let private email = Regex(@"^(?:[A-Za-z0-9_'+\-]+\.)*[A-Za-z0-9_'+\-]*[A-Za-z0-9_+-]@(?:[A-Za-z0-9][A-Za-z0-9\-]*\.)+[A-Za-z]{2,}$")
let private https = Regex(@"^https://[A-Za-z0-9](?:[A-Za-z0-9-]{0,61}[A-Za-z0-9])?(?:\.[A-Za-z0-9](?:[A-Za-z0-9-]{0,61}[A-Za-z0-9])?)*(?::[0-9]{1,5})?(?:[/?#]\S*)?$")

[<Emit("URL.canParse($0)")>]
let private urlValid (s: string) : bool = jsNative
[<Emit("Number.isSafeInteger($0) && $0 >= 0")>]
let private seconds (s: float) : bool = jsNative

let decodeClaims value =
    match Decode.fromValue "" decoder value with
    | Ok c when c.iss.Length <= 2048 && https.IsMatch c.iss && urlValid c.iss
                && slug.IsMatch c.aud && token.IsMatch c.sub && email.IsMatch c.email
                && seconds c.iat && seconds c.exp && c.exp > c.iat && c.exp - c.iat <= 60.
                && (c.role = "owner" || c.role = "member") && slug.IsMatch c.plan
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
let private binary (s: string) =
    let raw = base64urlDecode s
    if base64urlEncode raw <> s then None else Some raw

let private signingKey (header: obj) (env: obj) =
    let kid: obj = header?kid
    if header?alg <> "ES256" || not (kid :? string) || kid = box ""
       || has header "crit" || has header "b64" then None
    else
        let keys: obj array = (JS.JSON.parse env?SAASAAS_ASSERTION_KEYS)?keys
        match keys |> Array.filter (fun k -> k?kid = kid) with
        | [| k |] when k?kty = "EC" && k?crv = "P-256" && not (has k "d")
                       && (not (has k "alg") || k?alg = "ES256")
                       && (not (has k "use") || k?``use`` = "sig") -> Some k
        | _ -> None

let verify (assertion: string) (env: obj) =
    promise {
        try
            match assertion.Split('.') with
            | [| h; p; s |] when part.IsMatch h && part.IsMatch p && part.IsMatch s ->
                match binary h, binary s with
                | Some header, Some signature when signature.Length = 64 ->
                    match signingKey (JS.JSON.parse (utf8 (bytes header))) env with
                    | Some jwk ->
                        let! key = importKey jwk
                        let! valid = verifySignature key (bytes signature) (h + "." + p)
                        if not valid then return None
                        else
                            let now = float (epochNow ())
                            return binary p
                                   |> Option.bind (bytes >> utf8 >> JS.JSON.parse >> decodeClaims)
                                   |> Option.filter (fun c ->
                                       c.iss = env?SAASAAS_ISSUER && c.aud = env?SAASAAS_INSTANCE_ID
                                       && c.iat <= now + 5. && now < c.exp + 5.)
                    | None -> return None
                | _ -> return None
            | _ -> return None
        with _ ->
            // Invalid wire values and unusable bindings fail closed. Never log a bearer token.
            return None
    }

let caller plan (capabilities: Set<'cap>) (claims: Claims) =
    { UserId = claims.sub; Email = Some claims.email
      Role = if claims.role = "owner" then Owner else Member
      Plan = plan; Capabilities = capabilities }

type Decision = Granted | Forbidden | Unauthorized

let internal configured env = has env "SAASAAS_ASSERTION_KEYS"

// Cache the admin decision on the fresh bindings. Standalone uploads
// still use the key check in Router.
let internal standaloneAccess: obj = emitJsExpr () "new WeakMap()"

let requireOwner (env: obj) (legacy: unit -> bool) =
    if configured env then
        // Authorization is independent of the app's capability type.
        let role: Role option = env?Caller |> Option.map (fun caller -> caller?Role)
        match role with
        | Some Owner -> Granted
        | Some _ -> Forbidden
        | None -> Unauthorized
    elif legacy () then Granted
    else Unauthorized
