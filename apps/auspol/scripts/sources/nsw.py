"""New South Wales: the Legislative Assembly from the NSW Electoral Commission (before 2006 the
State Electoral Office).

    python3 -I scripts/sources/nsw.py 2019 --raw <directory>      # from the app directory
    python3 -I scripts/sources/nsw.py all --raw <directory>       # every election the register lists that has a reader
    python3 -I scripts/sources/nsw.py 2027 --saved <folder> --list    # a general election from pages saved by hand:
    python3 -I scripts/sources/nsw.py 2027 --saved <folder>           # what is saved and what is wanted; then read it

An election just held is read from pages saved by hand (--saved; see common.Saved): the commission
turns automated readers away, and the Archive has no copy of a count that is days old. What is
saved is the two pages read of each district at the elections of 2015 to 2023, its first-preference
summary and its distribution of preferences (<event>/LA/<district>/cc/fp_summary and
.../dop/dop in 2023), under any file names: a page is told by the district in its heading and by
what it holds. Only the general election is read this way; the by-elections of its parliament
come later, and by then the Archive has them.

What is read is the commission's own results pages, as the Internet Archive kept them: the
commission shuts its past-results sites over holidays and weekends, and the sites of 2007 and
before are long gone. The Archive's index of a site (web.archive.org/cdx) says which pages it
holds and when it took each; a page is read from the latest copy that holds a results table (some
copies are of the commission's "checking your browser" page, or of a count not yet begun).
"source" stays the commission's address for the page while the commission still has a site at
it (2011 on); for 2007 and before it is the Archive's copy that was read, the one address a
reader is sure to find the page at. The Archive refuses connections for a while when asked much
faster than a page every few seconds, so run one loader at a time.

What each election is read from (a by-election is of the parliament its general election began):

    2023, 2019, 2015
        pastvtr.elections.nsw.gov.au/<event>/LA/<district>/cc/fp_summary   first preferences (the
            check count) by candidate, name in full and party; the roll; informal votes
        .../<district>/dop/dop                the distribution of preferences: the last two
        a by-election: the same two pages where the past-results site has them
            (<event>/la/<district>/fp_summary.html, dop.html), and otherwise the reports kept of
            it (results.elections.nsw.gov.au/<event>/<District>/Parliamentary/): DOPReport.html,
            the distribution of preferences, which names every candidate in full with the party's
            initials, and CheckCountPreferencesReport.html, the first preferences of the same
            count with the party in words and the roll, which is the source given where its
            figures are the distribution's
    2011
        pastvtr.elections.nsw.gov.au/SGE2011/laPDF/<District>.pdf, the distribution of
            preferences countsheet (names in full, the party, first preferences, the last two
            where preferences were distributed down to two), and
            la/la_district_summary-<District>.htm (the roll, and the two-candidate-preferred
            count, which the countsheet says is the final distribution where it stopped sooner).
            Penrith's countsheet is two lines of text, not a PDF, in every copy: Penrith is read
            from its summary page alone, which names only the last two candidates in full
    2007
        www.elections.nsw.gov.au/state_government_elections/electoral_districts/all_districts_/
            <district>/results_2007/perferential_count (surnames, in alphabetical order), with
            the commission's one list of every candidate (.../state_election_2007/candidates/
            la_candidates/la-candidates) for the name in full and the party
    2003, 1999
        www.seo.nsw.gov.au/electoral_districts_menu/district_index/results_by_district/
            Results_<district>_<number>.html: the State Electoral Office's page of a district at
            one election, by-elections among them (a vacancy's "event" is then "seo"). SURNAMES
            AND THE PARTY'S INITIALS ONLY: no list of these candidates' names in full is among
            the Office's archived results pages. Two of a surname in a district are told apart
            as the page's table of polling places does ("Jones (GNS)"). The Office prints no key
            to its initials: data/sources/nsw.json spells out the ones that are known and the
            rest stay as printed. A by-election's page says the year, not the day, which
            data/sources/nsw.json has; Londonderry's page of 2003 is of the supplementary
            election held there (SUPPLEMENTARY)

Many by-elections are not read: those of 2005 are not among the Office's pages, those of 2008
and 2010 are PDF files linked from the old site's pages, those of 2011 to 2013 were not found in
the Archive, and some pages are out of step with themselves or name no parties.
data/sources/nsw.json lists every by-election known to have been held, and says ("unread") why
one is not in the file.

New South Wales votes are optional preferential: the last two candidates' shares are of the votes
still in the count, not of the formal vote. A candidate's party is the "representation" the
commission prints beside the name. It prints "Independent" for a candidate who asked for the word
on the ballot paper and nothing for one who did not: the second is "Non-affiliated".
"""

import gzip
import hashlib
import html
import json
import os
import re
import sys
import urllib.error
import urllib.parse

sys.dont_write_bytecode = True  # no __pycache__ beside the scripts
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import common  # noqa: E402

ARCHIVE = "https://web.archive.org/web/%sid_/%s"
INDEX = "https://web.archive.org/cdx?url=%s&matchType=prefix&output=json&filter=statuscode:200&fl=original,timestamp"
PAST = "https://pastvtr.elections.nsw.gov.au"
RESULTS = "https://results.elections.nsw.gov.au"

# The general elections there is a reader for: the commission's event, the addresses of a
# district's pages on it (first preferences, distribution of preferences), and which reader.
GENERAL = {
    "2023": ("sg", "/SG2301/LA/", "%s/cc/fp_summary", "%s/dop/dop"),
    "2019": ("sg", "/SG1901/LA/", "%s/cc/fp_summary", "%s/dop/dop"),
    "2015": ("sg", "/SGE2015/la/", "%s/cc/fp_summary/index.htm", "%s/dop/dop/index.htm"),
    "2011": ("2011", "/SGE2011/", "la/la_district_summary-%s.htm", "laPDF/%s.pdf"),
    "2007": ("2007", "", "", ""),
    "2003": ("seo", "", "", ""),
    "1999": ("seo", "", "", ""),
}
OLD = "http://www.elections.nsw.gov.au/state_government_elections/"
# A general election put off in one district, a candidate having died, and held on a later day.
# The Office's page for the district at that election is of the later poll (in Londonderry, with
# no Liberal standing) and does not say when it was held: the day is from the New South Wales
# Parliamentary Library's account of the 2003 election, not from the Office.
SUPPLEMENTARY = {("2003", "Londonderry"): "2003-05-31"}
SEO = "http://www.seo.nsw.gov.au/electoral_districts_menu/district_index/results_by_district/"


# An electorate the commission has spelt more than one way, as the index spells it.
ELECTORATES = {"Ku-Ring-Gai": "Ku-ring-gai", "Ku-Ring-gai": "Ku-ring-gai"}


def fold(address):
    """An address as the Archive's index is searched: no scheme, "www.", port, query or
    "index.htm", and in lower case."""
    address = urllib.parse.unquote(re.sub(r"^https?://(www\.)?", "", re.sub(r"\?(_ga|fbclid|_)=.*$", "", address)))
    return re.sub(r"(/index\.html?)?/?$", "", address.replace(":80/", "/")).lower()


class Kept(common.Raw):
    """common.Raw, but a long address keeps a name of its own: the first 180 characters of two of
    the commission's 2007 addresses are the same."""

    def path(self, url):
        path = common.Raw.path(self, url)
        name = re.sub(r"[^A-Za-z0-9._-]+", "_", url.split("://", 1)[-1]).strip("_")
        if len(name) > 180:
            path = "%s_%s" % (path[:-24], hashlib.sha1(url.encode()).hexdigest()[:23])
        return path


class Archive:
    """The Internet Archive's copies of a site, through a directory of downloads."""

    def __init__(self, raw):
        self.raw = raw
        self.held = {}
        self.read = {}
        self.seo = None

    def captures(self, prefix, only=""):
        """{address, folded: [(when taken, address as taken)], the latest first} for every page
        the Archive holds under a prefix; `only` is a pattern the address has to match."""
        if (prefix, only) not in self.held:
            url = INDEX % fold(prefix)
            if only:
                url += "&filter=original:" + urllib.parse.quote(only, safe="")
            found = {}
            for original, stamp in (self.raw.json(url) or [])[1:]:
                found.setdefault(fold(original), []).append((stamp, original))
            for taken in found.values():
                taken.sort(reverse=True)
            self.held[(prefix, only)] = found
        return self.held[(prefix, only)]

    def get(self, captures, address, good):
        """(the bytes, where they are kept) of the latest copy of a page that passes `good`, or
        (None, None) where the Archive has no such copy."""
        for stamp, original in captures.get(fold(address), []):
            url = ARCHIVE % (stamp, original.replace(" ", "%20"))
            body = self.raw.get(url)
            if body is not None and body[:2] == b"\x1f\x8b":  # kept as the commission's server sent it
                body = gzip.decompress(body)
            if body is not None and good(body):
                self.read[address] = "https://web.archive.org/web/%s/%s" % (stamp, original.replace(" ", "%20"))
                return body, self.raw.path(url)
        return None, None

    def shown(self, address):
        """Where a reader can see the copy that was read of a page (the address itself, of one
        that was not read here)."""
        return self.read.get(address, address)

    def page(self, captures, address, marks=("<table",)):
        """The latest copy of a page of HTML that holds every one of `marks`."""
        body, _ = self.get(captures, address, lambda body: all(
            mark.lower().encode() in body.lower() for mark in marks))
        return None if body is None else body.decode("utf-8-sig", "replace")


def count(text):
    """A number as the commission prints it ("ELECTED 27,039"), or None."""
    digits = re.sub(r"[,\s#]|ELECTED", "", text or "")
    return int(digits) if digits.isdigit() else None


def plain(page):
    return re.sub(r"\s+", " ", html.unescape(re.sub(r"<[^>]+>", " ", page))).strip()


def listed(name):
    """"VAN DER BYL Marie" as "VAN DER BYL, Marie": the surname is the capitals the name opens
    with, and any small word the commission leaves in lower case before them ("da SILVA Imogen")."""
    if "," in name:  # split already; "DE LIMA," is a surname with no given name printed
        return name
    words = name.replace("\u2019", "'").split()
    cut = 0
    while cut < len(words) and re.fullmatch(r"[a-z']+", words[cut]):
        cut += 1
    if cut == len(words) or not words[cut].isupper():
        cut = 0
    for word in words[cut:]:
        letters = re.sub(r"^(Mc|Mac|De|Di|O')(?=[A-Z])", "", word)
        if not re.search(r"[A-Z]", letters) or re.search(r"[a-z]", letters):
            break
        cut += 1
    if cut == len(words) and cut > 1:  # all capitals: the last word is the given name
        cut -= 1
    return "%s, %s" % (" ".join(words[:cut]), " ".join(words[cut:])) if 0 < cut < len(words) else name


def contest(electorate, held_on, kind, source, notes, enrolled, formal, informal, turnout, standing, pair, published, problems):
    """A contest from what its pages say. `standing` is [(name as listed, party as printed,
    first preferences, declared elected)] in ballot order; `pair`, {place in standing: votes} for
    the last two, or {} where no count went past first preferences; `published`, the shares the
    commission prints for the pair, by the same places."""
    where = "%s %s" % (electorate, held_on)
    if formal is None:
        formal = sum(row[2] for row in standing)
    if sum(row[2] for row in standing) != formal:
        problems.append("%s: first preferences add to %d, the formal vote is %d" % (where, sum(row[2] for row in standing), formal))
    if turnout is None and informal is not None:
        turnout = formal + informal
    whole = sum(pair.values())
    top = max(pair.values()) if pair else max(row[2] for row in standing)
    candidates = []
    for place, (name, party, votes, declared) in enumerate(standing):
        final = pair.get(place)
        elected = (final if pair else votes) == top
        if declared is not None and declared != elected:
            problems.append("%s: %s is %sdeclared elected, which the count does not bear out" % (where, name, "" if declared else "not "))
        share = common.share(final, whole) if final is not None else ""
        if final is not None and published.get(place) and abs(float(published[place]) - float(share)) > 0.051:
            problems.append("%s: %s has %s%% of the last count as published, %s%% by its votes" % (where, name, published[place], share))
        candidates.append(common.candidate(notes.person(listed(name)), notes.party(party), votes, formal,
                                           elected=elected, final_votes=final, final_pct=share))
    return {
        "electorate": electorate, "heldOn": held_on, "kind": kind, "cause": "", "replaces": "", "seats": 1,
        "enrolled": enrolled, "formal": formal, "informal": informal, "turnout": turnout, "quota": None,
        "outcome": "", "swing": "", "finalCount": "tcp" if pair else "", "source": source, "candidates": candidates}


def heading(page):
    found = re.search(r"State Electoral District of\s*(?:<[^>]+>\s*)*([^<]+?)\s*<", page)
    return re.sub(r"\s+", " ", html.unescape(found.group(1))).strip() if found else None


def enrolment(page):
    found = re.search(r"Electors Enrolled[^:<]*:\s*(?:</\w+>)?\s*([\d,]+)", page)
    return count(found.group(1)) if found else None


def summary_table(page, problems, where):
    """(first preferences [(name, representation, votes)], formal, informal, turnout) from a
    first-preference page: its "Vote Summary" and the last line of its table by venue."""
    standing, formal, informal, turnout = [], None, None, None
    for row in common.table_rows(page):
        if len(row) >= 4 and row[0] == "TOTAL FORMAL VOTES":
            formal = count(row[2])
        elif len(row) >= 4 and formal is None and count(row[2]) is not None and row[0] not in ("Candidate", ""):
            standing.append((row[0], row[1], count(row[2])))
        elif row and row[0].startswith("Total Votes / Ballot Papers") and len(row) >= len(standing) + 4:
            if [count(cell) for cell in row[1:len(standing) + 1]] != [votes for _, _, votes in standing]:
                problems.append("%s: the table by venue does not add to the vote summary" % where)
            informal, turnout = count(row[len(standing) + 2]), count(row[len(standing) + 3])
    return standing, formal, informal, turnout


def distribution(page, standing, problems, where):
    """({place: votes}, {place: share as published}, {place: declared elected}) for the last two
    candidates, from a distribution-of-preferences page: its last column of progressive totals.
    `standing` is the first preferences to hold it against; None takes them from the page itself,
    and returns them first, as [(name, party's initials, votes)]."""
    lines = []
    for row in common.table_rows(page):
        if len(row) > 2 and count(row[1]) is not None and not re.match(
                r"(Total|Exhausted|Informal|Absolute|Formal)", row[0]) and row[0] not in ("Candidates", "Counts", ""):
            lines.append(row)
    own = standing is None
    if own:
        standing = []
        for row in lines:
            words = row[0].split()
            initials = words.pop() if len(words) > 2 and re.fullmatch(r"[A-Z]{2,5}", words[-1]) else ""
            standing.append((" ".join(words), initials, count(row[1])))
    if len(lines) != len(standing):
        problems.append("%s: %d candidates in the distribution of preferences, %d in the first preferences" % (where, len(lines), len(standing)))
        return {}, {}, {}
    pair, published, declared = {}, {}, {}
    for place, row in enumerate(lines):
        name, _, votes = standing[place]
        if not row[0].replace(" ", "").startswith(name.replace(" ", "")) or count(row[1]) != votes:
            problems.append("%s: the distribution's %r (%s) is not %s (%d)" % (where, row[0], row[1], name, votes))
        declared[place] = any("ELECTED" in cell for cell in row[1:])
        shares = [index for index, cell in enumerate(row) if "%" in cell]
        if shares:
            counted = [count(cell) for cell in row[1:shares[-1]] if count(cell) is not None]
            pair[place], published[place] = counted[-1], row[shares[-1]].replace("%", "").strip()
    if len(pair) != 2:
        if len(pair):
            problems.append("%s: %d candidates end the distribution of preferences" % (where, len(pair)))
        pair, published = {}, {}
    return (standing, pair, published, declared) if own else (pair, published, declared)


def totals_of(page):
    """(formal, informal, turnout) from the foot of a distribution-of-preferences page."""
    found = {}
    for row in common.table_rows(page):
        if len(row) > 1 and row[0] in ("Total Votes in Count", "Informal", "Total Votes / Ballot Papers"):
            found.setdefault(row[0], count(row[1]))
    return found.get("Total Votes in Count"), found.get("Informal"), found.get("Total Votes / Ballot Papers")


def general_sg(archive, year, election, notes, problems):
    """Every district of a general election from 2015 on."""
    _, base, first, last = GENERAL[year]
    held = archive.captures(PAST + base, ".*(fp_summary|dop/dop).*")
    pattern = re.compile("^" + re.escape(fold(PAST + base + first)).replace("%s", "([^/]+)") + "$")
    slugs = sorted(set(found.group(1) for found in map(pattern.match, held) if found))
    contests = []
    for slug in slugs:
        source = PAST + base + first % slug
        page = archive.page(held, source, ("<table", "TOTAL FORMAL VOTES"))
        if page is None:
            problems.append("%s: the Archive has no copy of %s with a results table" % (slug, source))
            continue
        electorate = heading(page) or slug
        standing, formal, informal, turnout = summary_table(page, problems, electorate)
        count_page = archive.page(held, PAST + base + last % slug, ("<table", "Absolute Majority"))
        if count_page is None:
            problems.append("%s: the Archive has no copy of its distribution of preferences" % electorate)
            pair, published, declared = {}, {}, {}
        else:
            pair, published, declared = distribution(count_page, standing, problems, electorate)
        contests.append(contest(
            electorate, election["heldOn"], "general", source, notes, enrolment(page), formal, informal, turnout,
            [(name, party, votes, declared.get(place)) for place, (name, party, votes) in enumerate(standing)],
            pair, published, problems))
    return contests


def general_saved(saved, election, notes, problems):
    """Every district of a general election from pages saved by hand: the two pages general_sg
    reads of each. A page's source is the address it was saved from, where the browser wrote
    that into it, and the election's results otherwise."""
    firsts, counts = {}, {}
    for name, page, address in saved.pages():
        electorate, low = heading(page), page.lower()
        if electorate is None or "<table" not in low:
            problems.append("%s: not a district's results (no \"State Electoral District of\" heading over a table)" % name)
            continue
        electorate = ELECTORATES.get(electorate, electorate)
        kept = firsts if "total formal votes" in low else counts if "absolute majority" in low else None
        if kept is None:
            problems.append("%s: %s, but neither its first-preference summary nor its distribution of preferences" % (name, electorate))
        elif electorate in kept:
            problems.append("%s and %s are the same page of %s" % (kept[electorate][0], name, electorate))
        else:
            kept[electorate] = (name, page, address)
    wanted = common.layer_names(election)
    if wanted is not None:
        for electorate in sorted(wanted - set(firsts)):
            problems.append("%s: its first-preference summary is not saved" % electorate)
        for electorate in sorted(set(firsts) - wanted):
            problems.append("%s (%s): not a district of %s" % (electorate, firsts[electorate][0], election["boundaries"]))
    for electorate in sorted(set(counts) - set(firsts)):
        problems.append("%s: its distribution of preferences is saved (%s) and its first-preference summary is not" % (electorate, counts[electorate][0]))
    contests = []
    for electorate in sorted(firsts):
        _, page, address = firsts[electorate]
        standing, formal, informal, turnout = summary_table(page, problems, electorate)
        if electorate in counts:
            pair, published, declared = distribution(counts[electorate][1], standing, problems, electorate)
        else:
            problems.append("%s: its distribution of preferences is not saved" % electorate)
            pair, published, declared = {}, {}, {}
        contests.append(contest(
            electorate, election["heldOn"], "general", address or election.get("sourceUrl", ""), notes, enrolment(page),
            formal, informal, turnout,
            [(name, party, votes, declared.get(place)) for place, (name, party, votes) in enumerate(standing)],
            pair, published, problems))
    return contests, firsts, counts


def countsheet(text, problems, where):
    """([(name, party, first preferences, progressive totals)], formal, informal, turnout) from
    the text of a 2011 "Distribution of Preferences Countsheet": a candidate is a line of its name,
    a line of its party in brackets, and a line of its votes count by count."""
    lines = text.splitlines()
    start = next((index for index, line in enumerate(lines) if line.strip().startswith("Candidates")), None)
    if start is None:
        problems.append("%s: no countsheet in the commission's PDF" % where)
        return [], None, None, None
    standing, totals, name, party = [], {}, None, None
    for line in lines[start + 1:]:
        text = line.strip()
        label = re.match(r"(Total Formal Votes|Total Informal Votes|Total Votes)\s+([\d,]+)", text)
        if label:
            totals.setdefault(label.group(1), count(label.group(2)))
        elif text.startswith("Absolute Majority"):
            break
        elif not text or text.startswith("Exhausted"):
            continue
        elif re.fullmatch(r"[\d,\s]+(ELECTED)?[\d,\s]*", text) and name:
            numbers = [count(cell) for cell in re.findall(r"[\d,]+", text)]
            standing.append((name, party or "", numbers[0], numbers[1:]))
            name, party = None, None
        elif text.startswith("(") and name:
            party = text.strip("()")
        elif name and party is not None and not text.endswith(")") and not re.search(r"\d", text):
            problems.append("%s: could not read the countsheet at %r" % (where, text))
        elif name and party is not None:
            party = ("%s %s" % (party, text)).strip("()")
        elif not line.startswith(" "):
            name = text
    return standing, totals.get("Total Formal Votes"), totals.get("Total Informal Votes"), totals.get("Total Votes")


def general_2011(archive, year, election, notes, problems):
    """Every district of the 2011 general election: names and counts from its countsheet (a PDF),
    the roll and, where preferences were not distributed down to two, the last two from its
    summary page."""
    _, base, first, last = GENERAL[year]
    held = dict(archive.captures(PAST + base + "la/la_district_summary-"))
    held.update(archive.captures(PAST + base + "laPDF/"))
    pattern = re.compile("^" + re.escape(fold(PAST + base + first)).replace("%s", "([^/]+)") + "$")
    contests, without = [], []
    for key in sorted(held):
        found = pattern.match(key)
        if not found:
            continue
        slug = re.search(r"la_district_summary-(.+?)\.htm", held[key][0][1]).group(1)
        source = PAST + base + first % slug
        page = archive.page(held, source, ("<table", "First Preference Votes"))
        if page is None:
            problems.append("%s: the Archive has no copy of %s with a results table" % (slug, source))
            continue
        electorate = heading(page) or slug
        # The summary page: first preferences by surname, and the two-candidate-preferred count.
        rows = common.table_rows(page)
        surnames = [(row[0].rstrip(" +"), row[1].rstrip(" +"), count(row[-1]))
                    for row in rows if len(row) == 8 and count(row[-1]) is not None]
        _, sheet = archive.get(held, PAST + base + last % slug, lambda body: body.startswith(b"%PDF"))
        if sheet is None:
            # No countsheet (Penrith's has been a file of two lines, not a PDF, in every copy the
            # Archive took): the summary page alone, which names the last two in full and the
            # rest by surname, with the party's initials.
            without.append(electorate)
            final = [row[0].rstrip(" +") for row in rows if len(row) >= 4 and count(row[2]) and re.fullmatch(r"[\d.]+", row[3])]
            full = {name.upper().rsplit(" ", 1)[0]: name for name in final if " " in name}
            listed_ = [(full.get(surname.upper(), surname + ","), initials, votes, []) for surname, initials, votes in surnames]
            formal, informal, turnout = [next((count(row[-1]) for row in rows if row and row[0] == label and len(row) == 4), None)
                                         for label in ("Total Formal Votes Counted", "Informal", "Total Votes Counted")]
        else:
            listed_, formal, informal, turnout = countsheet(common.pdf_text(sheet), problems, electorate)
        if not listed_:
            problems.append("%s: no candidates read (%s)" % (electorate, source))
            continue
        if [votes for _, _, votes in surnames] != [votes for _, _, votes, _ in listed_]:
            problems.append("%s: the countsheet's first preferences are not the summary page's" % electorate)
        longest = max(len(totals) for _, _, _, totals in listed_)
        ends = [place for place, row in enumerate(listed_) if len(row[3]) == longest]
        pair, published = {}, {}
        if longest and len(ends) == 2:
            pair = {place: listed_[place][3][-1] for place in ends}
        else:
            # The count stopped once somebody had more than half of what was left in it, with
            # more than two still standing, or never went past first preferences. The countsheet
            # says of such a district that "the final distribution of votes to the last two
            # candidates in the count is as shown in the Two Candidate Preferred (TCP) count",
            # which is on the summary page.
            for row in rows:
                if len(row) >= 4 and count(row[2]) and re.fullmatch(r"[\d.]+", row[3]):
                    places = [place for place, one in enumerate(listed_) if one[0] == row[0].rstrip(" +")]
                    if len(places) == 1:
                        pair[places[0]], published[places[0]] = count(row[2]), row[3]
            if len(pair) != 2:
                pair, published = {}, {}
        said = re.search(r"([^<>]+?)\s+was declared elected", page)
        declared = {place: (one[0] == said.group(1).strip()) for place, one in enumerate(listed_)} if said else {}
        contests.append(contest(
            electorate, election["heldOn"], "general", source, notes, enrolment(page), formal, informal, turnout,
            [(name, party, votes, declared.get(place)) for place, (name, party, votes, _) in enumerate(listed_)],
            pair, published, problems))
    if len(without) > 3:
        problems.append("%d districts have no countsheet in the Archive: %s" % (len(without), ", ".join(without)))
    return contests


def general_2007(archive, year, election, notes, problems):
    """Every district of the 2007 general election, from the pages the commission's own site
    had for it: a district's preferential count (first preferences, the last two, the roll),
    which names a candidate by surname, and the one list of every candidate for the Assembly,
    which has the name in full and the party as the ballot paper had it."""
    listing = OLD + "state_election_2007/candidates/la_candidates/la-candidates"
    page = archive.page(archive.captures(listing), listing, ("<table", "Party Affiliation"))
    names, spelt = {}, {}
    for row in common.table_rows(page or ""):
        if len(row) >= 4 and row[2] and row[2] != "District":
            surname = re.sub(r"[^A-Z]", "", listed(row[0]).partition(",")[0].upper())  # the count has "O DEA" for "O'DEA"
            names.setdefault(row[2].upper(), {}).setdefault(surname, []).append((row[0], row[3]))
            spelt[row[2].upper()] = row[2]
    if not names:
        problems.append("the Archive has no copy of the commission's list of candidates (%s)" % listing)
    base = OLD + "electoral_districts/all_districts_/"
    held = archive.captures(base)
    contests = []
    for key in sorted(held):
        slug = re.search(r"/all_districts_/([^/]+)/results_2007/perferential_count$", key)
        if not slug:
            continue
        source = "%s%s/results_2007/perferential_count" % (base, slug.group(1))
        page = archive.page(held, source, ("<table", "First Preference Votes"))
        if page is None:
            problems.append("%s: the Archive has no copy of %s with a results table" % (slug.group(1), source))
            continue
        district = (heading(page) or slug.group(1)).upper()
        electorate = spelt.get(district, " ".join(common.proper(word) for word in district.split()))
        standing, pair, published, totals = [], {}, {}, {}
        for row in common.table_rows(page):
            if len(row) < 2 or count(row[1]) is None:
                continue
            if re.match(r"(Formal Votes|Exhausted|Informal|Total Votes)", row[0]):
                totals.setdefault(row[0].split(" in ")[0], count(row[1]))
                continue
            surname, _, initials = row[0].partition("(")
            known = names.get(district, {}).get(re.sub(r"[^A-Z]", "", surname.upper()), [])
            if len(known) > 1:  # two of a surname: the count tells them apart by their party's initials,
                code = initials.strip(" )")  # and prints none beside a candidate of no party
                same = [one for one in known if notes.party(one[1]) == notes.party(code)]
                if not same and not code:
                    same = [one for one in known if notes.party(one[1]) in ("Independent", "Non-affiliated")]
                known = same or known
            if len(known) != 1:
                problems.append("%s: %d candidates called %s in the commission's list" % (electorate, len(known), surname.strip()))
                known = [(surname.strip(), initials.strip(" )"))]
            if re.fullmatch(r"\d+(\.\d+)?", row[-1]) and len(row) > 3:
                counted = [count(cell) for cell in row[1:-1] if count(cell) is not None]
                pair[len(standing)], published[len(standing)] = counted[-1], row[-1]
            standing.append((known[0][0], known[0][1], count(row[1]), None))
        if len(pair) != 2:
            if pair:
                problems.append("%s: %d candidates end the preferential count" % (electorate, len(pair)))
            pair, published = {}, {}
        contests.append(contest(
            electorate, election["heldOn"], "general", source, notes, enrolment(page), totals.get("Formal Votes"),
            totals.get("Informal"), totals.get("Total Votes"), standing, pair, published, problems))
    return contests


def seo_page(page, problems, where):
    """(enrolled, [(surname, party's initials, votes)], informal, turnout, {place: votes},
    {place: share as published}) from one of the State Electoral Office's district pages: its
    summary of first preferences and its preferential count."""
    found = re.search(r"Total Number of Electors Enrolled\s*-\s*([\d,]+)", plain(page))
    enrolled = count(found.group(1)) if found else None
    standing, informal, turnout, counted, part = [], None, None, [], ""
    for row in common.table_rows(page):
        if row[:2] == ["Candidate", "Party"]:
            part = "summary"
        elif row and row[0] == "Candidates" and "First Preferences" in row:
            part = "count"
        elif part == "summary" and len(row) == 4:
            if row[0] == "Informal":
                informal = count(row[3])
            elif row[0].startswith("Total Votes"):
                turnout, part = count(row[3]), ""
            elif count(row[3]) is not None:
                standing.append((row[0], row[1].strip("() "), count(row[3])))  # South Coast's are "(ALP)"
            else:
                problems.append("%s: no votes for %s in the summary of first preferences" % (where, row[0]))
        elif part == "count" and len(row) > 2:
            if row[0].startswith("Total Votes"):
                part = ""
            elif count(row[1]) is not None:
                counted.append(row)
    pair, published = {}, {}
    for row in counted:
        places = [place for place, one in enumerate(standing) if one[0].upper() == row[0].upper() and one[2] == count(row[1])]
        if len(places) != 1:
            problems.append("%s: the preferential count's %s (%s) is not one candidate of the summary" % (where, row[0], row[1]))
        else:
            # A share of the last count, in the last cell or, where the Office left cells out of
            # the row (Port Jackson 1999), wherever it fell: the total before it is the last one.
            shares = [at for at, cell in enumerate(row) if at > 1 and re.fullmatch(r"\d+\.\d+", cell)]
            if shares:
                totals = [count(cell) for cell in row[1:shares[-1]] if count(cell) is not None]
                pair[places[0]], published[places[0]] = totals[-1], row[shares[-1]]
    if len(pair) != 2:
        if pair:
            problems.append("%s: %d candidates end the preferential count" % (where, len(pair)))
        pair, published = {}, {}
    return enrolled, standing, informal, turnout, pair, published


def seo_pages(archive, problems):
    """Every page under the State Electoral Office's district index, as (address, page, the year
    it is of, whether of a by-election, the district). A page names a candidate by surname and
    the party by its initials; which election it is of is in its heading, not its address, so
    every page is read, the once."""
    if archive.seo is None:
        held = archive.captures(SEO)
        archive.seo = []
        for key in sorted(held):
            if not re.search(r"/results_[a-z_-]+_\d+\.html$", key):
                continue
            source = SEO + held[key][0][1].rsplit("/", 1)[1]
            page = archive.page(held, source, ("<table", "ELECTORAL DISTRICT OF"))
            if page is None:
                if archive.page(held, source, ("BY-ELECTION",)):
                    continue  # a by-election's page laid out another way (Dubbo 2004): not read
                problems.append("the Archive has no copy of %s with a results table" % source)
                continue
            text = plain(page)
            title = re.search(r"State Electoral District - (?:[A-Za-z' -]+? )?Results (\d{4})( \(by-?election\))?", text, re.I)
            name = re.search(r"ELECTORAL DISTRICT OF ([A-Z' -]+?)(?= By Election| Total Number)", text)
            if not title or not name:
                problems.append("%s: does not say which district and election it is of" % source)
                continue
            electorate = " ".join(common.proper(word) for word in name.group(1).split())
            archive.seo.append((source, page, title.group(1), bool(title.group(2)), electorate))
    return archive.seo


def seo_contest(source, page, electorate, held_on, kind, notes, problems):
    where = "%s %s" % (electorate, held_on)
    enrolled, standing, informal, turnout, pair, published = seo_page(page, problems, where)
    formal = turnout - informal if None not in (turnout, informal) else None
    made = contest(
        electorate, held_on, kind, source, notes, enrolled, formal, informal, turnout,
        [(surname + ",", party, votes, None) for surname, party, votes in standing], pair, published, problems)
    surnames = [surname.upper() for surname, _, _ in standing]
    for one, (surname, party, _) in zip(made["candidates"], standing):
        if surnames.count(surname.upper()) > 1:  # two of a surname (Kiama 2003): told apart as the
            one["name"] = "%s (%s)" % (one["name"], party)  # page's table of polling places does, "JONES (GNS)"
    return made


def general_seo(archive, year, election, notes, problems):
    """Every district of the 1999 or 2003 general election, from the State Electoral Office's
    page for the district at that election."""
    contests = []
    for source, page, of, by, electorate in seo_pages(archive, problems):
        if of == year and not by:
            later = SUPPLEMENTARY.get((year, electorate))
            contests.append(seo_contest(source, page, electorate, later or election["heldOn"],
                                        "supplementary" if later else "general", notes, problems))
    return contests


def seo_unlisted(archive, year, until, notes, problems):
    """The Office's pages of by-elections say only the year: one that data/sources/nsw.json has
    no vacancy for, in the years of this parliament, is a problem, since nothing else would say
    that it had been left out."""
    known = set((electorate.upper(), held_on[:4]) for electorate, held_on in notes.vacancies)
    for source, _, of, by, electorate in seo_pages(archive, problems):
        if by and year <= of <= (until or "9999")[:4] and (electorate.upper(), of) not in known:
            problems.append("%s: a by-election of %s that data/sources/nsw.json does not list (%s)" % (electorate, of, source))


def seo_by_election(archive, electorate, held_on, notes, problems):
    """A by-election of 1999 to 2007 from the State Electoral Office's page for it, which the
    year and the district pick out: the day it was held is the vacancy's, in data/sources."""
    found = [(source, page) for source, page, of, by, district in seo_pages(archive, problems)
             if by and of == held_on[:4] and district.upper() == electorate.upper()]
    if len(found) != 1:
        problems.append("%s %s: %d pages of a by-election in %s among the State Electoral Office's" % (
            electorate, held_on, len(found), held_on[:4]))
        return None
    return seo_contest(found[0][0], found[0][1], electorate, held_on, "by-election", notes, problems)


def by_elections(archive, election, until, notes, problems):
    """The by-elections of a parliament: those data/sources/nsw.json lists between its general
    election and the next, each with the commission's event ("SB2201"; "seo" for one whose page
    is among the State Electoral Office's, 1999 to 2007). A by-election's pages
    are on the past-results site as a general election's are, or else only its reports are kept
    (results.elections.nsw.gov.au), and its distribution of preferences says everything: every
    candidate's name in full, with the party's initials."""
    contests = []
    for (electorate, held_on), vacancy in sorted(notes.vacancies.items(), key=lambda item: (item[0][1], item[0][0])):
        if not election["heldOn"] < held_on or (until is not None and held_on >= until):
            continue
        if vacancy.get("unread"):
            continue  # held, but no count the index can use has been found: the seed says so
        where = "%s %s" % (electorate, held_on)
        event = vacancy.get("event")
        if not event:
            problems.append("%s: no by-election results from the commission (%s)" % (where, vacancy.get("gap", "none found")))
            continue
        try:
            if event == "seo":
                one = seo_by_election(archive, electorate, held_on, notes, problems)
            else:
                one = by_election(archive, electorate, held_on, event, notes, problems)
        except (urllib.error.URLError, TimeoutError) as error:
            problems.append("%s: the Archive would not serve its pages (%s)" % (where, error))
            continue
        if one:
            contests.append(one)
    return contests


def by_election(archive, electorate, held_on, event, notes, problems):
    """One by-election as a contest, or None where the Archive has no final count of it."""
    where = "%s %s" % (electorate, held_on)
    past = archive.captures("%s/%s/" % (PAST, event))
    base = "%s/%s/la/%s/" % (PAST, event, electorate.lower().replace(" ", "-"))
    first = [(base + name, archive.page(past, base + name, ("<table", "TOTAL FORMAL VOTES")))
             for name in ("fp_summary.html", "fp_summary_report.html")]
    last = [archive.page(past, base + name, ("<table", "Absolute Majority")) for name in ("dop.html", "dop_report.html")]
    first, last = [one for one in first if one[1]], [one for one in last if one]
    if first and last:
        source, page = first[0]
        standing, formal, informal, turnout = summary_table(page, problems, where)
        pair, published, declared = distribution(last[0], standing, problems, where)
        enrolled = enrolment(page) or enrolment(last[0])
    else:
        reports = archive.captures("%s/%s/" % (RESULTS, event))
        base = "%s/%s/%s/Parliamentary/" % (RESULTS, event, electorate.replace(" ", "_"))
        found = [(base + name, archive.page(reports, base + name, ("<table", "Absolute Majority")))
                 for name in ("DOPReport.html", "DistributionOfPreferencesReport.html")]
        found = [one for one in found if one[1]]
        if not found:
            problems.append("%s: the Archive has no copy of its distribution of preferences (%s)" % (where, event))
            return None
        source, page = found[0]
        standing, pair, published, declared = distribution(page, None, problems, where)
        formal, informal, turnout = totals_of(page)
        enrolled = enrolment(page)
        # The check count's first preferences give a surname and the party in words; they are
        # the same count where their figures are the distribution's, and then they name the party.
        checked = base + "CheckCountPreferencesReport.html"
        first = archive.page(reports, checked, ("<table", "TOTAL FORMAL VOTES"))
        listed_ = summary_table(first, [], where)[0] if first else []
        if [votes for _, _, votes in listed_] == [votes for _, _, votes in standing] and all(
                full.upper().startswith(surname.upper()) for (surname, _, _), (full, _, _) in zip(listed_, standing)):
            source, enrolled = checked, enrolment(first) or enrolled
            standing = [(full, party, votes) for (_, party, _), (full, _, votes) in zip(listed_, standing)]
        elif not any(party for _, party, _ in standing):
            # The reports of 2016 name no parties and print no shares: not enough to make a contest of.
            problems.append("%s: its distribution of preferences names no candidate's party (%s)" % (where, source))
            return None
    return contest(
        electorate, held_on, "by-election", source, notes, enrolled, formal, informal, turnout,
        [(name, party, votes, declared.get(place) if pair else None) for place, (name, party, votes) in enumerate(standing)],
        pair, published, problems)


def load(archive, year, notes):
    election, until = common.parliament("nsw", year)
    if year not in GENERAL:
        sys.exit("there is no reader for the general election of %s (there is for %s)" % (year, ", ".join(sorted(GENERAL))))
    problems = []
    reader = {"sg": general_sg, "2011": general_2011, "2007": general_2007, "seo": general_seo}[GENERAL[year][0]]
    contests = reader(archive, year, election, notes, problems)
    names = {}
    for one in contests:  # one spelling of an electorate from one election to the next
        one["electorate"] = ELECTORATES.get(one["electorate"], one["electorate"])
        names[one["electorate"]] = names.get(one["electorate"], 0) + 1
    problems.extend("%s: %d districts of that name" % (name, times) for name, times in names.items() if times > 1)
    if election.get("electorates") not in (None, len(contests)):
        problems.append("%d districts read; the register has %d" % (len(contests), election["electorates"]))
    if GENERAL[year][0] == "seo":
        seo_unlisted(archive, year, until, notes, problems)
    contests += by_elections(archive, election, until, notes, problems)
    common.seat_vacancies(contests, notes)  # why each by-election was held, and whose seat it filled
    if GENERAL[year][0] in ("2007", "seo"):  # read from a site since replaced: cite the copy
        for one in contests:
            one["source"] = archive.shown(one["source"])
    return election, contests, problems


def main_saved(argv):
    """A general election from pages saved by hand. With --list, what is saved and what is still
    wanted, and nothing written."""
    wanted, saved, listing = common.saved_arguments(argv)
    if len(wanted) != 1:
        sys.exit("one election at a time is read from saved pages: say its year")
    election, _ = common.parliament("nsw", wanted[0])
    notes = common.Notes("nsw")
    problems = []
    contests, firsts, counts = general_saved(saved, election, notes, problems)
    if listing:
        districts = sorted(common.layer_names(election) or set(firsts) | set(counts))
        print("%s: two pages of each of %d districts, saved from %s into %s" % (
            election["id"], len(districts), election.get("sourceUrl") or "the commission's results", saved.directory))
        print("  (a district's first-preference summary and its distribution of preferences; any file names)")
        for district in districts:
            print("  %-22s %-34s %s" % (
                district,
                "first preferences: " + (firsts[district][0] if district in firsts else "WANTED"),
                "distribution of preferences: " + (counts[district][0] if district in counts else "WANTED")))
        missing = sum((district not in firsts) + (district not in counts) for district in districts)
        print("%d of %d pages saved" % (2 * len(districts) - missing, 2 * len(districts)))
        return 1 if missing else 0
    if problems:
        print("%s: not written; the saved pages do not make an election yet" % election["id"])
        for problem in problems:
            print("  " + problem)
        return 1
    # Only the general election is read from saved pages: what the file already holds of the
    # by-elections of its parliament stays.
    path = os.path.join(common.APP, "data", "contests", "nsw", wanted[0] + ".json")
    if os.path.exists(path):
        with open(path, encoding="utf-8") as handle:
            contests += [one for one in json.load(handle)["contests"] if one["kind"] != "general"]
    where, what = common.write("nsw", election["id"], contests)
    print("%s: %d contests, %d candidates; %s %s" % (
        election["id"], len(contests), sum(len(c["candidates"]) for c in contests), where, what))
    if notes.unlisted:
        print("party names data/sources/nsw.json does not list (kept as the commission wrote them):")
        for label in sorted(notes.unlisted):
            print("  " + label)
    if election.get("stage") == "nominations":
        print("data/elections/nsw.json still has %s at \"nominations\": once the result is final, take its stage out"
              " and enter who formed government; scripts/contests.py will not pass it until then" % election["id"])
    return 0


def main(argv):
    if "--saved" in argv:
        return main_saved(argv)
    wanted, raw = common.arguments(argv)
    raw = Kept(raw.directory, raw.pause)
    raw.pause = max(raw.pause, 2.0)  # the Archive refuses connections for a while when asked much faster
    notes = common.Notes("nsw")
    archive = Archive(raw)
    if wanted == ["all"]:
        wanted = [e["id"].split("-", 1)[1] for e in common.register("nsw") if e["id"].split("-", 1)[1] in GENERAL]
    failed = 0
    for year in wanted:
        election, contests, problems = load(archive, year, notes)
        where, what = common.write("nsw", election["id"], contests)
        print("%s: %d contests, %d candidates; %s %s" % (
            election["id"], len(contests), sum(len(c["candidates"]) for c in contests), where, what))
        for problem in problems:
            print("  " + problem)
        failed += bool(problems)
    if notes.unlisted:
        print("party names data/sources/nsw.json does not list (kept as the commission wrote them):")
        for label in sorted(notes.unlisted):
            print("  " + label)
    print("%d requests made; the rest read from %s" % (raw.fetched, raw.directory))
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
