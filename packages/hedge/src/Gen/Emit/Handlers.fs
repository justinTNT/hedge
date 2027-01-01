/// Emits the two authored files a new app starts from: Handlers.fs (a stub per endpoint) and
/// Composition.fs (those handlers bound into the generated route contract).
module Gen.Emit.Handlers

open System
open Gen.Model

// ============================================================
// Handlers.fs stub generation (Step 8 — init only)
// ============================================================

let generateHandlersFs (endpoints: ParsedEndpoint list) : string =
    let lines = ResizeArray<string>()
    let emit s = lines.Add(s)

    emit "module Server.Handlers"
    emit ""
    emit "open Fable.Core"
    emit "open Hedge.Workers"
    emit "open Hedge.Router"
    emit "open Codecs"
    emit "open Models.Api"
    emit "open Server.Env"
    emit ""

    for ep in endpoints do
        let handlerName = toCamelCase ep.ModuleName
        // The stub's note on how to answer: the endpoint's declared Response, through its generated
        // encoder (Hedge.Router.answer), not JSON spelt by hand.
        let todo (indent: string) =
            emit (indent + "// TODO: implement. Answer with the endpoint's declared Response:")
            emit (sprintf "%s//   return answer Encode.%sResponse { ... }" indent handlerName)
        match ep.Method with
        | EGet ->
            emit (sprintf "let %s %s : JS.Promise<WorkerResponse> =" handlerName (if ep.RequestContext then "(request: WorkerRequest) (env: Env) (ctx: ExecutionContext)" else "(env: Env)"))
            emit "    promise {"
            todo "        "
            emit "        return notFound ()"
            emit "    }"
            emit ""
        | EGetBy ->
            emit (sprintf "let %s (id: string) %s : JS.Promise<WorkerResponse> =" handlerName (if ep.RequestContext then "(request: WorkerRequest) (env: Env) (ctx: ExecutionContext)" else "(env: Env)"))
            emit "    promise {"
            todo "        "
            emit "        return notFound ()"
            emit "    }"
            emit ""
        | EGetQuery ->
            emit (sprintf "let %s (query: %s.Query) %s : JS.Promise<WorkerResponse> =" handlerName ep.ModuleName (if ep.RequestContext then "(request: WorkerRequest) (env: Env) (ctx: ExecutionContext)" else "(env: Env)"))
            emit "    promise {"
            todo "        "
            emit "        return notFound ()"
            emit "    }"
            emit ""
        | EGetByQuery ->
            emit (sprintf "let %s (id: string) (query: %s.Query) %s : JS.Promise<WorkerResponse> =" handlerName ep.ModuleName (if ep.RequestContext then "(request: WorkerRequest) (env: Env) (ctx: ExecutionContext)" else "(env: Env)"))
            emit "    promise {"
            todo "        "
            emit "        return notFound ()"
            emit "    }"
            emit ""
        | EPost ->
            // A POST says here who may call it and how large a body they may send. The stub starts
            // shut: the site's owner, 64 kB. See Hedge.Access for the other rules (anyone, guest, role).
            emit (sprintf "let %s (env: Env) : Hedge.Access.Bound<%s.Request> =" handlerName ep.ModuleName)
            emit "    Hedge.Access.bind (Hedge.Access.owner (Hedge.Access.holdsKey env.ADMIN_KEY)) 64000"
            emit (sprintf "        (fun () (req: %s.Request) (request: WorkerRequest) (ctx: ExecutionContext) ->" ep.ModuleName)
            emit "            promise {"
            todo "                "
            emit "                return notFound ()"
            emit "            })"
            emit ""
        | EPostEmpty ->
            // Parameterless POST: no request DTO — env-shaped like GET (+ request/ctx when RequestContext).
            emit (sprintf "let %s %s : JS.Promise<WorkerResponse> =" handlerName (if ep.RequestContext then "(request: WorkerRequest) (env: Env) (ctx: ExecutionContext)" else "(env: Env)"))
            emit "    promise {"
            todo "        "
            emit "        return notFound ()"
            emit "    }"
            emit ""

    lines |> String.concat "\n"

// ============================================================
// Composition.fs stub generation (Step 8 — init only)
// ============================================================

/// The app's own handlers bound into the generated Server.RouteContract.Handlers, over its Env:
/// what a content module's Composition.bind is over its Services. The stubs above take `env` (and
/// `request env ctx` when the endpoint asks for its request) after their decoded arguments, so
/// each line here only closes one over `env`.
let generateCompositionFs (endpoints: ParsedEndpoint list) : string =
    let lines = ResizeArray<string>()
    let emit s = lines.Add(s)

    emit "module Server.Composition"
    emit ""
    emit "// This app's own routes, bound once. Each field of the generated Server.RouteContract.Handlers"
    emit "// is the handler that answers that endpoint, closed over this Worker's Env; the Worker hands"
    emit "// the record to Server.Routes.dispatch. An endpoint added to Models/Api.fs needs its line"
    emit "// here: until it has one, this file does not compile."
    emit ""
    emit "open Server.Env"
    emit ""
    emit "let bind (env: Env) : Server.RouteContract.Handlers ="
    let count = List.length endpoints
    endpoints |> List.iteri (fun i ep ->
        let name = toCamelCase ep.ModuleName
        let handler = sprintf "%s.%s" ep.HandlerNs name
        let bound =
            match ep.Method, ep.RequestContext with
            | (EGet | EPostEmpty), false -> sprintf "fun () -> %s env" handler
            | (EGet | EPostEmpty), true -> sprintf "fun () request ctx -> %s request env ctx" handler
            | EGetBy, false -> sprintf "fun id -> %s id env" handler
            | EGetBy, true -> sprintf "fun id request ctx -> %s id request env ctx" handler
            | EGetQuery, false -> sprintf "fun query -> %s query env" handler
            | EGetQuery, true -> sprintf "fun query request ctx -> %s query request env ctx" handler
            | EGetByQuery, false -> sprintf "fun id query -> %s id query env" handler
            | EGetByQuery, true -> sprintf "fun id query request ctx -> %s id query request env ctx" handler
            // A POST with a body is already a Hedge.Access.Bound made from `env`.
            | EPost, _ -> sprintf "%s env" handler
        emit (sprintf "    %s %s = %s%s" (if i = 0 then "{" else " ") name bound (if i = count - 1 then " }" else "")))
    emit ""

    lines |> String.concat "\n"
