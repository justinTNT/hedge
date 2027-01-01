module AusMap.Client.Map

// The map of Australia. The host says what things mean (a class name for a fill, a title, where a
// click goes, what is picked out) and the module draws the country and looks after the looking:
// which part is in view, zooming, panning, and what the pointer is over.
//
// It draws one of two things. With no layer, the states and territories. With a layer
// (Props.Features), that layer's features instead: a parliament's electorates, say.
//
// Shapes are SVG, so they scale with the box. Names, dots and markers are HTML laid over them at
// percentage positions, so type keeps a readable size at any width and any zoom.

open System
open Fable.Core
open Fable.Core.JsInterop
open Browser.Types
open Feliz
open AusMap
open AusMap.Projection

/// A point the host puts on the map: a dot with the place's name beside it.
type Marker =
    { Place: Place
      /// Extra class names for the marker: the host's styling hook.
      ClassName: string }

/// A layer drawn in place of the states, and what the host says about its features. A feature is
/// known by its name.
type Features =
    { Layer: Layer.Layer
      /// Extra class names for a feature's shape and its name: the host's styling hook. The
      /// stylesheet reads `--ausmap-fill` and `--ausmap-label` from them.
      Class: string -> string
      /// Dots set under a feature's name, one per class name: an electorate's several members, say.
      /// A feature with dots is always named, however small it is drawn.
      Dots: string -> string list
      /// What to show beside the pointer while it is over a feature.
      Tip: (string -> ReactElement) option
      /// A feature was clicked or tapped.
      OnSelect: (string -> unit) option
      /// The pointer entered a feature (Some) or left it (None).
      OnHover: (string option -> unit) option
      /// The feature picked out: ringed in ink, and brought into view if it is out of it or too
      /// small to see.
      Selected: string option
      /// A feature the host is pointing at from elsewhere (a list row under the pointer): ringed lightly.
      Highlighted: string option }

type Props =
    { /// The map's accessible name.
      Title: string
      /// Extra class names for a region's shape, name and callout: the host's styling hook. The
      /// stylesheet reads `--ausmap-fill` and `--ausmap-label` from them.
      RegionClass: Region -> string
      /// A region's accessible name and pointer tooltip.
      RegionTitle: Region -> string
      /// Where a region links to. With `OnSelect` too, an unmodified click calls that instead of
      /// following the link, and the link still works for a new tab or a copied address.
      RegionHref: (Region -> string) option
      /// A region was clicked, or activated from the keyboard. With neither this nor `RegionHref`
      /// the regions are a picture.
      OnSelect: (Region -> unit) option
      /// The pointer or keyboard focus entered a region (Some) or left it (None).
      OnHover: (Region option -> unit) option
      /// The region picked out: ringed in ink.
      Selected: Region option
      /// A region the host is pointing at from elsewhere: ringed lightly.
      Highlighted: Region option
      /// The whole country picked out: the national outline is drawn in ink.
      NationSelected: bool
      Markers: Marker list
      /// A layer to draw in place of the states and territories.
      Features: Features option
      /// The part of the country the map opens on and zooms back out to: None is all of it.
      Home: Bounds option
      /// What the button that returns to `Home` says.
      HomeLabel: string
      /// The view the map opens on, where that is not `Home`: one feature and its neighbours, say.
      /// The map goes to it again whenever it changes.
      Start: Bounds option
      /// Named views offered as buttons beside it: a city, say (see `around`).
      Places: (string * Bounds) list
      /// Whether the reader can zoom and pan. The buttons, a drag, a double click, and a pinch or
      /// ctrl-scroll all do it; a plain scroll is left to the page.
      Zoomable: bool }

/// A map that only draws the country; a host overrides the fields it needs.
let props (title: string) : Props =
    { Title = title
      RegionClass = fun _ -> ""
      RegionTitle = Region.name
      RegionHref = None
      OnSelect = None
      OnHover = None
      Selected = None
      Highlighted = None
      NationSelected = false
      Markers = []
      Features = None
      Home = None
      HomeLabel = "All of Australia"
      Start = None
      Places = []
      Zoomable = false }

/// A layer drawn plainly; a host overrides the fields it needs.
let features (layer: Layer.Layer) : Features =
    { Layer = layer
      Class = fun _ -> ""
      Dots = fun _ -> []
      Tip = None
      OnSelect = None
      OnHover = None
      Selected = None
      Highlighted = None }

let private frame = Geometry.frame
let private aspect = frame.Width / frame.Height

/// A view that holds some bounds (a feature's, say) with room around them, as a fraction of their
/// size, in the map's own proportions: a `Start`, or one of the `Places`.
let framing (margin: float) (bounds: Bounds) : Bounds = Bounds.fit aspect margin bounds

/// The square of ground `kilometres` across about a place: a view for `Props.Places`.
let around (place: Place) (kilometres: float) : Bounds =
    Bounds.around frame (place.Lon, place.Lat) kilometres

/// The closest view, in view units across: 36 km. Closer than that the simplified boundaries show
/// their corners.
let private closest = 8.0

let inline private attr (name: string) (value: obj) : ISvgAttribute = unbox (name, value)

let private classes (names: string list) =
    names |> List.filter (fun name -> name <> "") |> String.concat " "

let private slug (region: Region) = (Region.code region).ToLowerInvariant ()

/// A region too small to carry its own name gets a callout: the name sits out here, in open sea,
/// tied back to the region by a leader line. View units.
let private callout (region: Region) : (float * float) option =
    match region with
    | ACT -> Some (866.0, 694.0)
    | _ -> None

/// An unmodified primary click: anything else (new tab, new window) is the link's own business.
let private isPlainClick (e: MouseEvent) =
    e.button = 0.0 && not e.ctrlKey && not e.metaKey && not e.shiftKey && not e.altKey

[<Emit("($1 && $1.closest && $1.closest('[' + $0 + ']')) ? $1.closest('[' + $0 + ']').getAttribute($0) : null")>]
let private nearestAttribute (name: string) (target: obj) : string = jsNative

/// The value of an attribute on the element an event came from, or on the nearest thing around it.
let private nearest (name: string) (target: obj) : string option =
    match nearestAttribute name target with
    | null -> None
    | value -> Some value

[<Emit("new ResizeObserver($0)")>]
let private resizeObserver (changed: unit -> unit) : obj = jsNative

let private disposable (dispose: unit -> unit) : IDisposable =
    { new IDisposable with member _.Dispose () = dispose () }

let private near (a: Bounds) (b: Bounds) =
    abs (a.West - b.West) < 0.01 && abs (a.North - b.North) < 0.01 && abs (a.East - b.East) < 0.01

/// A view kept in bounds: the map's shape, no closer than `closest`, and inside the widest view.
let private within (widest: Bounds) (view: Bounds) : Bounds =
    let width = Bounds.width view |> max closest
    if width >= Bounds.width widest then widest
    else
        let height = width / aspect
        let x, y = Bounds.centre view
        let x = x |> max (widest.West + width / 2.0) |> min (widest.East - width / 2.0)
        let y = y |> max (widest.North + height / 2.0) |> min (widest.South - height / 2.0)
        Bounds.about (x, y) width height

/// A view `factor` times closer, with the point (x, y) staying where it is on screen.
let private zoomed (factor: float) (x: float, y: float) (view: Bounds) : Bounds =
    let west = x - (x - view.West) / factor
    let north = y - (y - view.North) / factor
    { West = west; North = north
      East = west + Bounds.width view / factor; South = north + Bounds.height view / factor }

let private moved (dx: float) (dy: float) (view: Bounds) : Bounds =
    { West = view.West + dx; East = view.East + dx; North = view.North + dy; South = view.South + dy }

/// A drag in progress: where the pointer went down, and the view it went down on.
type private Drag =
    { X: float
      Y: float
      From: Bounds
      mutable Moved: bool }

let private regionElement (props: Props) (region: Region) : ReactElement =
    let shapes =
        [ Svg.title (props.RegionTitle region)
          Svg.path [ svg.className "ausmap-shape"; svg.d (Geometry.path region) ]
          // A region small enough to need a callout is a small target too: widen it.
          match callout region with
          | Some _ ->
              let x, y = Geometry.labelPoint region
              Svg.circle [ svg.className "ausmap-hit"; svg.cx x; svg.cy y; svg.r 16.0 ]
          | None -> Html.none ]
    let common =
        [ attr "key" (slug region)
          attr "data-region" (Region.code region)
          svg.className (classes [ "ausmap-region"; "ausmap-region-" + slug region; props.RegionClass region ]) ]
    match props.RegionHref, props.OnSelect with
    | Some href, _ -> Interop.createSvgElement "a" (common @ [ svg.href (href region); svg.children shapes ])
    | None, Some _ -> Svg.g (common @ [ attr "role" "button"; svg.tabIndex 0; svg.children shapes ])
    | None, None -> Svg.g (common @ [ svg.children shapes ])

/// A boundary again, in ink, over everything: a neighbour drawn later would otherwise cover half
/// of a stroke on the shape itself.
let private ring (kind: string) (path: string) : ReactElement =
    Svg.path [ attr "key" kind; svg.className ("ausmap-ring " + kind); svg.d path ]

let private leader (region: Region) : ReactElement =
    match callout region with
    | Some (x2, y2) ->
        let x1, y1 = Geometry.labelPoint region
        Svg.line [
            attr "key" ("leader-" + slug region)
            svg.className "ausmap-leader"
            svg.x1 x1; svg.y1 y1; svg.x2 x2; svg.y2 y2 ]
    | None -> Html.none

[<ReactComponent>]
let private Canvas (props: Props) (widest: Bounds) =
    let start = props.Start |> Option.map (within widest) |> Option.defaultValue widest
    let shown, setShown = React.useState start
    // The canvas's width on screen, in pixels: 0 until it has been measured.
    let width, setWidth = React.useState 0.0
    let tip, setTip = React.useState<(string * float * float) option> None
    let canvas = React.useElementRef ()
    // What event handlers read: the view and its limit as they are now, not as they were when the
    // handler was made.
    let live = React.useRef shown
    let limit = React.useRef widest
    let drag = React.useRef<Drag option> None
    // A drag ends in a click on whatever is under the pointer: this says to ignore it.
    let swallow = React.useRef false
    let over = React.useRef<string option> None
    // The feature last picked on the map itself, as opposed to one the host selected from elsewhere.
    let picked = React.useRef<string option> None
    live.current <- shown
    limit.current <- widest

    let go (view: Bounds) =
        let view = within limit.current view
        live.current <- view
        setShown view

    // A new home (another layer, another state) or a new start begins from its own opening view.
    React.useEffect (
        (fun () -> go start),
        [| box widest.West; box widest.North; box widest.East; box widest.South
           box start.West; box start.North; box start.East; box start.South |])

    React.useEffect ((fun () ->
        match canvas.current with
        | Some element ->
            let measure () = setWidth element.clientWidth
            measure ()
            let observer = resizeObserver measure
            observer?observe (element) |> ignore
            disposable (fun () -> observer?disconnect () |> ignore)
        | None -> disposable ignore), [||])

    /// Screen coordinates as a point on the map.
    let toMap (clientX: float) (clientY: float) : (float * float) option =
        canvas.current
        |> Option.map (fun element ->
            let rect = element.getBoundingClientRect ()
            let view = live.current
            view.West + (clientX - rect.left) / rect.width * Bounds.width view,
            view.North + (clientY - rect.top) / rect.height * Bounds.height view)

    // The page's own scroll is left alone: only a pinch on a trackpad (which arrives as a wheel
    // event with ctrl held) or a ctrl/cmd-scroll zooms. React listens for wheel passively, so this
    // one is attached by hand.
    React.useEffect ((fun () ->
        match canvas.current with
        | Some element when props.Zoomable ->
            let onWheel (e: Event) =
                if (e?ctrlKey : bool) || (e?metaKey : bool) then
                    e.preventDefault ()
                    match toMap (e?clientX) (e?clientY) with
                    | Some point -> go (zoomed (exp (-(e?deltaY : float) * 0.01)) point live.current)
                    | None -> ()
            element?addEventListener ("wheel", onWheel, createObj [ "passive" ==> false ]) |> ignore
            disposable (fun () -> element?removeEventListener ("wheel", onWheel) |> ignore)
        | _ -> disposable ignore), [| box props.Zoomable |])

    let selected =
        props.Features
        |> Option.bind (fun f -> f.Selected |> Option.bind (fun name -> Layer.tryFind name f.Layer))

    // A feature picked from a list may be off the map, or a speck on it: go to it. One picked on
    // the map is under the pointer already, and a map that moved on a click would take it away.
    React.useEffect ((fun () ->
        match selected with
        | Some feature when props.Zoomable && picked.current <> Some feature.Name ->
            let view = live.current
            let b = feature.Bounds
            let apart = b.East < view.West || b.West > view.East || b.South < view.North || b.North > view.South
            // A speck: under a twentieth of the way across. Judged against the view, not the
            // screen, so that it can be judged before the canvas has been measured.
            if apart || Bounds.width b < Bounds.width view / 20.0 then go (Bounds.fit aspect 2.5 b)
        | _ -> ()),
        [| box (props.Features |> Option.map (fun f -> f.Layer.Id) |> Option.defaultValue "")
           box (selected |> Option.map (fun feature -> feature.Name) |> Option.defaultValue "") |])

    /// What the pointer is over: a feature's name, or a region's code.
    let keyAt (target: obj) : string option =
        match props.Features with
        | Some _ -> nearest "data-name" target
        | None -> nearest "data-region" target

    let hover (key: string option) =
        if over.current <> key then
            over.current <- key
            match props.Features with
            | Some f -> f.OnHover |> Option.iter (fun tell -> tell key)
            | None -> props.OnHover |> Option.iter (fun tell -> tell (key |> Option.bind Region.ofCode))

    let onDown (e: PointerEvent) =
        swallow.current <- false
        // A drag pans, and at the widest view there is nowhere to pan to.
        if props.Zoomable && e.button = 0.0 && not (near live.current limit.current) then
            drag.current <- Some { X = e.clientX; Y = e.clientY; From = live.current; Moved = false }

    let onMove (e: PointerEvent) =
        match drag.current, canvas.current with
        | Some d, Some element ->
            let dx = e.clientX - d.X
            let dy = e.clientY - d.Y
            if not d.Moved && abs dx + abs dy > 4.0 then
                d.Moved <- true
                swallow.current <- true
                hover None
                setTip None
                // Only now: a pointer captured from the start would take the click away from the
                // shape it landed on.
                element?setPointerCapture (e?pointerId) |> ignore
            if d.Moved && element.clientWidth > 0.0 then
                let unit = Bounds.width d.From / element.clientWidth
                go (moved (-dx * unit) (-dy * unit) d.From)
        | _ ->
            // A finger has no hover: a tap selects, and the host shows the rest.
            if (e?pointerType : string) = "mouse" then
                let key = keyAt e.target
                hover key
                match key, props.Features |> Option.bind (fun f -> f.Tip), canvas.current with
                | Some name, Some _, Some element ->
                    let rect = element.getBoundingClientRect ()
                    setTip (Some (name, e.clientX - rect.left, e.clientY - rect.top))
                | _ -> if tip.IsSome then setTip None

    let onUp (_: PointerEvent) = drag.current <- None

    let onLeave (_: PointerEvent) =
        hover None
        if tip.IsSome then setTip None

    let onClick (e: MouseEvent) =
        if swallow.current then e.preventDefault ()
        else
            match props.Features with
            | Some f ->
                match nearest "data-name" e.target, f.OnSelect with
                | Some name, Some select ->
                    picked.current <- Some name
                    select name
                | _ -> ()
            | None ->
                match nearest "data-region" e.target |> Option.bind Region.ofCode, props.OnSelect with
                | Some region, Some select when isPlainClick e ->
                    e.preventDefault ()
                    select region
                | _ -> ()

    let onDoubleClick (e: MouseEvent) =
        if props.Zoomable then
            toMap e.clientX e.clientY |> Option.iter (fun point -> go (zoomed 2.0 point live.current))

    // A region that is a button, not a link, answers the keyboard here.
    let onKeyDown (e: KeyboardEvent) =
        match props.RegionHref, props.OnSelect, nearest "data-region" e.target |> Option.bind Region.ofCode with
        | None, Some select, Some region when e.key = "Enter" || e.key = " " ->
            e.preventDefault ()
            select region
        | _ -> ()

    /// Pixels to a view unit.
    let pixels = if width > 0.0 then width / Bounds.width shown else 0.0

    /// View units as a position in the HTML laid over the shapes.
    let at (x: float, y: float) =
        [ style.left (length.percent ((x - shown.West) / Bounds.width shown * 100.0))
          style.top (length.percent ((y - shown.North) / Bounds.height shown * 100.0)) ]

    let inView (x: float, y: float) =
        x > shown.West && x < shown.East && y > shown.North && y < shown.South

    /// A region's name: on the region itself, or out at its callout. The callout repeats the
    /// region's link for the pointer (a comfortable target for a territory a few pixels wide) and is
    /// kept out of the keyboard and screen-reader order, where the region itself already stands.
    let regionLabel (region: Region) : ReactElement =
        let name = Region.abbreviation region
        match callout region with
        | None ->
            Html.span [
                prop.key (slug region)
                prop.className (classes [ "ausmap-label"; "ausmap-label-" + slug region; props.RegionClass region ])
                prop.style (at (Geometry.labelPoint region))
                prop.text name ]
        | Some anchor ->
            let common =
                [ prop.key (slug region)
                  prop.className (classes [ "ausmap-callout"; "ausmap-callout-" + slug region; props.RegionClass region ])
                  prop.custom ("data-region", Region.code region)
                  prop.style (at anchor)
                  prop.tabIndex -1
                  prop.ariaHidden true
                  prop.title (props.RegionTitle region)
                  prop.text name ]
            match props.RegionHref, props.OnSelect with
            | Some href, _ -> Html.a (common @ [ prop.href (href region) ])
            | None, Some _ -> Html.button (common @ [ prop.type'.button ])
            | None, None -> Html.span common

    /// The features' names: each where there is room for it inside its feature, with its dots
    /// beneath. A name that would run off the edge of the map is left out rather than cut. A name
    /// with dots is shown however small its feature, so two of them can meet where features are
    /// small: those are nudged apart, the shorter way, until they clear.
    let featureLabels (f: Features) : ReactElement list =
        // Each label as its feature, its dots and its box in pixels: centre x, centre y, width, height.
        let labels =
            f.Layer.Features
            |> List.choose (fun feature ->
                let dots = f.Dots feature.Name
                let long = float feature.Name.Length * 6.6 + 4.0
                let x = (fst feature.Label - shown.West) * pixels
                let y = (snd feature.Label - shown.North) * pixels
                let fits = feature.Room * 2.0 * pixels >= long
                let tall = if dots.IsEmpty then 14.0 else 32.0
                let whole =
                    x - long / 2.0 >= 0.0 && x + long / 2.0 <= width
                    && y - tall / 2.0 >= 0.0 && y + tall / 2.0 <= width / aspect
                if pixels = 0.0 || not (inView feature.Label) || not whole || (dots.IsEmpty && not fits) then None
                else Some (feature, dots, [| x; y; max long (float dots.Length * 13.0); tall |]))
        let dotted = labels |> List.filter (fun (_, dots, _) -> not dots.IsEmpty) |> List.map (fun (_, _, box) -> box) |> List.toArray
        for _ in 1 .. 6 do
            for i in 0 .. dotted.Length - 1 do
                for j in i + 1 .. dotted.Length - 1 do
                    let a = dotted.[i]
                    let b = dotted.[j]
                    let overX = (a.[2] + b.[2]) / 2.0 + 4.0 - abs (a.[0] - b.[0])
                    let overY = (a.[3] + b.[3]) / 2.0 + 2.0 - abs (a.[1] - b.[1])
                    if overX > 0.0 && overY > 0.0 then
                        let axis, over = if overX <= overY then 0, overX else 1, overY
                        let away = if a.[axis] <= b.[axis] then -1.0 else 1.0
                        a.[axis] <- a.[axis] + away * over / 2.0
                        b.[axis] <- b.[axis] - away * over / 2.0
        labels
        |> List.map (fun (feature, dots, box) ->
            Html.span [
                prop.key feature.Name
                prop.className (classes [ "ausmap-label"; f.Class feature.Name ])
                prop.style [ style.left (length.px box.[0]); style.top (length.px box.[1]) ]
                prop.children [
                    Html.span [ prop.className "ausmap-label-name"; prop.text feature.Name ]
                    if not dots.IsEmpty then
                        Html.span [
                            prop.className "ausmap-dots"
                            prop.children (dots |> List.mapi (fun i dot ->
                                Html.span [ prop.key i; prop.className (classes [ "ausmap-dot"; dot ]) ])) ]
                ] ])

    let marker (marker: Marker) : ReactElement =
        let x, y = Projection.project frame (marker.Place.Lon, marker.Place.Lat)
        if not (inView (x, y)) then Html.none
        else
            Html.span [
                prop.key marker.Place.Name
                // A name beside a dot near the east edge would run off the map: flip it to the west side.
                prop.className (classes [
                    "ausmap-marker"
                    (if x > shown.West + Bounds.width shown * 0.8 then "is-west" else "")
                    marker.ClassName ])
                prop.style (at (x, y))
                prop.children [
                    Html.span [ prop.className "ausmap-marker-dot" ]
                    Html.span [ prop.className "ausmap-marker-name"; prop.text marker.Place.Name ] ] ]

    let placeButton (name: string) (target: Bounds) : ReactElement =
        let current = near shown target
        Html.button [
            prop.key name
            prop.type'.button
            prop.className (classes [ "ausmap-place"; (if current then "is-current" else "") ])
            prop.ariaPressed current
            prop.onClick (fun _ -> go target)
            prop.text name ]

    let bar =
        if not props.Zoomable then Html.none
        else
            Html.div [
                prop.className "ausmap-bar"
                prop.children [
                    Html.div [
                        prop.className "ausmap-places"
                        prop.children [
                            placeButton props.HomeLabel widest
                            for name, place in props.Places do
                                placeButton name (within widest (Bounds.fit aspect 0.0 place))
                        ] ]
                    Html.div [
                        prop.className "ausmap-zoom"
                        prop.children [
                            Html.button [
                                prop.type'.button
                                prop.className "ausmap-step"
                                prop.ariaLabel "Zoom out"
                                prop.disabled (near shown widest)
                                prop.onClick (fun _ -> go (zoomed 0.5 (Bounds.centre shown) shown))
                                prop.text "\u2212" ]
                            Html.button [
                                prop.type'.button
                                prop.className "ausmap-step"
                                prop.ariaLabel "Zoom in"
                                prop.disabled (Bounds.width shown <= closest + 0.01)
                                prop.onClick (fun _ -> go (zoomed 2.0 (Bounds.centre shown) shown))
                                prop.text "+" ] ] ]
                ] ]

    let shapes : ReactElement list =
        match props.Features with
        | Some f ->
            let outlined (kind: string) (name: string option) =
                match name |> Option.bind (fun name -> Layer.tryFind name f.Layer) with
                | Some feature -> ring kind feature.Path
                | None -> Html.none
            [ Svg.g [
                attr "key" "layer"
                svg.className "ausmap-layer"
                attr "transform" f.Layer.Transform
                svg.children [
                    for feature in f.Layer.Features do
                        Svg.path [
                            attr "key" feature.Name
                            attr "data-name" feature.Name
                            svg.className (classes [ "ausmap-feature"; f.Class feature.Name ])
                            svg.d feature.Path ]
                ] ]
              Svg.g [
                attr "key" "rings"
                attr "transform" f.Layer.Transform
                svg.children [
                    (if f.Highlighted <> f.Selected then outlined "is-highlighted" f.Highlighted else Html.none)
                    outlined "is-selected" f.Selected
                ] ] ]
        | None ->
            [ Svg.g [
                attr "key" "regions"
                svg.className "ausmap-regions"
                svg.children (Region.all |> List.map (regionElement props)) ]
              Svg.path [
                attr "key" "outline"
                svg.className (classes [ "ausmap-outline"; (if props.NationSelected then "is-selected" else "") ])
                svg.d Geometry.outline ]
              yield! Region.all |> List.map leader
              match props.Highlighted with
              | Some region when props.Highlighted <> props.Selected -> ring "is-highlighted" (Geometry.path region)
              | _ -> Html.none
              match props.Selected with
              | Some region -> ring "is-selected" (Geometry.path region)
              | None -> Html.none ]

    Html.div [
        prop.className (classes [ "ausmap"; (if props.Features.IsSome then "has-layer" else "") ])
        prop.children [
            bar
            Html.div [
                prop.className (classes [ "ausmap-canvas"; (if near shown widest then "" else "is-zoomed") ])
                prop.ref canvas
                // Borders between features thin out as the map zooms out, so a city's small
                // electorates keep their colour instead of dissolving into their own outlines.
                prop.style [ style.custom ("--ausmap-hairline", sprintf "%.2fpx" (pixels * 0.12 |> max 0.3 |> min 1.0)) ]
                prop.onPointerDown onDown
                prop.onPointerMove onMove
                prop.onPointerUp onUp
                prop.onPointerCancel onUp
                prop.onPointerLeave onLeave
                prop.onClick onClick
                prop.onDoubleClick onDoubleClick
                prop.onKeyDown onKeyDown
                prop.onFocus (fun e -> hover (keyAt e.target))
                prop.onBlur (fun _ -> hover None)
                prop.children [
                    Svg.svg [
                        svg.className "ausmap-shapes"
                        attr "viewBox" (sprintf "%f %f %f %f" shown.West shown.North (Bounds.width shown) (Bounds.height shown))
                        attr "role" "group"
                        attr "aria-label" props.Title
                        svg.children shapes ]
                    Html.div [
                        prop.className "ausmap-names"
                        prop.children [
                            match props.Features with
                            | Some f -> yield! featureLabels f
                            | None -> yield! Region.all |> List.map regionLabel
                            yield! props.Markers |> List.map marker
                        ] ]
                    match tip, props.Features |> Option.bind (fun f -> f.Tip) with
                    | Some (name, x, y), Some render ->
                        Html.div [
                            prop.className (classes [
                                "ausmap-tip"
                                (if x > width * 0.6 then "is-left" else "")
                                (if y > width / aspect * 0.6 then "is-up" else "") ])
                            prop.style [ style.left (length.px x); style.top (length.px y) ]
                            prop.children [ render name ] ]
                    | _ -> Html.none
                ] ]
        ] ]

/// The map. It keeps its own view (what is zoomed to, what the pointer is over); everything it
/// shows comes from the props.
let view (props: Props) : ReactElement =
    let widest =
        match props.Home with
        | Some home -> Bounds.fit aspect 0.06 home
        | None -> Bounds.ofFrame frame
    Canvas props widest
