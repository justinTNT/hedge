"""Victoria: the Legislative Assembly from the Victorian Electoral Commission.

    python3 -I scripts/sources/vic.py 2018 --raw <directory>      # from the app directory
    python3 -I scripts/sources/vic.py all --raw <directory>       # every election the register lists

What is read is the commission's results page for each district. It has kept them in three places,
and they are the same page in each: the member elected, the roll and the votes, a table of first
preferences, the result after the distribution of preferences, and a two-candidate-preferred count.

    2022, 2026    www.vec.vic.gov.au/results/...: the districts the election's page links to
    2006 to 2018  the pages its site shows in a frame, read where they are kept
                  (itsitecoreblobvecprd01.blob.core.windows.net/public-files/historical-results/
                  state<year>/, the districts its summary page lists)
    1999, 2002    the same pages as its site had them until 2012, as the Internet Archive kept
                  them (www.vec.vic.gov.au/Results/state<year>result<District>District.html)

The by-elections are those its timeline lists (state-by-elections-timeline, from 2006), each a
page of the same kind; an earlier one is read from the page data/sources/vic.json gives for it
("page", beside its cause), and one it marks "unread" is known to have been held and cannot be
read: it is skipped. A supplementary election, held when a candidate dies before polling day, is
that district's general election put off: its contest is "supplementary", dated the day it was
held, which is the timeline's or, before 2006, the one data/sources/vic.json gives
("supplementary").

Before 2006 the pages carry no dates. The by-elections of 1999 and 2000 and their days are those
the commission's old timeline lists (Results/results-state-timeline.html, as the Archive kept
it); why each was held is from its report on that by-election, and the day of the Frankston East
supplementary election from its results of the 1999 election (files/ER-1999-Burwood-Report.pdf,
ER-2000-Benalla-Report.pdf, ER-1999-ResultsPart1.pdf, listed on Publications/
publications-state.html). That timeline has no by-election for a district between the elections
of 2002 and 2006.

A candidate's party is as the table of first preferences has it. Before 2014 that is a short form
("ALP"), which a note on the page spells out: it is the name spelt out that data/sources/vic.json
lists. The pages call the National Party of 1999 and 2002 "Nationals", as they do the party of
2006: those two elections and their by-elections have it as "National", which is what the
commission's reports on them call it (files/ER-1999-ResultsPart1.pdf, ER-2002-Section9.pdf).

The count between the last two is the first of these that the commission published:

  * its distribution of preferences, where it took that down to two candidates;
  * the full distribution it ran afterwards for information, where the page links to one as XML
    (two by-elections);
  * its two-candidate-preferred count, taken for information between two candidates it picked
    before polling day, whose total can differ a little from the formal vote. The commission
    stops a distribution when a candidate has more than half the votes, and does none for a
    candidate with more than half the first preferences, so before 2026 this is the count in
    about half the districts.

Where the commission says on the page that the two it picked were not the leading two, that count
is left out if the winner had more than half the first preferences. Otherwise it is the only count
between two there is, and it is kept: as "tpp" where it is between Labor and the Coalition, and
"tcp" where it is not. The loader names each such district as it runs ("note:").

The 2022 first preferences are also in the commission's workbook of every district by voting
centre, and are held against it; from 1999 to 2018 the members elected are held against the seats
each party won in the commission's summary of the election.
"""

import datetime
import html
import json
import os
import re
import sys
import urllib.parse
from collections import Counter
from xml.etree import ElementTree

sys.dont_write_bytecode = True  # no __pycache__ beside the scripts
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import common  # noqa: E402

SITE = "https://www.vec.vic.gov.au"
RESULTS = SITE + "/results/state-election-results"
BLOB = "https://itsitecoreblobvecprd01.blob.core.windows.net/public-files/historical-results"
ARCHIVE = "https://web.archive.org/web/2011id_/http://www.vec.vic.gov.au/Results/"
# The pages give a party one short form at every election ("Nationals"). At those of 1999 and
# 2002 it was the National Party, which is what the commission's reports on them call it, and the
# index keeps the name a party went by: {the index's name: (the first election year it is used
# for, the name before)}.
EARLIER = {"Nationals": ("2006", "National")}
TIMELINE = RESULTS + "/state-by-elections-timeline"
WORKBOOKS = {"2022": SITE + "/-/media/c4665365795d431e811d0ce818e373d4.xlsx"}
WRONG_PAIR = re.compile(r"In this instance the two candidates selected for this count were not")
MONTHS = ("january", "february", "march", "april", "may", "june", "july", "august", "september", "october",
          "november", "december")


def text(chunk):
    return re.sub(r"\s+", " ", html.unescape(re.sub(r"<[^>]+>", " ", chunk)).replace("\xa0", " ")).strip()


def count(cell):
    digits = cell.replace(",", "").strip()
    return int(digits) if digits.isdigit() else None


def shown(address):
    """An address the Archive is read at, as the address a reader is sent to."""
    return address.replace("id_/", "/", 1) if address.startswith("https://web.archive.org/") else address


def page_at(raw, address):
    """A page's text. The Archive turns away whoever asks it for more than a few pages a minute,
    so it is asked slowly."""
    slow = address.startswith("https://web.archive.org/")
    pause = raw.pause
    raw.pause = max(pause, 6.0) if slow else pause
    try:
        body = raw.get(address)
    finally:
        raw.pause = pause
    return None if body is None else body.decode("utf-8", "replace")


def sections(page):
    """[(heading, the page from it to the next heading)]"""
    parts = re.split(r"(?is)<h[1-4][^>]*>(.*?)</h[1-4]>", page)
    return [(text(parts[index]).lower(), parts[index + 1]) for index in range(1, len(parts) - 1, 2)]


def lines(chunk):
    """[(candidate, party, votes, share)]: the rows of a table of candidates, whichever of the
    candidate and the party its heading puts first."""
    found, name_at, party_at = [], 0, 1
    for row in common.table_rows(chunk):
        heads = [cell.lower() for cell in row]
        if len(row) != 4:
            continue
        if "candidate" in heads and "party" in heads:
            name_at, party_at = heads.index("candidate"), heads.index("party")
        elif row[name_at] and count(row[2]) is not None:
            found.append((row[name_at], row[party_at], count(row[2]), row[3].rstrip("%").strip()))
    return found


def party_then(notes, spelling, day):
    """The index's name for a party as the commission's pages spell it, at a day or in a year."""
    label = notes.party(spelling)
    since, before = EARLIER.get(label, ("", label))
    return before if day < since else label


def legend_of(page):
    """{short form: the party's name}. Before 2014 the tables name a party by a short form, which
    a note above them spells out."""
    return {text(short): text(full).rstrip(",").strip()
            for short, full in re.findall(r"(?s)<span[^>]*>\s*([^<=]+?)\s*=\s*</span>([^<]*)", page)}


def district_page(page):
    """What a district's page says: the member elected, the roll and the votes, the first
    preferences, the result after the distribution, the two-candidate-preferred count where the
    page gives its totals, and where that count is by voting centre."""
    found = {"elected": "", "first": [], "after": [], "pair": [], "pairPage": "", "fullCount": ""}
    for head, chunk in sections(page):
        if head == "elected member":
            found["elected"] = text(re.split(r"(?i)<br", chunk)[0])
        elif "first preference" in head:
            found["first"] = lines(chunk)
        elif "two party" in head or "two-party" in head:
            continue  # Labor against the Coalition, whoever the last two were
        elif "distribution" in head:
            found["after"] = lines(chunk) or found["after"]
        elif "two candidate" in head:
            found["pair"] = lines(chunk) or found["pair"]
            link = re.search(r'(?i)href="([^"]+)"', chunk)
            if link and not found["pairPage"]:
                found["pairPage"] = html.unescape(link.group(1))
    later = re.search(r'(?i)href="([^"]*pref[^"]*distribution[^"]*\.xml)"', page)
    if later:
        found["fullCount"] = html.unescape(later.group(1))
    words = text(page)
    for key, label in (("enrolled", r"Total enrol(?:ment|led voters)"), ("formal", "Formal votes"),
                       ("informal", "Informal votes"), ("turnout", "Total votes")):
        match = re.search(label + r"[^:]{0,40}:\s*([\d,]+)", words, re.I)
        found[key] = count(match.group(1)) if match else None
    found["legend"] = legend_of(page)
    return found


def pair_page(page):
    """[(candidate, votes, share)] from the two-candidate-preferred count by voting centre: its
    totals, under the two names that head its columns."""
    names = totals = shares = None
    rows = common.table_rows(page)
    for index, row in enumerate(rows):
        first = row[0].lower() if row else ""
        if first.startswith("voting centre") and index:
            names = rows[index - 1]
        elif first == "total":
            totals = row
        elif first.startswith("percentage of formal vote"):
            shares = row
    if not (names and totals and shares) or min(len(names), len(totals), len(shares)) < 3:
        return []
    pair = [(names[at], count(totals[at]), shares[at].rstrip("%").strip()) for at in (1, 2)]
    return pair if all(name and votes is not None and share for name, votes, share in pair) else []


def sheet_rows(body):
    """The rows of the first sheet of a workbook saved as XML (Excel 2003), each a list of its
    cells' text."""
    space = "{urn:schemas-microsoft-com:office:spreadsheet}"
    rows = []
    for row in next(ElementTree.fromstring(body).iter(space + "Worksheet")).iter(space + "Row"):
        cells = []
        for cell in row.findall(space + "Cell"):
            if cell.get(space + "Index"):
                cells.extend([""] * (int(cell.get(space + "Index")) - 1 - len(cells)))
            data = cell.find(space + "Data")
            cells.append("".join(data.itertext()).strip() if data is not None else "")
        rows.append(cells)
    return rows


def full_count(body, listed):
    """[(candidate, votes, share)]: the last line of a distribution the commission took on to the
    last two after the election, for information, from the workbook it published it in. Its
    columns are headed by the candidates' names, or by their surnames."""
    rows = sheet_rows(body)
    heads = next((row for row in rows if "TOTAL" in [cell.upper() for cell in row]), None)
    last = next((row for row in rows if "final total" in [cell.lower() for cell in row]), None)
    if not heads or not last:
        return []
    known = {}
    for name in listed:
        for key in set((name.upper(), name.partition(",")[0].strip().upper())):
            known.setdefault(key, []).append(name)
    left = []
    for at, head in enumerate(heads):
        named = known.get(head.upper(), [])
        votes = count(last[at]) if at < len(last) else None
        if len(named) == 1 and votes:
            left.append((named[0], votes))
    whole = sum(votes for _, votes in left)
    return [(name, votes, common.share(votes, whole)) for name, votes in left] if len(left) == 2 else []


def contest_of(raw, electorate, address, source, held_on, kind, notes, problems, remarks):
    """One district's page as a contest, or None where the page holds no count."""
    where = "%s %s" % (electorate, held_on)
    page = page_at(raw, address)
    if page is None:
        problems.append("%s: the page is gone (%s)" % (where, address))
        return None
    found = district_page(page)
    first, formal, informal = found["first"], found["formal"], found["informal"]
    if not first or formal is None:
        problems.append("%s: no first preferences on the page (%s)" % (where, address))
        return None
    if sum(votes for _, _, votes, _ in first) != formal:
        problems.append("%s: first preferences add to %d, the page's formal vote is %d" % (
            where, sum(votes for _, _, votes, _ in first), formal))
    if None not in (informal, found["turnout"]) and formal + informal != found["turnout"]:
        problems.append("%s: formal %d and informal %d are not the %d votes the page totals" % (
            where, formal, informal, found["turnout"]))

    # Who the count on the page elects: whoever has more than half of its last line.
    after = found["after"]
    last = after or first
    majority = [name for name, _, votes, _ in last if 2 * votes > sum(line[2] for line in last)]
    parties = {name: party_then(notes, found["legend"].get(label, label), held_on) for name, label, _, _ in first}

    # The count between the last two: the distribution, or failing that the count on the night.
    pair, final = [], ""
    if len(after) == 2:
        pair, final = [(name, votes, share) for name, _, votes, share in after], "tcp"
    elif len(first) > 2 and found["fullCount"]:
        body = raw.get(urllib.parse.urljoin(address, found["fullCount"]).replace(" ", "%20"))
        pair = full_count(body, [name for name, _, _, _ in first]) if body else []
        if not pair or (majority and max(pair, key=lambda one: one[1])[0] != majority[0]):
            problems.append("%s: the full distribution the page links to (%s) cannot be read" % (where, found["fullCount"]))
            pair = []
        else:
            final = "tcp"
            remarks.append("%s: the count between the last two is the full distribution the commission ran afterwards for information (%s)" % (
                where, ", ".join("%s %d" % (name, votes) for name, votes, _ in pair)))
    elif len(first) > 2:
        pair = [(name, votes, share) for name, _, votes, share in found["pair"]]
        if len(pair) != 2 and found["pairPage"]:
            by_centre = page_at(raw, urllib.parse.urljoin(address, found["pairPage"]))
            pair = pair_page(by_centre) if by_centre else []
        names = [name for name, _, _ in pair]
        ahead = max(pair, key=lambda one: one[1])[0] if pair else ""
        if len(pair) != 2:
            pair = []
        elif any(name not in parties for name in names):
            problems.append("%s: the two-candidate-preferred count is between %s, who are not both candidates" % (where, " and ".join(names)))
            pair = []
        elif majority and ahead != majority[0]:
            if majority[0] in names:
                problems.append("%s: %s had more than half the count and lost the two-candidate-preferred count: left out" % (where, majority[0]))
            pair = []
        else:
            final = "tcp"
            stopped = ", ".join("%s %d" % (name, votes) for name, _, votes, _ in after)
            leading = sorted(name for name, _, _, _ in sorted(after, key=lambda line: -line[2])[:2]) if len(after) == 3 else sorted(names)
            if WRONG_PAIR.search(text(page)) or leading != sorted(names):
                # The commission chose the two before polling day, and says here that it chose wrongly.
                if majority and not after:
                    remarks.append("%s: the two-candidate-preferred count (%s) was not between the leading two, and %s had more than half the first preferences: no final count" % (
                        where, " and ".join(names), majority[0]))
                    pair, final = [], ""
                else:
                    sides = sorted(parties[name] for name in names)
                    final = "tpp" if sides in (["Labor", "Liberal"], ["Labor", "Nationals"], ["Labor", "National"]) else "tcp"
                    remarks.append("%s: the distribution stopped at %s; the only count between two is the commission's two-candidate-preferred count between %s, who were not the leading two: kept as %s" % (
                        where, stopped, " and ".join(names), final))
            elif after and not majority:
                remarks.append("%s: the distribution on the page stops at %s, nobody with half; the count between two is the commission's two-candidate-preferred count" % (
                    where, stopped))
    if len(first) > 2 and not pair and 2 * max(votes for _, _, votes, _ in first) <= formal:
        problems.append("%s: no count between the last two can be read, and nobody had more than half the first preferences" % where)
    counted = {name: (votes, share) for name, votes, share in pair}
    winner = majority[0] if majority else max(pair, key=lambda one: one[1])[0] if pair else ""
    if not winner:
        problems.append("%s: no count on the page elects anybody" % where)
    elif found["elected"] != winner:
        problems.append("%s: the count elects %s; the page names %s" % (where, winner, found["elected"] or "nobody"))

    standing = []
    for listed, label, votes, share in first:
        if abs(float(share) - 100.0 * votes / formal) > 0.011:
            problems.append("%s: %s has %d of %d votes, which is not %s%%" % (where, listed, votes, formal, share))
        one = common.candidate(notes.person(listed), parties[listed], votes, formal, elected=listed == winner,
                               final_votes=counted[listed][0] if listed in counted else None,
                               final_pct=counted[listed][1] if listed in counted else "")
        one["pct"] = share
        standing.append(one)
    cause, replaces = notes.vacancy(electorate, held_on) if kind != "general" else ("", "")
    return {
        "electorate": electorate, "heldOn": held_on, "kind": kind, "cause": cause, "replaces": replaces, "seats": 1,
        "enrolled": found["enrolled"], "formal": formal, "informal": informal,
        "turnout": formal + informal if informal is not None else None, "quota": None,
        "outcome": "", "swing": "", "finalCount": final, "source": source, "candidates": standing}


def summary_of(year):
    """Where the commission's summary of a general election before 2022 is: the seats each party
    won, and a link to every district's page."""
    if int(year) >= 2014:
        return "%s/state%s/summary.html" % (BLOB, year)
    if int(year) >= 2006:
        return "%s/state%s/state%sresultsummary.html" % (BLOB, year, year)
    return ARCHIVE + ("State%sresultsummary.html" if year == "1999" else "state%sresultsummary.html") % year


def districts(raw, year):
    """[(electorate, the address its page is read at, the address the commission shows it at)]
    for a general election, in the order of the commission's list."""
    if int(year) >= 2022:
        index = RESULTS + "/2022-state-election-results" if year == "2022" else SITE + "/results/%s-results/district-election-page" % year
        wanted = r'(?is)<a[^>]*href="(%s/results-by-district/[^"/]+)"[^>]*>(.*?)</a>' % re.escape(index[len(SITE):])
        place = lambda href: (SITE + href, SITE + href)
    elif int(year) >= 2006:
        index = summary_of(year)
        folder = index.rsplit("/", 1)[0] + "/"
        wanted = r'(?is)<a[^>]*href="([^"/]*district\.html)"[^>]*>(.*?)</a>'
        place = lambda href: (folder + href, "%s/%s-state-election?target=%s" % (RESULTS, year, href[:-len(".html")]))
    else:
        index = summary_of(year)
        wanted = r'(?is)<a[^>]*href="(state%sresult[^"/]*District\.html)"[^>]*>(.*?)</a>' % year
        place = lambda href: (ARCHIVE + href, shown(ARCHIVE + href))
    listing = page_at(raw, index)
    if listing is None:
        sys.exit("the commission's list of districts is gone (%s)" % index)
    found = []
    for href, label in re.findall(wanted, listing):
        name = re.match(r"(.+?) District\b", text(label))
        if name and name.group(1) not in [electorate for electorate, _, _ in found]:
            found.append((name.group(1),) + place(html.unescape(href)))
    return found


def later_elections(raw):
    """[(electorate, the day, "by-election" or "supplementary", read at, shown at)] from the
    commission's timeline of by-elections and supplementary elections."""
    listing = page_at(raw, TIMELINE)
    if listing is None:
        sys.exit("the commission's timeline of by-elections is gone (%s)" % TIMELINE)
    found = []
    years = re.split(r'(?i)class="[^"]*accordion-item[^"]*"\s*>\s*(\d{4})\s*</a>', listing)
    for index in range(1, len(years) - 1, 2):
        for row in re.findall(r"(?is)<tr[^>]*>(.*?)</tr>", years[index + 1]):
            link = re.search(r'(?is)href="([^"]+)"[^>]*>(.*?)</a>', row)
            when = re.search(r"(\d{1,2}) ([A-Za-z]+)", text(row))
            if not (link and when and when.group(2).lower() in MONTHS):
                continue
            label = text(link.group(2))
            name = re.match(r"(.+?) District\b", label)
            if not name:
                continue
            href = html.unescape(link.group(1))
            day = "%s-%02d-%02d" % (years[index], MONTHS.index(when.group(2).lower()) + 1, int(when.group(1)))
            framed = re.search(r"[?&]year=(\d{4})&target=([^&]+)", href)
            read = "%s/others/stateby/%s/%s.html" % (BLOB, framed.group(1), framed.group(2).lower()) if framed else SITE + href
            found.append((name.group(1), day, "supplementary" if "supplementary" in label.lower() else "by-election",
                          read, SITE + href))
    return found


def workbook_check(raw, year, held_on, contests, problems):
    """Hold the first preferences against the commission's workbook of every district by voting
    centre, which lists each candidate by place on the ballot paper."""
    address = WORKBOOKS.get(year)
    if not address:
        return
    if raw.get(address) is None:
        problems.append("the commission's workbook is gone (%s)" % address)
        return
    totals = {}
    rows = list(common.xlsx_sheets(raw.path(address)).values())[0]
    column = {name: at for at, name in enumerate(rows[0])}
    for row in rows[1:]:
        row = row + [""] * (len(rows[0]) - len(row))
        place = count(row[column["Ballot order"]])
        if row[column["Count type"]] == "First Preference" and place is not None and place < 990:
            district = totals.setdefault(row[column["Electorate"]], Counter())
            district[place] += count(row[column["Votes"]]) or 0
    for contest in contests:
        if contest["kind"] != "general" or contest["heldOn"] != held_on:
            continue  # the workbook is of polling day: no by-election, no supplementary election
        listed = totals.get(contest["electorate"])
        if listed is None:
            problems.append("%s: not in the commission's workbook" % contest["electorate"])
            continue
        there = [listed[place] for place in sorted(listed)]
        here = [candidate["votes"] for candidate in contest["candidates"]]
        if there != here:
            problems.append("%s: the workbook's first preferences are %s; the page's %s" % (contest["electorate"], there, here))


def summary_check(raw, year, contests, notes, problems):
    """Hold the members elected against the seats each party won in the commission's summary of
    the Lower House, which counts the independents as "other candidates"."""
    if int(year) > 2018:
        return
    index = summary_of(year)
    page = page_at(raw, index) or ""
    legend = legend_of(page)
    stated = Counter()
    for head, chunk in sections(page):
        if "lower house" in head and not stated:
            for row in common.table_rows(chunk):
                if len(row) == 4 and count(row[1]) is not None and count(row[3]) and row[0].lower() != "total":
                    label = legend.get(row[0], row[0])
                    stated[party_then(notes, label, year) if notes.knows(label) else "Independent"] += count(row[3])
    if sum(stated.values()) != 88:
        problems.append("the commission's summary of the Lower House could not be read (%s)" % index)
        return
    won = Counter(c["party"] for contest in contests if contest["kind"] in ("general", "supplementary")
                  for c in contest["candidates"] if c["elected"])
    for label in sorted(set(stated) | set(won)):
        if stated[label] != won[label]:
            problems.append("the commission's summary gives %s %d seats; the districts' pages elect %d" % (label, stated[label], won[label]))


def load(raw, year, notes):
    election, until = common.parliament("vic", year)
    today = datetime.date.today().isoformat()
    problems, remarks = [], []

    def within(on):
        return election["heldOn"] < on <= today and (until is None or on < until)

    later = [one for one in later_elections(raw) if within(one[1])]
    for vacancy in notes.vacancies.values():  # those the timeline does not go back to
        if vacancy.get("page") and within(vacancy["heldOn"]) and (vacancy["electorate"], vacancy["heldOn"]) not in [(e, d) for e, d, _, _, _ in later]:
            later.append((vacancy["electorate"], vacancy["heldOn"], "by-election", vacancy["page"], shown(vacancy["page"])))
    # Held, but no count the index can use has been found: the seed says so.
    unread = set(key for key, vacancy in notes.vacancies.items() if vacancy.get("unread"))
    later = [one for one in later if (one[0], one[1]) not in unread]
    late = {one["electorate"]: one["heldOn"] for one in notes.supplementary if within(one["heldOn"])}

    contests = []
    listed = districts(raw, year)
    for electorate, address, source in listed:
        if electorate in [e for e, _, kind, _, _ in later if kind == "supplementary"]:
            continue  # the general election there failed: its supplementary election is read below
        contests.append(contest_of(raw, electorate, address, source, late.get(electorate, election["heldOn"]),
                                   "supplementary" if electorate in late else "general", notes, problems, remarks))
    for electorate, day, kind, address, source in sorted(later, key=lambda one: (one[1], one[0])):
        contests.append(contest_of(raw, electorate, address, source, day, kind,
                                   notes, problems, remarks))
    contests = [contest for contest in contests if contest]
    for contest in contests:
        if contest["kind"] == "by-election" and not contest["cause"]:
            problems.append("%s %s: data/sources/vic.json does not say why the by-election was held" % (
                contest["electorate"], contest["heldOn"]))
    workbook_check(raw, year, election["heldOn"], contests, problems)
    summary_check(raw, year, contests, notes, problems)
    return election, contests, problems, remarks


def main(argv):
    wanted, raw = common.arguments(argv)
    notes = common.Notes("vic")
    with open(os.path.join(common.APP, "data", "sources", "vic.json"), encoding="utf-8") as handle:
        notes.supplementary = json.load(handle).get("supplementary", [])
    if wanted == ["all"]:
        wanted = [election["id"].split("-", 1)[1] for election in common.register("vic")]
    failed = 0
    for year in wanted:
        election, contests, problems, remarks = load(raw, year, notes)
        where, what = common.write("vic", election["id"], contests)
        print("%s: %d contests, %d candidates; %s %s" % (
            election["id"], len(contests), sum(len(c["candidates"]) for c in contests), where, what))
        for problem in problems:
            print("  " + problem)
        for remark in remarks:
            print("  note: " + remark)
        failed += bool(problems)
    if notes.unlisted:
        print("party names data/sources/vic.json does not list (kept as the commission wrote them):")
        for label in sorted(notes.unlisted):
            print("  " + label)
    print("%d requests made; the rest read from %s" % (raw.fetched, raw.directory))
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
