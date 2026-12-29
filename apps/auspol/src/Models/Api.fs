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

    /// A jurisdiction and one of its general elections: on the index, its last.
    type Entry = {
        Id: string
        /// The election's id: the jurisdiction's and the year, "nsw-2023".
        Election: string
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
        /// The address of a small photograph of the member; "" where the index has none, and for
        /// every member of a parliament before the present one.
        Photo: string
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

    /// A general election the index holds for the jurisdiction.
    type ElectionRef = {
        Id: string
        HeldOn: int
    }

    type Response = {
        Entry: GetIndex.Entry
        /// Who sat for each seat once the last election of that parliament had been held in it.
        Seats: Seat list
        /// By-elections and countbacks of that parliament, the latest first.
        Changes: Change list
        /// Every general election held for the jurisdiction that the index has, the latest first.
        Elections: ElectionRef list
    }

    // Path param is the jurisdiction's id ("nsw") for its latest election, or an election's id
    // ("nsw-2019") for that one.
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
        /// The general election whose parliament it belongs to: that election's id.
        Election: string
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

    /// A sitting member's photograph, and the credit its licence asks for.
    type Photograph = {
        Member: string
        Image: string
        /// Who made it; "" where no one is named.
        Credit: string
        /// The licence's short name, and where its terms are ("" where there is nothing to link to).
        Licence: string
        LicenceUrl: string
        /// Who publishes it, and its page there.
        Publisher: string
        SourceUrl: string
    }

    type Response = {
        /// The jurisdiction's id.
        Jurisdiction: string
        Electorate: string
        Slug: string
        /// Every election held in an electorate of this name that the index has, the latest first.
        Contests: Contest list
        /// The photographs the index has of the members sitting for it now.
        Photographs: Photograph list
    }

    // Path param is the jurisdiction's id and the electorate's slug, joined: "nsw-port-macquarie".
    let endpoint : GetBy<Response> = GetBy (sprintf "/api/electorate/%s")

module ImportElection =
    // One general election and everything under it, as the rows the database keeps: what
    // scripts/build_seed.py works out from the data files, once they pass its checks. Whatever
    // the database holds for that election is replaced, all of it or none. It is how results
    // reach a site that is already running: an election loaded later, or a count as it comes in.
    // (The generator names a codec after its type alone, so these are not called what the rows
    // above are.)

    type PutJurisdiction = {
        Id: string
        Name: string
        Level: string
        Region: string
        Chamber: string
        HeadTitle: string
        SortOrder: int
    }

    type PutElection = {
        Id: string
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
    }

    type PutParty = {
        Id: string
        Party: string
        Key: string
        Seats: int
        SeatsNow: int
        VoteShare: string
        Note: string
    }

    type PutCandidate = {
        Id: string
        Name: string
        Party: string
        Key: string
        Votes: int
        Share: string
        Swing: string
        Elected: int
        FinalVotes: int option
        FinalShare: string
    }

    type PutContest = {
        Id: string
        Electorate: string
        Slug: string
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
        Candidates: PutCandidate list
    }

    type PutSeat = {
        Id: string
        /// The id of the contest that filled it.
        Contest: string
        Electorate: string
        Member: string
        Party: string
        Key: string
        Margin: string
        Against: string
    }

    /// Each list is in the order its rows are shown.
    type Request = {
        Jurisdiction: PutJurisdiction
        Election: PutElection
        Parties: PutParty list
        Contests: PutContest list
        Seats: PutSeat list
    }

    type Response = {
        Election: string
        Contests: int
        Candidates: int
        Seats: int
    }

    // The handler needs the request for its admin key.
    let requestContext = true
    let endpoint : Post<Request, Response> = Post "/api/import/election"

module ImportPortraits =
    // One jurisdiction's portraits, as data/portraits/<jurisdiction>.json has them. What an earlier
    // import wrote for that jurisdiction is replaced, all of it or none. A portrait made or changed
    // in the admin is not: it stays, and nothing is brought for its member. An election's import
    // leaves portraits alone: they are found on their own, and matched to a member when read.

    type PutPortrait = {
        Id: string
        Electorate: string
        Member: string
        Thumb: string
        Image: string
        Credit: string
        Licence: string
        LicenceUrl: string
        Publisher: string
        SourceUrl: string
    }

    type Request = {
        /// The jurisdiction's id.
        Jurisdiction: string
        Portraits: PutPortrait list
    }

    type Response = {
        Jurisdiction: string
        /// How many were sent, and how many of the jurisdiction's portraits are the admin's own.
        Portraits: int
        Kept: int
    }

    // The handler needs the request for its admin key.
    let requestContext = true
    let endpoint : Post<Request, Response> = Post "/api/import/portraits"
