module Content.Server.Preview

// Social previews, the part every content host repeats. Crawlers (Facebook, Slack, iMessage,
// Twitter) don't run JavaScript, so they only see the page shell: a host claims its content
// pages before the shell fallback and serves the shell with one set of preview tags in its head.
//
// Which addresses get a card, and what an item's card says, stay with the host: unfurl metadata
// is policy. What is here is how a card is written: the shell, the rewrite, the escaping, the
// site's own card from its settings, and the common shape of an article's card.

open Fable.Core
open Hedge.Workers

/// The page shell for this request, as the Worker serves it (under Hedge.Site it arrives dressed
/// with the site's settings).
[<Emit("$0.ASSETS.fetch($1)")>]
let shell (env: obj) (request: WorkerRequest) : JS.Promise<WorkerResponse> = jsNative

/// Streaming rewrite of the shell: retitle, strip any og:/twitter: meta already there (Open Graph
/// takes the FIRST occurrence per property), then append the given tags — yielding exactly one
/// social-preview set.
[<Emit("new HTMLRewriter().on('title', { element(e) { e.setInnerContent($1) } }).on('meta[property^=\"og:\"]', { element(e) { e.remove() } }).on('meta[name^=\"twitter:\"]', { element(e) { e.remove() } }).on('head', { element(e) { e.append($2, { html: true }) } }).transform($0)")>]
let withTags (response: WorkerResponse) (title: string) (headHtml: string) : WorkerResponse = jsNative

/// Titles routinely contain & and quotes; unescaped they break the head.
[<Emit("String($0).replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;').replace(/\"/g, '&quot;')")>]
let esc (s: string) : string = jsNative

/// The prefix is stripped before dispatch, so a canonical URL has to be rebuilt from the env or
/// a sub-path deployment advertises URLs that 404.
[<Emit("$0.BASE_PATH || ''")>]
let basePath (env: obj) : string = jsNative

/// A site setting, as the Worker has it for this request (the site's vars over the package's defaults).
[<Emit("$0[$1] || ''")>]
let setting (env: obj) (name: string) : string = jsNative

[<Emit("new URL($0).origin")>]
let originOf (url: string) : string = jsNative

/// Per-tenant without another config knob: one worker serves one host.
[<Emit("new URL($0).hostname")>]
let hostOf (url: string) : string = jsNative

/// A teaser or an extract is a TipTap document, not a string — walk it for text nodes so raw
/// JSON never reaches og:description. Falls back to the value as-is for rows that predate
/// rich content.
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
let plainText (s: string) : string = jsNative

let truncate (n: int) (s: string) =
    if s.Length <= n then s else s.[.. n - 1].TrimEnd() + "…"

/// og:image must be an absolute URL for crawlers; the stored value is a root-relative "/blobs/…"
/// path (or an absolute external URL). Prefix relative paths with this request's origin — blobs
/// serve at the root, so no base path applies. Absolute and protocol-relative URLs pass through.
let absoluteImage (reqUrl: string) (src: string) : string =
    if src.StartsWith("/") && not (src.StartsWith("//")) then originOf reqUrl + src else src

/// One `<meta property=…>` tag, escaped.
let property (name: string) (content: string) : string =
    sprintf """<meta property="%s" content="%s">""" name (esc content)

/// The site's own preview card: what a link to the front page, or to an address that is no
/// item, unfurls as. og:image and og:url are absolute, since crawlers do not resolve relative
/// ones: the origin is the site's SITE_ORIGIN when it names one, else this request's.
let siteTags (request: WorkerRequest) (env: obj) : string =
    let title = setting env "SITE_TITLE"
    let origin = match setting env "SITE_ORIGIN" with "" -> originOf request.url | named -> named.TrimEnd('/')
    let basePath = basePath env
    let image = sprintf "%s%s%s" origin basePath (setting env "SITE_LOGO")
    let description = setting env "SITE_DESCRIPTION"
    let twitter name content = sprintf """<meta name="%s" content="%s">""" name (esc content)
    [ yield property "og:site_name" title
      yield property "og:title" title
      yield property "og:type" "website"
      yield property "og:url" (sprintf "%s%s/" origin basePath)
      yield property "og:image" image
      if description <> "" then yield property "og:description" description
      yield twitter "twitter:card" "summary_large_image"
      yield twitter "twitter:title" title
      yield twitter "twitter:image" image
      if description <> "" then yield twitter "twitter:description" description ]
    |> String.concat "\n    "

/// The shell with the site's own card.
let site (request: WorkerRequest) (env: obj) : JS.Promise<WorkerResponse> =
    promise {
        let! page = shell env request
        return withTags page (setting env "SITE_TITLE") (siteTags request env)
    }

/// An article's card. `extra` is any further tags the host adds (a publisher's page, say): they
/// go after the image and before the twitter title.
let articleTags (siteName: string) (title: string) (description: string) (image: string option) (url: string)
                (extra: string list) : string =
    [ yield property "og:type" "article"
      yield property "og:site_name" siteName
      yield property "og:title" title
      yield property "og:url" url
      if description <> "" then yield property "og:description" description
      match image with
      | Some src ->
          yield property "og:image" src
          // Without this the card renders as a thumbnail strip, not a banner.
          yield """<meta name="twitter:card" content="summary_large_image">"""
      | None ->
          yield """<meta name="twitter:card" content="summary">"""
      yield! extra
      yield sprintf """<meta name="twitter:title" content="%s">""" (esc title)
      if description <> "" then
          yield sprintf """<meta name="twitter:description" content="%s">""" (esc description) ]
    |> String.concat "\n    "
