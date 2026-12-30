module AusMap.Client.Layer

// A layer is a set of named polygons a host serves as a JSON file and the map draws over the
// country: a parliament's electorates, say. tools/build_layers.py writes the file (build_layer);
// this is its reading side. The file belongs to the host: the module knows the format, not the data.

open Thoth.Json
open AusMap.Projection

type Feature =
    { /// The feature's name, unique in its layer: what a host joins its own data to.
      Name: string
      /// The state or territory the feature lies in, as a Region code, where the source says.
      Group: string
      /// SVG path data on the layer's own grid: drawn under the layer's `Transform`.
      Path: string
      /// Where the feature's name sits: the point of its largest part furthest from any border.
      Label: float * float
      /// How far that point is from the nearest border: the room a name has. View units.
      Room: float
      /// The feature's extent. View units.
      Bounds: Bounds }

type Layer =
    { Id: string
      /// The credit the source's licence asks for.
      Attribution: string
      /// Takes the features' grid into the view frame (an SVG transform).
      Transform: string
      /// The layer's extent. View units.
      Bounds: Bounds
      Features: Feature list
      /// Which features border which, by name: see `neighbours`. Worked out on first use.
      Adjacency: Lazy<Map<string, string list>> }

let tryFind (name: string) (layer: Layer) : Feature option =
    layer.Features |> List.tryFind (fun feature -> feature.Name = name)

/// The features that share a border with a feature, by name, in name order.
let neighbours (name: string) (layer: Layer) : string list =
    layer.Adjacency.Value |> Map.tryFind name |> Option.defaultValue []

// A layer's features are a coverage on one integer grid, so a border between two of them is the
// same run of grid points in both paths: two features are neighbours where they have an edge in
// common. Meeting at a corner does not count.
let private adjacency (features: Feature list) : Map<string, string list> =
    let owner = System.Collections.Generic.Dictionary<string, string> ()
    let beside = System.Collections.Generic.Dictionary<string, System.Collections.Generic.HashSet<string>> ()
    let meet (a: string) (b: string) =
        if not (beside.ContainsKey a) then beside.[a] <- System.Collections.Generic.HashSet<string> ()
        beside.[a].Add b |> ignore
    let edge (name: string) (ax: int) (ay: int) (bx: int) (by: int) =
        // The same edge whichever way round its ring runs.
        let key =
            if ax < bx || (ax = bx && ay <= by) then string ax + "," + string ay + "," + string bx + "," + string by
            else string bx + "," + string by + "," + string ax + "," + string ay
        match owner.TryGetValue key with
        | true, other ->
            if other <> name then
                meet other name
                meet name other
        | _ -> owner.[key] <- name
    for feature in features do
        // Path data as tools/build_layers.py writes it: "M x y" starts a ring, then relative
        // "dx dy" pairs (the first after an "l"), and "z" closes it.
        let mutable startX = 0
        let mutable startY = 0
        let mutable x = 0
        let mutable y = 0
        let mutable pending = 0
        let mutable hasPending = false
        let mutable moving = false
        for token in System.Text.RegularExpressions.Regex.Matches (feature.Path, "[Mlz]|-?\\d+") do
            match token.Value with
            | "M" -> moving <- true; hasPending <- false
            | "l" -> ()
            | "z" -> edge feature.Name x y startX startY
            | number ->
                let value = int number
                if not hasPending then
                    pending <- value
                    hasPending <- true
                else
                    hasPending <- false
                    if moving then
                        moving <- false
                        startX <- pending; startY <- value
                        x <- pending; y <- value
                    else
                        edge feature.Name x y (x + pending) (y + value)
                        x <- x + pending; y <- y + value
    beside
    |> Seq.map (fun pair -> pair.Key, pair.Value |> Seq.sort |> Seq.toList)
    |> Map.ofSeq

let private numbers (count: int) : Decoder<float array> =
    Decode.array Decode.float
    |> Decode.andThen (fun values ->
        if values.Length = count then Decode.succeed values
        else Decode.fail (sprintf "expected %d numbers" count))

let private bounds : Decoder<Bounds> =
    numbers 4 |> Decode.map (fun v -> { West = v.[0]; North = v.[1]; East = v.[2]; South = v.[3] })

let private feature : Decoder<Feature> =
    Decode.object (fun get ->
        let label = get.Required.Field "label" (numbers 3)
        { Name = get.Required.Field "name" Decode.string
          Group = get.Optional.Field "group" Decode.string |> Option.defaultValue ""
          Path = get.Required.Field "path" Decode.string
          Label = label.[0], label.[1]
          Room = label.[2]
          Bounds = get.Required.Field "bounds" bounds })

/// Reads a layer file for a map drawn in `frame`.
let decoder (frame: Frame) : Decoder<Layer> =
    Decode.object (fun get ->
        // The file's paths count grid cells east and south of its own north-west corner.
        let originX = get.Required.Field "originX" Decode.float
        let originY = get.Required.Field "originY" Decode.float
        let cell = get.Required.Field "metresPerUnit" Decode.float
        let x, y = toView frame (originX, originY)
        let features = get.Required.Field "features" (Decode.list feature)
        { Id = get.Required.Field "id" Decode.string
          Attribution = get.Optional.Field "attribution" Decode.string |> Option.defaultValue ""
          Transform = sprintf "translate(%f %f) scale(%f)" x y (cell / frame.MetresPerUnit)
          Bounds = get.Required.Field "bounds" bounds
          Features = features
          Adjacency = lazy (adjacency features) })
