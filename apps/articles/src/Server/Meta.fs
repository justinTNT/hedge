/// Open Graph tags for social previews. Crawlers don't run JS, so they only see
/// the static SPA shell; this claims article URLs before the SPA fallback and
/// injects per-article tags. App-level on purpose — unfurl metadata is policy.
module Server.Meta

open Fable.Core
open Fable.Core.JsInterop
open Hedge.Workers
open Hedge.Router
open Server.Env
open Content.Server

/// Paths the SPA owns that are not articles. "blog" is reserved so the unified shell's
/// blog mount (/blog[/*]) is never treated as an article slug — it falls through to the
/// single-page-application fallback, which the shell routes to the hosted blog module.
let private reserved = set [ "new"; "feed"; "api"; "blobs"; "public"; "admin"; "auth"; "blog" ]

/// Serve the SPA shell with per-article Open Graph tags for a single-segment
/// path that resolves to an article. None for everything else. The shell carries the site's
/// own tags (baked by vite for the homepage); Preview.withTags strips those, so an article's
/// share does not show the homepage's title, url and logo.
let handleRequest (request: WorkerRequest) (env: Env) : JS.Promise<WorkerResponse> option =
    match parseRoute request with
    | GET path ->
        let segments =
            path.Split('/')
            |> Array.filter (fun s -> s <> "")
            |> Array.toList
        match segments with
        | [ idOrSlug ] when not (Set.contains idOrSlug reserved) && not (idOrSlug.Contains ".") ->
            Some (promise {
                let stmt = bind (env.DB.prepare Articles.Sql.postMetaBySlugOrId) [| box idOrSlug; box idOrSlug |]
                let! result = stmt.all()
                let! shell = Preview.shell (box env) request
                if result.results.Length = 0 then
                    return shell
                else
                    let row = result.results.[0]
                    let title = rowStr row "title"
                    let description =
                        rowStrOpt row "teaser"
                        |> Option.map (Preview.plainText >> Preview.truncate 200)
                        |> Option.defaultValue ""
                    let image = rowStrOpt row "image" |> Option.map (Preview.absoluteImage request.url)
                    let slug = rowStrOpt row "slug" |> Option.defaultValue (rowStr row "id")
                    let canonical =
                        sprintf "%s%s/%s" (Preview.originOf request.url) (Preview.basePath (box env)) slug
                    return Preview.withTags shell title
                            (Preview.articleTags (Preview.hostOf request.url) title description image canonical [])
            })
        | _ -> None
    | _ -> None
