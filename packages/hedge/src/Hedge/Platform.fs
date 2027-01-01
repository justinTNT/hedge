module Hedge.Platform

open Fable.Core
open Fable.Core.JsInterop
open Hedge.Workers

type Caller = Assertion.Caller

type Instance<'plan, 'cap when 'cap: comparison> = {
    Managed: bool
    Plan: 'plan option
    Capabilities: Set<'cap>
    Admission: Manifest.Admission option
    Features: Set<string>
}

let hasFeature name (instance: Instance<_, _>) = instance.Features.Contains name

let requireFeature name instance run =
    if hasFeature name instance then run ()
    else Promise.lift (Router.forbidden ())

let requireCapability capability (instance: Instance<_, _>) run =
    if instance.Capabilities.Contains capability then run ()
    else Promise.lift (Router.forbidden ())

let requireSignedIn (caller: Caller option) run =
    match caller with
    | None -> Promise.lift (Router.unauthorized ())
    | Some c -> run c

let requireOwner caller run =
    requireSignedIn caller (fun c ->
        if c.Role = Assertion.Owner then run c
        else Promise.lift (Router.forbidden ()))

[<Emit("delete $0.ADMIN_KEY")>]
let private removeKey (env: obj) : unit = jsNative

/// Public for cross-assembly inlining. App code calls createWorker below.
[<System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)>]
let build (config: Manifest.Config<'plan, 'cap>) (admin: Admin.AdminConfig<'env>)
          (routes: _ -> Router.WorkerConfig) =
    let declaration = Manifest.compile config
    let resolve = Instance.resolve config declaration.plans
    let populate admission (request: WorkerRequest option) (env: obj) =
        promise {
            let managed = Option.isSome admission
            let token =
                request |> Option.bind (fun req ->
                    let value: string = req.headers?get("X-SaaSaaS-Assertion")
                    req.headers?delete("X-SaaSaaS-Assertion")
                    Option.ofObj value)
            if managed then
                Assertion.managed?add(env) |> ignore
                removeKey env
                request |> Option.iter (fun req -> req.headers?delete("X-Admin-Key"))
            let! claims =
                match token with
                | Some value when managed -> Assertion.verify value env
                | _ -> Promise.lift None
            if managed && token.IsSome && claims.IsNone then return Error (Router.unauthorized ())
            else
                let plan, caps, enabled = resolve managed env claims
                env?Instance <- { Managed = managed; Plan = plan; Capabilities = caps; Admission = admission
                                  Features = Set.ofArray enabled }
                env?Caller <- Option.map Assertion.caller claims
                match request with
                | Some req when not managed ->
                    // Keep delegated access and cookie renewal. Cron has no owner.
                    let! access = admin.Authorize req (unbox env)
                    Assertion.standaloneAccess?set(env, access) |> ignore
                    match access with
                    | Admin.AdminOwner ->
                        let owner: Caller = { UserId = "standalone-owner"; Role = Assertion.Owner; Email = None }
                        env?Caller <- Some owner
                    | _ -> ()
                | _ -> ()
                match admission, request with
                | Some Manifest.OwnerOnly, Some req when Router.isGuestRoute req ->
                    return Error (Router.notFound ())
                | _ -> return Ok (managed, enabled)
        }
    let prepare request (env: obj) =
        if not (Assertion.configured env) then populate None request env
        else
            match config.Admission |> List.tryFind (fun a -> Manifest.admission a = env?SAASAAS_ADMISSION) with
            | Some admission -> populate (Some admission) request env
            | None ->
                if Option.isNone request then
                    JS.console.error "Hedge skipped scheduled work: missing or unsupported SAASAAS_ADMISSION"
                Promise.lift (Error (WorkerResponse.create("Invalid instance admission", createObj [ "status" ==> 503 ])))
    let authorize request env =
        if Assertion.configured (box env) then admin.Authorize request env
        else Promise.lift (Assertion.standaloneAccess?get(env))
    let scopedAdmin = { admin with Authorize = authorize }
    let handle request (env: obj) route =
        Admin.handleRequest scopedAdmin request (unbox env) route
    let worker = Site.createWith prepare (routes handle)
    {| manifest = declaration.manifest
       fetch = fun (request: WorkerRequest) (env: obj) (ctx: ExecutionContext) -> worker.fetch request env ctx
       scheduled = fun (controller: ScheduledController) (env: obj) (ctx: ExecutionContext) -> worker.scheduled controller env ctx |}

/// Hedge fills both fields on fresh bindings. Check the exact app types here.
let inline createWorker<'plan, 'cap, ^env
        when 'plan: comparison and 'cap: comparison
        and ^env : (member Caller: Caller option)
        and ^env : (member Instance: Instance<'plan, 'cap>)>
        (config: Manifest.Config<'plan, 'cap>) (admin: Admin.AdminConfig< ^env>) routes =
    build config admin routes
