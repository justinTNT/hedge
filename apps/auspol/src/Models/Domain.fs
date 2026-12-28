module Models.Domain

open Hedge.Interface

/// A political index of Australia's nine parliaments: for each, its last general election, the
/// result by party, and the result of the last election held in every seat: the general election,
/// or a by-election since. Everything here is edited in the admin, so the index is brought up to
/// date after an election without a deploy: add the new Election (or the by-election's Contest) and
/// its results, and the site shows it because it is the latest.

/// A parliament the index covers: the Commonwealth, a state or a territory. `Id` is its short
/// code ("cth", "nsw", "act"), which is also its address on the site.
[<Table "jurisdictions">]
type Jurisdiction = {
    Id: PrimaryKey<string>
    Name: string
    /// "federal", "state" or "territory".
    Level: string
    /// The state or territory on the map, as an AusMap region code ("NSW"); "" for the Commonwealth.
    Region: string
    /// The house government is formed in: the one the index reports.
    Chamber: string
    /// What the head of government is called: "Premier".
    HeadTitle: string
    SortOrder: int
}

/// A general election for a jurisdiction's chamber. The site shows each jurisdiction's latest.
[<Table "elections">]
[<Index("JurisdictionId", "HeldOn")>]
type Election = {
    Id: PrimaryKey<string>
    JurisdictionId: ForeignKey<Jurisdiction>
    HeldOn: EditableDate
    /// Seats in the chamber.
    Seats: int
    /// Who formed government: "Labor", "Coalition".
    Government: string
    /// That party's key (see PartyResult.PartyKey).
    GovernmentKey: string
    /// "majority" or "minority".
    Status: string
    /// The head of government the election produced.
    Head: string
    /// A sentence or two the numbers do not say: who supports a minority government, a change of leader.
    Summary: string
    /// The two-party-preferred result as published, "" where none is.
    TwoPartyPreferred: string
    /// When the next election is due, in words.
    NextDue: string
    SourceUrl: string
    /// The electorate boundaries the election was fought on: the id of a map layer
    /// (public/geo/<id>.json). Its feature names are the electorate names of the SeatResults. An
    /// election on unchanged boundaries names the same layer as the one before it.
    Boundaries: string
}

/// One party's line in an election's result.
[<Table "party_results">]
[<Index("ElectionId", "SortOrder")>]
type PartyResult = {
    Id: PrimaryKey<string>
    ElectionId: ForeignKey<Election>
    Party: string
    /// The party's key, which picks its colour: "alp", "coa", "lib", "nat", "lnp", "clp", "grn",
    /// "onp", "ind", ... The client groups the keys into the colours it draws (the Coalition parties
    /// share one); a key it does not know is drawn in the neutral grey.
    PartyKey: string
    /// Seats won at the general election.
    Seats: int
    /// Seats held once the by-elections since are counted: each seat by the last election held in
    /// it. A member who changes party without facing an election does not move this.
    SeatsNow: int
    /// First-preference share, in per cent, as published: "34.56".
    VoteShare: string
    /// What the line is made of, where it is a grouping: "Liberal 25 · Nationals 11".
    Note: string
    SortOrder: int
}

/// One election in one electorate: the general election there, or a by-election held since (in a
/// multi-member electorate a casual vacancy is filled by a countback instead). An electorate's page
/// shows them all, the latest first.
[<Table "contests">]
[<Index("ElectionId", "Slug", "HeldOn")>]
type Contest = {
    Id: PrimaryKey<string>
    /// The general election whose parliament this contest belongs to.
    ElectionId: ForeignKey<Election>
    /// The electorate's name, as the election's boundary layer spells it.
    Electorate: string
    /// The electorate's address under its jurisdiction: "port-macquarie".
    Slug: string
    HeldOn: EditableDate
    /// "general", "by-election" or "countback".
    Kind: string
    /// Why the seat fell vacant: "Resignation of Dominic Perrottet". "" at a general election.
    Cause: string
    /// The member whose seat the contest filled. "" at a general election.
    Replaces: string
    /// Members the contest elected: one, or at a general election the electorate's whole number.
    Seats: int
    /// Electors on the roll, where the source gives it.
    Enrolled: int option
    Formal: int option
    Informal: int option
    /// Votes cast, formal and informal.
    Turnout: int option
    /// The quota for election, in a multi-member electorate.
    Quota: int option
    /// The result in a phrase, as published: "Labor hold", "Greens gain from Labor".
    Outcome: string
    /// The swing to the winner in the final count, as published: "+3.4".
    Swing: string
    /// What the candidates' final figures are: "tcp" (two-candidate-preferred), "tpp"
    /// (two-party-preferred) or "" where there is no such count.
    FinalCount: string
    SourceUrl: string
}

/// One candidate in a contest, elected or not.
[<Table "candidates">]
[<Index("ContestId", "SortOrder")>]
type Candidate = {
    Id: PrimaryKey<string>
    ContestId: ForeignKey<Contest>
    Name: string
    Party: string
    PartyKey: string
    /// First-preference votes.
    Votes: int
    /// First-preference share, in per cent, as published: "34.5".
    Share: string
    /// The change in that share since the election before, as published: "+2.1".
    Swing: string
    /// 0 if not elected; otherwise the order of election (1 in a single-member electorate).
    Elected: int
    /// Votes in the final count after preferences, for the two candidates left in it.
    FinalVotes: int option
    /// Share of that count, in per cent, as published. "" for a candidate not in it.
    FinalShare: string
    SortOrder: int
}

/// One member sitting: who holds a seat after the last election held in it. A single-member
/// electorate has one row; a multi-member one (Tasmania, the ACT) has a row for each member, in the
/// order they were elected. After a by-election the row is the by-election's winner.
[<Table "seat_results">]
[<Index("ElectionId", "SortOrder")>]
type SeatResult = {
    Id: PrimaryKey<string>
    ElectionId: ForeignKey<Election>
    /// The contest that put the member in the seat.
    ContestId: ForeignKey<Contest>
    /// The electorate's name, as its boundary layer spells it.
    Electorate: string
    Member: string
    Party: string
    PartyKey: string
    /// The winner's share of the two-candidate-preferred count, in per cent, as published: "56.3".
    /// "" where there is no such count (multi-member electorates).
    Margin: string
    /// The party of the other candidate in that count.
    Against: string
    SortOrder: int
}
