module BoundaryFixtures.Generate
open System.IO
open Gen.Model
open Gen.Emit.Codecs
open Gen.Emit.Routes
open Gen.Emit.ClientGen
open Gen.Emit.Handlers
[<EntryPoint>]
let main _ =
    let asm = typeof<Probe.Api.ReadPublic.Response>.Assembly
    let eps = discoverApiModules "Probe" "" asm "" "Server.Handlers"
    // 7 endpoints (5 GET-family + Submit POST + Ping PostEmpty); 6 carry requestContext (all but ReadPublic).
    if eps.Length <> 7 || (eps |> List.filter (fun ep -> ep.RequestContext)).Length <> 6 then failwith "Request-context discovery"
    // Negative proof: an endpoint-typed value not named `endpoint` must make discovery throw the diagnostic.
    let badThrew = try discoverApiModules "ProbeBad" "" asm "" "Server.Handlers" |> ignore; false with _ -> true
    if not badThrew then failwith "endpoint-name diagnostic did not fire for a misnamed endpoint property"
    Directory.CreateDirectory "test/BoundaryFixtures/generated" |> ignore
    let write name (content:string) = File.WriteAllText("test/BoundaryFixtures/generated/"+name,content)
    write "Codecs.fs" (generateCodecsFs [] eps [] "Codecs" false)
    write "RouteContract.fs" (generateRouteContractFs "Server.RouteContract" "Codecs" eps)
    write "Routes.fs" (generateRoutesFs [ "Server" ])
    // The binding a new app starts from is compiled and run (Runtime.site), not only read.
    write "Composition.fs" (generateCompositionFs eps)
    write "ClientGen.fs" (generateClientGenFs eps [] "Probe.ClientGen" "Codecs")
    let stubs = generateHandlersFs eps
    if not(stubs.Contains("let readPrivate (request: WorkerRequest) (env: Env) (ctx: ExecutionContext)")) then failwith "Context handler stub"
    // PostEmpty stub is env-shaped (no request DTO arg), like a context-carrying GET.
    if not(stubs.Contains("let ping (request: WorkerRequest) (env: Env) (ctx: ExecutionContext)")) then failwith "PostEmpty handler stub shape"
    // Tables. A timestamp column is the column of the field that carries the wrapper, whatever that
    // field is called: nothing the generator writes may name a column the model does not make.
    let metas = discoverDomainTypes "Probe" asm |> List.map (reflectToParsedType >> computeMeta "")
    if metas.Length <> 2 then failwith "Table discovery"
    let schemaSql = Gen.Emit.SchemaSql.generateSchemaSql metas
    let written = Gen.Emit.Db.generateDbFs "Probe.Db" metas + "\n" + Gen.Emit.AdminGen.generateAdminFs "Probe.AdminGen" metas
    for column in [ "posted_at"; "revised_at"; "withdrawn_at"; "said_at" ] do
        if not (schemaSql.Contains column && written.Contains column) then failwithf "The column %s is missing from the schema or from every statement" column
    let statements =
        System.Text.RegularExpressions.Regex.Matches(written, "\"((?:SELECT|INSERT|UPDATE|DELETE) [^\"]*)\"")
        |> Seq.map (fun m -> m.Groups.[1].Value) |> Seq.distinct |> Seq.toList
    if statements.Length < 10 then failwithf "Expected the tables' statements, found %d" statements.Length
    // run.sh prepares every one of these against this schema in SQLite.
    write "probe-schema.sql" schemaSql
    write "probe-statements.sql" (String.concat "\n" statements)
    printfn "Generated the request-aware route contract, its binding and the site dispatch."
    0
