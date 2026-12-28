module Server.Sql

/// Hand-written SQL for the index: read-only, and always about each jurisdiction's LATEST general
/// election and the contests (that election in each electorate, and by-elections since) under it.

/// A jurisdiction joined to its latest election.
let private latest = """
    SELECT j.id AS id, j.name AS name, j.level AS level, j.region AS region, j.chamber AS chamber,
           j.head_title AS head_title,
           e.id AS election_id, e.held_on AS held_on, e.seats AS seats, e.government AS government,
           e.government_key AS government_key, e.status AS status, e.head AS head, e.summary AS summary,
           e.two_party_preferred AS two_party_preferred, e.next_due AS next_due,
           e.source_url AS source_url, e.boundaries AS boundaries
    FROM jurisdictions j
    JOIN elections e ON e.jurisdiction_id = j.id
    WHERE e.held_on = (SELECT MAX(held_on) FROM elections WHERE jurisdiction_id = j.id)"""

/// Every jurisdiction with its latest election, in index order.
let latestElections = latest + " ORDER BY j.sort_order"

/// One jurisdiction with its latest election. Bind: [jurisdiction id].
let latestElection = latest + " AND j.id = ?"

/// Every party line (the index is nine elections; filtering in the handler is cheaper than nine queries).
let partyResults = """
    SELECT election_id, party, party_key, seats, seats_now, vote_share, note
    FROM party_results
    ORDER BY election_id, sort_order"""

/// One election's party lines. Bind: [election id].
let partyResultsOf = """
    SELECT election_id, party, party_key, seats, seats_now, vote_share, note
    FROM party_results
    WHERE election_id = ?
    ORDER BY sort_order"""

/// The members sitting for one election's parliament, each with the contest that put them there.
/// Bind: [election id].
let seatResultsOf = """
    SELECT s.electorate AS electorate, c.slug AS slug, s.member AS member, s.party AS party,
           s.party_key AS party_key, s.margin AS margin, s.against AS against,
           c.held_on AS elected_on, c.kind AS kind
    FROM seat_results s
    JOIN contests c ON c.id = s.contest_id
    WHERE s.election_id = ?
    ORDER BY s.sort_order"""

/// The seats filled since the general election, with who won each, the latest first.
/// Bind: [election id].
let changesOf = """
    SELECT c.electorate AS electorate, c.slug AS slug, c.held_on AS held_on, c.kind AS kind,
           c.cause AS cause, c.replaces AS replaces, c.outcome AS outcome,
           k.name AS member, k.party AS party, k.party_key AS party_key
    FROM contests c
    JOIN candidates k ON k.contest_id = c.id AND k.elected > 0
    WHERE c.election_id = ? AND c.kind <> 'general'
    ORDER BY c.held_on DESC, c.electorate"""

/// Every election held in one electorate under a jurisdiction's latest general election, the
/// latest first. Bind: [jurisdiction id; electorate slug].
let contestsOf = """
    SELECT c.id AS id, c.electorate AS electorate, c.slug AS slug, c.held_on AS held_on, c.kind AS kind,
           c.cause AS cause, c.replaces AS replaces, c.seats AS seats, c.enrolled AS enrolled,
           c.formal AS formal, c.informal AS informal, c.turnout AS turnout, c.quota AS quota,
           c.outcome AS outcome, c.swing AS swing, c.final_count AS final_count, c.source_url AS source_url
    FROM contests c
    JOIN elections e ON e.id = c.election_id
    WHERE e.jurisdiction_id = ?
      AND e.held_on = (SELECT MAX(held_on) FROM elections WHERE jurisdiction_id = e.jurisdiction_id)
      AND c.slug = ?
    ORDER BY c.held_on DESC"""

/// Everyone who stood in those contests, in each contest's own order. Bind: as contestsOf.
let candidatesOf = """
    SELECT k.contest_id AS contest_id, k.name AS name, k.party AS party, k.party_key AS party_key,
           k.votes AS votes, k.share AS share, k.swing AS swing, k.elected AS elected,
           k.final_votes AS final_votes, k.final_share AS final_share
    FROM candidates k
    JOIN contests c ON c.id = k.contest_id
    JOIN elections e ON e.id = c.election_id
    WHERE e.jurisdiction_id = ?
      AND e.held_on = (SELECT MAX(held_on) FROM elections WHERE jurisdiction_id = e.jurisdiction_id)
      AND c.slug = ?
    ORDER BY k.contest_id, k.sort_order"""
