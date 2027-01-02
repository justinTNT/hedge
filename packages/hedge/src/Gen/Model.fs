/// What the generator knows of an app before it writes anything: the domain types, WebSocket
/// events and API endpoints reflected from a Models assembly, and each table's metadata.
module Gen.Model

open System
open System.Reflection
open Microsoft.FSharp.Reflection
open Hedge.Interface
open Hedge.Schema

// ============================================================
// Helpers
// ============================================================

let toSnakeCase (s: string) =
    s.ToCharArray()
    |> Array.mapi (fun i c ->
        if i > 0 && Char.IsUpper c then
            sprintf "_%c" (Char.ToLower c)
        else
            string (Char.ToLower c))
    |> String.concat ""

let toCamelCase (s: string) =
    (Char.ToLower s.[0] |> string) + s.[1..]

let capitalize (s: string) =
    if s.Length = 0 then s else (Char.ToUpper s.[0] |> string) + s.[1..]

let pluralize (s: string) =
    if s.EndsWith("s") then s + "es"
    elif s.EndsWith("y") then s.[..s.Length-2] + "ies"
    else s + "s"

let isSkippedField (f: FieldSchema) =
    match f.Type with
    | FList _ -> true
    | _ -> false

let isPrimaryKey (f: FieldSchema) =
    f.Attrs |> List.contains PrimaryKey

let isAutoManaged (f: FieldSchema) =
    f.Attrs |> List.exists (fun a ->
        match a with
        | PrimaryKey | CreateTimestamp | UpdateTimestamp | SoftDelete -> true
        | _ -> false)

let isForeignKey (f: FieldSchema) =
    f.Attrs |> List.exists (fun a ->
        match a with
        | ForeignKey _ -> true
        | _ -> false)

// ============================================================
// Reflection-based type discovery (Step 3)
// ============================================================

/// A module composed into the site: its Models assembly, and the prefixes that
/// keep it from colliding with other modules. Root module = all-empty + the
/// app's own Server.Handlers (byte-identical to the pre-modules single-app path).
type GenModule = {
    Assembly: string
    Namespace: string     // Models root namespace: "Models" (root) | "Blog" (a module)
    TablePrefix: string   // e.g. "blog_" ; "" for the root module
    RoutePrefix: string   // e.g. "/api/blog" ; "" for the root module
    HandlerNs: string     // e.g. "Server.Handlers" | "Blog.Handlers"
    NamePrefix: string    // generated-identifier discriminator: "" (root) | "blog" (a module)
    // An extracted content module owns its generated surface (committed under
    // packages/modules/<m>/generated), so the site pass emits only glue for it.
    // False for the identity/root module + one-off single-apps (site emits their
    // surface app-local). Its own generated dir, for the module-emit pass.
    Owned: bool
    SurfaceDir: string    // packages/modules/<m> path (Owned only); "" otherwise
}

/// Insert a module's route prefix after the shared "/api" segment:
/// "/api/feed" + "/api/blog" -> "/api/blog/feed". "" (the WS/unit endpoint) and
/// the root module (prefix "") are left untouched.
let applyRoutePrefix (routePrefix: string) (path: string) : string =
    if routePrefix = "" || path = "" then path
    elif path.StartsWith("/api") then routePrefix + path.Substring(4)
    else routePrefix + path

let rec classifyFieldType (propType: Type) : FieldType * FieldAttr list =
    if propType.IsGenericType then
        let def = propType.GetGenericTypeDefinition()
        if def = typedefof<PrimaryKey<_>> then
            let inner = propType.GenericTypeArguments.[0]
            (if inner = typeof<int> then FInt else FString), [PrimaryKey]
        elif def = typedefof<Unique<_>> then
            let inner = propType.GenericTypeArguments.[0]
            (if inner = typeof<int> then FInt else FString), [Unique]
        elif def = typedefof<ForeignKey<_>> then
            let refType = propType.GenericTypeArguments.[0]
            FString, [ForeignKey refType.Name]
        elif def = typedefof<option<_>> then
            let inner, attrs = classifyFieldType propType.GenericTypeArguments.[0]
            FOption inner, attrs
        elif def = typedefof<list<_>> then
            let inner, _ = classifyFieldType propType.GenericTypeArguments.[0]
            FList inner, []
        else FString, []
    elif propType = typeof<CreateTimestamp> then FInt, [CreateTimestamp]
    elif propType = typeof<UpdateTimestamp> then FInt, [UpdateTimestamp]
    elif propType = typeof<SoftDelete> then FInt, [SoftDelete]
    elif propType = typeof<EditableDate> then FInt, [EditableDate]
    elif propType = typeof<RichContent> then FString, [RichContent]
    elif propType = typeof<Link> then FString, [Link]
    elif propType = typeof<Image> then FString, [Image]
    // IdentityRef is a decoupled handle to the shared identity layer — treat it
    // as a FK to the shared `identities` table (reusing ForeignKey machinery),
    // without the module depending on any concrete Identity type.
    elif propType = typeof<IdentityRef> then FString, [ForeignKey "Identity"]
    elif propType = typeof<string> then FString, []
    elif propType = typeof<int> then FInt, []
    elif propType = typeof<bool> then FBool, []
    else FRecord propType.Name, []

let getFieldSchemas (recordType: Type) : FieldSchema list =
    FSharpType.GetRecordFields(recordType)
    |> Array.map (fun prop ->
        let ft, attrs = classifyFieldType prop.PropertyType
        { Name = prop.Name; Type = ft; Attrs = attrs })
    |> Array.toList

// ============================================================
// Request rules
// ============================================================

/// The rules a record field declares on itself, in one fixed order.
let private declaredRules (prop: PropertyInfo) : FieldAttr list =
    [ if prop.IsDefined(typeof<RequiredAttribute>, false) then Required
      if prop.IsDefined(typeof<TrimAttribute>, false) then Trim
      for a in prop.GetCustomAttributes(typeof<MinLengthAttribute>, false) do MinLength (a :?> MinLengthAttribute).Length
      for a in prop.GetCustomAttributes(typeof<MaxLengthAttribute>, false) do MaxLength (a :?> MaxLengthAttribute).Length ]

let private typePath (t: Type) = (if isNull t.FullName then t.Name else t.FullName).Replace("+", ".")

/// A request's fields, each with the rules it declares: what the request's validator is written
/// from. A rule the validator could not apply is refused here, so none is written and then ignored:
/// one on a wrapper-typed field (an id, rich content, a link, an image: not a bare string when the
/// validator sees it), [<Required>] on an optional field, anything but [<Required>] and
/// [<MaxLength n>] on a list, any rule on a number, a boolean or a nested record.
let requestRules (requestType: Type) : FieldSchema list =
    FSharpType.GetRecordFields requestType
    |> Array.map (fun prop ->
        let fieldType, wrapper = classifyFieldType prop.PropertyType
        let rules = declaredRules prop
        let refuse (why: string) = failwithf "%s.%s: %s" (typePath requestType) prop.Name why
        if not rules.IsEmpty then
            if not wrapper.IsEmpty then
                refuse "a rule cannot be declared on a wrapper-typed field (an id, rich content, a link, an image): the validator is given a wrapped value, not a string"
            let lengths = rules |> List.choose (function MinLength n | MaxLength n -> Some n | _ -> None)
            if lengths |> List.exists (fun n -> n < 1) then refuse "a length is 1 or more"
            match rules |> List.tryPick (function MinLength n -> Some n | _ -> None), rules |> List.tryPick (function MaxLength n -> Some n | _ -> None) with
            | Some least, Some most when least > most -> refuse "[<MinLength>] is greater than [<MaxLength>]"
            | _ -> ()
            match fieldType with
            | FString -> ()
            | FOption FString ->
                if rules |> List.contains Required then refuse "an optional field cannot be [<Required>]"
            | FList _ ->
                if rules |> List.exists (function Required | MaxLength _ -> false | _ -> true) then
                    refuse "a list takes [<Required>] (at least one item) and [<MaxLength n>] (at most n items), nothing else"
            | _ -> refuse "rules apply to strings, optional strings and lists"
        { Name = prop.Name; Type = fieldType; Attrs = rules })
    |> Array.toList

/// Whether a request declares any rule: whether Gen writes it a validator (Emit.Codecs), and whether
/// the generated dispatch runs one (Emit.Routes). One answer, so the two cannot differ.
let declaresRules (requestType: Type) : bool =
    requestRules requestType |> List.exists (fun f -> not f.Attrs.IsEmpty)

/// Rules are read on the Request of a Post endpoint and nowhere else. One declared on any other
/// record of the module (a table model, a query, a response, a record nested in a request) would
/// be written down and never applied: fail instead, naming it.
let refuseRulesOutsideRequests (ns: string) (assembly: Assembly) (requestTypes: Type list) : unit =
    for t in assembly.GetTypes() do
        if t.Namespace = ns && FSharpType.IsRecord t && not (requestTypes |> List.contains t) then
            for prop in FSharpType.GetRecordFields t do
                if not (declaredRules prop).IsEmpty then
                    failwithf "%s.%s declares a rule, but rules are read only on the Request record of a Post endpoint" (typePath t) prop.Name

/// Discover all record types in the module's <ns>.Domain module.
let discoverDomainTypes (ns: string) (assembly: Assembly) : Type list =
    assembly.GetTypes()
    |> Array.filter (fun t ->
        t.FullName.StartsWith(ns + ".Domain+")
        && FSharpType.IsRecord(t, BindingFlags.Public ||| BindingFlags.Instance))
    |> Array.toList

/// Discover all WS event types in the module's <ns>.Ws module.
let discoverWsTypes (ns: string) (assembly: Assembly) : Type list =
    assembly.GetTypes()
    |> Array.filter (fun t ->
        t.FullName.StartsWith(ns + ".Ws+")
        && FSharpType.IsRecord(t, BindingFlags.Public ||| BindingFlags.Instance))
    |> Array.toList

// ============================================================
// API endpoint discovery
// ============================================================

// The GET family is a 2x2 over (path param? x typed query?): EGet (neither),
// EGetQuery (query only), EGetBy (path param only, formerly EGetOne), EGetByQuery
// (both). EGetQuery/EGetByQuery carry the query record type in ParsedEndpoint.QueryType.
type EndpointMethod = EGet | EGetQuery | EGetBy | EGetByQuery | EPost | EPostEmpty

type ParsedEndpoint = {
    ModuleName: string
    Namespace: string     // the module's Models namespace, e.g. "Models" | "Blog"
    NamePrefix: string     // generated-identifier discriminator ("" for root)
    Method: EndpointMethod
    Path: string
    HandlerNs: string
    RequestType: Type option
    ResponseType: Type option
    QueryType: Type option   // the 'query record for EGetQuery / EGetByQuery
    ViewTypes: Type list
    RequestContext: bool
}

let discoverApiModules (ns: string) (namePrefix: string) (assembly: Assembly) (routePrefix: string) (handlerNs: string) : ParsedEndpoint list =
    // Api modules are nested types under <ns>.Api
    let apiType =
        assembly.GetTypes()
        |> Array.tryFind (fun t -> t.FullName = ns + ".Api")
    match apiType with
    | None -> []
    | Some apiParent ->
        let nestedModules = apiParent.GetNestedTypes(BindingFlags.Public ||| BindingFlags.Static)
        nestedModules
        |> Array.choose (fun moduleType ->
            // Diagnostic: an endpoint-typed value must be the property named exactly `endpoint`, and a
            // module may declare at most one. Guards the former activateEndpoint/revertEndpoint mistake and
            // two-endpoints-in-one-module. Helper modules, shared DTO records and the Get<unit> WebSocket
            // marker are unaffected (its value is still named `endpoint`; non-endpoint props are ignored).
            let endpointTyped =
                moduleType.GetProperties(BindingFlags.Public ||| BindingFlags.Static)
                |> Array.filter (fun p ->
                    let t = p.PropertyType
                    t.IsGenericType &&
                    (let d = t.GetGenericTypeDefinition() in
                     d = typedefof<Get<_>> || d = typedefof<GetQuery<_,_>> || d = typedefof<GetBy<_>>
                     || d = typedefof<GetByQuery<_,_>> || d = typedefof<Post<_,_>> || d = typedefof<PostEmpty<_>>))
            match endpointTyped |> Array.tryFind (fun p -> p.Name <> "endpoint") with
            | Some p -> failwithf "%s.%s: an endpoint must be the property named 'endpoint', not '%s'" ns moduleType.Name p.Name
            | None ->
            if endpointTyped.Length > 1 then
                failwithf "%s.%s declares %d endpoint properties; a module must declare exactly one 'endpoint'" ns moduleType.Name endpointTyped.Length
            let endpointProp = moduleType.GetProperty("endpoint", BindingFlags.Public ||| BindingFlags.Static)
            if endpointProp = null then None
            else
                let endpointValue = endpointProp.GetValue(null)
                let endpointType = endpointProp.PropertyType

                let typeDef =
                    if endpointType.IsGenericType then endpointType.GetGenericTypeDefinition()
                    else endpointType

                // Extract the path string from the DU value
                let fields = FSharpValue.GetUnionFields(endpointValue, endpointType) |> snd

                let method, path =
                    if typeDef = typedefof<Get<_>> then
                        let respArg = endpointType.GenericTypeArguments.[0]
                        // Skip Get<unit> (WebSocket upgrade endpoint)
                        if respArg = typeof<unit> then
                            EGet, ""
                        else
                            EGet, fields.[0] :?> string
                    elif typeDef = typedefof<Post<_,_>> then
                        EPost, fields.[0] :?> string
                    elif typeDef = typedefof<PostEmpty<_>> then
                        // Parameterless POST: path is the single DU field, no request type (no nested Request).
                        EPostEmpty, fields.[0] :?> string
                    elif typeDef = typedefof<GetBy<_>> then
                        // GetBy contains a function string -> string
                        let func = fields.[0] :?> (string -> string)
                        EGetBy, func ":id"
                    elif typeDef = typedefof<GetQuery<_,_>> then
                        EGetQuery, fields.[0] :?> string
                    elif typeDef = typedefof<GetByQuery<_,_>> then
                        let func = fields.[0] :?> (string -> string)
                        EGetByQuery, func ":id"
                    else
                        EGet, ""

                // The query record is the first type arg of GetQuery / GetByQuery.
                let queryType =
                    if typeDef = typedefof<GetQuery<_,_>> || typeDef = typedefof<GetByQuery<_,_>>
                    then Some endpointType.GenericTypeArguments.[0]
                    else None

                // Skip websocket endpoints (Get<unit>)
                if path = "" then None
                else

                let contextProp = moduleType.GetProperty("requestContext", BindingFlags.Public ||| BindingFlags.Static)
                let requestContext =
                    if isNull contextProp then false
                    elif contextProp.PropertyType <> typeof<bool> then
                        failwithf "%s.requestContext must be a bool" moduleType.FullName
                    else unbox<bool> (contextProp.GetValue(null))
                let nested = moduleType.GetNestedTypes(BindingFlags.Public)
                let requestType = nested |> Array.tryFind (fun t -> t.Name = "Request")
                let responseType = nested |> Array.tryFind (fun t -> t.Name = "Response")
                let viewTypes =
                    nested |> Array.filter (fun t ->
                        FSharpType.IsRecord(t, BindingFlags.Public ||| BindingFlags.Instance)
                        && t.Name <> "Request"
                        && t.Name <> "Response"
                        && t.Name <> "Query")   // Query is URL-encoded, not a JSON codec type
                    |> Array.toList

                Some {
                    ModuleName = moduleType.Name
                    Namespace = ns
                    NamePrefix = namePrefix
                    Method = method
                    Path = applyRoutePrefix routePrefix path
                    HandlerNs = handlerNs
                    RequestType = requestType
                    ResponseType = responseType
                    QueryType = queryType
                    ViewTypes = viewTypes
                    RequestContext = requestContext
                })
        |> Array.toList

// ============================================================
// ParsedType — bridge between reflection and existing generators
// ============================================================

type ParsedType = {
    Name: string
    Table: string option
    AdminList: string option
    UniqueTogether: string list option
    /// Each [<Index>] on the type, as the F# field names it lists (in order).
    Indexes: string list list
    Fields: FieldSchema list
}

let reflectToParsedType (t: Type) : ParsedType =
    let tableName =
        match t.GetCustomAttribute<TableAttribute>() with
        | null -> None
        | attr -> Some attr.Name
    let adminList =
        match t.GetCustomAttribute<AdminListAttribute>() with
        | null -> None
        | attr -> Some attr.Query
    let uniqueTogether =
        match t.GetCustomAttribute<UniqueTogetherAttribute>() with
        | null -> None
        | attr -> Some (List.ofArray attr.Fields)
    let indexes =
        t.GetCustomAttributes<IndexAttribute>() |> Seq.map (fun attr -> List.ofArray attr.Fields) |> List.ofSeq
    { Name = t.Name; Table = tableName; AdminList = adminList
      UniqueTogether = uniqueTogether; Indexes = indexes; Fields = getFieldSchemas t }

// ============================================================
// Shared table metadata — used by AdminGen, Db, and Schema.sql
// ============================================================

type TableMeta = {
    DisplayName: string
    TableName: string
    Schema: TypeSchema
    DbFields: FieldSchema list
    Cols: string list
    ColStr: string
    PkCol: string
    HasPk: bool
    HasCreateTs: bool
    HasUpdateTs: bool
    /// The column of the field that is a CreateTimestamp, and of the one that is an UpdateTimestamp:
    /// named by the field, as every other column is. None when the type has no such field.
    CreateTsCol: string option
    UpdateTsCol: string option
    MutableFields: FieldSchema list
    MutableCols: string list
    FkFields: FieldSchema list
    /// Snake-cased columns of a composite-unique constraint ([<UniqueTogether>]); [] when none.
    UniqueTogether: string list
    /// Snake-cased columns of each plain index ([<Index>], one list per attribute); [] when none.
    Indexes: string list list
    SelectAll: string
    SelectOne: string
    Insert: string
    Update: string
    Delete: string
}

let computeMeta (tablePrefix: string) (parsed: ParsedType) : TableMeta =
    let displayName = parsed.Name
    let tableName = tablePrefix + (parsed.Table |> Option.defaultValue (pluralize (toSnakeCase displayName)))
    let schema : TypeSchema = { Name = displayName; Fields = parsed.Fields; Attrs = [] }

    let dbFields = schema.Fields |> List.filter (not << isSkippedField)
    let cols = dbFields |> List.map (fun f -> toSnakeCase f.Name)
    let colStr = cols |> String.concat ", "

    let hasPk = dbFields |> List.exists isPrimaryKey
    let pkCol =
        dbFields
        |> List.tryFind isPrimaryKey
        |> Option.map (fun f -> toSnakeCase f.Name)
        |> Option.defaultValue (toSnakeCase (List.head dbFields).Name)

    let columnOf (carries: FieldAttr -> bool) =
        dbFields |> List.tryPick (fun f -> if f.Attrs |> List.exists carries then Some (toSnakeCase f.Name) else None)
    let createTsCol = columnOf (function CreateTimestamp -> true | _ -> false)
    let updateTsCol = columnOf (function UpdateTimestamp -> true | _ -> false)
    let hasCreateTs = createTsCol.IsSome
    let hasUpdateTs = updateTsCol.IsSome

    let mutableFields = dbFields |> List.filter (fun f -> not (isAutoManaged f))
    let mutableCols = mutableFields |> List.map (fun f -> toSnakeCase f.Name)
    let fkFields = dbFields |> List.filter isForeignKey

    // Soft-delete column (deleted_at), if this type has a SoftDelete field. When present,
    // the admin soft-deletes (stamps the timestamp) instead of a hard DELETE — matching
    // the domain model, avoiding FK violations when the row has referencing children
    // (e.g. deleting a blog_items row that still has blog_comments), and hiding
    // soft-deleted rows from admin listings.
    let sdCol =
        dbFields |> List.tryPick (fun f ->
            if f.Attrs |> List.exists (function SoftDelete -> true | _ -> false)
            then Some (toSnakeCase f.Name) else None)
    let liveFilter = match sdCol with Some c -> sprintf " WHERE %s IS NULL" c | None -> ""
    let selectAll =
        match parsed.AdminList with
        // [<AdminList>] override: the type supplies the whole tail (WHERE/ORDER/LIMIT) — e.g. a
        // curation queue that filters completed rows out. Replaces the default ordering/limit
        // (and the soft-delete liveFilter — the override must include any filtering it needs).
        | Some tail -> sprintf "SELECT %s FROM %s %s" colStr tableName tail
        | None ->
            match createTsCol with
            | Some created -> sprintf "SELECT %s FROM %s%s ORDER BY %s DESC LIMIT 100" colStr tableName liveFilter created
            | None -> sprintf "SELECT %s FROM %s%s LIMIT 100" colStr tableName liveFilter
    let selectOne =
        match sdCol with
        | Some c -> sprintf "SELECT %s FROM %s WHERE %s = ? AND %s IS NULL" colStr tableName pkCol c
        | None -> sprintf "SELECT %s FROM %s WHERE %s = ?" colStr tableName pkCol
    // The update timestamp is auto-managed, so it isn't a mutable column — but the admin
    // still has to stamp it, or editing through the admin silently leaves it
    // null while the typed Db update sets it.
    let updateSetClause =
        (mutableCols @ Option.toList updateTsCol)
        |> List.map (fun c -> sprintf "%s = ?" c)
        |> String.concat ", "
    let update = sprintf "UPDATE %s SET %s WHERE %s = ?" tableName updateSetClause pkCol
    // Soft-delete when the type supports it (stamp deleted_at via SQLite's clock, so
    // the admin's single id-bind still matches); otherwise a real DELETE.
    let delete =
        match sdCol with
        | Some c -> sprintf "UPDATE %s SET %s = CAST(strftime('%%s','now') AS INTEGER) WHERE %s = ?" tableName c pkCol
        | None -> sprintf "DELETE FROM %s WHERE %s = ?" tableName pkCol

    // Admin create is only meaningful for a table with a real primary key —
    // without one, pkCol is just the first column and we'd write a generated id
    // into a data column (e.g. item_tags.item_id). Those tables get no INSERT.
    let insert =
        if not hasPk then ""
        else
            let insertCols = [ pkCol ] @ mutableCols @ Option.toList createTsCol
            let placeholders = insertCols |> List.map (fun _ -> "?") |> String.concat ", "
            sprintf "INSERT INTO %s (%s) VALUES (%s)" tableName (String.concat ", " insertCols) placeholders

    // Columns named by a table-level attribute ([<UniqueTogether>], [<Index>]): validate each named
    // field belongs to this type (fail loud on a typo, or on an attribute naming nothing) and
    // snake_case to column names.
    let known = dbFields |> List.map (fun f -> f.Name) |> Set.ofList
    let namedCols (attr: string) (names: string list) =
        if names.IsEmpty then failwithf "%s on %s names no fields" attr displayName
        names
        |> List.map (fun n ->
            if not (Set.contains n known) then
                failwithf "%s on %s references unknown field '%s'" attr displayName n
            toSnakeCase n)
    let uniqueTogetherCols =
        parsed.UniqueTogether |> Option.map (namedCols "UniqueTogether") |> Option.defaultValue []
    let indexCols = parsed.Indexes |> List.map (namedCols "Index")

    { DisplayName = displayName; TableName = tableName; Schema = schema
      DbFields = dbFields; Cols = cols; ColStr = colStr
      PkCol = pkCol; HasPk = hasPk; HasCreateTs = hasCreateTs; HasUpdateTs = hasUpdateTs
      CreateTsCol = createTsCol; UpdateTsCol = updateTsCol
      MutableFields = mutableFields; MutableCols = mutableCols; FkFields = fkFields
      UniqueTogether = uniqueTogetherCols; Indexes = indexCols
      SelectAll = selectAll; SelectOne = selectOne; Insert = insert; Update = update; Delete = delete }
