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
    // 8 endpoints (5 GET-family + Submit and Rules POST + Ping PostEmpty); 6 carry requestContext (all but ReadPublic and Rules).
    if eps.Length <> 8 || (eps |> List.filter (fun ep -> ep.RequestContext)).Length <> 6 then failwith "Request-context discovery"
    // Negative proof: an endpoint-typed value not named `endpoint` must make discovery throw the diagnostic.
    let badThrew = try discoverApiModules "ProbeBad" "" asm "" "Server.Handlers" |> ignore; false with _ -> true
    if not badThrew then failwith "endpoint-name diagnostic did not fire for a misnamed endpoint property"
    Directory.CreateDirectory "test/BoundaryFixtures/generated" |> ignore
    let write name (content:string) = File.WriteAllText("test/BoundaryFixtures/generated/"+name,content)
    let codecs = generateCodecsFs [] eps [] "Codecs" false
    write "Codecs.fs" codecs
    // Request rules. A validator is written for the request that declares rules, from exactly what
    // it declares, and none for a request that declares none.
    for line in [ "fieldWith \"Note\" FString [Required; Trim; MaxLength 12]"
                  "fieldWith \"Tag\" (FOption FString) [Trim; MinLength 2]"
                  "fieldWith \"Labels\" (FList FString) [Required; MaxLength 2]"
                  "fieldWith \"Count\" FInt []"
                  "let inline rulesReq (r: Probe.Api.Rules.Request) = validate rulesSchema r" ] do
        if not (codecs.Contains line) then failwithf "The validator for Rules lacks: %s" line
    if codecs.Contains "submitSchema" then failwith "A validator was written for Submit, which declares no rule"
    let withoutRules = eps |> List.filter (fun ep -> ep.ModuleName <> "Rules")
    if (generateCodecsFs [] withoutRules [] "Codecs" false).Contains "module Validate" then failwith "A Validate module was written with no validator in it"
    // A rule the validator could not apply is refused, and so is one declared where nothing reads it.
    let refused (what: string) (run: unit -> unit) (says: string) =
        match (try run (); None with ex -> Some ex.Message) with
        | Some message when message.Contains says -> ()
        | Some message -> failwithf "%s was refused, but not for the reason expected: %s" what message
        | None -> failwithf "%s was not refused" what
    let rulesOf (t: System.Type) () = requestRules t |> ignore
    refused "a rule on an id" (rulesOf typeof<ProbeRules.OnAnId>) "ProbeRules.OnAnId.Item: a rule cannot be declared on a wrapper-typed field"
    refused "a rule on rich content" (rulesOf typeof<ProbeRules.OnRichContent>) "ProbeRules.OnRichContent.Body: a rule cannot be declared on a wrapper-typed field"
    refused "[<Required>] on an optional field" (rulesOf typeof<ProbeRules.RequiredOption>) "an optional field cannot be [<Required>]"
    refused "[<Trim>] on a list" (rulesOf typeof<ProbeRules.TrimmedList>) "a list takes [<Required>]"
    refused "a rule on a number" (rulesOf typeof<ProbeRules.OnANumber>) "rules apply to strings, optional strings and lists"
    refused "a length of 0" (rulesOf typeof<ProbeRules.NoLength>) "a length is 1 or more"
    refused "a minimum above the maximum" (rulesOf typeof<ProbeRules.Inverted>) "[<MinLength>] is greater than [<MaxLength>]"
    let requestTypes = eps |> List.choose (fun ep -> ep.RequestType)
    refuseRulesOutsideRequests "Probe" asm requestTypes
    refused "a rule on a record that is no endpoint's request"
        (fun () -> refuseRulesOutsideRequests "Probe" asm (requestTypes |> List.filter (fun t -> t <> typeof<Probe.Api.Rules.Request>)))
        "Probe.Api.Rules.Request.Note declares a rule, but rules are read only on the Request record of a Post endpoint"
    refused "rules on records outside any Api" (fun () -> refuseRulesOutsideRequests "ProbeRules" asm requestTypes) "declares a rule"
    let contract = generateRouteContractFs "Server.RouteContract" "Codecs" eps
    write "RouteContract.fs" contract
    // The dispatch runs the validator of a request that declares rules, and asks nothing of one that declares none.
    for line in [ "Some (Hedge.Access.runValidated (Decode.fromString Decode.rulesReq) Validate.rulesReq handlers.rules request ctx)"
                  "Some (Hedge.Access.run (Decode.fromString Decode.submitReq) handlers.submit request ctx)" ] do
        if not (contract.Contains line) then failwithf "The route contract lacks: %s" line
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
