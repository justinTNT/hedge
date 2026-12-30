"""South Australia: the House of Assembly from Electoral Commission SA (until 2009 the State
Electoral Office).

    python3 -I scripts/sources/sa.py 2018 --raw <directory>      # from the app directory
    python3 -I scripts/sources/sa.py all --raw <directory>       # every election it can read

The commission has published each election its own way, and each is read from where it is final:

    2026         the feed behind its results site, result.ecsa.sa.gov.au
                 (apim-ecsa-production.azure-api.net/results-display/HAStatic/<day> for the
                 districts, the roll and the candidates, /HAChange/<day>/0 for the count). First
                 preferences are round 0 of each district's final distribution of preferences,
                 which is where the Narungga recount is
    2022         its downloads for the election (www.ecsa.sa.gov.au, article 636): the ZIP of first
                 preferences by district and polling place, a CSV to a district, and the CSV of the
                 two-candidate-preferred result by district
    2018         its results pages, one to a district (/html/results/2018/<District>.html)
    2002-2014    its Election Statistics for the election, a PDF read with pdftotext: the list of
                 candidates (name, district, party), each district's roll and ballot papers, and its
                 distribution of preferences to the last two candidates

A by-election from 2022 on is in the same feed (/ElectionDates lists them); an earlier one is a
results page of its own, which data/sources/sa.json points to ("page"), since nothing on the
commission's site says when it was held.

A results page names a candidate "SURNAME Given" and a party by its initials; the downloads and
the feed "SURNAME, Given". The statistics list each candidate once with the party's name in full,
and head the distribution of preferences with surnames in ballot-paper order: the two are matched
on the district and the surname. The last two candidates there are those no line of it excludes.
"""

import csv
import difflib
import io
import os
import re
import sys
import zipfile

sys.dont_write_bytecode = True  # no __pycache__ beside the scripts
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import common  # noqa: E402

SITE = "https://www.ecsa.sa.gov.au"
PAST = SITE + "/elections/past-state-election-results"
DOWNLOAD = SITE + "/component/edocman/%s/download?Itemid=0"
FEED = "https://apim-ecsa-production.azure-api.net/results-display"
RESULTS = "https://result.ecsa.sa.gov.au/"

DOWNLOADS_2022 = PAST + "?view=article&id=636:2022-state-election-results-and-statistics-downloads&catid=12:elections"
FIRST_2022 = DOWNLOAD % "244-2022se-house-of-assembly-first-preference-results-by-district-and-polling-place"
PAIR_2022 = DOWNLOAD % "227-2022se-ha-two-candidate-preferred-results-by-district-1"
PAGES_2018 = PAST + "?view=article&id=124:2018-state-election-results-breakdown&catid=12:elections"
STATISTICS = DOWNLOAD % "%s-state-election-statistics"


def count(text):
    """A published count as a number ("21,654", "24 779"); None if it is not one."""
    digits = re.sub(r"[,\s]", "", text or "")
    return int(digits) if digits.isdigit() else None


def tenth(part, whole):
    return "%.1f" % (100.0 * part / whole) if whole else ""


def plain(text):
    """A name with the apostrophe the commission meant: its pages print "O`LOUGHLIN"."""
    return re.sub(r"\s+", " ", (text or "").replace("`", "'").replace("\u2019", "'")).strip()


def capitals(word):
    letters = [c for c in re.sub(r"^(Mc|Mac)(?=[A-Z])", "", word) if c.isalpha()]
    return len(letters) > 1 and all(c.isupper() for c in letters)


def comma(name):
    """"VAN HOLST PELLEKAAN Dan" as "VAN HOLST PELLEKAAN, Dan": the surname is the words in
    capitals. A name that already has its comma is left alone."""
    name = plain(name)
    words = name.split()
    cut = 0
    while cut < len(words) and capitals(words[cut]):
        cut += 1
    if "," in name or cut in (0, len(words)):
        return name
    return "%s, %s" % (" ".join(words[:cut]), " ".join(words[cut:]))


def party_of(notes, spelling):
    """The index's name for a party. An independent may add a few words of their own to the word
    on the ballot paper ("Independent Your Voice"): still an independent."""
    spelling = plain(spelling)
    if not notes.knows(spelling) and re.match(r"independent\b", spelling, re.I):
        return notes.party("Independent")
    return notes.party(spelling)


def contest_of(electorate, held_on, kind, source, roll, listed, pair, notes, problems, apart=False):
    """One district's count as a contest. `roll` is (enrolled, formal, informal, turnout);
    `listed`, [("SURNAME, Given", the party as the commission spells it, first preferences)] in
    ballot-paper order; `pair`, {place in listed: (votes, share)} for the last two candidates;
    `apart`, that the commission's final count is of a slightly different number of ballot papers."""
    where = "%s %s" % (electorate, held_on)
    enrolled, formal, informal, turnout = roll
    votes = [row[2] for row in listed]
    if formal is None:
        formal = sum(votes)
    if sum(votes) != formal:
        problems.append("%s: first preferences add to %d, the formal vote is %d" % (where, sum(votes), formal))
    if None not in (informal, turnout) and formal + informal != turnout:
        problems.append("%s: %d formal and %d informal are not the %d ballot papers" % (where, formal, informal, turnout))
    if len(pair) == 2 and not apart and sum(v for v, _ in pair.values()) != formal:
        problems.append("%s: the last two candidates have %d votes of %d formal" % (
            where, sum(v for v, _ in pair.values()), formal))
    if len(pair) not in (0, 2):
        problems.append("%s: %d candidates in the final count" % (where, len(pair)))
        pair = {}
    top = max(pair, key=lambda place: pair[place][0]) if pair else votes.index(max(votes))
    standing = []
    for place, (name, party, first) in enumerate(listed):
        counted = pair.get(place)
        standing.append(common.candidate(
            notes.person(comma(name)), party_of(notes, party), first, formal, elected=place == top,
            final_votes=counted[0] if counted else None, final_pct=counted[1] if counted else ""))
    return {
        "electorate": electorate, "heldOn": held_on, "kind": kind, "cause": "", "replaces": "", "seats": 1,
        "enrolled": enrolled, "formal": formal, "informal": informal,
        "turnout": turnout if turnout is not None or informal is None else formal + informal, "quota": None,
        "outcome": "", "swing": "", "finalCount": "tcp" if pair else "", "source": source, "candidates": standing}


# The feed behind the results site: 2026, and the by-elections from 2022.

def feed_contests(raw, day, kind, notes, problems):
    """Every district of one event in the feed."""
    static = raw.json("%s/HAStatic/%s" % (FEED, day))
    change = raw.json("%s/HAChange/%s/0" % (FEED, day))
    if not static or not change:
        problems.append("%s: the commission's feed has nothing for the day" % day)
        return []
    counted = {district["districtId"]: district for district in change["districts"]}
    contests = []
    for district in static["districts"]:
        name = district["districtName"]
        tally = counted.get(name)
        if tally is None:
            problems.append("%s %s: the feed has no count" % (name, day))
            continue
        where = "%s %s" % (name, day)
        candidates = sorted(district["candidates"], key=lambda c: c["candidateId"])
        own = {c["candidateId"]: c for c in tally["candidates"]}
        places = tally.get("pollingPlaces") or []
        apart = (tally.get("declarations") or []) + (tally.get("absentOrdinary") or [])
        informal = (sum(p["informalVotes"] or 0 for p in places) + (tally.get("informalDeclarationVotes") or 0)
                    + sum(a["informalVotes"] or 0 for a in tally.get("absentOrdinary") or []))
        rounds = tally.get("finalDistribution") or []
        pair = {}
        if rounds:
            # The final distribution names a candidate "Given SURNAME"; the roll of candidates, "SURNAME, Given".
            def key(listed):
                surname, _, given = listed.partition(",")
                return plain("%s %s" % (given, surname)).casefold()
            first = {plain(r["candidateName"]).casefold(): r["progressiveTotal"] for r in rounds[0]["candidateResults"]}
            last = {plain(r["candidateName"]).casefold(): (r["progressiveTotal"], "%.1f" % r["percentage"])
                    for r in rounds[-1]["candidateResults"] if r["percentage"] is not None}
            missing = [c["candidateName"] for c in candidates if key(c["candidateName"]) not in first]
            if missing:
                problems.append("%s: not in the distribution of preferences: %s" % (where, ", ".join(missing)))
                continue
            votes = [first[key(c["candidateName"])] for c in candidates]
            for place, candidate in enumerate(candidates):
                if key(candidate["candidateName"]) in last:
                    pair[place] = last[key(candidate["candidateName"])]
            by_place = (sum(pc["formalVotes"] or 0 for p in places for pc in p["pollingCandidates"])
                        + sum(a["formalVotes"] or 0 for a in apart))
            formal = sum(votes)
            # Where the count by polling place is not the distribution's, the informal papers
            # are of a different count from the formal: no turnout.
            roll = (district["districtEnrolled"], formal, informal, formal + informal if by_place == formal else None)
            contest = contest_of(name, day, kind, RESULTS, roll, [
                (c["candidateName"], c["partyName"], v) for c, v in zip(candidates, votes)], pair, notes, problems)
            if by_place != formal:
                contest["turnout"] = None
            contests.append(contest)
            continue
        votes = [(own[c["candidateId"]]["ordinaryVotes"] or 0) + (own[c["candidateId"]]["declarationVotes"] or 0)
                 for c in candidates]
        formal = sum(votes)
        for place, candidate in enumerate(candidates):
            declared = own[candidate["candidateId"]].get("twoCandidatePrefDeclarationVotes")
            if declared is not None:
                ordinary = sum(pc["twoCandidatePref"] or 0 for p in places for pc in p["pollingCandidates"]
                               if pc["candidateId"] == candidate["candidateId"])
                pair[place] = (ordinary + declared, tenth(ordinary + declared, formal))
        roll = (district["districtEnrolled"], formal, informal, formal + informal)
        contests.append(contest_of(name, day, kind, RESULTS, roll, [
            (c["candidateName"], c["partyName"], v) for c, v in zip(candidates, votes)], pair, notes, problems))
    return contests


# 2022: the downloads.

def downloads_2022(raw, held_on, notes, problems):
    def rows_of(data):
        return list(csv.reader(io.StringIO(data.decode("utf-8-sig", "replace"))))

    def key(name):
        return plain(name).upper()

    if raw.get(FIRST_2022) is None or raw.get(PAIR_2022) is None:
        problems.append("the commission's 2022 downloads are gone")
        return []
    pairs = {}
    for row in rows_of(raw.get(PAIR_2022))[2:]:
        if len(row) >= 9 and count(row[3]) is not None:
            pairs[row[0].strip()] = {key(row[1]): (count(row[3]), "%.1f" % float(row[4].strip("% "))),
                                     key(row[5]): (count(row[7]), "%.1f" % float(row[8].strip("% ")))}
    contests = []
    with zipfile.ZipFile(raw.path(FIRST_2022)) as archive:
        for member in sorted(archive.namelist()):
            if not member.lower().endswith(".csv"):
                continue
            rows = rows_of(archive.read(member))
            electorate = rows[1][1].strip()
            figures = {row[1].strip().lower(): count(row[3]) for row in rows[:8] if len(row) > 3 and row[1].strip()}
            named = re.compile(r"(.+?,.+?)\s*\(([^()]*)\)\s*$")
            heading = next((row for row in rows if sum(1 for cell in row if named.match(cell.strip())) > 1), None)
            total = next((row for row in rows if row and row[0].strip() == "District Total"), None)
            if heading is None or total is None:
                problems.append("%s: no first preferences in %s" % (electorate, member))
                continue
            listed = []
            for column, cell in enumerate(heading):
                found = named.match(cell.strip())
                if found:
                    listed.append((found.group(1), found.group(2), count(total[column])))
            final = pairs.get(electorate, {})
            pair = {place: final[key(name)] for place, (name, _, _) in enumerate(listed) if key(name) in final}
            if len(pair) != 2:
                problems.append("%s: its last two candidates (%s) are not both among its candidates" % (
                    electorate, ", ".join(sorted(final)) or "none listed"))
            roll = (figures.get("no. enrolled"), figures.get("formal votes"), figures.get("informal ballot papers"),
                    figures.get("total ballot papers"))
            contests.append(contest_of(electorate, held_on, "general", DOWNLOADS_2022, roll, listed, pair, notes, problems))
    return contests


# The results pages: 2018, and the by-elections of 2009 to 2019.

def page_contest(raw, url, electorate, held_on, kind, notes, problems):
    """A district's results page: its tables of first preferences and of the last two candidates."""
    where = "%s %s" % (electorate, held_on)
    body = raw.get(url)
    if body is None:
        problems.append("%s: the commission's page is gone (%s)" % (where, url))
        return None
    page = body.decode("utf-8", "replace")
    start = page.find('itemprop="articleBody"')
    page = page[start:] if start > 0 else page
    page = re.sub(r'<div class="d-none d-sm-block">.*?</div>', "", page, flags=re.S)  # the bar drawn beside each share
    enrolled = re.search(r'(?:Electors Enrolled|electorsEnrolledNumber">)(?:\s|&nbsp;|:|<[^>]+>)*([\d,]+)', page)
    tables = {}
    for heading, table in re.findall(
            r"(First Preference Votes|Two Candidate Preferred|Two Party Preferred)\s*<.*?(<table.*?</table>)", page, re.S):
        tables.setdefault(heading, common.table_rows(table))
    listed, final, totals = [], {}, {}
    for heading in ("First Preference Votes", "Two Candidate Preferred"):
        rows = tables.get(heading) or []
        header = next((row for row in rows if row and row[0] == "Candidate"), None)
        if header is None or "Ballot Papers" not in header:
            continue
        at = header.index("Ballot Papers")
        share = max(i for i, cell in enumerate(header) if cell.startswith("%"))
        for row in rows:
            if not row or row is header or not row[0]:
                continue
            votes = count(row[at]) if len(row) == len(header) else count(row[-1])
            label = row[0].rstrip(":").strip()
            if label in ("Total Formal", "Total Informal", "Informal", "Total Ballot Papers"):
                totals[label.replace("Total ", "").lower()] = votes
            elif len(row) == len(header) and votes is not None and heading == "First Preference Votes":
                listed.append((comma(row[0]), row[1], votes))
            elif len(row) == len(header) and votes is not None:
                final[comma(row[0])] = (votes, "%.1f" % float(row[share]))
    if not listed:
        problems.append("%s: no table of first preferences on the commission's page (%s)" % (where, url))
        return None
    pair = {place: final[name] for place, (name, _, _) in enumerate(listed) if name in final}
    if len(pair) != 2:
        problems.append("%s: no count between the last two candidates on the commission's page" % where)
    roll = (count(enrolled.group(1)) if enrolled else None, totals.get("formal"), totals.get("informal"),
            totals.get("ballot papers"))
    return contest_of(electorate, held_on, kind, url, roll, listed, pair, notes, problems)


def pages_2018(raw, held_on, notes, problems):
    index = raw.get(PAGES_2018)
    if index is None:
        problems.append("the commission's index of 2018 results is gone")
        return []
    contests = []
    for name in dict.fromkeys(re.findall(r'href="/html/results/2018/([A-Za-z_]+)\.html"', index.decode("utf-8", "replace"))):
        if name in ("House_of_Assembly", "Legislative_Council") or name.endswith("2"):
            continue
        contest = page_contest(raw, "%s/html/results/2018/%s.html" % (SITE, name), name.replace("_", " "),
                               held_on, "general", notes, problems)
        if contest:
            contests.append(contest)
    return contests


# 2002 to 2014: the Election Statistics.

def surname_in(surname, line):
    """Where a surname stands in a line of capitals, as a word of its own; None if it does not."""
    found = re.search(r"(?<![A-Z'-])%s(?![A-Z'-])" % re.escape(surname.upper()), line.upper())
    return found.start() if found else None


def statistics(raw, year, held_on, notes, problems):
    url = STATISTICS % year
    if raw.get(url) is None:
        problems.append("the commission's statistics for %s are gone (%s)" % (year, url))
        return []
    lines = [line.replace("`", "'").replace("\u2019", "'") for line in common.pdf_text(raw.path(url)).splitlines()]

    # Each district's pages open with its name and its members; its figures follow "<year> Election Data".
    sections = {}
    for index, line in enumerate(lines):
        if re.match(r"\s*%s Election Data\s*$" % year, line):
            above = index
            while above > 0 and not re.match(r"\s*Members? since", lines[above]):
                above -= 1
            above -= 1
            while above > 0 and not lines[above].strip():
                above -= 1
            sections.setdefault(lines[above].strip().upper(), index)  # the 2010 volume holds its pages twice
    starts = sorted(sections.values())

    # The list of candidates: "SURNAME, Given   District   Party   ELECTED".
    listing = {}
    districts = "|".join(re.escape(name) for name in sorted(sections, key=len, reverse=True))
    for line in lines:
        found = re.match(r"\s*[*#]?\s*([A-Z][A-Za-z' -]+?), (\S.*?)\s{2,}(%s)\s{2,}(\S.*?)(\s{2,}ELECTED)?\s*$" % districts, line, re.I)
        if found and found.group(3).upper() in sections:
            entry = (found.group(1).strip(), found.group(2).strip(), found.group(4).strip(), bool(found.group(5)))
            known = listing.setdefault(found.group(3).upper(), {"name": found.group(3), "candidates": []})
            if entry[:2] not in [c[:2] for c in known["candidates"]]:
                known["candidates"].append(entry)

    contests = []
    for district, start in sorted(sections.items()):
        entry = listing.get(district)
        if not entry:
            problems.append("%s: not in the statistics' list of candidates" % district)
            continue
        electorate, candidates = entry["name"], entry["candidates"]
        where = "%s %s" % (electorate, held_on)
        after = [s for s in starts if s > start]
        section = lines[start:after[0] if after else start + 400]

        def figure(label):
            for line in section[:14]:
                found = re.match(r"\s*%s\s+(\d+(?: \d{3})*)\b" % label, line)
                if found:
                    return count(found.group(1))
            return None
        roll = (figure(r"No\. enrolled"), figure("Form ?al votes"), figure("Inform ?al ballot papers"), figure("Total ballot papers"))

        def whole(line):
            return [int(token) for token in line.split() if re.fullmatch(r"\d+", token)]

        # First preferences are the "District Total" under the count by polling place.
        totals = next((whole(line) for line in section if line.strip().startswith("District Total")), None)
        if totals is None or len(totals) != len(candidates) + 3:
            problems.append("%s: %d candidates listed; the district total has %s figures" % (
                where, len(candidates), len(totals) if totals else "no"))
            continue
        votes, formal = totals[:len(candidates)], totals[len(candidates)]
        if tuple(totals[len(candidates):]) != roll[1:]:
            # The district total is the sum of the rows above it; the summary over the table is retyped.
            problems.append("note: %s: the district total (%s) is not the ballot papers stated above it (%s); "
                            "the district total is used" % (where, totals[len(candidates):], list(roll[1:])))
            roll = (roll[0],) + tuple(totals[len(candidates):])

        opens = next((i for i, line in enumerate(section) if re.search(r"Distribution of Preference Votes", line, re.I)), None)
        first = next((i for i, line in enumerate(section) if opens is not None and i > opens
                      and re.search(r"1st preference votes for each candidate", line, re.I)), None)
        if first is None:
            problems.append("%s: no distribution of preferences in the statistics" % where)
            continue
        given = whole(section[first])
        if len(given) < len(candidates) + 1:  # the counts printed on the line below the total
            given = next((whole(line) for line in section[first + 1:first + 4] if whole(line)), []) + given
        counted_from = given[-1] if len(given) == len(candidates) + 1 else formal
        if len(given) == len(candidates) + 1 and given != votes + [formal]:
            problems.append("note: %s: the distribution of preferences starts from %s, the district total is %s; "
                            "first preferences are the district total's" % (where, given, votes + [formal]))

        # The line of surnames above it is the ballot paper's order. Two of a surname are told
        # apart by an initial ("COOMBE, P"); a surname the sheet misprints, runs into the next
        # or breaks over two lines is found by what there is of it.
        surnames = [c[0] for c in candidates]
        keys = [s if surnames.count(s) == 1 else "%s, %s" % (s, c[1][0]) for s, c in zip(surnames, candidates)]
        above = section[opens:first]
        at = max(range(len(above)), key=lambda i: sum(surname_in(key, above[i]) is not None for key in keys))
        heading = above[at]
        places, sheet = [], []
        for key in keys:
            place, alias = surname_in(key, heading), None
            if place is None:
                found = re.search(r"(?<![A-Z'-])%s" % re.escape(key.upper()), heading.upper())
                if found:
                    place = found.start()
                    alias = " ".join(heading[place:].split()[:len(key.split())])
            if place is None and key.upper() in heading.upper():
                place = heading.upper().index(key.upper())
            if place is None:
                for length in range(len(key) - 1, 4, -1):
                    near = [surname_in(key[:length], line) for line in above[max(at - 2, 0):at + 3]]
                    if any(p is not None for p in near):
                        place = next(p for p in near if p is not None)
                        break
            places.append(place)
            sheet.append(alias)
        if None in places or len(set(places)) != len(places):
            problems.append("%s: the distribution of preferences does not name each candidate once: %s" % (where, heading.strip()))
            continue
        order = sorted(range(len(candidates)), key=lambda i: places[i])
        candidates, keys, sheet = [candidates[i] for i in order], [keys[i] for i in order], [sheet[i] for i in order]
        closes = next((i for i, line in enumerate(section) if i > first and "ELECTED" in line), len(section) - 1)
        counting = section[first + 1:closes + 1]

        def excluded(place):
            return any(surname_in(name, line) is not None for line in counting for name in (keys[place], sheet[place]) if name)
        left = [place for place in range(len(candidates)) if not excluded(place)]
        if len(left) > 2:  # a surname misprinted where it is excluded ("KREIG")
            words = [word for line in counting for word in re.findall(r"[A-Z][A-Z'-]{3,}", line) if word != "ELECTED"]
            left = [place for place in left if not difflib.get_close_matches(candidates[place][0].upper(), words, 1, 0.75)]
        final = None
        for line in counting:
            tokens = whole(line)
            if len(tokens) >= 3 and tokens[-1] == counted_from and len([t for t in tokens[:-1] if t]) == 2 \
                    and sum(tokens[:-1]) == counted_from:
                final = [t for t in tokens[:-1] if t]
        if len(left) != 2 or final is None:
            problems.append("%s: could not read the last two candidates from the distribution of preferences" % where)
            continue
        if any(votes[place] > counted + abs(formal - counted_from) for place, counted in zip(left, final)):
            problems.append("%s: a candidate ends the count with fewer votes than first preferences" % where)
        # The shares as printed under the final totals, where there are the two of them.
        printed = []
        for line in section[first + 1:closes + 2]:
            shares = [token.rstrip("%") for token in line.split() if re.fullmatch(r"\d+\.\d+%", token) and float(token.rstrip("%"))]
            if len(shares) == 2:
                printed = shares
        if len(printed) != 2 or any(abs(float(p) - 100.0 * v / counted_from) > 0.06 for p, v in zip(printed, final)):
            printed = [tenth(v, counted_from) for v in final]
        pair = {place: (counted, share) for place, counted, share in zip(left, final, printed)}
        winner = left[0] if final[0] > final[1] else left[1]
        flagged = [c[0] for c in candidates if c[3]]
        if flagged and flagged != [candidates[winner][0]]:
            problems.append("%s: the list of candidates marks %s elected; the count elects %s" % (
                where, ", ".join(flagged), candidates[winner][0]))
        contests.append(contest_of(electorate, held_on, "general", url, roll, [
            ("%s, %s" % (c[0], c[1]), c[2], v) for c, v in zip(candidates, votes)], pair, notes, problems,
            apart=counted_from != formal))
    return contests


GENERAL = {
    "2026": lambda raw, day, notes, problems: feed_contests(raw, day, "general", notes, problems),
    "2022": downloads_2022,
    "2018": pages_2018,
    "2014": lambda raw, day, notes, problems: statistics(raw, "2014", day, notes, problems),
    "2010": lambda raw, day, notes, problems: statistics(raw, "2010", day, notes, problems),
    "2006": lambda raw, day, notes, problems: statistics(raw, "2006", day, notes, problems),
    "2002": lambda raw, day, notes, problems: statistics(raw, "2002", day, notes, problems),
}


def by_elections(raw, election, until, notes, problems):
    """The by-elections of a parliament: those in the feed, and those data/sources/sa.json gives a
    page for, between its general election and the next."""
    def within(on):
        return election["heldOn"] < on and (until is None or on < until)

    contests = []
    events = raw.json(FEED + "/ElectionDates") or {}
    for event in events.get("elections") or []:
        if event["electionType"] == "State By-Election" and within(event["electionDate"]):
            contests += feed_contests(raw, event["electionDate"], "by-election", notes, problems)
    for (electorate, held_on), vacancy in sorted(notes.vacancies.items()):
        if vacancy.get("page") and within(held_on):
            contest = page_contest(raw, vacancy["page"], electorate, held_on, "by-election", notes, problems)
            if contest:
                contests.append(contest)
    return contests


def load(raw, year, notes):
    election, until = common.parliament("sa", year)
    if year not in GENERAL:
        sys.exit("nothing here reads the %s election (it reads %s)" % (year, ", ".join(sorted(GENERAL))))
    problems = []
    contests = GENERAL[year](raw, election["heldOn"], notes, problems)
    if len(contests) != election.get("electorates", election["seats"]):
        problems.append("%d districts read; the register has %d" % (len(contests), election.get("electorates", election["seats"])))
    contests += by_elections(raw, election, until, notes, problems)
    common.seat_vacancies(contests, notes)
    return election, contests, problems


def main(argv):
    wanted, raw = common.arguments(argv)
    notes = common.Notes("sa")
    if wanted == ["all"]:
        wanted = [e["id"].split("-", 1)[1] for e in common.register("sa") if e["id"].split("-", 1)[1] in GENERAL]
    failed = 0
    for year in wanted:
        election, contests, problems = load(raw, year, notes)
        where, what = common.write("sa", election["id"], contests)
        print("%s: %d contests, %d candidates; %s %s" % (
            election["id"], len(contests), sum(len(c["candidates"]) for c in contests), where, what))
        for problem in problems:
            print("  " + problem)
        failed += any(not problem.startswith("note: ") for problem in problems)
    if notes.unlisted:
        print("party names data/sources/sa.json does not list (kept as the commission wrote them):")
        for label in sorted(notes.unlisted):
            print("  " + label)
    print("%d requests made; the rest read from %s" % (raw.fetched, raw.directory))
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
