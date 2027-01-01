/// Emits the Handlers.fs stubs a new app starts from.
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
