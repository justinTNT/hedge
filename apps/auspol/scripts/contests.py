"""The contests: every election held in an electorate. Its general election, and any by-election
(or, in a multi-member electorate, countback) held there since.

    python3 scripts/contests.py nt             # from the app directory: check data/contests/nt.json
    python3 scripts/contests.py nt --parties   # and list the party names it uses

data/contests/<jurisdiction>.json is

    { "jurisdiction": "nt",
      "contests": [
        { "electorate": "Nightcliff",        the electorate, as its boundary layer spells it
          "heldOn": "2024-08-24",
          "kind": "general",                 "general", "by-election" or "countback"
          "cause": "",                       why the seat fell vacant; "" for a general election
          "replaces": "",                    the member whose seat it filled; "" for a general election
          "seats": 1,                        members this contest elected
          "enrolled": 5915,                  electors on the roll; null where the source gives none
          "formal": 4664, "informal": 147, "turnout": 4811,     votes; null where not given
          "quota": null,                     multi-member electorates only
          "outcome": "Greens gain from Labor",   as the commission words it; "" where it says
                                             nothing of holds and gains (see outcomes)
          "swing": "+3.4",                   to the winner in the final count, as published; ""
                                             (see swing_of for what is shown of it)
          "finalCount": "tcp",               what the final figures are: "tcp" (two-candidate-
                                             preferred), "tpp" (two-party-preferred) or "" (none)
          "source": "https://...",
          "candidates": [                    every candidate, in the source's order
            { "name": "Kat McNamara", "party": "Greens",        party: as the commission lists the
                                                                 candidate; one it sets apart from its
                                                                 independents is "Non-affiliated"
              "votes": 1234, "pct": "26.5", "swing": "+3.4",    first preferences, as published
              "elected": true, "order": null,                    order: when elected, multi-member only
              "finalVotes": 2400, "finalPct": "51.5" } ] } ] }   null and "" outside the final count

The checks here are what a results table has to satisfy to be believed: the votes add up to the
formal vote, the shares to a hundred, one winner per seat, and the winner is who won the final count.

Every figure is the electoral commission's own. "source" is its page for the contest; what was
read, where that is something else, is:

    cth  the AEC tally room's downloads for the 2025 election (event 31496) and its division page
         for the Farrer by-election (event 31633), as the Internet Archive kept them: the AEC's
         site was offline until 4 January 2027
    nsw  the NSW Electoral Commission's first-preference and distribution-of-preferences pages
         for SG2301, and each by-election's check-count reports, as the Internet Archive kept them
    vic  the Victorian Electoral Commission's district results pages
    qld  the count files the Electoral Commission of Queensland's results site loads
         (resultsdata.elections.qld.gov.au/<event>-primary-count-district-<district>.json, and
         -preference-count-)
    wa   the API the WA Electoral Commission's results pages load
         (eis.waec.wa.gov.au/api/sgElections/<event>/<district>/results)
    sa   the feed behind Electoral Commission SA's results site
         (apim-ecsa-production.azure-api.net/results-display/HAChange/2026-03-21/0). First
         preferences are round 0 of each district's final distribution of preferences, which is
         where the Narungga recount is; they differ a little from the feed's count by polling
         place, and where the formal totals differ no turnout is given
    tas  the Tasmanian Electoral Commission's division results
    act  Elections ACT's electorate results, and its Table 2 scrutiny sheets for the order of
         election and for the Kurrajong countback
    nt   the NT Electoral Commission's division results, as the Internet Archive kept them (its
         site refuses scripted requests)

Wikipedia was used to find the by-elections and why each was held, and as a second opinion on the
figures. No figure is from it.
"""

import datetime
import json
import os
import sys
from collections import Counter

APP = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))

KINDS = ("general", "by-election", "countback")
CONTEST_KEYS = ("electorate", "heldOn", "kind", "cause", "replaces", "seats", "enrolled", "formal", "informal",
                "turnout", "quota", "outcome", "swing", "finalCount", "source", "candidates")
CANDIDATE_KEYS = ("name", "party", "votes", "pct", "swing", "elected", "order", "finalVotes", "finalPct")


def load(jurisdiction):
    with open(os.path.join(APP, "data", "contests", jurisdiction + ".json"), encoding="utf-8") as handle:
        return json.load(handle)["contests"]


def number(text):
    """A published percentage as a number; None if it is not one."""
    try:
        return float(str(text).replace("−", "-").replace("+", ""))
    except ValueError:
        return None


def finalists(contest):
    return [c for c in contest["candidates"] if c["finalVotes"] is not None]


def winner_line(contest, candidate):
    """(margin, against): the winner's share of the final count and the party it was won against.
    A contest of two candidates has no separate final count: the first preferences are it."""
    last = finalists(contest)
    if len(last) == 2:
        other = [c for c in last if c is not candidate][0]
        return candidate["finalPct"], other["party"]
    if contest["seats"] == 1 and len(contest["candidates"]) == 2:
        other = [c for c in contest["candidates"] if c is not candidate][0]
        return candidate["pct"], other["party"]
    return "", ""


def swing_of(contest):
    """The swing to the winner in the final count, or "" where the published figure is not one.
    A commission with no earlier count between the same two sides measures the swing from nothing,
    and so publishes the winner's whole share as the swing."""
    last = finalists(contest)
    if len(last) == 2:
        won = [c for c in last if c["elected"]]
        if won and number(contest["swing"]) is not None and number(contest["swing"]) == number(won[0]["finalPct"]):
            return ""
    return contest["swing"]


def party_shares(contests):
    """{party: share of the formal vote} at the general election, as a percentage."""
    votes = Counter()
    for contest in contests:
        if contest["kind"] == "general":
            for candidate in contest["candidates"]:
                votes[candidate["party"]] += candidate["votes"]
    total = sum(votes.values())
    return {party: 100.0 * count / total for party, count in votes.items()} if total else {}


def succession(contests):
    """({electorate: [(candidate, contest)]}, {id(contest): the member it replaced}): who sits for
    each electorate after the last election held in it, in the order they were elected, and whose
    seat each contest since the general election filled. A later contest puts its winner in the
    seat of the member it replaces."""
    seats = {}
    replaced = {}
    for contest in sorted(contests, key=lambda c: (c["heldOn"], c["kind"] != "general")):
        elected = [c for c in contest["candidates"] if c["elected"]]
        elected.sort(key=lambda c: c["order"] or 0)
        if contest["kind"] == "general":
            seats[contest["electorate"]] = [(c, contest) for c in elected]
        else:
            sitting = seats.get(contest["electorate"], [])
            for index, (member, _) in enumerate(sitting):
                if member["name"] == contest["replaces"] and elected:
                    replaced[id(contest)] = member
                    sitting[index] = (elected[0], contest)
                    break
    return seats, replaced


def holders(contests):
    """{electorate: [(candidate, contest)]}: who sits for each electorate now."""
    return succession(contests)[0]


def outcomes(contests):
    """{id(contest): what it did to the seat}. A general election's is the commission's wording,
    where it gives one: whether a seat was held or gained turns on who held it before, which these
    files do not say. A later contest's follows from them: its winner's party against the party of
    the member replaced."""
    replaced = succession(contests)[1]
    result = {}
    for contest in contests:
        said = contest["outcome"]
        member = replaced.get(id(contest))
        won = [c for c in contest["candidates"] if c["elected"]]
        if not said and member and won:
            if won[0]["party"] == member["party"]:
                said = "%s hold" % won[0]["party"]
            else:
                said = "%s gain from %s" % (won[0]["party"], member["party"])
        result[id(contest)] = said
    return result


def check(jurisdiction, contests, election, electorates, today=None):
    """Everything wrong with a jurisdiction's contests, as a list of sentences.
    `election` is its entry in data/elections.json; `electorates` the names in its boundary layer."""
    today = today or datetime.date.today().isoformat()
    problems = []
    per_electorate = election["seats"] // max(len(electorates), 1)
    general = Counter()
    sitting = {}

    for contest in sorted(contests, key=lambda c: (c.get("heldOn", ""), c.get("kind") != "general")):
        missing = [key for key in CONTEST_KEYS if key not in contest]
        if missing:
            problems.append("%s: a contest lacks %s" % (contest.get("electorate", "?"), ", ".join(missing)))
            continue
        where = "%s %s (%s)" % (contest["electorate"], contest["heldOn"], contest["kind"])
        candidates = contest["candidates"]
        broken = [c.get("name", "?") for c in candidates if any(key not in c for key in CANDIDATE_KEYS)]
        if broken or not candidates:
            problems.append("%s: candidates missing fields: %s" % (where, ", ".join(broken) or "there are none"))
            continue

        if contest["kind"] not in KINDS:
            problems.append("%s: kind is not one of %s" % (where, ", ".join(KINDS)))
        if contest["electorate"] not in electorates:
            problems.append("%s: not an electorate of %s" % (where, election["boundaries"]))
        if not str(contest["source"]).startswith("http"):
            problems.append("%s: no source" % where)
        if contest["finalCount"] not in ("tcp", "tpp", ""):
            problems.append("%s: finalCount is %r" % (where, contest["finalCount"]))

        names = Counter(c["name"] for c in candidates)
        for name, count in names.items():
            if count > 1 or not name.strip():
                problems.append("%s: candidate %r appears %d times" % (where, name, count))
        for candidate in candidates:
            if not isinstance(candidate["votes"], int) or candidate["votes"] < 0:
                problems.append("%s: %s has votes %r" % (where, candidate["name"], candidate["votes"]))
            if number(candidate["pct"]) is None:
                problems.append("%s: %s has share %r" % (where, candidate["name"], candidate["pct"]))
            if not candidate["party"].strip():
                problems.append("%s: %s has no party (an independent is \"Independent\")" % (where, candidate["name"]))
        if any(not isinstance(c["votes"], int) or number(c["pct"]) is None for c in candidates):
            continue

        votes = sum(c["votes"] for c in candidates)
        if contest["formal"] is not None and votes != contest["formal"]:
            problems.append("%s: first preferences add to %d, formal vote is %d" % (where, votes, contest["formal"]))
        shares = sum(number(c["pct"]) for c in candidates)
        if abs(shares - 100) > 0.1 + 0.05 * len(candidates):
            problems.append("%s: first-preference shares add to %.2f" % (where, shares))
        if None not in (contest["formal"], contest["informal"], contest["turnout"]):
            if contest["formal"] + contest["informal"] != contest["turnout"]:
                problems.append("%s: formal + informal is not the turnout" % where)

        elected = [c for c in candidates if c["elected"]]
        if len(elected) != contest["seats"]:
            problems.append("%s: %d elected for %d seats" % (where, len(elected), contest["seats"]))
        last = finalists(contest)
        if contest["seats"] == 1:
            if len(last) == 2:
                if contest["finalCount"] == "":
                    problems.append("%s: a final count with no finalCount kind" % where)
                top = max(last, key=lambda c: c["finalVotes"])
                if not top["elected"]:
                    problems.append("%s: %s won the final count but is not marked elected" % (where, top["name"]))
                pcts = [number(c["finalPct"]) for c in last]
                if None in pcts or abs(sum(pcts) - 100) > 0.15:
                    problems.append("%s: final-count shares are %s" % (where, [c["finalPct"] for c in last]))
            elif len(last) != 0:
                problems.append("%s: %d candidates in the final count" % (where, len(last)))
            elif contest["kind"] == "countback":
                pass  # a recount of one member's votes: whoever leads it is elected, there is no final pair
            elif len(candidates) > 2:
                problems.append("%s: no final count" % where)
            elif elected and elected[0]["votes"] != max(c["votes"] for c in candidates):
                problems.append("%s: the candidate elected did not top the poll" % where)
        else:
            if sorted(c["order"] or 0 for c in elected) != list(range(1, len(elected) + 1)):
                problems.append("%s: the members elected are not ordered 1 to %d" % (where, len(elected)))
            if contest["kind"] == "general" and not isinstance(contest["quota"], int):
                problems.append("%s: no quota" % where)

        if contest["kind"] == "general":
            general[contest["electorate"]] += 1
            if contest["heldOn"] != election["heldOn"]:
                problems.append("%s: the general election was on %s" % (where, election["heldOn"]))
            if contest["seats"] != per_electorate:
                problems.append("%s: elects %d, the chamber is %d to an electorate" % (where, contest["seats"], per_electorate))
            sitting[contest["electorate"]] = [c["name"] for c in sorted(elected, key=lambda c: c["order"] or 0)]
        else:
            if not contest["cause"].strip() or not contest["replaces"].strip():
                problems.append("%s: needs a cause and the member it replaces" % where)
            if not election["heldOn"] < contest["heldOn"] <= today:
                problems.append("%s: not between the general election and today" % where)
            if contest["seats"] != 1:
                problems.append("%s: a %s fills one seat" % (where, contest["kind"]))
            members = sitting.get(contest["electorate"], [])
            if contest["replaces"] not in members:
                problems.append("%s: %s was not sitting for it (%s were)" % (where, contest["replaces"], ", ".join(members)))
            elif elected:
                members[members.index(contest["replaces"])] = elected[0]["name"]

    for electorate in sorted(electorates):
        if general[electorate] != 1:
            problems.append("%s: %d general-election contests" % (electorate, general[electorate]))
    return problems


def main(arguments):
    jurisdiction = arguments[0]
    with open(os.path.join(APP, "data", "elections.json"), encoding="utf-8") as handle:
        election = [j for j in json.load(handle) if j["id"] == jurisdiction][0]["election"]
    with open(os.path.join(APP, "public", "geo", election["boundaries"] + ".json"), encoding="utf-8") as handle:
        electorates = set(feature["name"] for feature in json.load(handle)["features"])
    contests = load(jurisdiction)
    problems = check(jurisdiction, contests, election, electorates)
    kinds = Counter(c.get("kind") for c in contests)
    print("%s: %d contests (%s), %d candidates" % (
        jurisdiction, len(contests), ", ".join("%d %s" % (n, k) for k, n in sorted(kinds.items())),
        sum(len(c.get("candidates", [])) for c in contests)))
    if "--parties" in arguments:
        parties = Counter(c["party"] for contest in contests for c in contest.get("candidates", []))
        for party, count in sorted(parties.items(), key=lambda item: (-item[1], item[0])):
            print("  %5d  %s" % (count, party))
    for problem in problems:
        print("  " + problem)
    print("ok" if not problems else "%d problems" % len(problems))
    return 1 if problems else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
