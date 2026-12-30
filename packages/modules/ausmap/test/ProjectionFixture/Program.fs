module AusMap.Test.ProjectionFixture

// AusMap.Projection.albers against PROJ: the same points transformed EPSG:4326 -> EPSG:3577 by QGIS
// (transform_coordinates). The module's geometry is projected by QGIS, so a place a host puts on the
// map lands where the geometry says only if the two agree. Exits non-zero if any point is a metre out.
//
//     dotnet run --project packages/modules/ausmap/test/ProjectionFixture

open AusMap

/// name, longitude, latitude, easting, northing
let private reference =
    [ "Canberra", 149.13, -35.2809, 1550557.2430, -3957467.7522
      "Sydney", 151.2093, -33.8688, 1760981.5286, -3828749.3898
      "Melbourne", 144.9631, -37.8136, 1146469.0712, -4192119.3180
      "Brisbane", 153.026, -27.4705, 2043474.8921, -3148139.6190
      "Perth", 115.8605, -31.9523, -1508182.3963, -3577387.1297
      "Adelaide", 138.6007, -34.9285, 601027.5827, -3829694.5378
      "Hobart", 147.3272, -42.8821, 1288433.0251, -4764346.3966
      "Darwin", 130.8456, -12.4634, -127745.1888, -1315170.0758
      "the projection's origin", 132.0, 0.0, 0.0, 0.0
      "north-west corner", 112.9, -10.0, -2145432.9903, -1208898.9065
      "south-east corner", 153.7, -43.7, 1804892.0454, -4928492.8841
      "central meridian", 132.0, -25.0, 0.0, -2702570.9605 ]

[<EntryPoint>]
let main _ =
    let worst =
        reference
        |> List.map (fun (name, lon, lat, easting, northing) ->
            let x, y = Projection.albers (lon, lat)
            let off = sqrt ((x - easting) * (x - easting) + (y - northing) * (y - northing))
            printfn "%-24s %10.4f m" name off
            off)
        |> List.max
    // The capitals in Region.fs are the fixture's own first eight points: keep them the same places.
    let capitals =
        Region.all
        |> List.forall (fun region ->
            let place = Region.capital region
            reference |> List.exists (fun (name, lon, lat, _, _) -> name = place.Name && lon = place.Lon && lat = place.Lat))
    if not capitals then printfn "FAIL: a capital in Region.fs is not where the fixture has it"
    if worst >= 1.0 then printfn "FAIL: worst error %.4f m" worst
    if capitals && worst < 1.0 then
        printfn "ok: %d points, worst error %.4f m" reference.Length worst
        0
    else 1
