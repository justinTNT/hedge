module Hedge.Site

open Fable.Core
open Fable.Core.JsInterop
open Hedge.Workers

[<Import("atRoot", "../../lib/tenant.mjs")>]
let atRoot (request: WorkerRequest) (basePath: string) : WorkerRequest = jsNative
[<Import("render", "../../lib/tenant.mjs")>]
let private render (response: WorkerResponse) (env: obj) (features: string array)
                   (managed: bool) (kind: string) : WorkerResponse = jsNative
/// The redirect for a reader at the root of a host whose site is mounted under a base path; null otherwise.
[<Import("home", "../../lib/tenant.mjs")>]
let private home (request: WorkerRequest) (basePath: string) : WorkerResponse = jsNative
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
            let missed = response.status = 404 && (request.method = "GET" || request.method = "HEAD")
            let! page = if missed then index () else Promise.lift response
            // Whose page it is (see render): the two shells are the framework's to title and
            // style; any other HTML file is the app's own page.
            let kind =
                if admin then "admin"
                elif missed || name = "/" || name = "/index.html" then "site"
                else "page"
            if page.ok && isHtml page then return render page env features managed kind
            else return page
        }
    |}

[<Emit("Object.assign({}, $0, $1)")>]
let private scope (settings: obj) (env: obj) : obj = jsNative

/// A site's settings are read when a request arrives, so one build serves every site an app
/// deploys: each names its title, slug, stylesheet and base path in its own vars.
let internal createWith (prepare: WorkerRequest -> obj -> JS.Promise<bool * string array>)
                        (routes: Router.WorkerConfig) =
    let worker = Router.createWorker routes
    let settings = createObj [ for name, value in Manifest.defaults -> name ==> value ]
    let fetch (request: WorkerRequest) (env: obj) (ctx: ExecutionContext) =
        promise {
            let scoped = scope settings env
            let elsewhere = home request scoped?BASE_PATH
            if not (isNull (box elsewhere)) then return elsewhere
            else
                let routed = atRoot request scoped?BASE_PATH
                let! managed, features = prepare routed scoped
                scoped?ASSETS <- tenantAssets scoped features managed
                return! worker.fetch routed scoped ctx
        }
    {| fetch = fun (request: WorkerRequest) (env: obj) (ctx: ExecutionContext) -> fetch request env ctx
       scheduled = fun (controller: ScheduledController) (env: obj) (ctx: ExecutionContext) -> worker.scheduled controller env ctx |}

let internal features (env: obj) =
    let flags: string = env?SITE_FEATURES
    if isNull flags then [||] else flags.Split(',')

let createWorker routes =
    createWith (fun _ env -> Promise.lift (false, features env)) routes
