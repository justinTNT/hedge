module Hedge.Site

open Fable.Core
open Fable.Core.JsInterop
open Hedge.Workers

[<Import("mount", "../../lib/tenant.mjs")>]
let private mount (value: string) : string = jsNative
[<Import("atRoot", "../../lib/tenant.mjs")>]
let atRoot (request: WorkerRequest) (basePath: string) : WorkerRequest = jsNative
[<Import("render", "../../lib/tenant.mjs")>]
let private render (response: WorkerResponse) (env: obj) (features: string array)
                   (managed: bool) (admin: bool) : WorkerResponse = jsNative
[<Emit("new URL($0.url).pathname")>]
let private path (request: WorkerRequest) : string = jsNative
[<Emit("new Request(new URL($1, $0.url), {method:$0.method})")>]
let private template (request: WorkerRequest) (name: string) : WorkerRequest = jsNative
[<Emit("$0.headers.get('content-type')?.startsWith('text/html')")>]
let private isHtml (response: WorkerResponse) : bool = jsNative

/// Never reuse a cached shell for another visitor. Preserve method, validators
/// and range headers when passing other requests through to the asset service.
let tenantAssets (env: obj) features managed =
    let assets: obj = env?ASSETS
    let fetch (req: WorkerRequest) : JS.Promise<WorkerResponse> = assets?fetch(req)
    {| fetch = fun (request: WorkerRequest) ->
        promise {
            let name = path request
            let admin = List.contains name [ "/admin"; "/admin/"; "/admin.html" ]
            let index () = fetch (template request "/index.html")
            let! response =
                if admin then fetch (template request "/admin.html")
                elif name = "/" then index ()
                elif name.EndsWith(".html") then fetch (template request name)
                else fetch request
            let! page =
                if response.status = 404 && (request.method = "GET" || request.method = "HEAD") then
                    index ()
                else Promise.lift response
            if page.ok && isHtml page then return render page env features managed admin
            else return page
        }
    |}

[<Emit("Object.assign({}, $0, $1)")>]
let private scope (settings: obj) (env: obj) : obj = jsNative

/// A fresh copy for each invocation. Only prepared bindings reach the router.
let internal createWith (prepare: WorkerRequest option -> obj -> JS.Promise<Result<bool * string array, WorkerResponse>>)
                        (routes: Router.WorkerConfig) =
    let worker = Router.createWorker routes
    let fetch (request: WorkerRequest) (env: obj) (ctx: ExecutionContext) =
        promise {
            let scoped = scope Manifest.defaults env
            scoped?HedgeMount <- mount scoped?BASE_PATH
            let routed = atRoot request scoped?HedgeMount
            let! prepared = prepare (Some routed) scoped
            match prepared with
            | Error response -> return response
            | Ok (managed, enabled) ->
                scoped?ASSETS <- tenantAssets scoped enabled managed
                return! worker.fetch routed scoped ctx
        }
    {| fetch = fun (request: WorkerRequest) (env: obj) (ctx: ExecutionContext) -> fetch request env ctx
       scheduled = fun (controller: ScheduledController) (env: obj) (ctx: ExecutionContext) ->
           promise {
               let scoped = scope Manifest.defaults env
               let! prepared = prepare None scoped
               match prepared with
               | Error _ -> return ()
               | Ok _ -> return! worker.scheduled controller scoped ctx
           } |}

let createWorker routes =
    createWith (fun _ env -> Promise.lift (Ok (false, Instance.features env))) routes
