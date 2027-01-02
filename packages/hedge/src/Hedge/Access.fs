/// Who may call an endpoint, and how much they may send.
///
/// Both are stated where a handler is bound (a module's Composition, a one-off app's Handlers), and
/// the generated dispatch takes nothing else for a POST that carries a body. So the order is the
/// framework's, the same for every such endpoint, and no host keeps a list of paths to guard:
///
///   1. the rule is asked, of the request alone (its headers, its cookie): a caller it refuses is
///      answered before a byte of the body is read;
///   2. the body is read up to the limit: more than that is a 413;
///   3. the body is decoded: one that does not decode is a 400;
///   4. the decoded body is held to the rules its request declares (Hedge.Interface: [<Required>],
///      [<Trim>], [<MinLength n>], [<MaxLength n>]): one that breaks a rule is a 422 naming each
///      field and what was wrong with it. A request that declares no rule skips this step;
///   5. the rule is asked once more: a body can be slow to arrive, and a caller who lost the right
///      while it did is refused, not acted on;
///   6. the handler runs, and is handed who the rule admitted and the body as the rules left it
///      (trimmed where it said to trim).
///
/// A session the rule renewed or rotated on the way in rides every answer from step 2 on.
module Hedge.Access

open Fable.Core
open Hedge.Workers
open Hedge.Router

/// What a rule says of a request. `Admitted` carries who the caller is, as the handler will be
/// handed it, and the cookie (a renewed or rotated session) that must go back with whatever
/// answer follows. `Refused` is the answer itself.
type Admission<'who> =
    | Admitted of who: 'who * replacement: string option
    | Refused of WorkerResponse

/// A rule is asked before any of the body is read, so it goes by the request's headers alone. It is
/// asked twice of a request that is acted on (before the body and after), so it only looks: it
/// changes nothing.
type Rule<'who> = WorkerRequest -> JS.Promise<Admission<'who>>

/// A handler together with its rule and its limit. `bind` is the only way to make one, so a body
/// cannot reach a handler that has not said who may send it and how much.
type Bound<'req> =
    private
        { MaxBytes: int
          Enter: WorkerRequest -> JS.Promise<Result<('req -> WorkerRequest -> ExecutionContext -> JS.Promise<WorkerResponse>) * string option, WorkerResponse>> }

/// Bind a handler: `rule` says who may call, `maxBytes` how large a body they may send, and
/// `handle` is given whoever the rule admitted, then the decoded body, the request and the context.
let bind (rule: Rule<'who>) (maxBytes: int)
         (handle: 'who -> 'req -> WorkerRequest -> ExecutionContext -> JS.Promise<WorkerResponse>) : Bound<'req> =
    { MaxBytes = maxBytes
      Enter = fun request ->
        promise {
            match! rule request with
            | Refused response -> return Error response
            | Admitted (who, replacement) -> return Ok (handle who, replacement)
        } }

/// Answer a POST: the one order described at the top of this file. Called by the generated
/// dispatch with the endpoint's decoder and the validator Gen wrote from the rules its request
/// declares. The handler is given the request as it came, for its headers and its address: the
/// body has been read, and is the decoded, validated value the handler is handed.
/// (No copy of the request is made over the bytes read: a body can be megabytes.)
let runValidated (decode: string -> Result<'req, string>)
                 (validate: 'req -> Result<'req, Hedge.Validate.ValidationError list>)
                 (bound: Bound<'req>)
                 (request: WorkerRequest) (ctx: ExecutionContext) : JS.Promise<WorkerResponse> =
    promise {
        match! bound.Enter request with
        | Error refused -> return refused
        | Ok (_, renewed) ->
            // A body whose stream fails part way is answered like one that does not decode.
            let! body =
                readBodyCapped request bound.MaxBytes
                |> Promise.map Ok
                |> Promise.catch (fun _ -> Error ())
            match body with
            | Error () -> return withReplacementCookie renewed (badRequest "The request body could not be read")
            | Ok text when isNull (box text) -> return withReplacementCookie renewed (payloadTooLarge ())
            | Ok text ->
                match decode text with
                | Error problem -> return withReplacementCookie renewed (badRequest problem)
                | Ok decoded ->
                    match validate decoded with
                    | Error broken -> return withReplacementCookie renewed (validationErrorResponse broken)
                    | Ok valid ->
                        // The sender decides how long the body takes to arrive. Whoever was admitted
                        // before it is asked again now, so the handler acts for a caller who may
                        // call it now, not one who could when the request began.
                        match! bound.Enter request with
                        | Error refused -> return refused
                        | Ok (handle, again) ->
                            let! response = handle valid request ctx
                            return withReplacementCookie (Option.orElse renewed again) response
    }

/// The same order for a request that declares no rule: there is nothing to hold its body to.
let run (decode: string -> Result<'req, string>) (bound: Bound<'req>)
        (request: WorkerRequest) (ctx: ExecutionContext) : JS.Promise<WorkerResponse> =
    runValidated decode Ok bound request ctx

// ============================================================
// Rules
// ============================================================

/// Anyone at all. For an endpoint that is public, or whose proof of the caller is in the body it
/// carries (a one-time code, a signed token), which the handler checks once it has been decoded.
let anyone : Rule<unit> = fun _ -> Promise.lift (Admitted ((), None))

/// A guest whose session is accepted: the handler is handed the guest. `require` is the host's
/// guest-write policy (Hedge.GuestSession.Service.Require, or a bearer-first one).
let guest (require: WorkerRequest -> JS.Promise<Hedge.GuestSession.RequireResult>) : Rule<Hedge.GuestSession.Authorized> =
    fun request ->
        promise {
            match! require request with
            | Hedge.GuestSession.Rejected -> return Refused (unauthorized ())
            | Hedge.GuestSession.Accepted guest -> return Admitted (guest, guest.Replacement)
        }

/// The holder of a role: the handler is handed the subject, for attributing what it does. Nobody
/// signed in is a 401; somebody signed in without the role is a 403. `authorize` is
/// Hedge.AccessControl.Service.Authorize.
let role (authorize: string -> WorkerRequest -> JS.Promise<Hedge.AccessControl.RoleResult>) (name: string)
    : Rule<Hedge.AccessControl.Subject> =
    fun request ->
        promise {
            match! authorize name request with
            | Hedge.AccessControl.Authorized (subject, replacement) -> return Admitted (subject, replacement)
            | Hedge.AccessControl.AuthRequired replacement ->
                return Refused (withReplacementCookie replacement (unauthorized ()))
            | Hedge.AccessControl.Forbidden (_, replacement) ->
                return Refused (withReplacementCookie replacement (forbidden ()))
        }

/// The site's owner, however this host knows one: `decide` is asked of the request.
let owner (decide: WorkerRequest -> Hedge.Assertion.Decision) : Rule<unit> =
    fun request ->
        Promise.lift (
            match decide request with
            | Hedge.Assertion.Granted -> Admitted ((), None)
            | Hedge.Assertion.Forbidden -> Refused (forbidden ())
            | Hedge.Assertion.Unauthorized -> Refused (unauthorized ()))

/// How a standalone site knows its owner: the request carries the admin key (X-Admin-Key). A site
/// with no key set admits nobody. Pair with `owner`: `Access.owner (Access.holdsKey services.AdminKey)`.
let holdsKey (key: string) (request: WorkerRequest) : Hedge.Assertion.Decision =
    let sent = getHeader request "X-Admin-Key"
    if not (isNull key) && key <> "" && sent = key then Hedge.Assertion.Granted else Hedge.Assertion.Unauthorized
