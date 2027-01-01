# Hedge request and admin boundaries

## Generated private GET handlers

Existing GET handlers retain their signatures. A models endpoint can opt in to
the actual request and execution context:

```fsharp
module GetAccess =
    type Response = { CanReview:bool }
    let requestContext = true
    let endpoint : Get<Response> = Get "/api/access"
```

A generated route has one shape, whoever owns the endpoint: a `RouteContract`
(a `Handlers` record with a delegate per endpoint, and a `dispatch` over it)
that an authored `Composition.bind` fills once. A module's is
`Blog.RouteContract`, bound over its `Services`; an app's own endpoints are
`Server.RouteContract`, bound over its `Env` in `Server.Composition`. The
site's generated `Server.Routes.dispatch` takes one bound record for each and
tries them in order.

With `requestContext`, a delegate receives `request ctx` after its ordinary
arguments, including the unit argument of a parameterless GET. An app's own
handler in `Server.Handlers` takes `request env ctx` there, and its line in
`Server.Composition` closes it over `env`. `Get`, `GetBy`, `GetQuery` and
`GetByQuery` support this opt-in; POST already receives request/context.

Define actual nested `Request`/`Response` records where the generator discovers
them. Shared nested DTOs can be referenced by those records. Use lists for
collection DTOs supported by the codec. A handler answers with its declared
`Response` through the endpoint's generated encoder:
`return answer Encode.accessResponse { CanReview = true }`. That is the typed
way, and what the client's generated decoder reads. A handler still returns a
`WorkerResponse`, so a refusal, a redirect, a cookie or a stream is made
directly; JSON spelt by hand for a 200 is not. No authentication policy is inferred
from `requestContext`; the handler/host must enforce it.

A POST that carries a body says who may send it, and how much, where its
handler is bound: `Hedge.Access.bind rule maxBytes handle`. A module does this
in its `Composition`; a one-off app in `Server.Handlers`, as a value made from
`env` (`let createPost (env: Env) : Hedge.Access.Bound<CreatePost.Request>`).
Generated routing takes nothing else for such an endpoint, so every one is
answered in the same order:

1. the rule is asked of the request alone (its headers, its cookie): a caller
   it refuses gets a 401 or 403 before any of the body is read;
2. the body is read up to `maxBytes`: more is a 413;
3. the body is decoded: one that does not decode is a 400;
4. the rule is asked once more, because the sender decides how long a body
   takes to arrive: a caller who lost the right meanwhile is refused;
5. the handler runs, and is handed whoever the rule admitted.

A session the rule renewed goes back with every answer from step 2 on. A rule
is asked twice of a request that is acted on, so it only looks: it reads the
request and the database, and changes nothing.
`Access.anyone`, `Access.guest`, `Access.role` and `Access.owner` are given. A
rule is a function of the request, so a module or app writes its own where it
needs one (Calendar: someone signed in; Alerts: a curator, as its host
defines one). No host keeps a list of paths to guard, and DTO validation is
not a size limit: the limit is the binding's.

This covers a POST with a body. A private GET is still its handler's to
refuse, and a hand-written route (the admin, blobs, uploads) guards itself.

## Browser transports and session coordination

`Client.Api.browserTransport` is the ordinary transport. Private clients can
compose `Client.GuestSession.transport Client.Api.uncachedBrowserTransport`.
The former joins the existing `HedgeGuest.withSessionRequest` lock; the latter
uses `cache: no-store`, applies `BASE_PATH` once, carries supplied headers and
consumes response text before resolving. The generated client interprets HTTP
statuses and decodes success bodies into `Result<_,Hedge.Http.ApiError>`.

Capture credential/viewer headers when creating a request. Do not nest calls
to the session lock. Multipart and binary APIs may retain their own browser
adapters; they must consume response bodies within the lock as well. Apps still
own request-generation checks that discard responses after navigation, logout
or account changes. Public catalogue reads need not join the session lock.

## Owner credential notifications

Include `src/Client/AdminCredential.fs` in a client that uses the owner key.
`read`, `write`, `clear` and `subscribe` preserve the `adminKey` storage entry.
Writes and clears notify the current document with
`hedge:admin-credential-changed`; other documents receive the browser storage
event. Notifications contain no key. `subscribe` returns a disposer.

`write`/`clear` return an explicit error when storage fails. A stored key or a
notification is never confirmed permission. Clients clear sensitive state and
fetch server-confirmed permissions when it changes, and reject completions
captured under an older credential/generation. The common admin implements
this for discovery, lists, record editing and mutations.

OAuth logout and the owner key are independent. Apps consume identity/session
signals separately and retain focus/visibility/periodic server revalidation for
role revocation; credential events do not replace authorization checks.

## Admin operation ceilings

Each `Hedge.Admin.AdminTable` has `SupportedOps: AdminOp list`. Generated
descriptors default to the full CRUD set. The generator writes one descriptor
per table and no list of them, so a generated table is not in admin until the
host names it. The host registers each resource, and may narrow it:

```fsharp
let tables = [
    AdminGen.article
    { AdminGen.identity with SupportedOps = [OpList; OpRead] }
]
```

Discovery and direct handlers use the same intersection of supported operations
and caller permissions. `AdminOwner` permits all supported operations, but does
not bypass a resource ceiling. `AdminSubject` contributes its permission
predicate. An empty supported list exposes no operations. Resources omitted
from the host's list are unavailable even to an owner.

Schemas, role definitions and identity lifecycle are unchanged. The host owns
its resource list; content modules do not gain admin rights automatically.

`test/BoundaryFixtures/run.sh` compiles real generated routes/clients and the
shared admin, and checks these contracts under Node. It runs in `./test.sh`.
