module Server.ContributionApi

open Fable.Core
open Fable.Core.JsInterop
open Hedge.Workers
open Models.Api
open Models.Contributions
open Server.Contributions

[<Emit("(($0.headers.get('Content-Type') || '').startsWith('application/json'))")>]
let private jsonRequest (request:WorkerRequest) : bool = jsNative

let personalSnapshot (data:Personal) : PersonalSnapshot =
    { Anonymous=data.Anonymous; ViewerToken=data.ViewerToken; Notes=Array.toList data.Notes
      Photos=Array.toList data.Photos; HeroPhotoId=data.HeroPhotoId
      NoteCapacity=data.NoteCapacity; PhotoCapacity=data.PhotoCapacity }
let reviewSnapshot (data:Review) : ReviewSnapshot =
    { Notes=Array.toList data.Notes; Photos=Array.toList data.Photos; Page=data.Page; HasMore=data.HasMore }

let decorate cookie (result:WorkerResponse) =
    result?headers?set("Cache-Control","private, no-store") |> ignore
    result?headers?set("Vary","Cookie, Authorization, X-Admin-Key") |> ignore
    cookie |> Option.iter(fun c->result?headers?set("Set-Cookie",c) |> ignore)
    result

/// What a notebook's owner may do to a plant, once they are known: the plant must be one the site
/// shows, and a write must carry the token of the session it was composed under.
let forOwner (request:WorkerRequest) env plantId (who:Owner) action = promise {
    try
        if not(validId plantId) then invalid "Invalid plant."
        let! plant=first env ("SELECT 1 WHERE "+visiblePlant) [|box plantId|]
        if plant.IsNone then return error who.Cookie 404 "This plant is unavailable."
        else
            let! token=viewerToken who.Provider who.Id
            if request.method="POST" && getHeader request "X-Contribution-Viewer"<>token then
                return error who.Cookie 409 "Your session changed. Refresh before saving this contribution."
            else return! action who
    with InvalidInput message -> return error who.Cookie 400 message
}

let withOwner request env plantId action = promise {
    let! who,cookie=owner env request
    match who with
    | None -> return error cookie 401 "Your session is unavailable. Refresh the page or log in to continue."
    | Some who -> return! forOwner request env plantId who action
}

/// Run a command for a reviewer or an identifier the binding's rule admitted. `cookie` is their
/// renewed session, if the check renewed it. What the command finds wrong with its input is a 400.
let reviewing cookie action = promise {
    try return! action cookie
    with InvalidInput message -> return error cookie 400 message
}

let withReviewAccess request env action = promise {
    let! curate,cookie=reviewer env request
    let! identify,renewal=identifier env request
    let cookie=Option.orElse cookie renewal
    if not(curate || identify) then return error cookie 403 "A curator or identifier grant, or the site admin key, is required."
    else
        try return! action cookie curate identify
        with InvalidInput message -> return error cookie 400 message
}

// ---- Who may send a v2 write, and how much (Hedge.Access) ----
// Server.Handlers binds each write under one of these. The generated route asks the rule of the
// request before any of the body is read, reads at most `commandBytes`, and hands the handler
// whom the rule admitted.

/// The most a contribution command may carry.
let [<Literal>] commandBytes = 24000

let private noAccess cookie status = Hedge.Access.Refused(error cookie status "Contribution access is required.")
/// Every v2 write is JSON. That is said by the request's headers, so each rule asks it, once it
/// knows who is asking (a session renewed on the way goes back with the refusal).
let private notJson cookie = Hedge.Access.Refused(error cookie 400 "Send a JSON request.")

/// A person's own notebook: whoever the session resolves to. The handler is handed them.
let ownerRule (env:Server.Env.Env) : Hedge.Access.Rule<Owner> = fun request -> promise {
    let! who,cookie=owner env request
    match who with
    | None -> return noAccess cookie 401
    | Some _ when not(jsonRequest request) -> return notJson cookie
    | Some who -> return Hedge.Access.Admitted(who,cookie)
}
let private roleRule (check:Server.Env.Env->WorkerRequest->JS.Promise<bool*string option>) (env:Server.Env.Env) : Hedge.Access.Rule<string option> = fun request -> promise {
    let! allowed,cookie=check env request
    return
        if not allowed then noAccess cookie 403
        elif not(jsonRequest request) then notJson cookie
        else Hedge.Access.Admitted(cookie,cookie)
}
/// Review: a curator, or the site's admin key. The handler is handed the session the check renewed.
let reviewerRule (env:Server.Env.Env) = roleRule reviewer env
/// Identification: an identifier, or the site's admin key.
let identifierRule (env:Server.Env.Env) = roleRule identifier env

// What holds for every v2 write whoever sends it is checked here, ahead of the generated routes:
// it comes from this site's own pages (or carries a bearer). Who may send each one, and how much,
// is said where it is bound (Server.Handlers).
let dispatch request env ctx routes =
    let bits=path request |> Array.toList
    match bits with
    | "api"::"plants"::"v2"::_ -> Some(promise {
        if request.method<>"GET" && (request.method<>"POST" || not(sameOrigin request)) then
            return error None 403 "Use this site to change your contributions."
        else
            match routes request env ctx with
            | Some result -> let! r=result in return decorate None r
            | None -> return error None 404 "Unknown contribution endpoint."
    })
    | _ -> None
