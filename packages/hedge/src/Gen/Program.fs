/// The generator's commands: the site-emit pass (`npm run gen`), the module-emit pass, migrate,
/// check, and the two emit-* rehearsals. The other files, in Gen.props order, are what it runs.
module Gen.Program

open System
open System.IO
open Gen.Model
open Gen.Emit.AdminGen
open Gen.Emit.Db
open Gen.Emit.SchemaSql
open Gen.Emit.Codecs
open Gen.Emit.ClientGen
open Gen.Emit.Routes
open Gen.Emit.Handlers
open Gen.Site
open Gen.Migrate
open Gen.Manifest

// ============================================================
// File writing helpers
// ============================================================

let ensureDir (path: string) =
    let dir = Path.GetDirectoryName(path)
    if dir <> "" && dir <> null && not (Directory.Exists dir) then
        Directory.CreateDirectory(dir) |> ignore

let writeIfChanged (path: string) (content: string) =
    ensureDir path
    if File.Exists(path) then
        let existing = File.ReadAllText(path)
        if existing <> content then
            File.WriteAllText(path, content)
            printfn "  Updated: %s" path
        // else: no change, skip
    else
        File.WriteAllText(path, content)
        printfn "  Created: %s" path

// ============================================================
// Module-emit pass
// ============================================================

/// Module-emit pass: write a content module's host-invariant generated surface
/// (Blog.Codecs / Blog.Db / Blog.ClientGen / Blog.AdminGen) into its own
/// packages/modules/<m>/generated/. No unwrap helpers (those live once in
/// the site "Codecs"). Run from an app dir that composes the module (so its Models
/// assembly loads): `dotnet run --project src/Gen/Gen.fsproj -- module <path>`.
let emitModuleSurface (m: GenModule) =
    let domainTypes, wsTypes, endpoints, metas = reflectModule m
    let ns = m.Namespace          // e.g. "Blog"
    let dir = m.SurfaceDir
    writeIfChanged (Path.Combine(dir, "generated/Codecs.fs"))
        (generateCodecsFs domainTypes endpoints wsTypes (ns + ".Codecs") false)
    writeIfChanged (Path.Combine(dir, "generated/Db.fs"))
        (generateDbFs (ns + ".Db") metas)
    writeIfChanged (Path.Combine(dir, "generated/ClientGen.fs"))
        (generateClientGenFs endpoints wsTypes (ns + ".ClientGen") (ns + ".Codecs"))
    writeIfChanged (Path.Combine(dir, "generated/AdminGen.fs"))
        (generateAdminFs (ns + ".AdminGen") metas)
    // The module's route contract (Handlers record + dispatch), decoupled from Server.Env.
    writeIfChanged (Path.Combine(dir, "generated/RouteContract.fs"))
        (generateRouteContractFs (ns + ".RouteContract") (ns + ".Codecs") endpoints)
    printfn "Module surface: %s -> %s/generated (%d types, %d endpoints)" ns dir (List.length domainTypes) (List.length endpoints)

// ============================================================
// Main
// ============================================================

let private runSite (argv: string array) =
    validateSite ()   // reject an unknown HEDGE_SITE before generating anything
    let modules = readModules ()

    // Step 3+4: reflect each module, then concatenate into the combined lists.
    let perModule = modules |> List.map reflectModule

    let domainTypes = perModule |> List.collect (fun (d, _, _, _) -> d)
    let wsTypes = perModule |> List.collect (fun (_, w, _, _) -> w)
    let endpoints = perModule |> List.collect (fun (_, _, e, _) -> e)
    let metas = perModule |> List.collect (fun (_, _, _, m) -> m)

    // D5 guard: Gen keys FK + topo-sort resolution on the unprefixed domain type
    // short name (DisplayName), so two modules sharing one would silently collapse
    // their tables and emit duplicate types. Keep short names globally unique; fail
    // loudly here rather than miscompile (see notes/MODULES.md, convergence plan).
    match metas |> List.countBy (fun m -> m.DisplayName) |> List.filter (fun (_, n) -> n > 1) with
    | [] -> ()
    | dups ->
        let names = dups |> List.map (fun (name, n) -> sprintf "%s (x%d)" name n) |> String.concat ", "
        failwithf "gen-modules: domain type short-name(s) collide across modules: %s. Rename so every module's domain types are globally unique (see notes/MODULES.md)." names

    // Split: an OWNED content module emits its own surface (compiled from
    // packages/modules/<m>/generated), so the site emits Codecs/Db/ClientGen/AdminGen and a
    // RouteContract for the identity/root slice only. schema.sql + Routes stay COMBINED
    // (cross-module FKs, one dispatch). One-off single-apps have no owned modules ->
    // identity slice = the whole app.
    let ownedModules = modules |> List.filter (fun m -> m.Owned)
    let idPer = modules |> List.filter (fun m -> not m.Owned) |> List.map reflectModule
    let idDomainTypes = idPer |> List.collect (fun (d, _, _, _) -> d)
    let idWsTypes = idPer |> List.collect (fun (_, w, _, _) -> w)
    let idEndpoints = idPer |> List.collect (fun (_, _, e, _) -> e)
    let idMetas = idPer |> List.collect (fun (_, _, _, m) -> m)

    // Per-composition glue (Routes / AdminGen / schema.sql) differs by which
    // modules a site composes, so when a site-specific manifest (gen-modules.<site>.json)
    // is in use, write it to a <name>.<site> committed path. The default site (no such
    // manifest, e.g. justat = the superset) keeps the plain path. This makes each site's
    // deployed glue a committed, gen-stable artifact and lets `HEDGE_SITE=ndct gen` avoid
    // clobbering the default — no regen-swap-restore dance. The identity slice
    // (Codecs/Db/ClientGen) is the SHARED, unsuffixed type surface every site's fsproj compiles
    // against, so ONLY the default composition (siteSuffix = "") writes it: a site manifest composes
    // different MODULES but must not overwrite the shared slice with its narrower reflection. (Before
    // this guard, `HEDGE_SITE=idealist gen` stripped the opt-in mobile helpers from the default files,
    // leaving the working tree dirty after every gate run.) This requires the default composition to be
    // a superset of every site's identity slice — true today (default identity+grants+mobile ⊇ each site).
    let site = System.Environment.GetEnvironmentVariable "HEDGE_SITE"
    let siteSuffix =
        if not (System.String.IsNullOrEmpty site) && File.Exists (sprintf "gen-modules.%s.json" site)
        then "." + site else ""

    // AdminGen — the identity slice's descriptors (an owned module's are in its own surface).
    // None is in admin until the host lists it.
    let admin = generateAdminFs "Server.AdminGen" idMetas
    writeIfChanged (sprintf "src/Server/generated/AdminGen%s.fs" siteSuffix) admin

    // Db — identity slice: shared/unsuffixed, so only the default composition writes it (see above).
    let db = generateDbFs "Server.Db" idMetas
    if siteSuffix = "" then writeIfChanged "src/Server/generated/Db.fs" db

    // schema.sql — combined (cross-module FKs + topo span all modules).
    let schemaSql = generateSchemaSql metas
    writeIfChanged (sprintf "schema%s.sql" siteSuffix) schemaSql

    // Codecs — identity slice: shared/unsuffixed, default composition only (see Db above).
    let codecs = generateCodecsFs idDomainTypes idEndpoints idWsTypes "Codecs" true
    if siteSuffix = "" then writeIfChanged "src/Codecs/generated/Codecs.fs" codecs

    // ClientGen — identity slice: shared/unsuffixed, default composition only (see Db above).
    let clientGen = generateClientGenFs idEndpoints idWsTypes "Client.ClientGen" "Codecs"
    if siteSuffix = "" then writeIfChanged "src/Client/generated/ClientGen.fs" clientGen

    // RouteContract — the site's own endpoints (the identity/root slice), in the shape a module's
    // have: a Handlers record and a dispatch, bound by the app's Server.Composition. Shared and
    // unsuffixed like Codecs above, so only the default composition writes it. A site with no
    // endpoints of its own has none.
    let hasOwnRoutes = not (List.isEmpty idEndpoints)
    if hasOwnRoutes && siteSuffix = "" then
        writeIfChanged "src/Server/generated/RouteContract.fs"
            (generateRouteContractFs "Server.RouteContract" "Codecs" idEndpoints)

    // Routes — the composer over every route contract this site has: its own first, then each
    // owned module's. Whatever the composition, the host binds one Handlers record for each.
    let contracts = [ if hasOwnRoutes then "Server" ] @ (ownedModules |> List.map (fun m -> m.Namespace))
    writeIfChanged (sprintf "src/Server/generated/Routes%s.fs" siteSuffix) (generateRoutesFs contracts)

    // Step 8: the authored files an app's own endpoints need, written once (never over an existing
    // file): a stub per handler, and those handlers bound into the contract above. A site with no
    // endpoints of its own needs neither, and gets neither.
    if hasOwnRoutes && not (File.Exists "src/Server/Handlers.fs") then
        writeIfChanged "src/Server/Handlers.fs" (generateHandlersFs idEndpoints)
        printfn "  Created handler stubs: src/Server/Handlers.fs"
    if hasOwnRoutes && not (File.Exists "src/Server/Composition.fs") then
        writeIfChanged "src/Server/Composition.fs" (generateCompositionFs idEndpoints)
        printfn "  Created the route binding: src/Server/Composition.fs"

    printfn "Generated %d domain types, %d endpoints, %d WS events" (List.length domainTypes) (List.length endpoints) (List.length wsTypes)

    // Migration support
    let hasMigrate = argv |> Array.exists (fun a -> a = "migrate")
    let hasDryRun = argv |> Array.exists (fun a -> a = "--dry-run")
    let hasRemote = argv |> Array.exists (fun a -> a = "--remote")

    if hasMigrate then runMigrate metas hasDryRun hasRemote (parseIntent argv) else 0

/// Print the recreate migration SQL for one domain type without touching D1 — the
/// live columns are synthesized from the model (a FK-only change, the estate's real
/// recreate trigger, leaves columns identical). Lets a local SQLite test apply the
/// generator's ACTUAL output for a populated parent+children rebuild (test/recreate).
let private runEmitRecreate (displayName: string) =
    validateSite ()
    let metas = readModules () |> List.collect (fun mo -> let _, _, _, ms = reflectModule mo in ms)
    let metasByName = metas |> List.map (fun m -> m.DisplayName, m) |> Map.ofList
    match metasByName |> Map.tryFind displayName with
    | None ->
        eprintfn "emit-recreate: no domain type '%s' in this composition (have: %s)"
            displayName (metas |> List.map (fun m -> m.DisplayName) |> String.concat ", ")
        1
    | Some m ->
        let asModelled (t: TableMeta) = Some (t.DbFields |> List.map (fun f -> toSnakeCase f.Name) |> Set.ofList)
        printfn "%s" (generateRecreateTableSql m asModelled metasByName)
        0

/// Print the migration that would take a SQLite file to the model, without a D1 and without
/// writing a migration file: what `migrate` would write for a database of that schema. For
/// rehearsing a migration on a copy of a database, and for test/rename, which applies what is
/// printed and checks that the values are where they should be.
let private runEmitMigration (file: string) (argv: string array) : int =
    validateSite ()
    let metas = readModules () |> List.collect (fun mo -> let _, _, _, ms = reflectModule mo in ms)
    if not (File.Exists file) then
        eprintfn "emit-migration: no such file: %s" file
        1
    else
        let header = sprintf "-- Migration for a database like %s" (Path.GetFileName file)
        let plan, notes = planMigration (sqliteQuery file) metas (parseIntent argv) header
        for note in notes do
            eprintfn "%s" note
        match plan with
        | Refused lines ->
            for line in lines do
                eprintfn "%s" line
            1
        | UpToDate ->
            eprintfn "No schema changes detected."
            0
        | Migration sql ->
            printfn "%s" sql
            0

/// Read-only deploy guardrail: diff the live (remote/local) schema for the current
/// HEDGE_SITE against the model and return a non-zero exit code if any change is
/// pending — WITHOUT writing a migration file or regenerating source. `predeploy`
/// runs this so a deploy can't ship code whose schema isn't live yet (e.g. a tenant
/// missing the grants table → /api/admin/Grant 500). Blocking only; the actual
/// migration stays a deliberate human step (see estate-migration-rollout). The
/// per-table diff conditions mirror runMigrate's — keep the two in sync.
let private runCheck (remote: bool) : int =
    validateSite ()
    let metas = readModules () |> List.collect (fun mo -> let _, _, _, ms = reflectModule mo in ms)
    let metasByName = metas |> List.map (fun m -> m.DisplayName, m) |> Map.ofList
    let dbName = getDbName ()
    let siteLabel = match hedgeSite () with s when System.String.IsNullOrEmpty s -> "default" | s -> s
    if dbName = "" then
        eprintfn "check: could not find database_name for site '%s' in wrangler.toml" siteLabel
        1
    else
        printfn "Schema check: %s database %s (site: %s)." (if remote then "REMOTE" else "local") dbName siteLabel
        let query = wranglerQuery remote dbName
        let currentTableSet = getCurrentTables query |> Set.ofList
        let pending = ResizeArray<string>()
        for m in topoSort metas metasByName do
            if not (currentTableSet |> Set.contains m.TableName) then
                pending.Add(sprintf "missing table '%s'" m.TableName)
            else
                let changes = diffTable m (getTableColumns query m.TableName)
                let fkChanged = getTableForeignKeys query m.TableName <> desiredForeignKeys m metasByName
                let currentIdx = getTableIndexes query m.TableName
                let desiredIdx = desiredIndexes m
                // By name: an index whose uniqueness changed is in both differences, and is one change.
                let idxDelta =
                    Set.union (Set.difference desiredIdx currentIdx) (Set.difference currentIdx desiredIdx) |> Set.map fst
                if not changes.IsEmpty || fkChanged || not idxDelta.IsEmpty then
                    let bits =
                        [ if not changes.IsEmpty then sprintf "%d column change(s)" (List.length changes)
                          if fkChanged then "FK change"
                          if not idxDelta.IsEmpty then sprintf "%d index change(s)" idxDelta.Count ]
                    pending.Add(sprintf "table '%s': %s" m.TableName (String.concat ", " bits))
        if pending.Count = 0 then
            printfn "OK: %s matches the model — no pending schema changes." dbName
            0
        else
            eprintfn "DEPLOY BLOCKED: %s (site: %s) has %d pending schema change(s):" dbName siteLabel pending.Count
            for p in pending do eprintfn "  - %s" p
            eprintfn "Migrate this site before deploying (npm run migrate:remote:dry to generate the diff, review, then apply). See estate-migration-rollout."
            1

[<EntryPoint>]
let main (argv: string array) =
    // Module-emit pass: `-- module <path>` writes that module's own generated surface.
    // Otherwise the site-emit pass runs (per app, the default `npm run gen`).
    match argv |> Array.tryFindIndex ((=) "module") with
    | Some i when i + 1 < argv.Length ->
        emitModuleSurface (readModuleManifest argv.[i + 1])
        0
    | _ ->
        match argv |> Array.tryFindIndex ((=) "emit-recreate") with
        | Some i when i + 1 < argv.Length -> runEmitRecreate argv.[i + 1]
        | _ ->
            match argv |> Array.tryFindIndex ((=) "emit-migration") with
            | Some i when i + 1 < argv.Length -> runEmitMigration argv.[i + 1] argv
            | _ ->
                if argv |> Array.exists ((=) "check") then
                    runCheck (argv |> Array.exists ((=) "--remote"))
                else runSite argv
