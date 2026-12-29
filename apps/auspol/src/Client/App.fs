module Client.App

// The political index: one page for the country (who governs each parliament), one for each
// parliament (its last election by party, and who sits for every seat on a map of its electorates;
// and the same for each earlier election the index holds, at /<parliament>/<year>), and one for
// each electorate (every election held in an electorate of that name, with everyone who stood).

open Feliz
open Feliz.Router
open Elmish
open Fable.Core
open Browser.Types
open Browser.Dom
open Models.Api
open AusMap
open AusMap.Client

// -- model --

type Remote<'a> =
    | Loading
    | Loaded of 'a
    | Failed of string

type Model =
    { Route: string list
      Index: Remote<GetIndex.Entry list>
      /// The parliament in view: its id ("nsw": as its latest election left it) or one of its
      /// elections' ("nsw-2019"), and its results.
      Detail: (string * Remote<GetJurisdiction.Response>) option
      /// The boundaries its election was fought on: the layer's id and the layer.
      Layer: (string * Remote<Layer.Layer>) option
      /// The electorate in view: its address (the parliament's id and its own slug, joined) and
      /// the elections held in it.
      Electorate: (string * Remote<GetElectorate.Response>) option
      /// The index entry under the pointer, on the map or in the list.
      Pointed: string option
      /// The electorate under the pointer, on the map or in the list.
      PointedSeat: string option
      /// What the seat list is narrowed to.
      Filter: string }

type Msg =
    | UrlChanged of string list
    | GotIndex of Result<GetIndex.Response, string>
    | GotDetail of string * Result<GetJurisdiction.Response, string>
    | GotLayer of string * Result<Layer.Layer, string>
    | GotElectorate of string * Result<GetElectorate.Response, string>
    | Point of string option
    | PointSeat of string option
    | SetFilter of string

let private siteName = "Auspol"

/// Feliz.Router appends a query string as its own segment: drop it.
let private routeOf (segments: string list) =
    segments |> List.filter (fun segment -> not (segment.StartsWith "?"))

// -- loading --

let private api = Client.ClientGen.createClient Client.Api.browserTransport

let private getIndex () =
    promise { let! r = api.getIndex () in return Result.mapError Hedge.Http.renderError r }

let private getJurisdiction (id: string) =
    promise { let! r = api.getJurisdiction id in return Result.mapError Hedge.Http.renderError r }

let private getElectorate (address: string) =
    promise { let! r = api.getElectorate address in return Result.mapError Hedge.Http.renderError r }

/// A boundary layer is a static file of this site's, read with the map module's decoder.
let private getLayer (id: string) =
    Client.Api.fetchJson ("/public/geo/" + id + ".json") (Layer.decoder Geometry.frame)

let private setTitle (title: string) =
    Cmd.ofEffect (fun _ -> document.title <- (if title = "" then siteName else title + " \u2014 " + siteName))

/// A second segment that is a year ("2019"; "1913-01" where a year had two elections) is one of
/// the parliament's elections. Anything else is an electorate.
let private isElection (segment: string) =
    segment <> "" && System.Char.IsDigit segment.[0] && segment |> Seq.forall (fun c -> System.Char.IsDigit c || c = '-')

/// An election's year as its address has it: "nsw-2019" is "2019".
let private yearPart (election: string) = election.Substring (election.IndexOf '-' + 1)

/// What the tab is called for the page the model is on.
let private titleOf (model: Model) : string =
    match model.Route, model.Detail, model.Electorate with
    | [], _, _ -> ""
    | _, Some (_, Failed _), _ -> "Not found"
    | [ _ ], Some (_, Loaded detail), _ -> detail.Entry.Name
    | [ _; second ], Some (_, Loaded detail), _ when isElection second ->
        sprintf "%s, %s" detail.Entry.Name (yearPart detail.Entry.Election)
    | _ :: _ :: _, _, Some (_, Failed _) -> "Not found"
    | _ :: _ :: _, Some (_, Loaded detail), Some (_, Loaded electorate) ->
        electorate.Electorate + ", " + detail.Entry.Name
    | _ -> ""

/// Start loading a parliament, unless it is here already or on its way.
let private withDetail (id: string) (model: Model) : Model * Cmd<Msg> =
    match model.Detail with
    | Some (current, (Loaded _ | Loading)) when current = id -> model, Cmd.none
    | _ ->
        { model with Detail = Some (id, Loading); Layer = None; Filter = "" },
        Cmd.OfPromise.either getJurisdiction id
            (fun r -> GotDetail (id, r))
            (fun ex -> GotDetail (id, Error ex.Message))

/// What a route needs loaded, and the model that is waiting for it.
let private enter (route: string list) (model: Model) : Model * Cmd<Msg> =
    let model = { model with Route = route; Pointed = None; PointedSeat = None }
    match route with
    | [] ->
        match model.Index with
        | Loaded _ -> { model with Electorate = None }, Cmd.none
        | _ ->
            { model with Index = Loading; Electorate = None },
            Cmd.OfPromise.either getIndex () GotIndex (fun ex -> GotIndex (Error ex.Message))
    | [ id ] -> withDetail id { model with Electorate = None }
    | id :: year :: _ when isElection year -> withDetail (id + "-" + year) { model with Electorate = None }
    | id :: slug :: _ ->
        let address = id + "-" + slug
        let model, detail = withDetail id model
        match model.Electorate with
        | Some (current, (Loaded _ | Loading)) when current = address -> model, detail
        | _ ->
            { model with Electorate = Some (address, Loading) },
            Cmd.batch [
                detail
                Cmd.OfPromise.either getElectorate address
                    (fun r -> GotElectorate (address, r))
                    (fun ex -> GotElectorate (address, Error ex.Message)) ]

// Where each page was scrolled to when it was left. Going back to a page returns to where it was
// being read (the seat list, say, after a look at one electorate); following a link starts the new
// page at its top.
let private scrolls = System.Collections.Generic.Dictionary<string, float> ()
let mutable private followed = false

[<Emit("history.scrollRestoration = 'manual'")>]
let private ownScrolling () : unit = jsNative

[<Emit("setTimeout(function () { window.scrollTo(0, $0); }, 0)")>]
let private scrollSoon (y: float) : unit = jsNative

let init () =
    ownScrolling ()
    let model, cmd =
        enter (routeOf (Router.currentUrl ()))
            { Route = []; Index = Loading; Detail = None; Layer = None; Electorate = None
              Pointed = None; PointedSeat = None; Filter = "" }
    model, Cmd.batch [ cmd; setTitle (titleOf model) ]

let private step msg model =
    match msg with
    | UrlChanged route ->
        // Read before the page is redrawn: this is still the scroll of the page being left.
        scrolls.[String.concat "/" model.Route] <- window.pageYOffset
        let target =
            match followed, scrolls.TryGetValue (String.concat "/" route) with
            | false, (true, y) -> y
            | _ -> 0.0
        followed <- false
        let model, cmd = enter route model
        model, Cmd.batch [ cmd; Cmd.ofEffect (fun _ -> scrollSoon target) ]
    | GotIndex (Ok response) -> { model with Index = Loaded response.Entries }, Cmd.none
    | GotIndex (Error message) -> { model with Index = Failed message }, Cmd.none
    | GotDetail (id, result) ->
        match model.Detail, result with
        // A reply for a page since left is ignored.
        | Some (current, _), _ when current <> id -> model, Cmd.none
        // An election nobody has drawn the boundaries of has no map to load.
        | _, Ok response when response.Entry.Boundaries = "" ->
            { model with Detail = Some (id, Loaded response); Layer = None }, Cmd.none
        | _, Ok response ->
            let layer = response.Entry.Boundaries
            { model with Detail = Some (id, Loaded response); Layer = Some (layer, Loading) },
            Cmd.OfPromise.either getLayer layer
                (fun r -> GotLayer (layer, r))
                (fun ex -> GotLayer (layer, Error ex.Message))
        | _, Error message -> { model with Detail = Some (id, Failed message) }, Cmd.none
    | GotLayer (id, result) ->
        match model.Layer with
        | Some (current, _) when current = id ->
            let layer =
                match result with
                | Ok layer -> Loaded layer
                | Error message -> Failed message
            { model with Layer = Some (id, layer) }, Cmd.none
        | _ -> model, Cmd.none
    | GotElectorate (address, result) ->
        match model.Electorate with
        | Some (current, _) when current = address ->
            let electorate =
                match result with
                | Ok response -> Loaded response
                | Error message -> Failed message
            { model with Electorate = Some (address, electorate) }, Cmd.none
        | _ -> model, Cmd.none
    | Point id -> { model with Pointed = id }, Cmd.none
    | PointSeat name -> { model with PointedSeat = name }, Cmd.none
    | SetFilter text -> { model with Filter = text }, Cmd.none

let update msg model =
    let next, cmd = step msg model
    if titleOf next = titleOf model then next, cmd
    else next, Cmd.batch [ cmd; setTitle (titleOf next) ]

// -- navigation: real hrefs, with a plain left click kept in the page --

let private navigate (segments: string list) =
    followed <- true
    Router.navigatePath (List.toArray segments)

let private internalLink (href: string) (segments: string list) : IReactProperty list =
    [ prop.href href
      prop.onClick (fun (e: MouseEvent) ->
          if e.button = 0.0 && not e.ctrlKey && not e.metaKey && not e.shiftKey && not e.altKey then
              e.preventDefault ()
              navigate segments) ]

// -- what the data means --

[<Emit("new Date($0 * 1000).toLocaleDateString('en-AU', { day: 'numeric', month: 'long', year: 'numeric', timeZone: 'UTC' })")>]
let private longDate (epochSeconds: int) : string = jsNative

[<Emit("new Date($0 * 1000).getUTCFullYear()")>]
let private yearOf (epochSeconds: int) : int = jsNative

[<Emit("$0.toLocaleString('en-AU')")>]
let private thousands (n: int) : string = jsNative

/// A published figure ("34.5", "+2.1", "\u22123.0") as a number; 0 where it is not one.
[<Emit("(function (s) { var n = parseFloat(String($0).replace('\u2212', '-')); return isNaN(n) ? 0 : n; })()")>]
let private numberOf (published: string) : float = jsNative

[<Emit("$0.toFixed($1)")>]
let private fixedTo (n: float) (places: int) : string = jsNative

let private classes (names: string list) =
    names |> List.filter (fun name -> name <> "") |> String.concat " "

/// The colours: a party key's class and what the legend calls it. Four parties and groupings have a
/// colour of their own; every other key shares the neutral, and is told apart by its name beside it.
let private colours =
    [ "party-alp", "Labor"
      "party-coa", "Liberal, National, LNP and CLP"
      "party-grn", "Greens"
      "party-onp", "One Nation"
      "party-oth", "Independents and other parties" ]

let private partyClass (key: string) : string =
    match key with
    | "alp" -> "party-alp"
    | "coa" | "lib" | "nat" | "lnp" | "clp" -> "party-coa"
    | "grn" -> "party-grn"
    | "onp" -> "party-onp"
    | _ -> "party-oth"

let private majority (seats: int) = seats / 2 + 1

/// "Labor majority", "Liberal minority".
let private governmentLabel (entry: GetIndex.Entry) = entry.Government + " " + entry.Status

let private governmentLine (entry: GetIndex.Entry) =
    entry.Parties |> List.tryFind (fun line -> line.Key = entry.GovernmentKey)

/// The seats the government holds now: as elected, and as by-elections have left it since.
let private governmentSeats (entry: GetIndex.Entry) =
    governmentLine entry |> Option.map (fun line -> line.SeatsNow) |> Option.defaultValue 0

/// What kind of election a contest was.
let private kindName (kind: string) =
    match kind with
    | "by-election" -> "By-election"
    | "supplementary" -> "Supplementary election"
    | "countback" -> "Countback"
    | _ -> "General election"

let private ordinal (n: int) =
    let suffix =
        match n % 100, n % 10 with
        | (11 | 12 | 13), _ -> "th"
        | _, 1 -> "st"
        | _, 2 -> "nd"
        | _, 3 -> "rd"
        | _ -> "th"
    string n + suffix

/// A share as the page shows it: to one decimal place, so a list reads evenly whatever precision
/// each source published; except that a result too close to round (it would show as 50.0) keeps
/// every digit it was published with.
[<Emit("(function (s) { var n = parseFloat(s); if (isNaN(n)) return s; var r = n.toFixed(1); return r === '50.0' ? s : r; })($0)")>]
let private share (published: string) : string = jsNative

/// A swing as published, with a true minus sign.
let private swingText (published: string) = published.Replace ("-", "\u2212")

// -- pieces --

let private swatch (key: string) =
    Html.span [ prop.className ("swatch " + partyClass key); prop.ariaHidden true ]

/// The first letters of a member's first and last names.
let private initials (name: string) =
    match name.Split ([| ' ' |], System.StringSplitOptions.RemoveEmptyEntries) |> Array.toList with
    | [] -> ""
    | [ only ] -> only.Substring (0, 1)
    | first :: rest -> first.Substring (0, 1) + (List.last rest).Substring (0, 1)

/// A picture that does not arrive (its publisher is down, or is asked for too many at once) takes
/// itself out of the page, leaving what is under it.
let private withdraw (ev: Event) =
    (ev.target :?> Element).setAttribute ("hidden", "")

/// A member's photograph at a list's size, over their initials: the initials are what shows for a
/// member the index has no picture of, and until a picture arrives, so that the names beside them
/// keep their line. The name is always beside it, so it says nothing to a screen reader. The
/// picture is asked for without saying which page wants it.
let private avatar (seat: GetJurisdiction.Seat) =
    Html.span [
        prop.className "avatar"
        prop.ariaHidden true
        prop.children [
            Html.text (initials seat.Member)
            if seat.Photo <> "" then
                Html.img [
                    prop.src seat.Photo
                    prop.alt ""
                    prop.custom ("loading", "lazy")
                    prop.custom ("referrerPolicy", "no-referrer")
                    prop.onError (fun (ev: Event) -> withdraw ev) ] ] ]

/// Whether any of these members has a photograph: a list of members who have none (an earlier
/// parliament's, or a chamber no one has photographed) is shown without the column.
let private pictured (seats: GetJurisdiction.Seat list) =
    seats |> List.exists (fun seat -> seat.Photo <> "")

/// A member's photograph at a page's size. Here it is the picture of the member, not an ornament
/// beside a name, so it says whose it is.
let private portrait (photo: GetElectorate.Photograph) =
    Html.img [
        prop.className "portrait"
        prop.src photo.Image
        prop.alt photo.Member
        prop.custom ("referrerPolicy", "no-referrer")
        prop.onError (fun (ev: Event) -> withdraw ev) ]

/// What is said with each photograph: who made it, under which licence, and where it is
/// published. A licensed one's licence asks for all three. A party's own picture of its member is
/// the party's: its name, linked to its page, and then what its site says may be done with its
/// pictures, where it says anything. One put in by hand says as much of this as was given for it.
let private photoCredits (photos: GetElectorate.Photograph list) =
    let credited =
        photos |> List.filter (fun photo -> photo.Credit <> "" || photo.Licence <> "" || photo.Publisher <> "")
    if credited.IsEmpty then Html.none
    else
        Html.p [
            prop.className "credit photo-credits"
            prop.children [
                for photo in credited do
                    let maker = if photo.Credit <> photo.Publisher then photo.Credit else ""
                    let publisher =
                        if photo.SourceUrl <> "" then
                            Html.a [ prop.href photo.SourceUrl; prop.rel "noopener"; prop.text photo.Publisher ]
                        else
                            Html.text photo.Publisher
                    let licence =
                        if photo.LicenceUrl <> "" then
                            Html.a [ prop.href photo.LicenceUrl; prop.rel "noopener license"; prop.text photo.Licence ]
                        else
                            Html.text photo.Licence
                    // its maker, the licence, then where it is published; a publisher's own, the publisher first
                    let parts =
                        [ if maker <> "" then Html.text maker
                          if maker = "" && photo.Publisher <> "" then publisher
                          if photo.Licence <> "" then licence
                          if maker <> "" && photo.Publisher <> "" then publisher ]
                    Html.span [
                        prop.key photo.Member
                        prop.children [
                            Html.text (if photos.Length > 1 then sprintf "Photograph of %s: " photo.Member else "Photograph: ")
                            for index, part in List.indexed parts do
                                if index > 0 then Html.text ", "
                                part ] ]
            ] ]

/// The chamber as it sits now, as a thin bar: a segment to a party in the result's own order. Its
/// numbers are in the text and the table beside it; this is the shape of them.
let private seatBar (entry: GetIndex.Entry) =
    let lines = entry.Parties |> List.filter (fun line -> line.SeatsNow > 0)
    Html.span [
        prop.className "seatbar"
        prop.role "img"
        prop.ariaLabel (
            lines
            |> List.map (fun line -> sprintf "%s %d" line.Party line.SeatsNow)
            |> String.concat ", "
            |> sprintf "%d seats: %s" entry.Seats)
        prop.children [
            for line in lines do
                Html.span [
                    prop.key line.Party
                    prop.className ("seatbar-part " + partyClass line.Key)
                    prop.style [ style.flexGrow line.SeatsNow ]
                    prop.title (sprintf "%s: %d of %d seats" line.Party line.SeatsNow entry.Seats) ]
        ] ]

let private legend (keys: string list) =
    let present = keys |> List.map partyClass |> Set.ofList
    Html.ul [
        prop.className "legend"
        prop.children [
            for name, label in colours do
                if present.Contains name then
                    Html.li [
                        prop.key name
                        prop.children [ Html.span [ prop.className ("swatch " + name); prop.ariaHidden true ]; Html.text label ] ]
        ] ]

let private status (text: string) = Html.p [ prop.className "status"; prop.text text ]

let private header =
    Html.header [
        prop.className "site-header"
        prop.children [
            Html.a [
                prop.className "site-name"
                yield! internalLink "/" []
                prop.text siteName ]
            Html.span [ prop.className "site-tag"; prop.text "Australia\u2019s nine parliaments, as their last elections left them" ]
        ] ]

// -- the country --

let private indexRow (model: Model) (dispatch: Msg -> unit) (entry: GetIndex.Entry) =
    Html.li [
        prop.key entry.Id
        prop.children [
            Html.a [
                prop.className (classes [ "index-row"; (if model.Pointed = Some entry.Id then "is-pointed" else "") ])
                yield! internalLink ("/" + entry.Id) [ entry.Id ]
                prop.onMouseEnter (fun _ -> dispatch (Point (Some entry.Id)))
                prop.onMouseLeave (fun _ -> dispatch (Point None))
                prop.onFocus (fun _ -> dispatch (Point (Some entry.Id)))
                prop.onBlur (fun _ -> dispatch (Point None))
                prop.children [
                    Html.span [ prop.className "index-name"; prop.text entry.Name ]
                    Html.span [
                        prop.className "index-government"
                        prop.children [ swatch entry.GovernmentKey; Html.text (governmentLabel entry) ] ]
                    Html.span [
                        prop.className "index-meta"
                        prop.text (sprintf "%s \u00b7 %s" entry.Chamber (longDate entry.HeldOn)) ]
                    Html.span [
                        prop.className "index-count"
                        prop.text (sprintf "%d of %d seats" (governmentSeats entry) entry.Seats) ]
                    seatBar entry
                ] ]
        ] ]

let private homeView (model: Model) (dispatch: Msg -> unit) =
    match model.Index with
    | Loading -> status "Loading\u2026"
    | Failed message -> status ("The index could not be loaded: " + message)
    | Loaded entries ->
        let byRegion =
            entries
            |> List.choose (fun entry -> Region.ofCode entry.Region |> Option.map (fun region -> region, entry))
            |> Map.ofList
        let regionOf (id: string) =
            entries |> List.tryFind (fun entry -> entry.Id = id) |> Option.bind (fun entry -> Region.ofCode entry.Region)
        let map =
            { Map.props "Australia: the party governing each state and territory" with
                RegionClass = fun region ->
                    match byRegion.TryFind region with
                    | Some entry -> partyClass entry.GovernmentKey
                    | None -> ""
                RegionTitle = fun region ->
                    match byRegion.TryFind region with
                    | Some entry -> sprintf "%s: %s government, elected %s" entry.Name (governmentLabel entry) (longDate entry.HeldOn)
                    | None -> Region.name region
                RegionHref = Some (fun region ->
                    match byRegion.TryFind region with
                    | Some entry -> "/" + entry.Id
                    | None -> "/")
                OnSelect = Some (fun region ->
                    match byRegion.TryFind region with
                    | Some entry -> navigate [ entry.Id ]
                    | None -> ())
                OnHover = Some (fun region ->
                    dispatch (Point (region |> Option.bind byRegion.TryFind |> Option.map (fun entry -> entry.Id))))
                Highlighted = model.Pointed |> Option.bind regionOf
                // The Commonwealth is the whole country: pointing at it outlines the lot.
                NationSelected =
                    model.Pointed
                    |> Option.exists (fun id -> entries |> List.exists (fun entry -> entry.Id = id && entry.Region = "")) }
        Html.div [
            prop.className "home"
            prop.children [
                Html.section [
                    prop.className "home-map"
                    prop.children [
                        Html.h1 "Who governs"
                        Html.p [
                            prop.className "lede"
                            prop.text "Each state and territory is coloured by the party that formed government at its last election. Pick one for its result seat by seat." ]
                        Map.view map
                        legend (entries |> List.filter (fun entry -> entry.Region <> "") |> List.map (fun entry -> entry.GovernmentKey))
                        Html.p [ prop.className "credit"; prop.text Geometry.attribution ]
                    ] ]
                Html.section [
                    prop.className "home-index"
                    prop.children [
                        Html.h2 "The nine parliaments"
                        Html.ul [ prop.className "index"; prop.children (entries |> List.map (indexRow model dispatch)) ]
                    ] ]
            ] ]

// -- one parliament --

/// How far across a capital's quick view is, in kilometres: enough to hold its suburbs.
let private capitalSpan (region: Region) =
    match region with
    | ACT -> 60.0
    | NT -> 70.0
    | TAS -> 90.0
    | _ -> 130.0

/// The close views a parliament's map offers: its capital; for the Commonwealth, all of them.
let private places (entry: GetIndex.Entry) : (string * Projection.Bounds) list =
    let capital (region: Region) =
        let place = Region.capital region
        place.Name, Map.around place (capitalSpan region)
    match Region.ofCode entry.Region with
    | None -> Region.all |> List.map capital
    // The ACT is Canberra: the whole map is already the close view.
    | Some ACT -> []
    | Some region -> [ capital region ]

let private marginText (seat: GetJurisdiction.Seat) =
    if seat.Margin = "" then ""
    elif seat.Against = "" then share seat.Margin + "%"
    else sprintf "%s%% v %s" (share seat.Margin) seat.Against

/// "By-election 2024" for a seat filled since the general election; "" for one that was not.
let private sinceTag (seat: GetJurisdiction.Seat) =
    if seat.Kind = "general" then "" else sprintf "%s %d" (kindName seat.Kind) (yearOf seat.ElectedOn)

/// What is known of an electorate, for the card beside the pointer.
let private seatCard (members: Map<string, GetJurisdiction.Seat list>) (name: string) : ReactElement =
    let sitting = members.TryFind name |> Option.defaultValue []
    Html.div [
        prop.className "seatcard"
        prop.children [
            Html.strong [ prop.className "seatcard-name"; prop.text name ]
            for seat in sitting do
                Html.span [
                    prop.key seat.Member
                    prop.className "seatcard-member"
                    prop.children [
                        if seat.Photo <> "" then avatar seat
                        swatch seat.Key
                        Html.span [ prop.text seat.Member ]
                        Html.span [ prop.className "soft"; prop.text seat.Party ] ] ]
            match sitting with
            | [ seat ] ->
                if seat.Margin <> "" then
                    Html.span [
                        prop.className "seatcard-margin soft"
                        prop.text (sprintf "%s after preferences" (marginText seat)) ]
                if seat.Kind <> "general" then
                    Html.span [
                        prop.className "seatcard-margin soft"
                        prop.text (sprintf "%s, %s" (kindName seat.Kind) (longDate seat.ElectedOn)) ]
            | _ -> Html.none
        ] ]

let private partyTable (past: bool) (entry: GetIndex.Entry) =
    // The by-elections since get a column only where they have moved a seat.
    let moved = entry.Parties |> List.exists (fun line -> line.SeatsNow <> line.Seats)
    Html.table [
        prop.className "parties"
        prop.children [
            if moved then
                Html.caption [ prop.className "parties-note soft"; prop.text (if past then "At the end: after the by-elections of that parliament." else "Now: after the by-elections since.") ]
            Html.thead [
                Html.tr [
                    Html.th [ prop.scope "col"; prop.text "Party" ]
                    Html.th [ prop.scope "col"; prop.className "num"; prop.text (if moved then "Seats won" else "Seats") ]
                    if moved then Html.th [ prop.scope "col"; prop.className "num"; prop.text (if past then "At the end" else "Now") ]
                    Html.th [ prop.scope "col"; prop.className "num"; prop.text "Vote %" ] ] ]
            Html.tbody [
                for line in entry.Parties do
                    Html.tr [
                        prop.key line.Party
                        prop.children [
                            Html.th [
                                prop.scope "row"
                                prop.children [
                                    swatch line.Key
                                    Html.span [ prop.text line.Party ]
                                    if line.Note <> "" then Html.span [ prop.className "note soft"; prop.text line.Note ] ] ]
                            Html.td [ prop.className "num"; prop.text line.Seats ]
                            if moved then Html.td [ prop.className "num"; prop.text line.SeatsNow ]
                            Html.td [ prop.className "num"; prop.text line.VoteShare ] ] ]
            ]
        ] ]

let private sourceName (url: string) =
    let publisher =
        [ "aec.gov.au", "Australian Electoral Commission"
          "elections.nsw.gov.au", "NSW Electoral Commission"
          "seo.nsw.gov.au", "NSW State Electoral Office"  // the commission's name before 2006
          "vec.vic.gov.au", "Victorian Electoral Commission"
          "ecq.qld.gov.au", "Electoral Commission of Queensland"
          "elections.qld.gov.au", "Electoral Commission of Queensland"
          "elections.wa.gov.au", "Western Australian Electoral Commission"
          "waec.wa.gov.au", "Western Australian Electoral Commission"
          "ecsa.sa.gov.au", "Electoral Commission SA"
          "tec.tas.gov.au", "Tasmanian Electoral Commission"
          "elections.act.gov.au", "Elections ACT"
          "ntec.nt.gov.au", "NT Electoral Commission"
          "wikipedia.org", "Wikipedia"
          "abc.net.au", "ABC" ]
        |> List.tryFind (fun (host, _) -> url.Contains host)
    match publisher with
    // A commission's page as the Internet Archive kept it.
    | Some (_, name) when url.Contains "web.archive.org" -> name + " (archived copy)"
    | Some (_, name) -> name
    | None -> url

let private sourceLink (url: string) =
    Html.a [ prop.href url; prop.rel "noopener"; prop.text (sourceName url) ]

let private facts (entry: GetIndex.Entry) =
    Html.dl [
        prop.className "facts"
        prop.children [
            if entry.TwoPartyPreferred <> "" then
                Html.div [ Html.dt "Two-party-preferred"; Html.dd entry.TwoPartyPreferred ]
            if entry.NextDue <> "" then Html.div [ Html.dt "Next election"; Html.dd entry.NextDue ]
            if entry.SourceUrl <> "" then
                Html.div [ Html.dt "Source"; Html.dd [ sourceLink entry.SourceUrl ] ]
        ] ]

/// The chamber as a bar with the line a government has to cross.
let private chamber (entry: GetIndex.Entry) =
    Html.div [
        prop.className "chamber"
        prop.children [
            Html.span [
                prop.className "chamber-majority"
                prop.text (sprintf "%d for a majority" (majority entry.Seats)) ]
            seatBar entry
        ] ]

/// The seats filled since the general election, each a way in to its electorate. `past`: the
/// parliament has since been dissolved.
let private changesView (id: string) (past: bool) (changes: GetJurisdiction.Change list) =
    Html.section [
        prop.className "changes"
        prop.children [
            Html.h2 (if past then "During the parliament" else "Since the election")
            Html.p [
                prop.className "lede"
                prop.text (
                    if past then "Seats filled before the next general election. Each is shown below by the result of the last election held in it, not the general election\u2019s."
                    else "Seats filled since. Each is shown below by the result of its latest election, not the general election\u2019s.") ]
            Html.ul [
                prop.className "changes-list"
                prop.children [
                    for change in changes do
                        Html.li [
                            prop.key (change.Slug + string change.HeldOn + change.Member)
                            prop.children [
                                Html.a [
                                    prop.className "change"
                                    yield! internalLink (sprintf "/%s/%s" id change.Slug) [ id; change.Slug ]
                                    prop.children [
                                        Html.span [ prop.className "change-seat"; prop.text change.Electorate ]
                                        Html.span [
                                            prop.className "change-who"
                                            prop.children [
                                                swatch change.Key
                                                Html.span [ prop.text change.Member ]
                                                Html.span [ prop.className "soft"; prop.text change.Party ] ] ]
                                        Html.span [
                                            prop.className "change-what soft"
                                            prop.text (
                                                [ sprintf "%s, %s" (kindName change.Kind) (longDate change.HeldOn)
                                                  change.Outcome
                                                  change.Cause ]
                                                |> List.filter (fun part -> part <> "")
                                                |> String.concat " \u00b7 ") ]
                                    ] ]
                            ] ]
                ] ]
        ] ]

let private seatList (model: Model) (dispatch: Msg -> unit) (id: string) (electorates: (string * GetJurisdiction.Seat list) list) =
    let needle = model.Filter.Trim().ToLowerInvariant ()
    let has (text: string) = text.ToLowerInvariant().Contains needle
    let shown =
        electorates
        |> List.filter (fun (name, sitting) ->
            needle = "" || has name || sitting |> List.exists (fun seat -> has seat.Member || has seat.Party))
    let photos = electorates |> List.exists (fun (_, sitting) -> pictured sitting)
    Html.div [
        prop.className "seats"
        prop.children [
            Html.input [
                prop.className "seats-filter"
                prop.type' "search"
                prop.placeholder "Find a seat, a member or a party"
                prop.ariaLabel "Find a seat, a member or a party"
                prop.value model.Filter
                prop.onChange (fun (text: string) -> dispatch (SetFilter text)) ]
            if shown.IsEmpty then status "Nothing matches."
            Html.ul [
                prop.className (classes [ "seats-list"; (if photos then "has-photos" else "") ])
                prop.onMouseLeave (fun _ -> dispatch (PointSeat None))
                prop.children [
                    for name, sitting in shown do
                        let slug = sitting |> List.tryHead |> Option.map (fun seat -> seat.Slug) |> Option.defaultValue ""
                        Html.li [
                            prop.key name
                            prop.children [
                                Html.a [
                                    prop.className (classes [ "seat"; (if model.PointedSeat = Some name then "is-pointed" else "") ])
                                    yield! internalLink (sprintf "/%s/%s" id slug) [ id; slug ]
                                    prop.onMouseEnter (fun _ -> dispatch (PointSeat (Some name)))
                                    prop.children [
                                        Html.span [ prop.className "seat-name"; prop.text name ]
                                        for seat in sitting do
                                            Html.span [
                                                prop.key seat.Member
                                                prop.className "seat-member"
                                                prop.children [
                                                    if photos then avatar seat
                                                    swatch seat.Key
                                                    Html.span [
                                                        prop.className "seat-who"
                                                        prop.children [
                                                            Html.span [ prop.text seat.Member ]
                                                            Html.span [ prop.className "seat-party soft"; prop.text seat.Party ]
                                                            if seat.Kind <> "general" then
                                                                Html.span [ prop.className "tag"; prop.text (sinceTag seat) ] ] ]
                                                    Html.span [ prop.className "seat-margin soft"; prop.text (marginText seat) ] ] ]
                                    ] ]
                            ] ]
                ] ]
            if photos then
                Html.p [
                    prop.className "credit"
                    prop.text "Each photograph is credited on its member\u2019s page." ]
        ] ]

/// A parliament's electorates on the map: who sits for each, and each a way in to its own page.
/// `selected` is the electorate the page is about, if it is about one: the map opens on it.
let private electorateMap
    (model: Model)
    (dispatch: Msg -> unit)
    (entry: GetIndex.Entry)
    (members: Map<string, GetJurisdiction.Seat list>)
    (layer: Layer.Layer)
    (selected: string option) =
    let multiMember = members |> Map.exists (fun _ sitting -> sitting.Length > 1)
    // A multi-member electorate has no one colour: it is drawn plain, with a dot to a member, in
    // the result's party order so that a party's dots sit together.
    let rank (key: string) =
        entry.Parties |> List.tryFindIndex (fun line -> line.Key = key) |> Option.defaultValue entry.Parties.Length
    let features =
        { Map.features layer with
            Class = fun name ->
                match members.TryFind name with
                | Some [ seat ] -> partyClass seat.Key
                | _ -> ""
            Dots = fun name ->
                if multiMember then
                    members.TryFind name
                    |> Option.defaultValue []
                    |> List.sortBy (fun seat -> rank seat.Key)
                    |> List.map (fun seat -> partyClass seat.Key)
                else []
            Tip = Some (seatCard members)
            OnSelect = Some (fun name ->
                match members.TryFind name with
                | Some (seat :: _) when selected <> Some name -> navigate [ entry.Id; seat.Slug ]
                | _ -> ())
            OnHover = Some (PointSeat >> dispatch)
            Selected = selected
            Highlighted = model.PointedSeat }
    // The electorate with its neighbours about it.
    let close =
        selected
        |> Option.bind (fun name -> Layer.tryFind name layer)
        |> Option.map (fun feature -> feature.Name, Map.framing 1.4 feature.Bounds)
    Map.view
        { Map.props (sprintf "%s: the %s seat by seat" entry.Name entry.Chamber) with
            Features = Some features
            Home = Some layer.Bounds
            HomeLabel = (if selected.IsSome then entry.Name else "Whole map")
            Start = close |> Option.map snd
            Places = (match close with | Some place -> [ place ] | None -> places entry)
            Zoomable = true }

/// The general elections the index holds for a parliament, each a way to the parliament as that
/// election left it.
let private electionPicker (entry: GetIndex.Entry) (elections: GetJurisdiction.ElectionRef list) =
    match elections with
    | [] | [ _ ] -> Html.none
    | latest :: _ ->
        Html.nav [
            prop.className "elections"
            prop.ariaLabel "General elections"
            prop.children [
                Html.span [ prop.className "elections-label soft"; prop.text "Elections" ]
                Html.ul [
                    for election in elections do
                        let year = yearPart election.Id
                        Html.li [
                            prop.key election.Id
                            prop.children [
                                if election.Id = entry.Election then
                                    Html.span [ prop.className "is-current"; prop.custom ("aria-current", "page"); prop.text year ]
                                elif election.Id = latest.Id then
                                    Html.a [ yield! internalLink ("/" + entry.Id) [ entry.Id ]; prop.title (longDate election.HeldOn); prop.text year ]
                                else
                                    Html.a [
                                        yield! internalLink (sprintf "/%s/%s" entry.Id year) [ entry.Id; year ]
                                        prop.title (longDate election.HeldOn)
                                        prop.text year ]
                            ] ]
                ]
            ] ]

let private detailView (model: Model) (dispatch: Msg -> unit) (response: GetJurisdiction.Response) =
    let entry = response.Entry
    // An election that is not the latest: its parliament has been dissolved since.
    let past = response.Elections |> List.tryHead |> Option.exists (fun latest -> latest.Id <> entry.Election)
    // List.groupBy keeps the order of first appearance: the electorates, alphabetically.
    let electorates = response.Seats |> List.groupBy (fun seat -> seat.Electorate)
    let members = Map.ofList electorates
    let multiMember = electorates |> List.exists (fun (_, sitting) -> sitting.Length > 1)
    let mapped = entry.Boundaries <> ""
    Html.div [
        prop.className "detail"
        prop.children [
            Html.a [
                prop.className "back"
                yield! internalLink "/" []
                prop.text "\u2190 All nine parliaments" ]
            Html.h1 entry.Name
            Html.p [
                prop.className "lede"
                prop.text (sprintf "%s \u00b7 election of %s" entry.Chamber (longDate entry.HeldOn)) ]
            electionPicker entry response.Elections
            Html.section [
                prop.className "result"
                prop.children [
                    Html.div [
                        prop.className "result-headline"
                        prop.children [
                            // Who formed government is not something a count says: it is here
                            // where it has been entered, and the seats alone where it has not.
                            if entry.Government <> "" then
                                Html.p [
                                    prop.className "headline"
                                    prop.children [
                                        swatch entry.GovernmentKey
                                        Html.text (sprintf "%s government" (governmentLabel entry)) ] ]
                                Html.p [
                                    prop.className "headline-sub"
                                    prop.text (
                                        [ (if entry.Head <> "" then entry.HeadTitle + " " + entry.Head else "")
                                          sprintf "%d of %d seats" (governmentSeats entry) entry.Seats ]
                                        |> List.filter (fun part -> part <> "")
                                        |> String.concat " \u00b7 ") ]
                            else
                                Html.p [ prop.className "headline"; prop.text (sprintf "%d seats" entry.Seats) ]
                            if entry.Summary <> "" then Html.p [ prop.className "summary"; prop.text entry.Summary ]
                            facts entry
                        ] ]
                    Html.div [
                        prop.className "result-numbers"
                        prop.children [ chamber entry; partyTable past entry ] ]
                ] ]
            if not response.Changes.IsEmpty then changesView entry.Id past response.Changes
            Html.section [
                prop.className "electorates"
                prop.children [
                    Html.h2 (if multiMember then "Member by member" else "Seat by seat")
                    Html.p [
                        prop.className "lede"
                        prop.text (
                            if multiMember && mapped then
                                "Each electorate returns several members: a dot for each, in their party\u2019s colour. Pick an electorate for everyone who stood."
                            elif multiMember then
                                "Each electorate returned several members. Pick an electorate for everyone who stood."
                            elif mapped then
                                "Each seat is coloured by the party that won the last election held in it. The percentage is the winner\u2019s share after preferences, and against whom. Pick a seat for everyone who stood."
                            else
                                "Each seat with whoever won the last election held in it during this parliament. The percentage is the winner\u2019s share after preferences, and against whom. Pick a seat for everyone who stood. The boundaries this election was fought on have not been drawn here, so there is no map.") ]
                    Html.div [
                        prop.className (if mapped then "electorates-body" else "electorates-body is-unmapped")
                        prop.children [
                            if mapped then
                                Html.div [
                                    prop.className "electorates-map"
                                    prop.children [
                                        match model.Layer with
                                        | Some (_, Loaded layer) ->
                                            electorateMap model dispatch entry members layer None
                                            legend (response.Seats |> List.map (fun seat -> seat.Key))
                                            Html.p [ prop.className "credit"; prop.text layer.Attribution ]
                                        | Some (_, Failed _) -> status "The map of these electorates could not be loaded. The results are in the list."
                                        | _ -> status "Loading the map\u2026"
                                    ] ]
                            seatList model dispatch entry.Id electorates
                        ] ]
                ] ]
        ] ]

// -- one electorate --

/// A horizontal bar for a share of the vote, `fraction` of the way across its cell.
let private bar (key: string) (fraction: float) =
    Html.span [
        prop.className ("bar " + partyClass key)
        prop.ariaHidden true
        prop.style [ style.width (length.percent (max 0.0 (min 1.0 fraction) * 100.0)) ] ]

let private electedTag (multiMember: bool) (candidate: GetElectorate.Candidate) =
    if candidate.Elected = 0 then Html.none
    else
        Html.span [
            prop.className "tag"
            prop.text (if multiMember then "Elected " + ordinal candidate.Elected else "Elected") ]

/// Everyone who stood, by first preferences. A single-member contest lists them by vote; a
/// multi-member one by party (the parties by their vote), with each party's total and its quotas.
let private firstPreferences (contest: GetElectorate.Contest) =
    let multiMember = contest.Seats > 1 || contest.Quota.IsSome
    let swings = contest.Candidates |> List.exists (fun candidate -> candidate.Swing <> "")
    // Bars are drawn against the largest share in the contest, so the field can be told apart.
    let scale = contest.Candidates |> List.map (fun candidate -> numberOf candidate.Share) |> List.fold max 1.0
    let row (indented: bool) (candidate: GetElectorate.Candidate) =
        Html.tr [
            prop.key candidate.Name
            prop.children [
                Html.th [
                    prop.scope "row"
                    prop.className (if indented then "cand is-member" else "cand")
                    prop.children [
                        swatch candidate.Key
                        Html.span [ prop.className "cand-name"; prop.text candidate.Name ]
                        electedTag multiMember candidate ] ]
                if not multiMember then Html.td [ prop.className "soft"; prop.text candidate.Party ]
                Html.td [ prop.className "num"; prop.text (thousands candidate.Votes) ]
                Html.td [ prop.className "num"; prop.text (fixedTo (numberOf candidate.Share) 1) ]
                Html.td [ prop.className "bar-cell"; prop.children [ bar candidate.Key (numberOf candidate.Share / scale) ] ]
                if swings then Html.td [ prop.className "num soft"; prop.text (swingText candidate.Swing) ]
            ] ]
    let head =
        Html.thead [
            Html.tr [
                Html.th [ prop.scope "col"; prop.text "Candidate" ]
                if not multiMember then Html.th [ prop.scope "col"; prop.text "Party" ]
                Html.th [ prop.scope "col"; prop.className "num"; prop.text "Votes" ]
                Html.th [ prop.scope "col"; prop.className "num"; prop.text "%" ]
                Html.th [ prop.scope "col"; prop.className "bar-cell"; prop.ariaHidden true ]
                if swings then Html.th [ prop.scope "col"; prop.className "num"; prop.text "Swing" ] ] ]
    let body =
        if not multiMember then
            contest.Candidates
            |> List.sortByDescending (fun candidate -> candidate.Votes)
            |> List.map (row false)
        else
            let total = contest.Candidates |> List.sumBy (fun candidate -> candidate.Votes) |> max 1
            contest.Candidates
            |> List.groupBy (fun candidate -> candidate.Party)
            |> List.map (fun (party, standing) -> party, standing, standing |> List.sumBy (fun candidate -> candidate.Votes))
            |> List.sortByDescending (fun (_, _, votes) -> votes)
            |> List.collect (fun (party, standing, votes) ->
                let key = standing |> List.tryHead |> Option.map (fun candidate -> candidate.Key) |> Option.defaultValue ""
                Html.tr [
                    prop.key ("party " + party)
                    prop.className "party-row"
                    prop.children [
                        Html.th [ prop.scope "row"; prop.className "cand"; prop.children [ swatch key; Html.span [ prop.text party ] ] ]
                        Html.td [ prop.className "num"; prop.text (thousands votes) ]
                        Html.td [ prop.className "num"; prop.text (fixedTo (float votes / float total * 100.0) 1) ]
                        Html.td [
                            prop.className "soft"
                            prop.text (
                                match contest.Quota with
                                | Some quota when quota > 0 -> fixedTo (float votes / float quota) 2 + " quotas"
                                | _ -> "") ]
                        if swings then Html.td [ prop.text "" ]
                    ] ]
                :: (standing |> List.sortByDescending (fun candidate -> candidate.Votes) |> List.map (row true)))
    Html.table [ prop.className "cands"; prop.children [ head; Html.tbody body ] ]

/// The count that decided a single-member contest: the two candidates left after preferences.
let private finalCount (contest: GetElectorate.Contest) =
    let last =
        contest.Candidates
        |> List.filter (fun candidate -> candidate.FinalVotes.IsSome)
        |> List.sortByDescending (fun candidate -> candidate.FinalVotes)
    match last with
    | [ _; _ ] ->
        Html.div [
            prop.className "final"
            prop.children [
                Html.h3 (
                    if contest.Kind = "countback" then "The last count of the recount"
                    elif contest.FinalCount = "tpp" then "After preferences \u00b7 two-party-preferred"
                    else "After preferences \u00b7 two-candidate-preferred")
                Html.table [
                    prop.className "cands"
                    prop.children [
                        Html.tbody [
                            for candidate in last do
                                Html.tr [
                                    prop.key candidate.Name
                                    prop.children [
                                        Html.th [
                                            prop.scope "row"
                                            prop.className "cand"
                                            prop.children [
                                                swatch candidate.Key
                                                Html.span [ prop.className "cand-name"; prop.text candidate.Name ]
                                                electedTag false candidate ] ]
                                        Html.td [ prop.className "soft"; prop.text candidate.Party ]
                                        Html.td [ prop.className "num"; prop.text (candidate.FinalVotes |> Option.map thousands |> Option.defaultValue "") ]
                                        Html.td [ prop.className "num"; prop.text (share candidate.FinalShare) ]
                                        // Against the whole count, with the half that wins it marked.
                                        Html.td [ prop.className "bar-cell has-half"; prop.children [ bar candidate.Key (numberOf candidate.FinalShare / 100.0) ] ]
                                    ] ]
                        ]
                    ] ]
            ] ]
    | _ -> Html.none

/// The votes behind a contest: formal, informal, turnout, the roll, the quota.
let private tallies (contest: GetElectorate.Contest) =
    let percent (part: int) (whole: int) = if whole > 0 then fixedTo (float part / float whole * 100.0) 1 + "%" else ""
    Html.dl [
        prop.className "tallies"
        prop.children [
            match contest.Formal with
            | Some formal -> Html.div [ Html.dt "Formal votes"; Html.dd (thousands formal) ]
            | None -> Html.none
            match contest.Informal, contest.Turnout with
            | Some informal, Some turnout ->
                Html.div [ Html.dt "Informal"; Html.dd (sprintf "%s (%s)" (thousands informal) (percent informal turnout)) ]
            | Some informal, None -> Html.div [ Html.dt "Informal"; Html.dd (thousands informal) ]
            | _ -> Html.none
            match contest.Turnout, contest.Enrolled with
            | Some turnout, Some enrolled ->
                Html.div [ Html.dt "Turnout"; Html.dd (sprintf "%s (%s of %s enrolled)" (thousands turnout) (percent turnout enrolled) (thousands enrolled)) ]
            | Some turnout, None -> Html.div [ Html.dt "Votes cast"; Html.dd (thousands turnout) ]
            | None, Some enrolled -> Html.div [ Html.dt "Enrolled"; Html.dd (thousands enrolled) ]
            | None, None -> Html.none
            match contest.Quota with
            | Some quota -> Html.div [ Html.dt "Quota"; Html.dd (thousands quota) ]
            | None -> Html.none
            Html.div [ Html.dt "Candidates"; Html.dd (string contest.Candidates.Length) ]
            if contest.SourceUrl <> "" then Html.div [ Html.dt "Source"; Html.dd [ sourceLink contest.SourceUrl ] ]
        ] ]

/// The electorates that share a border with this one, each a way across to its page.
let private neighboursView
    (entry: GetIndex.Entry)
    (members: Map<string, GetJurisdiction.Seat list>)
    (layer: Layer.Layer)
    (name: string) =
    let beside =
        Layer.neighbours name layer
        |> List.choose (fun other -> members.TryFind other |> Option.map (fun sitting -> other, sitting))
    if beside.IsEmpty then Html.none
    else
        Html.div [
            prop.className "beside"
            prop.children [
                Html.h3 "Borders"
                Html.ul [
                    for other, sitting in beside do
                        let slug = sitting |> List.tryHead |> Option.map (fun seat -> seat.Slug) |> Option.defaultValue ""
                        Html.li [
                            prop.key other
                            prop.children [
                                Html.a [
                                    yield! internalLink (sprintf "/%s/%s" entry.Id slug) [ entry.Id; slug ]
                                    prop.children [
                                        // One member: their party's colour. Several: the name alone.
                                        match sitting with
                                        | [ seat ] -> swatch seat.Key
                                        | _ -> Html.none
                                        Html.span [ prop.text other ] ] ] ] ]
                ]
            ] ]

/// A contest's results: what happened in a line, everyone who stood, the count after preferences
/// and the tallies.
let private contestBody (contest: GetElectorate.Contest) =
    let multiMember = contest.Seats > 1 || contest.Quota.IsSome
    React.fragment [
            let line =
                [ contest.Cause
                  contest.Outcome
                  (if contest.Swing <> "" then "swing " + swingText contest.Swing else "") ]
                |> List.filter (fun part -> part <> "")
            if not line.IsEmpty then Html.p [ prop.className "lede"; prop.text (String.concat " \u00b7 " line) ]
            Html.div [
                prop.className "contest-body"
                prop.children [
                    Html.div [
                        prop.className "contest-counts"
                        prop.children [
                            Html.h3 (if contest.Kind = "countback" then "The recount" else "First preferences")
                            if contest.Kind = "countback" then
                                Html.p [
                                    prop.className "contest-note soft"
                                    prop.text (
                                        sprintf "A vacancy here is filled by recounting the ballot papers that elected %s among the candidates who stood again. The votes are each one’s share of those papers when the recount began."
                                            (if contest.Replaces <> "" then contest.Replaces else "the departing member")) ]
                            firstPreferences contest
                            if not multiMember then finalCount contest
                        ] ]
                    tallies contest
                ] ]
        ]

let private contestView (contest: GetElectorate.Contest) =
    Html.section [
        prop.key (string contest.HeldOn + contest.Kind + contest.Replaces)
        prop.className "contest"
        prop.children [
            Html.h2 (sprintf "%s \u00b7 %s" (kindName contest.Kind) (longDate contest.HeldOn))
            contestBody contest
        ] ]

/// An election of an earlier parliament, folded to a line: when, who won, by how much. Opened, it
/// is the whole result.
let private earlierView (contest: GetElectorate.Contest) =
    let won = contest.Candidates |> List.filter (fun candidate -> candidate.Elected > 0) |> List.sortBy (fun candidate -> candidate.Elected)
    let last = contest.Candidates |> List.filter (fun candidate -> candidate.FinalVotes.IsSome)
    let by =
        match won, last with
        | [ winner ], [ _; _ ] ->
            let other = last |> List.filter (fun candidate -> candidate.Name <> winner.Name)
            match other with
            | [ loser ] when winner.FinalShare <> "" -> sprintf "%s%% v %s" (share winner.FinalShare) loser.Party
            | _ -> ""
        | [ winner ], _ -> sprintf "%s%% of first preferences" (fixedTo (numberOf winner.Share) 1)
        | _ -> ""
    Html.details [
        prop.key (string contest.HeldOn + contest.Kind + contest.Replaces)
        prop.className "earlier-contest"
        prop.children [
            Html.summary [
                Html.span [ prop.className "earlier-when"; prop.text (sprintf "%s \u00b7 %s" (kindName contest.Kind) (longDate contest.HeldOn)) ]
                Html.span [
                    prop.className "earlier-who"
                    prop.children [
                        for winner in won do
                            Html.span [
                                prop.key winner.Name
                                prop.className "earlier-member"
                                prop.children [
                                    swatch winner.Key
                                    Html.span [ prop.text winner.Name ]
                                    Html.span [ prop.className "soft"; prop.text winner.Party ] ] ] ] ]
                Html.span [ prop.className "earlier-by soft"; prop.text by ]
            ]
            contestBody contest
        ] ]

let private electorateView
    (model: Model)
    (dispatch: Msg -> unit)
    (detail: GetJurisdiction.Response)
    (response: GetElectorate.Response) =
    let entry = detail.Entry
    let members = detail.Seats |> List.groupBy (fun seat -> seat.Electorate) |> Map.ofList
    let sitting = detail.Seats |> List.filter (fun seat -> seat.Slug = response.Slug)
    // Only of the members this page shows sitting: `detail` may be an earlier parliament's.
    let photographs =
        response.Photographs
        |> List.filter (fun photo -> sitting |> List.exists (fun seat -> seat.Member = photo.Member && seat.Photo <> ""))
    // The elections of the latest parliament it was contested in are shown whole; the rest fold.
    let current, earlier =
        match response.Contests with
        | latest :: _ -> response.Contests |> List.partition (fun contest -> contest.Election = latest.Election)
        | [] -> [], []
    let layer =
        match model.Layer with
        | Some (_, Loaded layer) -> Some layer
        | _ -> None
    // A federal division is in a state: the layer says which.
    let within =
        layer
        |> Option.bind (Layer.tryFind response.Electorate)
        |> Option.bind (fun feature -> Region.ofCode feature.Group)
        |> Option.map Region.name
        |> Option.filter (fun state -> state <> entry.Name)
    Html.div [
        prop.className "detail"
        prop.children [
            Html.a [
                prop.className "back"
                yield! internalLink ("/" + entry.Id) [ entry.Id ]
                prop.text ("\u2190 " + entry.Name) ]
            Html.h1 response.Electorate
            Html.p [
                prop.className "lede"
                prop.text (
                    [ Some entry.Chamber; Some entry.Name; within ]
                    |> List.choose id
                    |> String.concat " \u00b7 ") ]
            Html.section [
                prop.className "result"
                prop.children [
                    Html.div [
                        prop.className "result-headline"
                        prop.children [
                            match sitting with
                            | [ seat ] ->
                                Html.div [
                                    prop.className "member"
                                    prop.children [
                                        match photographs with
                                        | photo :: _ -> portrait photo
                                        | [] -> Html.none
                                        Html.div [
                                            Html.p [ prop.className "headline"; prop.children [ swatch seat.Key; Html.text seat.Member ] ]
                                            Html.p [
                                                prop.className "headline-sub"
                                                prop.text (
                                                    if seat.Kind = "general" then
                                                        sprintf "%s \u00b7 elected at the general election of %s" seat.Party (longDate seat.ElectedOn)
                                                    else
                                                        sprintf "%s \u00b7 elected at the %s of %s" seat.Party (kindName(seat.Kind).ToLowerInvariant ()) (longDate seat.ElectedOn)) ] ] ] ]
                                Html.dl [
                                    prop.className "facts"
                                    prop.children [
                                        if seat.Margin <> "" then
                                            Html.div [ Html.dt "After preferences"; Html.dd (marginText seat) ]
                                        match response.Contests with
                                        | latest :: _ ->
                                            if latest.Outcome <> "" then Html.div [ Html.dt "Result"; Html.dd latest.Outcome ]
                                            if latest.Swing <> "" then Html.div [ Html.dt "Swing"; Html.dd (swingText latest.Swing) ]
                                        | [] -> Html.none
                                        if current.Length > 1 then
                                            Html.div [
                                                Html.dt "Elections this parliament"
                                                Html.dd (
                                                    current
                                                    |> List.map (fun contest -> sprintf "%s %d" (kindName(contest.Kind).ToLowerInvariant ()) (yearOf contest.HeldOn))
                                                    |> String.concat ", ") ]
                                    ] ]
                                if not photographs.IsEmpty then photoCredits photographs
                            | [] ->
                                // An electorate of an earlier parliament that the latest election was not held in.
                                Html.p [ prop.className "headline"; prop.text "Not an electorate now" ]
                                match response.Contests with
                                | latest :: _ ->
                                    Html.p [
                                        prop.className "headline-sub"
                                        prop.text (sprintf "Last contested at the %s of %s" (kindName(latest.Kind).ToLowerInvariant ()) (longDate latest.HeldOn)) ]
                                | [] -> Html.none
                            | _ ->
                                Html.p [ prop.className "headline"; prop.text (sprintf "%d members" sitting.Length) ]
                                Html.ul [
                                    prop.className "sitting"
                                    prop.children [
                                        for seat in sitting do
                                            Html.li [
                                                prop.key seat.Member
                                                prop.children [
                                                    if pictured sitting then avatar seat
                                                    swatch seat.Key
                                                    Html.span [ prop.text seat.Member ]
                                                    Html.span [ prop.className "soft"; prop.text seat.Party ]
                                                    if seat.Kind <> "general" then Html.span [ prop.className "tag"; prop.text (sinceTag seat) ] ] ]
                                    ] ]
                                if not photographs.IsEmpty then photoCredits photographs
                            match layer with
                            | Some layer -> neighboursView entry members layer response.Electorate
                            | None -> Html.none
                        ] ]
                    // The map is of the latest election's boundaries: an electorate not among them is not on it.
                    if not sitting.IsEmpty then
                        Html.div [
                            prop.className "electorate-map"
                            prop.children [
                                match model.Layer with
                                | Some (_, Loaded layer) ->
                                    electorateMap model dispatch entry members layer (Some response.Electorate)
                                    legend (detail.Seats |> List.map (fun seat -> seat.Key))
                                    Html.p [ prop.className "credit"; prop.text layer.Attribution ]
                                | Some (_, Failed _) -> status "The map of this electorate could not be loaded."
                                | _ -> status "Loading the map\u2026"
                            ] ]
                ] ]
            yield! current |> List.map contestView
            if not earlier.IsEmpty then
                Html.section [
                    prop.className "earlier"
                    prop.children [
                        Html.h2 "Earlier elections"
                        Html.p [
                            prop.className "lede"
                            prop.text "Every earlier election the index holds for an electorate of this name. Boundaries move between elections, so one year\u2019s result is not always like for like with another\u2019s." ]
                        yield! earlier |> List.map earlierView
                    ] ]
        ] ]

let private notFound (text: string) (href: string) (segments: string list) (label: string) =
    Html.div [
        prop.className "detail"
        prop.children [
            status text
            Html.a [ prop.className "back"; yield! internalLink href segments; prop.text label ] ] ]

let private mainView (model: Model) (dispatch: Msg -> unit) =
    match model.Route, model.Detail, model.Electorate with
    | [], _, _ -> homeView model dispatch
    | id :: year :: _, Some (_, Failed _), _ when isElection year ->
        notFound "The index does not hold an election of that year for this parliament." ("/" + id) [ id ] "\u2190 Its latest election"
    | _, Some (_, Failed _), _ ->
        notFound "There is no parliament at this address." "/" [] "\u2190 All nine parliaments"
    | [ _ ], Some (_, Loaded response), _ -> detailView model dispatch response
    | _ :: year :: _, Some (_, Loaded response), _ when isElection year -> detailView model dispatch response
    | id :: _ :: _, _, Some (_, Failed _) ->
        notFound "There is no electorate at this address." ("/" + id) [ id ] "\u2190 Its parliament"
    | _ :: _ :: _, Some (_, Loaded detail), Some (_, Loaded response) -> electorateView model dispatch detail response
    | _ -> status "Loading\u2026"

let view (model: Model) (dispatch: Msg -> unit) =
    React.router [
        router.pathMode
        router.onUrlChanged (routeOf >> UrlChanged >> dispatch)
        router.children [
            Html.div [
                prop.className "app"
                prop.children [ header; Html.main [ mainView model dispatch ] ] ]
        ]
    ]

open Elmish.React

Program.mkProgram init update view
|> Program.withReactSynchronous "app"
|> Program.run
