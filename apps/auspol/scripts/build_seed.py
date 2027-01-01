"""Write the seed migration from the data files, after checking they agree with each other.

    python3 scripts/build_seed.py            # from the app directory; writes migrations/0002_seed.sql
                                             # and migrations/0004_portraits.sql
    python3 scripts/build_seed.py --check wa # writes nothing: checks one jurisdiction, and prints each
                                             # election's party lines to hold against the published result

Reads data/jurisdictions.json (the nine), data/elections/<jurisdiction>.json (its general elections,
the latest first: the register of them, and what no count says, such as who formed government),
data/contests/<jurisdiction>/<year>.json (every candidate in every electorate at one election, and
at each by-election of its parliament, from the electoral commission's results: see
scripts/contests.py) and public/geo/<layer>.json (the electorates an election was fought on, where
a layer has been built for it), and refuses to write a seed unless, for every election:

  * each contest stands up on its own (contests.check): votes add to the formal vote, one winner a
    seat, the winner is who won the final count, a by-election replaces someone who was sitting;
  * where the election has a boundary layer, there is one general-election contest for every
    feature of it and none for anything else: the check that the layer is the right vintage;
  * the members those contests elect number the chamber's seats, and where the party lines are
    stated, each line's seats equal the members elected for the parties it counts, and every
    member is counted by exactly one line.

An election in the register with no contests file is not in the seed: it has not been loaded yet.
A jurisdiction's latest election whose result is in has to be. Where an election's party lines are
not stated they are worked out from its contests: a line for every party that won a seat or a
hundredth of the vote.

An election in progress (the register's first entry, at "stage": "nominations") is checked as far
as it can be (contests.check_nominations: every electorate, its candidates, no figures) and its
rows are worked out, for scripts/push.py to send to a running site. It is no part of the seed: an
empty database starts from results, and the seed is written for the tables as the first migration
made them.

Who sits for a seat is the winner of the last election held in it, so a by-election changes the
seat's row, and a party line's "seats now" with it; its seats at the general election stay as they
were. A party line's share of the vote is not stated anywhere: it is the first preferences of the
candidates it counts, over the formal vote.

The members' photographs (data/portraits/<jurisdiction>.json, which scripts/portraits.py writes) go
in a migration of their own, since their table came after the seed. Each has to say where it is
from and under what licence, and only one of a member now sitting is written: a portrait kept
under a name that no longer sits for its electorate is left out, and counted.

The seed is for an empty database. Once the site is live its data is edited in the admin, and this
script is how a new deployment starts, not how an old one is updated.
"""

import calendar
import datetime
import json
import os
import re
import sys
from collections import Counter

sys.dont_write_bytecode = True  # no __pycache__ beside the scripts
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import contests as contest_data  # noqa: E402

APP = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))

# The parties with a colour of their own (see partyClass in the client). Any other party takes the
# key of the party line that counts it, or "oth". A party that went by another name in its day
# ("National", "Country") takes its colour from "keys" in data/sources/<jurisdiction>.json.
PARTY_KEYS = {
    "Labor": "alp", "Liberal": "lib", "Nationals": "nat", "Liberal National": "lnp",
    "Country Liberal": "clp", "Greens": "grn", "One Nation": "onp", "Independent": "ind",
}


def party_keys(jurisdiction):
    """PARTY_KEYS, and the jurisdiction's own names for the same parties."""
    keys = dict(PARTY_KEYS)
    path = os.path.join(APP, "data", "sources", jurisdiction + ".json")
    if os.path.exists(path):
        with open(path, encoding="utf-8") as handle:
            keys.update(json.load(handle).get("keys", {}))
    return keys


def long_date(day):
    then = datetime.date.fromisoformat(day)
    return "%d %s" % (then.day, then.strftime("%B %Y"))


def together(names):
    return names[0] if len(names) == 1 else "%s and %s" % (", ".join(names[:-1]), names[-1])


def unread_note(jurisdiction, election, contests, until):
    """A sentence for the election's page naming the by-elections or countbacks of its parliament
    that data/sources/<jurisdiction>.json marks "unread": held, but with no count the loader can
    use. Without it the page would show those seats as the last contest the index holds left
    them, and nothing would say why."""
    path = os.path.join(APP, "data", "sources", jurisdiction + ".json")
    if not os.path.exists(path):
        return ""
    with open(path, encoding="utf-8") as handle:
        listed = json.load(handle).get("vacancies", [])
    held = set((contest["electorate"], contest["heldOn"]) for contest in contests)
    days = {}
    for vacancy in listed:
        day = vacancy["heldOn"]
        if vacancy.get("unread") and election["heldOn"] < day and (not until or day < until) \
                and (vacancy["electorate"], day) not in held:
            days.setdefault(day, []).append(vacancy["electorate"])
    if not days:
        return ""
    several = any(contest["seats"] > 1 for contest in contests)
    count = sum(len(names) for names in days.values())
    kind = ("countback" if several else "by-election") + ("s" if count > 1 else "")
    where = together(["%s (%s)" % (together(sorted(names)), long_date(day)) for day, names in sorted(days.items())])
    return "Not in this index: the %s in %s, whose %s could not be read from what the commission publishes. " \
           "%s shown as the last contest the index holds left %s." % (
               kind, where, "results" if count > 1 else "result",
               "Those seats are" if count > 1 else "That seat is", "them" if count > 1 else "it")


def slug(text):
    return re.sub(r"[^a-z0-9]+", "-", text.lower()).strip("-")


def quote(value):
    if value is None:
        return "NULL"
    if isinstance(value, bool):
        return "1" if value else "0"
    if isinstance(value, int):
        return str(value)
    return "'" + str(value).replace("'", "''") + "'"


def insert(table, columns, values):
    return "INSERT INTO %s (%s) VALUES (%s);" % (table, ", ".join(columns), ", ".join(quote(v) for v in values))


class Seed(list):
    """The seed's lines, and beside them the rows they insert, for whoever wants the rows
    themselves (scripts/push.py). The portraits' lines are kept apart: they are a later
    migration's."""

    def __init__(self, lines=()):
        super().__init__(lines)
        self.rows = []
        self.portraits = []

    def row(self, table, columns, values, beside=None, seeded=True):
        """Add a row. `beside` is the columns a later migration added to its table: they go with
        the row to whoever wants the rows, and stay out of the seed's line, which is written for
        the table as the first migration made it. A row not `seeded` is no line of the seed."""
        self.rows.append((table, dict(zip(columns, values), **(beside or {}))))
        if seeded:
            (self.portraits if table == "portraits" else self).append(insert(table, columns, values))


PORTRAIT_KEYS = ("electorate", "member", "thumb", "image", "credit", "licence", "licenceUrl", "publisher", "source")


def portraits_of(jurisdiction):
    """The portraits kept for a jurisdiction (see scripts/portraits.py); none if it has no file."""
    path = os.path.join(APP, "data", "portraits", jurisdiction + ".json")
    if not os.path.exists(path):
        return []
    with open(path, encoding="utf-8") as handle:
        return json.load(handle)


def build_portraits(jurisdiction, sql, problems, totals):
    """Add the portraits of a jurisdiction's sitting members to the seed, once the rows of the
    election its parliament came from are in it."""
    identifier = jurisdiction["id"]
    latest = (contest_data.parliament(jurisdiction["elections"]) or {}).get("id")
    sitting = {(row["electorate"], row["member"]) for table, row in sql.rows
               if table == "seat_results" and row["election_id"] == latest}
    seen = set()
    for number, portrait in enumerate(portraits_of(identifier), 1):
        where = "%s portrait %d (%s)" % (identifier, number, portrait.get("member", "?"))
        if set(portrait) != set(PORTRAIT_KEYS):
            problems.append("%s: has %s, not %s" % (where, ", ".join(sorted(portrait)), ", ".join(PORTRAIT_KEYS)))
            continue
        for key in ("thumb", "image", "source"):
            if not portrait[key].startswith("https://"):
                problems.append("%s: its %s is not an https address" % (where, key))
        if portrait["licenceUrl"] and not portrait["licenceUrl"].startswith("https://"):
            problems.append("%s: its licenceUrl is not an https address" % where)
        if not portrait["publisher"]:
            problems.append("%s: does not say its publisher" % where)
        if portrait["publisher"] == "Wikimedia Commons" and not portrait["licence"]:
            problems.append("%s: a Commons picture that does not say its licence" % where)
        key = (portrait["electorate"], portrait["member"])
        if key in seen:
            problems.append("%s: a second portrait of the same member" % where)
        seen.add(key)
        if key not in sitting:
            totals["portraits of no one sitting"] += 1
            continue
        sql.row(
            "portraits",
            # created_at 0: found by a script, not made in the admin (which stamps its own)
            ["id", "jurisdiction_id", "electorate", "member", "thumb", "image", "credit", "licence",
             "licence_url", "publisher", "source_url", "created_at"],
            ["%s-%s-%s" % (identifier, slug(portrait["electorate"]), slug(portrait["member"])), identifier,
             portrait["electorate"], portrait["member"], portrait["thumb"], portrait["image"], portrait["credit"],
             portrait["licence"], portrait["licenceUrl"], portrait["publisher"], portrait["source"], 0],
        )
        totals["portraits"] += 1


def epoch(day):
    """A calendar day as seconds since the epoch at UTC midnight: what the admin's date picker stores."""
    year, month, date = (int(part) for part in day.split("-"))
    return calendar.timegm((year, month, date, 0, 0, 0))


def stated_lines(election, elected, now, shares, name, problems):
    """([(party, key, seats, seats now, vote share, note)], {label: key}): the party lines an
    election's entry states, held against the members its contests elected."""
    lines = []
    counted = Counter()
    line_keys = {}
    for party in election["parties"]:
        counts = party.get("counts", [party["party"]])
        seats = sum(elected[label] for label in counts)
        if seats != party["seats"]:
            problems.append("%s: %s has %d seats but %d members elected" % (name, party["party"], party["seats"], seats))
        if not any(label in shares for label in counts):
            problems.append("%s: no candidate stood for %s" % (name, party["party"]))
        lines.append((party["party"], party["key"], party["seats"], sum(now[label] for label in counts),
                      "%.2f" % sum(shares.get(label, 0.0) for label in counts), party.get("note", "")))
        counted.update(counts)
        for label in counts:
            line_keys[label] = party["key"]
    if sum(party["seats"] for party in election["parties"]) != election["seats"]:
        problems.append("%s: the party lines do not add up to %d seats" % (name, election["seats"]))
    for label in set(elected) | set(now):
        if counted[label] != 1:
            problems.append("%s: members sitting for %s are counted by %d party lines" % (name, label, counted[label]))
    for label, count in counted.items():
        if count > 1:
            problems.append("%s: votes for %s are counted by %d party lines" % (name, label, count))
    return lines, line_keys


def worked_lines(elected, now, shares, keys):
    """The same, for an election whose entry states no party lines: a line for every party that
    won a seat (then or at a by-election) or took a hundredth of the vote, in order of seats and
    then of votes, and one for everyone else together."""
    own = set(elected) | set(now) | set(label for label, share in shares.items() if share >= 1.0)
    lines = [("Independents" if label == "Independent" else label, keys.get(label, "oth"), elected[label],
              now[label], "%.2f" % shares.get(label, 0.0), "")
             for label in sorted(own, key=lambda label: (-elected[label], -shares.get(label, 0.0), label))]
    rest = sum(share for label, share in shares.items() if label not in own)
    if rest > 0:
        lines.append(("Others", "oth", 0, 0, "%.2f" % rest, ""))
    return lines, {}


ELECTION_COLUMNS = ["id", "jurisdiction_id", "held_on", "seats", "government", "government_key", "status", "head",
                    "summary", "two_party_preferred", "next_due", "source_url", "boundaries"]
CONTEST_COLUMNS = ["id", "election_id", "electorate", "slug", "held_on", "kind", "cause", "replaces", "seats",
                   "enrolled", "formal", "informal", "turnout", "quota", "outcome", "swing", "final_count", "source_url"]
CANDIDATE_COLUMNS = ["id", "contest_id", "name", "party", "party_key", "votes", "share", "swing", "elected",
                     "final_votes", "final_share", "sort_order"]


def build_nominations(jurisdiction, election, contests, keys, sql, totals):
    """The rows of an election whose result is not in: itself, and the general election in each
    electorate with its candidates in the commission's order. No party lines and no members; no
    line of the seed either (see the top of this file). A contest and a candidate have the ids
    the result will give them."""
    sql.row(
        "elections", ELECTION_COLUMNS,
        [election["id"], jurisdiction["id"], epoch(election["heldOn"]), election["seats"], "", "", "", "", "", "", "",
         election.get("sourceUrl", ""), election.get("boundaries", "")],
        beside={"stage": "nominations"}, seeded=False)
    for contest in sorted(contests, key=lambda c: c["electorate"]):
        identifier = "%s-%s" % (election["id"], slug(contest["electorate"]))
        sql.row(
            "contests", CONTEST_COLUMNS,
            [identifier, election["id"], contest["electorate"], slug(contest["electorate"]), epoch(contest["heldOn"]),
             contest["kind"], "", "", contest["seats"], contest["enrolled"], None, None, None, None, "", "", "",
             contest["source"]],
            seeded=False)
        for index, candidate in enumerate(contest["candidates"]):
            sql.row(
                "candidates", CANDIDATE_COLUMNS,
                ["%s-%d" % (identifier, index + 1), identifier, candidate["name"], candidate["party"],
                 keys.get(candidate["party"]) or "oth", 0, "", "", 0, None, "", index],
                seeded=False)
        totals["standing"] += len(contest["candidates"])
    totals["in progress"] += 1
    return 0


def build_election(jurisdiction, election, contests, until, sql, problems, totals, next_loaded=True):
    """Check one election against its contests and add its rows to the seed. Returns the number
    of members sitting at the end of its parliament, or None if it did not pass. `next_loaded` is
    whether the index holds the general election that followed: where it does not, the page says so."""
    name = "%s (%s)" % (jurisdiction["id"], election["id"])
    keys = party_keys(jurisdiction["id"])
    boundaries = election.get("boundaries", "")
    electorates = None
    if boundaries:
        layer_path = os.path.join(APP, "public", "geo", boundaries + ".json")
        with open(layer_path, encoding="utf-8") as handle:
            layer = json.load(handle)
        if layer["id"] != boundaries:
            problems.append("%s: %s says it is layer %s" % (name, layer_path, layer["id"]))
        electorates = set(feature["name"] for feature in layer["features"])

    found = contest_data.check(jurisdiction["id"], contests, election, electorates, until)
    if not str(election.get("sourceUrl", "")).startswith("http"):
        found.append("the register gives no source for the election")
    problems.extend("%s: %s" % (name, problem) for problem in found)
    if found:
        return None
    held_in = electorates if electorates is not None else set(c["electorate"] for c in contests)
    slugs = Counter(slug(electorate) for electorate in held_in)
    problems.extend("%s: %d electorates share the address %s" % (name, n, s) for s, n in slugs.items() if n > 1)
    if not contest_data.decided(election):
        return build_nominations(jurisdiction, election, contests, keys, sql, totals)

    # The chamber, the party lines and the members elected must agree: as elected, and now.
    at_election = contest_data.holders([c for c in contests if contest_data.first(c)])
    sitting = contest_data.holders(contests)
    members = [candidate for electorate in at_election.values() for candidate, _ in electorate]
    if len(members) != election["seats"]:
        problems.append("%s: %d members elected for %d seats" % (name, len(members), election["seats"]))
    elected = Counter(candidate["party"] for candidate in members)
    now = Counter(candidate["party"] for electorate in sitting.values() for candidate, _ in electorate)
    shares = contest_data.party_shares(contests)
    if "parties" in election:
        lines, line_keys = stated_lines(election, elected, now, shares, name, problems)
    else:
        lines, line_keys = worked_lines(elected, now, shares, keys)

    if election.get("government"):
        governing = [line for line in lines if line[1] == election.get("governmentKey")]
        if not governing:
            problems.append("%s: no party line has the government's key %s" % (name, election.get("governmentKey")))
        elif election.get("status") not in ("majority", "minority"):
            problems.append("%s: a government is a majority or a minority, not %r" % (name, election.get("status")))
        else:
            # What the page says of the government has to be true of the chamber as it last sat.
            held = governing[0][3]
            if (held > election["seats"] // 2) != (election["status"] == "majority"):
                problems.append("%s: %s holds %d of %d seats, which is not a %s" % (
                    name, governing[0][0], held, election["seats"], election["status"]))

    def key_of(party):
        return keys.get(party) or line_keys.get(party) or "oth"

    sql.append("-- %s: %s, %s" % (jurisdiction["name"], jurisdiction["chamber"], election["heldOn"]))
    sql.row(
        "elections", ELECTION_COLUMNS,
        [election["id"], jurisdiction["id"], epoch(election["heldOn"]), election["seats"],
         election.get("government", ""), election.get("governmentKey", ""), election.get("status", ""),
         election.get("head", ""),
         " ".join(part for part in (
             election.get("summary", ""),
             unread_note(jurisdiction["id"], election, contests, until),
             "" if next_loaded or not until else
             "The general election that followed, on %s, is not in this index." % long_date(until)) if part),
         election.get("twoPartyPreferred", ""),
         election.get("nextDue", ""), election.get("sourceUrl", ""), boundaries],
        beside={"stage": "final"},
    )
    for index, (party, key, seats, seats_now, vote_share, note) in enumerate(lines):
        sql.row(
            "party_results",
            ["id", "election_id", "party", "party_key", "seats", "seats_now", "vote_share", "note", "sort_order"],
            ["%s-%s" % (election["id"], slug(party)), election["id"], party, key, seats, seats_now, vote_share, note, index],
        )

    # Every contest and everyone who stood in it.
    outcomes = contest_data.outcomes(contests)
    contest_ids = {}
    taken = Counter()
    for contest in sorted(contests, key=lambda c: (c["electorate"], c["heldOn"])):
        identifier = "%s-%s" % (election["id"], slug(contest["electorate"]))
        if not contest_data.first(contest):
            identifier += "-" + contest["heldOn"]
        # Two seats of one electorate can fall vacant together and be recounted on one day.
        taken[identifier] += 1
        if taken[identifier] > 1:
            identifier += "-%d" % taken[identifier]
        contest_ids[id(contest)] = identifier
        sql.row(
            "contests", CONTEST_COLUMNS,
            [identifier, election["id"], contest["electorate"], slug(contest["electorate"]), epoch(contest["heldOn"]),
             contest["kind"], contest["cause"], contest["replaces"], contest["seats"], contest["enrolled"],
             contest["formal"], contest["informal"], contest["turnout"], contest["quota"], outcomes[id(contest)],
             contest_data.swing_of(contest), contest["finalCount"], contest["source"]],
        )
        for index, candidate in enumerate(contest["candidates"]):
            sql.row(
                "candidates", CANDIDATE_COLUMNS,
                ["%s-%d" % (identifier, index + 1), identifier, candidate["name"], candidate["party"],
                 key_of(candidate["party"]), candidate["votes"], candidate["pct"], candidate["swing"],
                 (candidate["order"] or 1) if candidate["elected"] else 0,
                 candidate["finalVotes"], candidate["finalPct"], index],
            )
        totals["candidates"] += len(contest["candidates"])
        totals["by-elections"] += not contest_data.first(contest)

    # Who sits for each seat: alphabetical by electorate; within one, the order of election.
    index = 0
    for electorate in sorted(sitting):
        for place, (candidate, contest) in enumerate(sitting[electorate]):
            identifier = "%s-%s" % (election["id"], slug(electorate))
            if len(sitting[electorate]) > 1:
                identifier += "-%d" % (place + 1)
            margin, against = contest_data.winner_line(contest, candidate)
            sql.row(
                "seat_results",
                ["id", "election_id", "contest_id", "electorate", "member", "party", "party_key", "margin",
                 "against", "sort_order"],
                [identifier, election["id"], contest_ids[id(contest)], electorate, candidate["name"],
                 candidate["party"], key_of(candidate["party"]), margin, against, index],
            )
            index += 1
    sql.append("")
    totals["elections"] += 1
    totals["contests"] += len(contests)
    return index


def build(jurisdictions, portraits=True, load=None):
    """(the seed's lines, what is wrong with the data, counts of what was written) for these
    jurisdictions, each with its register. `load` reads an election's contests, as contests.load
    does and in its place: a rehearsal's way in."""
    load = load or contest_data.load
    problems = []
    sql = Seed([
        "-- AUTO-GENERATED by scripts/build_seed.py from data/ -- do not edit by hand.",
        "-- The nine parliaments: each general election by party, every candidate in every electorate",
        "-- at it and at the by-elections of its parliament, and who sat for each seat as a result.",
        "",
    ])
    totals = Counter()

    for jurisdiction in jurisdictions:
        sql.row(
            "jurisdictions",
            ["id", "name", "level", "region", "chamber", "head_title", "sort_order"],
            [jurisdiction["id"], jurisdiction["name"], jurisdiction["level"], jurisdiction["region"],
             jurisdiction["chamber"], jurisdiction["headTitle"], jurisdiction["order"]],
        )
        days = [election["heldOn"] for election in jurisdiction["elections"]]
        if days != sorted(days, reverse=True) or len(set(days)) != len(days):
            problems.append("%s: its elections are not listed the latest first, each once" % jurisdiction["id"])
        if any(not contest_data.decided(election) for election in jurisdiction["elections"][1:]):
            problems.append("%s: an election still at nominations is not its latest" % jurisdiction["id"])
        # The election the jurisdiction's parliament came from: its latest whose result is in.
        sitting = contest_data.parliament(jurisdiction["elections"])
        following, loaded = None, True
        for election in jurisdiction["elections"]:
            until, following = following, election["heldOn"]
            next_loaded, loaded = loaded, False
            totals["registered"] += contest_data.decided(election)
            try:
                contests = load(jurisdiction["id"], election["id"])
            except (OSError, KeyError, ValueError) as error:
                problems.append("%s (%s): %s" % (jurisdiction["id"], election["id"], error))
                continue
            if contests is None:
                if election is sitting:
                    problems.append("%s (%s): the latest election has no contests file" % (jurisdiction["id"], election["id"]))
                elif not contest_data.decided(election):
                    problems.append("%s (%s): an election in progress has no file of its candidates" % (jurisdiction["id"], election["id"]))
                continue
            loaded = True
            members = build_election(jurisdiction, election, contests, until, sql, problems, totals, next_loaded)
            if election is sitting:
                totals["members"] += members or 0
        if portraits:
            build_portraits(jurisdiction, sql, problems, totals)

    # A row's id is its primary key: the database would refuse the second of two the same.
    for (table, key), count in sorted(Counter((table, row["id"]) for table, row in sql.rows).items()):
        if count > 1:
            problems.append("%s: %d rows have the id %s" % (table, count, key))
    return sql, problems, totals


def check_only(wanted):
    """Check some jurisdictions and print their elections' party lines; write nothing."""
    jurisdictions = [j for j in contest_data.jurisdictions() if not wanted or j["id"] in wanted]
    sql, problems, totals = build(jurisdictions)
    election = None
    for line in sql:
        found = re.match(r"INSERT INTO (\w+) \((.*?)\) VALUES \((.*)\);$", line)
        if not found:
            continue
        if found.group(1) == "elections":
            election = found.group(3).split(",")[0].strip("'")
            print(election)
        elif found.group(1) == "party_results":
            values = re.findall(r"'((?:[^']|'')*)'|(\d+)", found.group(3))
            flat = [text.replace("''", "'") if text or not digits else digits for text, digits in values]
            print("  %-34s %3s seats%s  %6s%%" % (flat[2], flat[4], "" if flat[4] == flat[5] else " (%s now)" % flat[5], flat[6]))
    for table, row in sql.rows:
        if table == "elections" and row["stage"] == "nominations":
            print("%s: nominations, nothing counted" % row["id"])
    for problem in problems:
        print("  PROBLEM " + problem)
    if totals["in progress"]:
        print("%d in progress, %d candidates standing; and" % (totals["in progress"], totals["standing"]))
    print("%d elections, %d contests, %d candidates; %s" % (
        totals["elections"], totals["contests"], totals["candidates"],
        "%d problems" % len(problems) if problems else "every check passed"))
    return 1 if problems else 0


def main():
    if "--check" in sys.argv[1:]:
        return check_only([argument for argument in sys.argv[1:] if not argument.startswith("--")])
    jurisdictions = contest_data.jurisdictions()
    sql, problems, totals = build(jurisdictions)
    if problems:
        print("The data files disagree; no seed written:", file=sys.stderr)
        for problem in problems:
            print("  " + problem, file=sys.stderr)
        return 1

    out = os.path.join(APP, "migrations", "0002_seed.sql")
    os.makedirs(os.path.dirname(out), exist_ok=True)
    with open(out, "w", encoding="utf-8") as handle:
        handle.write("\n".join(sql))
    print("%s: %d jurisdictions, %d of their %d general elections, %d members sitting, %d contests (%d of them by-elections and countbacks), %d candidates; every check passed" % (
        os.path.relpath(out, APP), len(jurisdictions), totals["elections"], totals["registered"], totals["members"],
        totals["contests"], totals["by-elections"], totals["candidates"]))
    if totals["in progress"]:
        print("  not in it: %d in progress (%d candidates standing), which scripts/push.py sends" % (
            totals["in progress"], totals["standing"]))

    out = os.path.join(APP, "migrations", "0004_portraits.sql")
    with open(out, "w", encoding="utf-8") as handle:
        handle.write("\n".join([
            "-- AUTO-GENERATED by scripts/build_seed.py from data/portraits/ -- do not edit by hand.",
            "-- The photographs of the members sitting, each with its credit, licence and publisher.",
            "",
        ] + sql.portraits) + "\n")
    print("%s: portraits of %d of the %d members sitting%s" % (
        os.path.relpath(out, APP), totals["portraits"], totals["members"],
        "; %d left out, of no member now sitting" % totals["portraits of no one sitting"]
        if totals["portraits of no one sitting"] else ""))
    return 0


if __name__ == "__main__":
    sys.exit(main())
