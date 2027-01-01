/// How generated code spells things: field types and attributes as schema-DSL text, and the
/// names and type references the emitters share (unprefixed for the root module, prefixed and
/// qualified for a composed one).
module Gen.Emit.Names

open System
open Microsoft.FSharp.Reflection
open Hedge.Interface
open Hedge.Schema
open Gen.Model

// ============================================================
// FieldType / FieldAttr -> DSL expression string (for AdminGen)
// ============================================================

let rec fieldTypeDsl (ft: FieldType) =
    match ft with
    | FString -> "FString"
    | FInt -> "FInt"
    | FBool -> "FBool"
    | FOption inner -> sprintf "(FOption %s)" (fieldTypeDsl inner)
    | FList inner -> sprintf "(FList %s)" (fieldTypeDsl inner)
    | FRecord name -> sprintf "(FRecord \"%s\")" name

let fieldAttrDsl (fa: FieldAttr) =
    match fa with
    | PrimaryKey -> "PrimaryKey"
    | CreateTimestamp -> "CreateTimestamp"
    | UpdateTimestamp -> "UpdateTimestamp"
    | SoftDelete -> "SoftDelete"
    | EditableDate -> "EditableDate"
    | ForeignKey table -> sprintf "ForeignKey \"%s\"" table
    | RichContent -> "RichContent"
    | Link -> "Link"
    | Image -> "Image"
    | Unique -> "Unique"
    | Required -> "Required"
    | Trim -> "Trim"
    | Inject -> "Inject"
    | MinLength n -> sprintf "MinLength %d" n
    | MaxLength n -> sprintf "MaxLength %d" n

// ============================================================
// Composed-codegen naming (root unprefixed = byte-identical; non-root prefixed)
// ============================================================

/// Fully-qualified F# name of a (possibly nested) type, e.g. "Blog.Ws.NewCommentEvent".
let qualifiedTypeName (t: Type) = t.FullName.Replace("+", ".")

/// An API module's fully-qualified path: "<ns>.Api.<Module>".
let apiRef (ep: ParsedEndpoint) = sprintf "%s.Api.%s" ep.Namespace ep.ModuleName

/// A disambiguated generated identifier: root ("") keeps the plain camelCase name
/// (byte-identical); a non-root module prefixes it (e.g. "blogSubmitComment").
let genName (namePrefix: string) (pascalBase: string) =
    if namePrefix = "" then toCamelCase pascalBase else namePrefix + pascalBase

/// Type-reference emission. When `qualify` (a multi-module compose), every type ref
/// is namespace-qualified so colliding module names (both apps have `SubmitComment`)
/// disambiguate; when single-module, refs stay unqualified via `open` — byte-identical.
let domainRef (qualify: bool) (t: Type) = if qualify then qualifiedTypeName t else t.Name
let apiTypeRef (qualify: bool) (ep: ParsedEndpoint) (suffix: string) =
    if qualify then sprintf "%s.Api.%s.%s" ep.Namespace ep.ModuleName suffix
    else sprintf "%s.%s" ep.ModuleName suffix

/// A field of a GetQuery/GetByQuery `'query` record, reduced to what codegen needs:
/// the query-string key (field name, first char lowercased) and how to (de)serialize it.
type QueryFieldKind = QOptString | QReqString | QOptInt | QReqInt
type QueryField = { Name: string; Key: string; Kind: QueryFieldKind }

let queryFields (t: Type) : QueryField list =
    FSharpType.GetRecordFields t
    |> Array.toList
    |> List.map (fun p ->
        let key = string (System.Char.ToLowerInvariant p.Name.[0]) + p.Name.Substring 1
        let pt = p.PropertyType
        let isOpt = pt.IsGenericType && pt.GetGenericTypeDefinition() = typedefof<option<_>>
        let inner = if isOpt then pt.GenericTypeArguments.[0] else pt
        let isInt = inner = typeof<int>
        let kind =
            match isOpt, isInt with
            | true,  true  -> QOptInt
            | true,  false -> QOptString
            | false, true  -> QReqInt
            | false, false -> QReqString
        { Name = p.Name; Key = key; Kind = kind })

/// Compute a unique codec name for a view type, appending "View" if it collides with a domain type
let viewCodecName (domainNames: Set<string>) (namePrefix: string) (vt: Type) =
    let base_ = toCamelCase vt.Name
    let disambiguated = if domainNames.Contains base_ then base_ + "View" else base_
    if namePrefix = "" then disambiguated else namePrefix + (capitalize disambiguated)
