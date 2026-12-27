module Hedge.Manifest

open System.Text.RegularExpressions
open Fable.Core
open Fable.Core.JsInterop

// Resolved from the consuming app by the scaffold's package imports.
[<ImportDefault("#hedge-package")>]
let private pkg: obj = jsNative

let private id: string = pkg?name
let private release: string = pkg?version
[<Import("defaults", "../../lib/tenant.mjs")>]
let private settings (package: obj) : obj = jsNative
[<Emit("Object.entries($0)")>]
let private entries (values: obj) : (string * string) array = jsNative

let internal defaults = settings pkg
let private title: string = defaults?SITE_TITLE

type Admission = OwnerOnly | AppOwn | AppMatched

let internal admission = function
    | OwnerOnly -> "owner-only"
    | AppOwn -> "app-own"
    | AppMatched -> "app-matched"

type PaymentArrangement = Card | AuthorInvoice | NoPayments

type Config<'plan, 'cap when 'plan: comparison and 'cap: comparison> = {
    Plans: ('plan * 'cap list) list
    Admission: Admission list
    FeatureRequirements: (string * 'cap) list
    PaymentArrangements: PaymentArrangement list
    SupportWindowDays: int
}

let private payment = function
    | Card -> "card"
    | AuthorInvoice -> "author-invoice"
    | NoPayments -> "none"

// Fable uses [<CompiledName("published-id")>] for the case name when present.
// Keep the case itself for matching. Only its public name crosses the wire.
let private publicId case =
    Regex.Replace(string case, @"([a-z0-9])([A-Z])", "$1-$2").ToLowerInvariant()

let private distinct what names =
    if List.distinct names <> names then invalidArg what "Duplicate platform identifier"

let private compilePlans config =
    if config.Plans.IsEmpty || config.PaymentArrangements.IsEmpty then
        invalidArg "config" "Provide plans and payment arrangements"
    if config.SupportWindowDays < 0 || config.SupportWindowDays > 3650 then
        invalidArg "SupportWindowDays" "Expected 0 to 3650 days"
    if config.Admission.IsEmpty then invalidArg "Admission" "Provide at least one admission setting"
    distinct "admission" config.Admission
    distinct "features" (List.map fst config.FeatureRequirements)
    distinct "plans" (List.map (fst >> publicId) config.Plans)
    distinct "payments" config.PaymentArrangements
    let caps = config.Plans |> List.collect snd |> List.distinct
    distinct "capabilities" (List.map publicId caps)
    for name, cap in config.FeatureRequirements do
        if name = "" || name.Trim() <> name || name.Contains(",") || not (List.contains cap caps) then
            invalidArg "FeatureRequirements" "Use a single feature name and a declared plan capability"
    config.Plans |> List.map (fun (plan, caps) ->
        let id = publicId plan
        let named = caps |> List.map (fun cap -> publicId cap, cap)
        let names = List.map fst named
        distinct "capabilities" names
        if not (List.forall (fun (name: string) -> Assertion.slug.IsMatch name) (id :: names)) then
            invalidArg "plans" "Expected lowercase slug identifiers"
        id, plan, named)

let private manifest (config: Config<'plan, 'cap>) (plans: (string * 'plan * (string * 'cap) list) list) =
    if not (Assertion.slug.IsMatch id) then invalidArg "name" "Use an app slug as the package name"
    if title.Length < 1 || title.Length > 80 then invalidArg "displayName" "Expected 1 to 80 characters"
    if isNull release || not (Regex.IsMatch(release, "^[A-Za-z0-9][A-Za-z0-9._+-]{0,63}$")) then
        invalidArg "version" "Expected a v1 release identifier"
    {| contractsVersion = 1
       app = {| id = id; name = title; release = release
                supportWindowDays = config.SupportWindowDays |}
       hosting = {| kind = "platform" |}
       requestPath = "routed"
       admission = config.Admission |> List.map admission |> List.toArray
       identity = {| kind = "assertion" |}
       settings = [| for name, value in entries defaults ->
                        {| name = name; kind = "string"; ``default`` = value |} |]
       plans = [| for id, _, caps in plans ->
                     {| id = id; capabilities = List.map fst caps |> List.toArray |} |]
       paymentArrangements = config.PaymentArrangements |> List.map payment |> List.toArray |}

/// Used by both the build and the Worker. No imports from application handlers.
let compile config =
    let plans = compilePlans config
    {| plans = plans; manifest = manifest config plans |}
