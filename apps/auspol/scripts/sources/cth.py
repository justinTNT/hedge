"""The Commonwealth: the House of Representatives from the Australian Electoral Commission.

    python3 -I scripts/sources/cth.py 2022 --raw <directory>     # from the app directory
    python3 -I scripts/sources/cth.py all --raw <directory>      # every election it can read

A general election from 2004 is read from the downloads of the AEC's tally room for it, an event
of its own (results.aec.gov.au/<event>/Website/Downloads/<name>-<event>.csv):

    HouseFirstPrefsByCandidateByVoteTypeDownload   every candidate in ballot order, with party,
                                                   first preferences and swing; the informal vote
    HouseTcpByCandidateByVoteTypeDownload          the count between the last two, and its swing
    HouseTurnoutByDivisionDownload                 the roll and the turnout
    HouseMembersElectedDownload                    who was elected
    HouseSeatsWhichChangedHandsDownload            the seats that changed hands, and from whom

The tally rooms are offline: every address of results.aec.gov.au answers with a redirect to
www.aec.gov.au. So each file is the Internet Archive's copy of it, the last one it took that is
the file and not an error (web.archive.org/web/<timestamp>id_/<address>), found through the
Archive's index of the event. "source" stays the AEC's own page for the division.

An election before 2004 (2001, 1998, 1996 and 1993) is read from the election statistics the AEC
issued on CD-ROM and keeps as a ZIP on www.aec.gov.au: see from_statistics. "source" is then the
ZIP. Where the election was put off in a division (Newcastle in 1998, Dickson in 1993) its contest
is the supplementary election, on the day the AEC's page of them gives: see supplementary.

A by-election from 2008 has a tally room of its own, whose event data/sources/cth.json gives with
why it was held. The Archive kept its pages and not its downloads, so it is read from the page for
the division (HouseDivisionPage-<event>-<division>.htm, or HouseDivisionFirstPrefs- before 2017).
An earlier one is read from the AEC's own page for it, where that page has a count between the
last two or a winner with more than half the first preferences.

A share of the vote is worked out here from the votes where the source prints none (the tally
room's downloads); the swings are the AEC's. Whether a seat was held or gained at a general
election is the AEC's list of seats that changed hands: the party it names as holding the seat
before is the one that notionally held it on the new boundaries. At a by-election it is the
winner's party against that of the member replaced.
"""

import csv
import gzip
import json
import os
import re
import sys
import urllib.error
import zipfile

sys.dont_write_bytecode = True  # no __pycache__ beside the scripts
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import common  # noqa: E402

ROOM = "https://results.aec.gov.au"
INDEX = "http://web.archive.org/cdx/search/cdx?url=%s&filter=statuscode:200&fl=timestamp,original,length"
COPY = "https://web.archive.org/web/%sid_/%s"

# The tally room of each general election: its event, the directory its pages are in, and the
# page it has for a division.
EVENTS = {
    "2025": (31496, "Website", "HouseDivisionPage"),
    "2022": (27966, "Website", "HouseDivisionPage"),
    "2019": (24310, "Website", "HouseDivisionPage"),
    "2016": (20499, "Website", "HouseDivisionPage"),
    "2013": (17496, "Website", "HouseDivisionFirstPrefs"),
    "2010": (15508, "Website", "HouseDivisionFirstPrefs"),
    "2007": (13745, "Website", "HouseDivisionFirstPrefs"),
    "2004": (12246, "results", "HouseDivisionFirstPrefs"),
}

# The election statistics the AEC issued on CD-ROM, which it keeps as a ZIP.
# A division the statistics spell otherwise than the tally rooms do, as the tally rooms have it.
SPELT = {"Kingsford-Smith": "Kingsford Smith"}

FILES = "https://www.aec.gov.au/About_AEC/Publications/statistics/files/"
STATISTICS = {  # the ZIP, the directory of its import files, its table of seats which changed hands
    "2001": (FILES + "aec-2001-election-statistics.zip", "data/import/", "data/national/national_txt/Change01.txt"),
    "1998": (FILES + "aec-1993-1996-1998-election-statistics.zip", "data/import/tables98/", "data/repsres/tables98/text/CHANGE98.TXT"),
    "1996": (FILES + "aec-1993-1996-1998-election-statistics.zip", "data/import/tables96/", "data/repsres/tables96/text/change96.txt"),
    "1993": (FILES + "aec-1993-1996-1998-election-statistics.zip", "data/import/tables93/", "data/repsres/tables93/text/CHANGE93.TXT"),
}


LATER = "https://www.aec.gov.au/Elections/supplementary_by_elections/"
MONTHS = ("january", "february", "march", "april", "may", "june", "july", "august", "september", "october", "november", "december")


def supplementary(raw, held_on):
    """{division: the day of its supplementary election} for the general election of one day: the
    divisions where it was put off, a candidate having died. From the AEC's page of by-elections
    and supplementary elections, whose table of them gives, under "Dickson 1993 election", the
    election day as first set and as held."""
    def day(text):
        date, month, year = text.split()
        return "%s-%02d-%02d" % (year, MONTHS.index(month.lower()) + 1, int(date))

    body = raw.get(LATER)
    if body is None:
        sys.exit("the AEC no longer has %s" % LATER)
    found, division = {}, None
    for cells in common.table_rows(body.decode("utf-8", "replace")):
        named = re.fullmatch(r"(.+?) \d{4} election", cells[0]) if len(cells) == 1 else None
        if named:
            division = named.group(1)
        elif division and len(cells) == 3 and cells[0] == "Election day":
            if day(cells[1]) == held_on and day(cells[2]) != held_on:
                found[division] = day(cells[2])
            division = None
    return found


def captures(raw, scope):
    """{file name, in lower case: [(timestamp, address)]}: the Archive's good copies of the
    addresses under one of the tally room's, the earliest first."""
    address = INDEX % scope
    body = raw.get(address) or b""
    found = {}
    lines = body.decode("utf-8", "replace").splitlines()
    for line in lines:
        match = re.fullmatch(r"(\d{14}) (\S+) \d+", line.strip())
        if match:
            name = match.group(2).split("?")[0].rstrip("/").rsplit("/", 1)[-1].lower()
            found.setdefault(name, []).append((match.group(1), match.group(2)))
    if lines and not found:  # the index was down, and said so in a page of its own
        os.remove(raw.path(address))
        sys.exit("the Internet Archive's index did not answer for %s; try again" % scope)
    for copies in found.values():
        copies.sort()
    return found


class Room:
    """One event's tally room, as the Internet Archive kept it."""

    def __init__(self, raw, event, site="Website", scope=None):
        self.raw, self.event, self.site = raw, event, site
        self.copies = captures(raw, scope or "results.aec.gov.au/%d/%s/Downloads/House*" % (event, site))

    def has(self, name):
        return name.lower() in self.copies

    def get(self, name, good):
        """The last copy of a file that `good` says is the file, as text, or None."""
        for stamp, address in reversed(self.copies.get(name.lower(), [])[-4:]):
            body = self.raw.get(COPY % (stamp, address))
            if body is None:
                continue
            if body[:2] == b"\x1f\x8b":  # the Archive hands a page back as the AEC's server sent it
                body = gzip.decompress(body)
            try:
                text = body.decode("utf-8-sig")
            except UnicodeDecodeError:
                text = body.decode("cp1252")
            if good(text):
                return text
        return None

    def download(self, kind, problems, needed=True):
        """A download's rows, each a dictionary by column."""
        name = "%sDownload-%d.csv" % (kind, self.event)
        text = self.get(name, lambda text: str(self.event) in text.split("\n", 1)[0] and "DivisionN" in text[:600])
        if text is None:
            if needed:
                problems.append("the Internet Archive has no copy of %s" % name)
            return []
        lines = text.splitlines()
        phase = re.search(r"Phase:(\w+)", lines[0])
        if phase and phase.group(1) != "FinalResults":
            problems.append("%s is not the final results (%s)" % (name, phase.group(1)))
        return list(csv.DictReader(lines[1:]))

    def page(self, name, good):
        return self.get(name, good)


def count(text):
    return int(str(text).replace(",", "").replace(" ", "").strip())


def signed(text):
    """A swing as it is shown: "+3.59"."""
    text = str(text or "").strip()
    return "%+.2f" % float(text) if text else ""


def by_division(rows):
    """{division id: its rows}, in the file's order."""
    found = {}
    for row in rows:
        found.setdefault(row.get("DivisionID") or row.get("DivisionId"), []).append(row)
    return found


def contest_of(division, first, pair, held_on, kind, source, notes, problems,
               enrolled=None, turnout=None, elected=None, previous=None, exhausted=0):
    """One division's contest. `first` is its rows of first preferences (a row for the informal
    vote among them), `pair` its two rows of the count between the last two, `elected` the id of
    the candidate the AEC lists as elected where it lists one, `previous` the party the AEC says
    held the seat where it changed hands, `exhausted` the votes the AEC set aside on the way to
    the last two (until 1998 a ballot paper whose later preferences could not be followed)."""
    where = "%s %s" % (division, held_on)
    informal = None
    standing = []
    for row in first:
        if row["Surname"].strip().lower() == "informal":
            informal = count(row["TotalVotes"])
        else:
            standing.append(row)
    formal = sum(count(row["TotalVotes"]) for row in standing)
    final = {row["CandidateID"]: row for row in pair}
    if pair and len(final) != 2:
        problems.append("%s: %d candidates in the count between the last two" % (where, len(final)))
        final = {}
    whole = sum(count(row["TotalVotes"]) for row in final.values())
    if final and whole + exhausted != formal:
        problems.append("%s: the count between the last two is of %d votes and %d exhausted, the formal vote is %d" % (
            where, whole, exhausted, formal))
    flagged = [row["CandidateID"] for row in standing if row.get("Elected") == "Y"]
    if elected is None:
        elected = flagged[0] if len(flagged) == 1 else None
    elif flagged and flagged != [elected]:
        problems.append("%s: the first preferences mark another candidate elected than the list of members" % where)
    if elected is None:
        problems.append("%s: the AEC does not say who was elected" % where)

    candidates = []
    swing = party = ""
    for row in standing:
        counted = final.get(row["CandidateID"])
        label = notes.party(row["PartyNm"] or row["PartyAb"])
        one = common.candidate(
            notes.person("%s, %s" % (row["Surname"].strip(), row["GivenNm"].strip())), label, count(row["TotalVotes"]), formal,
            elected=row["CandidateID"] == elected,
            final_votes=count(counted["TotalVotes"]) if counted else None,
            final_pct=common.share(count(counted["TotalVotes"]), whole) if counted else "")
        one["swing"] = signed(row.get("Swing"))
        # Where the source prints a share, that is the one kept: it can differ from the one worked
        # out here in the last place, by how the AEC rounds, and by no more.
        for key, theirs in (("pct", row.get("Share")), ("finalPct", counted.get("Share") if counted else None)):
            if theirs not in (None, ""):
                if abs(float(theirs) - float(one[key])) > 0.0101:
                    problems.append("%s: %s has %s%% worked out, the AEC prints %s" % (where, one["name"], one[key], theirs))
                one[key] = "%.2f" % float(theirs)
        if one["elected"]:
            party = label
            swing = signed(counted.get("Swing")) if counted else ""
        candidates.append(one)

    cause, replaces = notes.vacancy(division, held_on) if kind == "by-election" else ("", "")
    if kind != "by-election":
        outcome = "%s gain from %s" % (party, notes.party(previous)) if previous else "%s hold" % party
    else:
        outcome = ""  # said of a by-election once the member it replaces is known (see by_elections)
    if None not in (informal, turnout) and formal + informal != turnout:
        problems.append("%s: %d formal and %d informal votes, but a turnout of %d" % (where, formal, informal, turnout))
    return {
        "electorate": division, "heldOn": held_on, "kind": kind, "cause": cause, "replaces": replaces, "seats": 1,
        "enrolled": enrolled, "formal": formal, "informal": informal,
        "turnout": turnout if turnout is not None else formal + informal if informal is not None else None,
        "quota": None, "outcome": outcome, "swing": swing, "finalCount": "tcp" if final else "", "source": source,
        "candidates": candidates}


def from_downloads(room, held_on, kind, page, notes, problems):
    """The contests of one event, from its downloads: every division of a general election, the
    one of a by-election."""
    first = by_division(room.download("HouseFirstPrefsByCandidateByVoteType", problems))
    pairs = by_division(room.download("HouseTcpByCandidateByVoteType", problems))
    rolls = {row["DivisionID"]: row for row in room.download("HouseTurnoutByDivision", problems)}
    members = {row["DivisionID"]: row["CandidateID"]
               for row in room.download("HouseMembersElected", problems, needed=kind == "general")}
    changed = {row["DivisionID"]: row["PreviousPartyNm"] or row["PreviousPartyAb"]
               for row in room.download("HouseSeatsWhichChangedHands", problems, needed=kind == "general")}
    contests = []
    for division, rows in first.items():
        roll = rolls.get(division)
        if roll is None:
            problems.append("%s: no roll or turnout" % rows[0]["DivisionNm"])
        contests.append(contest_of(
            rows[0]["DivisionNm"].strip(), rows, pairs.get(division, []), held_on, kind,
            "%s/%d/%s/%s-%d-%s.htm" % (ROOM, room.event, room.site, page, room.event, division), notes, problems,
            enrolled=count(roll["Enrolment"]) if roll else None, turnout=count(roll["Turnout"]) if roll else None,
            elected=members.get(division), previous=changed.get(division)))
    return contests


def by_election(raw, division, held_on, vacancy, number, codes, notes, problems):
    """One by-election's contests as its source gives them (one, when all is well), or None
    where there is nothing to read it from."""
    where = "%s %s" % (division, held_on)
    event = vacancy.get("event")
    if vacancy.get("page"):  # a page of the AEC's own
        body = raw.get(vacancy["page"])
        if body is None:
            problems.append("%s: the AEC no longer has %s" % (where, vacancy["page"]))
            return None
        found = from_pages(body.decode("utf-8", "replace"), division, held_on, vacancy["page"], codes, notes, problems)
    elif not event or number is None:
        problems.append("%s: data/sources/cth.json gives no tally room event for it, or it was not a division" % where)
        return None
    else:
        room = Room(raw, event, scope="results.aec.gov.au/%d/*" % event)
        if room.has("HouseFirstPrefsByCandidateByVoteTypeDownload-%d.csv" % event):
            found = from_downloads(room, held_on, "by-election", "HouseDivisionPage", notes, problems)
        else:
            names = ["%s-%d-%s.htm" % (page, event, number) for page in ("HouseDivisionPage", "HouseDivisionFirstPrefs")]
            name = names[0] if room.has(names[0]) else names[1]
            page = room.get(name, lambda page: "Informal" in page or "INFORMAL" in page)
            if page is None:
                problems.append("%s: the Internet Archive has no copy of %s" % (where, name))
                return None
            if name == names[0] and "These results are final" not in page:
                problems.append("%s: the page does not say its results are final" % where)
            found = from_pages(page, division, held_on, "%s/%d/Website/%s" % (ROOM, event, name), codes, notes, problems)
    return found


def by_elections(raw, election, until, general, codes, notes, problems):
    """The by-elections of a parliament: those data/sources/cth.json lists between its general
    election and the next."""
    contests = []
    sitting = {contest["electorate"]: [c for c in contest["candidates"] if c["elected"]] for contest in general}
    numbers = {contest["electorate"]: contest["source"].rsplit("-", 1)[-1].split(".")[0] for contest in general}
    for (division, held_on), vacancy in sorted(notes.vacancies.items(), key=lambda item: item[0][1]):
        if not election["heldOn"] < held_on or (until is not None and held_on >= until):
            continue
        if vacancy.get("unread"):
            continue  # held, but the AEC publishes no count the index can use: the seed says so
        where = "%s %s" % (division, held_on)
        try:
            found = by_election(raw, division, held_on, vacancy, numbers.get(division), codes, notes, problems)
        except (urllib.error.URLError, ConnectionError, TimeoutError) as error:
            # The Archive drops a caller now and then. The by-election is left out, and said to be.
            problems.append("%s: not read, the request failed (%s); run again" % (where, error))
            continue
        if found is None:
            continue
        if len(found) != 1 or found[0]["electorate"] != division:
            problems.append("%s: what was read is of %s" % (where, ", ".join(c["electorate"] for c in found) or "nothing"))
            continue
        contest = found[0]
        # What it did to the seat: its winner's party against the party of the member replaced.
        # A member returned to a seat they had vacated has held it, whatever their party is now called.
        won = [c for c in contest["candidates"] if c["elected"]]
        member = sitting.get(division, [])
        if won and member:
            if won[0]["party"] == member[0]["party"] or won[0]["name"] == member[0]["name"]:
                contest["outcome"] = "%s hold" % won[0]["party"]
            else:
                contest["outcome"] = "%s gain from %s" % (won[0]["party"], member[0]["party"])
            sitting[division] = won
        contests.append(contest)
    return contests


def page_rows(text, where, problems):
    """(first preferences, the count between the last two, the roll, the turnout) from a page of
    results for one division, the rows in the shape a download gives them. The tally room's pages
    and the AEC's own page for an older by-election have the same two tables: candidates with
    their party, votes, share (and swing, and "Elected" or a # against the winner), then the
    formal, informal and total votes; and the last two candidates, headed "This election" or as
    the first table is. The oldest pages have no column for the party: it follows the name,
    "Mark Latham (ALP)"."""
    tables, into, heads, turnout, informal = [], None, [], None, None
    for cells in common.table_rows(text):
        low = [cell.lower() for cell in cells]
        if low[:1] in (["candidate"], ["candidates"]) and "votes" in low:
            heads = low
            last = any(cell.startswith("this election") for cell in low)
            into = [] if "%" in low or last else None
            if into is not None:
                tables.append((last, into))
            continue
        if into is None or not cells or not cells[0].strip(". \u2026"):
            continue  # a party that stood last time and not this has a line of dots for a name
        label = cells[0].strip().lower()
        if label in ("formal", "informal", "total"):
            votes = [cell for cell in cells[1:] if re.fullmatch(r"\d[\d, ]*", cell)]
            if label == "total" and votes and turnout is None:
                turnout = votes[0]
            elif label == "informal" and votes and informal is None:
                informal = votes[0]
            continue
        if len(cells) != len(heads):
            into = None
            continue
        listed = cells[0].lstrip("# ")
        name = re.sub(r"\s*\([^)]*\)$", "", listed)  # "ORGAN, Michael (GRN)" in the last two
        surname, _, given = name.partition(",")
        share = cells[heads.index("%")] if "%" in heads else [c for c, h in zip(cells, heads) if h.startswith("this election")][0]
        status = cells[heads.index("status")] if "status" in heads else ""
        into.append({
            "CandidateID": name, "Surname": surname.strip(), "GivenNm": given.strip(),
            "PartyNm": cells[heads.index("party")] if "party" in heads else listed[len(name):].strip(" ()"), "PartyAb": "",
            "TotalVotes": cells[heads.index("votes")], "Share": share.rstrip("%"),
            "Swing": cells[heads.index("swing (%)")] if "swing (%)" in heads else "",
            "Elected": "Y" if status == "Elected" or cells[0].startswith("#") else "N"})
    first = ([rows for last, rows in tables if not last and rows] or [[]])[0]
    names = [row["CandidateID"] for row in first]
    pair = ([rows for _, rows in tables if rows is not first and len(rows) == 2
             and all(row["CandidateID"] in names for row in rows)] or [[]])[0]
    if informal is not None:
        first = first + [{"CandidateID": "", "Surname": "Informal", "GivenNm": "", "TotalVotes": informal}]
    enrolled = re.search(r"Enrolment:\s*(?:<[^>]+>\s*)*(\d[\d,]*)", text)
    return first, pair, count(enrolled.group(1)) if enrolled else None, count(turnout) if turnout is not None else None


def from_pages(text, division, held_on, source, codes, notes, problems):
    """A by-election from a page of its results: the Archive kept the pages of a by-election's
    tally room and not its downloads, and a by-election before 2008 has only a page of the AEC's."""
    where = "%s %s" % (division, held_on)
    first, pair, enrolled, turnout = page_rows(text, where, problems)
    for row in first:
        if row.get("PartyNm") in codes:  # an older page names a party by the AEC's code for it
            row["PartyNm"] = codes[row["PartyNm"]]
    if not [row for row in first if row["Surname"] != "Informal"]:
        problems.append("%s: no table of first preferences on %s" % (where, source))
        return []
    elected = None
    if not any(row.get("Elected") == "Y" for row in first):
        # Some pages mark nobody elected: it is whoever has the more votes of the last two, or
        # where the page stops at the first preferences, whoever has more than half of them.
        standing = [row for row in first if row["Surname"] != "Informal"]
        formal = sum(count(row["TotalVotes"]) for row in standing)
        if len(pair) == 2:
            elected = max(pair, key=lambda row: count(row["TotalVotes"]))["CandidateID"]
        else:
            elected = ([row["CandidateID"] for row in standing if 2 * count(row["TotalVotes"]) > formal] or [None])[0]
    return [contest_of(division, first, pair, held_on, "by-election", source, notes, problems,
                       enrolled=enrolled, turnout=turnout, elected=elected)]


def from_statistics(raw, address, imports, change, codes, held_on, late, notes, problems):
    """An election from the AEC's election statistics, the CD-ROM it issued after the election and
    keeps as a ZIP (one for 2001, one for 1993, 1996 and 1998). Its import files are

        divs.txt      each division's roll, formal and informal vote and turnout
        hcands.txt    every candidate in ballot order, with party code, first preferences, share
                      and swing; a # against the member elected
        hppdop.txt    the distribution of preferences by polling place: its DIVISION SUMMARY
                      lines at the last count are the count between the last two

    and it has a table of the seats which changed hands, by the party of the member before.
    A party is named by the AEC's code for it, which data/sources/cth.json lists with the party's
    other spellings; `codes` is the few that meant another party that year ("codes" there).
    `late` is the divisions polled on a later day ({division: the day}): the statistics give such
    a division the figures of its supplementary election."""
    if raw.get(address) is None:
        sys.exit("the AEC no longer has %s" % address)

    with zipfile.ZipFile(raw.path(address)) as book:
        members = {name.lower(): name for name in book.namelist()}

        def rows(member):
            lines = book.read(members[(imports + member).lower()]).decode("cp1252").splitlines()
            heads = lines[0].split(";")
            return [dict(zip(heads, line.split(";"))) for line in lines[1:] if line.strip()]

        divisions = rows("divs.txt")
        standing = {}
        for row in rows("hcands.txt"):
            if row["Candidate"].strip():  # a line without a name is a party that did not stand again
                standing.setdefault(row["Division"], []).append(row)
        counts = {}
        with book.open(members[(imports + "hppdop.txt").lower()]) as handle:
            heads = handle.readline().decode("cp1252").strip().split(";")
            for line in handle:
                if b";DIVISION SUMMARY;" in line:
                    row = dict(zip(heads, line.decode("cp1252").rstrip("\r\n").split(";")))
                    counts.setdefault(row["Division"], {}).setdefault(int(row["Count"]), []).append(row)
        changed = {}
        for line in book.read(members[change.lower()]).decode("cp1252").splitlines():
            cells = [cell.strip() for cell in line.split("\t")]
            if len(cells) >= 5 and cells[2] and cells[4] and cells[0] != "Division":
                changed[cells[0]] = cells[2]

    contests = []
    for division in divisions:
        listed = division["Division"].strip()
        name = SPELT.get(listed, listed)
        where = "%s %s" % (name, held_on)
        first = [{"CandidateID": row["Ballot Position"], "Surname": row["Candidate"].partition(",")[0],
                  "GivenNm": row["Candidate"].partition(",")[2], "PartyNm": codes.get(row["Party"].strip(), ""), "PartyAb": row["Party"].strip(),
                  "TotalVotes": row["Vote"], "Swing": row["Swing"], "Share": row["Vote Percent"],
                  "Elected": "Y" if row["Member"].strip() == "#" else "N"} for row in standing.get(listed, [])]
        first.append({"CandidateID": "", "Surname": "Informal", "GivenNm": "", "TotalVotes": division["Informal Vote"]})
        last = counts.get(listed, {})
        end = last[max(last)] if last else []
        pair = [{"CandidateID": row["Ballot Position"], "TotalVotes": row["Vote"], "Swing": row["Elected Swing"], "Share": row["Vote Pc"]}
                for row in end if row["Candidate Status"] in ("R", "E")]
        if len(pair) != 2:
            problems.append("%s: the distribution of preferences does not end with two candidates" % where)
            pair = []
        contest = contest_of(name, first, pair, late.get(name, held_on), "supplementary" if name in late else "general",
                             address, notes, problems,
                             enrolled=count(division["Enrolment"]), turnout=count(division["Total Vote"]),
                             previous=changed.pop(listed, changed.pop(name, None)),
                             exhausted=max([count(row["Exhausted"]) for row in end if row["Exhausted"].strip()] or [0]))
        if contest["formal"] != count(division["Formal Vote"]):
            problems.append("%s: first preferences add to %d, the formal vote is given as %s" % (
                where, contest["formal"], division["Formal Vote"]))
        contests.append(contest)
    for name in changed:
        problems.append("%s changed hands, and is not a division of the election" % name)
    for name in late:
        if name not in [contest["electorate"] for contest in contests]:
            problems.append("%s had a supplementary election, and is not a division of the election" % name)
    return contests


def load(raw, year, notes):
    election, until = common.parliament("cth", year)
    problems = []
    with open(os.path.join(common.APP, "data", "sources", "cth.json"), encoding="utf-8") as handle:
        codes = json.load(handle).get("codes", {}).get(year, {})
    if year in STATISTICS:
        address, imports, change = STATISTICS[year]
        contests = from_statistics(raw, address, imports, change, codes, election["heldOn"],
                                   supplementary(raw, election["heldOn"]), notes, problems)
    elif year in EVENTS:
        event, site, page = EVENTS[year]
        contests = from_downloads(Room(raw, event, site), election["heldOn"], "general", page, notes, problems)
    else:
        sys.exit("nothing is known to read %s from (there is %s)" % (year, ", ".join(sorted(set(EVENTS) | set(STATISTICS)))))
    contests += by_elections(raw, election, until, contests, codes, notes, problems)
    for contest in contests:
        if contest["kind"] == "by-election" and not contest["cause"]:
            problems.append("%s %s: data/sources/cth.json does not say why the by-election was held" % (
                contest["electorate"], contest["heldOn"]))
    return election, contests, problems


def main(argv):
    wanted, raw = common.arguments(argv)
    raw.pause = max(raw.pause, 1.5)  # the Archive refuses a caller that asks too fast
    notes = common.Notes("cth")
    if wanted == ["all"]:
        wanted = [e["id"].split("-", 1)[1] for e in common.register("cth") if e["id"].split("-", 1)[1] in EVENTS or e["id"].split("-", 1)[1] in STATISTICS]
    failed = 0
    for year in wanted:
        election, contests, problems = load(raw, year, notes)
        where, what = common.write("cth", election["id"], contests)
        print("%s: %d contests, %d candidates; %s %s" % (
            election["id"], len(contests), sum(len(c["candidates"]) for c in contests), where, what))
        for problem in problems:
            print("  " + problem)
        failed += bool(problems)
    if notes.unlisted:
        print("party names data/sources/cth.json does not list (kept as the commission wrote them):")
        for label in sorted(notes.unlisted):
            print("  " + label)
    print("%d requests made; the rest read from %s" % (raw.fetched, raw.directory))
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
