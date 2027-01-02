module Server.Handlers
open Fable.Core
open Fable.Core.JsInterop
open Hedge.Workers
open Hedge.Router
open Hedge.Codec
open Thoth.Json
open Server.Env
let inline private respond value = okJson (encode value |> Encode.toString 0)
let private context request env (ctx:ExecutionContext) =
    getHeader request "Cookie" + ":" + env.Marker + ":" + unbox<string>(ctx?marker)
let readPublic (env:Env) = promise { return respond ({Value=env.Marker}:Probe.Api.ReadPublic.Response) }
let privateRequest request env ctx = promise {
    return respond ({Value=context request env ctx;Identity={Provider="google";Roles=["curator"]}}:Probe.Api.ReadPrivate.Response)
}
let readPrivate request env ctx = privateRequest request env ctx
let by id request env ctx = promise { return respond ({Value=id+":"+context request env ctx}:Probe.Api.By.Response) }
let query (q:Probe.Api.Query.Query) request env ctx = promise { return respond ({Value=defaultArg q.Q ""+":"+context request env ctx}:Probe.Api.Query.Response) }
let both id (q:Probe.Api.Both.Query) request env ctx = promise { return respond ({Value=id+":"+defaultArg q.Q ""+":"+context request env ctx}:Probe.Api.Both.Response) }
// Normal POST: the decoded request body + threaded context.
let submit (env:Env) : Hedge.Access.Bound<Probe.Api.Submit.Request> =
    Hedge.Access.bind Hedge.Access.anyone 64000 (fun () req request ctx ->
        promise { return respond ({Value=req.Note+":"+context request env ctx}:Probe.Api.Submit.Response) })
// A POST whose request declares rules: the handler asks the generated validator, as Blog's do, and
// answers with the cleaned request.
let rules (_env:Env) : Hedge.Access.Bound<Probe.Api.Rules.Request> =
    Hedge.Access.bind Hedge.Access.anyone 64000 (fun () req _request _ctx ->
        promise {
            match Codecs.Validate.rulesReq req with
            | Error errors -> return validationErrorResponse errors
            | Ok req -> return respond ({Value=sprintf "%s|%s|%d|%d" req.Note (defaultArg req.Tag "-") req.Labels.Length req.Count}:Probe.Api.Rules.Response) })
// Parameterless POST: env-shaped (no request DTO), context still threaded. Proves dispatch reaches it
// without reading a body.
let ping request env ctx = promise { return respond ({Value="pong:"+context request env ctx}:Probe.Api.Ping.Response) }
