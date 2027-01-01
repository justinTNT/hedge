"""What the loaders share. A loader reads one electoral commission's published results and writes
them as data/contests/<jurisdiction>/<year>.json (see scripts/contests.py for the file).

    python3 -I scripts/sources/wa.py 2021 --raw <directory>      # from the app directory

`--raw` is where what is downloaded is kept, a file to a request, so that nothing is asked of a
commission twice: a directory of its own, outside the repository. A loader only ever parses what
is in it.

A commission whose site turns automated readers away is read from pages someone has saved from
it by hand (`--saved <directory>`, see Saved below): nothing is fetched at all.

What a count does not say is kept by hand in data/sources/<jurisdiction>.json:

    { "parties": { "Labor": ["Australian Labor Party", "WA Labor", "ALP"] },
      "keys": { "National": "nat" },
      "names": { "Lynn Maclaren": "Lynn MacLaren" },
      "vacancies": [ { "electorate": "Rockingham", "heldOn": "2023-07-29",
                       "cause": "Resignation of Mark McGowan", "replaces": "Mark McGowan" } ] }

"parties" is how the commission has spelt each party over the years, under the name the index
gives it: the name it went by at the time, without "Party" or its branch. A spelling that is in
nobody's list is kept as the commission wrote it, and the loader says so. "keys" gives a party
that went by another name in its day the colour of the party it became (alp, lib, nat, lnp, clp,
grn, onp, ind; see scripts/build_seed.py). "names" is the few
candidates whose name the commission's capitals do not say how to write ("MACLAREN"). A vacancy
with "unread" (why, or where its count is) is a by-election or countback known to have been held
whose result the loader cannot read: it is left out of the file, and the seed says on the
election's page that it is missing. "vacancies"
is why each by-election was held and whose seat it filled.
"""

import html
import json
import os
import re
import subprocess
import sys
import time
import urllib.error
import urllib.request
import zipfile
from xml.etree import ElementTree

APP = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
AGENT = "Mozilla/5.0 (compatible; results-research)"

CONTEST_LINES = (
    ("electorate", "heldOn", "kind", "cause", "replaces", "seats"),
    ("enrolled", "formal", "informal", "turnout", "quota"),
    ("outcome", "swing", "finalCount"),
    ("source",),
)
CANDIDATE_KEYS = ("name", "party", "votes", "pct", "swing", "elected", "order", "finalVotes", "finalPct")


class Raw:
    """A directory of downloads: each address fetched once, and read from the directory after."""

    def __init__(self, directory, pause=0.4):
        self.directory = directory
        self.pause = pause
        self.fetched = 0
        os.makedirs(directory, exist_ok=True)

    def path(self, url):
        name = re.sub(r"[^A-Za-z0-9._-]+", "_", url.split("://", 1)[-1]).strip("_")
        return os.path.join(self.directory, name[:180])

    def get(self, url, tries=3):
        """The bytes at an address, or None where the commission has nothing there (404)."""
        path = self.path(url)
        if os.path.exists(path + ".404"):
            return None
        if not os.path.exists(path):
            for attempt in range(tries):
                time.sleep(self.pause * (1 + 4 * attempt))
                try:
                    request = urllib.request.Request(url, headers={"User-Agent": AGENT, "Accept": "*/*"})
                    with urllib.request.urlopen(request, timeout=60) as response:
                        body = response.read()
                    break
                except urllib.error.HTTPError as error:
                    if error.code == 404:
                        open(path + ".404", "w").close()
                        return None
                    if attempt == tries - 1:
                        raise
                except (urllib.error.URLError, TimeoutError):
                    if attempt == tries - 1:
                        raise
            with open(path, "wb") as handle:
                handle.write(body)
            self.fetched += 1
        with open(path, "rb") as handle:
            return handle.read()

    def json(self, url):
        body = self.get(url)
        return None if body is None else json.loads(body.decode("utf-8-sig"))


class Saved:
    """A folder of pages someone has saved from a commission's site by hand: in a browser, "Save
    Page As", as "Webpage, HTML Only" or "Webpage, Complete", into a folder of its own outside the
    repository. For a commission that turns automated readers away, and for an election in
    progress, when what it publishes is days old and nobody else has a copy.

    Nothing is fetched. A loader reads every page in the folder and tells each by what is in it,
    not by what it was saved as, so a page can be saved under any name; and it says which pages
    it still wants. The .html and .htm files of the folder and of the folders in it are read, so
    the pages can be sorted into folders by whoever saves them; the folder a browser puts beside
    a page for its pictures and scripts ("... _files") is passed over."""

    def __init__(self, directory):
        self.directory = directory

    def pages(self):
        """[(file name, the page's text, the address it was saved from or None)], by file name:
        a file in a folder of the folder is named with it ("2020/Arafura.html").
        Chrome and Edge write the address into what they save; where they have not, it is the
        address the page gives for itself, if it gives one."""
        if not os.path.isdir(self.directory):
            sys.exit("%s is not a folder: save the commission's pages into one, outside the repository" % self.directory)
        names = []
        for folder, inside, files in os.walk(self.directory):
            inside[:] = [name for name in inside if not name.startswith(".") and not name.endswith(("_files", ".files"))]
            names.extend(os.path.relpath(os.path.join(folder, name), self.directory)
                         for name in files if name.lower().endswith((".html", ".htm")) and not name.startswith("."))
        found = []
        for name in sorted(names):
            path = os.path.join(self.directory, name)
            with open(path, "rb") as handle:
                text = handle.read().decode("utf-8-sig", "replace")
            # What the browser wrote of where it saved the page from, or what the page says its
            # own address is.
            address = re.search(r"<!--\s*saved from url=\(\d+\)(\S+)\s*-->", text[:2000]) \
                or re.search(r'<meta[^>]+property="og:url"[^>]+content="([^"]+)"', text) \
                or re.search(r'<link[^>]+rel="canonical"[^>]+href="([^"]+)"', text)
            found.append((name, text, html.unescape(address.group(1)) if address else None))
        return found


def saved_arguments(argv):
    """(the elections asked for, the folder of saved pages, whether only to say what is saved and
    what is wanted) from the command line of a loader that reads saved pages."""
    wanted, folder, listing = [], None, False
    rest = list(argv)
    while rest:
        argument = rest.pop(0)
        if argument == "--saved":
            folder = rest.pop(0) if rest else None
        elif argument == "--list":
            listing = True
        else:
            wanted.append(argument)
    if not folder:
        sys.exit("say where the saved pages are: --saved <a folder of its own, outside the repository>")
    return wanted, Saved(folder), listing


def layer_names(election):
    """The electorates of an election's boundary layer, as scripts/contests.py reads them, or None
    where it has no layer."""
    if not election.get("boundaries"):
        return None
    with open(os.path.join(APP, "public", "geo", election["boundaries"] + ".json"), encoding="utf-8") as handle:
        return set(feature["name"] for feature in json.load(handle)["features"])


def arguments(argv):
    """(the elections asked for, the raw directory) from a loader's command line."""
    wanted = []
    raw = None
    rest = list(argv)
    while rest:
        argument = rest.pop(0)
        if argument == "--raw":
            raw = rest.pop(0)
        else:
            wanted.append(argument)
    if not raw:
        sys.exit("say where downloads are kept: --raw <a directory of its own, outside the repository>")
    return wanted, Raw(raw)


def register(jurisdiction):
    """A jurisdiction's general elections as its register lists them, the latest first."""
    with open(os.path.join(APP, "data", "elections", jurisdiction + ".json"), encoding="utf-8") as handle:
        return json.load(handle)


def parliament(jurisdiction, year):
    """(the election of that year, the day of the one after it or None)."""
    elections = register(jurisdiction)
    for index, election in enumerate(elections):
        if election["id"] == "%s-%s" % (jurisdiction, year):
            return election, (elections[index - 1]["heldOn"] if index else None)
    sys.exit("data/elections/%s.json lists no %s-%s" % (jurisdiction, jurisdiction, year))


class Notes:
    """data/sources/<jurisdiction>.json: the party names and the vacancies."""

    def __init__(self, jurisdiction):
        path = os.path.join(APP, "data", "sources", jurisdiction + ".json")
        with open(path, encoding="utf-8") as handle:
            data = json.load(handle)
        self.labels = {}
        for label, spellings in data.get("parties", {}).items():
            for spelling in [label] + spellings:
                key = self.fold(spelling)
                if self.labels.get(key, label) != label:
                    sys.exit("%s: %r is listed under both %s and %s" % (path, spelling, self.labels[key], label))
                self.labels[key] = label
        self.names = data.get("names", {})
        self.vacancies = {(v["electorate"], v["heldOn"]): v for v in data.get("vacancies", [])}
        self.unlisted = set()

    @staticmethod
    def fold(text):
        return re.sub(r"\s+", " ", (text or "").replace("\u2019", "'")).strip().lower()

    def knows(self, spelling):
        return self.fold(spelling) in self.labels

    def party(self, spelling):
        """The index's name for a party as the commission spelt it."""
        label = self.labels.get(self.fold(spelling))
        if label is None:
            label = re.sub(r"\s+", " ", spelling or "").strip()
            self.unlisted.add(label)
        return label

    def person(self, listed):
        """A candidate's name as it is written, from the commission's "SURNAME, Given"."""
        name = person(listed)
        return self.names.get(name, name)

    def vacancy(self, electorate, held_on):
        found = self.vacancies.get((electorate, held_on))
        return (found["cause"], found["replaces"]) if found else ("", "")


def table_rows(page):
    """The rows of every table in a page of HTML, each a list of its cells' text."""
    return [[re.sub(r"\s+", " ", html.unescape(re.sub(r"<[^>]+>", " ", cell)).replace("\xa0", " ")).strip()
             for cell in re.findall(r"<t[dh][^>]*>(.*?)</t[dh]>", row, re.S | re.I)]
            for row in re.findall(r"<tr[^>]*>(.*?)</tr>", page, re.S | re.I)]


def xlsx_sheets(path):
    """{sheet name: its rows, each a list of cell values as text} from an .xlsx workbook. A cell
    that is empty or missing is ""."""
    space = {"m": "http://schemas.openxmlformats.org/spreadsheetml/2006/main",
             "r": "http://schemas.openxmlformats.org/officeDocument/2006/relationships",
             "p": "http://schemas.openxmlformats.org/package/2006/relationships"}

    def column(reference):
        index = 0
        for letter in re.match(r"[A-Z]+", reference).group(0):
            index = index * 26 + ord(letter) - 64
        return index - 1

    with zipfile.ZipFile(path) as book:
        strings = []
        if "xl/sharedStrings.xml" in book.namelist():
            for item in ElementTree.fromstring(book.read("xl/sharedStrings.xml")).findall("m:si", space):
                strings.append("".join(text.text or "" for text in item.iter("{%s}t" % space["m"])))
        targets = {rel.get("Id"): rel.get("Target") for rel in
                   ElementTree.fromstring(book.read("xl/_rels/workbook.xml.rels")).findall("p:Relationship", space)}
        sheets = {}
        for sheet in ElementTree.fromstring(book.read("xl/workbook.xml")).find("m:sheets", space):
            target = targets[sheet.get("{%s}id" % space["r"])]
            member = target.lstrip("/") if target.startswith("/") else "xl/" + target
            rows = []
            for row in ElementTree.fromstring(book.read(member)).iter("{%s}row" % space["m"]):
                cells = []
                for cell in row.findall("m:c", space):
                    value = cell.find("m:v", space)
                    if cell.get("t") == "s" and value is not None:
                        text = strings[int(value.text)]
                    elif cell.get("t") == "inlineStr":
                        text = "".join(t.text or "" for t in cell.iter("{%s}t" % space["m"]))
                    else:
                        text = value.text if value is not None and value.text is not None else ""
                    at = column(cell.get("r")) if cell.get("r") else len(cells)
                    cells.extend([""] * (at - len(cells)))
                    cells.append(text)
                rows.append(cells)
            sheets[sheet.get("name")] = rows
        return sheets


def pdf_text(path):
    """A PDF's text, laid out as its pages are, by pdftotext (poppler)."""
    done = subprocess.run(["pdftotext", "-layout", path, "-"], capture_output=True, check=True)
    return done.stdout.decode("utf-8", "replace")


def seat_vacancies(contests, notes):
    """Give each by-election its cause and the member it replaces: what data/sources says of it,
    and where that says nothing, whoever sat for the electorate until then (a single-member
    electorate has only the one), with the cause left for someone to enter. A by-election the
    commission has just listed can be loaded before anybody has written it up."""
    sitting = {}
    opening = ("general", "supplementary")  # the contest that first fills an electorate's seats
    for contest in sorted(contests, key=lambda c: (c["heldOn"], c["kind"] not in opening)):
        won = [c["name"] for c in contest["candidates"] if c["elected"]]
        if contest["kind"] not in opening:
            cause, replaces = notes.vacancy(contest["electorate"], contest["heldOn"])
            before = sitting.get(contest["electorate"], [])
            contest["cause"] = cause
            contest["replaces"] = replaces or (before[0] if len(before) == 1 else "")
            if contest["replaces"] in before and won:
                before[before.index(contest["replaces"])] = won[0]
        else:
            sitting[contest["electorate"]] = won
    return contests


def proper(listed):
    """A name a commission prints in capitals, as it is written: "McGOWAN" and "MCGOWAN" are
    "McGowan", "O'BRIEN" "O'Brien", "'t HART" "'t Hart". Only a run of capitals is touched, so
    what the commission wrote in lower case stays as it wrote it."""
    out = []
    for word in re.findall(r"[^\W\d_]+|[\W\d_]+", listed):  # runs of letters, and what lies between
        if not word[0].isalpha():
            out.append(word)
            continue
        parts, start = [], 0
        for index in range(1, len(word)):  # break where lower case meets upper: "Mac|LAREN"
            if word[index - 1].islower() and word[index].isupper():
                parts.append(word[start:index])
                start = index
        parts.append(word[start:])
        for part in parts:
            if part.isupper() and len(part) > 1:
                part = part[0] + part[1:].lower()
                if part.startswith("Mc") and len(part) > 3:
                    part = "Mc" + part[2].upper() + part[3:]
            out.append(part)
    return "".join(out)


def person(listed):
    """"SURNAME, Given" as "Given Surname"."""
    surname, comma, given = listed.partition(",")
    if not comma:
        return proper(listed.strip())
    return ("%s %s" % (given.strip(), proper(surname.strip()))).strip()


def share(part, whole):
    return "%.2f" % (100.0 * part / whole) if whole else ""


def candidate(name, party, votes, formal, elected=False, order=None, final_votes=None, final_pct=""):
    return {"name": name, "party": party, "votes": votes, "pct": share(votes, formal), "swing": "",
            "elected": elected, "order": order, "finalVotes": final_votes, "finalPct": final_pct}


def render(jurisdiction, election, contests):
    """The file's text: a line to a candidate, so that a change to one is a change to one line."""
    def pairs(item, keys):
        return ", ".join("%s: %s" % (json.dumps(key), json.dumps(item[key], ensure_ascii=False)) for key in keys)

    out = ['{ "jurisdiction": %s,' % json.dumps(jurisdiction), '  "election": %s,' % json.dumps(election),
           '  "contests": [']
    for index, contest in enumerate(contests):
        lines = [pairs(contest, keys) + "," for keys in CONTEST_LINES]
        out.append("    { " + lines[0])
        out.extend("      " + line for line in lines[1:])
        out.append('      "candidates": [')
        standing = contest["candidates"]
        for place, one in enumerate(standing):
            out.append("        { %s }%s" % (pairs(one, CANDIDATE_KEYS), "," if place < len(standing) - 1 else ""))
        out.append("      ] }" + ("," if index < len(contests) - 1 else ""))
    out.append("  ] }")
    return "\n".join(out) + "\n"


def write(jurisdiction, election, contests):
    """Write an election's file: its electorates in alphabetical order, each one's elections in
    the order they were held."""
    contests = sorted(contests, key=lambda contest: (contest["electorate"], contest["heldOn"]))
    path = os.path.join(APP, "data", "contests", jurisdiction, election.split("-", 1)[1] + ".json")
    os.makedirs(os.path.dirname(path), exist_ok=True)
    text = render(jurisdiction, election, contests)
    before = None
    if os.path.exists(path):
        with open(path, encoding="utf-8") as handle:
            before = handle.read()
    if before != text:
        with open(path, "w", encoding="utf-8") as handle:
            handle.write(text)
    return os.path.relpath(path, APP), ("unchanged" if before == text else "written" if before is None else "changed")
