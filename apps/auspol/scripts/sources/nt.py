"""Northern Territory: the Legislative Assembly from the NT Electoral Commission.

    python3 -I scripts/sources/nt.py 2020 --saved <folder> --list     # from the app directory: what is saved, what is wanted
    python3 -I scripts/sources/nt.py 2024 --saved <folder> --check    # hold the election's file against the commission's summaries

The commission's site turns automated readers away, so it is read from pages someone has saved
from it by hand (common.Saved): nothing is fetched. A page is told by the address it gives for
itself, not by what it was saved as, and a page of anything else in the folder is passed over.

What the commission publishes of a general election, under
ntec.nt.gov.au/elections/past-elections/legislative-assembly/<year>-territory-election/results:

    /nt-summary-of-first-preference-votes-by-division
        a row to a division: each party's first preferences there (every independent's together,
        as "Ind"), the formal and informal votes, their total, and the roll; under it, what each
        party's initials stand for. It links to every division's page
    /nt-summary-of-two-candidate-preferred-votes-by-division
        a row to a division: the two-candidate-preferred count by party, where the commission
        made one
    /<division>
        the division's own page, which names its candidates

The summaries name no candidate, and an election's file is its candidates: the file is written
from the divisions' pages. **They are not read yet**: none has been saved to write the reader
against. What this does meanwhile is say which pages are saved and which are wanted (--list),
and hold a file the index already has against the two summaries (--check): every party's first
preferences in every division, the formal and informal votes, the turnout and the roll, and each
side of every two-candidate-preferred count.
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
RESULTS = SITE + "/elections/past-elections/legislative-assembly/%s-territory-election/results"
FIRSTS = "nt-summary-of-first-preference-votes-by-division"
PAIRS = "nt-summary-of-two-candidate-preferred-votes-by-division"
TALLIES = ("Formal", "Informal", "Total", "Roll", "% Turnout")


def text_of(cell):
    return re.sub(r"\s+", " ", html.unescape(re.sub(r"<[^>]+>", " ", cell))).strip()


def tables(page):
    """Every table of a page, each a list of rows, each a list of its cells' text."""
    return [[[text_of(cell) for cell in re.findall(r"<t[hd][^>]*>(.*?)</t[hd]>", row, re.S | re.I)]
             for row in re.findall(r"<tr.*?</tr>", table, re.S | re.I)]
            for table in re.findall(r"<table.*?</table>", page, re.S | re.I)]


def count(text):
    return int(text.replace(",", "")) if re.fullmatch(r"[\d,]+", text or "") else None


def pages_of(saved, year):
    """({what: (file name, page)} for the election's pages in the folder, how many other pages
    were passed over). What a page is: "firsts", "pairs", or a division's address."""
    base = (RESULTS % year).split("://", 1)[1]
    found, others = {}, 0
    for name, page, address in saved.pages():
        where = re.sub(r"^https?://(www\.)?", "", (address or "").split("?")[0].rstrip("/"))
        if not where.startswith(base + "/"):
            others += 1
            continue
        tail = where[len(base) + 1:]
        found.setdefault({FIRSTS: "firsts", PAIRS: "pairs"}.get(tail, tail), (name, page))
    return found, others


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


def divisions_of(page, year):
    """[(division, the address of its page)] as the first-preference summary links to them."""
    base = RESULTS % year
    found = []
    for address, label in re.findall(r'<a\b[^>]*href="([^"]+)"[^>]*>(.*?)</a>', page, re.S | re.I):
        address = html.unescape(address).rstrip("/")
        if address.startswith("/"):  # as the commission wrote it: a browser saving the page whole spells it out
            address = SITE + address
        tail = address[len(base) + 1:] if address.startswith(base + "/") else ""
        if tail and "/" not in tail and tail not in (FIRSTS, PAIRS) and (text_of(label), address) not in found:
            found.append((text_of(label), address))
    return found


def listing(year, found, others, saved):
    """Say which of the election's pages are saved and which are wanted; how many are wanted."""
    print("nt-%s, from pages saved into %s%s" % (
        year, saved.directory, " (%d pages of something else passed over)" % others if others else ""))
    wanted = 0
    for what, tail, label in (("firsts", FIRSTS, "summary of first preferences"), ("pairs", PAIRS, "summary of two-candidate-preferred")):
        wanted += what not in found
        print("  %-36s %s" % (label, found[what][0] if what in found else "WANTED  %s/%s" % (RESULTS % year, tail)))
    if "firsts" not in found:
        print("  the divisions' pages are listed once the summary of first preferences is saved")
        return wanted + 1
    divisions = divisions_of(found["firsts"][1], year)
    if not divisions:  # the commission's page for 2024 links to none
        print("  the summary links to no division's page: they are found from %s" % (RESULTS % year))
    for division, address in divisions:
        tail = address.rsplit("/", 1)[1]
        wanted += tail not in found
        print("  %-36s %s" % (division, found[tail][0] if tail in found else "WANTED  " + address))
    return wanted


def check(year, found, notes):
    """Everything in which the election's file differs from the commission's two summaries."""
    path = os.path.join(common.APP, "data", "contests", "nt", year + ".json")
    if not os.path.exists(path):
        sys.exit("there is no data/contests/nt/%s.json to check: it is written from the divisions' pages" % year)
    missing = [label for what, label in (("firsts", FIRSTS), ("pairs", PAIRS)) if what not in found]
    if missing:
        sys.exit("not saved: %s" % ", ".join("%s/%s" % (RESULTS % year, tail) for tail in missing))
    with open(path, encoding="utf-8") as handle:
        contests = {one["electorate"]: one for one in json.load(handle)["contests"] if one["kind"] == "general"}
    problems = []
    firsts = summary(found["firsts"][1], notes, problems, found["firsts"][0])
    pairs = summary(found["pairs"][1], notes, problems, found["pairs"][0])
    for division in sorted(set(firsts) | set(contests)):
        if division not in firsts or division not in contests:
            problems.append("%s: %s" % (division, "not in the file" if division in firsts else "not on the page"))
            continue
        ours, theirs = contests[division], firsts[division]
        votes = {}
        for candidate in ours["candidates"]:
            votes[candidate["party"]] = votes.get(candidate["party"], 0) + candidate["votes"]
        if votes != theirs["votes"]:
            problems.append("%s: first preferences by party are %s; the page has %s" % (division, votes, theirs["votes"]))
        for key in ("formal", "informal", "turnout", "enrolled"):
            if ours[key] != theirs[key]:
                problems.append("%s: %s is %s; the page has %s" % (division, key, ours[key], theirs[key]))
        final = {}
        for candidate in ours["candidates"]:
            if candidate["finalVotes"] is not None:
                final[candidate["party"]] = final.get(candidate["party"], 0) + candidate["finalVotes"]
        counted = pairs.get(division, {}).get("votes", {})
        if final != counted:
            problems.append("%s: the two-candidate-preferred count is %s; the page has %s" % (division, final or "not in the file", counted or "none"))
    return len(contests), problems


def main(argv):
    checking = "--check" in argv
    wanted, saved, only_list = common.saved_arguments([argument for argument in argv if argument != "--check"])
    if len(wanted) != 1:
        sys.exit(__doc__)
    year = wanted[0]
    if checking:
        common.parliament("nt", year)  # the register has to list an election that is checked
    notes = common.Notes("nt")
    found, others = pages_of(saved, year)
    if checking:
        divisions, problems = check(year, found, notes)
        print("nt-%s: %d divisions held against the commission's summaries; %s" % (
            year, divisions, "they agree" if not problems else "%d differences" % len(problems)))
        for problem in problems:
            print("  " + problem)
        return 1 if problems else 0
    missing = listing(year, found, others, saved)
    print("%d pages wanted" % missing if missing else "every page is saved")
    if not only_list:
        print("nothing written: the divisions' pages are not read yet (see the top of this file)")
        return 1
    return 1 if missing else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
