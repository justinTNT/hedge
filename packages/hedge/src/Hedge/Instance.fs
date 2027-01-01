module internal Hedge.Instance

open Fable.Core
open Fable.Core.JsInterop

[<Import("siteFeatures", "../../lib/tenant.mjs")>]
let features (env: obj) : string array = jsNative

let private capabilityNames (value: obj) =
    match value with
    | :? string as text ->
        let names = text.Split(',')
        if Array.forall (fun (name: string) -> Assertion.slug.IsMatch name) names then names
        else [||]
    | _ -> [||]

/// Compile the lookup once per release. The selected plan may be newer than
/// this release, and neither source can add capabilities to a declared plan.
let resolve (config: Manifest.Config<'plan, 'cap>) plans =
    let all = plans |> List.collect (fun (_, _, caps) -> List.map snd caps) |> Set.ofList
    let requirements = Map.ofList config.FeatureRequirements
    fun managed (env: obj) (claims: Assertion.Claims option) ->
        let plan, capabilities =
            if not managed then None, all
            else
                let id, names =
                    match claims with
                    | Some c -> c.plan, c.capabilities
                    | None -> env?SAASAAS_PLAN, capabilityNames env?SAASAAS_PLAN_CAPABILITIES
                match List.tryFind (fun (name, _, _) -> name = id) plans with
                | None -> None, Set.empty
                | Some (_, plan, caps) ->
                    let allowed = caps |> List.choose (fun (name, cap) ->
                        if Array.contains name names then Some cap else None)
                    Some plan, Set.ofList allowed
        let enabled = features env |> Array.filter (fun name ->
            match Map.tryFind name requirements with
            | None -> true
            | Some cap -> capabilities.Contains cap)
        plan, capabilities, enabled

/// Vite serves the public page without an assertion.
let previewFeatures config plans env =
    let _, _, enabled = resolve config plans (Assertion.configured env) env None
    enabled
