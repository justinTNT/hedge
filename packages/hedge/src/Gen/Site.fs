/// Which deployment a run is for: HEDGE_SITE, its wrangler environment and its database.
module Gen.Site

open System
open System.IO

// ============================================================
// The site (HEDGE_SITE)
// ============================================================

/// The site a run is for (HEDGE_SITE): which manifest it composes and which database it means.
let hedgeSite () = System.Environment.GetEnvironmentVariable "HEDGE_SITE"

/// " --env <site>" for every wrangler invocation (introspection AND apply) when
/// HEDGE_SITE is set, else "". A site's DB lives under [env.<site>], so the flag is
/// required for wrangler to resolve it — omitting it on introspection is exactly the
/// ndct "Couldn't find a D1 DB 'ndct-db'" failure.
let siteEnvFlag () =
    match hedgeSite () with
    | s when System.String.IsNullOrEmpty s -> ""
    | s -> sprintf " --env %s" s

/// True when wrangler.toml declares [env.<site>] (a real deployment target).
let private wranglerEnvExists (site: string) : bool =
    File.Exists "wrangler.toml"
    && (File.ReadAllLines "wrangler.toml"
        |> Array.exists (fun l ->
            let t = l.TrimStart()
            t.StartsWith(sprintf "[env.%s]" site) || t.StartsWith(sprintf "[env.%s." site)))

/// Fail early on a HEDGE_SITE that names no real target: a typo (e.g. `ndtc`) would
/// otherwise silently fall back to the default module set + database. A site is known
/// if it has a gen-modules.<site>.json (its own composition) or an [env.<site>] target.
let validateSite () =
    match hedgeSite () with
    | s when System.String.IsNullOrEmpty s -> ()
    | s ->
        if not (File.Exists(sprintf "gen-modules.%s.json" s)) && not (wranglerEnvExists s) then
            failwithf "Unknown HEDGE_SITE '%s': no gen-modules.%s.json and no [env.%s] in wrangler.toml (a typo would silently use the default module set + database)." s s s

let getDbName () : string =
    let content = File.ReadAllText("wrangler.toml")
    let lines = content.Split('\n')
    let extract (l: string) =
        let eqIdx = l.IndexOf('=')
        if eqIdx >= 0 then
            let v = l.Substring(eqIdx + 1).Trim()
            let commentIdx = v.IndexOf('#')
            let cleaned = if commentIdx >= 0 then v.Substring(0, commentIdx).Trim() else v
            Some (cleaned.Trim('"'))
        else None
    // Select the database for HEDGE_SITE (the same flag that drives the gen manifest),
    // so a per-site migration diffs the right tenant DB. Without it, take the top-level
    // default (the first database_name before any [env.*] block).
    let site = System.Environment.GetEnvironmentVariable "HEDGE_SITE"
    if System.String.IsNullOrEmpty site then
        lines
        |> Array.takeWhile (fun l -> not (l.TrimStart().StartsWith "[env."))
        |> Array.tryPick (fun l -> if l.Trim().StartsWith "database_name" then extract l else None)
        |> Option.defaultValue ""
    else
        let marker = sprintf "[env.%s" site
        let mutable inSection = false
        let mutable result = ""
        for l in lines do
            let t = l.TrimStart()
            if t.StartsWith "[env." then
                inSection <- t.StartsWith(marker + "]") || t.StartsWith(marker + ".")
            if inSection && result = "" && l.Trim().StartsWith "database_name" then
                match extract l with Some v -> result <- v | None -> ()
        result
