-- The archive's search index.
--
-- Hand-written, and it has to be: a model (src/Models/Domain.fs) cannot declare a full-text
-- table, so `npm run gen` and `npm run migrate` know nothing of this one, and schema.sql does
-- not have it. The definition is the live database's own, read from its sqlite_master on
-- 31 December 2026; the import of 9 September 2026 made it there and wrote it down nowhere.
-- Server/Sql.fs searches it (searchFts).
--
-- The index holds its own copy of each article's title and body. Nothing keeps that copy in
-- step with `articles`: it is what the articles were when it was filled.
--
-- Safe on a database that already has the index: it is not made twice, and it is filled from
-- `articles` only when it is empty.

CREATE VIRTUAL TABLE IF NOT EXISTS articles_fts USING fts5(
    id UNINDEXED, section UNINDEXED, article_date UNINDEXED, title, body);

INSERT INTO articles_fts (id, section, article_date, title, body)
SELECT id, section, article_date, title, body
FROM articles
WHERE NOT EXISTS (SELECT 1 FROM articles_fts);
