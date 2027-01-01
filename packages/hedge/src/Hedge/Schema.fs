module Hedge.Schema

/// What a model's fields are, as data: the types the generator writes a schema in (AdminGen, the
/// validation schemas) and the admin reads one in. The generator works the schema out from the model's
/// wrapper types when it runs (Gen/Model.fs); nothing works it out again at run time.

// ============================================================
// Metadata types
// ============================================================

type FieldAttr =
    | PrimaryKey
    | CreateTimestamp
    | UpdateTimestamp
    | SoftDelete
    | EditableDate
    | ForeignKey of table: string
    | RichContent
    | Link
    | Image
    | Required
    | Trim
    | Inject
    | Unique
    | MinLength of int
    | MaxLength of int

type TypeAttr =
    | HostAdmin
    | ProjectAdmin

type FieldType =
    | FString
    | FInt
    | FBool
    | FOption of FieldType
    | FList of FieldType
    | FRecord of name: string

type FieldSchema = {
    Name: string
    Type: FieldType
    Attrs: FieldAttr list
}

type TypeSchema = {
    Name: string
    Fields: FieldSchema list
    Attrs: TypeAttr list
}

// ============================================================
// Builder DSL — for manual schema definitions (validation, etc.)
// ============================================================

/// Define a field with no attributes.
let field name ftype : FieldSchema =
    { Name = name; Type = ftype; Attrs = [] }

/// Define a field with attributes.
let fieldWith name ftype attrs : FieldSchema =
    { Name = name; Type = ftype; Attrs = attrs }

/// Define a schema for a type.
let schema name fields : TypeSchema =
    { Name = name; Fields = fields; Attrs = [] }

/// Define a schema with type-level attributes.
let schemaWith name attrs fields : TypeSchema =
    { Name = name; Fields = fields; Attrs = attrs }
