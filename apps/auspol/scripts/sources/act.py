"""Australian Capital Territory: the Legislative Assembly from Elections ACT.

    python3 -I scripts/sources/act.py 2020 --raw <directory>      # from the app directory
    python3 -I scripts/sources/act.py all --raw <directory>       # every election in the register

The Assembly is elected by Hare-Clark: five electorates of five members since 2016, and three
(Brindabella 5, Ginninderra 5, Molonglo 7) from 1995 to 2012. A contest's candidates are in the
order the commission lists them, by ballot-paper group; each member elected has the order of
election. What is read, all of it under www.elections.act.gov.au, changes with the years:

    2016-2024  the results site's page for each electorate (.../<year>-election-results/
               electorate-results?select=<electorate>): every candidate's first preferences and
               share, the formal and informal vote, the quota and the roll. The order of election
               is the remarks of the electorate's "Table 2" scrutiny sheet (.xlsx, linked from the
               election's distribution-of-preferences page), whose first count is held against
               the page's first preferences.
    2008-2012  the Table 2 sheets alone for the candidates, their parties, first preferences (its
               first count), the quota and the order of election: the 2008 "results by electorate"
               page is an earlier count than the final one, and 2012 has no page by candidate. The
               informal vote and the roll are the 2012 "results by electorate and by party" page
               and Table 1.1 of the 2008 Election Statistics (a PDF, read with pdftotext). No
               share is published by candidate: it is worked out.
    1995-2004  each electorate's first-preferences page (candidates by group, votes, shares,
               formal, informal, roll, quota), and the election's list of elected candidates for
               the order of election. That list is in order of election: the 2001 page says so,
               and those of 1995, 1998 and 2004 were held by eye against the commission's
               distributions of preferences (a scan for 1995, .xls workbooks after), which the
               standard library cannot read.

A casual vacancy is filled by a recount of the ballot papers that elected the vacating member, among
the unsuccessful candidates who apply: a contest of kind "countback". data/sources/act.json lists
them ("vacancies": electorate, heldOn, cause, replaces, and "sheet", the address of the published
count; heldOn is the day of the recount where the commission gives it, else the day the result was
declared). A candidate's votes are those counted to them once the vacating member's papers were all
distributed, to the nearest whole vote (a recount's are fractions; the shares are of the votes as
counted); the party is the one the candidate stood for at the general election. The counts read
are the tables on the casual-vacancies pages of the third and fourth Assemblies, and those
scrutiny sheets (PDF, Table 2 / Table II, votes) whose text pdftotext can read. A vacancy listed with "unread" in place of "sheet" has a count the loader cannot read (a
scan, or a sheet whose sideways names come out of pdftotext as noise), and is left out.

An ungrouped candidate is "Independent" unless the commission names a party beside the name; a
group with no name is a group of independents.
"""

import html
import os
import re
import sys

sys.dont_write_bytecode = True  # no __pycache__ beside the scripts
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import common  # noqa: E402

SITE = "https://www.elections.act.gov.au"
PAST = SITE + "/elections/previous-assembly-elections/%s-election"
RESULTS = SITE + ("/elections_and_voting/past_act_legislative_assembly_elections/%s-election/"
                  "%s-election-results/electorate-results?select=%s")

# What each election's pages are called, under its own page (PAST).
PAGES = {
    "2024": {"distribution": "distribution-of-preferences-2024", "site": True},
    "2020": {"distribution": "distribution-of-preferences-2020", "site": True},
    "2016": {"distribution": "2016-distribution-of-preferences", "site": True},
    "2012": {"distribution": "2012-distribution-of-preferences",
             "totals": "2012-election-results-by-electorate-and-by-party"},
    "2008": {"distribution": "2008-distribution-of-preferences",
             "statistics": SITE + "/__data/assets/pdf_file/0009/2466972/Election-Statistics-2008-publication.pdf"},
    "2004": {"first": "2004-%s-first-preferences", "elected": "2004-list-of-elected-candidates"},
    "2001": {"first": "%s-first-preferences-2001", "elected": "list-of-elected-candidates-2001"},
    "1998": {"first": "%s-first-preferences", "elected": "list-of-elected-candidates"},
    "1995": {"first": "1995-%s-first-preferences", "elected": "1995-list-of-elected-candidates"},
}
EARLY = ("Brindabella", "Ginninderra", "Molonglo")  # the electorates of 1995 to 2012


def count(text):
    """A published whole number ("9,236"), or None."""
    digits = str(text).replace(",", "").strip()
    return int(digits) if digits.isdigit() else None


def key(name):
    """A name as it is matched between two of the commission's lists."""
    return re.sub(r"[^a-z]", "", name.lower())


def text_of(markup):
    return re.sub(r"\s+", " ", html.unescape(re.sub(r"<[^>]+>", " ", markup)).replace("\xa0", " ")).strip()


def page_of(raw, url, problems):
    body = raw.get(url)
    if body is None:
        problems.append("the commission's page is gone: %s" % url)
        return ""
    return body.decode("utf-8", "replace")


def links(page):
    """[(address, text)] for every link in a page."""
    return [(html.unescape(href), text_of(inner))
            for href, inner in re.findall(r'<a[^>]+href="([^"]+)"[^>]*>(.*?)</a>', page, re.S | re.I)]


def surname_first(listed):
    """"Given SURNAME", as a scrutiny sheet prints a name, as "SURNAME, Given"."""
    def capitals(word):
        letters = re.sub(r"[^A-Za-z]", "", word)
        for prefix in ("Mac", "Mc"):
            if letters.startswith(prefix) and letters[len(prefix):].isupper():
                return True
        return len(letters) > 1 and letters.isupper()

    words = listed.split()
    at = next((index for index, word in enumerate(words) if index and capitals(word)), len(words) - 1)
    return "%s, %s" % (" ".join(words[at:]), " ".join(words[:at]))


def one(name, party, votes, pct, order=None):
    return {"name": name, "party": party, "votes": votes, "pct": pct, "swing": "",
            "elected": order is not None, "order": order, "finalVotes": None, "finalPct": ""}


def contest_of(electorate, held_on, seats, totals, source, standing):
    formal, informal = totals.get("formal"), totals.get("informal")
    return {"electorate": electorate, "heldOn": held_on, "kind": "general", "cause": "", "replaces": "", "seats": seats,
            "enrolled": totals.get("enrolled"), "formal": formal, "informal": informal,
            "turnout": formal + informal if None not in (formal, informal) else None, "quota": totals.get("quota"),
            "outcome": "", "swing": "", "finalCount": "", "source": source, "candidates": standing}


def place(elected, standing, problems, where):
    """Give each member elected the order of election. `elected` is {name as listed: order};
    a name is matched whole, and failing that by a surname only one candidate has."""
    for listed, order in elected.items():
        found = [c for c in standing if key(c["name"]) == key(listed)]
        if not found:
            found = [c for c in standing if key(c["name"]).endswith(key(listed.split()[-1]))]
        if len(found) != 1:
            problems.append("%s: %d candidates are the %s elected %d" % (where, len(found), listed, order))
            continue
        found[0]["elected"], found[0]["order"] = True, order


# 2016 on: the results site.

def site_results(raw, year, electorate, notes, problems):
    """(candidates, totals) from the results site's page for an electorate. The page holds every
    electorate's table and shows the one selected."""
    where = "%s %s" % (electorate, year)
    page = page_of(raw, RESULTS % (year, year, electorate), problems)
    numbers = {name.strip(): value for value, name in re.findall(r'<option value="(\d+)"[^>]*>([^<]+)</option>', page)}
    start = page.find('id="ElectorateResults%s"' % numbers.get(electorate, "?"))
    if start < 0:
        problems.append("%s: the results page has no table for it" % where)
        return [], {}
    end = page.find('id="ElectorateResults', start + 1)
    labels = {"Formal Votes": "formal", "Informal Votes": "informal", "Total Votes": "total", "Quota": "quota",
              "Enrolment": "enrolled"}
    party, standing, totals = "", [], {}
    for row in common.table_rows(page[start:end if end > 0 else len(page)]):
        if len(row) == 2 and row[1].startswith("Swing"):
            party = row[0]
        elif len(row) == 4 and count(row[1]) is not None:
            if row[0] in labels:
                totals[labels[row[0]]] = count(row[1])
            elif row[0] != "Group Total":
                standing.append(one(notes.person(row[0]), notes.party(party), count(row[1]), row[2].rstrip("%")))
    if None not in (totals.get("formal"), totals.get("informal"), totals.get("total")):
        if totals["formal"] + totals["informal"] != totals["total"]:
            problems.append("%s: the page's formal and informal votes do not add to its total" % where)
    return standing, totals


# 2008 on: the scrutiny sheets.

def sheet_links(raw, year, problems):
    """{electorate: the address of its Table 2 workbook} from the distribution-of-preferences page."""
    url = "%s/%s" % (PAST % year, PAGES[year]["distribution"])
    found = {}
    for href, text in links(page_of(raw, url, problems)):
        match = re.match(r"(\w+) table 2\b", text, re.I)
        if match and href.lower().endswith(".xlsx"):
            found.setdefault(match.group(1), href)
    return found


def table2(raw, url, problems, where):
    """A Table 2 scrutiny sheet (votes): {"quota", "seats", "names": [(name as printed, its group)],
    "first": [first preferences], "elected": {name as printed: order}}."""
    if raw.get(url) is None:
        problems.append("%s: the commission's scrutiny sheet is gone (%s)" % (where, url))
        return None
    rows = list(common.xlsx_sheets(raw.path(url)).values())[0]
    top = " ".join(cell for row in rows[:4] for cell in row if "=" in cell or count(cell) is not None)
    quota = re.search(r"Quota\s*=\s*([\d,]+)", top)
    seats = re.search(r"Number of vacancies\s*=\s*(\d+)", top, re.I)
    head = next((index for index, row in enumerate(rows) if row and row[0].strip() == "Count"), None)
    first = next((row for row in rows if row and row[0].strip() == "1"), None)
    if None in (quota, seats, head, first):
        problems.append("%s: the scrutiny sheet is not laid out as a Table 2 (%s)" % (where, url))
        return None
    groups = rows[head]
    width = next(index for index, cell in enumerate(groups) if cell.startswith("Votes Exhausted"))
    names = []
    if rows[head + 1][0].strip() == "1" and all("," in cell for cell in groups[1:width]):
        for cell in groups[1:width]:  # 2008: "CL, Brendan SMYTH" in the one row
            group, _, name = cell.partition(",")
            names.append((name.strip(), group.strip()))
    else:  # a row of groups, each over its first candidate, and a row of names: the one headed
        # "Count" is the groups' (2012 to 2020) or the names' (2024)
        above = head - 1 if rows[head + 1][0].strip() == "1" else head
        group = ""
        for index in range(1, width):
            group = (rows[above] + [""] * width)[index].strip() or group
            names.append(((rows[above + 1] + [""] * width)[index].strip(), group))
    votes = [count(cell) for cell in (first + [""] * width)[1:width]]
    if None in votes or any(not name for name, _ in names):
        problems.append("%s: the scrutiny sheet's first count does not give every candidate a vote" % where)
        return None
    elected = {}
    for row in rows:
        for cell in row:
            for sentence in re.split(r"\.(?!\d)", cell):
                match = re.match(r"\s*(.+?),? elected (\d+)\s*$", sentence)
                if match:
                    elected[match.group(1).strip()] = int(match.group(2))
    return {"quota": count(quota.group(1)), "seats": int(seats.group(1)), "names": names, "first": votes, "elected": elected}


def sheet_totals(raw, year, problems):
    """{electorate: {"formal", "informal", "enrolled"}} for an election with no results site."""
    totals = {}
    if "totals" in PAGES[year]:  # 2012: the page of results by electorate and by party
        rows = common.table_rows(page_of(raw, "%s/%s" % (PAST % year, PAGES[year]["totals"]), problems))
        names = next((row for row in rows if row and row[0] in EARLY), [])
        labels = {"Formal": "formal", "Informal": "informal", "Roll": "enrolled", "Quota": "quota"}
        for row in rows:
            if row and row[0] in labels:
                for index, name in enumerate(names[:len(EARLY)]):
                    if len(row) > 1 + 4 * index and count(row[1 + 4 * index]) is not None:
                        totals.setdefault(name, {})[labels[row[0]]] = count(row[1 + 4 * index])
    else:  # 2008: Table 1.1 of the Election Statistics
        url = PAGES[year]["statistics"]
        if raw.get(url) is None:
            problems.append("the commission's Election Statistics are gone (%s)" % url)
            return totals
        lines = common.pdf_text(raw.path(url)).splitlines()
        start = next((index for index, line in enumerate(lines) if "Table 1.1" in line and "Summary" in line), None)
        if start is None:
            problems.append("the Election Statistics have no Table 1.1 (%s)" % url)
            return totals
        names = []
        for line in lines[start:start + 40]:
            words = line.split()
            if not names and all(name in words for name in EARLY):
                names = [word for word in words if word in EARLY]
            elif names and words and words[0] in ("Formal", "Informal"):
                for name, votes in zip(names, re.findall(r"(\d+)\s+[\d.]+%", line)):
                    totals.setdefault(name, {})[words[0].lower()] = int(votes)
            elif names and words and words[0] == "Enrolment":
                for name, roll in zip(names, words[1:]):
                    totals.setdefault(name, {})["enrolled"] = count(roll)
                break
    return totals


def from_sheets(raw, year, election, notes, problems):
    """An election from 2008 on: a contest for each electorate with a Table 2."""
    contests = []
    workbooks = sheet_links(raw, year, problems)
    if not workbooks:
        problems.append("the distribution-of-preferences page links no Table 2 workbooks")
    published = {} if PAGES[year].get("site") else sheet_totals(raw, year, problems)
    for electorate, url in workbooks.items():
        where = "%s %s" % (electorate, year)
        sheet = table2(raw, url, problems, where)
        if sheet is None:
            continue
        if PAGES[year].get("site"):
            standing, totals = site_results(raw, year, electorate, notes, problems)
            source = RESULTS % (year, year, electorate)
            # Held against each other by the votes alone: the two do not always spell a name alike.
            if sorted(sheet["first"]) != sorted(c["votes"] for c in standing):
                problems.append("%s: the results page's first preferences are not the scrutiny sheet's first count" % where)
            if totals.get("quota") != sheet["quota"]:
                problems.append("%s: the page's quota is %s, the scrutiny sheet's %s" % (where, totals.get("quota"), sheet["quota"]))
        else:
            formal = sum(sheet["first"])
            totals = dict(published.get(electorate, {}))
            if totals.get("formal") != formal:
                problems.append("%s: the scrutiny sheet's first count adds to %d; the formal vote published is %s" % (
                    where, formal, totals.get("formal")))
            if totals.get("quota", sheet["quota"]) != sheet["quota"]:
                problems.append("%s: the quota published is %s, the scrutiny sheet's %s" % (where, totals["quota"], sheet["quota"]))
            totals["quota"] = sheet["quota"]
            standing = [one(notes.person(surname_first(name)), notes.party(group), votes, common.share(votes, formal))
                        for (name, group), votes in zip(sheet["names"], sheet["first"])]
            source = url
        place(dict((notes.person(surname_first(name)), order) for name, order in sheet["elected"].items()),
              standing, problems, where)
        contests.append(contest_of(electorate, election["heldOn"], sheet["seats"], totals, source, standing))
    return contests


# 1995 to 2004: the first-preferences pages.

def elected_list(raw, url, problems):
    """{electorate: [names, in order of election]} from a list of elected candidates."""
    found = {}
    for row in re.findall(r"<tr[^>]*>(.*?)</tr>", page_of(raw, url, problems), re.S | re.I):
        cells = re.findall(r"<t[dh][^>]*>(.*?)</t[dh]>", row, re.S | re.I)
        if len(cells) != 2 or text_of(cells[0]) not in EARLY:
            continue
        for line in re.split(r"<br[^>]*>|</p>|</li>", cells[1], flags=re.I):
            name = re.split(r"\s+[-\u2013]\s*|[-\u2013]\s+", text_of(line), maxsplit=1)[0]
            name = re.sub(r"^(Mr|Mrs|Ms|Dr)\.?\s+", "", name).strip()
            if name:
                found.setdefault(text_of(cells[0]), []).append(name)
    return found


def first_preferences(raw, url, notes, problems, where):
    """(candidates, totals) from an electorate's first-preferences page: a table to a group, its
    heading "A) Liberal Party", then one of totals."""
    labels = {"Total Formal Votes": "formal", "Informal Votes": "informal", "Total Votes": "total",
              "Electorate Total": "total", "Enrolment": "enrolled", "Quota": "quota"}
    group, ungrouped, standing, totals = "", False, [], {}
    for row in common.table_rows(page_of(raw, url, problems)):
        if len(row) != 3:
            continue
        if row[1] == "Votes":  # a heading: the group's letter and its name, if it has one
            ungrouped = row[0].startswith("Ungrouped")
            group = re.sub(r"^[A-Z]\)\s*|^[A-Z]\s+(?=[A-Z])", "", row[0]).strip()
        elif row[0] in labels:
            totals[labels[row[0]]] = count(row[1])
        elif count(row[1]) is not None and not re.search(r"\btotal$", row[0], re.I):
            name, party, beside = row[0], group, ""
            initials = re.match(r"(.*?)(?:,\s*([A-Z]{2,})|\s*\(([A-Z]{2,})\))\s*$", name)
            if initials and "," in initials.group(1):  # "TRUDINGER, Maria, NGGP", "SIMSONS, John (ACTEP)"
                name, beside = initials.group(1), initials.group(2) or initials.group(3)
            if "," not in name:  # "DUNDAS Roslyn"
                name = re.sub(r"^((?:[A-Z][A-Z'-]+ ?)+) ", lambda found: found.group(1).strip() + ", ", name)
            if ungrouped or not group:
                party = beside or "Independent"
            standing.append(one(notes.person(name), notes.party(party), count(row[1]), row[2]))
    if not standing or "formal" not in totals:
        problems.append("%s: no table of first preferences on the commission's page (%s)" % (where, url))
    if None not in (totals.get("formal"), totals.get("informal"), totals.get("total")):
        if totals["formal"] + totals["informal"] != totals["total"]:
            problems.append("%s: the page's formal and informal votes do not add to its total" % where)
    return standing, totals


def from_pages(raw, year, election, notes, problems):
    """An election of 1995 to 2004: a contest for each electorate's first-preferences page."""
    contests = []
    elected = elected_list(raw, "%s/%s" % (PAST % year, PAGES[year]["elected"]), problems)
    for electorate in EARLY:
        where = "%s %s" % (electorate, year)
        url = "%s/%s" % (PAST % year, PAGES[year]["first"] % electorate.lower())
        standing, totals = first_preferences(raw, url, notes, problems, where)
        members = elected.get(electorate, [])
        if not members:
            problems.append("%s: the list of elected candidates has nobody for it" % where)
        place(dict((name, order) for order, name in enumerate(members, 1)), standing, problems, where)
        contests.append(contest_of(electorate, election["heldOn"], len(members), totals, url, standing))
    return contests


# Casual vacancies.

def page_count(raw, vacancy, problems, where):
    """{name: votes} and the winner, from a table on a casual-vacancies page (1996 to 2001). The
    tables follow one another down the page, each under the vacating member's name."""
    page = page_of(raw, vacancy["sheet"], problems)
    surname = vacancy["replaces"].split()[-1]
    at = [found.end() for found in re.finditer(r"<h\d[^>]*>[^<]*%s\s*</h\d>" % re.escape(surname), page)]
    table = re.search(r"<table.*?</table>", page[at[-1]:] if at else "", re.S | re.I)
    if not table:
        problems.append("%s: no table of the recount on the commission's page" % where)
        return {}, ""
    rows = common.table_rows(table.group(0))
    votes, winner = {}, ""
    if rows and rows[0] and rows[0][0] == "Count":  # a distribution: a column to a candidate
        names = [re.sub(r"\s*\(.*", "", cell).replace("- ", "") for cell in rows[0][1:] if "," in cell]
        first = [count(cell) for cell in rows[1][1:1 + len(names)]]
        votes = dict(zip(names, first))
        elected = re.search(r"(\w+) elected", " ".join(rows[-1]))
        winner = next((name for name in names if elected and name.startswith(elected.group(1))), "")
    else:  # the final result: a row to a candidate, the last column the votes
        for row in rows[1:]:
            if len(row) >= 3 and "," in row[0] and count(row[-1]) is not None:
                votes[row[0]] = count(row[-1])
        winner = max(votes, key=votes.get) if votes else ""
    return votes, winner


PRINTED = r"[A-Z][a-z]+(?:[- ][A-Z][a-z]+)* (?:Mc|Mac|O'|D'|de |van |von )?[A-Z][A-Z'-]+(?: [A-Z][A-Z'-]+)*"  # "Val JEFFERY"


def sheet_count(raw, vacancy, problems, where):
    """{name: votes} and the winner, from a scrutiny sheet's table of votes (PDF). The names head
    the columns sideways, so pdftotext scatters them over several lines, each at its column: they
    are put back in order by where they start. The votes are the line of totals that ends the
    distribution of the vacating member's papers, whose own column is among the candidates'."""
    url = vacancy["sheet"]
    if raw.get(url) is None:
        problems.append("%s: the commission's scrutiny sheet is gone (%s)" % (where, url))
        return {}, ""
    lines = common.pdf_text(raw.path(url)).splitlines()
    top = next((index for index, line in enumerate(lines) if "Total votes to be distributed" in line), None)
    if top is None:
        problems.append("%s: the scrutiny sheet has no table of votes (%s)" % (where, url))
        return {}, ""
    stop = next((index for index in range(top + 1, len(lines)) if "Number of formal papers" in lines[index]), len(lines))
    whole = float(re.search(r"distributed\D*([\d.]+)", lines[top]).group(1))
    lines = lines[top + 1:stop]
    first = next((index for index, line in enumerate(lines) if re.match(r"\s*1\s+-?\s*\d", line)), None)
    surname = vacancy["replaces"].split()[-1].upper()
    done = next((line for line in lines[first or 0:] if "fully excluded" in line and surname in line.upper()), None)
    winner = re.search(r"(%s) elected 1\b" % PRINTED, " ".join(lines))
    columns = sorted((found.start(), found.group(0)) for line in lines[:first or 0] if "Table" not in line
                     for found in re.finditer(PRINTED, line))
    names = [listed for _, listed in columns]
    member = [index for index, listed in enumerate(names) if listed.split()[-1].upper() == surname]
    if None in (first, done, winner) or len(member) != 1:
        problems.append("%s: the scrutiny sheet's table of votes cannot be read (%s)" % (where, url))
        return {}, ""
    figures = re.findall(r"-\s?\d[\d,]*(?:\.\d+)?|\d[\d,]*(?:\.\d+)?", done[:re.search(r"[A-Za-z]", done).start()])
    numbers = [float(figure.replace(",", "").replace(" ", "")) for figure in figures]
    if not numbers or abs(numbers[-1] - whole) > 0.5:
        problems.append("%s: the scrutiny sheet's totals do not end at the votes to be distributed (%s)" % (where, url))
        return {}, ""
    numbers = numbers[:-1]
    # A column with nothing in it prints nothing: the member's own, once emptied, and the loss by
    # fraction. The reading that adds up to the whole vote is the one taken.
    for printed in (True, False):  # the member's column: a nought, or nothing
        for loss in (True, False):
            cells = list(numbers)
            if len(cells) != len(names) - (not printed) + 1 + loss:  # the candidates, the exhausted, the loss
                continue
            if printed and cells.pop(member[0]) != 0:
                continue
            if abs(sum(cells) - whole) < 0.5:
                standing = [listed for index, listed in enumerate(names) if index != member[0]]
                return dict((surname_first(listed), votes) for listed, votes in zip(standing, cells)), surname_first(winner.group(1))
    problems.append("%s: the scrutiny sheet's totals do not add to the votes to be distributed (%s)" % (where, url))
    return {}, ""


def countbacks(raw, election, until, general, notes, problems):
    """The countbacks of a parliament that data/sources/act.json lists with a published count."""
    contests = []
    for vacancy in notes.vacancies.values():
        if not election["heldOn"] < vacancy["heldOn"] or (until and vacancy["heldOn"] >= until):
            continue
        where = "%s %s" % (vacancy["electorate"], vacancy["heldOn"])
        if not vacancy.get("sheet"):
            continue
        before = [c for c in general if c["electorate"] == vacancy["electorate"]]
        if not before:
            problems.append("%s: no general election there to recount" % where)
            continue
        read = sheet_count if vacancy["sheet"].lower().endswith(".pdf") else page_count
        votes, winner = read(raw, vacancy, problems, where)
        if not votes:
            continue
        whole = sum(votes.values())
        standing = []
        for listed, counted in votes.items():
            written = notes.person(listed)
            stood = [c for c in before[0]["candidates"] if key(c["name"]) == key(written)]
            if len(stood) != 1:
                stood = [c for c in before[0]["candidates"] if key(c["name"]).endswith(key(written.split()[-1]))
                         and key(c["name"])[0] == key(written)[0]]
            if len(stood) != 1:
                problems.append("%s: %s did not stand there at the general election" % (where, written))
                continue
            standing.append(one(stood[0]["name"], stood[0]["party"], int(round(counted)), common.share(counted, whole)))
            standing[-1]["elected"] = key(listed) == key(winner)
        if len(standing) != len(votes) or sum(c["elected"] for c in standing) != 1:
            problems.append("%s: the recount is left out" % where)
            continue
        contest = contest_of(vacancy["electorate"], vacancy["heldOn"], 1, {}, vacancy["sheet"], standing)
        contest.update(kind="countback", cause=vacancy["cause"], replaces=vacancy["replaces"])
        contests.append(contest)
    return contests


def load(raw, year, notes):
    election, until = common.parliament("act", year)
    problems = []
    if year not in PAGES:
        sys.exit("the loader has no pages for %s (it has %s)" % (year, ", ".join(sorted(PAGES))))
    if "distribution" in PAGES[year]:
        contests = from_sheets(raw, year, election, notes, problems)
    else:
        contests = from_pages(raw, year, election, notes, problems)
    contests += countbacks(raw, election, until, contests, notes, problems)
    return election, contests, problems


def main(argv):
    wanted, raw = common.arguments(argv)
    notes = common.Notes("act")
    if wanted == ["all"]:
        wanted = [e["id"].split("-", 1)[1] for e in common.register("act")]
    failed = 0
    for year in wanted:
        election, contests, problems = load(raw, year, notes)
        held = sum(1 for contest in contests if contest["kind"] == "general")
        if not held or election.get("electorates", held) != held:  # nothing is written over with less
            print("%s: not written: the general election was read in %d electorates" % (election["id"], held))
            for problem in problems:
                print("  " + problem)
            failed += 1
            continue
        where, what = common.write("act", election["id"], contests)
        print("%s: %d contests, %d candidates; %s %s" % (
            election["id"], len(contests), sum(len(c["candidates"]) for c in contests), where, what))
        for problem in problems:
            print("  " + problem)
        failed += bool(problems)
    if notes.unlisted:
        print("party names data/sources/act.json does not list (kept as the commission wrote them):")
        for label in sorted(notes.unlisted):
            print("  " + label)
    print("%d requests made; the rest read from %s" % (raw.fetched, raw.directory))
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
