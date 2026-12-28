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

/// A jurisdiction-and-latest-election row, with that election's lines picked out of `parties`.
let private entry (parties: obj array) (row: obj) : GetIndex.Entry =
    let election = rowStr row "election_id"
    { Id = rowStr row "id"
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

/// GET /api/jurisdiction/:id — one jurisdiction's latest election by party, who sits for each seat,
/// and the seats filled since.
let getJurisdiction (id: string) (env: Env) : JS.Promise<WorkerResponse> =
    promise {
        let! found = (bind (env.DB.prepare Sql.latestElection) [| box (JS.decodeURIComponent id) |]).all()
        if found.results.Length = 0 then
            return notFound ()
        else
            let row = found.results.[0]
            let election = rowStr row "election_id"
            let! parties = (bind (env.DB.prepare Sql.partyResultsOf) [| box election |]).all()
            let! seats = (bind (env.DB.prepare Sql.seatResultsOf) [| box election |]).all()
            let! changes = (bind (env.DB.prepare Sql.changesOf) [| box election |]).all()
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
                    |> Array.toList }
            return okJson (encode resp |> Encode.toString 0)
    }

/// GET /api/electorate/:id — every election held in one electorate under its jurisdiction's latest
/// general election, with everyone who stood. The id is the jurisdiction's id and the electorate's
/// slug joined by a hyphen ("nsw-port-macquarie"); no jurisdiction's id has a hyphen in it.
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
                            ({ HeldOn = rowInt row "held_on"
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
