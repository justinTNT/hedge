"""Build map layers for the ausmap module with QGIS.

Run inside QGIS, where PyQGIS and Processing are already loaded (the Python console, or the QGIS
MCP's execute_code):

    exec(open("<repo>/packages/modules/ausmap/tools/build_layers.py").read())

    # The module's own base layer: the states and territories, compiled into the client.
    build_states("<abs>/SED_2025_AUST_GDA2020.shp",
                 "<repo>/packages/modules/ausmap/src/Client/Geometry.fs")

    # Any other polygon layer, as a JSON file a host serves and the map loads at run time.
    build_layer("<abs>/CED_2025_AUST_GDA2020.shp", "<host>/public/geo/cth.json",
                layer_id="cth", name_field="CED_NAME25", group_field="STE_NAME21",
                attribution="...")

Both do the same thing to their source:
  1. keep the wanted features (`where`), and name each by `name_field` up to any " (" — the ABS
     writes "Bass (Launceston)" for the part of Bass in one upper-house seat, and "Albert Park
     (Southern Metropolitan)" for a district and its region; pieces sharing a name are dissolved;
  2. reproject to EPSG:3577 (GDA94 / Australian Albers, equal-area, metres);
  3. drop islands under a minimum area, and anything outside the view frame (the external
     territories ride along on some electorates), but never a feature's largest part;
  4. simplify the features as a COVERAGE, so a shared border is one line in both neighbours, and
     check the result still is one;
  5. write every ring as SVG path data.

The view frame is fixed rather than fitted, so rebuilding a layer never moves anything a host has
placed on the map. The states are written in view units; a run-time layer is written on its own
finer integer grid (`grid_m` metres), which the map scales into the view.
"""

import json

import processing
from qgis.core import (
    QgsCoordinateReferenceSystem,
    QgsFeature,
    QgsGeometry,
    QgsVectorLayer,
)

# The view frame: EPSG:3577 metres -> viewBox units (x east, y south). The continent sits a little
# west of centre: the Tasman Sea side keeps room for a callout to the ACT, too small to label in place.
ORIGIN_X = -2025000.0  # metres at view x = 0, the west edge
ORIGIN_Y = -1000000.0  # metres at view y = 0, the north edge
METRES_PER_UNIT = 4500.0
WIDTH = 1000.0
HEIGHT = 880.0

# ABS state names -> AusMap.Region cases, in the order the cases are declared in Region.fs.
STATES = [
    ("New South Wales", "NSW"),
    ("Victoria", "VIC"),
    ("Queensland", "QLD"),
    ("South Australia", "SA"),
    ("Western Australia", "WA"),
    ("Tasmania", "TAS"),
    ("Northern Territory", "NT"),
    ("Australian Capital Territory", "ACT"),
]

LINE_WIDTH = 110  # wrap column for path data written into F# source


def _run(algorithm, **params):
    params.setdefault("OUTPUT", "memory:")
    return processing.run(algorithm, params)["OUTPUT"]


def _polygons(geometry):
    """A geometry's polygons, each a list of rings (exterior first), largest polygon first."""
    polygons = geometry.asMultiPolygon() if geometry.isMultipart() else [geometry.asPolygon()]
    return sorted(polygons, key=lambda p: -QgsGeometry.fromPolygonXY(p).area())


def _in_frame(polygon):
    box = QgsGeometry.fromPolygonXY(polygon).boundingBox()
    return (
        box.xMinimum() >= ORIGIN_X
        and box.xMaximum() <= ORIGIN_X + WIDTH * METRES_PER_UNIT
        and box.yMaximum() <= ORIGIN_Y
        and box.yMinimum() >= ORIGIN_Y - HEIGHT * METRES_PER_UNIT
    )


def _coverage(src, name_field, group_field, where, tolerance_m, min_island_km2):
    """The source as a simplified coverage in EPSG:3577: [(name, group, geometry)], by name."""
    source = QgsVectorLayer(src, "source", "ogr")
    if not source.isValid():
        raise ValueError("cannot read " + src)
    kept = _run("native:extractbyexpression", INPUT=source, EXPRESSION=where) if where else source
    projected = _run(
        "native:reprojectlayer", INPUT=kept, TARGET_CRS=QgsCoordinateReferenceSystem("EPSG:3577")
    )

    named = QgsVectorLayer(
        "MultiPolygon?crs=EPSG:3577&field=name:string&field=grp:string", "named", "memory"
    )
    features = []
    for feature in projected.getFeatures():
        geometry = feature.geometry()
        if geometry.isNull() or geometry.isEmpty():
            continue  # the ABS's non-spatial rows ("No usual address", "Migratory - Offshore - Shipping")
        named_feature = QgsFeature(named.fields())
        named_feature.setGeometry(geometry)
        named_feature.setAttribute("name", str(feature[name_field]).split(" (")[0])
        named_feature.setAttribute("grp", str(feature[group_field]) if group_field else "")
        features.append(named_feature)
    named.dataProvider().addFeatures(features)
    dissolved = _run("native:dissolve", INPUT=named, FIELD=["name"])

    trimmed = QgsVectorLayer(
        "MultiPolygon?crs=EPSG:3577&field=name:string&field=grp:string", "trimmed", "memory"
    )
    features, dropped = [], 0
    for feature in dissolved.getFeatures():
        polygons = _polygons(feature.geometry())
        keep = [polygons[0]] + [
            p
            for p in polygons[1:]
            if _in_frame(p) and QgsGeometry.fromPolygonXY(p).area() >= min_island_km2 * 1e6
        ]
        if not _in_frame(polygons[0]):
            raise ValueError("%s does not fit inside the view frame" % feature["name"])
        dropped += len(polygons) - len(keep)
        trimmed_feature = QgsFeature(trimmed.fields())
        trimmed_feature.setGeometry(QgsGeometry.fromMultiPolygonXY(keep))
        trimmed_feature.setAttribute("name", feature["name"])
        trimmed_feature.setAttribute("grp", feature["grp"])
        features.append(trimmed_feature)
    trimmed.dataProvider().addFeatures(features)
    trimmed.updateExtents()

    simplified = _run(
        "native:coveragesimplify", INPUT=trimmed, TOLERANCE=tolerance_m, PRESERVE_BOUNDARY=False
    )
    valid = processing.run(
        "native:coveragevalidate", {"INPUT": simplified, "GAP_WIDTH": 0.0, "INVALID_EDGES": "memory:"}
    )["IS_VALID"]
    if not valid:
        raise ValueError("the simplified features are not a valid coverage (borders do not match)")

    rows = sorted(
        ((f["name"], f["grp"], f.geometry()) for f in simplified.getFeatures()), key=lambda r: r[0]
    )
    if len(set(name for name, _, _ in rows)) != len(rows):
        raise ValueError("feature names are not unique")
    return rows, dropped, simplified


def _number(value, places):
    """A coordinate as the shortest SVG number: 1.20 -> 1.2, -0.50 -> -.5, 30.0 -> 30."""
    text = ("%.*f" % (places, value)) if places else ("%d" % value)
    if places:
        text = text.rstrip("0").rstrip(".")
    if text in ("-0", ""):
        text = "0"
    if text.startswith("0."):
        text = text[1:]
    elif text.startswith("-0."):
        text = "-" + text[2:]
    return text


def _ring(ring, to_grid, places):
    """One closed ring as path tokens (absolute move, relative lines, close) and its vertex count."""
    scale = 10 ** places
    points = []
    for point in ring:
        x, y = to_grid(point)
        cell = (int(round(x * scale)), int(round(y * scale)))
        if not points or points[-1] != cell:
            points.append(cell)
    if len(points) > 1 and points[0] == points[-1]:
        points.pop()
    if len(points) < 3:
        return [], 0
    tokens = ["M" + _number(points[0][0] / scale, places), _number(points[0][1] / scale, places)]
    previous = points[0]
    for index, cell in enumerate(points[1:]):
        dx = _number((cell[0] - previous[0]) / scale, places)
        tokens.append(("l" + dx) if index == 0 else dx)
        tokens.append(_number((cell[1] - previous[1]) / scale, places))
        previous = cell
    tokens.append("z")
    return tokens, len(points)


def _path(rings, to_grid, places, wrap):
    """Rings as SVG path data. A minus sign already separates two numbers, so a space is written
    only where the next token would otherwise run into this one."""
    tokens, vertices = [], 0
    for ring in rings:
        ring_tokens, count = _ring(ring, to_grid, places)
        tokens.extend(ring_tokens)
        vertices += count
    pieces, line = [], ""
    for token in tokens:
        joiner = "" if (not line or token[0] in "-Mlz" or line[-1] in "Mlz") else " "
        if wrap and line and len(line) + len(joiner) + len(token) > LINE_WIDTH:
            pieces.append(line)
            line = token
        else:
            line += joiner + token
    if line:
        pieces.append(line)
    return "\n".join(pieces), vertices


def _view(x, y):
    """EPSG:3577 metres as view units."""
    return (x - ORIGIN_X) / METRES_PER_UNIT, (ORIGIN_Y - y) / METRES_PER_UNIT


def _label(geometry):
    """Where a feature's name sits, and the room it has there: the point of the feature's largest
    part furthest from any border, and that distance. View units."""
    pole, distance = QgsGeometry.fromPolygonXY(_polygons(geometry)[0]).poleOfInaccessibility(200.0)
    x, y = _view(pole.asPoint().x(), pole.asPoint().y())
    return x, y, distance / METRES_PER_UNIT


def _bounds(geometry):
    box = geometry.boundingBox()
    west, north = _view(box.xMinimum(), box.yMaximum())
    east, south = _view(box.xMaximum(), box.yMinimum())
    return west, north, east, south


def build_states(src, out, tolerance_m=3000.0, min_island_km2=300.0):
    """The states and territories as F# source (src/Client/Geometry.fs), in view units."""
    names = ", ".join("'%s'" % name for name, _ in STATES)
    rows, dropped, _ = _coverage(
        src,
        name_field="STE_NAME21",
        group_field=None,
        where='"STE_NAME21" IN (%s)' % names,
        tolerance_m=tolerance_m,
        min_island_km2=min_island_km2,
    )
    geometry = {name: g for name, _, g in rows}
    if sorted(geometry) != sorted(name for name, _ in STATES):
        raise ValueError("expected exactly the six states and two territories")

    def to_view(point):
        return _view(point.x(), point.y())

    paths, counts = {}, {}
    for name, case in STATES:
        rings = [ring for polygon in _polygons(geometry[name]) for ring in polygon]
        paths[case], counts[case] = _path(rings, to_view, 1, True)
    union = QgsGeometry.unaryUnion(list(geometry.values()))
    # Exterior rings only: the coastline.
    outline, outline_count = _path([polygon[0] for polygon in _polygons(union)], to_view, 1, True)

    lines = [
        "// AUTO-GENERATED by packages/modules/ausmap/tools/build_layers.py (run in QGIS) -- do not edit by hand.",
        "//",
        "// Source: Australian Bureau of Statistics, ASGS Edition 3, State Electoral Divisions 2025",
        "// (SED_2025_AUST_GDA2020), dissolved by state. CC BY 4.0: a host showing this map credits the ABS.",
        "// Projected to EPSG:3577 (GDA94 / Australian Albers); simplified as a coverage at %d m;"
        % tolerance_m,
        "// islands under %d km2 dropped. Coordinates are view units (see `frame`), one decimal place."
        % min_island_km2,
        "// Vertices: %s; outline %d."
        % (", ".join("%s %d" % (case, counts[case]) for _, case in STATES), outline_count),
        "module AusMap.Client.Geometry",
        "",
        "open AusMap",
        "",
        "/// The credit the source's licence asks for, for a host to show beside the map.",
        'let attribution = "Boundaries: Australian Bureau of Statistics, ASGS Edition 3 (2025), CC BY 4.0"',
        "",
        "/// The view frame the paths below are drawn in: EPSG:3577 metres to viewBox units.",
        "let frame : Projection.Frame =",
        "    { OriginX = %.1f; OriginY = %.1f; MetresPerUnit = %.1f; Width = %.1f; Height = %.1f }"
        % (ORIGIN_X, ORIGIN_Y, METRES_PER_UNIT, WIDTH, HEIGHT),
        "",
    ]
    for _, case in STATES:
        lines += ['let private %s = """' % case.lower(), paths[case], '"""', ""]
    lines += [
        "/// A region's boundary as SVG path data (holes included: fill with the evenodd rule).",
        "let path (region: Region) : string =",
        "    match region with",
    ]
    lines += ["    | %s -> %s" % (case, case.lower()) for _, case in STATES]
    lines += [
        "",
        "/// Where a region's name sits: the point of its largest part furthest from any border.",
        "let labelPoint (region: Region) : float * float =",
        "    match region with",
    ]
    lines += ["    | %s -> %.1f, %.1f" % ((case,) + _label(geometry[name])[:2]) for name, case in STATES]
    lines += [
        "",
        "/// A region's extent: west, north, east, south.",
        "let bounds (region: Region) : Projection.Bounds =",
        "    match region with",
    ]
    lines += [
        "    | %s -> { West = %.1f; North = %.1f; East = %.1f; South = %.1f }"
        % ((case,) + _bounds(geometry[name]))
        for name, case in STATES
    ]
    lines += [
        "",
        "/// The national coastline: every region dissolved into one outline.",
        'let outline : string = """',
        outline,
        '"""',
        "",
    ]
    text = "\n".join(lines)
    with open(out, "w", encoding="utf-8") as handle:
        handle.write(text)
    return {"out": out, "islands_dropped": dropped, "vertices": counts, "outline": outline_count, "bytes": len(text)}


def build_layer(
    src,
    out,
    layer_id,
    name_field,
    attribution,
    group_field=None,
    where=None,
    tolerance_m=150.0,
    min_island_km2=15.0,
    grid_m=25.0,
):
    """Any polygon layer as a run-time layer file (JSON) for AusMap.Client.Layer."""
    rows, dropped, simplified = _coverage(src, name_field, group_field, where, tolerance_m, min_island_km2)
    groups = dict(STATES)

    extent = simplified.extent()
    # The layer's own grid: integer cells of grid_m metres from the layer's north-west corner.
    origin_x = extent.xMinimum()
    origin_y = extent.yMaximum()

    def to_grid(point):
        return (point.x() - origin_x) / grid_m, (origin_y - point.y()) / grid_m

    features, vertices = [], 0
    for name, group, geometry in rows:
        rings = [ring for polygon in _polygons(geometry) for ring in polygon]
        path, count = _path(rings, to_grid, 0, False)
        vertices += count
        label = _label(geometry)
        features.append(
            {
                "name": name,
                "group": groups.get(group, group),
                "path": path,
                "label": [round(value, 2) for value in label],
                "bounds": [round(v, 2) for v in _bounds(geometry)],
            }
        )

    west, north = _view(extent.xMinimum(), extent.yMaximum())
    east, south = _view(extent.xMaximum(), extent.yMinimum())
    layer = {
        "id": layer_id,
        "attribution": attribution,
        "originX": round(origin_x, 1),
        "originY": round(origin_y, 1),
        "metresPerUnit": grid_m,
        "bounds": [round(west, 2), round(north, 2), round(east, 2), round(south, 2)],
        "features": features,
    }
    text = json.dumps(layer, ensure_ascii=False, separators=(",", ":"))
    with open(out, "w", encoding="utf-8") as handle:
        handle.write(text + "\n")
    return {
        "out": out,
        "features": len(features),
        "islands_dropped": dropped,
        "vertices": vertices,
        "bytes": len(text.encode("utf-8")),
        "layer": simplified,
    }
