namespace AusMap

// The module's vocabulary: the regions a map of Australia is made of. These are the six states and
// the two self-governing mainland territories — every place with its own parliament. The Jervis Bay
// Territory and the external territories have none and are not on the map; the Commonwealth is the
// whole map, not a region of it (a host draws it with the national outline).

/// What a region is, constitutionally.
type RegionKind =
    | State
    | Territory

/// A state or self-governing territory. The case names are the regions' usual abbreviations, and
/// `Region.code` is the same text: it is what a host stores to say which region a record is about.
type Region =
    | NSW
    | VIC
    | QLD
    | SA
    | WA
    | TAS
    | NT
    | ACT

/// A named point, in degrees east and north (south is negative). GDA94, GDA2020 and WGS84 all do:
/// they differ by under two metres, far below what this map can show.
type Place = { Name: string; Lon: float; Lat: float }

module Region =

    /// Every region, states first, each group in the conventional order.
    let all = [ NSW; VIC; QLD; SA; WA; TAS; NT; ACT ]

    /// The stored form: "NSW", "VIC", … (upper case).
    let code (region: Region) =
        match region with
        | NSW -> "NSW"
        | VIC -> "VIC"
        | QLD -> "QLD"
        | SA -> "SA"
        | WA -> "WA"
        | TAS -> "TAS"
        | NT -> "NT"
        | ACT -> "ACT"

    /// The region a stored code names, in any letter case; None for anything else.
    let ofCode (text: string) : Region option =
        if isNull text then None
        else
            let wanted = text.Trim().ToUpperInvariant()
            all |> List.tryFind (fun region -> code region = wanted)

    /// The abbreviation as it is written in running text and on maps.
    let abbreviation (region: Region) =
        match region with
        | NSW -> "NSW"
        | VIC -> "Vic"
        | QLD -> "Qld"
        | SA -> "SA"
        | WA -> "WA"
        | TAS -> "Tas"
        | NT -> "NT"
        | ACT -> "ACT"

    let name (region: Region) =
        match region with
        | NSW -> "New South Wales"
        | VIC -> "Victoria"
        | QLD -> "Queensland"
        | SA -> "South Australia"
        | WA -> "Western Australia"
        | TAS -> "Tasmania"
        | NT -> "Northern Territory"
        | ACT -> "Australian Capital Territory"

    let kind (region: Region) =
        match region with
        | NT
        | ACT -> Territory
        | NSW
        | VIC
        | QLD
        | SA
        | WA
        | TAS -> State

    /// The capital city, where the region's parliament sits.
    let capital (region: Region) : Place =
        match region with
        | NSW -> { Name = "Sydney"; Lon = 151.2093; Lat = -33.8688 }
        | VIC -> { Name = "Melbourne"; Lon = 144.9631; Lat = -37.8136 }
        | QLD -> { Name = "Brisbane"; Lon = 153.0260; Lat = -27.4705 }
        | SA -> { Name = "Adelaide"; Lon = 138.6007; Lat = -34.9285 }
        | WA -> { Name = "Perth"; Lon = 115.8605; Lat = -31.9523 }
        | TAS -> { Name = "Hobart"; Lon = 147.3272; Lat = -42.8821 }
        | NT -> { Name = "Darwin"; Lon = 130.8456; Lat = -12.4634 }
        | ACT -> { Name = "Canberra"; Lon = 149.1300; Lat = -35.2809 }

/// Places that belong to the whole country rather than to one region.
module Australia =

    /// The national capital. The same point as the ACT's: one city seats both parliaments.
    let capital : Place = Region.capital ACT
