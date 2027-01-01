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

Put site defaults in the optional `hedge` object in `package.json`. Calendar
starts with entry images enabled and leaves the theme slug and logo empty.

```json
{
  "hedge": { "features": ["entryImages"], "slug": "", "logo": "" }
}
```

Music sets only `"hedge": { "features": ["catalogueDownload"] }`. Omitted
fields default to no features, the package name for the slug and
`/public/logo.png` for the logo. Keep `displayName` at the top level.
The owner's `SITE_FEATURES` comma list replaces the default. An empty string clears it.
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

## Keep your own visitor sign-in

Calendar declares `[ Hedge.Manifest.AppOwn; Hedge.Manifest.OwnerOnly ]`.
In `app-own`, keep the guest cookie, providers, identity handlers and admin
allowlist. The public page shows the active Hedge identity even when the
same browser can open the platform owner's admin. The assertion never
supplies the identity that owns a personal entry.

In `owner-only`, Hedge closes `/api/auth/*` and `/api/blobs/guest`.
You still own your content routes. Calendar checks
`env.Instance.Admission = Some Hedge.Manifest.OwnerOnly` to use
`Content.Server.Viewer.guestOnly`. With that viewer nobody is signed in, so
the module's own rule for a write (`Calendar.Composition`) answers 401
before it reads a body. It skips identity commands and the badge when
`Hedge.Tenant.ownerOnly` is true. Public events remain visible.

For guest images that depend on a feature, leave the automatic
`AllowGuestUploads` route off and handle the POST in your dispatch.

```fsharp
| POST "/api/blobs/guest" ->
    Some (Hedge.Platform.requireFeature "entryImages" env.Instance (fun () ->
        guestUpload (Identity.Services.require (Server.IdentityConfig.identity env)) env.BLOBS request))
```

`Hedge.Router.guestUpload` checks the guest before reading the form.
Enable the matching editor control during client startup.

```fsharp
Client.RichText.configureGuestUploads Chrome.basePath (Hedge.Tenant.hasFeature "entryImages")
```

This setting controls new guest uploads. Existing images still render.
Anyone who knows a public blob URL can read it, even for an image used
in a personal entry.

The router must preserve the visitor's scheme, host, port, path and query.
Use `Hedge.Router.isHttps request` for the managed guest cookie. Register
each provider callback at the public origin plus the site's `BASE_PATH`
and `/api/auth/<provider>/callback`. Keep guest and OAuth secrets separate
and unique to each site.

Choose a mount that does not match the first segment of an app route.
With `BASE_PATH=/auth`, Hedge treats `/auth/claim` as already mounted and
the client strips `/auth`, so the visitor never reaches the claim page.
Calendar needs root routes too. A prefix-only router misses the provider links under `/api/auth/` and uploaded images under `/blobs/`.

Try `npm run dev:platform -- pro app-own` in calendar. The local preview
generates disposable signing secrets and prints stub email links to its
terminal. Open a link in the browser that requested it and choose an
identity. Use the owner link in the same browser to approve a request.
