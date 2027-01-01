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

// ---- Cloudflare / JS primitives ----

[<Emit("$0.ASSETS.fetch($1)")>]
let private assetShell (env: obj) (request: WorkerRequest) : JS.Promise<WorkerResponse> = jsNative

/// Streaming rewrite of the shell: retitle, strip any og:/twitter: meta already there (Open Graph
/// takes the FIRST occurrence per property), then append the given tags — yielding exactly one
/// social-preview set.
[<Emit("new HTMLRewriter().on('title', { element(e) { e.setInnerContent($1) } }).on('meta[property^=\"og:\"]', { element(e) { e.remove() } }).on('meta[name^=\"twitter:\"]', { element(e) { e.remove() } }).on('head', { element(e) { e.append($2, { html: true }) } }).transform($0)")>]
let private rewriteHead (response: WorkerResponse) (title: string) (headHtml: string) : WorkerResponse = jsNative

/// Titles routinely contain & and quotes; unescaped they break the head.
[<Emit("String($0).replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;').replace(/\"/g, '&quot;')")>]
let private esc (s: string) : string = jsNative

/// The prefix is stripped before dispatch, so the canonical URL has to be
/// rebuilt from the env or a sub-path deployment advertises URLs that 404.
[<Emit("$0.BASE_PATH || ''")>]
let private basePathOf (env: obj) : string = jsNative

/// Facebook Page attribution, per tenant — unlike og:site_name this can't be
/// derived from the host, since each site would need its own Page. Absent on
/// sites without one, which then emit no attribution tags at all.
[<Emit("$0.FB_PAGE_URL || ''")>]
let private fbPageUrlOf (env: obj) : string = jsNative

[<Emit("$0.FB_PAGE_ID || ''")>]
let private fbPageIdOf (env: obj) : string = jsNative

[<Emit("new URL($0).origin")>]
let private originOf (url: string) : string = jsNative

/// Per-tenant without another config knob: one worker serves one host.
[<Emit("new URL($0).hostname")>]
let private hostOf (url: string) : string = jsNative

/// Extract is a TipTap document, not a string — walk it for text nodes so raw
/// JSON never reaches og:description. Falls back to the value as-is for rows
/// that predate rich content.
[<Emit("""(function (s) {
  try {
    return (function walk(n) {
      if (!n) return '';
      if (n.type === 'text') return n.text || '';
      if (Array.isArray(n.content)) return n.content.map(walk).join(' ');
      return '';
    })(JSON.parse(s)).replace(/\s+/g, ' ').trim();
  } catch (e) { return String(s).replace(/\s+/g, ' ').trim(); }
})($0)""")>]
let private plainText (s: string) : string = jsNative

// ---- Tag building ----

let private truncate (n: int) (s: string) =
    if s.Length <= n then s else s.[.. n - 1].TrimEnd() + "…"

/// og:image must be an absolute URL for crawlers; the stored value is a root-relative "/blobs/…"
/// path (or an absolute external URL). Prefix relative paths with this request's origin — blobs
/// serve at the root, so no base path applies. Absolute and protocol-relative URLs pass through.
let private absoluteImage (reqUrl: string) (src: string) : string =
    if src.StartsWith("/") && not (src.StartsWith("//")) then originOf reqUrl + src else src

/// Paths the SPA owns that are not items. Mirrors Handlers.reservedSlugs, which
/// already refuses to mint a slug colliding with any of these. The pages this site mounts
/// (/rhymes, and idealist's /curator) are not listed here: the Worker hands them in.
let private reserved = set [ "tag"; "new"; "feed"; "api"; "blobs"; "public"; "admin"; "archive" ]

/// A site setting, as the Worker has it for this request (the site's vars over the package's defaults).
[<Emit("$0[$1] || ''")>]
let private setting (env: obj) (name: string) : string = jsNative

/// The site's own preview card: what a link to the front page, a tag page, or an address that is
/// no item unfurls as. og:image and og:url are absolute, since crawlers do not resolve relative
/// ones: the origin is the site's SITE_ORIGIN when it names one, else this request's. (The build
/// used to write these tags into index.html, which took a build per site.)
let private siteTags (request: WorkerRequest) (env: obj) : string =
    let title = setting env "SITE_TITLE"
    let origin = match setting env "SITE_ORIGIN" with "" -> originOf request.url | named -> named.TrimEnd('/')
    let basePath = basePathOf env
    let image = sprintf "%s%s%s" origin basePath (setting env "SITE_LOGO")
    let description = setting env "SITE_DESCRIPTION"
    let og prop content = sprintf """<meta property="%s" content="%s">""" prop (esc content)
    let twitter name content = sprintf """<meta name="%s" content="%s">""" name (esc content)
    [ yield og "og:site_name" title
      yield og "og:title" title
      yield og "og:type" "website"
      yield og "og:url" (sprintf "%s%s/" origin basePath)
      yield og "og:image" image
      if description <> "" then yield og "og:description" description
      yield twitter "twitter:card" "summary_large_image"
      yield twitter "twitter:title" title
      yield twitter "twitter:image" image
      if description <> "" then yield twitter "twitter:description" description ]
    |> String.concat "\n    "

let private metaTags (siteName: string) (fbPageUrl: string) (fbPageId: string) (title: string) (description: string) (image: string option) (url: string) =
    let tag prop content = sprintf """<meta property="%s" content="%s">""" prop (esc content)
    [ yield tag "og:type" "article"
      yield tag "og:site_name" siteName
      yield tag "og:title" title
      yield tag "og:url" url
      if description <> "" then yield tag "og:description" description
      match image with
      | Some src ->
          yield tag "og:image" src
          // Without this the card renders as a thumbnail strip, not a banner.
          yield """<meta name="twitter:card" content="summary_large_image">"""
      | None ->
          yield """<meta name="twitter:card" content="summary">"""
      // Facebook resolves the domain to a Page for its "About this content"
      // panel. A Page that later vanishes degrades to today's behaviour: the
      // panel reports it couldn't find one. Nothing user-facing breaks.
      if fbPageUrl <> "" then yield tag "article:publisher" fbPageUrl
      if fbPageId <> "" then yield sprintf """<meta property="fb:pages" content="%s">""" (esc fbPageId)
      yield sprintf """<meta name="twitter:title" content="%s">""" (esc title)
      if description <> "" then
          yield sprintf """<meta name="twitter:description" content="%s">""" (esc description) ]
    |> String.concat "\n    "

// ---- Route handling ----

/// Serve the SPA shell with preview tags, for the blog's pages: a single-segment path that
/// resolves to an item gets that item's; the front page, a tag page and a single segment that is
/// no item get the site's. Returns None for everything else (`mounted` is the first segment of
/// each page the site mounts), so the framework handles it unchanged — only item URLs pay for
/// the lookup.
let handleRequest (mounted: Set<string>) (request: WorkerRequest) (env: Env) : JS.Promise<WorkerResponse> option =
    let withSiteTags () =
        promise {
            let! shell = assetShell (box env) request
            return rewriteHead shell (setting (box env) "SITE_TITLE") (siteTags request (box env))
        }
    match parseRoute request with
    | GET path ->
        let segments =
            path.Split('/')
            |> Array.filter (fun s -> s <> "")
            |> Array.toList
        match segments with
        | [] | [ "tag"; _ ] -> Some (withSiteTags ())
        | [ idOrSlug ] when not (Set.contains idOrSlug reserved) && not (Set.contains idOrSlug mounted)
                            && not (idOrSlug.Contains ".") ->
            Some (promise {
                let stmt = bind (env.DB.prepare Sql.itemMetaBySlugOrId) [| box idOrSlug; box idOrSlug |]
                let! result = stmt.all()
                if result.results.Length = 0 then
                    return! withSiteTags ()
                else
                    let! shell = assetShell (box env) request
                    let row = result.results.[0]
                    let title = rowStr row "title"
                    let description =
                        rowStrOpt row "extract"
                        |> Option.map (plainText >> truncate 200)
                        |> Option.defaultValue ""
                    let image = rowStrOpt row "image" |> Option.map (absoluteImage request.url)
                    let slug = rowStrOpt row "slug" |> Option.defaultValue (rowStr row "id")
                    let canonical =
                        sprintf "%s%s/%s" (originOf request.url) (basePathOf (box env)) slug
                    return rewriteHead shell title
                            (metaTags (hostOf request.url) (fbPageUrlOf (box env)) (fbPageIdOf (box env))
                                      title description image canonical)
            })
        | _ -> None
    | _ -> None
