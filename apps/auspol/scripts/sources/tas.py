"""Tasmania: the House of Assembly from the Tasmanian Electoral Commission.

    python3 -I scripts/sources/tas.py 2024 --raw <directory>      # from the app directory
    python3 -I scripts/sources/tas.py all --raw <directory>       # every election this can read

The House is elected by Hare-Clark: five divisions, each returning five members (1998 to 2021) or
seven (before and since). A division's contest is one file entry with "seats" above 1: every
candidate's first preferences, the quota, and the order in which the members were elected.

What is read, from www.tec.tas.gov.au:

    2018 on   each division's results page (house-of-assembly/<election>/results/<division>/), and
              the two pieces it is assembled from in the browser: the distribution of preferences
              as it ended (who was elected, and in what order) and the first preferences (with the
              formal and informal votes and the roll). The 2018 page holds both itself.
    2006 to   the commission's report on the parliamentary elections of those years (a PDF, read
    2014      with pdftotext): the pages for 2014 show their tallies as pictures, and those for
              2010 and 2006 list only the members elected. A division's candidates, parties and
              first preferences are the totals on the last page of its first preferences by
              polling place; the roll is the voting summary's; the order of election is the
              remarks of its scrutiny sheet ("GUTWEIN elected 1"). The report prints no quota for
              2006, and a quota beside 2010's and 2014's party strengths: the quota here is the
              formal vote over one more than the seats, plus one, and has to be found in the
              report (beside the party strengths, or as a member's total on the scrutiny sheet).
    1998,     the reports of those years, set out much as the later ones. A party's name can be
    1996      spread across its line, stand above its figures or run on below them; the scrutiny
              sheet prints the quota, and its remarks ("Cox Elected 4 James" / "Elected 5") can
              run on to the next line. Where two of a surname stood and the remark gives no
              initial, the member is the one the report's candidate details mark as elected.
    recounts  a casual vacancy is filled by recounting the ballot papers that elected the member
              who left, among the unelected candidates of the same election who consent. The
              commission publishes each recount as a one-page sheet: a PDF of its own from 2015
              (house-of-assembly/Recounts/Results/<year>/), a page of the report before that
              (its web copies of 2008 to 2011 are pictures; the reports to 2002 give only the day
              a recount "commenced at noon", which is its date here). data/sources/tas.json points to each
              from "vacancies" ("sheet", and "page" within a report), with the member replaced and
              the cause the sheet states. A sheet is read with pdftotext's word positions: a
              column to a candidate.

A recount is a contest of kind "countback". Its votes are the first count (the departed member's
papers as distributed), its shares are of the votes then with candidates, and it has no formal
vote: exhausted papers and fractions lost make up the rest of the quota recounted. Where the
recount ran on until two candidates were left, their totals then are its final count. A
candidate's name and party are those the general election listed them under.

A vacancy with "unread" in place of "sheet" is a recount known to have been held whose sheet
cannot be read: it is skipped here, and the seed says it is missing.

Not read: 2002. Its report (1999-2002.pdf) has the first preferences as text, but its scrutiny
sheets (pages 89 to 93) are scans, and nothing else the commission publishes gives the order in
which the members were elected. With it go the recounts of that parliament (Denison 2004, Lyons
2005, in the 2003-2006 report), which need its candidates. 1992 and earlier are scans.

A division keeps, through a parliament, the name it was elected under: the Denison elected in March
2018 was renamed Clark that year, and its 2019 recount (which the commission heads "Clark") is
Denison's here, as the members it concerns were Denison's.
"""

import html
import json
import os
import re
import subprocess
import sys

sys.dont_write_bytecode = True  # no __pycache__ beside the scripts
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import common  # noqa: E402

SITE = "https://www.tec.tas.gov.au"
HOUSE = SITE + "/house-of-assembly"

# Where each election's division pages are, and how each spells its divisions in the address.
PAGES = {
    "2025": (HOUSE + "/elections-2025/results/%s/index.html", ("bass", "braddon", "clark", "franklin", "lyons")),
    "2024": (HOUSE + "/elections-2024/results/%s/index.html", ("bass", "braddon", "clark", "franklin", "lyons")),
    "2021": (HOUSE + "/StateElection2021/results/%s/index.html", ("bass", "braddon", "clark", "franklin", "lyons")),
    "2018": (HOUSE + "/StateElection2018/Results/%s/index.html", ("Bass", "Braddon", "Denison", "Franklin", "Lyons")),
}

# The elections whose pages give no figures as text (2014's are pictures; 2010 and 2006 have only the
# members elected): the commission's report on the parliamentary elections of those years.
REPORTS = {
    "2014": SITE + "/info/Publications/ElectionReports/Report%20on%20Parliamentary%20elections%202011%20to%202014.pdf",
    "2010": SITE + "/info/Publications/ElectionReports/2007-2010ParlReport/2007-2010BlueBook.pdf",
    "2006": SITE + "/info/Publications/ElectionReports/2003-2006/2003-2006ParlReportFull.pdf",
    "1998": SITE + "/info/Publications/ElectionReports/1998.pdf",
    "1996": SITE + "/info/Publications/ElectionReports/1995-1997.pdf",
}
DIVISIONS = ("Bass", "Braddon", "Denison", "Franklin", "Lyons")

MONTHS = ("january", "february", "march", "april", "may", "june", "july", "august", "september", "october",
          "november", "december")
HEADING = "\x01"


def count(text):
    """A published whole number ("10 830", "8,491"), or None."""
    digits = re.sub(r"[ ,\u00a0]", "", text or "")
    return int(digits) if digits.isdigit() else None


def lines_of(page):
    """A page's text, a line to a row of a table or of its layout, a heading marked as one."""
    page = re.sub(r"<!--.*?-->", "", page, flags=re.S)
    page = re.sub(r"<(script|style)\b.*?</\1>", "", page, flags=re.S | re.I)
    page = re.sub(r"<(h[1-6]|note)\b[^>]*>(.*?)</\1>", lambda m: "\n%s%s\n" % (HEADING, m.group(2)), page, flags=re.S | re.I)
    page = re.sub(r"</(tr|div|li)>|<br[^>]*>", "\n", page, flags=re.I)
    text = html.unescape(re.sub(r"<[^>]+>", " ", page)).replace("\xa0", " ").replace("\u2019", "'")
    lines = [re.sub(r"\s+", " ", line).strip() for line in text.split("\n")]
    return [line for line in lines if line and line != HEADING]


def assembled(raw, url, problems):
    """A division's page with the pieces the browser fetches into it put in their places."""
    body = raw.get(url)
    if body is None:
        problems.append("the commission has no page at %s" % url)
        return ""
    page = body.decode("utf-8", "replace")

    def piece(match):
        if "/results/" not in match.group(1):
            return ""  # the site's header and footer
        part = raw.get(SITE + match.group(1))
        if part is None:
            problems.append("the commission has nothing at %s" % (SITE + match.group(1)))
            return ""
        return part.decode("utf-8", "replace")

    return re.sub(r'<div w3-include-html="([^"]+)"></div>', piece, page)


CANDIDATE = re.compile(r"^(?:\u2022\s*)?([^\d,]+,\s*[^\d]+?)\s+(\d[\d ,]*?)(?:\s*(Elected\s*(\d+)|Excluded))?$")


def tables(lines):
    """({section: [(group, name as listed, votes, order of election or None)]}, {label: number})
    from a division's page: the candidates under "Distribution of preferences" (their votes as the
    count ended) and under "First preferences", and the figures beside them."""
    listed = {"distribution": [], "first": []}
    figures = {}
    section, group = None, None
    for line in lines:
        if line.startswith(HEADING):
            title = line[1:].strip()
            if re.search(r"distribution of preferences", title, re.I):
                section, group = "distribution", None
            elif re.fullmatch(r"(progressive )?first preferences", title, re.I):
                section, group = "first", None
            elif re.search(r"polling place|related information", title, re.I):
                section = None
            elif section and not re.fullmatch(r"summary|(division of )?(bass|braddon|clark|denison|franklin|lyons)", title, re.I):
                group = title
            continue
        if section is None:
            continue
        found = CANDIDATE.match(line)
        if found and group:
            order = int(found.group(4)) if found.group(4) else None
            listed[section].append((group, re.sub(r"\s+", " ", found.group(1)), count(found.group(2)), order))
            continue
        found = re.match(r"^(Quota|Progressive Quota|Quota \(progressive\)|Total formal votes|Informal ballot papers|"
                         r"Total ballot papers counted|Electors on roll|Exhausted|Loss by fraction):?\s+([\d ,]+)$", line, re.I)
        if found and count(found.group(2)) is not None:
            label = "quota" if "quota" in found.group(1).lower() else found.group(1).lower()
            figures.setdefault((section, label), count(found.group(2)))
    return listed, figures


def party_of(group, notes):
    """The party of a column of the ballot paper. Candidates with no registered party stand in a
    lettered group of their own or ungrouped: independents either way."""
    if re.fullmatch(r"group [a-z]+|ungrouped|independents?", group.strip(), re.I):
        return "Independent"
    return notes.party(group)


def division(raw, url, electorate, election, seats, notes, problems):
    """One division's general election, from its results page."""
    where = "%s %s" % (electorate, election["heldOn"])
    lines = lines_of(assembled(raw, url, problems))
    listed, figures = tables(lines)
    first, ended = listed["first"], listed["distribution"]
    if not first:
        problems.append("%s: no first preferences on %s" % (where, url))
        return None
    orders = {name: order for _, name, _, order in ended}
    if sorted(name for _, name, _, _ in first) != sorted(orders):
        problems.append("%s: the distribution of preferences does not list the candidates the first preferences do" % where)
    formal = figures.get(("first", "total formal votes"))
    informal = figures.get(("first", "informal ballot papers"))
    turnout = figures.get(("first", "total ballot papers counted"))
    if turnout is None and None not in (formal, informal):
        turnout = formal + informal
    quota = figures.get(("distribution", "quota"), figures.get(("first", "quota")))
    if formal is not None and figures.get(("distribution", "total formal votes"), formal) != formal:
        problems.append("%s: the two tables differ on the formal vote" % where)
    if formal is not None and quota != formal // (seats + 1) + 1:
        problems.append("%s: the quota is %s; a formal vote of %d makes it %d" % (where, quota, formal, formal // (seats + 1) + 1))
    stated = [int(n) for line in lines for n in re.findall(r"(\d+) to be elected|to be elected: (\d+)", line)[:1] for n in n if n]
    if stated and stated[0] != seats:
        problems.append("%s: the page says %d to be elected, the register's chamber makes it %d" % (where, stated[0], seats))
    standing = [common.candidate(notes.person(name), party_of(group, notes), votes, formal,
                                 elected=orders.get(name) is not None, order=orders.get(name))
                for group, name, votes, _ in first]
    return {
        "electorate": electorate, "heldOn": election["heldOn"], "kind": "general", "cause": "", "replaces": "",
        "seats": seats, "enrolled": figures.get(("first", "electors on roll"), figures.get(("distribution", "electors on roll"))),
        "formal": formal, "informal": informal, "turnout": turnout, "quota": quota,
        "outcome": "", "swing": "", "finalCount": "", "source": url, "candidates": standing}


def fields(line):
    """A line of a report's table as its cells: they are set apart by tabs or by two spaces or more
    (a single space is inside a name, or groups the digits of a number)."""
    line = line.replace("\u2019", "'").replace("\u2013", "-")
    return [cell.strip() for cell in re.split(r"\t|\s{2,}", line.strip()) if cell.strip()]


def listed_name(label):
    """"SURNAME Given names" as "SURNAME, Given names", or None if the line is not a candidate's:
    the surname is the words in capitals ("McLEAN", "WHISH-WILSON", "O'BYRNE"), with any particle
    before them ("van der LINDE-KEEP", "De WILLIAMS")."""
    def capitals(word):
        bare = re.sub(r"(^|-)(Mc|Mac)", r"\1", word)
        return len(bare) > 1 and bare.upper() == bare and re.search(r"[A-Z]", bare) is not None

    words = label.split()
    ends = [index for index, word in enumerate(words) if capitals(word)]
    if not ends or ends[-1] == len(words) - 1:
        return None
    if any(not capitals(word) and word.lower() not in ("van", "der", "den", "de", "di", "du", "la", "le", "von", "st")
           for word in words[:ends[-1]]):
        return None
    return "%s, %s" % (" ".join(words[:ends[-1] + 1]), " ".join(words[ends[-1] + 1:]))


def remark(line):
    """What a scrutiny sheet's line says after its figures: "Cox Elected 4 James"."""
    words, kept = line.split(), []
    while words:
        if re.search(r"\d", words[-1]) and not (re.fullmatch(r"\d,?", words[-1]) and len(words) > 1 and words[-2].lower() == "elected"):
            break
        kept.insert(0, words.pop())
    return " ".join(kept)


def details(pages, electorate):
    """(the names, the names marked as elected) in a report's candidate details for a division
    (Appendix C): a line to a candidate, "* = COX, Jim     Launceston     Member of Parliament",
    where = or a dagger marks one elected."""
    start = next((index for index, page in enumerate(pages) if re.search(r"Appendix C\s+Candidate details", page, re.I)), None)
    names, marked = set(), set()
    for page in pages[start + 1:] if start is not None else []:
        if not re.search(r"Divisi?on of %s\b" % electorate, page):
            continue
        for line in page.splitlines():
            cells = fields(line)
            if len(cells) > 1 and not cells[0].strip("*=\u2020 "):
                cells[:2] = ["%s %s" % (cells[0], cells[1])]
            if len(cells) < 2:
                continue
            marks, name = re.match(r"([*=\u2020\s]*)(.*)$", cells[0]).groups()
            names.add(name.replace(",", ""))
            if "=" in marks or "\u2020" in marks:
                marked.add(name.replace(",", ""))
    return names, marked


def report_division(pages, url, electorate, election, seats, notes, problems):
    """One division's general election from the commission's report: the last page of its first
    preferences by polling place (which totals them, a line to a candidate and to a party after
    its candidates; the ungrouped come last), the voting summary (the roll) and the scrutiny
    sheet's remarks (who was elected, and in what order)."""
    where = "%s %s" % (electorate, election["heldOn"])
    heading = r"Division of %s\b" % electorate.upper()
    last = [page for page in pages if re.search(heading, page) and re.search(r"\(Page (\d+) of \1\)", page)]
    if len(last) != 1:
        problems.append("%s: %d pages of the report total its first preferences" % (where, len(last)))
        return None
    # A party's name can be spread across its line ("Tasmanian      Greens"), stand on the line
    # above its figures, or run on to the line below them ("The Extremely Greedy" / "40% Extra Party").
    listed, marked = details(pages, electorate)
    groups, waiting, figures, named, closed = [], [], {}, "", None
    for line in last[0].splitlines():
        cells, total = fields(line), None
        while cells and count(cells[-1]) is not None:
            figure = count(cells.pop())
            total = figure if total is None else total
        label = re.sub(r"(\s+\d+)+$", "", " ".join(cells))  # a first figure can sit one space off the label,
        label = re.sub(r"(?<![\d%])\b\d+(?=[A-Za-z])", "", label)  # or be set hard against a word of it
        if re.match(r"(Total Formal Votes|Informal Ballot Papers|Total Ballot Papers)$", named if not label else label, re.I):
            if total is not None:
                figures[(label or named).lower()] = total
            named = "" if total is not None else label
        elif "total formal votes" in figures or not (label or total is not None):
            continue
        elif total is not None and (listed_name(label) or label in listed):  # one candidate has a single name
            waiting.append((listed_name(label) or label, total))
            named, closed = "", None
        elif total is None:
            if closed and not waiting:
                closed[0] = "%s %s" % (closed[0], label)
            elif waiting and re.search(r"[A-Za-z]", label):
                named = ("%s %s" % (named, label)).strip()
        elif waiting and re.search(r"[A-Za-z]", named + label):  # a party's line closes its candidates
            closed = [("%s %s" % (named, label)).strip(), waiting]
            if sum(votes for _, votes in waiting) != total:
                problems.append("%s: the candidates of %s do not add to its %d" % (where, closed[0], total))
            groups.append(closed)
            waiting, named = [], ""
    standing = [(name, party_of(label, notes), votes) for label, members in groups for name, votes in members]
    standing.extend((name, "Independent", votes) for name, votes in waiting)
    formal = figures.get("total formal votes")
    informal = figures.get("informal ballot papers")
    turnout = figures.get("total ballot papers")
    if not standing or formal is None:
        problems.append("%s: no totals of first preferences in the report" % where)
        return None

    # The roll: the voting summary has a column to a division, in the order they are always in.
    enrolled = None
    for page in pages:
        if not any(re.match(r"\s*Bass\s+Braddon\s+Den[a-z]+\s+Franklin\s+Lyons", line) for line in page.splitlines()):
            continue
        for line in page.splitlines():
            cells = fields(line)
            if enrolled is None and len(cells) > 5 and re.match(r"(Close of roll enrolment|Electors on the roll)( \(1\))?$", cells[0]):
                enrolled = count(cells[1 + DIVISIONS.index(electorate)])
    if enrolled is None:
        problems.append("%s: the report's voting summary does not give the roll" % where)

    # The order of election: the scrutiny sheet's remarks, "GUTWEIN elected 1" ("GREEN, B" where
    # two share a surname). A remark can run on to the next line: "Cox Elected 4 James" / "Elected 5".
    sheets = [page.replace("\u2019", "'") for page in pages
              if (re.search(heading, page) and "Distribution of Preferences" in page)
              or re.search(r"Division of %s\s+Quota\s+\d" % electorate, page)]
    orders = {}
    for page in sheets:
        remarks = " ".join(said for said in (remark(line) for line in page.splitlines()) if said)
        for surname, initial, order in re.findall(r"([A-Z][A-Za-z'-]+)(?:, ?([A-Z])\.?)? [Ee]lected (\d)\b", remarks):
            fits = [name for name, _, _ in standing if name.partition(",")[0].upper().replace(" ", "") == surname.upper()
                    and (not initial or name.partition(", ")[2].startswith(initial))]
            if len(fits) > 1:  # two of a surname and no initial: the candidate details mark the one elected
                fits = [name for name in fits if name.replace(",", "") in marked]
            if len(fits) != 1:
                problems.append("%s: %s, elected %s, is %d of its candidates" % (where, surname, order, len(fits)))
            else:
                orders[fits[0]] = int(order)
    quota = formal // (seats + 1) + 1
    printed = [count(cell) for page in pages for line in page.splitlines() if re.match(r"\s*Quota\b", line)
               for cell in fields(re.sub(r"^\s*Quota\s*", "", line))]
    if quota not in printed and not any(re.search(r"\b%s\b" % re.sub(r"(\d{3})$", r" \1", str(quota)), page) for page in sheets):
        problems.append("%s: a quota of %d (the formal vote over %d, and one) is nowhere in the report" % (where, quota, seats + 1))
    return {
        "electorate": electorate, "heldOn": election["heldOn"], "kind": "general", "cause": "", "replaces": "",
        "seats": seats, "enrolled": enrolled, "formal": formal, "informal": informal, "turnout": turnout, "quota": quota,
        "outcome": "", "swing": "", "finalCount": "", "source": url,
        "candidates": [common.candidate(notes.person(name), party, votes, formal, elected=name in orders, order=orders.get(name))
                       for name, party, votes in standing]}


def pdf_words(path):
    """Every word of a PDF with where it is on its page: [(page, left, top, right, bottom, text)].
    (common.pdf_text gives lines of text; a recount sheet's columns need the positions.)"""
    done = subprocess.run(["pdftotext", "-bbox-layout", path, "-"], capture_output=True, check=True)
    words, page = [], 0
    for found in re.finditer(r'<page\b|<word xMin="([\d.]+)" yMin="([\d.]+)" xMax="([\d.]+)" yMax="([\d.]+)">(.*?)</word>',
                             done.stdout.decode("utf-8", "replace")):
        if found.group(1) is None:
            page += 1
        else:
            words.append((page, float(found.group(1)), float(found.group(2)), float(found.group(3)), float(found.group(4)),
                          html.unescape(found.group(5)).replace("\u2019", "'")))
    return words


def rows_of(words):
    """Words gathered into the lines they sit on, top to bottom, each left to right."""
    rows = []
    for word in sorted(words, key=lambda w: (w[0], (w[2] + w[4]) / 2, w[1])):
        middle = (word[2] + word[4]) / 2
        if rows and rows[-1][0][0][0] == word[0] and abs(rows[-1][1] - middle) < 2.5:
            rows[-1][0].append(word)
        else:
            rows.append(([word], middle))
    return [sorted(row, key=lambda w: w[1]) for row, _ in rows]


def cells(row):
    """The numbers of a sheet's row, after its label: [(right edge, value)]."""
    rest = list(row)
    if rest and re.match(r"Counts?$", rest[0][5]):  # "Counts 1 - 8", "Count 15", "Counts 11-14"
        rest.pop(0)
        if rest and re.fullmatch(r"\d+(-\d+)?", rest[0][5]):
            rest.pop(0)
        if len(rest) > 1 and rest[0][5] in ("-", "\u2013", "to") and rest[1][5].isdigit():
            del rest[:2]
    found = []
    for word in rest:
        digits = word[5].replace(",", "")
        if not digits.isdigit():
            continue
        # A number in two words is "1 322" or, spaced out, "7 1 0 0"; "2391 4415" is two columns set close.
        if found and word[1] - found[-1][0] < 4.5 and len(digits) in (1, 3):
            found[-1] = (word[3], found[-1][1] + digits)
        else:
            found.append((word[3], digits))
    return [(edge, int(digits)) for edge, digits in found]


def recount(raw, vacancy, general, notes, problems):
    """A recount sheet as a contest. `general` is the division's contest at the general election:
    whoever stands in a recount stood in that."""
    electorate, held_on, url = vacancy["electorate"], vacancy["heldOn"], vacancy["sheet"]
    where = "%s %s recount" % (electorate, held_on)
    if raw.get(url) is None:
        problems.append("%s: the commission's sheet is gone (%s)" % (where, url))
        return None
    rows = rows_of([word for word in pdf_words(raw.path(url)) if word[0] == vacancy.get("page", 1)])
    text = [" ".join(word[5] for word in row) for row in rows]

    # The heading: which division, and when. A recount over two days is held on the day it ended.
    heading = " ".join(text[:10])
    named = re.search(r"Division of (\w+)", heading)
    if not named or named.group(1) not in (electorate, vacancy.get("headed")):
        problems.append("%s: the sheet is headed %s" % (where, named.group(0) if named else "nothing"))
    # (An older sheet says only when the recount "commenced at noon".)
    dated = re.search(r"Recount (?:conducted (?:\d+(?: \w+)? ?(?:-|\u2013|and|&) ?)?|commenced at noon (?:\w+day )?)"
                      r"(\d+)(?:st|nd|rd|th)? (\w+) (\d{4})", heading)
    if not dated or dated.group(2).lower() not in MONTHS or "%s-%02d-%02d" % (
            dated.group(3), MONTHS.index(dated.group(2).lower()) + 1, int(dated.group(1))) != held_on:
        problems.append("%s: the sheet says %r" % (where, dated.group(0) if dated else heading[:80]))

    # The first line of figures under the column headings is the first count, however it is labelled
    # ("Counts 1 - 8", "Votes", "Hodgman's votes distributed").
    head = next((index for index, row in enumerate(rows) if any(word[5] == "Exhausted" for word in row)), None)
    begun = max([index for index, line in enumerate(text[:head or 0]) if re.search(
        r"following the resignation|recount conducted|recount commenced|reduced by fraction|schedule 6", line, re.I)] or [0])
    start = next((index for index in range((head or 0) + 1, len(rows)) if len(cells(rows[index])) >= 3), None)
    edge = next((word[1] for word in rows[head] if word[5] == "Exhausted"), None) if head is not None else None
    if start is None or edge is None:
        problems.append("%s: no first count on the sheet" % where)
        return None
    first = [(right, value) for right, value in cells(rows[start]) if right < edge]
    if any("\t" in word[5] for word in rows[start]):
        # The 2011 sheet in the report: the figures run together with tabs between them, so only
        # their order is known, and the names stand on end above them, a column to a name.
        values = [count(cell) for cell in re.sub(r"^\s*Votes", "", " ".join(word[5] for word in rows[start])).split("\t")]
        upright = sorted(set(round((word[1] + word[3]) / 2) for row in rows[begun + 1:start] for word in row
                             if word[3] - word[1] < 11 and (word[1] + word[3]) / 2 < edge))
        places = [x for index, x in enumerate(upright) if not index or x - upright[index - 1] > 6]
        first = list(zip(places, [value for value in values if value is not None]))
    rights = [right for right, _ in first]

    # Who each column is: the words above it, held against the general election's candidates.
    above = [word for row in rows[begun + 1:start] for word in row]
    eligible = [one for one in general["candidates"] if not one["elected"]]
    columns = []
    for index, right in enumerate(rights):
        left = rights[index - 1] if index else right - 45
        over = set()
        for word in above:
            if left + 4 < (word[1] + word[3]) / 2 <= right + 4:
                over.update(part.lower() for part in re.split(r"[^\w']+", word[5]) if part)
        fits = []
        for one in eligible:
            parts = [part.lower() for part in re.split(r"[^\w']+", one["name"]) if part]
            fits.append((all(part in over for part in parts), parts[-1] in over, one))
        whole = [one for exact, _, one in fits if exact]
        loose = [one for _, surname, one in fits if surname]
        chosen = whole if len(whole) == 1 else loose if len(loose) == 1 else []
        if not chosen:
            problems.append("%s: column %d (%s) is not one candidate of the general election" % (where, index + 1, " ".join(sorted(over))))
            return None
        columns.append(chosen[0])
    if len(set(one["name"] for one in columns)) != len(columns):
        problems.append("%s: two columns read as the same candidate" % where)
        return None

    # How it ended: the last line of totals, and who the sheet says was elected.
    final = dict(zip(rights, (value for _, value in first)))
    counts = 1
    for index in range(start + 1, len(rows)):
        if re.match(r"(Counts? [\d-]+( (-|to) \d+)? )?(Total votes|Progress totals)", text[index]):
            final = {}
            for right, value in cells(rows[index]):
                near = min(rights, key=lambda r: abs(r - right))
                if abs(near - right) < 8 and right < edge:
                    final[near] = value
            counts += 1
    won = []
    for line in text[start:]:
        for said in re.finditer(r"([\w'-]+) elected\b", line, re.I):
            won = won or [one for one in columns if one["name"].split()[-1].lower() == said.group(1).lower()]
    if len(won) != 1:
        problems.append("%s: the sheet does not say who was elected" % where)
        return None
    left_in = [right for right in rights if final.get(right)]
    top = max(left_in, key=lambda right: final[right])
    if columns[rights.index(top)] is not won[0]:
        problems.append("%s: the sheet elects %s, who does not lead its last count" % (where, won[0]["name"]))
    pair = {}
    if counts > 1 and len(left_in) == 2:
        whole = sum(final[right] for right in left_in)
        pair = {right: (final[right], common.share(final[right], whole)) for right in left_in}
        printed = [float(p) for line in text[start:] if line.startswith("Percentage") for p in re.findall(r"([\d.]+) ?%", line)]
        if printed and sorted(p for p in printed if p) != sorted(round(100.0 * final[right] / whole, 1) for right in left_in):
            # The sheet rounds each of the last two to a tenth; a tenth either way is the same count.
            if not all(any(abs(p - 100.0 * final[right] / whole) < 0.11 for p in printed) for right in left_in):
                problems.append("%s: the sheet's percentages %s are not the last count's" % (where, printed))
    votes = sum(value for _, value in first)
    standing = []
    for (right, value), one in zip(first, columns):
        counted = pair.get(right)
        standing.append(common.candidate(one["name"], one["party"], value, votes, elected=one is won[0],
                                         final_votes=counted[0] if counted else None, final_pct=counted[1] if counted else ""))
    return {
        "electorate": electorate, "heldOn": held_on, "kind": "countback", "cause": vacancy["cause"],
        "replaces": vacancy["replaces"], "seats": 1, "enrolled": None, "formal": None, "informal": None,
        "turnout": None, "quota": None, "outcome": "", "swing": "", "finalCount": "tcp" if pair else "",
        "source": url, "candidates": standing}


def load(raw, year, notes):
    election, until = common.parliament("tas", year)
    problems = []
    if year not in PAGES and year not in REPORTS:
        sys.exit("no source is known for the Tasmanian election of %s (there is one for %s)" % (
            year, ", ".join(sorted(set(PAGES) | set(REPORTS)))))
    seats = election["seats"] // len(DIVISIONS)
    contests = []
    if year in PAGES:
        address, divisions = PAGES[year]
        found = [division(raw, address % name, name.capitalize(), election, seats, notes, problems) for name in divisions]
    elif raw.get(REPORTS[year]) is None:
        problems.append("the commission's report is gone (%s)" % REPORTS[year])
        found = []
    else:
        pages = common.pdf_text(raw.path(REPORTS[year])).split("\f")
        found = [report_division(pages, REPORTS[year], name, election, seats, notes, problems) for name in DIVISIONS]
    contests = [contest for contest in found if contest]
    by_name = {contest["electorate"]: contest for contest in contests}
    # Read here, not from notes.vacancies, which keeps one to a division and day: Braddon had two
    # recounts on 15 July 1997.
    with open(os.path.join(common.APP, "data", "sources", "tas.json"), encoding="utf-8") as handle:
        listed = json.load(handle).get("vacancies", [])
    for vacancy in sorted(listed, key=lambda v: v["heldOn"]):
        if not election["heldOn"] < vacancy["heldOn"] or (until and vacancy["heldOn"] >= until):
            continue
        if vacancy.get("unread"):  # held, but with no count that can be read: the seed says so
            continue
        if vacancy["electorate"] not in by_name:
            problems.append("%s %s recount: no such division at the general election" % (vacancy["electorate"], vacancy["heldOn"]))
            continue
        if not vacancy.get("sheet"):
            problems.append("%s %s recount: data/sources/tas.json gives no sheet for it" % (vacancy["electorate"], vacancy["heldOn"]))
            continue
        contest = recount(raw, vacancy, by_name[vacancy["electorate"]], notes, problems)
        if contest:
            contests.append(contest)
    return election, contests, problems


def main(argv):
    wanted, raw = common.arguments(argv)
    notes = common.Notes("tas")
    listed = [e["id"].split("-", 1)[1] for e in common.register("tas")]
    if wanted == ["all"]:
        wanted = [year for year in listed if year in PAGES or year in REPORTS]
    failed = 0
    for year in wanted:
        election, contests, problems = load(raw, year, notes)
        where, what = common.write("tas", election["id"], contests)
        print("%s: %d contests, %d candidates; %s %s" % (
            election["id"], len(contests), sum(len(c["candidates"]) for c in contests), where, what))
        for problem in problems:
            print("  " + problem)
        failed += bool(problems)
    if notes.unlisted:
        print("party names data/sources/tas.json does not list (kept as the commission wrote them):")
        for label in sorted(notes.unlisted):
            print("  " + label)
    print("%d requests made; the rest read from %s" % (raw.fetched, raw.directory))
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
