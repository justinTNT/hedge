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

/// An election's stage as the site says it: "nominations", or "final" for anything else.
let private stageOf (row: obj) : string =
    if rowStr row "stage" = "nominations" then "nominations" else "final"

let private electionRef (row: obj) : GetJurisdiction.ElectionRef =
    { Id = rowStr row "id"; HeldOn = rowInt row "held_on"; Stage = stageOf row }

/// A jurisdiction-and-election row, with that election's lines picked out of `parties` and the
/// jurisdiction's election in progress out of `upcoming` (Sql.upcoming's rows).
let private entry (parties: obj array) (upcoming: obj array) (row: obj) : GetIndex.Entry =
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
      Stage = stageOf row
      Parties =
        parties
        |> Array.filter (fun party -> rowStr party "election_id" = election)
        |> Array.map partyLine
        |> Array.toList
      Upcoming =
        upcoming
        |> Array.tryFind (fun next -> rowStr next "jurisdiction_id" = rowStr row "id")
        |> Option.map (fun next ->
            ({ Election = rowStr next "id"
               HeldOn = rowInt next "held_on"
               Electorates = rowInt next "electorates"
               Candidates = rowInt next "candidates" } : GetIndex.Upcoming)) }

/// A part of a whole as a percentage to two places: "34.56". "" of nothing.
let private percent (part: int) (whole: int) : string =
    if whole > 0 then sprintf "%.2f" (100.0 * float part / float whole) else ""

/// The parties that stood under an election, from Sql.partiesAt's rows: each with its address and
/// its share of the first preferences cast at the general election.
let private partyRefs (rows: obj array) : GetJurisdiction.PartyRef list =
    let cast = rows |> Array.sumBy (fun row -> rowInt row "votes")
    rows
    |> Array.map (fun row ->
        let votes = rowInt row "votes"
        ({ Party = rowStr row "party"
           Slug = Models.Address.slug (rowStr row "party")
           Key = rowStr row "party_key"
           Candidates = rowInt row "candidates"
           Contested = rowInt row "contested"
           Votes = votes
           VoteShare = percent votes cast
           Seats = rowInt row "seats" } : GetJurisdiction.PartyRef))
    |> Array.toList

/// GET /api/index — every jurisdiction with its latest election whose result is in, the result
/// by party, and its election in progress where it has one.
let getIndex (env: Env) : JS.Promise<WorkerResponse> =
    promise {
        let! entries = (env.DB.prepare Sql.latestElections).all()
        let! parties = (env.DB.prepare Sql.partyResults).all()
        let! next = (env.DB.prepare Sql.upcoming).all()
        let resp : GetIndex.Response =
            { Entries = entries.results |> Array.map (entry parties.results next.results) |> Array.toList }
        return okJson (encode resp |> Encode.toString 0)
    }

/// GET /api/jurisdiction/:id — one general election by party, who sat for each seat of its
/// parliament, the seats filled during it, and which other elections there are. The id is a
/// jurisdiction's ("nsw": its latest election whose result is in) or an election's ("nsw-2019");
/// no jurisdiction's id has a hyphen in it. An election whose result is not in has no members and
/// no party lines: it comes with everyone standing instead.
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
            let! stood = (bind (env.DB.prepare Sql.partiesAt) [| box election |]).all()
            let! next = (env.DB.prepare Sql.upcoming).all()
            let! nominees =
                if stageOf row = "nominations" then
                    promise {
                        let! standing = (bind (env.DB.prepare Sql.nomineesOf) [| box election |]).all()
                        return standing.results
                    }
                else
                    promise { return [||] }
            let resp : GetJurisdiction.Response =
                { Entry = entry parties.results next.results row
                  // A party that stood only at a by-election since is not one of the election's.
                  Parties = partyRefs stood.results |> List.filter (fun party -> party.Candidates > 0)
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
                           Kind = rowStr seat "kind"
                           Photo = rowStr seat "photo" } : GetJurisdiction.Seat))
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
                  Nominees =
                    nominees
                    |> Array.map (fun nominee ->
                        ({ Electorate = rowStr nominee "electorate"
                           Slug = rowStr nominee "slug"
                           Name = rowStr nominee "name"
                           Party = rowStr nominee "party"
                           Key = rowStr nominee "party_key" } : GetJurisdiction.Nominee))
                    |> Array.toList
                  Elections = held.results |> Array.map electionRef |> Array.toList }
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
                let! portraits = (bind (env.DB.prepare Sql.portraitsOf) [| box jurisdiction; box slug |]).all()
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
                               Stage = stageOf row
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
                        |> Array.toList
                      Photographs =
                        portraits.results
                        |> Array.map (fun row ->
                            ({ Member = rowStr row "member"
                               Image = rowStr row "image"
                               Credit = rowStr row "credit"
                               Licence = rowStr row "licence"
                               LicenceUrl = rowStr row "licence_url"
                               Publisher = rowStr row "publisher"
                               SourceUrl = rowStr row "source_url" } : GetElectorate.Photograph))
                        |> Array.toList }
                return okJson (encode resp |> Encode.toString 0)
    }

/// GET /api/election/:id/party?party=labor — one party at one general election: every contest
/// under that election it stood in, with its candidates and who else decided each; what it won
/// there at the election before; and the party at every other general election the index holds
/// for the jurisdiction. The party is asked for by its address, the slug of the name its
/// candidates stood under.
let getParty (id: string) (query: GetParty.Query) (env: Env) : JS.Promise<WorkerResponse> =
    promise {
        let id = JS.decodeURIComponent id
        let db = env.DB
        let! found = (bind (db.prepare Sql.electionById) [| box id |]).all()
        if found.results.Length = 0 then
            return notFound ()
        else
            let row = found.results.[0]
            let jurisdiction = rowStr row "id"
            let! stood = (bind (db.prepare Sql.partiesAt) [| box id |]).all()
            let everyone = partyRefs stood.results
            match everyone |> List.tryFind (fun party -> party.Slug = query.Party) with
            | None -> return notFound ()
            | Some party ->
                // From one election to the next a party with a key of its own is that key, whatever
                // its candidates stood as ("National", then "Nationals"); one that shares "oth" or
                // "ind" with others is its name.
                let own = party.Key <> "oth" && party.Key <> "ind"
                let same (other: obj) =
                    if own then rowStr other "party_key" = party.Key else rowStr other "party" = party.Party
                let! read =
                    db.batch [|
                        bind (db.prepare Sql.partyResultsOf) [| box id |]
                        bind (db.prepare Sql.runnersOf) [| box id; box party.Party |]
                        bind (db.prepare Sql.decidersOf) [| box id |]
                        (if own then bind (db.prepare Sql.showingsByKey) [| box jurisdiction; box party.Key |]
                         else bind (db.prepare Sql.showingsByName) [| box jurisdiction; box party.Party |])
                        bind (db.prepare Sql.turnoutsOf) [| box jurisdiction |]
                        bind (db.prepare Sql.electionsOf) [| box jurisdiction |]
                        bind (db.prepare Sql.seatsNowOf) [| box id; box party.Party |]
                        db.prepare Sql.upcoming |]
                let lines = read.[0].results
                let runners = read.[1].results
                let deciders = read.[2].results
                let shown = read.[3].results
                let turnouts = read.[4].results
                let held = read.[5].results
                let now = read.[6].results
                let next = read.[7].results
                // The general election before this one, where the index holds it, and who it elected.
                let before =
                    held
                    |> Array.map (fun other -> rowStr other "id")
                    |> Array.skipWhile (fun other -> other <> id)
                    |> Array.tryItem 1
                let! elected =
                    match before with
                    | Some earlier ->
                        promise {
                            let! won = (bind (db.prepare Sql.electedAt) [| box earlier |]).all()
                            return won.results
                        }
                    | None -> promise { return [||] }
                let general (kind: string) = kind = "general" || kind = "supplementary"
                let decidedBy = deciders |> Array.groupBy (fun decider -> rowStr decider "contest_id") |> Map.ofArray
                let wonBefore =
                    elected |> Array.filter same |> Array.countBy (fun member' -> rowStr member' "slug") |> Map.ofArray
                let heldBefore = elected |> Array.map (fun member' -> rowStr member' "slug") |> Set.ofArray
                let standing (rows: obj list) : GetParty.Standing =
                    let head = List.head rows
                    let slug = rowStr head "slug"
                    let own = rows |> List.map (fun runner -> rowStr runner "name") |> Set.ofList
                    { Electorate = rowStr head "electorate"
                      Slug = slug
                      HeldOn = rowInt head "held_on"
                      Kind = rowStr head "kind"
                      Seats = rowInt head "seats"
                      Field = rowInt head "field"
                      Formal = rowIntOpt head "formal"
                      Quota = rowIntOpt head "quota"
                      FinalCount = rowStr head "final_count"
                      Runners =
                        rows
                        |> List.map (fun runner ->
                            ({ Name = rowStr runner "name"
                               Votes = rowInt runner "votes"
                               Share = rowStr runner "share"
                               Swing = rowStr runner "swing"
                               Elected = rowInt runner "elected"
                               FinalVotes = rowIntOpt runner "final_votes"
                               FinalShare = rowStr runner "final_share"
                               Place = rowInt runner "place" } : GetParty.Runner))
                      Rivals =
                        decidedBy.TryFind (rowStr head "contest_id")
                        |> Option.defaultValue [||]
                        |> Array.filter (fun decider -> not (own.Contains (rowStr decider "name")))
                        |> Array.map (fun decider ->
                            ({ Name = rowStr decider "name"
                               Party = rowStr decider "party"
                               Key = rowStr decider "party_key"
                               Elected = rowInt decider "elected"
                               FinalShare = rowStr decider "final_share" } : GetParty.Rival))
                        |> Array.toList
                      Before =
                        if general (rowStr head "kind") && heldBefore.Contains slug then
                            Some (wonBefore.TryFind slug |> Option.defaultValue 0)
                        else
                            None }
                // List.groupBy keeps the order of first appearance: the electorates, alphabetically.
                let standings, since =
                    runners
                    |> Array.toList
                    |> List.groupBy (fun runner -> rowStr runner "contest_id")
                    |> List.map (snd >> standing)
                    |> List.partition (fun contest -> general contest.Kind)
                let stoodIn = standings |> List.map (fun contest -> contest.Slug) |> Set.ofList
                let contested =
                    deciders
                    |> Array.filter (fun decider -> general (rowStr decider "kind"))
                    |> Array.map (fun decider -> rowStr decider "slug")
                    |> Set.ofArray
                let turnout = turnouts |> Array.map (fun election -> rowStr election "election_id", election) |> Map.ofArray
                let resp : GetParty.Response =
                    { Entry = entry lines next row
                      Party = party.Party
                      Slug = party.Slug
                      Key = party.Key
                      SeatsNow = if now.Length > 0 then rowInt now.[0] "seats" else 0
                      Standings = standings
                      Since = since |> List.sortByDescending (fun contest -> contest.HeldOn)
                      Formers =
                        elected
                        |> Array.filter (fun member' -> same member' && not (stoodIn.Contains (rowStr member' "slug")))
                        |> Array.map (fun member' ->
                            ({ Electorate = rowStr member' "electorate"
                               Slug = rowStr member' "slug"
                               Member = rowStr member' "name"
                               Contested = contested.Contains (rowStr member' "slug") } : GetParty.Former))
                        |> Array.toList
                      History =
                        shown
                        |> Array.toList
                        // Two names under one key at one election: the one more voted for.
                        |> List.distinctBy (fun showing -> rowStr showing "election_id")
                        |> List.map (fun showing ->
                            let election = rowStr showing "election_id"
                            let votes = rowInt showing "votes"
                            let cast, electorates =
                                match turnout.TryFind election with
                                | Some whole -> rowInt whole "votes", rowInt whole "electorates"
                                | None -> 0, 0
                            ({ Election = election
                               HeldOn = rowInt showing "held_on"
                               Stage = stageOf showing
                               Party = rowStr showing "party"
                               Slug = Models.Address.slug (rowStr showing "party")
                               Chamber = rowInt showing "chamber"
                               Electorates = electorates
                               Candidates = rowInt showing "candidates"
                               Contested = rowInt showing "contested"
                               Votes = votes
                               VoteShare = percent votes cast
                               Seats = rowInt showing "seats" } : GetParty.Showing))
                      Parties = everyone |> List.filter (fun other -> other.Candidates > 0)
                      Elections = held |> Array.map electionRef |> Array.toList }
                return okJson (encode resp |> Encode.toString 0)
    }

/// Rows as many to a statement as it can take: a statement can bind a hundred values. No rows
/// are no statements (Fable's chunkBySize makes one empty chunk of an empty list, and an INSERT
/// of no rows is not SQL: an election in progress has no party lines and no members).
let private chunked (columns: string list) (rows: obj array list) : obj array list list =
    rows
    |> List.chunkBySize (max 1 (100 / columns.Length))
    |> List.filter (fun chunk -> not chunk.IsEmpty)

let private inserts (db: D1Database) (table: string) (columns: string list) (rows: obj array list) : D1PreparedStatement list =
    chunked columns rows
    |> List.map (fun chunk -> bind (db.prepare (Sql.insertRows table columns chunk.Length)) (Array.concat chunk))

/// The same, passing over a row the table already holds (by its key, or by a unique index).
let private insertsUnlessHeld (db: D1Database) (table: string) (columns: string list) (rows: obj array list) : D1PreparedStatement list =
    chunked columns rows
    |> List.map (fun chunk -> bind (db.prepare (Sql.insertRowsUnlessHeld table columns chunk.Length)) (Array.concat chunk))

let private orNull (value: int option) : obj =
    match value with
    | Some number -> box number
    | None -> null

/// POST /api/import/election — replace one general election and everything under it with the rows
/// given. For whoever holds the admin key. The whole replacement is one batch: it happens or it
/// does not.
let private importElectionOf (body: ImportElection.Request) (request: WorkerRequest) (env: Env) (_ctx: ExecutionContext) : JS.Promise<WorkerResponse> =
    promise {
        if not (Server.Access.holdsAdminKey request env) then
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
                              "summary"; "two_party_preferred"; "next_due"; "source_url"; "boundaries"; "stage" ]
                            [ [| box e.Id; box j.Id; box e.HeldOn; box e.Seats; box e.Government; box e.GovernmentKey
                                 box e.Status; box e.Head; box e.Summary; box e.TwoPartyPreferred; box e.NextDue
                                 box e.SourceUrl; box e.Boundaries
                                 box (if e.Stage = "nominations" then "nominations" else "final") |] ]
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

/// POST /api/import/withdraw — take one general election, and everything under it, off the site.
/// For whoever holds the admin key. Refused where it would leave the election's jurisdiction with
/// no result at all: the site has a parliament for each of the nine.
let private withdrawElectionOf (body: WithdrawElection.Request) (request: WorkerRequest) (env: Env) (_ctx: ExecutionContext) : JS.Promise<WorkerResponse> =
    promise {
        if not (Server.Access.holdsAdminKey request env) then
            return unauthorized ()
        else
            let db = env.DB
            let! held = (bind (db.prepare Sql.holding) [| box body.Election |]).all()
            let gone (contests: int) =
                let resp : WithdrawElection.Response = { Election = body.Election; Contests = contests }
                okJson (encode resp |> Encode.toString 0)
            if held.results.Length = 0 then
                return gone 0
            else
                let row = held.results.[0]
                if stageOf row = "final" && rowInt row "others" = 0 then
                    return badRequest "it is the only result the site holds for its jurisdiction"
                else
                    let! _ = db.batch (Sql.clearElection |> List.map (fun sql -> bind (db.prepare sql) [| box body.Election |]) |> List.toArray)
                    return gone (rowInt row "contests")
    }

/// POST /api/import/portraits — replace the portraits an earlier import wrote for one jurisdiction
/// with those given. One the admin made or changed stays, and none is brought for its member. For
/// whoever holds the admin key; one batch, as an election's import is.
let private importPortraitsOf (body: ImportPortraits.Request) (request: WorkerRequest) (env: Env) (_ctx: ExecutionContext) : JS.Promise<WorkerResponse> =
    promise {
        if not (Server.Access.holdsAdminKey request env) then
            return unauthorized ()
        else
            let db = env.DB
            let statements =
                [ yield bind (db.prepare Sql.clearPortraits) [| box body.Jurisdiction |]
                  // created_at 0: not the admin's. A member who has one of the admin's is passed over.
                  yield! insertsUnlessHeld db "portraits"
                            [ "id"; "jurisdiction_id"; "electorate"; "member"; "thumb"; "image"; "credit"; "licence"
                              "licence_url"; "publisher"; "source_url"; "created_at" ]
                            (body.Portraits |> List.map (fun p ->
                                [| box p.Id; box body.Jurisdiction; box p.Electorate; box p.Member; box p.Thumb
                                   box p.Image; box p.Credit; box p.Licence; box p.LicenceUrl; box p.Publisher
                                   box p.SourceUrl; box 0 |])) ]
            let! _ = db.batch (List.toArray statements)
            let! kept = (bind (db.prepare Sql.keptPortraits) [| box body.Jurisdiction |]).all()
            let resp : ImportPortraits.Response =
                { Jurisdiction = body.Jurisdiction
                  Portraits = body.Portraits.Length
                  Kept = if kept.results.Length > 0 then rowInt kept.results.[0] "kept" else 0 }
            return okJson (encode resp |> Encode.toString 0)
    }

// Each POST as the generated routes take it: bound from `env`. Not yet under a rule.
let importElection (env: Env) : Hedge.Access.Bound<ImportElection.Request> =
    Hedge.Access.unguarded (fun body request ctx -> importElectionOf body request env ctx)
let withdrawElection (env: Env) : Hedge.Access.Bound<WithdrawElection.Request> =
    Hedge.Access.unguarded (fun body request ctx -> withdrawElectionOf body request env ctx)
let importPortraits (env: Env) : Hedge.Access.Bound<ImportPortraits.Request> =
    Hedge.Access.unguarded (fun body request ctx -> importPortraitsOf body request env ctx)
