"""Western Australia: the Legislative Assembly from the WA Electoral Commission.

    python3 -I scripts/sources/wa.py 2021 --raw <directory>      # from the app directory
    python3 -I scripts/sources/wa.py all --raw <directory>       # every election the API has

What is read is the API behind the commission's own results pages (eis.waec.wa.gov.au/api), which
holds every general election from 1996 and every by-election from 2006:

    /sgElections                                  the events: "sg2021"
    /sgElections/<event>/list                     the districts of one, with their codes
    /sgElections/<event>/LACandidateSurname       every candidate's name in full, and party
    /sgElections/<event>/<district>/results       first preferences, the count between the last
                                                  two, the distribution of preferences, the roll
    /ByElections                                  the by-elections
    /ByElections/<name>/overview                  one of them, the same figures

The two by-elections of 2001 are not in it: the commission keeps them as pages of their own
(by_elections/OldHTML/<name>.html), and they are read from those.

A results table names a candidate by surname and the party by its initials; the name in full is
the candidates list's, matched on the district and the surname. An older by-election has no
candidates list: its names are from the commission's report on it (a PDF, read with pdftotext),
which data/sources/wa.json points to. The count between the last two is the commission's own
where it gives one, and otherwise the last line of its distribution.
"""

import os
import re
import sys

sys.dont_write_bytecode = True  # no __pycache__ beside the scripts
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import common  # noqa: E402

API = "https://eis.waec.wa.gov.au/api"
PAGE = "https://www.elections.wa.gov.au/elections/state"
OLD = "https://www.elections.wa.gov.au/sites/default/files/waec/by_elections/OldHTML/%s.html"


def day(stamp):
    return stamp[:10]


def surname_of(listed):
    return listed.partition(",")[0].strip()


def final_pair(results, problems, where):
    """{name as the count has it: (votes, share)} for the last two candidates."""
    given = results.get("results2CP") or []
    pair = {row["Ballot_Paper_Name"]: (row["Votes_Counted"], "%.2f" % row["perc_Valid_Votes"])
            for row in given if row.get("Votes_Counted") is not None}
    # The distribution's last progressive total is the same count, taken to its end.
    totals = {}
    for row in results.get("resultsFullDistribution") or []:
        if row["DISTRIBUTION_LEVEL"].startswith("Progressive Total") and row["FORMAL_LAST_PUBLISHED_NUMBER_ENTERED"] is not None:
            totals.setdefault(row["PREFERENCE_LEVEL"], {})[row["BALLOT_PAPER_NAME"]] = row["FORMAL_LAST_PUBLISHED_NUMBER_ENTERED"]
    last = totals[max(totals)] if totals else {}
    if len(last) == 2:
        whole = sum(last.values())
        distributed = {name: (votes, common.share(votes, whole)) for name, votes in last.items()}
        if len(pair) == 2 and {n: v[0] for n, v in pair.items()} != {n: v[0] for n, v in distributed.items()}:
            problems.append("%s: the count between the last two (%s) is not where the distribution ends (%s)" % (
                where, sorted((n, v[0]) for n, v in pair.items()), sorted((n, v[0]) for n, v in distributed.items())))
        if len(pair) != 2:
            pair = distributed
    return pair if len(pair) == 2 else {}


def contest_of(results, names, electorate, held_on, kind, source, notes, problems, cut=False):
    """One district's results as a contest. `names` is {surname: [(name in full, party)]} for
    the district, from the candidates list; `cut`, that it is from a report, whose lines can cut a
    long party name short: then the count's initials name the party, where they are known."""
    where = "%s %s" % (electorate, held_on)
    totals = results["toptotals"]
    formal = totals["FORMAL_LAST_PUBLISHED_NUMBER_ENTERED"]
    informal = totals["INFORMAL_LAST_PUBLISHED_NUMBER_ENTERED"]
    listed = sorted(results["resultsCandidates"], key=lambda row: row["Ballot_Paper_Order"])
    pair = final_pair(results, problems, where)
    top = max(pair.values())[0] if pair else max(row["Votes_Counted"] for row in listed)
    standing = []
    for row in listed:
        surname, code = surname_of(row["BALLOT_PAPER_NAME"]), (row["PARTY_AFFILIATION"] or "").strip()
        known = names.get(surname.upper(), [])
        if len(known) > 1:  # two of a surname: the count tells them apart by their party's initials
            known = [one for one in known if notes.party(one[1]) == notes.party(code)] or known
        if len(known) == 1:
            name, party = known[0][0], notes.party(code if cut and code and notes.knows(code) else known[0][1] or code)
        else:
            problems.append("%s: %d candidates called %s in the candidates list" % (where, len(known), surname))
            name, party = common.proper(surname), notes.party(code)
        counted = pair.get("%s - %s" % (row["BALLOT_PAPER_NAME"], row["PARTY_AFFILIATION"]))
        if counted is None and pair:
            counted = pair.get(row["BALLOT_PAPER_NAME"])
        votes = row["Votes_Counted"]
        standing.append(common.candidate(
            name, party, votes, formal,
            elected=(counted[0] if counted else votes if not pair else -1) == top,
            final_votes=counted[0] if counted else None, final_pct=counted[1] if counted else ""))
    if pair and sum(1 for one in standing if one["finalVotes"] is not None) != 2:
        problems.append("%s: could not place %s among the candidates" % (where, sorted(pair)))
    return {
        "electorate": electorate, "heldOn": held_on, "kind": kind, "cause": "", "replaces": "", "seats": 1,
        "enrolled": totals["NUMBER_ELECTORS"], "formal": formal, "informal": informal,
        "turnout": formal + informal if None not in (formal, informal) else None, "quota": None,
        "outcome": "", "swing": "", "finalCount": "tcp" if pair else "", "source": source, "candidates": standing}


def names_in(listed, code_key, wanted, notes):
    """{surname: [(name in full, party)]} from a candidates list, for one district."""
    names = {}
    for row in listed:
        if code_key is None or row[code_key] == wanted:
            names.setdefault(surname_of(row["BALLOT_PAPER_NAME"]).upper(), []).append(
                (notes.person(row["BALLOT_PAPER_NAME"]), (row["PARTY_AFFILIATION"] or "").strip()))
    return names


def general(raw, event, held_on, notes, problems):
    """Every district of one general election (or of a by-election the commission ran as an event
    of its own), in the commission's order."""
    listing = raw.json("%s/sgElections/%s/list" % (API, event))
    candidates = raw.json("%s/sgElections/%s/LACandidateSurname" % (API, event))["LACandidateSurname"]
    districts = [e for e in listing["electorates"] if e["ElelctorateType"] == "District"]
    contests = []
    for index, district in enumerate(districts):
        code = district["ElectorateCode"]
        results = raw.json("%s/sgElections/%s/%s/results" % (API, event, code))
        if index == 0 and held_on is None:
            held_on = day(raw.json("%s/sgElections/%s/%s/overview" % (API, event, code))["ElectionEvent"]["ELECTION_DATE"])
        if not results or not results.get("resultsCandidates"):
            problems.append("%s %s: the commission has no results" % (district["ElectorateName"], event))
            continue
        contests.append((district, results, names_in(candidates, "ELECTORATE_CODE", code, notes)))
    return held_on, contests


def report_names(raw, url, surnames, problems, where):
    """{surname: [(name in full, party)]} from a by-election's report, which lists the candidates
    "in ballot paper order and ballot paper name": a line each, "SURNAME, Given     Party". The
    party is only what that line holds of it: a long name runs on to the next."""
    address = url.replace(" ", "%20")
    if raw.get(address) is None:
        problems.append("%s: the commission's report is gone (%s)" % (where, url))
        return {}
    lines = common.pdf_text(raw.path(address)).replace("\u2013", "-").splitlines()
    names = {}
    for surname in surnames:
        found = {}
        for line in lines:
            match = re.match(r"\s*(%s), ([^\W\d_][^\s,]*(?: [^\s,]+)*?)(?:\s{2,}(\S.*?))?\s*$" % re.escape(surname), line, re.I)
            if match and match.group(1).upper() == match.group(1).replace("Mc", "MC").replace("Mac", "MAC").upper():
                party = re.sub(r"(\s+[\d,.]+%?)+$", "", match.group(3) or "").strip()
                name = "%s %s" % (match.group(2), common.proper(match.group(1)))
                if not found.get(name):
                    found[name] = party if not re.fullmatch(r"[\d,.% ]*", party) else ""
        names[surname.upper()] = [(notes_name, party) for notes_name, party in found.items()]
    return names


def old_results(raw, name, problems):
    """A by-election the commission keeps as a page of its own (2001), in the shape the API gives
    one: the tables of first preferences and of the count between the last two."""
    url = OLD % name.replace(" ", "%20")
    body = raw.get(url)
    if body is None:
        problems.append("%s: the commission's page is gone" % name)
        return None, url
    rows = common.table_rows(body.decode("utf-8", "replace"))
    count = lambda text: int(text.replace(",", "")) if text.replace(",", "").isdigit() else None
    listed, pair, totals, section = [], [], {}, ""
    for row in rows:
        if len(row) == 1:
            section = row[0]
        elif section.startswith("Two Candidate Preferred") and len(row) == 3 and count(row[1]) is not None:
            pair.append({"Ballot_Paper_Name": row[0], "Votes_Counted": count(row[1]), "perc_Valid_Votes": float(row[2].rstrip("%"))})
        elif section == "Results by Candidate" and len(row) == 4 and count(row[2]) is not None:
            listed.append({"BALLOT_PAPER_NAME": row[0], "PARTY_AFFILIATION": row[1], "Ballot_Paper_Order": len(listed) + 1,
                           "Votes_Counted": count(row[2])})
        elif section == "Results by Candidate" and len(row) == 3 and count(row[1]) is not None:
            totals[row[0]] = count(row[1])
    if not listed or "Total Valid Votes" not in totals:
        problems.append("%s: no table of first preferences on the commission's page" % name)
        return None, url
    return {"toptotals": {"NUMBER_ELECTORS": None, "FORMAL_LAST_PUBLISHED_NUMBER_ENTERED": totals["Total Valid Votes"],
                          "INFORMAL_LAST_PUBLISHED_NUMBER_ENTERED": totals.get("Informal")},
            "resultsCandidates": listed, "results2CP": pair, "resultsFullDistribution": []}, url


def by_elections(raw, election, until, notes, problems):
    """The by-elections of a parliament: those the commission lists between its general election
    and the next."""
    def within(on):
        return election["heldOn"] < on and (until is None or on < until)

    contests = []
    events = raw.json(API + "/sgElections")
    for row in raw.json(API + "/ByElections"):
        name, electorate = row["ElectionName"], row["ElectionElectorateName"]
        noted = [v for v in notes.vacancies.values() if v["electorate"] == electorate and v["heldOn"][:4] == name[:4]]
        report = noted[0].get("report") if noted else None
        slug = name.replace(" ", "-")
        if row["ElectionAlternateURL"] == "1":  # a page of its own, which does not say when it was held
            if not noted or not within(noted[0]["heldOn"]):
                continue
            on = noted[0]["heldOn"]
            results, source = old_results(raw, name, problems)
            names = {}
        else:
            results = raw.json("%s/ByElections/%s/overview" % (API, slug))
            if not results or not results.get("resultsCandidates"):
                problems.append("%s: the commission has no results" % name)
                continue
            on = day(results["ElectionEvent"]["ELECTION_DATE"])
            if not within(on):
                continue
            source = "%s/byelection#/%s" % (PAGE, slug)
            names = names_in(results.get("districtCandidates") or [], None, None, notes)
        if results is None:
            continue
        if not names:
            # One the commission ran as an event of its own has a candidates list as a general election has.
            for event in events:
                if not event["ElectionName"].startswith("sg") and event["Year"] == name[:4]:
                    listed = raw.json("%s/sgElections/%s/LACandidateSurname" % (API, event["ElectionName"]))
                    names = names_in([c for c in (listed or {}).get("LACandidateSurname") or []
                                      if c["ELECTORATE_NAME"] == electorate], None, None, notes)
        cut = False
        if not names and report:
            cut = True
            surnames = sorted(set(surname_of(c["BALLOT_PAPER_NAME"]) for c in results["resultsCandidates"]))
            names = {surname: [(notes.names.get(full, full), party) for full, party in found]
                     for surname, found in report_names(raw, report, surnames, problems, name).items()}
        if not names:
            problems.append("%s: nothing gives its candidates' names in full" % name)
        contests.append(contest_of(results, names, electorate, on, "by-election", source, notes, problems, cut))
    return contests


def load(raw, year, notes):
    election, until = common.parliament("wa", year)
    problems = []
    events = {e["Year"]: e["ElectionName"] for e in raw.json(API + "/sgElections") if e["ElectionName"].startswith("sg")}
    if year not in events:
        sys.exit("the commission's API has no general election of %s (it has %s)" % (year, ", ".join(sorted(events))))
    event = events[year]
    held_on, districts = general(raw, event, None, notes, problems)
    if held_on != election["heldOn"]:
        problems.append("the commission dates the election %s; the register has %s" % (held_on, election["heldOn"]))
    contests = [
        contest_of(results, names, district["ElectorateName"], held_on, "general",
                   "%s/sgelection#/%s/electorate/%s/results" % (PAGE, event, district["ElectorateCode"]), notes, problems)
        for district, results, names in districts]
    contests += by_elections(raw, election, until, notes, problems)
    common.seat_vacancies(contests, notes)
    return election, contests, problems


def main(argv):
    wanted, raw = common.arguments(argv)
    notes = common.Notes("wa")
    if wanted == ["all"]:
        wanted = sorted((e["Year"] for e in raw.json(API + "/sgElections") if e["ElectionName"].startswith("sg")), reverse=True)
    failed = 0
    for year in wanted:
        election, contests, problems = load(raw, year, notes)
        where, what = common.write("wa", election["id"], contests)
        print("%s: %d contests, %d candidates; %s %s" % (
            election["id"], len(contests), sum(len(c["candidates"]) for c in contests), where, what))
        for problem in problems:
            print("  " + problem)
        failed += bool(problems)
    if notes.unlisted:
        print("party names data/sources/wa.json does not list (kept as the commission wrote them):")
        for label in sorted(notes.unlisted):
            print("  " + label)
    print("%d requests made; the rest read from %s" % (raw.fetched, raw.directory))
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
