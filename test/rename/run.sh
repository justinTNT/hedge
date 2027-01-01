#!/usr/bin/env bash
# A migration must not discard a column's values unless somebody asked it to.
#
# A field renamed in the model leaves the same evidence as one field deleted and another added:
# a column the database has and the model does not, and one the model has and the database does
# not. The generator used to take that for a drop and an add, rebuild the table without the old
# column, and fill the new one with '' or 0, with nothing in the SQL to say so. It now writes no
# migration until it is told which was meant: `--rename table.column=new_column` (the values
# stay, under the new name) or `--drop table.column` (the values go).
#
# This runs the generator's ACTUAL diff (`Gen -- emit-migration <sqlite file>`) against a real
# SQLite database built from the committed schema and then aged to look like the database of an
# earlier model, applies what it prints the way D1 applies a migration (one transaction, foreign
# keys on), and asserts:
#   1. told nothing, it refuses, names the column and offers the rename;
#   2. a rename keeps every value, costs no table rebuild, and leaves nothing more to migrate;
#   3. a renamed foreign-key column keeps its values, its constraint and its index;
#   4. a rename in a child survives the rebuild of its parent in the same migration;
#   5. a drop goes ahead only when asked, and takes only that column;
#   6. what is asked is held against the database and the model before it is believed;
#   7. a plain index the model now wants unique is replaced (the two share a name).
#
# SQLite-only (sqlite3 CLI), as test/recreate is: it gates the SQL the generator writes, not D1.
set -euo pipefail

ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
APP="$ROOT/apps/articles"
WORK="$(mktemp -d)"
trap 'rm -rf "$WORK"' EXIT

# <db> [intent...] -> the migration on stdout, what there is to say on $WORK/said; its exit status
emit() {
    local db="$1"; shift
    ( cd "$APP" && dotnet run --no-build --project src/Gen/Gen.fsproj -- emit-migration "$db" "$@" 2>"$WORK/said" )
}

seed() { # <db>
    sqlite3 "$1" < "$APP/schema.sql"
    sqlite3 "$1" <<SQL
INSERT INTO guests (id, session_id, created_at) VALUES ('g1','sess1',1);
INSERT INTO identities (id, guest_id, provider, provider_user_id, name, picture, created_at)
    VALUES ('id1','g1','local','ext1','Ann','',1);
INSERT INTO blog_items (id,title,owner_comment,article_date,slug,created_at,view_count)
    VALUES ('i1','Hello','the owner said this',1,'hello',1,7);
INSERT INTO blog_items (id,title,owner_comment,article_date,slug,created_at,view_count)
    VALUES ('i2','Again','and this',2,'again',2,0);
INSERT INTO blog_tags (id,name,created_at) VALUES ('t1','news',1);
INSERT INTO blog_comments (id,item_id,identity_id,parent_id,author,content,removed,created_at)
    VALUES ('c1','i1','id1',NULL,'Ann','root',0,1);
INSERT INTO blog_comments (id,item_id,identity_id,parent_id,author,content,removed,created_at)
    VALUES ('c2','i1','id1','c1','Ann','reply',0,2);
INSERT INTO blog_item_tags (id,item_id,tag_id) VALUES ('x1','i1','t1');
SQL
}

# Apply inside one transaction with foreign keys on, as D1 applies a migration.
apply() { # <db> <sql-file>
    { echo "PRAGMA foreign_keys=ON;"; echo "BEGIN;"; cat "$2"; echo "COMMIT;"; } \
        | sqlite3 --bail "$1" >/dev/null 2>"$WORK/err"
}

one() { sqlite3 "$1" "$2"; }   # <db> <query> -> its single value

fail() {
    echo "!!! FAIL: $1"
    [ -s "$WORK/said" ] && sed 's/^/    said: /' "$WORK/said"
    [ -s "$WORK/err" ] && sed 's/^/    sqlite: /' "$WORK/err"
    exit 1
}

settled() { # <db> <what> : nothing is left to migrate
    local out
    out="$(emit "$1")" || fail "$2: a second diff was refused"
    [ -z "$out" ] || fail "$2: a second diff still finds changes: $(echo "$out" | head -3 | tr '\n' ' ')"
}

( cd "$APP" && dotnet build src/Gen/Gen.fsproj -v q >/dev/null 2>&1 ) || { echo "!!! FAIL: the generator did not build"; exit 1; }

# The database of a model whose BlogItem.OwnerComment was still called OwnerNote.
aged_items() { # <db>
    seed "$1"
    sqlite3 "$1" "ALTER TABLE blog_items RENAME COLUMN owner_comment TO owner_note;"
}
# The database of a model whose ItemComment.IdentityId was still called GuestRef.
aged_comments() { # <db>
    sqlite3 "$1" "ALTER TABLE blog_comments RENAME COLUMN identity_id TO guest_ref;
                  DROP INDEX idx_blog_comments_identity_id;
                  CREATE INDEX idx_blog_comments_guest_ref ON blog_comments(guest_ref);"
}

# --- 1. told nothing, it refuses ---
aged_items "$WORK/a.db"
if out="$(emit "$WORK/a.db")"; then fail "a renamed column was migrated without anyone saying what was meant"; fi
[ -z "$out" ] || fail "a refusal still printed SQL"
grep -q "blog_items.owner_note is in the database and not in the model" "$WORK/said" \
    || fail "the refusal does not name the column whose values would go"
grep -q -- "--rename blog_items.owner_note=owner_comment" "$WORK/said" || fail "the refusal does not offer the rename"
grep -q -- "--drop blog_items.owner_note" "$WORK/said" || fail "the refusal does not offer the drop"
echo "--- told nothing: refused, naming blog_items.owner_note and offering --rename and --drop ---"

# --- 2. a rename keeps the values and rebuilds nothing ---
emit "$WORK/a.db" --rename blog_items.owner_note=owner_comment > "$WORK/a.sql" || fail "the rename was refused"
grep -q "ALTER TABLE blog_items RENAME COLUMN owner_note TO owner_comment;" "$WORK/a.sql" || fail "no RENAME COLUMN in the migration"
if grep -q "DROP TABLE" "$WORK/a.sql"; then fail "a rename alone rebuilt a table"; fi
apply "$WORK/a.db" "$WORK/a.sql" || fail "the rename migration did not COMMIT"
[ "$(one "$WORK/a.db" "SELECT owner_comment FROM blog_items WHERE id='i1'")" = "the owner said this" ] \
    || fail "the renamed column lost its values"
[ "$(one "$WORK/a.db" "SELECT count(*) FROM blog_items")" = 2 ] || fail "the rename changed the row count"
settled "$WORK/a.db" "rename"
echo "--- rename: values kept under the new name, no rebuild, nothing left to migrate ---"

# --- 3. a renamed foreign-key column keeps values, constraint and index ---
seed "$WORK/b.db"; aged_comments "$WORK/b.db"
if emit "$WORK/b.db" >/dev/null; then fail "a renamed foreign-key column was migrated without being asked"; fi
emit "$WORK/b.db" --rename blog_comments.guest_ref=identity_id > "$WORK/b.sql" || fail "the foreign-key rename was refused"
if grep -q "DROP TABLE" "$WORK/b.sql"; then fail "a foreign-key rename rebuilt the table"; fi
apply "$WORK/b.db" "$WORK/b.sql" || fail "the foreign-key rename did not COMMIT"
[ "$(one "$WORK/b.db" "SELECT identity_id FROM blog_comments WHERE id='c2'")" = id1 ] || fail "the foreign-key column lost its values"
[ "$(one "$WORK/b.db" "SELECT count(*) FROM sqlite_master WHERE name='idx_blog_comments_identity_id'")" = 1 ] \
    || fail "the renamed column's index was not remade under its new name"
if sqlite3 "$WORK/b.db" "PRAGMA foreign_keys=ON; INSERT INTO blog_comments (id,item_id,identity_id,author,content,removed,created_at) VALUES ('bad','i1','NOPE','A','x',0,1);" >/dev/null 2>&1; then
    fail "the renamed column's foreign key is no longer enforced"
fi
settled "$WORK/b.db" "foreign-key rename"
echo "--- foreign-key rename: values, constraint and index kept ---"

# --- 4. a rename in a child, and its parent rebuilt in the same migration ---
seed "$WORK/c.db"; aged_comments "$WORK/c.db"
sqlite3 "$WORK/c.db" "ALTER TABLE blog_items ADD COLUMN legacy TEXT; UPDATE blog_items SET legacy = 'old';"
emit "$WORK/c.db" --rename blog_comments.guest_ref=identity_id --drop blog_items.legacy > "$WORK/c.sql" \
    || fail "rename with a parent rebuild was refused"
grep -q "DROP TABLE blog_items;" "$WORK/c.sql" || fail "expected the parent to be rebuilt in this case"
apply "$WORK/c.db" "$WORK/c.sql" || fail "rename with a parent rebuild did not COMMIT"
for pair in "blog_items 2" "blog_comments 2" "blog_item_tags 1"; do
    set -- $pair
    [ "$(one "$WORK/c.db" "SELECT count(*) FROM $1")" = "$2" ] || fail "rename with a parent rebuild changed $1's row count"
done
[ "$(one "$WORK/c.db" "SELECT identity_id || '/' || parent_id FROM blog_comments WHERE id='c2'")" = "id1/c1" ] \
    || fail "the child's renamed column did not survive its parent's rebuild"
[ "$(one "$WORK/c.db" "SELECT owner_comment FROM blog_items WHERE id='i2'")" = "and this" ] || fail "the parent's rebuild lost a value"
settled "$WORK/c.db" "rename with a parent rebuild"
echo "--- child rename + parent rebuild: one migration, COMMIT, every row and value kept ---"

# --- 5. a drop only when asked, and only that column ---
seed "$WORK/d.db"
sqlite3 "$WORK/d.db" "ALTER TABLE blog_items ADD COLUMN legacy TEXT; UPDATE blog_items SET legacy = 'old';"
if emit "$WORK/d.db" >/dev/null; then fail "a column was dropped without anyone asking"; fi
grep -q -- "--drop blog_items.legacy" "$WORK/said" || fail "the refusal does not offer the drop"
if grep -q -- "--rename" "$WORK/said"; then fail "a rename was offered though the model adds no column to carry the values"; fi
emit "$WORK/d.db" --drop blog_items.legacy > "$WORK/d.sql" || fail "the drop was refused though asked for"
apply "$WORK/d.db" "$WORK/d.sql" || fail "the drop did not COMMIT"
[ "$(one "$WORK/d.db" "SELECT count(*) FROM pragma_table_info('blog_items') WHERE name='legacy'")" = 0 ] || fail "the column is still there"
[ "$(one "$WORK/d.db" "SELECT title || '/' || owner_comment || '/' || view_count FROM blog_items WHERE id='i1'")" = "Hello/the owner said this/7" ] \
    || fail "the drop took more than the column asked for"
settled "$WORK/d.db" "drop"
# The same evidence read as a delete and an add, which is what used to happen unasked: the
# values go and the new required column is filled with ''.
aged_items "$WORK/e.db"
emit "$WORK/e.db" --drop blog_items.owner_note > "$WORK/e.sql" || fail "delete-and-add was refused though asked for"
apply "$WORK/e.db" "$WORK/e.sql" || fail "delete-and-add did not COMMIT"
[ "$(one "$WORK/e.db" "SELECT owner_comment FROM blog_items WHERE id='i1'")" = "" ] || fail "delete-and-add did not start the new column empty"
echo "--- drop: refused unasked; asked, it takes that column and nothing else ---"

# --- 6. what is asked is held against the database and the model ---
aged_items "$WORK/f.db"
refused() { # <expected words> <intent...>
    local want="$1"; shift
    if emit "$WORK/f.db" "$@" >/dev/null; then fail "accepted: $*"; fi
    grep -q "$want" "$WORK/said" || fail "wrong reason for refusing: $*"
}
refused "has no column nope"             --rename blog_items.nope=owner_comment
refused "has no column nope"             --rename blog_items.owner_note=nope
refused "still in the model"             --rename blog_items.title=owner_comment
refused "the model has no table nope"    --rename nope.owner_note=owner_comment
refused "the model still has that column" --rename blog_items.owner_note=owner_comment --drop blog_items.title
refused "being renamed, not dropped"     --rename blog_items.owner_note=owner_comment --drop blog_items.owner_note
# A database already migrated is told the same thing again: nothing to do, and no error.
out="$(emit "$WORK/a.db" --rename blog_items.owner_note=owner_comment)" || fail "a rename already made was treated as an error"
[ -z "$out" ] || fail "a rename already made produced SQL"
grep -q "already called owner_comment" "$WORK/said" || fail "a rename already made was not explained"
echo "--- intent checked: six wrong requests refused, a rename already made is a no-op ---"

# --- 7. a plain index the model wants unique ---
seed "$WORK/g.db"
sqlite3 "$WORK/g.db" "DROP INDEX idx_blog_tags_name; CREATE INDEX idx_blog_tags_name ON blog_tags(name);"
emit "$WORK/g.db" > "$WORK/g.sql" || fail "an index change was refused"
grep -q "CREATE UNIQUE INDEX idx_blog_tags_name" "$WORK/g.sql" || fail "the diff did not see a plain index where a unique one is wanted"
apply "$WORK/g.db" "$WORK/g.sql" || fail "the index change did not COMMIT"
if sqlite3 "$WORK/g.db" "INSERT INTO blog_tags (id,name,created_at) VALUES ('t2','news',2);" >/dev/null 2>&1; then
    fail "the index is still not unique"
fi
settled "$WORK/g.db" "index"
echo "--- index: a plain index replaced by the unique one the model declares ---"

echo "rename: all checks passed (SQLite-only; remote D1 not exercised)."
