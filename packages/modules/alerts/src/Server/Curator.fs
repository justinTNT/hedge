module Alerts.Curator

// The dedicated curator surface (NOT the owner admin): endpoints over the alerts curation queue,
// for a curator. Who is one is injected (services.AuthorizeCurator; alerts names no access-control
// layer) and is asked where these are bound (Alerts.Composition), before a body is read: by here the
// caller is a curator. State-gated: only UNDECIDED posts are mutable; a 0-row update means another
// curator already actioned it (or the cron may have snapshotted it for publication) -> 409.

open Fable.Core
open Fable.Core.JsInterop
open Thoth.Json
open Hedge.Interface
open Hedge.Workers
open Hedge.Router
open Alerts.Services

/// affected-row count from a run() result's meta.
let private changedRows (r: D1Result<obj>) : int =
    if isNull (box r.meta) then 0 else (r.meta?changes : int)

/// A state-guarded single-row UPDATE: 0 rows changed = already decided by another curator -> 409.
/// `changed` is the endpoint's own answer for a row that did change.
let private guardedUpdate (services: Services) (sql: string) (args: obj array) (changed: unit -> WorkerResponse) : JS.Promise<WorkerResponse> =
    promise {
        let! r = (bind (services.DB.prepare sql) args).run()
        return if changedRows r > 0 then changed ()
               else jsonResponse """{"error":"Already actioned by another curator"}""" 409
    }

let queue (services: Services) : JS.Promise<WorkerResponse> =
    promise {
        let! result = (services.DB.prepare Sql.selectPendingQueue).all()
        let items =
            result.results
            |> Array.map (fun row ->
                ({ Id = rowStr row "id"
                   Title = rowStr row "title"
                   Link = rowStr row "link"
                   Snippet = rowStr row "snippet"
                   OwnerComment = RichContent (rowStr row "owner_comment")
                   PublishedAt = rowInt row "published_at"
                   Topic = rowStr row "topic" } : Alerts.Api.Queue.Item))
            |> Array.toList
        return answer Alerts.Codecs.Encode.alertsQueueResponse { Items = items }
    }

let approve (req: Alerts.Api.Approve.Request) (services: Services) : JS.Promise<WorkerResponse> =
    guardedUpdate services Sql.approvePendingPost [| box req.Id |]
        (fun () -> answer Alerts.Codecs.Encode.alertsApproveResponse { Ok = true })

let dismiss (req: Alerts.Api.Dismiss.Request) (services: Services) : JS.Promise<WorkerResponse> =
    guardedUpdate services Sql.rejectPendingPost [| box req.Id |]
        (fun () -> answer Alerts.Codecs.Encode.alertsDismissResponse { Ok = true })

let editFraming (req: Alerts.Api.EditFraming.Request) (services: Services) : JS.Promise<WorkerResponse> =
    guardedUpdate services Sql.updateFraming [| box req.Title; box req.Snippet; box req.OwnerComment; box req.Id |]
        (fun () -> answer Alerts.Codecs.Encode.alertsEditFramingResponse { Ok = true })
