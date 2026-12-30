# Joining the platform

A new app starts with `Hedge.Site.createWorker`. Leave it there for an
ordinary site. To join, make these three changes under `src/Server`.

## Declare the release

Add `PlatformConfig.fs`. The scaffold compiles it before `Env.fs`. Keep it
to data so the build can read it without loading the Worker.

```fsharp
module Server.PlatformConfig

type Plan = Free | Pro
type Capability = CatalogueExport

let platform : Hedge.Manifest.Config<Plan, Capability> =
    { Plans = [ Free, []; Pro, [ CatalogueExport ] ]
      PaymentArrangements = [ Hedge.Manifest.NoPayments ]
      SupportWindowDays = 90 }
```

The package name and version identify the app and release. Use a lowercase
slug for the package name. Fable gives us the case names. `CatalogueExport`
becomes `catalogue-export`. To rename a case without changing its public id,
pin the old slug on the new case. This works for plans and capabilities.

```fsharp
type Plan = Free | [<CompiledName("pro")>] Premium
type Capability = | [<CompiledName("catalogue-export")>] Download
```

## Wire the Worker

Add this field to the record in `Env.fs`.

```fsharp
    Caller: Hedge.Platform.Caller<PlatformConfig.Plan, PlatformConfig.Capability> option
```

In `Worker.fs`, keep the export attribute and the rest of the routes.
Replace the constructor line and the admin callback.

```fsharp
let exports = Hedge.Platform.createWorker PlatformConfig.platform AdminConfig.adminConfig <| fun admin -> {
    // ... Routes as before
    Admin = Some admin
    // ... other fields as before
}
```

Keep the direct call. The build writes `dist/manifest.json` from that same
declaration. The preview checks it against the running Worker.

## Gate a handler

```fsharp
let exportCatalogue (env: Env) =
    Hedge.Platform.requireCapability PlatformConfig.CatalogueExport env.Caller (fun caller ->
        sendCatalogue env caller.UserId)
```

Put the database work inside the callback. Hedge returns 401 for an anonymous
request and 403 for a caller without the grant. Read `env.Caller` directly
for optional access. An unknown plan means `caller.Plan = None` and no grants.

## Try it

Run `npm run dev:platform` in the app for the last plan, or
`npm run dev:platform -- free`. Open the printed owner, member or anonymous
link and try `/api/catalogue` in music. Ctrl-C drops the local data.

Without platform bindings the app runs standalone. Its own admin check
runs once per request. The owner gets every declared capability and no plan.
Uploads still check `X-Admin-Key` against `ADMIN_KEY`. The scaffold supplies
a local development key. Put titles, logo and slug in each site's Wrangler
vars. One build serves all sites.

The platform contracts still need to settle the trust bindings, signing
keys and rotation, session handling and how to hand off a release.
