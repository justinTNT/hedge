module Server.Worker

open Fable.Core
open Fable.Core.JsInterop
open Hedge.Workers
open Hedge.Router
open Server.Env

[<ExportDefault>]
let exports = Hedge.Site.createWorker {
    Routes = fun request env ctx ->
        let e = env :?> Env
        // Identity lifecycle (/api/auth/{identities,disconnect,revert,activate}) — typed, generated dispatch
        // through the composed IdentityHttp module, which binds each write with its rule and limit. None (fall through)
        // for every other path, including the framework-owned /api/auth/* routes.
        match Server.ModuleServices.identityHttp e request ctx with
        | Some p -> Some p
        | None ->
        // C3: ModuleServices.dispatch binds each composed module's handler record from `env`
        // and composes their (Server.Env-free) dispatches — site-selected (justat vs ndct).
        match Server.ModuleServices.dispatch e request ctx with
        | Some p -> Some p
        | None -> Server.Meta.handleRequest request e
    Admin = Some (fun request env route ->
        Hedge.Admin.handleRequest Server.AdminConfig.adminConfig request (env :?> Env) route)
    OAuth = Some (fun env ->
        let e = env :?> Env
        { Secret = e.OAUTH_SECRET
          Providers = Map.ofList [
              "github", {| ClientId = e.GITHUB_CLIENT_ID; ClientSecret = e.GITHUB_CLIENT_SECRET |}
          ]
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
    // No path-mounts: the unified shell (Stage 2) hosts blog at /blog in-document, so
    // GET /blog[/*] falls through to the single-page-application asset fallback (the
    // shell's index.html — see wrangler.toml [assets] not_found_handling), which routes
    // blog in-SPA. /api/blog/* is still dispatched by Server.Routes above; live comments
    // ride the shared /api/events DO. Meta.fs reserves "blog" so it is never mistaken for
    // an article slug. (ndct composes no blog module, so /blog simply 404s→SPA there.)
    Mounts = []
    // C4: the default build composes blog (whose snapshot HTML uses "archive/"), so deny that
    // public prefix — even though capture is disabled here (no such keys written), it's the
    // correct policy. CP-D: this literal must equal Blog.Snapshots.privatePrefix. Unlike microblog
    // (which references it directly), this Worker is site-shared and ndct composes NO blog module,
    // so Blog.Snapshots isn't in scope in the ndct build — hence the literal, not the constant.
    BlobServing = { PrivatePrefixes = [ "archive/" ] }
    // No cron on articles (C6 alerts is idealist-only, on microblog).
    Scheduled = None
}
