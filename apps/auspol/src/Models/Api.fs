module Models.Api

open Hedge.Interface

module GetIndex =
    /// One party's line in a result.
    type PartyLine = {
        Party: string
        Key: string
        Seats: int
        /// Seats once the by-elections since the general election are counted.
        SeatsNow: int
        VoteShare: string
        Note: string
    }

    /// A jurisdiction and its last election.
    type Entry = {
        Id: string
        Name: string
        Level: string
        Region: string
        Chamber: string
        HeadTitle: string
        /// The election day, as seconds since the epoch at UTC midnight.
        HeldOn: int
        Seats: int
        Government: string
        GovernmentKey: string
        Status: string
        Head: string
        Summary: string
        TwoPartyPreferred: string
        NextDue: string
        SourceUrl: string
        Boundaries: string
        Parties: PartyLine list
    }

    /// Every jurisdiction, in index order (the Commonwealth first).
    type Response = { Entries: Entry list }

    let endpoint : Get<Response> = Get "/api/index"

module GetJurisdiction =
    /// One member sitting; a multi-member electorate has several, in the order they were elected.
    type Seat = {
        Electorate: string
        /// The electorate's address under its jurisdiction: "/nsw/port-macquarie".
        Slug: string
        Member: string
        Party: string
        Key: string
        Margin: string
        Against: string
        /// The election that put the member there: its day (seconds since the epoch at UTC
        /// midnight) and its kind, "general", "by-election" or "countback".
        ElectedOn: int
        Kind: string
    }

    /// A seat filled since the general election.
    type Change = {
        Electorate: string
        Slug: string
        HeldOn: int
        Kind: string
        Cause: string
        Replaces: string
        Member: string
        Party: string
        Key: string
        Outcome: string
    }

    type Response = {
        Entry: GetIndex.Entry
        Seats: Seat list
        /// By-elections and countbacks since the general election, the latest first.
        Changes: Change list
    }

    // Path param is the jurisdiction's id ("nsw").
    let endpoint : GetBy<Response> = GetBy (sprintf "/api/jurisdiction/%s")

module GetElectorate =
    type Candidate = {
        Name: string
        Party: string
        Key: string
        Votes: int
        Share: string
        Swing: string
        /// 0 if not elected; otherwise the order of election.
        Elected: int
        FinalVotes: int option
        FinalShare: string
    }

    /// One election held in the electorate, with everyone who stood.
    type Contest = {
        HeldOn: int
        Kind: string
        Cause: string
        Replaces: string
        Seats: int
        Enrolled: int option
        Formal: int option
        Informal: int option
        Turnout: int option
        Quota: int option
        Outcome: string
        Swing: string
        FinalCount: string
        SourceUrl: string
        Candidates: Candidate list
    }

    type Response = {
        /// The jurisdiction's id.
        Jurisdiction: string
        Electorate: string
        Slug: string
        /// The latest first: any by-elections, then the general election.
        Contests: Contest list
    }

    // Path param is the jurisdiction's id and the electorate's slug, joined: "nsw-port-macquarie".
    let endpoint : GetBy<Response> = GetBy (sprintf "/api/electorate/%s")
