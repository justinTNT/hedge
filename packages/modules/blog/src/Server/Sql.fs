module Blog.Sql

/// The blog module's hand-written SQL. Table names come from the generated
/// `Blog.Db.Tables` constants, so the same statements work whether the module
/// is mounted standalone (`items`) or prefixed in a host (`blog_items`). This is
/// the "module SQL hygiene" cost: a module must never hardcode a table name.
/// (`identities` stays unprefixed — it's the shared, app-level table.)

open Blog.Db

// One item by its slug. Its row goes to the generated parseItemRow, so it selects every column
// that reads: the same list, in the same order, as the generated selectItem (by id).
let itemBySlug =
    sprintf "SELECT id, title, link, image, extract, owner_comment, article_date, slug, created_at, updated_at, view_count, deleted_at FROM %s WHERE slug = ? AND deleted_at IS NULL" Tables.item

// Cursor-paginated feed (infinite scroll). Ordered by (article_date, id) so the
// compound cursor is stable even when many items share a date, and so backdated
// articles sort to their own date rather than their insert time. Bind: [limit].
let feedFirstPage =
    sprintf "SELECT id, title, link, image, extract, owner_comment, article_date, slug, created_at, updated_at, view_count, deleted_at FROM %s WHERE deleted_at IS NULL ORDER BY article_date DESC, id DESC LIMIT ?" Tables.item

// Bind: [cursorTs, cursorTs, cursorId, limit].
let feedAfterCursor =
    sprintf "SELECT id, title, link, image, extract, owner_comment, article_date, slug, created_at, updated_at, view_count, deleted_at FROM %s WHERE deleted_at IS NULL AND (article_date < ? OR (article_date = ? AND id < ?)) ORDER BY article_date DESC, id DESC LIMIT ?" Tables.item

let tagsForItem =
    sprintf "SELECT t.name FROM %s t JOIN %s it ON t.id = it.tag_id WHERE it.item_id = ? AND t.deleted_at IS NULL AND it.deleted_at IS NULL" Tables.tag Tables.itemTag

let picturesForItemComments =
    sprintf "SELECT DISTINCT i.id, i.picture FROM identities i JOIN %s c ON c.identity_id = i.id WHERE c.item_id = ? AND c.deleted_at IS NULL" Tables.itemComment

/// What a new comment names: `item` is 1 when its item is here, `parent` is 1 when it is no reply or
/// its parent is a comment on that item. A soft-deleted row is not here. Binds: the item id, the
/// parent id or NULL, the parent id or NULL, the item id.
let commentTarget =
    sprintf "SELECT EXISTS (SELECT 1 FROM %s WHERE id = ? AND deleted_at IS NULL) AS item, (? IS NULL OR EXISTS (SELECT 1 FROM %s WHERE id = ? AND item_id = ? AND deleted_at IS NULL)) AS parent" Tables.item Tables.itemComment

// Both identity_id AND author follow the author identity's supersede pointer ATOMICALLY at insert time
// (COALESCE), so a comment racing an anon->verified merge lands under the surviving identity with its
// NAME, not the abandoned anonymous one. Binds: id, item_id, parent_id, author(fallback), content,
// removed, created_at, <author identity id> (the WHERE). Bind order is unchanged from the plain insert.
let insertComment =
    sprintf "INSERT INTO %s (id, item_id, identity_id, parent_id, author, content, removed, created_at) SELECT ?, ?, COALESCE(i.superseded_by, i.id), ?, COALESCE((SELECT t.name FROM identities t WHERE t.id = i.superseded_by), ?), ?, ?, ? FROM identities i WHERE i.id = ?" Tables.itemComment

// The effective (surviving) identity for a just-inserted comment: when the author identity was
// superseded (mobile anon->verified merge), the response/broadcast must show the verified id/name/picture,
// not the abandoned anonymous one. `sup` null => not superseded (use the original author fields).
let effectiveIdentity =
    "SELECT i.superseded_by AS sup, (SELECT t.name FROM identities t WHERE t.id = i.superseded_by) AS tname, (SELECT t.picture FROM identities t WHERE t.id = i.superseded_by) AS tpicture FROM identities i WHERE i.id = ?"

/// Re-attribute this module's comments from one identity to another on a merge.
/// The module owns this because it owns the comment table; the host composes it
/// into the app's merge policy (see the app's Attribution / AttributionPolicy).
/// Bind: [toId; toId; fromId].
let reassignComments =
    sprintf "UPDATE %s SET identity_id = ?, author = (SELECT name FROM identities WHERE id = ?) WHERE identity_id = ?" Tables.itemComment

let tagNames =
    sprintf "SELECT name FROM %s WHERE deleted_at IS NULL ORDER BY name" Tables.tag

// Cursor-paginated tag feed (bind: [tag, limit]).
let itemsByTag =
    sprintf "SELECT i.* FROM %s i JOIN %s it ON i.id = it.item_id JOIN %s t ON it.tag_id = t.id WHERE t.name = ? AND i.deleted_at IS NULL AND it.deleted_at IS NULL AND t.deleted_at IS NULL ORDER BY i.article_date DESC, i.id DESC LIMIT ?" Tables.item Tables.itemTag Tables.tag

// Bind: [tag, cursorTs, cursorTs, cursorId, limit].
let itemsByTagAfter =
    sprintf "SELECT i.* FROM %s i JOIN %s it ON i.id = it.item_id JOIN %s t ON it.tag_id = t.id WHERE t.name = ? AND i.deleted_at IS NULL AND it.deleted_at IS NULL AND t.deleted_at IS NULL AND (i.article_date < ? OR (i.article_date = ? AND i.id < ?)) ORDER BY i.article_date DESC, i.id DESC LIMIT ?" Tables.item Tables.itemTag Tables.tag

let insertTag =
    sprintf "INSERT OR IGNORE INTO %s (id, name, created_at) VALUES (?, ?, ?)" Tables.tag

// Bind: [linkId, itemId, tagName]. linkId is the surrogate PK (see ItemTag).
let linkItemTag =
    sprintf "INSERT INTO %s (id, item_id, tag_id) SELECT ?, ?, id FROM %s WHERE name = ?" Tables.itemTag Tables.tag
