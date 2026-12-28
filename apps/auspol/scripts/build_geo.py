"""Build this app's electorate layers (public/geo/<layer>.json) with QGIS.

Run inside QGIS (the Python console, or the QGIS MCP's execute_code):

    REPO = "/path/to/hedge"
    ABS = "/path/to/abs"   # holds SED_2025_AUST_GDA2020.shp and CED_2025_AUST_GDA2020.shp
    exec(open(REPO + "/apps/auspol/scripts/build_geo.py").read())
    build_geo()            # or build_geo(only=["nsw-2023"])

A layer holds the electorates ONE ELECTION was fought on, and is named for it: <jurisdiction>-<year>.
The vintage that matters therefore differs by jurisdiction: it follows each one's last election, not
the date of the source. An election row names its layer (Election.Boundaries), so:

  * an election fought on the same boundaries as the one before points at the same layer;
  * an election on new boundaries gets a new layer, built from whichever source carries them (a later
    ABS edition, or the electoral commission's own file: build_layer takes any polygon layer and the
    field that names its features), and the old layer stays for the old election.

A layer's feature names must equal the electorate names in its election's seat results;
scripts/build_seed.py refuses to write a seed where they differ, which is the check that a layer is
the right vintage.

Today one ABS edition (ASGS Edition 3, 2025 release) carries all nine: its notes say it holds the
redistributions of WA (2023), the ACT and the NT (in the 2024 release) and SA (2025 release, with
Frome renamed Ngadjuri), and the Commonwealth divisions the 2025 election used.

Source files (CC BY 4.0), from the ABS digital boundary files page:
  SED_2025_AUST_GDA2020.zip  sha256 7b5c7c9a2965cd4b7523dc91dc612598ce0c0ca8a1bb0798c8d703f4b3cfc1aa
  CED_2025_AUST_GDA2020.zip  sha256 7664b279214a349e8a2a3052ebd8bd5adf82590a8ab667d700772cf677048e90
"""

exec(open(REPO + "/packages/modules/ausmap/tools/build_layers.py").read())

ATTRIBUTION = "Boundaries: Australian Bureau of Statistics, ASGS Edition 3 (2025), CC BY 4.0"
SED = ABS + "/SED_2025_AUST_GDA2020.shp"
CED = ABS + "/CED_2025_AUST_GDA2020.shp"
GEO = REPO + "/apps/auspol/public/geo"

# (layer: jurisdiction and the year of the election it was built for, source, name field,
#  state to keep, simplification tolerance in metres)
LAYERS = [
    ("cth-2025", CED, "CED_NAME25", None, 200.0),
    ("nsw-2023", SED, "SED_NAME25", "New South Wales", 200.0),
    ("vic-2026", SED, "SED_NAME25", "Victoria", 200.0),
    ("qld-2024", SED, "SED_NAME25", "Queensland", 200.0),
    ("wa-2025", SED, "SED_NAME25", "Western Australia", 200.0),
    ("sa-2026", SED, "SED_NAME25", "South Australia", 200.0),
    ("tas-2025", SED, "SED_NAME25", "Tasmania", 200.0),
    ("nt-2024", SED, "SED_NAME25", "Northern Territory", 200.0),
    ("act-2024", SED, "SED_NAME25", "Australian Capital Territory", 100.0),
]


def build_geo(only=None):
    import os

    os.makedirs(GEO, exist_ok=True)
    report = {}
    for layer_id, src, name_field, state, tolerance in LAYERS:
        if only and layer_id not in only:
            continue
        result = build_layer(
            src,
            "%s/%s.json" % (GEO, layer_id),
            layer_id=layer_id,
            name_field=name_field,
            group_field="STE_NAME21",
            attribution=ATTRIBUTION,
            # The state-level file also carries a shape that is no electorate ("Unclassified (OT)").
            where=("\"STE_NAME21\" = '%s'" % state) if state else None,
            tolerance_m=tolerance,
            grid_m=tolerance / 4.0,
        )
        result.pop("layer")
        report[layer_id] = result
    return report
