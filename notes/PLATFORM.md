# Joining the platform

One instance runs one site with its own database and bucket. A new app
starts with `Hedge.Site.createWorker`. Leave it there for an ordinary site.
To join, make three edits under `src/Server`.

## Declare the release

Add `PlatformConfig.fs`. The scaffold compiles it before `Env.fs`. Keep it
to data so the build can read it without loading your handlers.

```fsharp
module Server.PlatformConfig

type Plan = Free | Pro
type Capability = CatalogueExport

let platform : Hedge.Manifest.Config<Plan, Capability> =
    { Plans = [ Free, []; Pro, [ CatalogueExport ] ]
      Admission = [ Hedge.Manifest.OwnerOnly ]
      FeatureRequirements = [ "catalogueDownload", CatalogueExport ]
      PaymentArrangements = [ Hedge.Manifest.NoPayments ]
      SupportWindowDays = 90 }
```

The package name (a lowercase slug) and version identify the release.
Fable gives us the case names. `CatalogueExport` becomes `catalogue-export`.
Pin a public name to keep it through a rename.

```fsharp
type Plan = Free | [<CompiledName("pro")>] Premium
type Capability = | [<CompiledName("catalogue-export")>] Download
```

List the admission settings you support. The platform picks one per site.
With `OwnerOnly` only the owner gets in. With `AppOwn` you sign other people
in yourself. With `AppMatched` the platform proves who they are and you
check your list. Keep platform callers separate from guests, OAuth and grants.

## Wire the Worker

Add both fields to the record in `Env.fs`.

```fsharp
    Caller: Hedge.Platform.Caller option
    Instance: Hedge.Platform.Instance<PlatformConfig.Plan, PlatformConfig.Capability>
```

In `Worker.fs`, keep the export attribute and the routes. Replace the
constructor line and the admin callback. Keep the direct call so the
build can write `dist/manifest.json` from the same declaration.

```fsharp
let exports = Hedge.Platform.createWorker PlatformConfig.platform AdminConfig.adminConfig <| fun admin -> {
    // ... Routes as before
    Admin = Some admin
    // ... other fields as before
}
```

## Check before doing work

```fsharp
open Hedge.Platform

let exportCatalogue (env: Env) =
    requireOwner env.Caller (fun caller ->
        requireFeature "catalogueDownload" env.Instance (fun () ->
            sendCatalogue env caller.UserId))

let publicStats (env: Env) =
    requireCapability PlatformConfig.PublicStats env.Instance (fun () -> sendStats env)
```

Put reads and writes inside the callbacks. For the public route, declare
`PublicStats` on the plans that offer it. No caller is needed.
`requireSignedIn env.Caller` accepts either role. Your app still decides
who belongs. Missing sign-in gives 401. The other refusals give 403.

Read `env.Instance.Plan`, `.Capabilities` and `.Admission` on requests and
in scheduled work. An unknown plan gives `None` and no capabilities.
During a plan change, a verified assertion wins for that request's features
and plan, while anonymous requests and scheduled work use the site bindings.

## Switch a feature on

Set `"siteFeatures": ["catalogueDownload"]` in `package.json` for new sites.
The owner's `SITE_FEATURES` comma list replaces it. An empty string clears it.
With the tie above the plan must also allow `CatalogueExport`. Leave a feature
out of `FeatureRequirements` to let the owner alone decide. Use `[]` for no ties.
Bind a service flag with `hasFeature "catalogueDownload" env.Instance`.
The page gets the enabled names in `window.SITE_FEATURES`. Use
`Hedge.Tenant.hasFeature "catalogueDownload"` there. Guard the server too.

## Try it

Run `npm run dev:platform` for the last plan and first admission setting.
Choose with `npm run dev:platform -- pro owner-only`, or give just the plan.
Try the owner and anonymous links. Only `app-matched` adds a signed-in link.
On Pro the music owner can download the catalogue from admin. Ctrl-C drops the data.

`SAASAAS_INSTANCE_ID` sets `env.Instance.Managed` to true on a joined site.
Missing or undeclared admission gives 503 and skips scheduled work with a log.
Bad assertions get 401. Missing keys never restore key login.
Without the instance id the site runs standalone. Only then is admission
`None`. The owner key works and every declared plan capability is available.
As on an ordinary site, the site list alone sets the features.
