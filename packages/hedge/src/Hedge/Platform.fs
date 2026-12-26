module Hedge.Platform

open Fable.Core
open Fable.Core.JsInterop
open Hedge.Workers

type Caller<'plan, 'cap when 'cap: comparison> = Assertion.Caller<'plan, 'cap>

/// Check before doing any work, including reading a request body.
let requireCapability capability (caller: Caller<'plan, 'cap> option) run =
    match caller with
    | None -> Promise.lift (Router.unauthorized ())
    | Some c when c.Capabilities.Contains capability -> run c
    | Some _ -> Promise.lift (Router.forbidden ())

[<Emit("delete $0[$1]")>]
let private remove (env: obj) (key: string) : unit = jsNative

/// A signed capability must also belong to this release's declared plan.
let private grants plans (claims: Assertion.Claims) =
    match List.tryFind (fun (id, _, _) -> id = claims.plan) plans with
    | None -> None, []
    | Some (_, plan, caps) ->
        Some plan, List.filter (fun (name, _) -> Array.contains name claims.capabilities) caps

/// Public for cross-assembly inlining. App code calls createWorker below.
[<System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)>]
let build (config: Manifest.Config<'plan, 'cap>) (admin: Admin.AdminConfig<'env>)
          (routes: _ -> Router.WorkerConfig) =
    let declaration = Manifest.compile config
    let all = declaration.plans |> List.collect (fun (_, _, caps) -> List.map snd caps) |> Set.ofList
    let authenticate (request: WorkerRequest) (env: obj) =
        promise {
            let assertion = getHeader request "X-SaaSaaS-Assertion"
            request.headers?delete("X-SaaSaaS-Assertion")
            if Assertion.configured env then
                remove env "ADMIN_KEY"
                request.headers?delete("X-Admin-Key")
                let! claims = Assertion.verify assertion env
                let plan, allowed = claims |> Option.map (grants declaration.plans) |> Option.defaultValue (None, [])
                let capabilities = allowed |> List.map snd |> Set.ofList
                env?Caller <- claims |> Option.map (Assertion.caller plan capabilities)
                return true, (allowed |> List.map fst |> List.toArray)
            else
                // Preserve the entire decision, including delegated access and cookie renewal.
                let! access = admin.Authorize request (unbox env)
                Assertion.standaloneAccess?set(env, access) |> ignore
                let caller : Caller<'plan, 'cap> option =
                    match access with
                    | Admin.AdminOwner ->
                        Some { UserId = "standalone-owner"; Role = Assertion.Owner
                               Email = None; Plan = None; Capabilities = all }
                    | _ -> None
                env?Caller <- caller
                return false, Site.features env
        }
    let authorize request env =
        if Assertion.configured (box env) then admin.Authorize request env
        else Promise.lift (Assertion.standaloneAccess?get(env))
    let scopedAdmin = { admin with Authorize = authorize }
    let handle request (env: obj) route =
        Admin.handleRequest scopedAdmin request (unbox env) route
    let worker = Site.createWith authenticate (routes handle)
    {| manifest = declaration.manifest
       fetch = fun (request: WorkerRequest) (env: obj) (ctx: ExecutionContext) -> worker.fetch request env ctx
       scheduled = fun (controller: ScheduledController) (env: obj) (ctx: ExecutionContext) -> worker.scheduled controller env ctx |}

/// Require the app's Env record to expose exactly this declaration's caller.
/// The record is read-only to the app. Hedge fills it on the fresh JS bindings.
let inline createWorker<'plan, 'cap, ^env
        when 'plan: comparison and 'cap: comparison
        and ^env : (member Caller: Caller<'plan, 'cap> option)>
        (config: Manifest.Config<'plan, 'cap>) (admin: Admin.AdminConfig< ^env>) routes =
    build config admin routes
