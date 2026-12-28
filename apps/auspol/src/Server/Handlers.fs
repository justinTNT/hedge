module Server.Handlers

open Fable.Core
open Thoth.Json
open Hedge.Codec
open Hedge.Workers
open Hedge.Router
open Models.Api
open Server.Env

let private partyLine (row: obj) : GetIndex.PartyLine =
    { Party = rowStr row "party"
      Key = rowStr row "party_key"
      Seats = rowInt row "seats"
      SeatsNow = rowInt row "seats_now"
      VoteShare = rowStr row "vote_share"
      Note = rowStr row "note" }

/// A jurisdiction-and-election row, with that election's lines picked out of `parties`.
let private entry (parties: obj array) (row: obj) : GetIndex.Entry =
    let election = rowStr row "election_id"
    { Id = rowStr row "id"
      Election = election
      Name = rowStr row "name"
      Level = rowStr row "level"
      Region = rowStr row "region"
      Chamber = rowStr row "chamber"
      HeadTitle = rowStr row "head_title"
      HeldOn = rowInt row "held_on"
      Seats = rowInt row "seats"
      Government = rowStr row "government"
      GovernmentKey = rowStr row "government_key"
      Status = rowStr row "status"
      Head = rowStr row "head"
      Summary = rowStr row "summary"
      TwoPartyPreferred = rowStr row "two_party_preferred"
      NextDue = rowStr row "next_due"
      SourceUrl = rowStr row "source_url"
      Boundaries = rowStr row "boundaries"
      Parties =
        parties
        |> Array.filter (fun party -> rowStr party "election_id" = election)
        |> Array.map partyLine
        |> Array.toList }

/// GET /api/index — every jurisdiction with its latest election and the result by party.
let getIndex (env: Env) : JS.Promise<WorkerResponse> =
    promise {
        let! entries = (env.DB.prepare Sql.latestElections).all()
        let! parties = (env.DB.prepare Sql.partyResults).all()
        let resp : GetIndex.Response =
            { Entries = entries.results |> Array.map (entry parties.results) |> Array.toList }
        return okJson (encode resp |> Encode.toString 0)
    }

/// GET /api/jurisdiction/:id — one general election by party, who sat for each seat of its
/// parliament, the seats filled during it, and which other elections there are. The id is a
/// jurisdiction's ("nsw": its latest election) or an election's ("nsw-2019"); no jurisdiction's
/// id has a hyphen in it.
let getJurisdiction (id: string) (env: Env) : JS.Promise<WorkerResponse> =
    promise {
        let id = JS.decodeURIComponent id
        let query = if id.Contains "-" then Sql.electionById else Sql.latestElection
        let! found = (bind (env.DB.prepare query) [| box id |]).all()
        if found.results.Length = 0 then
            return notFound ()
        else
            let row = found.results.[0]
            let election = rowStr row "election_id"
            let! parties = (bind (env.DB.prepare Sql.partyResultsOf) [| box election |]).all()
            let! seats = (bind (env.DB.prepare Sql.seatResultsOf) [| box election |]).all()
            let! changes = (bind (env.DB.prepare Sql.changesOf) [| box election |]).all()
            let! held = (bind (env.DB.prepare Sql.electionsOf) [| box (rowStr row "id") |]).all()
            let resp : GetJurisdiction.Response =
                { Entry = entry parties.results row
                  Seats =
                    seats.results
                    |> Array.map (fun seat ->
                        ({ Electorate = rowStr seat "electorate"
                           Slug = rowStr seat "slug"
                           Member = rowStr seat "member"
                           Party = rowStr seat "party"
                           Key = rowStr seat "party_key"
                           Margin = rowStr seat "margin"
                           Against = rowStr seat "against"
                           ElectedOn = rowInt seat "elected_on"
                           Kind = rowStr seat "kind" } : GetJurisdiction.Seat))
                    |> Array.toList
                  Changes =
                    changes.results
                    |> Array.map (fun change ->
                        ({ Electorate = rowStr change "electorate"
                           Slug = rowStr change "slug"
                           HeldOn = rowInt change "held_on"
                           Kind = rowStr change "kind"
                           Cause = rowStr change "cause"
                           Replaces = rowStr change "replaces"
                           Member = rowStr change "member"
                           Party = rowStr change "party"
                           Key = rowStr change "party_key"
                           Outcome = rowStr change "outcome" } : GetJurisdiction.Change))
                    |> Array.toList
                  Elections =
                    held.results
                    |> Array.map (fun other ->
                        ({ Id = rowStr other "id"; HeldOn = rowInt other "held_on" } : GetJurisdiction.ElectionRef))
                    |> Array.toList }
            return okJson (encode resp |> Encode.toString 0)
    }

/// GET /api/electorate/:id — every election held in an electorate of that name, with everyone who
/// stood. The id is the jurisdiction's id and the electorate's slug joined by a hyphen
/// ("nsw-port-macquarie"); no jurisdiction's id has a hyphen in it.
let getElectorate (id: string) (env: Env) : JS.Promise<WorkerResponse> =
    promise {
        let id = JS.decodeURIComponent id
        match id.IndexOf '-' with
        | cut when cut < 1 -> return notFound ()
        | cut ->
            let jurisdiction = id.Substring (0, cut)
            let slug = id.Substring (cut + 1)
            let! contests = (bind (env.DB.prepare Sql.contestsOf) [| box jurisdiction; box slug |]).all()
            if contests.results.Length = 0 then
                return notFound ()
            else
                let! candidates = (bind (env.DB.prepare Sql.candidatesOf) [| box jurisdiction; box slug |]).all()
                let standing (contest: string) : GetElectorate.Candidate list =
                    candidates.results
                    |> Array.filter (fun row -> rowStr row "contest_id" = contest)
                    |> Array.map (fun row ->
                        ({ Name = rowStr row "name"
                           Party = rowStr row "party"
                           Key = rowStr row "party_key"
                           Votes = rowInt row "votes"
                           Share = rowStr row "share"
                           Swing = rowStr row "swing"
                           Elected = rowInt row "elected"
                           FinalVotes = rowIntOpt row "final_votes"
                           FinalShare = rowStr row "final_share" } : GetElectorate.Candidate))
                    |> Array.toList
                let resp : GetElectorate.Response =
                    { Jurisdiction = jurisdiction
                      Electorate = rowStr contests.results.[0] "electorate"
                      Slug = slug
                      Contests =
                        contests.results
                        |> Array.map (fun row ->
                            ({ Election = rowStr row "election_id"
                               HeldOn = rowInt row "held_on"
                               Kind = rowStr row "kind"
                               Cause = rowStr row "cause"
                               Replaces = rowStr row "replaces"
                               Seats = rowInt row "seats"
                               Enrolled = rowIntOpt row "enrolled"
                               Formal = rowIntOpt row "formal"
                               Informal = rowIntOpt row "informal"
                               Turnout = rowIntOpt row "turnout"
                               Quota = rowIntOpt row "quota"
                               Outcome = rowStr row "outcome"
                               Swing = rowStr row "swing"
                               FinalCount = rowStr row "final_count"
                               SourceUrl = rowStr row "source_url"
                               Candidates = standing (rowStr row "id") } : GetElectorate.Contest))
                        |> Array.toList }
                return okJson (encode resp |> Encode.toString 0)
    }

/// A statement can bind a hundred values: rows go in as many to a statement as that allows.
let private inserts (db: D1Database) (table: string) (columns: string list) (rows: obj array list) : D1PreparedStatement list =
    rows
    |> List.chunkBySize (max 1 (100 / columns.Length))
    |> List.map (fun chunk -> bind (db.prepare (Sql.insertRows table columns chunk.Length)) (Array.concat chunk))

let private orNull (value: int option) : obj =
    match value with
    | Some number -> box number
    | None -> null

/// POST /api/import/election — replace one general election and everything under it with the rows
/// given. For whoever holds the admin key. The whole replacement is one batch: it happens or it
/// does not.
let importElection (body: ImportElection.Request) (request: WorkerRequest) (env: Env) (_ctx: ExecutionContext) : JS.Promise<WorkerResponse> =
    promise {
        let key = getHeader request "X-Admin-Key"
        if key = "" || key <> env.ADMIN_KEY then
            return unauthorized ()
        else
            let db = env.DB
            let j = body.Jurisdiction
            let e = body.Election
            let candidates =
                body.Contests
                |> List.collect (fun contest ->
                    contest.Candidates
                    |> List.mapi (fun index c ->
                        [| box c.Id; box contest.Id; box c.Name; box c.Party; box c.Key; box c.Votes; box c.Share
                           box c.Swing; box c.Elected; orNull c.FinalVotes; box c.FinalShare; box index |]))
            let statements =
                [ yield! Sql.clearElection |> List.map (fun sql -> bind (db.prepare sql) [| box e.Id |])
                  yield bind (db.prepare Sql.putJurisdiction)
                            [| box j.Id; box j.Name; box j.Level; box j.Region; box j.Chamber; box j.HeadTitle; box j.SortOrder |]
                  yield! inserts db "elections"
                            [ "id"; "jurisdiction_id"; "held_on"; "seats"; "government"; "government_key"; "status"; "head"
                              "summary"; "two_party_preferred"; "next_due"; "source_url"; "boundaries" ]
                            [ [| box e.Id; box j.Id; box e.HeldOn; box e.Seats; box e.Government; box e.GovernmentKey
                                 box e.Status; box e.Head; box e.Summary; box e.TwoPartyPreferred; box e.NextDue
                                 box e.SourceUrl; box e.Boundaries |] ]
                  yield! inserts db "party_results"
                            [ "id"; "election_id"; "party"; "party_key"; "seats"; "seats_now"; "vote_share"; "note"; "sort_order" ]
                            (body.Parties |> List.mapi (fun index p ->
                                [| box p.Id; box e.Id; box p.Party; box p.Key; box p.Seats; box p.SeatsNow
                                   box p.VoteShare; box p.Note; box index |]))
                  yield! inserts db "contests"
                            [ "id"; "election_id"; "electorate"; "slug"; "held_on"; "kind"; "cause"; "replaces"; "seats"
                              "enrolled"; "formal"; "informal"; "turnout"; "quota"; "outcome"; "swing"; "final_count"; "source_url" ]
                            (body.Contests |> List.map (fun c ->
                                [| box c.Id; box e.Id; box c.Electorate; box c.Slug; box c.HeldOn; box c.Kind; box c.Cause
                                   box c.Replaces; box c.Seats; orNull c.Enrolled; orNull c.Formal; orNull c.Informal
                                   orNull c.Turnout; orNull c.Quota; box c.Outcome; box c.Swing; box c.FinalCount; box c.SourceUrl |]))
                  yield! inserts db "candidates"
                            [ "id"; "contest_id"; "name"; "party"; "party_key"; "votes"; "share"; "swing"; "elected"
                              "final_votes"; "final_share"; "sort_order" ]
                            candidates
                  yield! inserts db "seat_results"
                            [ "id"; "election_id"; "contest_id"; "electorate"; "member"; "party"; "party_key"; "margin"
                              "against"; "sort_order" ]
                            (body.Seats |> List.mapi (fun index seat ->
                                [| box seat.Id; box e.Id; box seat.Contest; box seat.Electorate; box seat.Member
                                   box seat.Party; box seat.Key; box seat.Margin; box seat.Against; box index |])) ]
            let! _ = db.batch (List.toArray statements)
            let resp : ImportElection.Response =
                { Election = e.Id
                  Contests = body.Contests.Length
                  Candidates = candidates.Length
                  Seats = body.Seats.Length }
            return okJson (encode resp |> Encode.toString 0)
    }
