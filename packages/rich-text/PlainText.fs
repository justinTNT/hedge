/// The words of a rich-text document (the editor's JSON), for a card, a teaser or a page description.
/// It needs no browser and none of the editor's JavaScript, so a Worker can use it, and so can a page
/// that never loads the editor. How much of the text to show is the caller's to decide.
module PlainText

open Fable.Core

/// Text inside one block runs together, whatever its formatting. A block's end, a line break, and
/// anything that is not text (an image, a rule) are one space. A value that is not a document is
/// taken as the text itself: rows from before rich content hold plain strings.
[<Emit("""(function (s) {
  var tidy = function (t) { return String(t).replace(/\s+/g, ' ').trim(); };
  if (s == null) return '';
  var doc;
  try { doc = JSON.parse(s); } catch (e) { return tidy(s); }
  if (doc === null || typeof doc !== 'object' || Array.isArray(doc)) return tidy(s);
  return tidy((function walk(n) {
    if (!n || typeof n !== 'object') return '';
    if (n.type === 'text') return typeof n.text === 'string' ? n.text : '';
    if (Array.isArray(n.content)) return n.content.map(walk).join('') + ' ';
    return ' ';
  })(doc));
})($0)""")>]
let ofRichText (json: string) : string = jsNative
