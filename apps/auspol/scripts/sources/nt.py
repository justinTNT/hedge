"""Northern Territory: the Legislative Assembly from the NT Electoral Commission.

    python3 -I scripts/sources/nt.py 2020 --saved <folder>            # from the app directory
    python3 -I scripts/sources/nt.py 2020 --saved <folder> --list     # what is saved, what is wanted; nothing written
    python3 -I scripts/sources/nt.py 2024 --saved <folder> --check    # hold the election's file against the commission's summaries

The commission's site turns automated readers away, so it is read from pages someone has saved
from it by hand (common.Saved): nothing is fetched. A page is told by the address it gives for
itself, not by what it was saved as, and a page of anything else in the folder is passed over.

What the commission publishes, under ntec.nt.gov.au/elections/past-elections/legislative-assembly
(and, while an election is the latest, under ntec.nt.gov.au/elections/current-elections):

    /<year>-territory-election/results/<division>
        a division's page: its "Electorate summary" (each candidate's first preferences, the
        two-candidate-preferred count where one was made, the formal and informal votes, the
        votes counted and the enrolment), its distribution of preferences, and what each party's
        initials stand for. An election's file is written from these
    /<year>-territory-election/results
        every division on one page: its candidates' first preferences and its
        two-candidate-preferred count, and nothing else. Where it is saved, what is read of each
        candidate is held against it
    /<year>-territory-election/results/nt-summary-of-first-preference-votes-by-division
    /<year>-territory-election/results/nt-summary-of-two-candidate-preferred-votes-by-division
        a row to a division: each party's votes there (every independent's together). They name
        no candidate; what is read from the divisions' pages is held against them
    /<year>-division-of-<division>-by-election/results   (2026: /<year>-<division>-by-election/results)
        a by-election's page, laid out as a division's is. It gives the division only in its
        address and its polling day not at all: the day is in data/sources/nt.json, with why the
        by-election was held, and a by-election with no day there cannot be placed

A by-election goes in the file of the parliament it was held in. One the file already holds whose
page is not in the folder stays as it is; and where none of an election's divisions is in the
folder, the general election stays as the file has it, so that a by-election is added by saving
its one page.

Where the commission's own pages differ on a total (in 2024 a division's page and the summaries
are an elector apart on Barkly's roll), nothing is written until someone has looked: what they
found goes in data/sources/nt.json under "differences", with both figures, and the division's
page is then kept:

    { "election": "nt-2024", "electorate": "Barkly", "of": "enrolled", "page": 6113, "summary": 6112, "why": "..." }

A contest's final count is where the page's distribution of preferences ends: that is the count
that decides the seat. The two-candidate-preferred count beside it is a separate count, and is
often some votes off (in eleven divisions of the twenty-five in 2020, by 31 votes in Gwoja); it
is what the summaries carry, so it is what is held against them, and it is the file's final count
only where a page has no distribution. The loader says where the two differ.
"""

import html
import json
import os
import re
import sys

sys.dont_write_bytecode = True  # no __pycache__ beside the loaders
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import common  # noqa: E402

SITE = "https://ntec.nt.gov.au"
ASSEMBLY = SITE + "/elections/past-elections/legislative-assembly"
CURRENT = SITE + "/elections/current-elections"
RESULTS = ASSEMBLY + "/%s-territory-election/results"
FIRSTS = "nt-summary-of-first-preference-votes-by-division"
PAIRS = "nt-summary-of-two-candidate-preferred-votes-by-division"
SUMMARIES = (("firsts", FIRSTS, "summary of first preferences"), ("pairs", PAIRS, "summary of two-candidate-preferred"))
BY_ELECTION = re.compile(r"/(\d{4})-(?:division-of-)?([a-z0-9-]+)-by-election/results$")
TALLIES = ("Formal", "Informal", "Total", "Roll", "% Turnout")  # the columns of a summary that are not a party's
LINES = {"Formal": "formal", "Informal": "informal", "Total counted": "turnout", "Enrolment": "enrolled"}
SUMMARY = ["Candidate", "Party", "Primary", "TCP", "%TCP"]  # how a page's "Electorate summary" is headed


def text_of(cell):
    return re.sub(r"\s+", " ", html.unescape(re.sub(r"<[^>]+>", " ", cell)).replace("\xa0", " ")).strip()


def tables(page):
    """Every table of a page, each a list of rows, each a list of its cells' text."""
    return [[[text_of(cell) for cell in re.findall(r"<t[hd][^>]*>(.*?)</t[hd]>", row, re.S | re.I)]
             for row in re.findall(r"<tr.*?</tr>", table, re.S | re.I)]
            for table in re.findall(r"<table.*?</table>", page, re.S | re.I)]


def count(text):
    return int(text.replace(",", "")) if re.fullmatch(r"[\d,]+", text or "") else None


def slug(name):
    """A division as the commission's addresses have it: "Fannie Bay" is "fannie-bay"."""
    return re.sub(r"[^a-z0-9]+", "-", name.lower()).strip("-")


def heading(page):
    found = re.search(r"<h1[^>]*>(.*?)</h1>", page, re.S | re.I)
    return text_of(found.group(1)) if found else ""


def sort_pages(saved, year):
    """What the folder holds: ({"firsts" | "pairs" | "overview": (file, page)} for the election's
    summaries and its page of every division,
    {the end of a division's address: (file, page, address)} for its divisions,
    [(file, page, address, year, the division in the address)] for every by-election there,
    how many pages of anything else). Of two copies of a page, the first by file name is read."""
    base = RESULTS % year
    summaries, divisions, later, others = {}, {}, [], 0
    for name, page, address in saved.pages():
        where = re.sub(r"^https?://(www\.)?", "https://", (address or "").split("?")[0].split("#")[0].rstrip("/"))
        where = where.replace(CURRENT + "/", ASSEMBLY + "/")  # where an election is until the commission files it away
        tail = where[len(base) + 1:] if where.startswith(base + "/") else ""
        found = BY_ELECTION.search(where) if where.startswith(ASSEMBLY + "/") else None
        if found:
            later.append((name, page, where, found.group(1), found.group(2)))
        elif where == base:
            summaries.setdefault("overview", (name, page))
        elif tail == FIRSTS:
            summaries.setdefault("firsts", (name, page))
        elif tail == PAIRS:
            summaries.setdefault("pairs", (name, page))
        elif tail and "/" not in tail:
            divisions.setdefault(tail, (name, page, where))
        else:
            others += 1
    return summaries, divisions, later, others


def summary(page, notes, problems, where):
    """{division: {"votes": {party: votes}, "formal", "informal", "turnout", "enrolled"}} from one
    of the two summaries. A party is under the index's name for it."""
    found = tables(page)
    if len(found) < 2 or not found[0] or found[0][0][:1] != ["Electorate"]:
        problems.append("%s: no table of divisions under \"Electorate\"" % where)
        return {}
    spelt = {row[0]: row[1] for row in found[1][1:] if len(row) == 2}  # what the initials stand for
    head = found[0][0]
    divisions = {}
    for row in found[0][1:]:
        if len(row) != len(head) or row[0] == "Totals":
            continue
        cells = dict(zip(head[1:], row[1:]))
        votes = {}
        for initials, cell in cells.items():
            if initials not in TALLIES and cell:
                if initials not in spelt:
                    problems.append("%s: the page does not say what %s stands for" % (where, initials))
                votes[notes.party(spelt.get(initials, initials))] = count(cell)
        divisions[row[0]] = {"votes": votes, "formal": count(cells.get("Formal")), "informal": count(cells.get("Informal")),
                             "turnout": count(cells.get("Total")), "enrolled": count(cells.get("Roll"))}
    return divisions


def results(page, where, problems):
    """What a division's or a by-election's page says: {"standing": [(name as printed, the party's
    initials, first preferences, two-candidate-preferred votes or None, their share as printed)]
    in the order of the ballot paper, "formal", "informal", "turnout", "enrolled", "parties":
    {initials: the party as the commission spells it}, "last": {name as printed: votes} for whoever
    is left at the end of the distribution of preferences, if anyone was excluded in it}. None
    where the page has no summary.

    The formal and informal votes and the votes counted are lines of the electorate summary, or
    (since 2026) of a table of their own under "Vote Type"; the enrolment is a line of the summary
    or of the table by voting centre."""
    electorate = parties = distribution = None
    read = {"standing": [], "last": {}}
    read.update((key, None) for key in LINES.values())
    for table in tables(page):
        head = table[0] if table else []
        if head[:5] == SUMMARY:
            electorate = electorate or table
        elif head[:2] == ["Abbreviation", "Name"]:
            parties = parties or table
        elif head[:2] == ["Count", "Comments"]:
            distribution = distribution or table
        totals = head[:5] == SUMMARY or head[:1] == ["Vote Type"]
        for row in table[1:]:
            if len(row) > 1 and row[0] in LINES and (totals or row[0] == "Enrolment") and count(row[1]) is not None:
                key = LINES[row[0]]
                if read[key] not in (None, count(row[1])):
                    problems.append("%s: its %s is given as %d and as %d" % (where, row[0].lower(), read[key], count(row[1])))
                read[key] = count(row[1]) if read[key] is None else read[key]
    if electorate is None:
        problems.append("%s: no \"Electorate summary\" (a table under Candidate, Party, Primary, TCP, %%TCP)" % where)
        return None
    read["parties"] = {row[0]: row[1] for row in (parties or [])[1:] if len(row) == 2}
    for row in electorate[1:]:
        if len(row) > 1 and row[0] in LINES:
            continue
        if len(row) >= 5 and row[0] and count(row[2]) is not None:
            read["standing"].append((row[0], row[1], count(row[2]), count(row[3]), row[4].rstrip("%").strip()))
        elif any(row):
            problems.append("%s: a line of the electorate summary is neither a candidate nor a total: %s" % (where, " | ".join(row)))
    if distribution:
        names = [re.sub(r"\s*\([^)]*\)$", "", cell) for cell in distribution[0][2:-2]]
        progress = [row for row in distribution if len(row) > 2 and row[1] == "Progressive"]
        if len(progress) > 1:  # with two candidates the table is their first preferences and no more
            read["last"] = {name: count(cell) for name, cell in zip(names, progress[-1][2:]) if count(cell)}
    return read


def overview(page, notes):
    """{division: {"firsts": {(candidate, party): votes}, "pair": {(candidate, party): votes}}}
    from the election's page of every division: under each division's name, its candidates' first
    preferences and, where one was made, its two-candidate-preferred count."""
    spelt = {}
    for table in tables(page):
        if table and table[0][:2] == ["Abbreviation", "Name"]:
            spelt.update((row[0], row[1]) for row in table[1:] if len(row) == 2)
    found = {}
    for section in re.split(r"<h2\b", page, flags=re.I)[1:]:
        division = text_of(section.partition(">")[2].partition("</h2>")[0])
        counts = {}
        for part in re.split(r"<h3\b", section, flags=re.I)[1:]:
            title = text_of(part.partition(">")[2].partition("</h3>")[0]).lower()
            kind = "firsts" if title.startswith("primary votes") else "pair" if title.startswith("two candidate preferred") else None
            listed = [table for table in tables(part) if table and table[0][:2] == ["Candidate", "Votes"]]
            for row in listed[0][1:] if kind and listed else []:
                who = re.fullmatch(r"(.*?)\s*\(([^)]*)\)", row[0]) if len(row) == 2 else None
                if who and count(row[1]) is not None:
                    counts.setdefault(kind, {})[(notes.person(who.group(1)), notes.party(spelt.get(who.group(2), who.group(2))))] = count(row[1])
        if "firsts" in counts:
            found[division] = counts
    return found


def overview_differences(contests, seen):
    """(everything in which an election's general contests differ, candidate by candidate, from
    its page of every division as overview() reads it, what there is to remark on). A final count
    that is not the page's two-candidate-preferred count is remarked on, as in differences()."""
    def said(votes):
        return ", ".join("%s (%s) %s" % (name, party, votes[(name, party)]) for name, party in sorted(votes)) or "none"

    problems, remarks = [], []
    contests = {one["electorate"]: one for one in contests if one["kind"] == "general"}
    for division in sorted(set(seen) | set(contests)):
        if division not in seen or division not in contests:
            problems.append("%s: %s" % (division, "on the results page and not read" if division in seen else "not on the results page"))
            continue
        standing = contests[division]["candidates"]
        firsts = {(one["name"], one["party"]): one["votes"] for one in standing}
        theirs = seen[division]["firsts"]
        if firsts != theirs:
            apart = set(key for key in set(firsts) | set(theirs) if firsts.get(key) != theirs.get(key))
            problems.append("%s: first preferences are %s; the results page has %s" % (
                division, said({key: firsts[key] for key in apart if key in firsts}),
                said({key: theirs[key] for key in apart if key in theirs})))
        final = {(one["name"], one["party"]): one["finalVotes"] for one in standing if one["finalVotes"] is not None}
        counted = seen[division].get("pair", {})
        if final and counted and set(final) != set(counted):
            problems.append("%s: the final count is %s; the results page's two-candidate-preferred count, %s" % (division, said(final), said(counted)))
        elif final != counted:
            remarks.append("%s: the final count is %s; the results page's two-candidate-preferred count, %s" % (division, said(final), said(counted)))
    return problems, remarks


def contest(electorate, held_on, kind, address, read, notes, problems, remarks):
    """(a contest from what its page says, its two-candidate-preferred count as {party: votes}),
    or (None, {}) where the page names no candidate."""
    where = "%s %s" % (electorate, held_on)
    standing = read["standing"]
    if not standing:
        problems.append("%s: the electorate summary names no candidate" % where)
        return None, {}
    firsts = sum(row[2] for row in standing)
    formal = read["formal"]
    if formal is None:
        problems.append("%s: the electorate summary gives no formal vote" % where)
        formal = firsts
    elif firsts != formal:
        problems.append("%s: first preferences add to %d, the formal vote is %d" % (where, firsts, formal))
    def said(votes):
        return ", ".join("%s %d" % (notes.person(standing[place][0]), votes[place]) for place in sorted(votes))

    # The two-candidate-preferred count, as it is published.
    preferred = {place: row[3] for place, row in enumerate(standing) if row[3] is not None}
    if len(preferred) not in (0, 2):
        problems.append("%s: %d candidates have a two-candidate-preferred count" % (where, len(preferred)))
        preferred = {}
    for place, votes in preferred.items():
        share, published = common.share(votes, sum(preferred.values())), standing[place][4]
        if published and abs(float(published) - float(share)) > 0.051:
            problems.append("%s: %s has %s%% of the two-candidate-preferred count as published, %s%% by its votes" % (
                where, notes.person(standing[place][0]), published, share))

    # The final count: where the distribution of preferences ends, if the page has one.
    places = {row[0]: place for place, row in enumerate(standing)}
    last = read["last"]
    if last and (len(last) != 2 or any(name not in places for name in last)):
        problems.append("%s: the distribution of preferences ends with %s, which is not two of the candidates" % (
            where, ", ".join("%s %d" % item for item in last.items())))
        last = {}
    pair = {places[name]: votes for name, votes in last.items()} or preferred
    if preferred and pair != preferred:
        remarks.append("%s: the distribution of preferences ends at %s; the two-candidate-preferred count is %s" % (
            where, said(pair), said(preferred)))
    whole = sum(pair.values())
    if whole > formal:
        problems.append("%s: the final count adds to %d, more than the formal vote of %d" % (where, whole, formal))

    top = max(pair.values()) if pair else max(row[2] for row in standing)
    candidates, parties = [], []
    for place, (name, initials, votes, _, _) in enumerate(standing):
        if initials not in read["parties"]:
            problems.append("%s: the page does not say what %s stands for" % (where, initials))
        parties.append(notes.party(read["parties"].get(initials, initials)))
        final = pair.get(place)
        candidates.append(common.candidate(
            notes.person(name), parties[place], votes, formal, elected=(final if pair else votes) == top,
            final_votes=final, final_pct=common.share(final, whole) if final is not None else ""))
    return {
        "electorate": electorate, "heldOn": held_on, "kind": kind, "cause": "", "replaces": "", "seats": 1,
        "enrolled": read["enrolled"], "formal": formal, "informal": read["informal"], "turnout": read["turnout"],
        "quota": None, "outcome": "", "swing": "", "finalCount": "tcp" if pair else "", "source": address,
        "candidates": candidates}, {parties[place]: votes for place, votes in preferred.items()}


def looked_at(election):
    """The differences between the commission's own pages that data/sources/nt.json says someone
    has looked at, for one election: {(division, which total, on its page, in the summary)}."""
    with open(os.path.join(common.APP, "data", "sources", "nt.json"), encoding="utf-8") as handle:
        listed = json.load(handle).get("differences", [])
    return set((one["electorate"], one["of"], one["page"], one["summary"]) for one in listed if one["election"] == election)


def differences(contests, firsts, pairs, preferred=None, known=()):
    """(everything in which an election's general contests differ from the commission's two
    summaries, what there is to remark on). `firsts` and `pairs` are the summaries as summary()
    reads them, either of them None if not saved. `preferred` is each division's
    two-candidate-preferred count as its own page has it, {division: {party: votes}}; without it
    (a file is being checked, which keeps only its final count) the final count stands in, and
    where that is another count than the summary's it is remarked on, not held to be wrong.
    `known` is the differences someone has looked at (looked_at): they are remarked on too."""
    problems, remarks = [], []
    contests = {one["electorate"]: one for one in contests if one["kind"] == "general"}
    for division in sorted(set(firsts or {}) | set(contests)) if firsts is not None else []:
        if division not in firsts or division not in contests:
            problems.append("%s: %s" % (division, "in the summary and not read from a page of its own" if division in firsts
                                        else "not in the summary of first preferences"))
            continue
        ours, theirs = contests[division], firsts[division]
        votes = {}
        for candidate in ours["candidates"]:
            votes[candidate["party"]] = votes.get(candidate["party"], 0) + candidate["votes"]
        if votes != theirs["votes"]:
            problems.append("%s: first preferences by party are %s; the summary has %s" % (division, votes, theirs["votes"]))
        for key in ("formal", "informal", "turnout", "enrolled"):
            if ours[key] != theirs[key]:
                seen = (division, key, ours[key], theirs[key]) in known
                (remarks if seen else problems).append("%s: %s is %s; the summary has %s%s" % (
                    division, key, ours[key], theirs[key], " (looked at: see data/sources/nt.json)" if seen else ""))
    for division in sorted(contests) if pairs is not None else []:
        counted = pairs.get(division, {}).get("votes", {})
        if preferred is not None:
            if preferred.get(division, {}) != counted:
                problems.append("%s: the two-candidate-preferred count is %s; the summary has %s" % (
                    division, preferred.get(division) or "none", counted or "none"))
            continue
        final = {}
        for candidate in contests[division]["candidates"]:
            if candidate["finalVotes"] is not None:
                final[candidate["party"]] = final.get(candidate["party"], 0) + candidate["finalVotes"]
        if final and counted and set(final) != set(counted):
            problems.append("%s: the final count is between %s; the summary's two-candidate-preferred count, between %s" % (
                division, " and ".join(sorted(final)), " and ".join(sorted(counted))))
        elif final != counted:
            remarks.append("%s: the final count is %s; the summary's two-candidate-preferred count, %s" % (
                division, final or "none", counted or "none"))
    return problems, remarks


def summaries_of(found, notes, problems):
    """(the summary of first preferences, the summary of two-candidate-preferred) as summary()
    reads them, each None where it is not saved."""
    return tuple(summary(found[what][1], notes, problems, found[what][0]) if what in found else None for what, _, _ in SUMMARIES)


def held_file(year):
    """The contests of the election's file as it stands, or None where there is none."""
    path = os.path.join(common.APP, "data", "contests", "nt", year + ".json")
    if not os.path.exists(path):
        return None
    with open(path, encoding="utf-8") as handle:
        return json.load(handle)["contests"]


def by_elections(later, election, until, notes, problems):
    """([(file, page, address, division, polling day)] for the by-elections of this parliament
    among the pages saved, [(division, polling day)] for those data/sources/nt.json lists of it).
    A day is found by the division and the year in a page's address."""
    def within(day):
        return election["heldOn"] < day and (until is None or day < until)

    days = {(slug(electorate), day[:4]): (electorate, day) for electorate, day in notes.vacancies}
    placed = []
    for name, page, address, year, division in later:
        if (division, year) in days:
            electorate, day = days[(division, year)]
            if within(day):
                placed.append((name, page, address, electorate, day))
        elif election["heldOn"][:4] <= year <= (until or "9999")[:4]:
            problems.append("%s: a by-election of %s whose polling day is not in data/sources/nt.json (the page gives only"
                            " the year): enter it there with why it was held, and it is placed" % (name, year))
    return placed, sorted((electorate, day) for electorate, day in notes.vacancies if within(day))


def load(saved, year, election, until, notes):
    """(the election's contests, what is wrong with them, what there is to remark on), from the
    pages saved."""
    problems, remarks = [], []
    found, divisions, later, _ = sort_pages(saved, year)
    contests, preferred = [], {}
    held = held_file(year) or []
    if not divisions and any(one["kind"] == "general" for one in held):
        # None of its divisions' pages is saved: the general election is as the file has it,
        # and it is --check, not this, that holds the file against the summaries.
        contests = [one for one in held if one["kind"] == "general"]
        preferred = None
        remarks.append("the general election is as the file has it: none of its divisions' pages is saved")
    for tail in sorted(divisions):
        name, page, address = divisions[tail]
        electorate = heading(page)
        if slug(electorate) != tail:
            problems.append("%s: headed %r at the address of %s" % (name, electorate, tail))
            continue
        read = results(page, name, problems)
        one, counted = contest(electorate, election["heldOn"], "general", address, read, notes, problems, remarks) if read else (None, {})
        if one:
            contests.append(one)
            preferred[electorate] = counted

    # Every division, and nothing else: by the boundary layer where the election has one, by the
    # summary of first preferences where that is saved, and by their number in any case.
    firsts, pairs = summaries_of(found, notes, problems)
    names = set(one["electorate"] for one in contests)
    layer = common.layer_names(election)
    for wanted, what in ((layer, election.get("boundaries")), (set(firsts) if firsts else None, "the summary of first preferences")):
        if wanted is not None:
            problems.extend("%s: its page is not saved" % division for division in sorted(wanted - names))
            problems.extend("%s: not a division of %s" % (division, what) for division in sorted(names - wanted))
    if len(names) != election.get("electorates", election["seats"]):
        problems.append("%d divisions' pages are saved; the election was held in %d" % (
            len(names), election.get("electorates", election["seats"])))
    if preferred is not None:
        differing, noted = differences(contests, firsts, pairs, preferred, looked_at(election["id"]))
        problems.extend(differing)
        remarks.extend(noted)
        if "overview" in found:
            problems.extend(overview_differences(contests, overview(found["overview"][1], notes))[0])
        for what, tail, label in SUMMARIES:
            if what not in found:
                remarks.append("not held against the commission's %s: %s/%s is not saved" % (label, RESULTS % year, tail))

    # The by-elections of the parliament: those whose pages are saved, then those the file holds.
    placed, listed = by_elections(later, election, until, notes, problems)
    read_days = set()
    for name, page, address, electorate, day in placed:
        read = results(page, name, problems)
        one = contest(electorate, day, "by-election", address, read, notes, problems, remarks)[0] if read else None
        if one and (electorate, day) not in read_days:
            contests.append(one)
            read_days.add((electorate, day))
    for one in held:
        if one["kind"] != "general" and (one["electorate"], one["heldOn"]) not in read_days:
            contests.append(one)
            read_days.add((one["electorate"], one["heldOn"]))
    for electorate, day in listed:
        if (electorate, day) not in read_days and not notes.vacancies[(electorate, day)].get("unread"):
            problems.append("%s %s: a by-election data/sources/nt.json lists; its results page is not saved" % (electorate, day))
    return common.seat_vacancies(contests, notes), problems, remarks


def listing(saved, year, election, until, notes):
    """Say which of the election's pages are saved and which are wanted; how many are wanted."""
    found, divisions, later, others = sort_pages(saved, year)
    print("nt-%s, from pages saved into %s%s" % (
        year, saved.directory, " (%d pages of something else passed over)" % others if others else ""))
    wanted = 0
    for what, tail, label in SUMMARIES:
        wanted += what not in found
        print("  %-36s %s" % (label, found[what][0] if what in found else "WANTED  %s/%s" % (RESULTS % year, tail)))
    if "overview" in found:
        print("  %-36s %s" % ("every division on one page", found["overview"][0]))
    problems = []
    firsts, _ = summaries_of(found, notes, problems)
    names = common.layer_names(election) or set(firsts or {})
    tails = {slug(name): name for name in names}
    tails.update((tail, heading(page) or tail) for tail, (_, page, _) in divisions.items() if tail not in tails)
    for tail in sorted(tails):
        wanted += tail not in divisions
        print("  %-36s %s" % (tails[tail], divisions[tail][0] if tail in divisions else "WANTED  %s/%s" % (RESULTS % year, tail)))
    if not names:
        print("  (which divisions there are is not known until the summary of first preferences is saved)")
    placed, listed = by_elections(later, election, until, notes, problems)
    saved_days = {(electorate, day): name for name, _, _, electorate, day in placed}
    kept = set((one["electorate"], one["heldOn"]) for one in held_file(year) or [] if one["kind"] != "general")
    for electorate, day in listed:
        here = saved_days.get((electorate, day)) or ("(not saved; the file has it)" if (electorate, day) in kept else None)
        wanted += here is None
        print("  %-36s %s" % ("by-election, %s %s" % (electorate, day),
                              here or "WANTED  its results page, under %s" % ASSEMBLY))
    for problem in problems:
        print("  " + problem)
    return wanted + len(problems)


def main(argv):
    if "--raw" in argv:  # how scripts/update.py calls a loader that asks its commission afresh
        sys.exit("the NT Electoral Commission turns automated readers away: its results are read from pages"
                 " saved by hand (--saved <folder>), and are not kept up by scripts/update.py")
    checking = "--check" in argv
    wanted, saved, only_list = common.saved_arguments([argument for argument in argv if argument != "--check"])
    if len(wanted) != 1:
        sys.exit("one election at a time is read from saved pages: say its year")
    year = wanted[0]
    election, until = common.parliament("nt", year)
    notes = common.Notes("nt")
    if only_list:
        missing = listing(saved, year, election, until, notes)
        print("%d pages wanted" % missing if missing else "every page is saved")
        return 1 if missing else 0
    if checking:
        contests = held_file(year)
        if contests is None:
            sys.exit("there is no data/contests/nt/%s.json to check" % year)
        found = sort_pages(saved, year)[0]
        missing = ["%s/%s" % (RESULTS % year, tail) for what, tail, _ in SUMMARIES if what not in found]
        if missing:
            sys.exit("not saved: %s" % ", ".join(missing))
        problems = []
        differing, remarks = differences(contests, *summaries_of(found, notes, problems), known=looked_at(election["id"]))
        problems.extend(differing)
        if "overview" in found:
            differing, more = overview_differences(contests, overview(found["overview"][1], notes))
            problems.extend(differing)
            remarks.extend(more)
        print("nt-%s: %d divisions held against the commission's summaries%s; %s" % (
            year, sum(one["kind"] == "general" for one in contests),
            " and, candidate by candidate, its page of every division" if "overview" in found else "",
            "they agree" if not problems else "%d differences" % len(problems)))
        for problem in problems:
            print("  " + problem)
        if remarks:
            print("  not held to be wrong (a final count is where the distribution of preferences ends, if the division's"
                  " page has one, and not the two-candidate-preferred count):")
            for remark in remarks:
                print("    " + remark)
        return 1 if problems else 0
    contests, problems, remarks = load(saved, year, election, until, notes)
    if problems:
        print("%s: not written; the saved pages do not make an election yet" % election["id"])
        for problem in problems:
            print("  " + problem)
        return 1
    where, what = common.write("nt", election["id"], contests)
    print("%s: %d contests, %d candidates; %s %s" % (
        election["id"], len(contests), sum(len(one["candidates"]) for one in contests), where, what))
    for remark in remarks:
        print("  " + remark)
    if notes.unlisted:
        print("party names data/sources/nt.json does not list (kept as the commission wrote them):")
        for label in sorted(notes.unlisted):
            print("  " + label)
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
