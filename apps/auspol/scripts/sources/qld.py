"""Queensland: the Legislative Assembly from the Electoral Commission of Queensland.

    python3 -I scripts/sources/qld.py 2017 --raw <directory>     # from the app directory
    python3 -I scripts/sources/qld.py all --raw <directory>      # every election the commission has

The commission has published its counts two ways, and an election is read from whichever holds it.

From 2020, the count files its results site loads (resultsdata.elections.qld.gov.au):

    /elections.json                                     the events: "state2020", "stretton2021"
    /<event>-electorates.json                           its districts, their rolls and candidates
    /<event>-primary-count-district-<district>.json     first preferences, formal and informal
    /<event>-preference-count-district-<district>.json  the count between the last two
    /<event>-declared_candidates.json                   who was declared elected
    /<event>-summary.json                               the seats declared for each party

From 2004 to 2017, the pages of its old tally room (results.ecq.qld.gov.au/elections), which
index.html lists: a folder to an election, state/State2017, and in it

    index.html                 the day it was held
    results/summary.html       the districts and their numbers, the seats declared for each party,
                               and the two candidates left after the distribution of preferences
    results/district<N>.html   one district: the roll, the candidates in ballot order, the totals
    results/booth<N>.html      its booths, and under them the distribution of preferences

A by-election the index does not list is read from the pages data/sources/qld.json points to
("page", its district page, and "count", its booth page): Brisbane Central 2007 on the same site,
and Gaven 2006 and Chatsworth and Redcliffe 2005 as the Internet Archive kept the commission's
pages. Their final two are where the distribution on the booth page ends.

Voting was optional preferential until 2015: a ballot paper that ran out of preferences left the
count, so the final two's shares are of the votes still in it, as the commission gives them.

The old pages give a party by its initials and its name in the summary's tables; a candidate with
no party beside the name is one of the commission's "Other Candidates", and is "Independent" here.
The seats a file gives each party are held against the commission's own summary of seats declared.
"""

import os
import re
import sys
from collections import Counter
from html.parser import HTMLParser

sys.dont_write_bytecode = True  # no __pycache__ beside the scripts
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import common  # noqa: E402

DATA = "https://resultsdata.elections.qld.gov.au"
SITE = "https://results.elections.qld.gov.au"
OLD = "https://results.ecq.qld.gov.au/elections"
MONTHS = ("january", "february", "march", "april", "may", "june", "july", "august", "september", "october",
          "november", "december")
TICK = "[tick.gif]"  # the old pages' mark for the candidate elected


# ---- the old tally room's pages ----

class Tables(HTMLParser):
    """The rows of every table in a page, each a list of its cells' text. The old pages nest a
    table in a cell to draw a bar, which common.table_rows cannot read: here a cell's text is its
    own and a nested table's rows are rows of their own. An image is "[its file name]"."""

    def __init__(self):
        super().__init__(convert_charrefs=True)
        self.rows, self.open_rows, self.open_cells = [], [], []

    def handle_starttag(self, tag, attrs):
        if tag == "tr":
            self.open_rows.append([])
        elif tag in ("td", "th"):
            self.open_cells.append([])
        elif tag == "img" and self.open_cells:
            self.open_cells[-1].append(" [%s] " % (dict(attrs).get("src") or "").rsplit("/", 1)[-1])
        elif tag == "br" and self.open_cells:
            self.open_cells[-1].append(" ")

    def handle_endtag(self, tag):
        if tag in ("td", "th") and self.open_cells:
            text = re.sub(r"\s+", " ", "".join(self.open_cells.pop()).replace("\xa0", " ")).strip()
            if self.open_rows:
                self.open_rows[-1].append(text)
        elif tag == "tr" and self.open_rows:
            self.rows.append(self.open_rows.pop())

    def handle_data(self, data):
        if self.open_cells:
            self.open_cells[-1].append(data)


def text_of(body):
    try:
        return body.decode("utf-8")
    except UnicodeDecodeError:
        return body.decode("cp1252", "replace")


def rows_of(body):
    reader = Tables()
    reader.feed(text_of(body))
    return reader.rows


def count(text):
    digits = text.replace(",", "").strip()
    return int(digits) if digits.isdigit() else None


def plain(cell):
    """A cell without the marks beside a name."""
    return re.sub(r"\s+", " ", re.sub(r"\[[^\]]*\]", " ", cell)).strip()


def day_of(text):
    """"25 November 2017" as 2017-11-25, or None."""
    found = re.search(r"(\d{1,2})\s+([A-Za-z]+)\s+(\d{4})", text or "")
    if not found or found.group(2).lower() not in MONTHS:
        return None
    return "%s-%02d-%02d" % (found.group(3), MONTHS.index(found.group(2).lower()) + 1, int(found.group(1)))


def old_events(raw):
    """[(what the index calls it, its folder's address)] for the state elections it lists:
    "2017 State General Election", "2016 Toowoomba South By-Election"."""
    page = text_of(raw.get(OLD + "/index.html"))
    return [(re.sub(r"\s+", " ", label).strip(), "%s/%s" % (OLD, folder)) for label, folder in re.findall(
        r"<td[^>]*>([^<]*(?:State General Election|By-Election))</td>\s*<td[^>]*>\s*<a href='(state/[^']+)/results/summary\.html'",
        page)]


def held_on(raw, folder):
    """The day a folder's own front page gives its election: "... By-Election : 16 July 2016"."""
    body = raw.get(folder + "/index.html")
    found = re.search(r"<title>[^<:]*:\s*([^<]+)</title>", text_of(body)) if body else None
    return day_of(found.group(1)) if found else None


def summary_page(raw, folder):
    """A folder's summary: {"numbers": {district: N}, "parties": {initials: name},
    "seats": {party name: seats declared}, "declared": {district: candidate},
    "pairs": {district: ([(candidate, votes, share, ticked)] * 2, exhausted)}}."""
    body = raw.get(folder + "/results/summary.html")
    found = {"numbers": {}, "parties": {}, "seats": {}, "declared": {}, "pairs": {}}
    for number, name in re.findall(r'href="district(\d+)\.html"[^>]*>\s*([^<]+?)\s*</a>', text_of(body)):
        found["numbers"][name] = int(number)
    section = ""
    for row in rows_of(body):
        if row[:2] == ["Party", "No. Seats"]:
            section = "seats"
        elif row[:2] == ["Party", "Abbr"]:
            section = "parties"
        elif row[:3] == ["No.", "District Name", "Elected Candidate"]:
            section = "declared"
        elif len(row) == 1 and row[0]:
            section = ""
        elif section == "seats" and len(row) == 2 and count(row[1]) is not None and not row[0].startswith("Total"):
            found["seats"][row[0]] = count(row[1])
        elif section == "parties" and len(row) >= 3 and row[1]:
            found["parties"][row[1]] = row[0]
        elif section == "declared" and len(row) == 4 and row[0].isdigit():
            found["declared"][row[1]] = row[2]
        elif len(row) == 12 and row[0].isdigit() and count(row[4]) is not None and count(row[9]) is not None:
            found["pairs"][plain(row[1])] = (
                [(plain(row[2]), count(row[4]), row[5], TICK in row[2]), (plain(row[7]), count(row[9]), row[10], TICK in row[7])],
                count(row[11]))
    return found


def district_page(body):
    """One district's page: {"roll", "formal", "informal", "total", "candidates": [{"listed",
    "code", "votes", "pct", "ticked"}] in ballot order}."""
    found = {"roll": None, "formal": None, "informal": None, "total": None, "candidates": []}
    listing = False
    for row in rows_of(body):
        if len(row) == 2 and row[0].startswith("Electors at Close of Roll"):
            found["roll"] = count(row[1])
        elif row[:3] == ["Candidate", "Party", "Votes"]:
            listing = True
        elif listing and len(row) == 5 and count(row[2]) is not None:
            found["candidates"].append({"listed": plain(row[0]), "code": row[1], "votes": count(row[2]), "pct": row[4],
                                        "ticked": TICK in row[0]})
        elif len(row) == 4 and row[1] in ("Total Formal Votes", "Total Informal", "Total Votes"):
            found[{"Total Formal Votes": "formal", "Total Informal": "informal", "Total Votes": "total"}[row[1]]] = count(row[2])
            listing = False
    return found


def booth_page(body):
    """What a district's booth page says of the whole district, each list in ballot order:
    {"listed": the candidates as its columns head them (name, then initials),
     "first": [(votes, share)] the first preferences its distribution starts from,
     "formal", "informal",
     "last": [(votes, share) or None] where the distribution ends, "exhausted", "ticked": [bool]}
    or None where the page has no distribution of preferences."""
    heads, first, last, totals = None, None, None, None
    for row in rows_of(body):
        if row and row[0] == "Preference Distribution":
            heads = row[1:-3]
        elif row and row[0] == "Total First Preference Votes":
            totals = row
        elif heads and row and row[0] == "First Preference Votes":
            first = row
        elif heads and row and row[0] == "District Total":
            last = row
    if not heads or not first or not last or not totals:
        return None
    size = len(heads)
    cells = lambda row: [(count(row[1 + 2 * i]), row[2 + 2 * i]) for i in range(size)]
    return {"listed": [plain(head) for head in heads], "ticked": [TICK in head for head in heads],
            "first": cells(first), "formal": count(totals[1 + 2 * size]), "informal": count(totals[2 + 2 * size]),
            "last": [one if one[0] is not None else None for one in cells(last)], "exhausted": count(last[2 + 2 * size])}


def old_contest(district, pair, exhausted, declared, parties, electorate, on, kind, source, notes, problems, booth=None):
    """A district page as a contest. `pair` is [(candidate as listed, votes, share, ticked)] for
    the last two, `declared` the candidate the summary declares elected, where it does; `booth`,
    the booth page read, where the final two are its distribution's."""
    where = "%s %s" % (electorate, on)
    listed = district["candidates"]
    formal, informal = district["formal"], district["informal"]
    ticked = [one["ticked"] for one in listed]
    if booth:
        if len(booth["listed"]) != len(listed) or any(
                not head.startswith(one["listed"]) for head, one in zip(booth["listed"], listed)):
            problems.append("%s: the booth page's candidates are not the district page's" % where)
            booth = None
        else:
            remaining = sum(one[0] for one in booth["last"] if one)
            if remaining + booth["exhausted"] != booth["formal"]:
                problems.append("%s: the distribution ends with %d votes and %d exhausted, of %d formal" % (
                    where, remaining, booth["exhausted"], booth["formal"]))
            if booth["formal"] != formal or [one[0] for one in booth["first"]] != [one["votes"] for one in listed]:
                # The district page is an earlier count than the one distributed (an Archive copy
                # made before the count ended): the first preferences are the booth page's.
                listed = [dict(one, votes=votes, pct=pct) for one, (votes, pct) in zip(listed, booth["first"])]
                formal, informal = booth["formal"], booth["informal"]
            pair = [(one["listed"], last[0], last[1], False) for one, last in zip(listed, booth["last"]) if last]
            exhausted = booth["exhausted"]
            ticked = [a or b for a, b in zip(ticked, booth["ticked"])]
    if pair and len(pair) == 2:
        if pair[0][1] + pair[1][1] + (exhausted or 0) != formal:
            problems.append("%s: the last two have %d votes and %d were exhausted, of %d formal" % (
                where, pair[0][1] + pair[1][1], exhausted or 0, formal))
    else:
        pair = []
    final = {name: (votes, pct) for name, votes, pct, _ in pair}
    if sum(ticked) != 1 and declared:
        ticked = [one["listed"] == declared for one in listed]
    if sum(ticked) != 1 and pair:
        ticked = [one["listed"] == max(pair, key=lambda p: p[1])[0] for one in listed]
    if sum(ticked) != 1:
        problems.append("%s: the commission's pages mark %d candidates elected" % (where, sum(ticked)))
    elected = [one["listed"] for one, won in zip(listed, ticked) if won]
    for name in [declared] + [name for name, _, _, won in pair if won]:
        if name and name not in elected:
            problems.append("%s: the summary has %s elected; the district page marks %s" % (
                where, name, ", ".join(elected) or "nobody"))
    standing = []
    for one, won in zip(listed, ticked):
        counted = final.get(one["listed"])
        made = common.candidate(notes.person(one["listed"]), notes.party(parties.get(one["code"], one["code"])),
                                one["votes"], formal, elected=won,
                                final_votes=counted[0] if counted else None, final_pct=counted[1] if counted else "")
        made["pct"] = one["pct"] or made["pct"]
        standing.append(made)
    if pair and sum(1 for one in standing if one["finalVotes"] is not None) != 2:
        problems.append("%s: could not place %s among the candidates" % (where, [p[0] for p in pair]))
    if district["total"] is not None and district["formal"] == formal and formal + informal != district["total"]:
        problems.append("%s: formal and informal do not add to the total votes" % where)
    return {
        "electorate": electorate, "heldOn": on, "kind": kind, "cause": "", "replaces": "", "seats": 1,
        "enrolled": district["roll"], "formal": formal, "informal": informal,
        "turnout": formal + informal if None not in (formal, informal) else None, "quota": None,
        "outcome": "", "swing": "", "finalCount": "tcp" if pair else "", "source": source, "candidates": standing}


def old_tally(raw, folder, on, kind, notes, problems):
    """Every district of one folder of the old tally room, in the commission's order."""
    summary = summary_page(raw, folder)
    contests = []
    for electorate, number in sorted(summary["numbers"].items(), key=lambda item: item[1]):
        source = "%s/results/district%d.html" % (folder, number)
        body = raw.get(source)
        district = district_page(body) if body else None
        if not district or not district["candidates"] or district["formal"] is None:
            problems.append("%s %s: the commission has no results (%s)" % (electorate, on, source))
            continue
        pair, exhausted = summary["pairs"].get(electorate, (None, None))
        booth = None
        if not pair:  # the summary has no final two for it: they are where its distribution ends
            body = raw.get("%s/results/booth%d.html" % (folder, number))
            booth = booth_page(body) if body else None
        contests.append(old_contest(district, pair, exhausted, summary["declared"].get(electorate), summary["parties"],
                                    electorate, on, kind, source, notes, problems, booth))
    return contests, summary


# ---- the count files, from 2020 ----

def state_events(raw):
    return [e for e in raw.json(DATA + "/elections.json")["elections"] if e["electionType"].startswith("State")]


def percent(text):
    return (text or "").strip().rstrip("%")


def counted(raw, event, kind, notes, problems):
    """Every district of one event of the count files, in the commission's order."""
    stub, on = event["stub"], event["electionDay"]
    declared = {}
    for row in (raw.json("%s/%s-declared_candidates.json" % (DATA, stub)) or {}).get("declaredCandidates") or []:
        declared[row["electorateStub"]] = row["declaredCandidateBallotOrder"]
    contests = []
    for district in raw.json("%s/%s" % (DATA, event["electorates"]))["electorates"]:
        if district["contestType"] != "State":
            continue
        electorate = district["electorateName"]
        where = "%s %s" % (electorate, on)
        first = raw.json("%s/%s-primary-count-district-%s.json" % (DATA, stub, district["stub"]))
        if not first or not first.get("candidates"):
            problems.append("%s: the commission has no results" % where)
            continue
        last = raw.json("%s/%s-preference-count-district-%s.json" % (DATA, stub, district["stub"])) or {}
        pair = {row["ballotOrderNumber"]: (row["count"], percent(row["percentage"])) for row in last.get("candidates") or []}
        if len(pair) != 2:
            pair = {}
        elif last.get("totalPrimary") != first["formalVotes"]:
            problems.append("%s: the count between the last two started from %s votes; the formal vote is %d" % (
                where, last.get("totalPrimary"), first["formalVotes"]))
        winner = declared.get(district["stub"])
        if winner is None:
            problems.append("%s: the commission declares nobody elected" % where)
            if pair:
                winner = max(pair, key=lambda order: pair[order][0])
        formal, informal = first["formalVotes"], first["informalVotes"]
        standing = []
        for row in sorted(first["candidates"], key=lambda row: row["ballotOrderNumber"]):
            final = pair.get(row["ballotOrderNumber"])
            made = common.candidate(notes.person(row["ballotName"]), notes.party(row["party"] or row["partyCode"] or ""),
                                    row["count"], formal, elected=row["ballotOrderNumber"] == winner,
                                    final_votes=final[0] if final else None, final_pct=final[1] if final else "")
            made["pct"] = percent(row["percentage"]) or made["pct"]
            standing.append(made)
        if formal + informal != first["totalVotes"]:
            problems.append("%s: formal and informal do not add to the total votes" % where)
        contests.append({
            "electorate": electorate, "heldOn": on, "kind": kind, "cause": "", "replaces": "", "seats": 1,
            "enrolled": district["enrolment"] or None, "formal": formal, "informal": informal, "turnout": formal + informal,
            "quota": None, "outcome": "", "swing": "", "finalCount": "tcp" if pair else "",
            "source": "%s/%s/%s" % (SITE, stub, district["stub"]), "candidates": standing})
    return contests


# ---- an election, and the by-elections of its parliament ----

def seats_check(contests, declared, notes, problems, what):
    """Hold the members a file elects for each party against the commission's seats declared."""
    ours = Counter(c["party"] for contest in contests for c in contest["candidates"] if c["elected"])
    theirs = Counter()
    for name, seats in declared.items():
        theirs[notes.party(name)] += seats
    if not theirs:
        problems.append("%s: the commission gives no summary of seats declared to hold the result against" % what)
    elif +ours != +theirs:
        problems.append("%s: the commission declares %s; these contests elect %s" % (
            what, ", ".join("%s %d" % item for item in sorted(theirs.items())),
            ", ".join("%s %d" % item for item in sorted(ours.items()))))


def general(raw, election, notes, problems):
    """The general election itself, from whichever of the two the commission holds it in."""
    year = election["id"].split("-", 1)[1]
    for event in state_events(raw):
        if event["electionType"] == "State General" and event["electionDay"] == election["heldOn"]:
            contests = counted(raw, event, "general", notes, problems)
            summary = raw.json("%s/%s-summary.json" % (DATA, event["stub"])) or {}
            seats_check(contests, {row["candidatePartyName"]: row["count"] for row in summary.get("declarations") or []},
                        notes, problems, election["id"])
            return contests
    for label, folder in old_events(raw):
        if label == "%s State General Election" % year:
            on = held_on(raw, folder)
            if on != election["heldOn"]:
                problems.append("the commission dates the election %s; the register has %s" % (on, election["heldOn"]))
            contests, summary = old_tally(raw, folder, election["heldOn"], "general", notes, problems)
            seats_check(contests, summary["seats"], notes, problems, election["id"])
            return contests
    sys.exit("the commission publishes no count of a general election on %s" % election["heldOn"])


def by_elections(raw, election, until, notes, problems):
    """The by-elections of a parliament: those the commission's two lists hold between its general
    election and the next, and those data/sources/qld.json points to."""
    def within(on):
        return on is not None and election["heldOn"] < on and (until is None or on < until)

    contests = []
    for event in state_events(raw):
        if event["electionType"] == "State By-election" and within(event["electionDay"]):
            contests += counted(raw, event, "by-election", notes, problems)
    for label, folder in old_events(raw):
        if label.endswith("By-Election"):
            on = held_on(raw, folder)
            if on is None:
                problems.append("%s: its page does not say when it was held" % label)
            elif within(on):
                contests += old_tally(raw, folder, on, "by-election", notes, problems)[0]
    for vacancy in notes.vacancies.values():
        if vacancy.get("page") and within(vacancy["heldOn"]):
            where = "%s %s" % (vacancy["electorate"], vacancy["heldOn"])
            body, tally = raw.get(vacancy["page"]), raw.get(vacancy["count"])
            district, booth = (district_page(body) if body else None), (booth_page(tally) if tally else None)
            if not district or not district["candidates"] or not booth:
                problems.append("%s: the commission's pages are gone (%s)" % (where, vacancy["page"]))
                continue
            contest = old_contest(district, None, None, None, {}, vacancy["electorate"], vacancy["heldOn"],
                                  "by-election", vacancy["page"], notes, problems, booth)
            if contest["formal"] != district["formal"]:  # the figures are the booth page's: see old_contest
                contest["source"] = vacancy["count"]
            contests.append(contest)
    return contests


def years(raw):
    """The elections of the register that the commission holds a count of, the latest first."""
    held = set(e["electionDay"][:4] for e in state_events(raw) if e["electionType"] == "State General")
    held |= set(label[:4] for label, _ in old_events(raw) if label.endswith("State General Election"))
    return [e["id"].split("-", 1)[1] for e in common.register("qld") if e["id"].split("-", 1)[1] in held]


def load(raw, year, notes):
    election, until = common.parliament("qld", year)
    problems = []
    contests = general(raw, election, notes, problems)
    contests += by_elections(raw, election, until, notes, problems)
    common.seat_vacancies(contests, notes)  # why each by-election was held, and whose seat it filled
    return election, contests, problems


def main(argv):
    wanted, raw = common.arguments(argv)
    notes = common.Notes("qld")
    if wanted == ["all"]:
        wanted = years(raw)
    failed = 0
    for year in wanted:
        election, contests, problems = load(raw, year, notes)
        where, what = common.write("qld", election["id"], contests)
        print("%s: %d contests, %d candidates; %s %s" % (
            election["id"], len(contests), sum(len(c["candidates"]) for c in contests), where, what))
        for problem in problems:
            print("  " + problem)
        failed += bool(problems)
    if notes.unlisted:
        print("party names data/sources/qld.json does not list (kept as the commission wrote them):")
        for label in sorted(notes.unlisted):
            print("  " + label)
    print("%d requests made; the rest read from %s" % (raw.fetched, raw.directory))
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
