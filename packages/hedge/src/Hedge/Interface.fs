module Hedge.Interface

/// Schema wrapper types.
///
/// These are single-case DUs that carry semantic meaning through
/// the type system. Unlike attributes, Fable preserves these in
/// its TypeInfo metadata — so we get single source of truth AND
/// runtime reflection.
///
/// Port of: hamlet/packages/buildamp/Interface/Schema.elm
/// (Hamlet uses transparent type aliases; F# uses single-case DUs)

// -- Schema field types --
// A wrapper added here is classified in two places: Gen/Model.fs (what the generator makes of a field
// of that type) and Hedge/Codec.fs (how its value crosses the wire). test.sh fails until both name it.

/// Primary key. Wraps the ID type (usually string).
type PrimaryKey<'a> = PrimaryKey of 'a

/// Auto-populated creation timestamp (epoch seconds).
type CreateTimestamp = CreateTimestamp of int

/// Auto-populated update timestamp (epoch seconds).
/// Field should be `option` — None until first update.
type UpdateTimestamp = UpdateTimestamp of int

/// Soft delete timestamp (epoch seconds).
/// Field should be `option` — None if not deleted.
type SoftDelete = SoftDelete of int

/// A user-editable calendar date (epoch seconds), distinct from the auto
/// CreateTimestamp/UpdateTimestamp: it's the record's own date (article date,
/// release date) that drives display/sort/grouping and the author sets. The admin
/// renders it as a date picker — by this type, not a field-name convention.
type EditableDate = EditableDate of int

/// Foreign key reference. Phantom type 'table carries the
/// referenced model for documentation; value is the ID string.
type ForeignKey<'table> = ForeignKey of string

/// Reference to the shared, app-level identity (the guest/identity layer).
/// A typed handle that does NOT depend on any module's concrete Identity type,
/// so a module can reference an identity without coupling to the host's Models.
/// Gen treats it as a TEXT column with a FK to the shared `identities` table.
type IdentityRef = IdentityRef of string

/// Rich content — a TipTap/ProseMirror document stored as a JSON string. The admin
/// editor produces it and the rich-text viewer pipeline renders it (some legacy rows,
/// e.g. basewatch, hold archived HTML rendered as-is).
type RichContent = RichContent of string

/// URL / link.
type Link = Link of string

/// An image reference — a `/blobs/<key>` path (uploaded to R2) or an external URL.
/// Distinct from `Link` (a hyperlink) so the admin can offer an upload widget for it,
/// and so future right-sizing can target it. Serializes as a bare string, like `Link`.
type Image = Image of string

/// Unique constraint. Wraps the value type.
type Unique<'a> = Unique of 'a

// -- Attributes --

/// Table name override for code generation.
[<AllowNullLiteral>]
type TableAttribute(name: string) =
    inherit System.Attribute()
    member _.Name = name

/// Admin list-query override for code generation: the SQL tail appended after
/// `SELECT <cols> FROM <table>` for the generic admin's list view, replacing the default
/// `ORDER BY created_at DESC LIMIT 100`. Use for a curation queue — filter completed rows out and
/// order/limit for the backlog, so actioning visible rows uncovers the rest instead of burying it.
/// Reference only this type's own columns (and, for a fixed-prefix module, its own tables).
[<AllowNullLiteral>]
type AdminListAttribute(query: string) =
    inherit System.Attribute()
    member _.Query = query

/// Composite-unique constraint for code generation: the named fields (this type's OWN fields, by
/// their F# names) together must be unique. Emits one `CREATE UNIQUE INDEX` over the snake_cased
/// columns (and is included in the migrate index diff). Use when uniqueness spans multiple columns
/// (e.g. a grant keyed by provider + subject + role). Single-column uniqueness stays on the field via
/// `Unique<'a>`.
[<AllowNullLiteral>]
type UniqueTogetherAttribute([<System.ParamArray>] fields: string[]) =
    inherit System.Attribute()
    member _.Fields = fields

/// A plain index for code generation: the named fields (this type's OWN fields, by their F# names,
/// in index order). Emits one `CREATE INDEX idx_<table>_<cols>` over the snake_cased columns and is
/// included in the migrate index diff — the only way to keep an index, since migrate DROPS any index
/// the model doesn't declare. Gen already indexes every ForeignKey/IdentityRef column and
/// created_at; declare one of these for the column(s) a hot query searches or ranges over, e.g. a
/// soft-deleted table read by date window: `[<Index("DeletedAt", "Date")>]`. Repeatable.
[<AllowNullLiteral>]
[<System.AttributeUsage(System.AttributeTargets.Class, AllowMultiple = true)>]
type IndexAttribute([<System.ParamArray>] fields: string[]) =
    inherit System.Attribute()
    member _.Fields = fields

// Rules for a request's fields. The Request record of a Post endpoint says what it accepts on the
// field itself. Gen writes a validator (`<Codecs>.Validate.<name>Req`) for every request that
// declares at least one rule, and the generated dispatch runs it once the body is decoded: a body
// that breaks a rule is answered 422 with each field and what was wrong, and the handler is given
// the request as the rules left it. A handler does not validate: it cannot be reached unvalidated.
// A request that declares none gets none. Rules are read nowhere else: Gen refuses one on a table
// model, a query, a response or a record nested in a request, and refuses one the validator could
// not apply (on an id or other wrapper-typed field, on a number, [<Required>] on an optional field).

/// The field may not be empty: a string of at least one character (counted after [<Trim>], when
/// both are declared), a list of at least one item.
[<AllowNullLiteral>]
[<System.AttributeUsage(System.AttributeTargets.Property)>]
type RequiredAttribute() =
    inherit System.Attribute()

/// White space around a string is removed before the other rules are applied, and the handler is
/// given the trimmed value. On an optional string it applies when there is one.
[<AllowNullLiteral>]
[<System.AttributeUsage(System.AttributeTargets.Property)>]
type TrimAttribute() =
    inherit System.Attribute()

/// A string has at least this many characters. On an optional string it applies when there is one.
[<AllowNullLiteral>]
[<System.AttributeUsage(System.AttributeTargets.Property)>]
type MinLengthAttribute(length: int) =
    inherit System.Attribute()
    member _.Length = length

/// A string has at most this many characters, a list at most this many items. On an optional
/// string it applies when there is one.
[<AllowNullLiteral>]
[<System.AttributeUsage(System.AttributeTargets.Property)>]
type MaxLengthAttribute(length: int) =
    inherit System.Attribute()
    member _.Length = length

// -- API endpoint types --
// The GET family is a 2x2 over (path parameter? x typed query?). A query type is a
// record whose fields Gen turns into ?k=v params (string/int, each optional or
// required); the client serializes them and the server parses them, so a handler
// receives a typed query record rather than picking a raw query string apart.

/// GET endpoint, static path, no query. Phantom type carries the response shape.
type Get<'resp> = Get of string

/// GET endpoint, static path + typed query parameters.
type GetQuery<'query, 'resp> = GetQuery of string

/// GET endpoint with one path parameter. Phantom type carries the response shape.
/// (Formerly `GetOne`.)
type GetBy<'resp> = GetBy of (string -> string)

/// GET endpoint with one path parameter + typed query parameters.
type GetByQuery<'query, 'resp> = GetByQuery of (string -> string)

/// POST endpoint. Phantom types carry request and response shapes.
type Post<'req, 'resp> = Post of string

/// Parameterless POST: a POST with NO request body. The client takes unit and sends no body; dispatch
/// never reads/decodes the body. The Api submodule declares a nested `Response` and NO `Request`.
/// (For actions whose only input is the authenticated session, e.g. mobile bootstrap / signout.)
type PostEmpty<'resp> = PostEmpty of string
