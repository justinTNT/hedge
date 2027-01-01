-- Auto-generated migration for site: default (db: auspol-db)

-- New table: portraits
CREATE TABLE portraits (
    id TEXT PRIMARY KEY,
    jurisdiction_id TEXT NOT NULL,
    electorate TEXT NOT NULL,
    member TEXT NOT NULL,
    thumb TEXT NOT NULL,
    image TEXT NOT NULL,
    credit TEXT NOT NULL,
    licence TEXT NOT NULL,
    licence_url TEXT NOT NULL,
    publisher TEXT NOT NULL,
    source_url TEXT NOT NULL,
    created_at INTEGER NOT NULL,
    updated_at INTEGER,
    FOREIGN KEY (jurisdiction_id) REFERENCES jurisdictions(id)
);
CREATE INDEX idx_portraits_jurisdiction_id ON portraits(jurisdiction_id);
CREATE UNIQUE INDEX idx_portraits_jurisdiction_id_electorate_member ON portraits(jurisdiction_id, electorate, member);
CREATE INDEX idx_portraits_created_at ON portraits(created_at DESC);
