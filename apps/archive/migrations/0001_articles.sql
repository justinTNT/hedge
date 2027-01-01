-- The archive's table and its indexes, as a first migration.
--
-- Hand-written. This database was made by the import of 9 September 2026 and not by a
-- migration, so until now nothing in the repository could make another one like it.
--
-- Safe on a database that already has the table, which the live one does: the table is left as
-- it is. Its two reading indexes were named by the import (idx_articles_date,
-- idx_articles_section); they are remade here under the names the model gives them
-- (src/Models/Domain.fs), because `npm run migrate` drops any index the model does not declare.
-- After this file a new database and the live one are the same, and migrate finds nothing to do.

CREATE TABLE IF NOT EXISTS articles (
    id TEXT PRIMARY KEY,
    aid INTEGER NOT NULL,
    title TEXT NOT NULL,
    body TEXT NOT NULL,
    section TEXT NOT NULL,
    article_date INTEGER NOT NULL,
    attrib TEXT NOT NULL,
    source TEXT NOT NULL,
    created_at INTEGER NOT NULL,
    updated_at INTEGER,
    view_count INTEGER NOT NULL,
    deleted_at INTEGER
);

CREATE INDEX IF NOT EXISTS idx_articles_created_at ON articles(created_at DESC);
CREATE INDEX IF NOT EXISTS idx_articles_article_date ON articles(article_date);
CREATE INDEX IF NOT EXISTS idx_articles_section_article_date ON articles(section, article_date);

DROP INDEX IF EXISTS idx_articles_date;
DROP INDEX IF EXISTS idx_articles_section;
