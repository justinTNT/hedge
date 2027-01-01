module Admin.App

open Feliz
open Feliz.Router
open Elmish
open Fable.Core
open Fable.Core.JsInterop
open Hedge.Schema

[<Emit("$0[$1]")>]
let private getField (record: obj) (key: string) : obj = jsNative

[<Emit("($0 == null)")>]
let private isNull (v: obj) : bool = jsNative

/// Epoch seconds -> YY-MM-DD. Falls back to the raw value for anything that
/// isn't a sensible epoch, so a mis-typed column degrades to legible text
/// rather than an exception.
[<Emit("(function(v){ var n = Number(v); return (isFinite(n) && n > 0) ? new Date(n * 1000).toISOString().slice(2, 10) : String(v); })($0)")>]
let private shortDate (raw: string) : string = jsNative

/// Epoch seconds -> "YYYY-MM-DD" for an <input type=date> value ("" if not an epoch).
[<Emit("(function(v){ var n = Number(v); return (isFinite(n) && n > 0) ? new Date(n * 1000).toISOString().slice(0, 10) : ''; })($0)")>]
let private isoDate (raw: string) : string = jsNative

/// "YYYY-MM-DD" (from a date input) -> epoch seconds string ("" if unparseable).
[<Emit("(function(v){ if(!v) return ''; var t = Date.parse(v + 'T00:00:00Z'); return isNaN(t) ? '' : String(Math.floor(t/1000)); })($0)")>]
let private dateToEpoch (v: string) : string = jsNative

// ============================================================
// PascalCase → camelCase (matches server JSON keys)
// ============================================================

let private camelCase (s: string) =
    if s.Length = 0 then s
    else string (System.Char.ToLowerInvariant s.[0]) + s.[1..]

// ============================================================
// Model
// ============================================================

type Model = {
    Route: string list
    /// The applied admin key (sent with requests). Only set on submit.
    Key: string
    /// The key-input buffer — accumulates keystrokes; applied to Key on submit.
    KeyDraft: string
    Types: Api.AdminType list option
    CurrentType: string option
    Records: obj list option
    EditingId: string option
    EditRecord: obj option
    EditFields: Map<string, string>
    IsLoading: bool
    Error: string option
    /// Monotonic form-instance token, bumped every time a form opens (edit OR new). An
    /// async image upload stamps the token it started under; a completion whose token no
    /// longer matches the current form is dropped — so it can't land in a different form,
    /// including a second "New" form of the same type (which EditingId/CurrentType alone
    /// can't distinguish).
    FormSeq: int
    CredentialEpoch: int
    /// Counts navigations. A list read, record read, save or delete answers the screen it was started
    /// from; one that comes back after the screen has moved on is dropped — as CredentialEpoch drops
    /// one started under another credential, and FormSeq an upload started in another form.
    Nav: int
}

type Msg =
    | UrlChanged of string list
    | KeyChanged of string
    | SubmitKey
    | LoadTypes
    | GotTypes of Result<Api.AdminType list, string>
    | SelectType of string
    | GotRecords of Result<obj list, string>
    | EditRecord of typeName: string * id: string
    | NewRecord of typeName: string
    | GotEditRecord of Result<obj, string>
    | FieldChanged of string * string
    /// An async image upload completed. Carries the form-instance token it was started
    /// under so a completion arriving after the user opened a different form (even another
    /// "New" form of the same type) can't overwrite the now-current form's field.
    | ImageUploaded of formSeq: int * field: string * url: string
    | Save
    | GotSave of Result<obj, string>
    | DeleteRecord of string
    | GotDelete of Result<bool, string>
    | DismissError
    | CredentialChanged
    | CredentialResult of epoch: int * result: Msg
    | ScreenResult of nav: int * result: Msg

// ============================================================
// TipTap editor lifecycle for rich content fields
// ============================================================

let mutable private activeEditorIds : string list = []

let private initEditorsCmd (schema: TypeSchema) (record: obj) : Cmd<Msg> =
    Cmd.ofEffect (fun _dispatch ->
        schema.Fields |> List.iter (fun field ->
            if field.Attrs |> List.contains RichContent then
                let editorId = sprintf "admin-editor-%s" field.Name
                let key = camelCase field.Name
                let v = getField record key
                let content = if isNull v then "" else string v
                RichText.createEditorWhenReady editorId content
                activeEditorIds <- editorId :: activeEditorIds
        )
    )

/// Create-form variant: same editors, no record to seed them from.
let private initEmptyEditorsCmd (schema: TypeSchema) : Cmd<Msg> =
    Cmd.ofEffect (fun _dispatch ->
        schema.Fields |> List.iter (fun field ->
            if field.Attrs |> List.contains RichContent then
                let editorId = sprintf "admin-editor-%s" field.Name
                RichText.createEditorWhenReady editorId ""
                activeEditorIds <- editorId :: activeEditorIds
        )
    )

let private destroyEditorsCmd : Cmd<Msg> =
    Cmd.ofEffect (fun _dispatch ->
        activeEditorIds |> List.iter RichText.destroyEditor
        activeEditorIds <- []
    )

// ============================================================
// Helpers
// ============================================================

let private findSchema (types: Api.AdminType list option) (typeName: string) : TypeSchema option =
    types |> Option.bind (fun ts ->
        ts |> List.tryFind (fun t -> t.Name = typeName) |> Option.map (fun t -> t.Schema))

/// The operations the caller may perform on a type (server-scoped, from the types response). Drives
/// which controls the client offers; the server enforces the same set on every CRUD/discovery call.
let private opsOf (types: Api.AdminType list option) (typeName: string) : string list =
    types
    |> Option.bind (fun ts -> ts |> List.tryFind (fun t -> t.Name = typeName))
    |> Option.map (fun t -> t.Ops)
    |> Option.defaultValue []

let private recordToFields (schema: TypeSchema) (record: obj) : Map<string, string> =
    schema.Fields
    |> List.map (fun field ->
        let key = camelCase field.Name
        let v = getField record key
        match field.Type with
        | FList FString ->
            // JSON array → comma-separated
            let arr : obj list = if isNull v then [] else unbox v
            let strs = arr |> List.map (fun x -> string x)
            field.Name, (strs |> String.concat ", ")
        | _ ->
            field.Name, (if isNull v then "" else string v)
    )
    |> Map.ofList

let private fieldsToJson (schema: TypeSchema) (fields: Map<string, string>) : string =
    schema.Fields
    |> List.choose (fun field ->
        let isReadOnly = field.Attrs |> List.exists (fun a ->
            match a with PrimaryKey | CreateTimestamp | UpdateTimestamp -> true | _ -> false)
        if isReadOnly then None
        else
            let key = camelCase field.Name
            let v = fields |> Map.tryFind field.Name |> Option.defaultValue ""
            let value : obj =
                match field.Type with
                | FOption _ ->
                    if v = "" then null else box v
                | FList FString ->
                    v.Split(',')
                    |> Array.map (fun s -> s.Trim())
                    |> Array.filter (fun s -> s <> "")
                    |> box
                | FInt ->
                    if v = "" then box 0 else box (int v)
                | FBool ->
                    // "1"/"0" (as loaded from the DB) or "true"/"false" (from the checkbox) — both map.
                    box (v = "true" || v = "1")
                | _ -> box v
            Some (key, value))
    |> createObj
    |> JS.JSON.stringify

let private idField (schema: TypeSchema) : string option =
    schema.Fields
    |> List.tryFind (fun f -> f.Attrs |> List.contains PrimaryKey)
    |> Option.map (fun f -> f.Name)

// ============================================================
// Init / Update
// ============================================================

let mutable private stopCredentialSubscription : (unit -> unit) option = None
let private scoped model constructor value = CredentialResult (model.CredentialEpoch, constructor value)
/// As `scoped`, and for the screen now showing as well: dropped if either has moved on. Without it a
/// slow read of record A, arriving after record B was opened, filled B's form with A's fields, and
/// Save then wrote them over B.
let private shown model constructor value = scoped model (fun v -> ScreenResult (model.Nav, constructor v)) value

let init () : Model * Cmd<Msg> =
    let route = Router.currentUrl ()
    let key = Client.AdminCredential.read ()
    let model =
        { Route = route
          Key = key
          KeyDraft = key
          Types = None
          CurrentType = None
          Records = None
          EditingId = None
          EditRecord = None
          EditFields = Map.empty
          IsLoading = true   // discovery runs immediately (LoadTypes below); avoid a sign-in flash
          Error = None
          FormSeq = 0
          CredentialEpoch = 0
          Nav = 0 }
    model, Cmd.batch [
        Cmd.ofMsg LoadTypes
        Cmd.ofEffect (fun dispatch ->
            stopCredentialSubscription |> Option.iter (fun stop -> stop ())
            stopCredentialSubscription <- Some (Client.AdminCredential.subscribe (fun () -> dispatch CredentialChanged)))
    ]

let rec update (msg: Msg) (model: Model) : Model * Cmd<Msg> =
    match msg with
    | CredentialChanged when model.Key=Client.AdminCredential.read () && model.Types.IsNone && model.IsLoading -> model, Cmd.none
    | CredentialChanged ->
        let key = Client.AdminCredential.read ()
        { model with Key=key; KeyDraft=key; CredentialEpoch=model.CredentialEpoch+1
                     Types=None; Records=None; CurrentType=None; EditingId=None; EditRecord=None
                     EditFields=Map.empty; FormSeq=model.FormSeq+1; IsLoading=true; Error=None },
        Cmd.batch [destroyEditorsCmd; Cmd.ofMsg LoadTypes]
    | CredentialResult (epoch, result) when epoch=model.CredentialEpoch && model.Key=Client.AdminCredential.read () ->
        update result model
    | CredentialResult _ -> model, Cmd.none
    | ScreenResult (nav, result) when nav = model.Nav -> update result model
    | ScreenResult _ -> model, Cmd.none
    | UrlChanged route ->
        let cmd =
            match route with
            | [typeName; "new"] ->
                Cmd.batch [ destroyEditorsCmd; Cmd.ofMsg (NewRecord typeName) ]
            | [typeName; id] ->
                Cmd.batch [ destroyEditorsCmd; Cmd.ofMsg (EditRecord (typeName, id)) ]
            | [typeName] ->
                Cmd.batch [ destroyEditorsCmd; Cmd.ofMsg (SelectType typeName) ]
            | _ ->
                destroyEditorsCmd
        // Whatever was in flight for the screen being left is now dropped, so its spinner must not
        // outlive it; a route that loads re-arms IsLoading through its own message. Discovery is not
        // tied to a screen and keeps its spinner.
        { model with Route = route; EditRecord = None; EditingId = None; EditFields = Map.empty
                     Nav = model.Nav + 1; IsLoading = model.IsLoading && model.Types.IsNone }, cmd

    | KeyChanged key ->
        // Accumulate keystrokes in the draft only — applying per keystroke would
        // set Key on the first char and unmount the input (the "one char then it
        // submits" bug). The key is applied on SubmitKey.
        { model with KeyDraft = key }, Cmd.none

    | SubmitKey ->
        match Client.AdminCredential.write model.KeyDraft with
        | Ok () -> update CredentialChanged model
        | Error error ->
            { model with Types=None; Records=None; EditRecord=None; EditingId=None
                         EditFields=Map.empty; FormSeq=model.FormSeq+1; CredentialEpoch=model.CredentialEpoch+1
                         IsLoading=false; Error=Some error }, destroyEditorsCmd

    | LoadTypes ->
        // Discovery is authorization-scoped: send the admin key (owner) + the same-origin guest
        // cookie (a delegated curator). The permitted set comes back; 401 -> show the sign-in.
        { model with IsLoading = true },
        Cmd.OfPromise.either (fun () -> Api.getTypes model.Key) () (scoped model GotTypes) (fun ex -> scoped model GotTypes (Error ex.Message))

    | GotTypes (Ok types) ->
        let cmd =
            match model.Route with
            | [typeName; "new"] -> Cmd.ofMsg (NewRecord typeName)
            | [typeName; id] -> Cmd.ofMsg (EditRecord (typeName, id))
            | [typeName] -> Cmd.ofMsg (SelectType typeName)
            | _ -> Cmd.none
        { model with Types = Some types; IsLoading = false; Error = None }, cmd

    | GotTypes (Error err) ->
        // No acceptable credential -> fall back to the sign-in (Types stays None) with no scary
        // banner; any other failure surfaces its message.
        let error = if err = "unauthorized" then None else Some err
        { model with Types = None; IsLoading = false; Error = error }, Cmd.none

    | SelectType typeName ->
        { model with CurrentType = Some typeName; IsLoading = true; Records = None; EditingId = None; EditRecord = None; EditFields = Map.empty },
        Cmd.batch [
            destroyEditorsCmd
            Cmd.OfPromise.either
                (fun () -> Api.listRecords model.Key typeName)
                () (shown model GotRecords) (fun ex -> shown model GotRecords (Error ex.Message))
        ]

    | GotRecords (Ok records) ->
        { model with Records = Some records; IsLoading = false; Error = None }, Cmd.none

    | GotRecords (Error err) ->
        { model with IsLoading = false; Error = Some err }, Cmd.none

    | EditRecord (typeName, id) ->
        { model with CurrentType = Some typeName; EditingId = Some id; IsLoading = true; FormSeq = model.FormSeq + 1 },
        Cmd.batch [
            destroyEditorsCmd
            Cmd.OfPromise.either
                (fun () -> Api.getRecord model.Key typeName id)
                () (shown model GotEditRecord) (fun ex -> shown model GotEditRecord (Error ex.Message))
        ]

    | NewRecord typeName ->
        // No fetch: a create form starts empty. EditingId stays None, which is
        // what Save keys off to choose POST over PUT.
        let model = { model with CurrentType = Some typeName; EditingId = None; EditRecord = None; EditFields = Map.empty; IsLoading = false; FormSeq = model.FormSeq + 1 }
        match findSchema model.Types typeName with
        | Some schema -> model, Cmd.batch [ destroyEditorsCmd; initEmptyEditorsCmd schema ]
        | None -> model, destroyEditorsCmd

    | GotEditRecord (Ok record) ->
        match model.CurrentType |> Option.bind (fun t -> findSchema model.Types t) with
        | Some schema ->
            let fields = recordToFields schema record
            { model with EditRecord = Some record; EditFields = fields; IsLoading = false },
            initEditorsCmd schema record
        | None ->
            { model with EditRecord = Some record; IsLoading = false; Error = Some "Schema not found" }, Cmd.none

    | GotEditRecord (Error err) ->
        { model with IsLoading = false; Error = Some err }, Cmd.none

    | FieldChanged (name, value) ->
        { model with EditFields = model.EditFields |> Map.add name value }, Cmd.none

    | ImageUploaded (originSeq, name, url) ->
        // Drop the result if the form moved on under the in-flight upload — otherwise
        // A's upload would land in whatever form is open now (a different record, or a
        // freshly opened "New" form). The token changes on every form open.
        if model.FormSeq = originSeq then
            { model with EditFields = model.EditFields |> Map.add name url }, Cmd.none
        else
            model, Cmd.none

    | Save ->
        match model.CurrentType with
        | Some typeName ->
            match findSchema model.Types typeName with
            | Some schema ->
                // Grab rich content from TipTap editors
                let fields =
                    schema.Fields |> List.fold (fun acc field ->
                        if field.Attrs |> List.contains RichContent then
                            let editorId = sprintf "admin-editor-%s" field.Name
                            let content = RichText.getEditorContent editorId
                            acc |> Map.add field.Name content
                        else acc
                    ) model.EditFields
                let body = fieldsToJson schema fields
                // No EditingId means this form was opened as a create
                let call =
                    match model.EditingId with
                    | Some id -> fun () -> Api.updateRecord model.Key typeName id body
                    | None -> fun () -> Api.createRecord model.Key typeName body
                { model with IsLoading = true },
                Cmd.OfPromise.either call () (shown model GotSave) (fun ex -> shown model GotSave (Error ex.Message))
            | None ->
                model, Cmd.none
        | None -> model, Cmd.none

    | GotSave (Ok _) ->
        match model.CurrentType with
        | Some typeName ->
            // SelectType alone only changes model state — the route still points
            // at the record, so the form would stay on screen. Navigate so the
            // list is what you land on after saving.
            { model with IsLoading = false },
            Cmd.batch [
                destroyEditorsCmd
                Cmd.ofEffect (fun _ -> Router.navigate typeName)
            ]
        | None ->
            { model with IsLoading = false }, Cmd.none

    | GotSave (Error err) ->
        { model with IsLoading = false; Error = Some err }, Cmd.none

    | DeleteRecord id ->
        match model.CurrentType with
        | Some typeName ->
            { model with IsLoading = true },
            Cmd.OfPromise.either
                (fun () -> Api.deleteRecord model.Key typeName id)
                () (shown model GotDelete) (fun ex -> shown model GotDelete (Error ex.Message))
        | None -> model, Cmd.none

    | GotDelete (Ok _) ->
        match model.CurrentType with
        | Some typeName ->
            { model with IsLoading = false },
            Cmd.batch [ destroyEditorsCmd; Cmd.ofMsg (SelectType typeName) ]
        | None ->
            { model with IsLoading = false }, Cmd.none

    | GotDelete (Error err) ->
        { model with IsLoading = false; Error = Some err }, Cmd.none

    | DismissError ->
        { model with Error = None }, Cmd.none

// ============================================================
// Views
// ============================================================

module View =
    let private keyInput (model: Model) dispatch =
        Html.div [
            prop.className "admin-key-input"
            prop.children [
                Html.h2 [ prop.text "Admin" ]
                Html.input [
                    prop.placeholder "Admin Key"
                    prop.type'.password
                    prop.value model.KeyDraft
                    prop.onChange (KeyChanged >> dispatch)
                    prop.onKeyDown (fun e -> if e.key = "Enter" then dispatch SubmitKey)
                ]
                Html.button [
                    prop.className "admin-btn admin-btn-primary"
                    prop.text "Continue"
                    prop.onClick (fun _ -> dispatch SubmitKey)
                ]
            ]
        ]

    /// Home: one row per type — the name browses the list, New opens a create
    /// form. Types without a primary key can't be created (the generated INSERT
    /// is empty), and the server would reject the POST, so no button is offered.
    let private typeHome (types: Api.AdminType list) =
        Html.div [
            prop.className "admin-home"
            prop.children (types |> List.map (fun t ->
                // Offer "New" only when the type has a primary key AND the caller may create it (a
                // delegated role without create permission never sees the button — the server also
                // enforces it: hiding is UX, the CRUD gate is the check).
                let canCreate =
                    (t.Schema.Fields |> List.exists (fun f -> f.Attrs |> List.contains PrimaryKey))
                    && (t.Ops |> List.contains "create")
                Html.div [
                    prop.className "admin-home-row"
                    prop.children [
                        Html.a [
                            prop.className "admin-home-name"
                            prop.text t.Name
                            prop.onClick (fun _ -> Router.navigate t.Name)
                        ]
                        if canCreate then
                            Html.button [
                                prop.className "admin-btn admin-btn-primary"
                                prop.text "New"
                                prop.onClick (fun _ -> Router.navigate (t.Name, "new"))
                            ]
                        else
                            Html.span [
                                prop.className "admin-home-note"
                                prop.title "No primary key — records can't be created from the admin"
                                prop.text "—"
                            ]
                    ]
                ]
            ))
        ]

    /// head…tail, e.g. "a1b2…9f0e". Only shortens when it actually saves space.
    let private clip (head: int) (tail: int) (s: string) =
        if s.Length <= head + tail + 1 then s
        else s.[.. head - 1] + "…" + s.[s.Length - tail ..]

    let rec private underlying (t: FieldType) =
        match t with
        | FOption inner -> underlying inner
        | t -> t

    /// One table cell, abbreviated by what the field *means* rather than by
    /// length alone. Every shortened cell carries the full value as a title,
    /// so nothing becomes unreadable — only less shouty.
    let private cell (field: FieldSchema) (raw: obj) =
        let text = if isNull raw then "" else string raw
        let hasAttr a = field.Attrs |> List.contains a
        let isForeignKey = field.Attrs |> List.exists (function ForeignKey _ -> true | _ -> false)
        // Date-like ints render as short dates: the timestamp attrs, the
        // user-editable date type, plus a naming fallback for un-attributed epoch
        // columns named SomethingAt (ActivatedAt, PublishedAt).
        let isTimestamp =
            hasAttr CreateTimestamp || hasAttr UpdateTimestamp || hasAttr SoftDelete || hasAttr EditableDate
            || (match underlying field.Type with
                | FInt -> field.Name.EndsWith "At"
                | _ -> false)
        if text = "" then
            Html.td [ prop.className "admin-cell admin-cell-empty"; prop.text "—" ]
        elif hasAttr PrimaryKey || isForeignKey then
            Html.td [
                prop.className "admin-cell admin-cell-id"
                prop.title text
                prop.text (clip 4 4 text)
            ]
        elif isTimestamp then
            Html.td [
                prop.className "admin-cell admin-cell-time"
                prop.title text
                prop.text (shortDate text)
            ]
        elif hasAttr Link then
            Html.td [
                prop.className "admin-cell admin-cell-link"
                prop.children [
                    Html.a [
                        prop.href text
                        prop.target "_blank"
                        prop.rel "noopener noreferrer"
                        prop.title text
                        // the row opens the editor; following a link shouldn't
                        prop.onClick (fun e -> e.stopPropagation())
                        prop.text (clip 30 0 text)
                    ]
                ]
            ]
        else
            match underlying field.Type with
            | FBool ->
                // Stored as 1/0 or true/false depending on write path
                let on = text = "1" || text.ToLowerInvariant() = "true"
                Html.td [
                    prop.className (if on then "admin-cell admin-cell-bool on" else "admin-cell admin-cell-bool")
                    prop.title text
                    prop.text (if on then "✓" else "·")
                ]
            | _ ->
                let display = clip 44 0 text
                Html.td [
                    prop.className "admin-cell"
                    prop.title (if display = text then "" else text)
                    prop.text display
                ]

    // `resource` is the name the server lists the resource under and routes it by (AdminType.Name).
    // It is not always the schema's: a resource layered over another's table (Calendar's approval
    // queue over Entry, narrowed to the columns a decision changes) shares that table's schema and
    // has its own name, so going by `schema.Name` opened the other resource's form.
    let private recordRow (resource: string) (schema: TypeSchema) (ops: string list) dispatch (record: obj) =
        let pkField = idField schema
        let id =
            match pkField with
            | Some f -> let v = getField record (camelCase f) in if isNull v then "" else string v
            | None -> ""
        Html.tr [
            prop.className "admin-row"
            prop.onClick (fun _ -> Router.navigate (resource, id))
            prop.children [
                // Show a few key fields as columns
                yield! schema.Fields |> List.choose (fun field ->
                    // Skip rich content and lists in the table
                    match field.Type with
                    | FList _ -> None
                    | _ when field.Attrs |> List.contains RichContent -> None
                    | _ -> Some (cell field (getField record (camelCase field.Name))))
                Html.td [
                    prop.className "admin-cell admin-cell-actions"
                    prop.children [
                        // Edit lives on the row itself, so only the destructive
                        // action needs a control — and it must not open the editor.
                        // Shown only when the caller may delete this resource (server also enforces).
                        if ops |> List.contains "delete" then
                            Html.button [
                                prop.className "admin-btn admin-btn-danger"
                                prop.text "Delete"
                                prop.onClick (fun e -> e.stopPropagation(); dispatch (DeleteRecord id))
                            ]
                    ]
                ]
            ]
        ]

    let private recordList (resource: string) (schema: TypeSchema) (ops: string list) (records: obj list) dispatch =
        let visibleFields =
            schema.Fields |> List.filter (fun field ->
                match field.Type with
                | FList _ -> false
                | _ when field.Attrs |> List.contains RichContent -> false
                | _ -> true)
        Html.div [
            prop.className "admin-record-list"
            prop.children [
                Html.div [
                    prop.className "admin-list-header"
                    prop.children [
                        Html.h2 [ prop.text (sprintf "%ss" resource) ]
                        // Same primary-key rule as the home page, plus the caller must be permitted
                        // to create (a read-only delegate never sees it; the server also enforces).
                        if (schema.Fields |> List.exists (fun f -> f.Attrs |> List.contains PrimaryKey))
                           && (ops |> List.contains "create") then
                            Html.button [
                                prop.className "admin-btn admin-btn-primary admin-btn-add"
                                prop.title (sprintf "New %s" resource)
                                prop.text "+"
                                prop.onClick (fun _ -> Router.navigate (resource, "new"))
                            ]
                    ]
                ]
                Html.div [
                    prop.className "admin-table-wrap"
                    prop.children [
                        Html.table [
                            prop.className "admin-table"
                            prop.children [
                                Html.thead [
                                    Html.tr [
                                        yield! visibleFields |> List.map (fun f ->
                                            Html.th [ prop.text f.Name ])
                                        Html.th [ prop.className "admin-cell-actions"; prop.text "Actions" ]
                                    ]
                                ]
                                Html.tbody (records |> List.map (recordRow resource schema ops dispatch))
                            ]
                        ]
                    ]
                ]
            ]
        ]

    let private renderSchemaField dispatch (formSeq: int) (values: Map<string, string>) (field: FieldSchema) =
        let isReadOnly = field.Attrs |> List.exists (fun a ->
            match a with PrimaryKey | CreateTimestamp | UpdateTimestamp -> true | _ -> false)
        let isRichContent = field.Attrs |> List.contains RichContent
        match field.Type with
        | _ when isRichContent ->
            Html.div [
                prop.className "admin-field"
                prop.children [
                    Html.label [ prop.text field.Name ]
                    Html.div [
                        prop.className "admin-editor"
                        prop.id (sprintf "admin-editor-%s" field.Name)
                    ]
                ]
            ]
        // Read-only timestamps are shown as dates; they're never submitted, and
        // the raw epoch stays available on hover. Editable timestamps (SoftDelete)
        // deliberately fall through to the numeric input below.
        | _ when isReadOnly
                 && field.Attrs |> List.exists (fun a ->
                        match a with CreateTimestamp | UpdateTimestamp -> true | _ -> false) ->
            let raw = values |> Map.tryFind field.Name |> Option.defaultValue ""
            Html.div [
                prop.className "admin-field"
                prop.children [
                    Html.label [ prop.text field.Name ]
                    Html.input [
                        prop.value (if raw = "" then "" else shortDate raw)
                        prop.title raw
                        prop.disabled true
                    ]
                ]
            ]
        // Editable date fields (EditableDate, e.g. ArticleDate): a native date
        // picker over the stored epoch seconds — recognized by the type, not a
        // field-name convention, so you edit a date, not a raw timestamp. An
        // optional date (EditableDate option, e.g. a repeat-until) gets the same
        // picker; clearing it stores NULL.
        | FInt | FOption FInt when (field.Attrs |> List.contains EditableDate) && not isReadOnly ->
            let raw = values |> Map.tryFind field.Name |> Option.defaultValue ""
            Html.div [
                prop.className "admin-field"
                prop.children [
                    Html.label [ prop.text field.Name ]
                    Html.input [
                        prop.type' "date"
                        prop.value (isoDate raw)
                        prop.onChange (fun (v: string) -> dispatch (FieldChanged (field.Name, dateToEpoch v)))
                    ]
                ]
            ]
        // Image fields: a URL text input (paste still works) PLUS a file picker that uploads
        // to /api/blobs and fills the field with the returned /blobs/<key> URL. Must precede
        // the FString catch-all below, since Image classifies as FString.
        | _ when field.Attrs |> List.contains Image ->
            let current = values |> Map.tryFind field.Name |> Option.defaultValue ""
            Html.div [
                prop.className "admin-field"
                prop.children [
                    Html.label [ prop.text field.Name ]
                    Html.input [
                        prop.value current
                        prop.placeholder "image URL, or choose a file to upload"
                        prop.disabled isReadOnly
                        prop.onChange (fun (v: string) -> dispatch (FieldChanged (field.Name, v)))
                    ]
                    if not isReadOnly then
                        Html.input [
                            prop.type' "file"
                            prop.accept "image/*"
                            prop.onChange (fun (ev: Browser.Types.Event) ->
                                // Stamp the form-instance token the upload started under so a
                                // late completion can't overwrite a different form's field.
                                Blobs.uploadFromInput ev.target (fun url -> dispatch (ImageUploaded (formSeq, field.Name, url))))
                        ]
                    if current <> "" then
                        Html.img [
                            prop.src current
                            prop.alt "preview"
                            prop.style [ style.maxWidth 200; style.marginTop 8; style.display.block ]
                        ]
                ]
            ]
        // Booleans edit as a checkbox (was a text box via the catch-all). The stored value arrives
        // as "1"/"0" or "true"/"false"; either counts as checked, and the change dispatches a
        // canonical "true"/"false" (the server's mutableArgs binds it back to 0/1).
        | FBool | FOption FBool ->
            let v = values |> Map.tryFind field.Name |> Option.defaultValue ""
            Html.div [
                prop.className "admin-field admin-field-bool"
                prop.children [
                    Html.label [ prop.text field.Name ]
                    Html.input [
                        prop.type' "checkbox"
                        prop.isChecked (v = "true" || v = "1")
                        prop.disabled isReadOnly
                        prop.onChange (fun (isOn: bool) -> dispatch (FieldChanged (field.Name, (if isOn then "true" else "false"))))
                    ]
                ]
            ]
        | FString | FOption FString ->
            Html.div [
                prop.className "admin-field"
                prop.children [
                    Html.label [ prop.text field.Name ]
                    Html.input [
                        prop.value (values |> Map.tryFind field.Name |> Option.defaultValue "")
                        prop.disabled isReadOnly
                        prop.onChange (fun v -> dispatch (FieldChanged (field.Name, v)))
                    ]
                ]
            ]
        | FInt ->
            Html.div [
                prop.className "admin-field"
                prop.children [
                    Html.label [ prop.text field.Name ]
                    Html.input [
                        prop.value (values |> Map.tryFind field.Name |> Option.defaultValue "")
                        prop.disabled isReadOnly
                        prop.onChange (fun v -> dispatch (FieldChanged (field.Name, v)))
                    ]
                ]
            ]
        | FList FString ->
            Html.div [
                prop.className "admin-field"
                prop.children [
                    Html.label [ prop.text field.Name ]
                    Html.input [
                        prop.value (values |> Map.tryFind field.Name |> Option.defaultValue "")
                        prop.placeholder "comma-separated"
                        prop.disabled isReadOnly
                        prop.onChange (fun v -> dispatch (FieldChanged (field.Name, v)))
                    ]
                ]
            ]
        | _ ->
            Html.div [
                prop.className "admin-field"
                prop.children [
                    Html.label [ prop.text field.Name ]
                    Html.input [
                        prop.value (values |> Map.tryFind field.Name |> Option.defaultValue "")
                        prop.disabled isReadOnly
                        prop.onChange (fun v -> dispatch (FieldChanged (field.Name, v)))
                    ]
                ]
            ]

    let private editForm (model: Model) (resource: string) (schema: TypeSchema) (ops: string list) dispatch =
        let isCreate = model.EditingId.IsNone
        // Save is offered only when the caller may perform the write this form does (create vs update).
        // A read-only delegate can open a record but not save it (the server also rejects the write).
        let canSave = ops |> List.contains (if isCreate then "create" else "update")
        // On create the server generates the id and timestamps, so showing them
        // as blank disabled boxes would just be noise.
        let fields =
            if not isCreate then schema.Fields
            else
                schema.Fields |> List.filter (fun f ->
                    f.Attrs |> List.exists (fun a ->
                        match a with
                        | PrimaryKey | CreateTimestamp | UpdateTimestamp -> true
                        | SoftDelete -> true   // nothing to un-delete on a new record
                        | _ -> false)
                    |> not)
        Html.div [
            prop.className "admin-edit-form"
            prop.children [
                Html.h2 [ prop.text (sprintf "%s %s" (if isCreate then "New" else "Edit") resource) ]
                yield! fields |> List.map (renderSchemaField dispatch model.FormSeq model.EditFields)
                Html.div [
                    prop.className "admin-form-actions"
                    prop.children [
                        if canSave then
                            Html.button [
                                prop.className "admin-btn admin-btn-primary"
                                prop.text "Save"
                                prop.disabled model.IsLoading
                                prop.onClick (fun _ -> dispatch Save)
                            ]
                        Html.button [
                            prop.className "admin-btn"
                            prop.text "Back"
                            prop.onClick (fun _ ->
                                match model.CurrentType with
                                | Some t -> Router.navigate t
                                | None -> Router.navigate "")
                        ]
                    ]
                ]
            ]
        ]

    let private nav (model: Model) =
        let current = match model.Route with t :: _ -> Some t | [] -> None
        Html.nav [
            prop.className "admin-nav"
            prop.children [
                Html.a [
                    prop.className "admin-brand"
                    prop.text "Admin"
                    prop.onClick (fun _ -> Router.navigate "")
                ]
                match model.Types with
                | Some types ->
                    yield! types |> List.map (fun t ->
                        Html.a [
                            prop.text t.Name
                            prop.className (if current = Some t.Name then "active" else "")
                            prop.onClick (fun _ -> Router.navigate t.Name)
                        ])
                | None -> ()
            ]
        ]

    let app (model: Model) dispatch =
        Html.div [
            prop.className "app admin-app"
            prop.children [
                Html.header [ nav model ]
                Html.main [
                    match model.Error with
                    | Some err ->
                        Html.div [
                            prop.className "error"
                            prop.style [ style.display.flex; style.justifyContent.spaceBetween; style.alignItems.center ]
                            prop.children [
                                Html.span [ prop.text err ]
                                Html.button [
                                    prop.text "\u00d7"
                                    prop.style [ style.custom("border", "none"); style.custom("background", "none"); style.cursor.pointer; style.fontSize 18; style.color.black; style.padding 0; style.custom("lineHeight", "1") ]
                                    prop.onClick (fun _ -> dispatch DismissError)
                                ]
                            ]
                        ]
                    | None -> Html.none

                    if model.IsLoading then
                        Html.div [ prop.className "loading"; prop.text "Loading..." ]
                    elif model.Types.IsNone then
                        // Authorization-scoped discovery returned nothing usable (401) — show the
                        // sign-in. An owner enters the admin key; a delegated curator is authenticated
                        // by the guest cookie they already hold (so they never reach here).
                        if Api.managedSignIn then Html.p "Sign in as the site owner to use Admin."
                        else keyInput model dispatch
                    else
                        match model.Route with
                        | [typeName; _] ->
                            match findSchema model.Types typeName with
                            | Some schema -> editForm model typeName schema (opsOf model.Types typeName) dispatch
                            | None -> Html.p [ prop.text "Unknown type." ]
                        | [typeName] ->
                            match findSchema model.Types typeName with
                            | Some schema ->
                                match model.Records with
                                | Some records -> recordList typeName schema (opsOf model.Types typeName) records dispatch
                                | None -> Html.p [ prop.text "No records loaded." ]
                            | None -> Html.p [ prop.text "Unknown type." ]
                        | _ ->
                            match model.Types with
                            | Some types -> typeHome types
                            | None -> Html.p [ prop.text "Loading types..." ]
                ]
            ]
        ]

open Elmish.React

let view model dispatch =
    React.router [
        router.onUrlChanged (UrlChanged >> dispatch)
        router.children [ View.app model dispatch ]
    ]

#if DEBUG
open Elmish.HMR
#endif

Program.mkProgram init update view
|> Program.withReactSynchronous "app"
|> Program.run
