/// The migration engine: reads a live schema (D1 through wrangler, or a SQLite file), diffs it
/// against the model, and plans, writes and applies the migration.
module Gen.Migrate

open System
open System.IO
open Hedge.Interface
open Hedge.Schema
open Gen.Model
open Gen.Emit.SchemaSql
open Gen.Site

// ============================================================
// Migration support (.NET equivalents)
// ============================================================

type ColInfo = {
    ColName: string
    ColType: string
    NotNull: bool
    IsPk: bool
}

/// What a child process came to: its exit code, and what it wrote to each stream.
type Ran = { Code: int; Out: string; Err: string }

/// Run a command to its end. Both streams are read as they are written: a child that fills one
/// while the other is being waited on would otherwise hang, and what it says on stderr is where
/// wrangler puts the reason for a failure.
let runProcess (cmd: string) (args: string) : Ran =
    let psi = Diagnostics.ProcessStartInfo(cmd, args)
    psi.RedirectStandardOutput <- true
    psi.RedirectStandardError <- true
    psi.UseShellExecute <- false
    psi.CreateNoWindow <- true
    let p = Diagnostics.Process.Start(psi)
    let err = p.StandardError.ReadToEndAsync()
    let output = p.StandardOutput.ReadToEnd()
    p.WaitForExit()
    { Code = p.ExitCode; Out = output; Err = err.Result }

/// A command's standard output, for a caller that reads an answer out of it (a query).
let execProcess (cmd: string) (args: string) : string = (runProcess cmd args).Out

let wranglerQuery (remote: bool) (dbName: string) (sql: string) : Text.Json.JsonElement array =
    let escaped = sql.Replace("\"", "\\\"")
    let target = if remote then "--remote" else "--local"
    // --env <site> is required for wrangler to resolve a per-[env.<site>] database.
    let args = sprintf "wrangler d1 execute %s%s %s --command \"%s\" --json" dbName (siteEnvFlag ()) target escaped
    let output = execProcess "npx" args
    // npx/wrangler can wrap the JSON in banners or update notices on stdout — notably on
    // the FIRST (cold) invocation in a run, which used to crash the diff with a
    // KeyNotFoundException. Isolate the JSON payload: from the first '[' or '{' to the
    // matching last bracket, dropping any leading/trailing noise before parsing.
    let jsonText =
        let starts = [ output.IndexOf('['); output.IndexOf('{') ] |> List.filter (fun i -> i >= 0)
        match starts with
        | [] -> failwithf "wrangler returned no JSON (is it authenticated?). Raw output:\n%s" output
        | _ ->
            let s = List.min starts
            let closeCh = if output.[s] = '[' then ']' else '}'
            let e = output.LastIndexOf(closeCh)
            if e > s then output.Substring(s, e - s + 1) else output.Substring(s)
    let doc = Text.Json.JsonDocument.Parse(jsonText)
    // wrangler's `d1 execute --json` shape varies by version/target: --local wraps the
    // statement result in an array ([{ results, … }]), --remote has returned the bare
    // object ({ results, … }), and some versions nest under { result: [ … ] }. Find the
    // `results` array wherever it sits rather than assuming a fixed shape.
    let rec findResults (el: Text.Json.JsonElement) : Text.Json.JsonElement option =
        match el.ValueKind with
        | Text.Json.JsonValueKind.Object ->
            match el.TryGetProperty("results") with
            | true, r when r.ValueKind = Text.Json.JsonValueKind.Array -> Some r
            | _ -> el.EnumerateObject() |> Seq.tryPick (fun p -> findResults p.Value)
        | Text.Json.JsonValueKind.Array ->
            el.EnumerateArray() |> Seq.tryPick findResults
        | _ -> None
    match findResults doc.RootElement with
    | Some results -> [| for i in 0 .. results.GetArrayLength() - 1 -> results.[i] |]
    | None -> failwithf "wrangler JSON had no 'results' array. Payload:\n%s" jsonText

/// The database a diff reads, as the one thing the diff asks of it: the rows a statement returns.
/// `wranglerQuery remote dbName` is a D1; `sqliteQuery file` is a SQLite file (a copy of one, or a
/// test's), so the same diff can be run and its migration rehearsed without a D1.
type Query = string -> Text.Json.JsonElement array

let sqliteQuery (file: string) : Query =
    fun sql ->
        let output = execProcess "sqlite3" (sprintf "-json \"%s\" \"%s\"" file (sql.Replace("\"", "\\\"")))
        if String.IsNullOrWhiteSpace output then [||]
        else
            let doc = Text.Json.JsonDocument.Parse(output)
            [| for i in 0 .. doc.RootElement.GetArrayLength() - 1 -> doc.RootElement.[i] |]

let getCurrentTables (query: Query) : string list =
    let rows = query "SELECT name FROM sqlite_master WHERE type='table'"
    rows
    |> Array.map (fun r -> r.GetProperty("name").GetString())
    |> Array.filter (fun n ->
        not (n.StartsWith("d1_") || n.StartsWith("sqlite_") || n.StartsWith("_cf_")))
    |> Array.toList

let getTableColumns (query: Query) (tableName: string) : ColInfo list =
    let rows = query (sprintf "PRAGMA table_info(%s)" tableName)
    rows
    |> Array.map (fun r ->
        { ColName = r.GetProperty("name").GetString()
          ColType = r.GetProperty("type").GetString()
          NotNull = r.GetProperty("notnull").GetInt32() = 1
          IsPk = r.GetProperty("pk").GetInt32() = 1 })
    |> Array.toList

/// Current foreign keys of a table as a set of (fromColumn, referencedTable), for
/// diffing against the model's desired FKs (a change needs a table rebuild).
let getTableForeignKeys (query: Query) (tableName: string) : Set<string * string> =
    query (sprintf "PRAGMA foreign_key_list(%s)" tableName)
    |> Array.map (fun r -> r.GetProperty("from").GetString(), r.GetProperty("table").GetString())
    |> Set.ofArray

/// Current Gen-managed indexes (idx_*) of a table as (name, unique); sqlite auto-indexes are
/// ignored. Uniqueness is part of what an index is: a plain index and a unique one over the same
/// column share a name, so a diff by name alone would never see the one become the other.
let getTableIndexes (query: Query) (tableName: string) : Set<string * bool> =
    query (sprintf "PRAGMA index_list(%s)" tableName)
    |> Array.choose (fun r ->
        let name = r.GetProperty("name").GetString()
        if name.StartsWith "idx_" then Some (name, r.GetProperty("unique").GetInt32() = 1) else None)
    |> Set.ofArray

// ============================================================
// Schema diff
// ============================================================

type ColumnChange =
    | AddColumn of col: string * sqlTyp: string * notNull: bool
    | AlterColumn of col: string
    | DropColumn of col: string

let diffTable (m: TableMeta) (currentCols: ColInfo list) : ColumnChange list =
    let currentByName = currentCols |> List.map (fun c -> c.ColName, c) |> Map.ofList
    let changes = ResizeArray<ColumnChange>()

    for f in m.DbFields do
        let col = toSnakeCase f.Name
        let desiredType = sqlType f.Type
        let desiredNotNull = not (isNullable f) && not (isPrimaryKey f)

        match currentByName |> Map.tryFind col with
        | None ->
            changes.Add(AddColumn(col, desiredType, desiredNotNull))
        | Some current ->
            let typeMatch = current.ColType.ToUpper() = desiredType.ToUpper()
            let nullMatch = current.NotNull = desiredNotNull || current.IsPk
            if not typeMatch || not nullMatch then
                changes.Add(AlterColumn col)

    let desiredCols = m.DbFields |> List.map (fun f -> toSnakeCase f.Name) |> Set.ofList
    for current in currentCols do
        if not (desiredCols |> Set.contains current.ColName) then
            changes.Add(DropColumn current.ColName)

    changes |> Seq.toList

/// The model's desired foreign keys as (fromColumn, referencedTable) — resolved
/// through the composition, to diff against the live table's FKs.
let desiredForeignKeys (m: TableMeta) (metasByName: Map<string, TableMeta>) : Set<string * string> =
    m.DbFields
    |> List.collect (fun f ->
        f.Attrs |> List.choose (function
            | ForeignKey typeName ->
                metasByName |> Map.tryFind typeName |> Option.map (fun t -> toSnakeCase f.Name, t.TableName)
            | _ -> None))
    |> Set.ofList

/// The Gen-managed indexes the model expects, as (name, unique): the same list schema.sql is
/// generated from.
let desiredIndexes (m: TableMeta) : Set<string * bool> =
    managedIndexes m |> List.map (fun (name, create) -> name, create.StartsWith "CREATE UNIQUE ") |> Set.ofList

// ============================================================
// Migration SQL generation
// ============================================================

let generateAddColumnSql (tableName: string) (col: string) (typ: string) (notNull: bool) : string =
    if notNull then
        let defaultVal = if typ = "TEXT" then "''" else "0"
        sprintf "-- NOTE: Adding NOT NULL column with default value\nALTER TABLE %s ADD COLUMN %s %s NOT NULL DEFAULT %s;" tableName col typ defaultVal
    else
        sprintf "ALTER TABLE %s ADD COLUMN %s %s;" tableName col typ

/// `columnsNow` is the columns a table has at this point of the migration, or None if it is not in
/// the database yet (a table the same migration goes on to create has no rows to carry).
let generateRecreateTableSql (m: TableMeta) (columnsNow: TableMeta -> Set<string> option) (metasByName: Map<string, TableMeta>) : string =
    // Point a table's OWN self-referential FK at its <t>_new during the rebuild window.
    // generateCreateTable emits self-FKs as `REFERENCES <table>(...)`; the trailing "("
    // guards against prefix collisions (REFERENCES item( never matches REFERENCES items().
    // Without this the self-FK still names the live table, and DROPping it below leaves
    // <t>_new pointing at a table that's about to vanish — the deferred check then fails
    // at COMMIT even though PRAGMA foreign_key_check is clean (SQLite counts the drop as a
    // pending violation that the rename does not clear). Cross-table FKs name other tables
    // and are left untouched.
    let rewriteSelfRef (tableName: string) (ddl: string) =
        ddl.Replace(sprintf "REFERENCES %s(" tableName, sprintf "REFERENCES %s_new(" tableName)

    // Emit <t>_new + populate + drop-source + rename + indexes for one table, copying from
    // `sourceTable` (the live table for the parent; a *_bak snapshot for a child).
    let rebuildOne (t: TableMeta) (sourceTable: string) (insertColList: string) (selectList: string) : string list =
        let newDdl =
            (generateCreateTable t metasByName)
                .Replace(sprintf "CREATE TABLE %s" t.TableName, sprintf "CREATE TABLE %s_new" t.TableName)
            |> rewriteSelfRef t.TableName
        [ yield newDdl
          yield sprintf "INSERT INTO %s_new (%s) SELECT %s FROM %s;" t.TableName insertColList selectList sourceTable
          yield sprintf "DROP TABLE %s;" sourceTable
          yield sprintf "ALTER TABLE %s_new RENAME TO %s;" t.TableName t.TableName
          yield! generateIndexes t ]

    // For each schema column: copy it when the source table has it. If the schema
    // ADDS a NOT NULL column the source lacks, seed a default in the SELECT (it
    // can't be backfilled) so the populate INSERT never violates NOT NULL — the
    // old code silently omitted such columns, producing a broken migration. New
    // nullable/PK columns are omitted and default to NULL. A column the source has and
    // the schema does not is left behind: planMigration lets that happen only when asked.
    let copying (t: TableMeta) : string * string =
        let have = columnsNow t |> Option.defaultValue Set.empty
        let insertCols = ResizeArray<string>()
        let selectExprs = ResizeArray<string>()
        for f in t.DbFields do
            let col = toSnakeCase f.Name
            if have.Contains col then
                insertCols.Add col
                selectExprs.Add col
            elif not (isNullable f) && not (isPrimaryKey f) then
                insertCols.Add col
                selectExprs.Add (if sqlType f.Type = "TEXT" then "''" else "0")
        String.concat ", " insertCols, String.concat ", " selectExprs

    // Tables that reference m: DROPping a populated parent orphans their rows, which the
    // deferred check catches at COMMIT (a clean foreign_key_check notwithstanding). Rebuild
    // the whole cluster in one pass — stash + drop the children first so nothing references
    // the parent while it's rebuilt, then recreate the children from their snapshots. A
    // self-FK on m alone (the estate's real trigger: comments.parent_id) needs no children,
    // just the rewrite above.
    let allMetas =
        metasByName |> Map.toList |> List.map snd |> List.distinctBy (fun t -> t.TableName)
        |> List.filter (fun t -> (columnsNow t).IsSome)
    let referencesTable (t: TableMeta) (target: string) =
        desiredForeignKeys t metasByName |> Set.exists (fun (_, r) -> r = target)
    let children =
        allMetas |> List.filter (fun c -> c.TableName <> m.TableName && referencesTable c m.TableName)

    // The single-level cluster (parent + its direct children) covers the estate. A referencer
    // OUTSIDE the cluster pointing into it (a grandchild) or a child referencing another child
    // (not the parent) would need a wider/ordered rebuild this doesn't do — such SQL would
    // fail at COMMIT, so flag it loudly rather than ship a migration that silently breaks.
    let clusterNames = Set.ofList (m.TableName :: (children |> List.map (fun c -> c.TableName)))
    let externalReferencers =
        allMetas
        |> List.filter (fun t -> not (clusterNames.Contains t.TableName))
        |> List.filter (fun t -> desiredForeignKeys t metasByName |> Set.exists (fun (_, r) -> clusterNames.Contains r))
        |> List.map (fun t -> t.TableName)
    let interChildRefs =
        children
        |> List.filter (fun c ->
            desiredForeignKeys c metasByName
            |> Set.exists (fun (_, r) -> clusterNames.Contains r && r <> m.TableName && r <> c.TableName))
        |> List.map (fun c -> c.TableName)
    let unhandled = (externalReferencers @ interChildRefs) |> List.distinct

    let lines = ResizeArray<string>()
    if not unhandled.IsEmpty then
        lines.Add(sprintf "-- !!! WARNING: %s has referencing table(s) this auto-migration cannot" m.TableName)
        lines.Add(sprintf "-- !!! rebuild safely in one transaction: %s." (String.concat ", " unhandled))
        lines.Add("-- !!! (a table outside the parent+direct-children cluster references into it, or")
        lines.Add("-- !!!  two children reference each other). The SQL below WILL fail at COMMIT on a")
        lines.Add("-- !!!  populated DB. Rebuild by hand: snapshot every affected table, drop them")
        lines.Add("-- !!!  children-first, recreate parents-first, restore data, then verify")
        lines.Add("-- !!!  PRAGMA foreign_key_check is clean before applying.")
        lines.Add("")
    // Defer FK enforcement to the migration's (implicit) transaction commit so the
    // DROP + RENAME don't trip constraints mid-rebuild on a populated DB. This is D1's
    // documented mechanism — it runs migrations in an implicit transaction and forbids
    // toggling foreign_keys inside one
    // (https://developers.cloudflare.com/d1/sql-api/foreign-keys/). Any real violation
    // still surfaces at commit, so review + test a recreate before applying it remotely
    // (remote migrations are never auto-applied).
    lines.Add("PRAGMA defer_foreign_keys = on;")

    // Stash + drop children (children-first) so nothing references the parent as it rebuilds.
    for c in children do
        lines.Add(sprintf "CREATE TABLE %s_bak AS SELECT * FROM %s;" c.TableName c.TableName)
        lines.Add(sprintf "DROP TABLE %s;" c.TableName)

    // Rebuild the parent from its live table (with the NOT-NULL-seeding column mapping).
    let colList, selList = copying m
    lines.AddRange(rebuildOne m m.TableName colList selList)

    // Recreate each child from its snapshot, by the same mapping: a child comes out of its
    // parent's rebuild as its own model has it (columns, FKs, indexes), whatever it was before.
    for c in children do
        let childCols, childSel = copying c
        lines.AddRange(rebuildOne c (sprintf "%s_bak" c.TableName) childCols childSel)

    lines |> String.concat "\n"

// ============================================================
// Migration file management
// ============================================================

let extractLeadingNumber (s: string) : int option =
    let mutable endIdx = 0
    while endIdx < s.Length && Char.IsDigit s.[endIdx] do
        endIdx <- endIdx + 1
    if endIdx > 0 then
        Some (int (s.Substring(0, endIdx)))
    else None

let nextMigrationNumber () : int =
    if not (Directory.Exists "migrations") then 1
    else
        let files = Directory.GetFiles("migrations") |> Array.map Path.GetFileName
        let numbers =
            files
            |> Array.choose extractLeadingNumber
        if numbers.Length = 0 then 1
        else (Array.max numbers) + 1

let writeMigration (sql: string) : string =
    if not (Directory.Exists "migrations") then
        Directory.CreateDirectory("migrations") |> ignore
    let num = nextMigrationNumber ()
    let padded = sprintf "%04d" num
    let filename = sprintf "migrations/%s_auto.sql" padded
    File.WriteAllText(filename, sql)
    filename

// ============================================================
// Migrate command
// ============================================================

/// What the person running migrate says about the change, because the model cannot say it: once a
/// field is renamed, the old database and the new model look exactly as they would had one field
/// been deleted and another added. `--rename table.column=new_column` keeps the column's values
/// under the new name; `--drop table.column` lets them go. Told neither, migrate writes nothing
/// (planMigration), so no migration discards a column that nobody asked it to.
type Intent =
    { Renames: (string * string * string) list   // table, the column as the database has it, as the model has it
      Drops: Set<string * string> }              // table, column

let parseIntent (argv: string array) : Intent =
    let valuesOf (flag: string) (shape: string) =
        [ for i in 0 .. argv.Length - 1 do
            if argv.[i] = flag then
                if i + 1 >= argv.Length || argv.[i + 1].StartsWith "--" then
                    failwithf "%s needs a value: %s %s" flag flag shape
                yield argv.[i + 1] ]
    let column (flag: string) (text: string) =
        match text.Split('.') with
        | [| table; column |] when table <> "" && column <> "" -> table, column
        | _ -> failwithf "%s %s: expected table.column" flag text
    { Renames =
        valuesOf "--rename" "table.column=new_column"
        |> List.map (fun value ->
            match value.Split('=') with
            | [| from; into |] when into <> "" && not (into.Contains ".") ->
                let table, column = column "--rename" from
                table, column, into
            | _ -> failwithf "--rename %s: expected table.column=new_column" value)
      Drops = valuesOf "--drop" "table.column" |> List.map (column "--drop") |> Set.ofList }

type Plan =
    | UpToDate                 // the database already matches the model
    | Migration of string      // the SQL that takes it there
    | Refused of string list   // why nothing was written, as lines to print

/// The migration that takes the database `query` reads to the model, or the reason there is none,
/// and what there is to tell whoever ran it. Renames go first, as plain RENAME COLUMN statements,
/// and the rest is diffed against the database as it will then be: so a rename costs no rebuild,
/// and a rebuild later in the same migration (the table's own, or its parent's, which snapshots
/// it) copies the column by the name it has by then.
let planMigration (query: Query) (metas: TableMeta list) (intent: Intent) (header: string) : Plan * string list =
    let metasByName = metas |> List.map (fun m -> m.DisplayName, m) |> Map.ofList
    let currentTables = getCurrentTables query
    let currentTableSet = currentTables |> Set.ofList
    let modelTables = metas |> List.map (fun m -> m.TableName) |> Set.ofList

    let unmeant = ResizeArray<string>()   // something said that the database or the model contradicts
    let losses = ResizeArray<string>()    // values that would go without anyone having said so
    let notes = ResizeArray<string>()
    let renames = ResizeArray<string>()
    let drops = ResizeArray<string>()     // columns left behind because that was asked
    let parts = ResizeArray<string>()

    for (table, column, into) in intent.Renames do
        if not (modelTables.Contains table) then
            unmeant.Add(sprintf "--rename %s.%s=%s: the model has no table %s." table column into table)
    for (table, column) in intent.Drops do
        if not (modelTables.Contains table) then
            unmeant.Add(sprintf "--drop %s.%s: the model has no table %s." table column table)

    // First, every table that is already there: what was said of it, what would change, and
    // whether anything would be lost. Nothing is written yet, because what one table needs can
    // already have been done by the time its turn comes (a parent's rebuild carries its children).
    let pending = Collections.Generic.Dictionary<string, Set<string> * ColumnChange list * bool * Set<string * bool> * Set<string * bool>>()
    for m in metas |> List.filter (fun m -> currentTableSet.Contains m.TableName) do
        let t = m.TableName
        let liveCols = getTableColumns query t
        let live = liveCols |> List.map (fun c -> c.ColName) |> Set.ofList
        let desired = m.DbFields |> List.map (fun f -> toSnakeCase f.Name) |> Set.ofList

        // What was said of this table's columns, held against both sides before it is believed.
        let mutable renamed : Map<string, string> = Map.empty
        for (_, column, into) in intent.Renames |> List.filter (fun (table, _, _) -> table = t) do
            let said = sprintf "--rename %s.%s=%s" t column into
            if not (desired.Contains into) then
                unmeant.Add(sprintf "%s: the model's %s has no column %s." said t into)
            elif desired.Contains column then
                unmeant.Add(sprintf "%s: %s is still in the model, so it has not been renamed." said column)
            elif live.Contains column && live.Contains into then
                unmeant.Add(sprintf "%s: the database has both columns already." said)
            elif renamed |> Map.exists (fun from target -> from = column || target = into) then
                unmeant.Add(sprintf "%s: said twice, or two columns renamed to one." said)
            elif live.Contains column then
                renamed <- renamed |> Map.add column into
            elif live.Contains into then
                notes.Add(sprintf "%s.%s is already called %s in this database: nothing to rename." t column into)
            else
                unmeant.Add(sprintf "%s: the database's %s has no column %s." said t column)
        let nameNow (column: string) = renamed |> Map.tryFind column |> Option.defaultValue column
        for KeyValue(column, into) in renamed do
            renames.Add(sprintf "ALTER TABLE %s RENAME COLUMN %s TO %s;" t column into)

        // From here the table is read as it will be once the renames above have run.
        let currentCols = liveCols |> List.map (fun c -> { c with ColName = nameNow c.ColName })
        let changes = diffTable m currentCols
        let added = changes |> List.choose (function AddColumn(col, typ, _) -> Some (col, typ) | _ -> None)

        for change in changes do
            match change with
            | DropColumn col when intent.Drops.Contains (t, col) ->
                notes.Add(sprintf "%s.%s is dropped and its values discarded, as asked." t col)
                drops.Add(sprintf "--   %s.%s" t col)
            | DropColumn col ->
                let typeOf =
                    currentCols |> List.tryFind (fun c -> c.ColName = col)
                    |> Option.map (fun c -> c.ColType.ToUpper()) |> Option.defaultValue ""
                // A column the model adds may be this one under a new name: one of its type first.
                let sameType, others = added |> List.partition (fun (_, typ) -> typ.ToUpper() = typeOf)
                losses.Add(sprintf "  %s.%s is in the database and not in the model: its values would be discarded." t col)
                for (into, _) in sameType @ others do
                    losses.Add(sprintf "      to keep them as %s:  --rename %s.%s=%s" into t col into)
                losses.Add(sprintf "      to let them go:  --drop %s.%s" t col)
            | _ -> ()
        for (_, column) in intent.Drops |> Set.filter (fun (table, _) -> table = t) do
            if renamed.ContainsKey column then
                unmeant.Add(sprintf "--drop %s.%s: that column is being renamed, not dropped." t column)
            elif desired.Contains column then
                unmeant.Add(sprintf "--drop %s.%s: the model still has that column." t column)
            elif not (live.Contains column) then
                notes.Add(sprintf "%s.%s is not in this database: nothing to drop." t column)

        // Beyond columns, diff the model's FKs and Gen-managed indexes against the
        // live table — otherwise a FK/unique/index change silently produces no
        // migration (schema evolution weaker than generation).
        let fkChanged =
            (getTableForeignKeys query t |> Set.map (fun (from, target) -> nameNow from, target))
            <> desiredForeignKeys m metasByName
        let currentIdx = getTableIndexes query t
        let desiredIdx = desiredIndexes m
        pending.[t] <-
            (currentCols |> List.map (fun c -> c.ColName) |> Set.ofList, changes, fkChanged,
             Set.difference desiredIdx currentIdx, Set.difference currentIdx desiredIdx)

    // Then the statements, parents before children. A table that a rebuild has already brought to
    // its model (its own, or its parent's) has nothing left to do, and its columns are the model's.
    let rebuilt = Collections.Generic.HashSet<string>()
    let columnsNow (t: TableMeta) : Set<string> option =
        if rebuilt.Contains t.TableName then Some (t.DbFields |> List.map (fun f -> toSnakeCase f.Name) |> Set.ofList)
        else
            match pending.TryGetValue t.TableName with
            | true, (columns, _, _, _, _) -> Some columns
            | _ -> None
    for m in topoSort metas metasByName do
        let t = m.TableName
        match pending.TryGetValue t with
        | false, _ ->
            parts.Add(sprintf "-- New table: %s" t)
            parts.Add(generateCreateTable m metasByName)
            for idx in generateIndexes m do
                parts.Add(idx)
            parts.Add("")
        | true, _ when rebuilt.Contains t -> ()
        | true, (_, changes, fkChanged, idxToAdd, idxToDrop) ->
            let hasOnlyAdds =
                not changes.IsEmpty && (changes |> List.forall (function AddColumn _ -> true | _ -> false))
            // Column type/drop changes OR any FK change need a full rebuild (SQLite
            // can't ALTER a constraint); the rebuild also restores the right indexes.
            let needsRecreate = (not changes.IsEmpty && not hasOnlyAdds) || fkChanged

            if needsRecreate || not changes.IsEmpty || not idxToAdd.IsEmpty || not idxToDrop.IsEmpty then
                parts.Add(sprintf "-- Changes to %s" t)

                if needsRecreate then
                    // Rebuild reconciles columns, FKs, and indexes in one step, for the table and
                    // for every table that references it.
                    parts.Add(generateRecreateTableSql m columnsNow metasByName)
                    rebuilt.Add t |> ignore
                    for child in metas do
                        if pending.ContainsKey child.TableName
                           && (desiredForeignKeys child metasByName |> Set.exists (fun (_, target) -> target = t)) then
                            rebuilt.Add child.TableName |> ignore
                else
                    // Additive-only: ADD COLUMN(s), then reconcile indexes directly. An index
                    // whose uniqueness changed is in both sets: dropped, then made again.
                    for change in changes do
                        match change with
                        | AddColumn(col, typ, notNull) ->
                            parts.Add(generateAddColumnSql t col typ notNull)
                        | _ -> ()
                    for (name, _) in idxToDrop do
                        parts.Add(sprintf "DROP INDEX %s;" name)
                    let idxStmts = generateIndexes m
                    for (name, _) in idxToAdd do
                        match idxStmts |> List.tryFind (fun s -> s.Contains(sprintf " %s ON " name)) with
                        | Some stmt -> parts.Add stmt
                        | None -> ()

                parts.Add("")

    for t in currentTables do
        if not (modelTables.Contains t) then
            notes.Add(sprintf "WARNING: Table '%s' exists in DB but not in Domain.fs (not auto-dropped)" t)

    let plan =
        if unmeant.Count > 0 || losses.Count > 0 then
            Refused
                [ if losses.Count > 0 then
                      yield "Nothing written: this migration would discard values that nobody asked it to."
                      yield ""
                      yield! losses
                      yield ""
                      yield "A field renamed and a field deleted look the same from here. Add what is meant to the"
                      yield "same command (npm run migrate -- <the option above>) and run it again."
                  if unmeant.Count > 0 then
                      if losses.Count > 0 then yield ""
                      yield "Nothing written: what was asked does not fit the database and the model."
                      yield ""
                      for line in unmeant do
                          yield "  " + line ]
        elif renames.Count = 0 && parts.Count = 0 then
            UpToDate
        else
            Migration
                ([ yield header
                   yield ""
                   if drops.Count > 0 then
                       yield "-- Dropped because that was asked (--drop): these columns are not copied when their"
                       yield "-- tables are rebuilt below, and their values are discarded."
                       yield! drops
                       yield ""
                   if renames.Count > 0 then
                       yield "-- Renamed columns: the values stay, under the new names."
                       yield! renames
                       yield ""
                   yield! parts ]
                 |> String.concat "\n")
    plan, List.ofSeq notes

let runMigrate (metas: TableMeta list) (dryRun: bool) (remote: bool) (intent: Intent) : int =
    let dbName = getDbName ()
    let envFlag = siteEnvFlag ()   // introspection + apply target the same site
    let siteLabel = match hedgeSite () with s when System.String.IsNullOrEmpty s -> "default" | s -> s
    if dbName = "" then
        // Nothing was diffed or applied, so this is a failure to whoever ran it (npm, a script).
        eprintfn "ERROR: Could not find database_name for site '%s' in wrangler.toml" siteLabel
        1
    else
        printfn "Diffing schema against the %s database (%s, site: %s)." (if remote then "REMOTE" else "local") dbName siteLabel
        // Label the target so a generated migration is self-evidently for one site/db,
        // not silently anonymous (the migrations/ dir is shared across envs today).
        let header = sprintf "-- Auto-generated migration for site: %s (db: %s)" siteLabel dbName
        let plan, notes = planMigration (wranglerQuery remote dbName) metas intent header
        for note in notes do
            printfn "%s" note
        match plan with
        | Refused lines ->
            for line in lines do
                eprintfn "%s" line
            1
        | UpToDate ->
            printfn "No schema changes detected."
            0
        | Migration migrationSql ->
            let filename = writeMigration migrationSql
            printfn "Generated migration: %s" filename

            if dryRun then
                printfn "(dry-run: migration file written but not applied)"
                0
            elif remote then
                // Remote is production — never auto-apply. Write the file, and let a
                // human review it and apply deliberately.
                printfn "Review the migration, then apply it yourself:"
                printfn "  npx wrangler d1 migrations apply %s --remote%s" dbName envFlag
                0
            else
                let args = sprintf "wrangler d1 migrations apply %s --local%s" dbName envFlag
                let ran = runProcess "npx" args
                printfn "%s" ran.Out
                if ran.Code = 0 then
                    printfn "Migration applied locally."
                    0
                else
                    // The file is written and the database is as it was. Say so, and fail.
                    if not (String.IsNullOrWhiteSpace ran.Err) then eprintfn "%s" ran.Err
                    eprintfn "ERROR: the migration was NOT applied: wrangler exited with %d." ran.Code
                    eprintfn "  %s is written. Put the cause right, then apply it:" filename
                    eprintfn "  npx %s" args
                    1
