module Calendar.Client.App

// The calendar module's HOSTED SURFACE (see notes/UNIFIED-SHELL.md §0). A pure content module: a
// host (an app's single-module host, or a multi-module shell) drives it with an immutable
// per-instance HostContext. The host owns the router, the identity authority and the chrome; this
// module owns only its content — the stream, its projection, and the own-entry editor. These
// functions read no browser location and boot no identity.

module GuestSession = Client.GuestSession
module RichText = Client.RichText

open Elmish
open Calendar.Api
open Calendar.Vocab
open Calendar.Client.Dates
open Calendar.Client.Types

// -- Hosted surface --

/// An idle content model — no fetch, no location read, no listeners. The host names the site's
/// facets (the same Facets value its server binds into Services) and seeds the session snapshot; a
/// first `enterHosted` drives the initial route.
let emptyHosted (facets: Facets) (session: GuestSession.GuestSessionData) : Model =
    let t = today ()
    { Facets = facets
      Route = []
      Today = t
      Year = yearOf t
      Month = monthOf t
      OpenDay = None
      Entries = []
      Observed = None
      Latest = None
      SignedIn = false
      Loading = false
      Loaded = false
      LoadGen = 0
      Error = None
      Hidden = Set.empty
      Editor = None
      DraftRev = 0
      GuestSession = session }

/// Pure snapshot of the host's authoritative session. Identity is host-owned; this never triggers a
/// sync. Visibility of personal entries is server-decided per read, so a session change is followed
/// by the host's reload (invalidateContent + enterHosted), not by anything here.
let withSession (session: GuestSession.GuestSessionData) (model: Model) : Model =
    { model with GuestSession = session }

/// Drop the cached window so the next enterHosted refetches (after an identity change the set of
/// visible entries differs). Bumps LoadGen so an in-flight read can't repopulate it.
let invalidateContent (model: Model) : Model =
    { model with Entries = []; Loaded = false; LoadGen = model.LoadGen + 1 }

/// Invalidate in-flight reads when the host leaves this module; cached entries stay for re-entry.
let invalidateInFlight (model: Model) : Model =
    { model with LoadGen = model.LoadGen + 1; Loading = false }

/// Synchronously dispose this instance's live resources (the rich-text editor). Idempotent.
let disposeHosted () : unit =
    RichText.destroyEditor editorElementId

let disposeHostedCmd : Cmd<Msg> =
    Cmd.ofEffect (fun _ -> disposeHosted ())

/// Module-local routes: [] = the landing month; [yyyy; mm] = a month; [yyyy; mm; dd] = that month with
/// the day modal open. Anything else shows the landing month.
let private parseRoute (landing: int * int) (route: string list) : int * int * Day option =
    let tryInt (s: string) = match System.Int32.TryParse s with | true, n -> Some n | _ -> None
    let validMonth y m = y >= 1970 && y <= 2200 && m >= 1 && m <= 12
    let home () = fst landing, snd landing, None
    match route with
    | [] -> home ()
    | [ y; m ] ->
        match tryInt y, tryInt m with
        | Some y, Some m when validMonth y m -> y, m, None
        | _ -> home ()
    | [ y; m; d ] ->
        match tryInt y, tryInt m, tryInt d with
        | Some y, Some m, Some d when validMonth y m && d >= 1 && d <= daysInMonth y m -> y, m, Some (dayOf y m d)
        | _ -> home ()
    | _ -> home ()

/// Where the landing route opens: this month — or, once the stream has reported its newest observed day,
/// that day's month (a log opens where it ends). Before the first read of a log the landing is this month
/// and the read's result moves it (see GotEntries).
let private landingMonth (todayDay: Day) (model: Model) : int * int =
    match model.Latest with
    | Some d -> yearOf d, monthOf d
    | None -> yearOf todayDay, monthOf todayDay

/// Enter a module-local content route: refresh "today" (the edge read — a tab can outlive midnight),
/// set the viewed month + open day, close any editor, and (re)load when the window changes or a read
/// was still in flight. A landing on a log always re-reads it: the log may have grown since.
let enterHosted (ctx: Content.HostContext) (route: string list) (model: Model) : Model * Cmd<Msg> =
    let t = today ()
    let year, month, openDay = parseRoute (landingMonth t model) route
    let resetTitle = Cmd.ofEffect (fun _ -> ctx.SetDocTitle "")
    let needsLoad =
        not model.Loaded || year <> model.Year || month <> model.Month || model.Loading
        || (List.isEmpty route && model.Latest.IsSome)
    let model' =
        { model with Route = route; Today = t; Year = year; Month = month; OpenDay = openDay
                     Editor = None; DraftRev = model.DraftRev + 1 }
    model', Cmd.batch [ disposeHostedCmd; resetTitle; (if needsLoad then Cmd.ofMsg Load else Cmd.none) ]

// -- Commands --

let private loadCmd (deps: Deps) (gen: int) (year: int) (month: int) : Cmd<Msg> =
    let first, last = gridRange year month
    let q : GetEntries.Query = { From = secondsOfDay first; To = secondsOfDay (last + 1) - 1 }
    Cmd.OfPromise.either
        (fun () -> deps.Api.calendarGetEntries q) ()
        (fun r -> GotEntries (gen, r))
        (fun ex -> GotEntries (gen, Error (Hedge.Http.TransportFailure ex.Message)))

/// A save carries the draft revision it was sent at, so its result knows its draft.
let private saveCmd (deps: Deps) (rev: int) (req: SaveEntry.Request) : Cmd<Msg> =
    Cmd.OfPromise.either
        (fun () -> deps.Api.calendarSaveEntry req) ()
        (fun r -> GotSaved (rev, r))
        (fun ex -> GotSaved (rev, Error (Hedge.Http.TransportFailure ex.Message)))

let private deleteCmd (deps: Deps) (id: string) : Cmd<Msg> =
    Cmd.OfPromise.either
        (fun () -> deps.Api.calendarDeleteEntry ({ Id = id } : DeleteEntry.Request)) ()
        (fun r -> GotDeleted (id, r))
        (fun ex -> GotDeleted (id, Error (Hedge.Http.TransportFailure ex.Message)))

// The rich-text editor is imperative (TipTap): mounted when the editor form appears, torn down when
// it goes. Images upload through the guest-gated endpoint the host enables (AllowGuestUploads).
let private mountEditorCmd (body: string) : Cmd<Msg> =
    Cmd.ofEffect (fun dispatch ->
        RichText.createEditorScoped editorElementId body (fun json -> dispatch (BodyChanged json)) (fun () -> ()) "/api/blobs/guest")

let private newEditor (day: Day) : EditorState =
    { Id = None; Day = day; Summary = ""; Body = ""; Repeat = Repeat.none; RepeatUntil = ""
      Requested = ""; Published = false; Sent = None; Error = None }

let private editorOf (e: GetEntries.EntryItem) : EditorState =
    { Id = Some e.Id
      Day = dayOfSeconds e.Date
      Summary = e.Summary
      Body = e.Body
      Repeat = e.Repeat
      RepeatUntil = e.RepeatUntil |> Option.map (dayOfSeconds >> isoOf) |> Option.defaultValue ""
      Requested = e.Requested |> Option.defaultValue ""
      Published = e.Category <> Category.personal
      Sent = None
      Error = None }

/// Handle a CONTENT message. Browser routing and identity are host-owned; `deps` carries the host
/// context + the host-injected typed API client.
let updateHosted (deps: Deps) (msg: Msg) (model: Model) : Model * Cmd<Msg> =
    match msg with
    | Load ->
        let gen = model.LoadGen + 1
        // The observed days belong to one window; the next response brings the new window's.
        { model with LoadGen = gen; Loading = true; Loaded = true; Observed = None }, loadCmd deps gen model.Year model.Month

    | GotEntries (gen, _) when gen <> model.LoadGen ->
        model, Cmd.none   // a stale read from a window we've left
    | GotEntries (_, Ok resp) ->
        let observed = resp.Observed |> Option.map (fun o -> o.Days |> List.map dayOfSeconds |> Set.ofList)
        let latest = resp.Observed |> Option.bind (fun o -> o.Latest) |> Option.map dayOfSeconds
        let model' =
            { model with Entries = resp.Entries; Observed = observed; Latest = latest
                         SignedIn = resp.SignedIn; Loading = false; Error = None }
        // A log opens where it ends: a landing (no month in the route) that found the stream's newest
        // observation in another month moves there and reads that window. The route stays the landing.
        match model.Route, latest with
        | [], Some d when yearOf d <> model.Year || monthOf d <> model.Month ->
            { model' with Year = yearOf d; Month = monthOf d; OpenDay = None }, Cmd.ofMsg Load
        | _ -> model', Cmd.none
    | GotEntries (_, Error err) ->
        { model with Loading = false; Error = Some (Hedge.Http.renderError err) }, Cmd.none

    | ToggleCategory c ->
        let hidden = if model.Hidden.Contains c then model.Hidden.Remove c else model.Hidden.Add c
        { model with Hidden = hidden }, Cmd.none

    | CloseDay ->
        model, Cmd.ofEffect (fun _ -> deps.Ctx.Navigate (monthSegments model.Year model.Month))

    | StartNew ->
        match model.OpenDay with
        | Some day when model.SignedIn ->
            let swap = if model.Editor.IsSome then disposeHostedCmd else Cmd.none
            { model with Editor = Some (newEditor day); DraftRev = model.DraftRev + 1 }, Cmd.batch [ swap; mountEditorCmd "" ]
        | _ -> model, Cmd.none

    | StartEdit e ->
        let swap = if model.Editor.IsSome then disposeHostedCmd else Cmd.none
        { model with Editor = Some (editorOf e); DraftRev = model.DraftRev + 1 }, Cmd.batch [ swap; mountEditorCmd e.Body ]

    // An edit is a new revision of the draft. What the form cannot change (which entry this is, whether
    // a save is in flight) is the model's, not the view's copy; an edit that changes nothing is none.
    | EditorChanged changed ->
        match model.Editor with
        | Some ed ->
            let next = { changed with Id = ed.Id; Published = ed.Published; Sent = ed.Sent }
            if next = ed then model, Cmd.none
            else { model with Editor = Some next; DraftRev = model.DraftRev + 1 }, Cmd.none
        | None -> model, Cmd.none

    | BodyChanged json ->
        match model.Editor with
        | Some ed when ed.Body <> json ->
            { model with Editor = Some { ed with Body = json }; DraftRev = model.DraftRev + 1 }, Cmd.none
        | _ -> model, Cmd.none

    | CancelEditor ->
        { model with Editor = None; DraftRev = model.DraftRev + 1 }, disposeHostedCmd

    | SubmitEditor ->
        match model.Editor with
        | None -> model, Cmd.none
        // One save of a draft at a time: a second submit before the answer would make a new entry twice.
        | Some ed when ed.Sent.IsSome -> model, Cmd.none
        | Some ed ->
            let fail msg = { model with Editor = Some { ed with Error = Some msg } }, Cmd.none
            let summary = ed.Summary.Trim()
            let until =
                if ed.Repeat = Repeat.none || ed.RepeatUntil = "" then Ok None
                else
                    match parseIso ed.RepeatUntil with
                    | Some d -> Ok (Some (secondsOfDay d))
                    | None -> Error "Until must be a date."
            if summary = "" then fail "A summary is required."
            else
                match until with
                | Error msg -> fail msg
                | Ok (Some u) when u < secondsOfDay ed.Day -> fail "Until can't be before the date."
                | Ok until ->
                    let req : SaveEntry.Request =
                        { Id = ed.Id; Date = secondsOfDay ed.Day; Summary = summary; Body = ed.Body
                          Repeat = ed.Repeat; RepeatUntil = until
                          Requested = (if ed.Requested = "" then None else Some ed.Requested) }
                    { model with Editor = Some { ed with Sent = Some model.DraftRev; Error = None } },
                    saveCmd deps model.DraftRev req

    // A save's result always delivers the saved entry to the list: the write happened. What it does to
    // the editor depends on whether the draft it came from is still there.
    | GotSaved (rev, Ok resp) ->
        let e = resp.Entry
        let entries =
            if model.Entries |> List.exists (fun x -> x.Id = e.Id)
            then model.Entries |> List.map (fun x -> if x.Id = e.Id then e else x)
            else model.Entries @ [ e ]
        let delivered = { model with Entries = entries; SignedIn = true }
        match model.Editor with
        | Some ed when ed.Sent = Some rev && model.DraftRev = rev ->
            // The draft that was sent is the one on screen, untouched: close it and show the entry
            // where it landed. Its facet is unhidden, and if it no longer falls on the open day (the
            // date moved, or a repeat rule no longer reaches it) we follow it to its first day: the
            // host routes there and reloads the window when that is another month.
            let follow =
                match model.OpenDay with
                | Some day when Calendar.Client.Projection.occursOn day e -> Cmd.none
                | _ -> Cmd.ofEffect (fun _ -> deps.Ctx.Navigate (daySegments (dayOfSeconds e.Date)))
            { delivered with Editor = None; DraftRev = rev + 1; Hidden = model.Hidden.Remove e.Category },
            Cmd.batch [ disposeHostedCmd; follow ]
        | Some ed when ed.Sent = Some rev ->
            // The same draft, typed in since it was sent: what is on screen is newer than what was
            // saved, so it stays. It is now that entry's draft (a new entry has its id), and can be
            // saved again.
            { delivered with
                Editor = Some { ed with Id = Some e.Id; Published = e.Category <> Category.personal; Sent = None; Error = None }
                Hidden = model.Hidden.Remove e.Category },
            Cmd.none
        | _ ->
            // The editor was closed, or holds another draft: nothing there is this save's to touch,
            // and nobody is taken back to the saved day.
            delivered, Cmd.none
    | GotSaved (rev, Error err) ->
        let text = Hedge.Http.renderError err
        match model.Editor with
        | Some ed when ed.Sent = Some rev -> { model with Editor = Some { ed with Sent = None; Error = Some text } }, Cmd.none
        // The draft that failed is gone: say so on the page, not on whatever draft is open now.
        | _ -> { model with Error = Some text }, Cmd.none

    | DeleteEntry id ->
        model, deleteCmd deps id
    | GotDeleted (id, Ok _) ->
        { model with Entries = model.Entries |> List.filter (fun x -> x.Id <> id) }, Cmd.none
    | GotDeleted (_, Error err) ->
        { model with Error = Some (Hedge.Http.renderError err) }, Cmd.none

    | DismissError ->
        { model with Error = None }, Cmd.none

/// Render module content only (see Views.contentView).
let contentView (ctx: Content.HostContext) (model: Model) (dispatch: Msg -> unit) =
    Calendar.Client.Views.contentView ctx model dispatch
