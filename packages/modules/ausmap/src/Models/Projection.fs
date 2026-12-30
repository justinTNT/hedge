module AusMap.Projection

// EPSG:3577, GDA94 / Australian Albers: the equal-area conic projection national maps of Australia
// are drawn in (standard parallels 18°S and 36°S, central meridian 132°E, GRS80 ellipsoid). The
// module's geometry is generated in it by QGIS; this is the same projection in F#, so a host can
// put a longitude and latitude on the map and have it land where the geometry says it should.
// test/ProjectionFixture checks it against PROJ (QGIS) to under a metre.

/// GRS80, the ellipsoid GDA94 is defined on.
let private semiMajor = 6378137.0
let private flattening = 1.0 / 298.257222101
let private e2 = flattening * (2.0 - flattening)
let private e = sqrt e2

let private radians (degrees: float) = degrees * System.Math.PI / 180.0

let private parallel1 = radians -18.0
let private parallel2 = radians -36.0
let private originLat = radians 0.0
let private centralMeridian = radians 132.0

// Snyder, "Map Projections: A Working Manual" (1987), equations 14-12 to 14-15 and 3-12.
let private m (lat: float) = cos lat / sqrt (1.0 - e2 * sin lat * sin lat)

let private q (lat: float) =
    let s = sin lat
    (1.0 - e2) * (s / (1.0 - e2 * s * s) - (1.0 / (2.0 * e)) * log ((1.0 - e * s) / (1.0 + e * s)))

let private n = (m parallel1 * m parallel1 - m parallel2 * m parallel2) / (q parallel2 - q parallel1)
let private c = m parallel1 * m parallel1 + n * q parallel1
let private rho (lat: float) = semiMajor * sqrt (c - n * q lat) / n
let private rho0 = rho originLat

/// Degrees (longitude, latitude) to EPSG:3577 metres (easting, northing).
let albers (lon: float, lat: float) : float * float =
    let r = rho (radians lat)
    let theta = n * (radians lon - centralMeridian)
    r * sin theta, rho0 - r * cos theta

/// Where EPSG:3577 metres land in an SVG viewBox: `OriginX`/`OriginY` are the metres at the view's
/// top-left corner, x runs east and y runs south, and the view is `Width` by `Height` units.
type Frame =
    { OriginX: float
      OriginY: float
      MetresPerUnit: float
      Width: float
      Height: float }

/// EPSG:3577 metres to view units.
let toView (frame: Frame) (easting: float, northing: float) : float * float =
    (easting - frame.OriginX) / frame.MetresPerUnit, (frame.OriginY - northing) / frame.MetresPerUnit

/// Degrees (longitude, latitude) straight to view units.
let project (frame: Frame) (lonLat: float * float) : float * float = toView frame (albers lonLat)

/// A rectangle in view units: a feature's extent, or the part of the map a view shows.
type Bounds =
    { West: float
      North: float
      East: float
      South: float }

module Bounds =

    let width (b: Bounds) = b.East - b.West
    let height (b: Bounds) = b.South - b.North
    let centre (b: Bounds) = (b.West + b.East) / 2.0, (b.North + b.South) / 2.0

    /// The whole frame.
    let ofFrame (frame: Frame) : Bounds =
        { West = 0.0; North = 0.0; East = frame.Width; South = frame.Height }

    /// The smallest rectangle holding both.
    let union (a: Bounds) (b: Bounds) : Bounds =
        { West = min a.West b.West; North = min a.North b.North
          East = max a.East b.East; South = max a.South b.South }

    /// A rectangle of the given size about a centre.
    let about (x: float, y: float) (width: float) (height: float) : Bounds =
        { West = x - width / 2.0; North = y - height / 2.0
          East = x + width / 2.0; South = y + height / 2.0 }

    /// Grown about its centre until it has the given shape (width over height), with a margin:
    /// the view a box of that shape needs in order to show all of `b`.
    let fit (aspect: float) (margin: float) (b: Bounds) : Bounds =
        let w = width b * (1.0 + margin)
        let h = height b * (1.0 + margin)
        if w / h > aspect then about (centre b) w (w / aspect)
        else about (centre b) (h * aspect) h

    /// The square of ground `kilometres` across about a place, for a view of a city.
    let around (frame: Frame) (lon: float, lat: float) (kilometres: float) : Bounds =
        let size = kilometres * 1000.0 / frame.MetresPerUnit
        about (project frame (lon, lat)) size size
