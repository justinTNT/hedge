module Server.Worker

open Fable.Core
open Fable.Core.JsInterop
open Hedge.Workers
open Hedge.Router
open Server.Env

let private authRoutes (request: WorkerRequest) (env: Env) (ctx: ExecutionContext) : JS.Promise<WorkerResponse> option =
    let route = parseRoute request
    match route with
    // Browser-OAuth login handoff: the same-site return (mints a one-time code → deeplink), kept hand-wired
    // because it 302-redirects to the app deeplink (not a JSON contract). The bearer bootstrap/me/exchange/
    // signout JSON routes are now the composed MobileHttp dispatch (Server.ModuleServices.mobileHttp below).
    | GET path when matchPath "/api/mobile/return" path = Some (Exact "/api/mobile/return") ->
        Some (Server.Handlers.mobileReturn request env)
    // Bearer-authorized native comment-image upload — kept hand-wired (multipart, not a JSON contract).
    | POST path when matchPath "/api/mobile/blobs" path = Some (Exact "/api/mobile/blobs") ->
        Some (Server.Handlers.mobileBlobUpload request env)
    // darwin.news rhyming — a bespoke route over the composed blog module's tables,
    // deliberately hand-written (not a reflected/gen endpoint).
    | GET path when matchPath "/api/rhymes" path = Some (Exact "/api/rhymes") ->
        Some (Server.Handlers.getRhymes env)
    // Source-page archive (C4): capture is now the reflected blog endpoint POST
    // /api/blog/snapshot (dispatched via Server.ModuleServices below); only the raw-HTML
    // reference serve is mounted here, isolated in a CSP sandbox by the blog module over its
    // Services. (Justat mounts no /archive route — capture disabled there.)
    | GET path when path.StartsWith("/archive/") ->
        Some (Blog.Snapshots.serveArchive (path.Substring(9)) (Server.ModuleServices.blog env request))
    // NB: blocking raw /blobs/archive/* is NOT done here — authRoutes runs inside
    // config.Routes, which the framework reaches AFTER its own /blobs/ handler, so a guard
    // here is unreachable. The block lives in the framework blob route (Router.fs), before
    // generic serving; /archive/<id> above is the only sanctioned (sandboxed) path.
    //
    // Composed-module HTTP dispatch (each write bound with its rule and limit), each returning None (fall through) for
    // paths it doesn't own: the mobile bearer-session routes (/api/mobile/{bootstrap,me,exchange,signout})
    // then the identity lifecycle (/api/auth/{identities,disconnect,revert,activate}). Everything else —
    // including the framework-owned /api/auth/* and /api/mobile/return handled above — falls through.
    | _ ->
        match Server.ModuleServices.mobileHttp env request ctx with
        | Some p -> Some p
        | None -> Server.ModuleServices.identityHttp env request ctx

/// The pages this site mounts beside the blog. Any further one is site-selected (idealist's curator
/// page), as the dispatch is.
let private mounts : Mount list =
    { On = OnPath "/rhymes"; Shell = "/rhyming.html"; When = fun _ -> true } :: Server.ModuleServices.mounts

/// The first path segment of each, which is therefore no item's address.
let private mountedSegments : Set<string> =
    mounts |> List.choose (fun m -> match m.On with OnPath p -> Some (p.TrimStart('/')) | OnHost _ -> None) |> Set.ofList

[<ExportDefault>]
let exports = Hedge.Site.createWorker {
    Routes = fun request env ctx ->
        let e = env :?> Env
        match authRoutes request e ctx with
        | Some p -> Some p
        | None ->
        // After the API routes, before the framework's SPA fallback: the blog's pages get the
        // shell with their preview tags (an item's own, else the site's); everything else falls through.
        // C3/C6: the composed site dispatch is site-selected in Server.ModuleServices (default =
        // blog only; idealist = blog + alerts), so this Worker stays site-agnostic.
        match Server.ModuleServices.dispatch e request ctx with
        | Some p -> Some p
        | None -> Server.Meta.handleRequest mountedSegments request e
    Admin = Some (fun request env route ->
        Hedge.Admin.handleRequest Server.AdminConfig.adminConfig request (env :?> Env) route)
    OAuth = Some (fun env ->
        let e = env :?> Env
        { Secret = e.OAUTH_SECRET
          // Bespoke (non-OIDC).
          Providers = Map.ofList [
              "github", {| ClientId = e.GITHUB_CLIENT_ID; ClientSecret = e.GITHUB_CLIENT_SECRET |}
          ]
          // Config-driven OIDC (presets carry endpoints/claims; a site adds an IdP by config, no code).
          OidcProviders = Map.ofList [
              "google",    { Hedge.Oidc.Preset = Some "google";    Issuer = None; AuthorizeUrl = None; TokenUrl = None; UserinfoUrl = None; Scopes = None; ClientId = e.GOOGLE_CLIENT_ID;    ClientSecret = e.GOOGLE_CLIENT_SECRET }
              "microsoft", { Hedge.Oidc.Preset = Some "microsoft"; Issuer = None; AuthorizeUrl = None; TokenUrl = None; UserinfoUrl = None; Scopes = None; ClientId = e.MICROSOFT_CLIENT_ID; ClientSecret = e.MICROSOFT_CLIENT_SECRET }
              "linkedin",  { Hedge.Oidc.Preset = Some "linkedin";  Issuer = None; AuthorizeUrl = None; TokenUrl = None; UserinfoUrl = None; Scopes = None; ClientId = e.LINKEDIN_CLIENT_ID;  ClientSecret = e.LINKEDIN_CLIENT_SECRET }
          ]
          ResolveIdentity = Server.Handlers.resolveIdentity
          OnOAuthComplete = Server.Handlers.onOAuthComplete
          SendEmail =
            Hedge.Email.selectSender
                {| Provider = e.EMAIL_PROVIDER; From = e.EMAIL_FROM
                   ResendKey = e.RESEND_API_KEY
                   MailgunKey = e.MAILGUN_API_KEY; MailgunDomain = e.MAILGUN_DOMAIN
                   SesId = e.AWS_SES_ACCESS_KEY_ID; SesSecret = e.AWS_SES_SECRET_ACCESS_KEY; SesRegion = e.AWS_SES_REGION |} })
    // Signed guest cookies (independent of OAuth), bound per request so the audience is the host: the
    // identity module's policy over this site's Services, the same one its routes and the content
    // modules' guest checks are made with.
    GuestSession = Some (fun env request -> Identity.Services.guests (Server.IdentityConfig.identity (env :?> Env)) request)
    AllowGuestUploads = true
    // darwin.news/rhymes: a second view over the same items, paired by rhyme-* tags.
    Mounts = mounts
    // C4: blog snapshot HTML lives under the blog feature's own private prefix — never served
    // through the public /blobs/ route (only via the sandboxed /archive/<id> feature route).
    // CP-D: the prefix is owned by the feature (Blog.Snapshots.privatePrefix), not a literal here.
    BlobServing = { PrivatePrefixes = [ Blog.Snapshots.privatePrefix ] }
    // C6: site-selected in Server.ModuleServices — idealist runs the alerts cron; every other
    // microblog tenant resolves to None (inert). Fires only with an [env.<site>.triggers] crons block.
    Scheduled = Server.ModuleServices.scheduled
}
