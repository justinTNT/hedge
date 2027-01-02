module Articles.Sql

/// The articles module's hand-written SQL. Table names come from the generated
/// `Articles.Db.Tables` constants, so the same statements work whether the module is
/// mounted standalone (`posts`/`comments`) or prefixed in a host (`articles_posts`/
/// `articles_comments`). (`identities` stays unprefixed — the shared, app-level table.)

open Articles.Db

let postBySlug =
    sprintf "SELECT id, title, teaser, body, image, article_date, slug, created_at, updated_at, view_count, deleted_at FROM %s WHERE slug = ? AND deleted_at IS NULL" Tables.post

// Cursor-paginated feed (infinite scroll). Body is deliberately excluded — the list
// doesn't need it and essays can be large. Ordered by (article_date, id) so the
// compound cursor is stable even when many posts share a date, and so backdated
// posts sort to their own date rather than their insert time. Bind: [limit].
let feedFirstPage =
    sprintf "SELECT id, title, teaser, image, article_date, slug FROM %s WHERE deleted_at IS NULL ORDER BY article_date DESC, id DESC LIMIT ?" Tables.post

// Bind: [cursorTs, cursorTs, cursorId, limit].
let feedAfterCursor =
    sprintf "SELECT id, title, teaser, image, article_date, slug FROM %s WHERE deleted_at IS NULL AND (article_date < ? OR (article_date = ? AND id < ?)) ORDER BY article_date DESC, id DESC LIMIT ?" Tables.post

/// Just the columns social previews need (teaser stands in for description).
let postMetaBySlugOrId =
    sprintf "SELECT id, title, teaser, image, slug FROM %s WHERE (slug = ? OR id = ?) AND deleted_at IS NULL" Tables.post

let picturesForPostComments =
    sprintf "SELECT DISTINCT i.id, i.picture FROM identities i JOIN %s c ON c.identity_id = i.id WHERE c.post_id = ? AND c.deleted_at IS NULL" Tables.comment

/// What a new comment names: `post` is 1 when its post is here, `parent` is 1 when it is no reply or
/// its parent is a comment on that post. A soft-deleted row is not here. Binds: the post id, the
/// parent id or NULL, the parent id or NULL, the post id.
let commentTarget =
    sprintf "SELECT EXISTS (SELECT 1 FROM %s WHERE id = ? AND deleted_at IS NULL) AS post, (? IS NULL OR EXISTS (SELECT 1 FROM %s WHERE id = ? AND post_id = ? AND deleted_at IS NULL)) AS parent" Tables.post Tables.comment

let insertComment =
    sprintf "INSERT INTO %s (id, post_id, identity_id, parent_id, author, content, removed, created_at) VALUES (?, ?, ?, ?, ?, ?, ?, ?)" Tables.comment

/// Re-attribute this module's comments from one identity to another on a merge.
/// The module owns this because it owns the comment table; the host composes it
/// into the app's merge policy (see the app's Attribution / AttributionPolicy).
/// Bind: [toId; toId; fromId].
let reassignComments =
    sprintf "UPDATE %s SET identity_id = ?, author = (SELECT name FROM identities WHERE id = ?) WHERE identity_id = ?" Tables.comment
