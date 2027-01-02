/// Open Graph tags for social previews. Crawlers don't run JS, so they only see
/// the static SPA shell; this claims the site's content pages before the SPA fallback and
/// puts preview tags into the shell it serves: an article's own for an article's address,
/// the site's for the front page, the blog mount, or an address that is no article.
/// App-level on purpose — unfurl metadata is policy.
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

/// Serve the SPA shell with preview tags: a single-segment path that resolves to an article
/// gets that article's; the front page, the blog mount's pages and a single segment that is
/// no article get the site's. None for everything else, so the framework handles it unchanged
/// and only article URLs pay for the lookup. (The build used to write the site's tags into
/// index.html, which took a build per site.)
let handleRequest (request: WorkerRequest) (env: Env) : JS.Promise<WorkerResponse> option =
    match parseRoute request with
    | GET path ->
        let segments =
            path.Split('/')
            |> Array.filter (fun s -> s <> "")
            |> Array.toList
        match segments with
        | [] -> Some (Preview.site request (box env))
        | "blog" :: rest when rest |> List.forall (fun s -> not (s.Contains ".")) ->
            Some (Preview.site request (box env))
        | [ idOrSlug ] when not (Set.contains idOrSlug reserved) && not (idOrSlug.Contains ".") ->
            Some (promise {
                let stmt = bind (env.DB.prepare Articles.Sql.postMetaBySlugOrId) [| box idOrSlug; box idOrSlug |]
                let! result = stmt.all()
                if result.results.Length = 0 then
                    return! Preview.site request (box env)
                else
                    let! shell = Preview.shell (box env) request
                    let row = result.results.[0]
                    let title = rowStr row "title"
                    let description =
                        rowStrOpt row "teaser"
                        |> Option.map (PlainText.ofRichText >> Preview.truncate 200)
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
