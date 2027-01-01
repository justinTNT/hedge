module Server.Sql

/// Hand-written SQL for the index: read-only. A parliament is a jurisdiction at one of its general
/// elections, with the contests under it (that election in each electorate, and the by-elections
/// before the next); unless an election is asked for by id, it is the jurisdiction's latest whose
/// result is in.

/// An election whose result is in: any but one still at nominations (its candidates declared,
/// nothing counted). `e` is the elections table's name in the query.
let private decided (e: string) = e + ".stage <> 'nominations'"

/// The day of a jurisdiction's latest election whose result is in: the election its parliament
/// came from. `jurisdiction` is the SQL for the jurisdiction's id.
let private parliamentDay (jurisdiction: string) =
    "(SELECT MAX(d.held_on) FROM elections d WHERE d.jurisdiction_id = " + jurisdiction + " AND " + decided "d" + ")"

/// A jurisdiction joined to its elections.
let private elections = """
    SELECT j.id AS id, j.name AS name, j.level AS level, j.region AS region, j.chamber AS chamber,
           j.head_title AS head_title,
           e.id AS election_id, e.held_on AS held_on, e.seats AS seats, e.government AS government,
           e.government_key AS government_key, e.status AS status, e.head AS head, e.summary AS summary,
           e.two_party_preferred AS two_party_preferred, e.next_due AS next_due,
           e.source_url AS source_url, e.boundaries AS boundaries, e.stage AS stage
    FROM jurisdictions j
    JOIN elections e ON e.jurisdiction_id = j.id"""

/// A jurisdiction joined to its latest election whose result is in.
let private latest =
    elections + """
    WHERE """ + decided "e" + " AND e.held_on = " + parliamentDay "j.id"

/// Every jurisdiction with its latest election whose result is in, in index order.
let latestElections = latest + " ORDER BY j.sort_order"

/// One jurisdiction with its latest election whose result is in. Bind: [jurisdiction id].
let latestElection = latest + " AND j.id = ?"

/// The elections in progress, of every jurisdiction: each with how many electorates it is held in
/// and how many candidates stand. One to a jurisdiction at most, and usually none at all.
let upcoming = """
    SELECT e.jurisdiction_id AS jurisdiction_id, e.id AS id, e.held_on AS held_on,
           (SELECT COUNT(*) FROM contests c WHERE c.election_id = e.id) AS electorates,
           (SELECT COUNT(*) FROM candidates k JOIN contests c ON c.id = k.contest_id
            WHERE c.election_id = e.id) AS candidates
    FROM elections e
    WHERE NOT (""" + decided "e" + """)
    ORDER BY e.held_on DESC"""

/// One election, with its jurisdiction. Bind: [election id].
let electionById = elections + " WHERE e.id = ?"

/// The general elections held for a jurisdiction, the latest first. Bind: [jurisdiction id].
let electionsOf = """
    SELECT id, held_on, stage FROM elections WHERE jurisdiction_id = ? ORDER BY held_on DESC"""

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

/// A portrait is of the member of its name sitting for its electorate in its jurisdiction's
/// parliament: joined to seat_results `s` and its election `e`, it matches no one else.
let private portraitOfSitting =
    """
    p.jurisdiction_id = e.jurisdiction_id AND p.electorate = s.electorate AND p.member = s.member
    AND e.held_on = """ + parliamentDay "e.jurisdiction_id"

/// A portrait's picture for a list, and for a page: each stands in for the other if it is empty.
let private listPhoto = "COALESCE(NULLIF(p.thumb, ''), p.image, '')"
let private pagePhoto = "COALESCE(NULLIF(p.image, ''), p.thumb, '')"

/// The members sitting for one election's parliament, each with the contest that put them there
/// and, in the present parliament, their photograph where there is one. Bind: [election id].
let seatResultsOf = """
    SELECT s.electorate AS electorate, c.slug AS slug, s.member AS member, s.party AS party,
           s.party_key AS party_key, s.margin AS margin, s.against AS against,
           c.held_on AS elected_on, c.kind AS kind, """ + listPhoto + """ AS photo
    FROM seat_results s
    JOIN contests c ON c.id = s.contest_id
    JOIN elections e ON e.id = s.election_id
    LEFT JOIN portraits p ON""" + portraitOfSitting + """
    WHERE s.election_id = ?
    ORDER BY s.sort_order"""

/// The seats filled since the general election, with who won each, the latest first. A
/// supplementary election is not one of them: it is the general election in its electorate.
/// Bind: [election id].
let changesOf = """
    SELECT c.electorate AS electorate, c.slug AS slug, c.held_on AS held_on, c.kind AS kind,
           c.cause AS cause, c.replaces AS replaces, c.outcome AS outcome,
           k.name AS member, k.party AS party, k.party_key AS party_key
    FROM contests c
    JOIN candidates k ON k.contest_id = c.id AND k.elected > 0
    WHERE c.election_id = ? AND c.kind NOT IN ('general', 'supplementary')
    ORDER BY c.held_on DESC, c.electorate"""

/// Every election held in an electorate of that name, under whichever of the jurisdiction's
/// general elections, the latest first. Bind: [jurisdiction id; electorate slug].
let contestsOf = """
    SELECT c.id AS id, c.election_id AS election_id, c.electorate AS electorate, c.slug AS slug,
           c.held_on AS held_on, c.kind AS kind,
           c.cause AS cause, c.replaces AS replaces, c.seats AS seats, c.enrolled AS enrolled,
           c.formal AS formal, c.informal AS informal, c.turnout AS turnout, c.quota AS quota,
           c.outcome AS outcome, c.swing AS swing, c.final_count AS final_count, c.source_url AS source_url,
           e.stage AS stage
    FROM contests c
    JOIN elections e ON e.id = c.election_id
    WHERE e.jurisdiction_id = ?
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
      AND c.slug = ?
    ORDER BY k.contest_id, k.sort_order"""

/// The photographs of the members now sitting for an electorate, in the order they were elected.
/// Bind: [jurisdiction id; electorate slug].
let portraitsOf = """
    SELECT p.member AS member, """ + pagePhoto + """ AS image, p.credit AS credit, p.licence AS licence,
           p.licence_url AS licence_url, p.publisher AS publisher, p.source_url AS source_url
    FROM seat_results s
    JOIN contests c ON c.id = s.contest_id
    JOIN elections e ON e.id = s.election_id
    JOIN portraits p ON""" + portraitOfSitting + """
    WHERE e.jurisdiction_id = ?
      AND c.slug = ?
    ORDER BY s.sort_order"""

/// Everyone standing at one election, electorate by electorate, each electorate's in the order
/// its contest lists them. Bind: [election id].
let nomineesOf = """
    SELECT c.electorate AS electorate, c.slug AS slug, k.name AS name, k.party AS party,
           k.party_key AS party_key
    FROM candidates k
    JOIN contests c ON c.id = k.contest_id
    WHERE c.election_id = ?
    ORDER BY c.electorate, c.held_on, k.sort_order"""

// -- a party at an election --

/// A contest of the general election itself, not one of the parliament that followed it.
let private first = "c.kind IN ('general', 'supplementary')"

/// Every party that stood in a contest under one general election, by the name its candidates
/// stood under, with what it took at the general election itself (nothing, for a party that stood
/// only at a by-election since): by seats, then by votes. Bind: [election id].
let partiesAt = """
    SELECT k.party AS party, k.party_key AS party_key,
           SUM(CASE WHEN """ + first + """ THEN 1 ELSE 0 END) AS candidates,
           COUNT(DISTINCT CASE WHEN """ + first + """ THEN c.id END) AS contested,
           SUM(CASE WHEN """ + first + """ THEN k.votes ELSE 0 END) AS votes,
           SUM(CASE WHEN """ + first + """ AND k.elected > 0 THEN 1 ELSE 0 END) AS seats
    FROM candidates k
    JOIN contests c ON c.id = k.contest_id
    WHERE c.election_id = ?
    GROUP BY k.party, k.party_key
    ORDER BY seats DESC, votes DESC, candidates DESC, k.party"""

/// A party's candidates in every contest under one general election, each with its contest, how
/// many stood there and where the candidate came among them on first preferences.
/// Bind: [election id; party].
let runnersOf = """
    SELECT c.id AS contest_id, c.electorate AS electorate, c.slug AS slug, c.held_on AS held_on,
           c.kind AS kind, c.seats AS seats, c.formal AS formal, c.quota AS quota,
           c.final_count AS final_count,
           k.name AS name, k.votes AS votes, k.share AS share, k.swing AS swing, k.elected AS elected,
           k.final_votes AS final_votes, k.final_share AS final_share,
           (SELECT COUNT(*) FROM candidates o WHERE o.contest_id = c.id) AS field,
           (SELECT COUNT(*) FROM candidates o WHERE o.contest_id = c.id AND o.votes > k.votes) + 1 AS place
    FROM candidates k
    JOIN contests c ON c.id = k.contest_id
    WHERE c.election_id = ? AND k.party = ?
    ORDER BY c.electorate, c.held_on, k.votes DESC"""

/// Who decided each contest under one general election: the candidates elected, and those in a
/// final count. Bind: [election id].
let decidersOf = """
    SELECT c.id AS contest_id, c.slug AS slug, c.kind AS kind,
           k.name AS name, k.party AS party, k.party_key AS party_key,
           k.elected AS elected, k.final_share AS final_share
    FROM candidates k
    JOIN contests c ON c.id = k.contest_id
    WHERE c.election_id = ? AND (k.elected > 0 OR k.final_votes IS NOT NULL)
    ORDER BY c.id, k.elected = 0, k.elected, k.final_votes DESC"""

/// A party at each general election held for a jurisdiction, the latest first.
let private showings (which: string) = """
    SELECT e.id AS election_id, e.held_on AS held_on, e.stage AS stage, e.seats AS chamber, k.party AS party,
           COUNT(*) AS candidates, COUNT(DISTINCT c.id) AS contested, SUM(k.votes) AS votes,
           SUM(CASE WHEN k.elected > 0 THEN 1 ELSE 0 END) AS seats
    FROM candidates k
    JOIN contests c ON c.id = k.contest_id
    JOIN elections e ON e.id = c.election_id
    WHERE e.jurisdiction_id = ? AND """ + first + " AND " + which + """
    GROUP BY e.id, k.party
    ORDER BY e.held_on DESC, votes DESC, candidates DESC"""

/// The party known by its key: one that has a key of its own keeps it when its name changes.
/// Bind: [jurisdiction id; party key].
let showingsByKey = showings "k.party_key = ?"

/// The party known by its name: one that shares a key with others. Bind: [jurisdiction id; party].
let showingsByName = showings "k.party = ?"

/// Each general election held for a jurisdiction: the electorates it was held in and the first
/// preferences cast. Bind: [jurisdiction id].
let turnoutsOf = """
    SELECT c.election_id AS election_id, COUNT(DISTINCT c.id) AS electorates, SUM(k.votes) AS votes
    FROM candidates k
    JOIN contests c ON c.id = k.contest_id
    JOIN elections e ON e.id = c.election_id
    WHERE e.jurisdiction_id = ? AND """ + first + """
    GROUP BY c.election_id"""

/// Everyone elected at a general election itself, by electorate. Bind: [election id].
let electedAt = """
    SELECT c.electorate AS electorate, c.slug AS slug, k.name AS name, k.party AS party,
           k.party_key AS party_key
    FROM candidates k
    JOIN contests c ON c.id = k.contest_id
    WHERE c.election_id = ? AND """ + first + """ AND k.elected > 0
    ORDER BY c.electorate, k.elected"""

/// The seats a party held once the last election of a parliament had been held in each.
/// Bind: [election id; party].
let seatsNowOf = "SELECT COUNT(*) AS seats FROM seat_results WHERE election_id = ? AND party = ?"

// -- replacing an election (the import) --

/// Everything under one election, children first. Bind each: [election id].
let clearElection = [
    "DELETE FROM candidates WHERE contest_id IN (SELECT id FROM contests WHERE election_id = ?)"
    "DELETE FROM seat_results WHERE election_id = ?"
    "DELETE FROM contests WHERE election_id = ?"
    "DELETE FROM party_results WHERE election_id = ?"
    "DELETE FROM elections WHERE id = ?"
]

/// An election as the site holds it, for taking it off: its stage, how many contests are under
/// it, and how many other elections of its jurisdiction have a result. No row if the site does
/// not hold it. Bind: [election id].
let holding = """
    SELECT e.stage AS stage,
           (SELECT COUNT(*) FROM contests c WHERE c.election_id = e.id) AS contests,
           (SELECT COUNT(*) FROM elections d
            WHERE d.jurisdiction_id = e.jurisdiction_id AND d.id <> e.id AND """ + decided "d" + """) AS others
    FROM elections e
    WHERE e.id = ?"""

/// A jurisdiction, new or as it now is.
let putJurisdiction = """
    INSERT INTO jurisdictions (id, name, level, region, chamber, head_title, sort_order)
    VALUES (?, ?, ?, ?, ?, ?, ?)
    ON CONFLICT(id) DO UPDATE SET name = excluded.name, level = excluded.level, region = excluded.region,
        chamber = excluded.chamber, head_title = excluded.head_title, sort_order = excluded.sort_order"""

/// "INSERT INTO t (a, b) VALUES (?, ?), (?, ?)" for `rows` rows.
let insertRows (table: string) (columns: string list) (rows: int) =
    let one = "(" + String.concat ", " (columns |> List.map (fun _ -> "?")) + ")"
    sprintf "INSERT INTO %s (%s) VALUES %s" table (String.concat ", " columns) (String.concat ", " (List.replicate rows one))

// -- replacing a jurisdiction's portraits (their import) --

/// "INSERT OR IGNORE …": a row whose key, or whose member, the table already has is passed over.
let insertRowsUnlessHeld (table: string) (columns: string list) (rows: int) =
    (insertRows table columns rows).Replace ("INSERT INTO", "INSERT OR IGNORE INTO")

/// The portraits that are the admin's: it stamps the ones it makes and the ones it changes.
let private adminsOwn = "(created_at > 0 OR updated_at IS NOT NULL)"

/// What an import wrote and nobody has changed since. Bind: [jurisdiction id].
let clearPortraits = "DELETE FROM portraits WHERE jurisdiction_id = ? AND NOT " + adminsOwn

/// How many of a jurisdiction's portraits are the admin's. Bind: [jurisdiction id].
let keptPortraits = "SELECT COUNT(*) AS kept FROM portraits WHERE jurisdiction_id = ? AND " + adminsOwn
