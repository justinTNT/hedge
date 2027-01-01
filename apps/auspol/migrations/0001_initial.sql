-- Auto-generated migration for site: default (db: auspol-db)

-- New table: jurisdictions
CREATE TABLE jurisdictions (
    id TEXT PRIMARY KEY,
    name TEXT NOT NULL,
    level TEXT NOT NULL,
    region TEXT NOT NULL,
    chamber TEXT NOT NULL,
    head_title TEXT NOT NULL,
    sort_order INTEGER NOT NULL
);

-- New table: elections
CREATE TABLE elections (
    id TEXT PRIMARY KEY,
    jurisdiction_id TEXT NOT NULL,
    held_on INTEGER NOT NULL,
    seats INTEGER NOT NULL,
    government TEXT NOT NULL,
    government_key TEXT NOT NULL,
    status TEXT NOT NULL,
    head TEXT NOT NULL,
    summary TEXT NOT NULL,
    two_party_preferred TEXT NOT NULL,
    next_due TEXT NOT NULL,
    source_url TEXT NOT NULL,
    boundaries TEXT NOT NULL,
    FOREIGN KEY (jurisdiction_id) REFERENCES jurisdictions(id)
);
CREATE INDEX idx_elections_jurisdiction_id ON elections(jurisdiction_id);
CREATE INDEX idx_elections_jurisdiction_id_held_on ON elections(jurisdiction_id, held_on);

-- New table: party_results
CREATE TABLE party_results (
    id TEXT PRIMARY KEY,
    election_id TEXT NOT NULL,
    party TEXT NOT NULL,
    party_key TEXT NOT NULL,
    seats INTEGER NOT NULL,
    seats_now INTEGER NOT NULL,
    vote_share TEXT NOT NULL,
    note TEXT NOT NULL,
    sort_order INTEGER NOT NULL,
    FOREIGN KEY (election_id) REFERENCES elections(id)
);
CREATE INDEX idx_party_results_election_id ON party_results(election_id);
CREATE INDEX idx_party_results_election_id_sort_order ON party_results(election_id, sort_order);

-- New table: contests
CREATE TABLE contests (
    id TEXT PRIMARY KEY,
    election_id TEXT NOT NULL,
    electorate TEXT NOT NULL,
    slug TEXT NOT NULL,
    held_on INTEGER NOT NULL,
    kind TEXT NOT NULL,
    cause TEXT NOT NULL,
    replaces TEXT NOT NULL,
    seats INTEGER NOT NULL,
    enrolled INTEGER,
    formal INTEGER,
    informal INTEGER,
    turnout INTEGER,
    quota INTEGER,
    outcome TEXT NOT NULL,
    swing TEXT NOT NULL,
    final_count TEXT NOT NULL,
    source_url TEXT NOT NULL,
    FOREIGN KEY (election_id) REFERENCES elections(id)
);
CREATE INDEX idx_contests_election_id ON contests(election_id);
CREATE INDEX idx_contests_election_id_slug_held_on ON contests(election_id, slug, held_on);

-- New table: candidates
CREATE TABLE candidates (
    id TEXT PRIMARY KEY,
    contest_id TEXT NOT NULL,
    name TEXT NOT NULL,
    party TEXT NOT NULL,
    party_key TEXT NOT NULL,
    votes INTEGER NOT NULL,
    share TEXT NOT NULL,
    swing TEXT NOT NULL,
    elected INTEGER NOT NULL,
    final_votes INTEGER,
    final_share TEXT NOT NULL,
    sort_order INTEGER NOT NULL,
    FOREIGN KEY (contest_id) REFERENCES contests(id)
);
CREATE INDEX idx_candidates_contest_id ON candidates(contest_id);
CREATE INDEX idx_candidates_contest_id_sort_order ON candidates(contest_id, sort_order);

-- New table: seat_results
CREATE TABLE seat_results (
    id TEXT PRIMARY KEY,
    election_id TEXT NOT NULL,
    contest_id TEXT NOT NULL,
    electorate TEXT NOT NULL,
    member TEXT NOT NULL,
    party TEXT NOT NULL,
    party_key TEXT NOT NULL,
    margin TEXT NOT NULL,
    against TEXT NOT NULL,
    sort_order INTEGER NOT NULL,
    FOREIGN KEY (election_id) REFERENCES elections(id),
    FOREIGN KEY (contest_id) REFERENCES contests(id)
);
CREATE INDEX idx_seat_results_election_id ON seat_results(election_id);
CREATE INDEX idx_seat_results_contest_id ON seat_results(contest_id);
CREATE INDEX idx_seat_results_election_id_sort_order ON seat_results(election_id, sort_order);
