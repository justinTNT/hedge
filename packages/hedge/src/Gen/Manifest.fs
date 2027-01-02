/// A site's composition: the modules gen-modules.json lists, and each one reflected.
module Gen.Manifest

open System
open System.IO
open System.Reflection
open Gen.Model

// ============================================================
// Module manifest (the site's composition)
// ============================================================

/// The root module — the app's own Models. Always present; other modules are
/// mounted alongside it via gen-modules.json.
let rootModule =
    { Assembly = "Models"; Namespace = "Models"; TablePrefix = ""; RoutePrefix = ""
      HandlerNs = "Server.Handlers"; NamePrefix = ""; Owned = false; SurfaceDir = "" }

/// Read a content module's fixed identity from its own module.json — the single
/// source of truth for its prefixes, so its generated surface is host-invariant
/// (no host can supply different prefixes). `dir` is the module path relative to
/// the app dir (e.g. "../../packages/modules/blog").
let readModuleManifest (dir: string) : GenModule =
    let doc = Text.Json.JsonDocument.Parse(File.ReadAllText (Path.Combine(dir, "module.json")))
    let el = doc.RootElement
    let str name dflt = match el.TryGetProperty(name: string) with true, v -> v.GetString() | _ -> dflt
    { Assembly = str "assembly" "Models"
      Namespace = str "namespace" "Models"
      TablePrefix = str "tablePrefix" ""
      RoutePrefix = str "routePrefix" ""
      HandlerNs = str "handlerNs" "Server.Handlers"
      NamePrefix = str "namePrefix" ""
      Owned = true
      SurfaceDir = dir }

/// Read the site's composition from gen-modules.json (in the app dir) if present,
/// else just the root module (byte-identical to the pre-modules single-app path).
/// New composition-list format — each entry is one of:
///   { "identity": true[, "assembly", "namespace"] }  -> the shared identity/root base
///   { "module": "../../packages/modules/blog"[, "primary": true] } -> a module ref,
///        expanded from that module's module.json (its fixed prefixes)
/// The legacy explicit-field format ({ assembly, namespace, tablePrefix, ... }) is
/// still accepted for one-off apps that inline their module.
let readModules () : GenModule list =
    // HEDGE_SITE selects a per-site manifest (gen-modules.<site>.json) when one exists,
    // so sites with different module sets (e.g. ndct = articles-only vs justat =
    // articles + blog) each generate their own Routes/schema. Falls back to the
    // shared gen-modules.json (the superset, used by dev and by uniform apps).
    let site = System.Environment.GetEnvironmentVariable "HEDGE_SITE"
    let sitePath = if System.String.IsNullOrEmpty site then "" else sprintf "gen-modules.%s.json" site
    let path = if sitePath <> "" && File.Exists sitePath then sitePath else "gen-modules.json"
    if not (File.Exists path) then [ rootModule ]
    else
        let doc = Text.Json.JsonDocument.Parse(File.ReadAllText path)
        [ for el in doc.RootElement.EnumerateArray() ->
            let str name dflt = match el.TryGetProperty(name: string) with true, v -> v.GetString() | _ -> dflt
            let has name = match el.TryGetProperty(name: string) with true, _ -> true | _ -> false
            if has "module" then
                readModuleManifest (str "module" "")
            elif has "identity" then
                { rootModule with Assembly = str "assembly" "Models"; Namespace = str "namespace" "Models" }
            else
                // Legacy explicit-field entry (inline module, e.g. a one-off app).
                { Assembly = str "assembly" "Models"
                  Namespace = str "namespace" "Models"
                  TablePrefix = str "tablePrefix" ""
                  RoutePrefix = str "routePrefix" ""
                  HandlerNs = str "handlerNs" "Server.Handlers"
                  NamePrefix = str "namePrefix" ""
                  Owned = false
                  SurfaceDir = "" } ]

// ============================================================
// Reflect one module (shared by the module-emit and site-emit passes)
// ============================================================

/// Reflect a module over its Models assembly, baking in its prefixes.
let reflectModule (m: GenModule) =
    let asm = Assembly.Load(m.Assembly)
    let domainTypes = discoverDomainTypes m.Namespace asm
    // WS types collide across modules (both have NewCommentEvent), so carry
    // each module's NamePrefix for identifier disambiguation.
    let wsTypes = discoverWsTypes m.Namespace asm |> List.map (fun t -> t, m.NamePrefix)
    let endpoints = discoverApiModules m.Namespace m.NamePrefix asm m.RoutePrefix m.HandlerNs
    refuseRulesOutsideRequests m.Namespace asm (endpoints |> List.choose (fun ep -> ep.RequestType))
    let metas = domainTypes |> List.map reflectToParsedType |> List.map (computeMeta m.TablePrefix)
    domainTypes, wsTypes, endpoints, metas
