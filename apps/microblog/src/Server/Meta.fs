/// Open Graph tags for social previews.
///
/// Crawlers (Facebook, Slack, iMessage, Twitter) don't run JavaScript, so they
/// only ever see the static SPA shell: the site title and an empty <div id="app">.
/// This module claims the blog's pages before the SPA fallback and puts preview tags
/// into the shell it serves: an item's own for an item's address, the site's for the
/// front page, a tag page, or an address that is no item.
///
/// App-level on purpose — unfurl metadata is policy, not framework protocol.
module Server.Meta

open Fable.Core
open Fable.Core.JsInterop
open Hedge.Workers
open Hedge.Router
open Server.Env
open Content.Server

/// Facebook Page attribution, per tenant — unlike og:site_name this can't be
/// derived from the host, since each site would need its own Page. Absent on
/// sites without one, which then emit no attribution tags at all.
[<Emit("$0.FB_PAGE_URL || ''")>]
let private fbPageUrlOf (env: obj) : string = jsNative

[<Emit("$0.FB_PAGE_ID || ''")>]
let private fbPageIdOf (env: obj) : string = jsNative

/// Paths the SPA owns that are not items. Mirrors Handlers.reservedSlugs, which
/// already refuses to mint a slug colliding with any of these. The pages this site mounts
/// (/rhymes, and idealist's /curator) are not listed here: the Worker hands them in.
let private reserved = set [ "tag"; "new"; "feed"; "api"; "blobs"; "public"; "admin"; "archive" ]

/// Facebook resolves the domain to a Page for its "About this content" panel. A Page that later
/// vanishes degrades to today's behaviour: the panel reports it couldn't find one. Nothing
/// user-facing breaks.
let private publisherTags (env: obj) : string list =
    [ match fbPageUrlOf env with "" -> () | url -> yield Preview.property "article:publisher" url
      match fbPageIdOf env with "" -> () | id -> yield Preview.property "fb:pages" id ]

// ---- Route handling ----

/// Serve the SPA shell with preview tags, for the blog's pages: a single-segment path that
/// resolves to an item gets that item's; the front page, a tag page and a single segment that is
/// no item get the site's. Returns None for everything else (`mounted` is the first segment of
/// each page the site mounts), so the framework handles it unchanged — only item URLs pay for
/// the lookup.
let handleRequest (mounted: Set<string>) (request: WorkerRequest) (env: Env) : JS.Promise<WorkerResponse> option =
    match parseRoute request with
    | GET path ->
        let segments =
            path.Split('/')
            |> Array.filter (fun s -> s <> "")
            |> Array.toList
        match segments with
        | [] | [ "tag"; _ ] -> Some (Preview.site request (box env))
        | [ idOrSlug ] when not (Set.contains idOrSlug reserved) && not (Set.contains idOrSlug mounted)
                            && not (idOrSlug.Contains ".") ->
            Some (promise {
                let stmt = bind (env.DB.prepare Sql.itemMetaBySlugOrId) [| box idOrSlug; box idOrSlug |]
                let! result = stmt.all()
                if result.results.Length = 0 then
                    return! Preview.site request (box env)
                else
                    let! shell = Preview.shell (box env) request
                    let row = result.results.[0]
                    let title = rowStr row "title"
                    let description =
                        rowStrOpt row "extract"
                        |> Option.map (Preview.plainText >> Preview.truncate 200)
                        |> Option.defaultValue ""
                    let image = rowStrOpt row "image" |> Option.map (Preview.absoluteImage request.url)
                    let slug = rowStrOpt row "slug" |> Option.defaultValue (rowStr row "id")
                    let canonical =
                        sprintf "%s%s/%s" (Preview.originOf request.url) (Preview.basePath (box env)) slug
                    return Preview.withTags shell title
                            (Preview.articleTags (Preview.hostOf request.url) title description image canonical
                                                 (publisherTags (box env)))
            })
        | _ -> None
    | _ -> None
