/// Emits Db.fs: row parsers and the typed select/insert/update/delete helpers.
module Gen.Emit.Db

open System
open Hedge.Interface
open Hedge.Schema
open Gen.Model

// ============================================================
// Db.fs generation
// ============================================================

let rec fsType (ft: FieldType) =
    match ft with
    | FString -> "string"
    | FInt -> "int"
    | FBool -> "bool"
    | FOption inner -> sprintf "%s option" (fsType inner)
    | FList inner -> sprintf "%s list" (fsType inner)
    | FRecord name -> name

let rowParserExpr (col: string) (ft: FieldType) =
    match ft with
    | FString -> sprintf "rowStr row \"%s\"" col
    | FInt -> sprintf "rowInt row \"%s\"" col
    | FBool -> sprintf "rowBool row \"%s\"" col
    | FOption FString -> sprintf "rowStrOpt row \"%s\"" col
    | FOption FInt -> sprintf "rowIntOpt row \"%s\"" col
    | _ -> sprintf "getProp row \"%s\" |> unbox" col

let bindExpr (fieldName: string) (ft: FieldType) =
    match ft with
    | FString | FInt | FBool -> sprintf "box create.%s" fieldName
    | FOption FString -> sprintf "optToDb create.%s" fieldName
    | FOption FInt -> sprintf "optIntToDb create.%s" fieldName
    | _ -> sprintf "box create.%s" fieldName

let generateDbTable (m: TableMeta) : string list =
    let plural = m.DisplayName + "s"

    let lines = ResizeArray<string>()
    let emit (s: string) = lines.Add(s)

    emit ""
    emit "// ============================================================"
    emit (sprintf "// %s (%s)" m.DisplayName m.TableName)
    emit "// ============================================================"

    // Row type
    emit ""
    emit (sprintf "type %sRow = {" m.DisplayName)
    for f in m.DbFields do
        emit (sprintf "    %s: %s" f.Name (fsType f.Type))
    emit "}"

    // Create type
    if not m.MutableFields.IsEmpty then
        emit ""
        emit (sprintf "type %sCreate = {" m.DisplayName)
        for f in m.MutableFields do
            emit (sprintf "    %s: %s" f.Name (fsType f.Type))
        emit "}"

    // Row parser
    emit ""
    emit (sprintf "let parse%sRow (row: obj) : %sRow =" m.DisplayName m.DisplayName)
    let dbFieldsWithCols = List.zip m.DbFields m.Cols
    match dbFieldsWithCols with
    | [] -> ()
    | [(f, col)] ->
        emit (sprintf "    { %s = %s }" f.Name (rowParserExpr col f.Type))
    | (f0, col0) :: rest ->
        emit (sprintf "    { %s = %s" f0.Name (rowParserExpr col0 f0.Type))
        let lastIdx = rest.Length - 1
        rest |> List.iteri (fun i (f, col) ->
            if i = lastIdx then
                emit (sprintf "      %s = %s }" f.Name (rowParserExpr col f.Type))
            else
                emit (sprintf "      %s = %s" f.Name (rowParserExpr col f.Type)))

    // selectAll
    emit ""
    emit (sprintf "let select%s (db: D1Database) : D1PreparedStatement =" plural)
    emit (sprintf "    db.prepare(\"%s\")" m.SelectAll)

    // selectOne
    emit ""
    emit (sprintf "let select%s (id: string) (db: D1Database) : D1PreparedStatement =" m.DisplayName)
    emit (sprintf "    bind (db.prepare(\"%s\")) [| box id |]" m.SelectOne)

    // insert
    if not m.MutableFields.IsEmpty then
        let insertCols = ResizeArray<string>()
        let insertVals = ResizeArray<string>()

        if m.HasPk then
            insertCols.Add(m.PkCol)
            insertVals.Add("box id")

        for f in m.MutableFields do
            insertCols.Add(toSnakeCase f.Name)
            insertVals.Add(bindExpr f.Name f.Type)

        match m.CreateTsCol with
        | Some created ->
            insertCols.Add(created)
            insertVals.Add("box now")
        | None -> ()

        let colList = insertCols |> String.concat ", "
        let placeholders = insertCols |> Seq.map (fun _ -> "?") |> String.concat ", "
        let valList = insertVals |> String.concat "; "

        // CP-D: the row id and creation timestamp are CALLER-supplied, not read from the ambient
        // newId()/epochNow() here — so a composed Services can inject a deterministic id/clock and
        // an insert becomes a pure function of its inputs. (Updates still stamp epochNow below.)
        let idParam = if m.HasPk then " (id: string)" else ""
        let nowParam = if m.HasCreateTs then " (now: int)" else ""
        emit ""
        emit (sprintf "let insert%s (db: D1Database)%s%s (create: %sCreate) =" m.DisplayName idParam nowParam m.DisplayName)
        emit "    let stmt ="
        emit (sprintf "        bind (db.prepare(\"INSERT INTO %s (%s) VALUES (%s)\"))" m.TableName colList placeholders)
        emit (sprintf "             [| %s |]" valList)

        if m.HasPk && m.HasCreateTs then
            emit "    {| Stmt = stmt; Id = id; CreatedAt = now |}"
        elif m.HasPk then
            emit "    {| Stmt = stmt; Id = id |}"
        elif m.HasCreateTs then
            emit "    {| Stmt = stmt; CreatedAt = now |}"
        else
            emit "    {| Stmt = stmt |}"

    // update
    if not m.MutableFields.IsEmpty then
        let setCols = ResizeArray<string * string>()
        for f in m.MutableFields do
            setCols.Add(toSnakeCase f.Name, bindExpr f.Name f.Type)
        match m.UpdateTsCol with
        | Some updated -> setCols.Add(updated, "box now")
        | None -> ()

        let setClause = setCols |> Seq.map (fun (col, _) -> sprintf "%s = ?" col) |> String.concat ", "
        let updateVals = setCols |> Seq.map snd |> Seq.toList
        let allVals = updateVals @ ["box id"] |> String.concat "; "

        emit ""
        emit (sprintf "let update%s (id: string) (create: %sCreate) (db: D1Database) : D1PreparedStatement =" m.DisplayName m.DisplayName)
        if m.HasUpdateTs then emit "    let now = epochNow()"
        emit (sprintf "    bind (db.prepare(\"UPDATE %s SET %s WHERE %s = ?\"))" m.TableName setClause m.PkCol)
        emit (sprintf "         [| %s |]" allVals)

    // delete
    emit ""
    emit (sprintf "let delete%s (id: string) (db: D1Database) : D1PreparedStatement =" m.DisplayName)
    emit (sprintf "    bind (db.prepare(\"%s\")) [| box id |]" m.Delete)

    // FK selectors — carry the soft-delete filter so relationship reads (e.g. a
    // post's comments) never surface soft-deleted rows, matching the single-row and
    // list selectors above.
    let sdCol =
        m.DbFields |> List.tryPick (fun f ->
            if f.Attrs |> List.exists (function SoftDelete -> true | _ -> false)
            then Some (toSnakeCase f.Name) else None)
    let liveClause = match sdCol with Some c -> sprintf " AND %s IS NULL" c | None -> ""
    for f in m.FkFields do
        let fkCol = toSnakeCase f.Name
        let paramName = toCamelCase f.Name
        let orderClause =
            match m.CreateTsCol with
            | Some created -> sprintf " ORDER BY %s DESC LIMIT 100" created
            | None -> " LIMIT 100"
        emit ""
        emit (sprintf "let select%sBy%s (%s: string) (db: D1Database) : D1PreparedStatement =" plural f.Name paramName)
        emit (sprintf "    bind (db.prepare(\"SELECT %s FROM %s WHERE %s = ?%s%s\")) [| box %s |]" m.ColStr m.TableName fkCol liveClause orderClause paramName)

    lines |> Seq.toList

/// `moduleName` is the emitted F# module (site: "Server.Db"; a module surface: "Blog.Db").
let generateDbFs (moduleName: string) (metas: TableMeta list) : string =
    let lines = ResizeArray<string>()
    let emit s = lines.Add(s)

    emit "// AUTO-GENERATED by src/Gen/Program.fs -- do not edit by hand."
    emit (sprintf "module %s" moduleName)
    emit ""
    emit "open Hedge.Workers"

    metas |> List.iter (fun m ->
        let tableLines = generateDbTable m
        tableLines |> List.iter emit)

    emit ""
    // Table names (namespace-aware) for hand-written SQL — reference these instead
    // of hardcoding a literal, so a module's SQL works whether its tables are
    // `items` (standalone) or `blog_items` (mounted with a prefix).
    emit "module Tables ="
    if metas.IsEmpty then emit "    ()"
    else metas |> List.iter (fun m -> emit (sprintf "    let %s = \"%s\"" (toCamelCase m.DisplayName) m.TableName))

    lines |> String.concat "\n"
