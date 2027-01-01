"""Find a photograph of each sitting member that may be shown here, and write what is found to
data/portraits/<jurisdiction>.json.

    python3 -I scripts/portraits.py all --raw <directory>        # from the app directory
    python3 -I scripts/portraits.py cth tas --raw <directory>

`--raw` is where what is downloaded is kept, as the loaders keep it (scripts/sources/common.py):
a directory of its own, outside the repository. No picture is downloaded, only what is said of it.

Whose photographs. A parliament's own portraits of its members are the ones to want, and none
can be had by a script. In December 2026 the sites of five parliaments (the Commonwealth, New
South Wales, Queensland, Western Australia, the Northern Territory) refused one outright; the
ACT's terms leave members' portraits out of its licence and ask for written permission, and
Victoria's ask for the Presiding Officers'; South Australia's and Tasmania's sites state no terms
at all. So a parliament's portrait is one somebody has permission for and has put in the file by
hand: an entry whose "publisher" is anyone else's is kept as it is, and its member is not looked
for here. (One for a name that sits for nothing is kept too, at the end of the file, and said.)

What this finds is on Wikimedia Commons, which holds only pictures whose licences let anyone
show them. Wikidata says who is, or lately was, a member of each chamber, for which electorate,
and which Commons file is its picture of them; Commons says who made the picture and under what
licence. A member gets the picture of the Wikidata person of the same name whom Wikidata puts in
the same electorate (or, where it names no electorate, who was a member in the present
century). One it only calls by another given name ("Ashvini" for "Ash") is taken on the surname
and the electorate together. Two people who fit are nobody's match.

A picture is left out if it is wider than it is tall by more than a fifth (a group, a scene: the
page crops to a face-sized square), if its licence is not one that asks only for a credit and a
link (the GFDL wants its whole text carried with the picture), or if it is listed in
data/sources/portraits.json (a party's picture is listed there by its address):

    { "not": { "Some file.jpg": "the member is one of six people in it" } }

A member Commons has nothing for that can be shown is then looked for on their party's own page
of its members (PAGES): the one it names for the same electorate, and the picture it shows of
them. What a party lets be done with these is what its site says, and in December 2026 they
differ:

  - WA Labor's gives permission ("for non-profit electronic viewing and distribution", and to
    reproduce what is "not altered in any way"): its entries say so and link to those words.
  - Most say nothing about it (federal, NSW, Queensland and Tasmanian Labor; the Nationals,
    federal and in NSW, Victoria and WA; the Country Liberals; the SA Liberals). Such an entry has
    no licence; the site credits the party and links to its page. Showing these is the site
    owner's decision, made party by party by listing a page in PAGES.
  - Some forbid it, and are not listed: the Liberal Party's sites (federal, WA, Tasmania, the
    ACT: nothing on another website without written permission), the LNP's (nothing reproduced,
    nor linked to directly, without consent), and ACT Labor's (many of its members' pictures are
    AUSPIC's, not to be used without its consent).
  - Some cannot be read by a script, and are not listed: the NSW Liberals' and Territory Labor's
    robots.txt turn this kind of reader away by name; the Victorian Liberals' and SA Labor's
    lists are drawn by scripts; One Nation's sites did not answer.

A party's pictures are found again at every run, as Commons' are, and one that no longer answers
is left out.

The file written, the members in the order they sit:

    [ { "electorate": "Grayndler", "member": "Anthony Albanese",
        "thumb": "https://…/120px-….jpg", "image": "https://…/330px-….jpg",
        "credit": "…", "licence": "CC BY 4.0", "licenceUrl": "https://creativecommons.org/…",
        "publisher": "Wikimedia Commons", "source": "https://commons.wikimedia.org/wiki/File:…" },
      { "electorate": "Nelson", "member": "Gerard Maley",
        "thumb": "https://…/….jpg", "image": "https://…/….jpg",
        "credit": "Country Liberal Party", "licence": "", "licenceUrl": "",
        "publisher": "Country Liberal Party", "source": "https://clp.org.au/team/gerard-maley" } ]

scripts/build_seed.py puts a portrait in the seed only while a member of that name sits for that
electorate; the site shows it on the same condition.
"""

import hashlib
import html
import json
import os
import re
import sys
import time
import unicodedata
import urllib.error
import urllib.parse
import urllib.request

sys.dont_write_bytecode = True  # no __pycache__ beside the scripts
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import build_seed  # noqa: E402
import contests as contest_data  # noqa: E402

APP = build_seed.APP
AGENT = "Mozilla/5.0 (compatible; results-research)"
COMMONS = "Wikimedia Commons"

# Wikidata's item for "member of" each chamber.
POSITIONS = {
    "cth": "Q18912794", "nsw": "Q19202748", "vic": "Q18534408", "qld": "Q18526194",
    "wa": "Q20165902", "sa": "Q18220900", "tas": "Q19007285", "act": "Q6814365", "nt": "Q26998278",
}

# Everyone Wikidata has in a chamber whose time there has not ended, or ended since 2022: one row
# for each term it records, with the electorate, the dates and the picture where it has them.
MEMBERS = """
SELECT ?p ?pLabel ?districtLabel ?start ?end ?image WHERE {
  ?p p:P39 ?st . ?st ps:P39 wd:%s .
  OPTIONAL { ?st pq:P768 ?district }
  OPTIONAL { ?st pq:P580 ?start }
  OPTIONAL { ?st pq:P582 ?end }
  OPTIONAL { ?p wdt:P18 ?image }
  FILTER(!BOUND(?end) || ?end >= "2022-01-01T00:00:00Z"^^xsd:dateTime)
  SERVICE wikibase:label { bd:serviceParam wikibase:language "en". }
}
"""

def wordpress(size):
    """WordPress keeps copies of an upload at set sizes beside it: Name-1024x1024.png has
    Name-300x300.png, and Name.png has it too."""
    return lambda address: re.sub(r"(?:-\d+x\d+)?(\.\w+)$", r"-%s\1" % size, address)


def webflow(address):
    """Webflow keeps a copy 500px wide beside a picture wider than that."""
    return re.sub(r"(\.\w+)$", r"-p-500\1", address)


# Parties' pages of their members, by jurisdiction.
#   publisher  the party, as the site credits it
#   party      what the results call it: a member the page gives no electorate for is looked for by
#              name among the party's own
#   page       the page
#   member     finds one member in its markup: "image", and "name" (or "caption": name and
#              electorate with a dash between, either way round); where they sit is "electorate", or
#              is said in "role" as "Member for …"; "page" is their own page, if they have one
#   only       says whether what was found is a member of the lower house (the default: all are)
#   portrait   finds the picture on the member's own page, for a site whose list shows something
#              else (a tile with their name drawn on it); a member whose page has none is left out
#   thumb, image   other copies of the picture to try first, in order, for a list and for a page:
#              a lighter one the site keeps or will draw. The first that is there is used, or else
#              the picture as the page gives it (each is asked for once, and not fetched). A member
#              whose picture is not there either is left out.
#   asked      how many times to ask whether a picture is there, of a site that does not always answer
#   licence, licenceUrl   for a site that says what may be done with its pictures
PAGES = {
    "cth": [{
        "publisher": "Australian Labor Party", "party": "Labor",
        "page": "https://www.alp.org.au/our-people/our-people/?filter=mp",
        "member": re.compile(
            r'<a class="ml-card__link" href="(?P<page>[^"]+)">\s*<div class="card card-body ml-card__item"\s+'
            r'style="background-image: url\((?P<image>[^)]+)\);">(?:(?!</a>).)*?'
            r'<div class="ml-card__title">(?P<name>[^<]+)</div>(?:(?!</a>).)*?'
            r'<div class="ml-card__description">(?P<role>[^<]*)</div>(?:(?!</a>).)*?</a>\s*'
            r'<div class="grid-view__filter"[^>]*>(?P<kind>[^<]*)</div>', re.S),
        "only": lambda said: "mp" in said.get("kind", "").split(","),  # senators are "sen"
        # a few of the page's own crops answer with nothing, some of them every other time: then the
        # middle of the picture, as the page asks for others
        "asked": 3,
        "thumb": [lambda address: address, lambda address: address.split("?")[0] + "?anchor=center&mode=crop&width=300&height=300"],
        "image": [lambda address: address, lambda address: address.split("?")[0] + "?anchor=center&mode=crop&width=300&height=300"],
    }, {
        "publisher": "The Nationals", "party": "Nationals",
        "page": "https://www.nationals.org.au/team",
        "member": re.compile(
            r'<a style="[^"]*" href="(?P<page>/team/[^"]+)" class="c-team-member-tile[^"]*">(?:(?!</a>).)*?'
            r'c-team-member-tile-name">(?P<name>[^<]+)</div><div>(?P<role>[^<]*)</div>(?:(?!</a>).)*?'
            r'<img src="(?P<image>[^"]+)"[^>]*class="c-team-member-tile-cutout"/></a>', re.S),
        "thumb": [webflow], "image": [webflow],
    }],
    "nsw": [{
        "publisher": "NSW Labor", "party": "Labor",
        "page": "https://www.nswlabor.org.au/state_mps",
        "member": re.compile(
            r'<div class="(?=[^"]*\bmp\b)[^"]*\bmix\b[^"]*\belectorate_(?P<electorate>[a-z_]+)[^"]*">(?:(?!\bmb-5 mix\b).)*?'  # not "mlc", "candidate"
            r"background: url\('(?P<image>[^']+)'\)(?:(?!\bmb-5 mix\b).)*?"
            r'<h4><a class="text-black" href="(?P<page>[^"]+)">(?P<name>[^<]+)</a></h4>', re.S),
    }, {
        "publisher": "NSW Nationals", "party": "Nationals",
        "page": "https://www.nswnationals.org.au/state-team/",
        "member": re.compile(
            r'<img[^>]*?src="(?P<image>[^"]+)"[^>]*class="vc_single_image-img[^>]*>(?:(?!vc_single_image-img).)*?'
            r'<h2 class="et_pb_module_header">(?P<name>[^<]+)</h2>(?P<role>(?:(?!</div>).)*)</div>', re.S),
        "thumb": [wordpress("150x150")], "image": [wordpress("300x300")],
    }],
    "vic": [{
        "publisher": "The Nationals Victoria", "party": "Nationals",
        "page": "https://vic.nationals.org.au/our-team/",
        "member": re.compile(
            r'<img[^>]*class="nt-photo[^"]*"[^>]*src="(?P<image>[^"]+)"[^>]*/>\s*</div>'
            r'(?P<role>(?:(?!nt-photo).)*?<h3 class="nt-name">(?P<name>[^<]+)</h3>\s*(?:<div class="nt-seat">[^<]*</div>)?)', re.S),
        "thumb": [wordpress("150x150")], "image": [wordpress("300x300")],
    }],
    "qld": [{
        "publisher": "Queensland Labor", "party": "Labor",
        "page": "https://queenslandlabor.org/category/people/state/state-members-of-parliament/",
        "member": re.compile(
            r'<img class="rounded-t-lg" src="(?P<image>[^"]+)">\s*<div class="m-4[^"]*">\s*'
            r'<div class="text-2xl[^"]*">(?P<name>[^<]+)</div>\s*<div class="mb-2[^"]*">(?P<role>(?:(?!</div>).)*)</div>', re.S),
        "thumb": [wordpress("150x150")], "image": [wordpress("300x300"), wordpress("240x300")],
    }],
    "wa": [{
        "publisher": "WA Labor", "party": "Labor",
        "page": "https://walabor.org.au/our-team/state-team/",
        "member": re.compile(
            r'<div class="rte-styling">(?:(?!</div>).)*?<img src="(?P<image>/media/[^"?]+)[^"]*"(?:(?!</div>).)*?</p>\s*'
            r'<p[^>]*>(?P<caption>(?:(?!</p>).)*)</p>', re.S),
        "thumb": [lambda address: address + "?width=201&height=268&mode=max"],  # as the page asks for some
        "image": [lambda address: address + "?width=201&height=268&mode=max"],
        "licence": "as its site permits", "licenceUrl": "https://walabor.org.au/legals/",
    }, {
        "publisher": "The Nationals WA", "party": "Nationals",
        "page": "https://nationalswa.com/our-team/",
        "member": re.compile(
            r'<a href="(?P<page>https://nationalswa\.com/team/(?P<name>[a-z-]+)/)">\s*<img[^>]*?src="(?P<image>[^"]+)"', re.S),
        "portrait": re.compile(r'<img[^>]*class="attachment-full size-full[^"]*"[^>]*?src="(?P<image>[^"]+)"', re.S),
        "thumb": [wordpress("248x300")],
    }],
    "sa": [{
        "publisher": "Liberal Party SA", "party": "Liberal",
        "page": "https://saliberal.org.au/team/state/state-house-of-assembly",
        "member": re.compile(
            r'<a href="(?P<page>[^"]+)" class="person" data-type="stateLowerHouseMember">(?:(?!</a>).)*?'
            r'<img src="(?P<image>[^"]+)"[^>]*class="headshot"(?:(?!</a>).)*?'
            r'<h3 class="long_name">(?P<name>(?:(?!</h3>).)*)</h3>\s*<ul class="roles">(?P<role>(?:(?!</ul>).)*)</ul>', re.S),
    }],
    "tas": [{
        "publisher": "Tasmanian Labor", "party": "Labor",
        "page": "https://taslabor.org.au/our-people/state-mps/",
        "member": re.compile(
            r'<a href="(?P<page>/people/[^"]+)">\s*<div class="people-card[^"]*"[^>]*>\s*<div class="people-card__image" '
            r"style=\"background-image: url\('(?P<image>[^']+)'\)\"></div>(?:(?!</a>).)*?"
            r'people-card__name">(?P<name>[^<]+)</h3>\s*<p class="people-card__title">(?P<role>[^<]*)</p>', re.S),
    }],
    "nt": [{
        "publisher": "Country Liberal Party", "party": "Country Liberal",
        "page": "https://clp.org.au/our-team",
        "member": re.compile(
            r'<a href="(?P<page>/team/[^"]+)"(?:(?!</a>).)*?url\(&quot;(?P<image>https://[^&]+)&quot;\)(?:(?!</a>).)*?'
            r'c-team-member-tile-name">(?P<name>[^<]+)</div><div>(?P<role>[^<]*)</div>', re.S),
        "thumb": [webflow], "image": [webflow],
    }],
}
TITLES = re.compile(r"^((the )?hon(ourable)?|dr|mr|mrs|ms) | (oam|am|ao|ac|kc|sc|mla|mlc|mp|mha)$")

WIDTHS = (("thumb", 120), ("image", 330))  # a list shows it at up to 60px, a page at up to 165
WIDEST = 1.2  # of its height
# Licences, by how Commons abbreviates them, that ask no more than a credit and a link.
LICENCES = ("CC BY", "CC0", "Public domain", "Attribution", "Copyrighted free use", "GODL", "OGL")
KINDS = ("image/jpeg", "image/png", "image/webp", "image/tiff")  # Commons draws a TIFF's thumbnails as JPEG


def kept(raw, name, url, pause, accept="application/json"):
    """The bytes at an address, from the raw directory if they are there. A service that says to
    slow down is waited for as long as it says."""
    path = os.path.join(raw, name)
    if not os.path.exists(path):
        os.makedirs(raw, exist_ok=True)
        for attempt in range(6):
            time.sleep(pause)
            try:
                request = urllib.request.Request(url, headers={"User-Agent": AGENT, "Accept": accept})
                with urllib.request.urlopen(request, timeout=120) as response:
                    body = response.read()
                break
            except urllib.error.HTTPError as error:
                if error.code != 429 or attempt == 5:
                    raise
                wait = max(int(error.headers.get("Retry-After") or 0), 120)
                print("  asked to wait %d seconds for %s" % (wait, name), flush=True)
                time.sleep(wait)
        with open(path, "wb") as handle:
            handle.write(body)
    with open(path, "rb") as handle:
        return handle.read()


def fold(text):
    """A name without its accents, capitals and punctuation."""
    text = unicodedata.normalize("NFKD", text)
    text = "".join(c for c in text if not unicodedata.combining(c)).lower()
    text = re.sub(r"\(.*?\)", " ", text).replace("'", "").replace("\u2019", "")
    return " ".join(re.sub(r"[^a-z ]", " ", text).split())


def place(text):
    """An electorate's name as both sides would say it: "Division of Clark (state)" is "clark"."""
    text = re.sub(r"^(electoral )?(division|district|electorate) of ", "", fold(text))
    return re.sub(r" (electorate|electoral district|division)$", "", text)


def people_of(raw, jurisdiction):
    """Wikidata's members of a chamber: [{name, places, since, image}]."""
    url = "https://query.wikidata.org/sparql?" + urllib.parse.urlencode(
        {"query": MEMBERS % POSITIONS[jurisdiction], "format": "json"})
    rows = json.loads(kept(raw, "wikidata-%s.json" % jurisdiction, url, 65))["results"]["bindings"]
    people = {}
    for row in rows:
        one = people.setdefault(row["p"]["value"], {
            "name": row.get("pLabel", {}).get("value", ""), "places": set(), "since": "", "image": None})
        if "districtLabel" in row:
            one["places"].add(place(row["districtLabel"]["value"]))
        for date in ("start", "end"):
            if date in row:
                one["since"] = max(one["since"], row[date]["value"][:10])
        if "image" in row:
            one["image"] = urllib.parse.unquote(row["image"]["value"].rsplit("/", 1)[-1])
    return list(people.values())


def person_for(people, electorate, member):
    """The one Wikidata person who is this member, or None (nobody fits, or more than one does)."""
    want, where = fold(member), place(electorate)
    named = [p for p in people if fold(p["name"]) == want]
    found = [p for p in named if where in p["places"]]
    if not found:  # no electorate given for them: a member of this name in this century
        found = [p for p in named if not p["places"] and p["since"] >= "2000"]
    if not found:  # known by another given name: the surname, in this seat
        found = [p for p in people if p["name"] and where in p["places"]
                 and fold(p["name"]).split()[-1:] == want.split()[-1:]
                 and p["since"] >= "2000"]
    return found[0] if len(found) == 1 else None


def plain(markup):
    """What a credit says, without its markup."""
    text = " ".join(html.unescape(re.sub(r"<[^>]*>", " ", markup or "")).split())
    return re.sub(r"^(.+) \1$", r"\1", text)  # "Unknown author Unknown author": said twice in the markup


def pictures_of(raw, jurisdiction, files):
    """{file: {thumb, image, credit, licence, licenceUrl, source, shape}} as Commons describes
    each file; a file it does not have is absent."""
    found = {}
    files = sorted(files)
    for start in range(0, len(files), 50):
        batch = files[start:start + 50]
        for field, width in WIDTHS:
            url = "https://commons.wikimedia.org/w/api.php?" + urllib.parse.urlencode({
                "action": "query", "format": "json", "prop": "imageinfo",
                "iiprop": "url|extmetadata|mime|size", "iiurlwidth": str(width),
                "titles": "|".join("File:" + name for name in batch)})
            # kept under what was asked: another set of files is another question
            asked = hashlib.sha1("|".join(batch).encode("utf-8")).hexdigest()[:12]
            answer = json.loads(kept(raw, "commons-%s-%d-%s.json" % (jurisdiction, width, asked), url, 2))["query"]
            said = {item["to"]: item["from"] for item in answer.get("normalized", [])}
            for page in answer.get("pages", {}).values():
                if "imageinfo" not in page:
                    continue
                info = page["imageinfo"][0]
                meta = {key: value.get("value", "") for key, value in info.get("extmetadata", {}).items()}
                name = said.get(page["title"], page["title"])[len("File:"):]
                one = found.setdefault(name, {})
                one[field] = info.get("thumburl") or info["url"]
                one["credit"] = plain(meta.get("Artist", ""))
                one["licence"] = plain(meta.get("LicenseShortName", ""))
                # creativecommons.org answers at https too, and Commons still gives some as http
                one["licenceUrl"] = re.sub(r"^http://", "https://", meta.get("LicenseUrl", ""))
                one["source"] = info["descriptionurl"]
                one["shape"] = info["width"] / max(info["height"], 1)
                one["kind"] = info.get("mime", "")
    return found


def untitled(name):
    """A member's name as a results table gives it: "Hon Robyn Cahill OAM" is "robyn cahill"."""
    name = fold(name)
    while TITLES.search(name):
        name = TITLES.sub("", name)
    return name


class Unfollowed(urllib.request.HTTPRedirectHandler):
    """Asking whether a picture is there is not followed elsewhere: that would fetch it."""
    def redirect_request(self, *details):
        return None


def is_there(raw, name, addresses, times=1):
    """{address: whether a picture answers at it}, asked without fetching it, and remembered. One
    that sends the asker elsewhere is asked for there, the same way. Asked several times, it is
    there only if it answers every time."""
    path = os.path.join(raw, name)
    known = {}
    if os.path.exists(path):
        with open(path, encoding="utf-8") as handle:
            known = json.load(handle)
    asking = urllib.request.build_opener(Unfollowed)

    def answers(at):
        for hop in range(4):
            time.sleep(1)
            request = urllib.request.Request(at, method="HEAD", headers={"User-Agent": AGENT})
            try:
                with asking.open(request, timeout=60) as response:
                    return response.headers.get("Content-Type", "").startswith("image/") \
                        and response.headers.get("Content-Length") != "0"
            except urllib.error.HTTPError as error:
                if error.code not in (301, 302, 303, 307, 308) or not error.headers.get("Location"):
                    return False
                at = urllib.parse.urljoin(at, error.headers["Location"])
            except urllib.error.URLError:
                return False
        return False

    for address in addresses:
        if address not in known:
            known[address] = all(answers(address) for _ in range(times))
            os.makedirs(raw, exist_ok=True)
            with open(path, "w", encoding="utf-8") as handle:
                json.dump(known, handle, indent=1)
    return known


def said_by(party, match):
    """What a page says of one member: each part of the match as text. Where a part's markup
    broke it into pieces (a list of roles, a caption in two runs), a bar stands between them."""
    said = {}
    for key, value in match.groupdict().items():
        if value is None:
            continue
        if key == "image":  # an address: only its ampersands are escaped ("&center=" is not a cent sign)
            said[key] = urllib.parse.urljoin(party["page"], value.strip().replace("&amp;", "&"))
        else:
            text = re.sub(r"<[^>]*>", "|" if key == "role" else " ", value)
            said[key] = " ".join(html.unescape(text).split())
    return said


def sits_for(said, members, party_of, party):
    """The sitting members a page's member could be: the one of that name for the electorate it
    gives, or the only one of that surname there; with no electorate given, the one of exactly
    that name in the party the page is of."""
    if "caption" in said:  # "Armadale - Tony Buti MLA", "Premier Roger Cook - Kwinana"
        halves = re.split(r"\s+[-\u2013\u2014]\s+", said["caption"])
        readings = [(halves[0], halves[1]), (halves[1], halves[0])] if len(halves) == 2 else []
    else:
        seat = re.search(r"(?i)\bmember for ([^|]+)", said.get("role", ""))
        readings = [(said.get("electorate") or (seat.group(1) if seat else ""), said["name"])]
    who = []
    for where, name in readings:
        if where:
            there = [key for key in members if place(key[0]) == place(where)]
            who += [key for key in there if fold(key[1]) == untitled(name)] or \
                   [key for key in there if fold(key[1]).split()[-1:] == untitled(name).split()[-1:]]
        else:
            who += [key for key in members if party_of[key] == party["party"] and fold(key[1]) == untitled(name)]
    return who


def kept_as(jurisdiction, address):
    """The name a party's page is kept under in the raw directory."""
    return "page-%s-%s" % (jurisdiction, re.sub(r"[^a-z0-9]+", "-", address.split("://", 1)[1].lower()).strip("-")[:60])


def party_pictures(raw, jurisdiction, members, party_of):
    """({(electorate, member): (entry, the picture's address as the page gives it)}, what to say)
    for those of these sitting members whom a party's page names and pictures."""
    found, notes = {}, []
    for party in PAGES.get(jurisdiction, []):
        name = kept_as(jurisdiction, party["page"])
        page = kept(raw, name + ".html", party["page"], 2, "text/html").decode("utf-8", "replace")
        named = []
        for match in party["member"].finditer(page):
            said = said_by(party, match)
            who = sits_for(said, members, party_of, party) if party.get("only", lambda said: True)(said) else []
            if len(who) != 1 or who[0] in found or who[0] in [key for key, _ in named]:
                continue
            if "portrait" in party:  # the picture is on the member's own page
                theirs = urllib.parse.urljoin(party["page"], said["page"])
                shown = party["portrait"].search(
                    kept(raw, kept_as(jurisdiction, theirs) + ".html", theirs, 2, "text/html").decode("utf-8", "replace"))
                if not shown:
                    continue
                said["image"] = said_by({"page": theirs}, shown)["image"]
            named.append((who[0], said))
        tries = {size: {key: [other(said["image"]) for other in party.get(size, [])] + [said["image"]] for key, said in named}
                 for size in ("thumb", "image")}
        there = is_there(raw, name + "-pictures.json",
                         [address for size in tries for addresses in tries[size].values() for address in addresses],
                         party.get("asked", 1))
        for key, said in named:
            sized = {size: next((address for address in tries[size][key] if there.get(address)), None) for size in tries}
            if not sized["thumb"] or not sized["image"]:
                notes.append("%s (%s): left out, the picture on %s's page does not answer" % (key[1], key[0], party["publisher"]))
                continue
            found[key] = ({
                "electorate": key[0], "member": key[1], "thumb": sized["thumb"], "image": sized["image"],
                "credit": party["publisher"], "licence": party.get("licence", ""),
                "licenceUrl": party.get("licenceUrl", ""), "publisher": party["publisher"],
                "source": urllib.parse.urljoin(party["page"], said.get("page", ""))}, said["image"])
    return found, notes


def sitting(jurisdiction):
    """([(electorate, member)], {(electorate, member): party}) for the jurisdiction's parliament
    (its latest election whose result is in), in the order they sit."""
    sql, problems, _ = build_seed.build([jurisdiction], portraits=False)
    if problems:
        sys.exit("%s: its data files disagree; run scripts/build_seed.py --check %s" % (jurisdiction["id"], jurisdiction["id"]))
    # The parliament that sits: an election still in progress has no members yet.
    latest = contest_data.parliament(jurisdiction["elections"])["id"]
    rows = [row for table, row in sql.rows if table == "seat_results" and row["election_id"] == latest]
    return [(row["electorate"], row["member"]) for row in rows], \
           {(row["electorate"], row["member"]): row["party"] for row in rows}


def load(raw, jurisdiction, refused):
    """(the sitting members, the file's entries, what to say about them) for one jurisdiction."""
    identifier = jurisdiction["id"]
    members, party_of = sitting(jurisdiction)
    found = [COMMONS] + [party["publisher"] for party in PAGES.get(identifier, [])]
    own = {(entry["electorate"], entry["member"]): entry
           for entry in build_seed.portraits_of(identifier) if entry.get("publisher") not in found}
    people = people_of(raw, identifier)
    matched = {}
    for electorate, member in members:
        if (electorate, member) not in own:
            person = person_for(people, electorate, member)
            if person and person["image"]:
                matched[(electorate, member)] = person["image"]
    pictures = pictures_of(raw, identifier, set(matched.values()))
    commons, notes = {}, []
    for (electorate, member), name in matched.items():
        picture = pictures.get(name)
        if not picture:
            continue
        if name in refused:
            notes.append("%s (%s): left out, %s" % (member, electorate, refused[name]))
        elif not picture["licence"].startswith(LICENCES) or not picture.get("thumb") or not picture.get("image"):
            notes.append("%s (%s): left out, %s is licensed %s" % (member, electorate, name, picture["licence"] or "under nothing Commons names"))
        elif picture["kind"] not in KINDS:
            notes.append("%s (%s): left out, %s is %s" % (member, electorate, name, picture["kind"]))
        elif picture["shape"] > WIDEST:
            notes.append("%s (%s): left out, %s is wide (%.2f of its height)" % (member, electorate, name, picture["shape"]))
        else:
            commons[(electorate, member)] = {
                "electorate": electorate, "member": member,
                "thumb": picture["thumb"], "image": picture["image"],
                "credit": picture["credit"], "licence": picture["licence"], "licenceUrl": picture["licenceUrl"],
                "publisher": COMMONS, "source": picture["source"]}
    # a party's page is asked only about the members nothing else has a picture of
    parties, unanswered = party_pictures(raw, identifier, [key for key in members if key not in own and key not in commons], party_of)
    notes += unanswered
    entries = []
    for key in members:
        if key in own or key in commons:
            entries.append(own.get(key) or commons[key])
        elif key in parties:
            entry, address = parties[key]
            if address in refused:
                notes.append("%s (%s): left out, %s" % (key[1], key[0], refused[address]))
            else:
                entries.append(entry)
    for key, entry in own.items():  # somebody's work: not dropped for a name that may only be misspelt
        if key not in members:
            entries.append(entry)
            notes.append("%s (%s): kept, though no one of that name sits for it" % (key[1], key[0]))
    return members, entries, notes


def write(identifier, entries):
    path = os.path.join(APP, "data", "portraits", identifier + ".json")
    os.makedirs(os.path.dirname(path), exist_ok=True)
    lines = []
    for entry in entries:
        pairs = lambda keys: ", ".join("%s: %s" % (json.dumps(key), json.dumps(entry[key], ensure_ascii=False)) for key in keys)
        lines.append("  { " + ",\n    ".join(pairs(keys) for keys in (
            ("electorate", "member"), ("thumb",), ("image",), ("credit",), ("licence", "licenceUrl"),
            ("publisher", "source"))) + " }")
    with open(path, "w", encoding="utf-8") as handle:
        handle.write("[\n" + ",\n".join(lines) + "\n]\n")
    return path


def main(argv):
    wanted, raw = [], None
    rest = list(argv)
    while rest:
        argument = rest.pop(0)
        if argument == "--raw":
            raw = rest.pop(0)
        else:
            wanted.append(argument)
    if not wanted or not raw:
        sys.exit(__doc__)
    refused = {}
    notes_path = os.path.join(APP, "data", "sources", "portraits.json")
    if os.path.exists(notes_path):
        with open(notes_path, encoding="utf-8") as handle:
            refused = json.load(handle).get("not", {})
    total = [0, 0]
    for jurisdiction in contest_data.jurisdictions():
        if "all" not in wanted and jurisdiction["id"] not in wanted:
            continue
        members, entries, notes = load(raw, jurisdiction, refused)
        write(jurisdiction["id"], entries)
        seated = [entry for entry in entries if (entry["electorate"], entry["member"]) in members]
        parties = [party["publisher"] for party in PAGES.get(jurisdiction["id"], [])]
        theirs = sum(1 for entry in seated if entry["publisher"] in parties)
        print("%-4s %3d of %3d sitting members have a portrait%s" % (
            jurisdiction["id"], len(seated), len(members), ", %d of them from a party's page" % theirs if theirs else ""))
        for note in notes:
            print("     " + note)
        total = [total[0] + len(seated), total[1] + len(members)]
    print("     %3d of %3d in all" % tuple(total))
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
