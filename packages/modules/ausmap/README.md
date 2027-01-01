# ausmap module

A map of Australia for a host to hang its own meaning on. The module knows the country: the six
states and two territories (`AusMap.Region`), the projection national maps are drawn in
(`AusMap.Projection`, EPSG:3577), their boundaries, and how to draw, zoom and pan. It knows nothing
about what the host is mapping: the host hands it class names, titles and click handlers, and may
hand it a layer of its own polygons (electorates, councils, catchments) to draw in place of the
states. `apps/auspol` is the reference host.

It has no tables and no endpoints, so there is no `module.json` and nothing for `npm run gen` to
emit: a client `.props`, a Models assembly and a stylesheet are the whole surface.

## What is in it

| | |
|---|---|
| `src/Models/Region.fs` | `Region` (NSW … ACT), with codes, names, abbreviations, kind and capital. |
| `src/Models/Projection.fs` | `albers` (degrees to EPSG:3577 metres), the view `Frame`, and `Bounds` (a rectangle of the map: `fit`, `around` a place, `union`). |
| `src/Client/Geometry.fs` | Generated. The states and territories as SVG paths in the view frame, with label points, extents and the coastline. |
| `src/Client/Layer.fs` | The reader (`Layer.decoder`) for a host's layer file, and `Layer.neighbours`: the features that share a border with one. |
| `src/Client/Map.fs` | `Map.view`: the map. It keeps its own view (zoom, pan, what the pointer is over) and nothing else. |
| `ausmap.css` | Its look, scoped under `.ausmap`. |
| `tools/build_layers.py` | Builds `Geometry.fs` and layer files, in QGIS. |
| `test/ProjectionFixture` | Holds `Projection.albers` to PROJ (points QGIS transformed) within a metre. |

## Composing it into a host

1. Client project: reference `src/Models/AusMapModels.fsproj` and import `ausmap.client.props`
   before the host's own files.
2. Stylesheet: `@import ".../packages/modules/ausmap/ausmap.css";`.
3. Draw the country: `Map.view { Map.props "title" with RegionClass = …; RegionHref = …; OnSelect = … }`.
   A class name the host returns lands on the region's shape, its name and its callout; the
   stylesheet reads `--ausmap-fill` and `--ausmap-label` from it, so colour stays in the host's CSS
   (`.ausmap .my-class { --ausmap-fill: …; --ausmap-label: …; }`).
4. Or draw a layer: fetch the host's own file with `Layer.decoder Geometry.frame`, then
   `Map.view { Map.props "title" with Features = Some { Map.features layer with Class = …; Tip = …;
   OnSelect = …; Selected = … }; Home = Some layer.Bounds; Places = [ "Sydney", Map.around sydney 130.0 ];
   Zoomable = true }`. A feature is known by its name, which is what the host joins its data on.
   `Dots` puts a row of dots under a feature's name (one per class name) for things a single fill
   cannot say, such as an electorate with several members.
5. A page about one feature: give the map `Start = Some (Map.framing 1.4 feature.Bounds)` to open
   on it with its neighbours about it (`Home` is still where it zooms back out to), set `Selected`
   to ring it, and list `Layer.neighbours name layer` for the way across to the ones beside it.

Zoom is the buttons, a drag, a double click, and a pinch or ctrl-scroll on a trackpad; a plain
scroll is left to the page, and at the widest view a touch still scrolls the page. Two-finger pinch
on a touch screen is not handled: the buttons and the place views are the way in there.

## Building boundaries (QGIS)

`tools/build_layers.py` runs inside QGIS (the Python console, or the QGIS MCP's `execute_code`):

```python
exec(open("<repo>/packages/modules/ausmap/tools/build_layers.py").read())
build_states("<abs>/SED_2025_AUST_GDA2020.shp", "<repo>/packages/modules/ausmap/src/Client/Geometry.fs")
build_layer("<any polygon layer>", "<host>/public/geo/<id>.json", layer_id="<id>",
            name_field="<the field that names a feature>", attribution="<the source's credit>")
```

Both reproject to EPSG:3577, dissolve pieces that share a name, drop small islands and anything
outside the view frame, and simplify the features **as a coverage**, so a shared border is the same
line in both neighbours; the result is checked to still be a coverage before anything is written.
The view frame is fixed, not fitted, so rebuilding never moves what a host has placed on the map.

`build_layer` takes any polygon source QGIS can read. A layer is the host's data, built for the
host's purpose and at the host's vintage (see `apps/auspol/scripts/build_geo.py`, which builds one
layer per election); the module only fixes the file format.

The states come from the ABS (ASGS Edition 3, State Electoral Divisions 2025, dissolved by state),
CC BY 4.0: `Geometry.attribution` is the credit a host shows beside the map.
