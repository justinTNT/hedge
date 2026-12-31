"""Replay an election the index holds on a local site, as it came in: before its candidates were
declared, then its candidates, then its result.

    python3 scripts/rehearse.py http://localhost:8787 nsw-2023 before         # from the app directory
    python3 scripts/rehearse.py http://localhost:8787 nsw-2023 nominations
    python3 scripts/rehearse.py http://localhost:8787 nsw-2023 final

    before        takes the election off the site: its parliament is then the one before, which
                  the index has to hold
    nominations   puts the election on as one in progress: its candidates and no figures
    final         puts its result on, as scripts/push.py does, and the site is as it was

It is how the routine for an election to come is practised on one that is over: the same checks
(scripts/contests.py), the same rows (scripts/build_seed.py) and the same import (scripts/push.py)
as the real thing, in the order the real thing happens.

What goes on at "nominations" is the election's own file with the figures left out, worked out
here and written nowhere: the candidates the result lists, in the order it lists them, in the
general election in each electorate. That is not quite what the commission declared at the time.
A candidate who died or withdrew before polling day is missing, and an electorate whose election
was put off (a supplementary election) has the candidates of the election it did hold. Nothing is
made up, and nothing is taken for the commission's list of candidates.

Only a site on this machine is ever sent a rehearsal: it is not for a site people read.
"""

import os
import sys
import urllib.parse

sys.dont_write_bytecode = True  # no __pycache__ beside the scripts
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import build_seed  # noqa: E402
import contests as contest_data  # noqa: E402
import push  # noqa: E402

STEPS = ("before", "nominations", "final")


def local(site):
    """Whether a site is on this machine."""
    parts = urllib.parse.urlsplit(site)
    return parts.scheme in ("http", "https") and parts.hostname in ("localhost", "127.0.0.1", "::1")


def declared(election, contests):
    """(the election's entry, its contests) as they stood with nominations declared and nothing
    counted: see the top of this file for what that leaves out."""
    entry = {key: election[key] for key in ("id", "heldOn", "seats", "sourceUrl", "boundaries", "electorates")
             if key in election}
    entry["stage"] = "nominations"
    standing = []
    for contest in contests:
        if not contest_data.first(contest):
            continue
        standing.append({
            "electorate": contest["electorate"], "heldOn": election["heldOn"], "kind": "general",
            "cause": "", "replaces": "", "seats": contest["seats"],
            "enrolled": None, "formal": None, "informal": None, "turnout": None, "quota": None,
            "outcome": "", "swing": "", "finalCount": "", "source": contest["source"],
            "candidates": [
                {"name": candidate["name"], "party": candidate["party"], "votes": None, "pct": "", "swing": "",
                 "elected": False, "order": None, "finalVotes": None, "finalPct": ""}
                for candidate in contest["candidates"]],
        })
    return entry, standing


def main(arguments):
    if len(arguments) != 3 or arguments[2] not in STEPS:
        sys.exit(__doc__)
    site, wanted, step = arguments
    if not local(site):
        sys.exit("%s is not a site on this machine: a rehearsal is sent nowhere else" % site)
    found = [j for j in contest_data.jurisdictions() if j["id"] == wanted.split("-", 1)[0]]
    if not found:
        sys.exit("%s: not an election of any of the nine" % wanted)
    jurisdiction = found[0]
    register = jurisdiction["elections"]
    if not register or register[0]["id"] != wanted:
        sys.exit("%s: only the latest election in a register is replayed (%s's is %s)" % (
            wanted, jurisdiction["id"], register[0]["id"] if register else "empty"))
    election = register[0]
    if not contest_data.decided(election):
        sys.exit("%s is itself in progress: there is no result to replay" % wanted)
    contests = contest_data.load(jurisdiction["id"], wanted)
    if contests is None:
        sys.exit("%s is not loaded" % wanted)

    if step == "final":
        return push.main([site, wanted])

    # Without the election before it, the site would have no parliament to show for the jurisdiction.
    if len(register) < 2 or contest_data.load(jurisdiction["id"], register[1]["id"]) is None:
        sys.exit("%s: the index does not hold the election before it, so there is no parliament to show while it is in progress" % wanted)
    key = push.admin_key(site)
    if step == "before":
        push.withdraw(site, key, wanted)
        print("%s's parliament on %s is now the one elected at %s" % (jurisdiction["id"], site, register[1]["id"]))
        return 0

    entry, standing = declared(election, contests)
    jurisdiction["elections"] = [entry] + register[1:]
    sql, problems, _ = build_seed.build(
        [jurisdiction], portraits=False,
        load=lambda j, e: standing if e == wanted else contest_data.load(j, e))
    if problems:
        print("The rehearsal does not pass the checks; nothing sent:", file=sys.stderr)
        for problem in problems:
            print("  " + problem, file=sys.stderr)
        return 1
    done = push.send(site, key, push.requests_of(sql.rows)[wanted])
    print("%s: in progress on %s, with %d candidates in %d electorates and nothing counted" % (
        done["election"], site, done["candidates"], done["contests"]))
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
