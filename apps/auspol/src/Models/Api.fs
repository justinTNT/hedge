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

    /// An election in progress: its candidates are declared and its result is not in.
    type Upcoming = {
        /// The election's id, "nsw-2027".
        Election: string
        /// Polling day, as seconds since the epoch at UTC midnight.
        HeldOn: int
        Electorates: int
        Candidates: int
    }

    /// A jurisdiction and one of its general elections: on the index, the last whose result is in.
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
        /// "final", or "nominations" for an election whose result is not in: it has candidates
        /// and no figures, no party lines and no members.
        Stage: string
        Parties: PartyLine list
        /// The jurisdiction's election in progress, where it has one (which may be this one).
        Upcoming: Upcoming option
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
        /// "final" or "nominations".
        Stage: string
    }

    /// A candidate at an election whose result is not in.
    type Nominee = {
        Electorate: string
        Slug: string
        Name: string
        Party: string
        Key: string
    }

    /// A party that stood at a general election, by the name its candidates stood under. A line
    /// of the result may count several of them together (the Coalition's parties); each has a
    /// page of its own.
    type PartyRef = {
        Party: string
        /// Its address under the election: "labor" in "/nsw/2023/labor".
        Slug: string
        Key: string
        Candidates: int
        /// Electorates it stood in.
        Contested: int
        Votes: int
        /// Its share of every first preference cast, in per cent, to two places.
        VoteShare: string
        /// Seats won at the general election.
        Seats: int
    }

    type Response = {
        Entry: GetIndex.Entry
        /// Every party that stood at the general election: by seats won, then by votes.
        Parties: PartyRef list
        /// Who sat for each seat once the last election of that parliament had been held in it.
        Seats: Seat list
        /// By-elections and countbacks of that parliament, the latest first.
        Changes: Change list
        /// For an election whose result is not in: everyone standing, electorate by electorate,
        /// each electorate's in the commission's order. [] for any other.
        Nominees: Nominee list
        /// Every general election held for the jurisdiction that the index has, the latest first.
        Elections: ElectionRef list
    }

    // Path param is the jurisdiction's id ("nsw") for the latest election whose result is in, or
    // an election's id ("nsw-2019") for that one.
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
        /// That election's stage: "final", or "nominations" where nothing is counted yet and the
        /// candidates carry no figures.
        Stage: string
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
        /// Every election held in an electorate of this name that the index has, the latest first:
        /// an election in progress is the first of them.
        Contests: Contest list
        /// The photographs the index has of the members sitting for it now.
        Photographs: Photograph list
    }

    // Path param is the jurisdiction's id and the electorate's slug, joined: "nsw-port-macquarie".
    let endpoint : GetBy<Response> = GetBy (sprintf "/api/electorate/%s")

module GetParty =
    // One party at one general election: where it stood, how each of its candidates did, and how
    // that compares with the elections either side. A party is the name its candidates stood
    // under; the page is worked out from their results, so there is one for every party at every
    // election the index holds.

    /// Which party: its address, "labor".
    type Query = { Party: string }

    /// One of the party's candidates in a contest.
    type Runner = {
        Name: string
        Votes: int
        Share: string
        Swing: string
        /// 0 if not elected; otherwise the order of election.
        Elected: int
        FinalVotes: int option
        FinalShare: string
        /// Where the candidate came on first preferences among everyone who stood: 1 had the most.
        Place: int
    }

    /// Someone else who decided a contest: a candidate elected, or one in its final count.
    type Rival = {
        Name: string
        Party: string
        Key: string
        Elected: int
        FinalShare: string
    }

    /// One contest the party stood in.
    type Standing = {
        Electorate: string
        Slug: string
        HeldOn: int
        Kind: string
        /// Members the contest elected, and how many candidates stood for them.
        Seats: int
        Field: int
        Formal: int option
        Quota: int option
        FinalCount: string
        /// The party's candidates there, by first preferences.
        Runners: Runner list
        Rivals: Rival list
        /// Seats the party won in an electorate of this name at the general election before.
        /// None where there was no electorate of this name then, or the index holds no election
        /// before, and for a by-election.
        Before: int option
    }

    /// A seat the party won at the general election before, in an electorate it did not stand in
    /// at this one.
    type Former = {
        Electorate: string
        Slug: string
        Member: string
        /// Whether an electorate of that name was contested at this election at all.
        Contested: bool
    }

    /// The party at one general election of the jurisdiction.
    type Showing = {
        Election: string
        HeldOn: int
        /// "final", or "nominations" for an election whose result is not in: its candidates,
        /// and no votes or seats.
        Stage: string
        /// What its candidates stood as then, and its address under that election.
        Party: string
        Slug: string
        /// Seats in the chamber, and the electorates they were elected from.
        Chamber: int
        Electorates: int
        Candidates: int
        /// Electorates it stood in.
        Contested: int
        Votes: int
        /// Its share of every first preference cast, in per cent, to two places.
        VoteShare: string
        Seats: int
    }

    type Response = {
        Entry: GetIndex.Entry
        Party: string
        Slug: string
        Key: string
        /// Seats it held once the last election of that parliament had been held in each.
        SeatsNow: int
        /// The general election, electorate by electorate, in the electorates' order.
        Standings: Standing list
        /// The by-elections and countbacks of that parliament it stood in, the latest first.
        Since: Standing list
        Formers: Former list
        /// Every general election the index holds for the jurisdiction at which the party stood,
        /// the latest first. A party is followed from one election to the next by its key where
        /// it has one of its own, and by its name where it shares "oth" or "ind".
        History: Showing list
        /// Every party that stood at this general election: by seats won, then by votes.
        Parties: GetJurisdiction.PartyRef list
        /// Every general election the index holds for the jurisdiction, the latest first.
        Elections: GetJurisdiction.ElectionRef list
    }

    // Path param is the election's id ("nsw-2023"); the party is the query.
    let endpoint : GetByQuery<Query, Response> = GetByQuery (sprintf "/api/election/%s/party")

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
        /// "final" or "nominations".
        Stage: string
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

module WithdrawElection =
    // Take one general election, and everything under it, off the site. The way back from an
    // election sent by mistake (the import puts one on), and how a rehearsal sets a site to the
    // day before an election. Portraits stay: they are matched to a member when read.

    type Request = {
        /// The election's id, "nsw-2027".
        Election: string
    }

    type Response = {
        Election: string
        /// How many contests went with it: 0 if the site did not hold the election.
        Contests: int
    }

    // The handler needs the request for its admin key.
    let requestContext = true
    let endpoint : Post<Request, Response> = Post "/api/import/withdraw"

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
