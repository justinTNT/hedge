"""Send elections to a running site: what the seed would hold for them, through the site's import.

    python3 scripts/push.py http://localhost:8787 wa-2021        # from the app directory: one election
    python3 scripts/push.py http://localhost:8787 wa             # every election of one jurisdiction,
                                                                 # and its members' portraits
    python3 scripts/push.py http://localhost:8787 wa-portraits   # its portraits alone
    python3 scripts/push.py http://localhost:8787                # everything
    python3 scripts/push.py http://localhost:8787 --withdraw wa-2029     # take an election off the site

The seed (scripts/build_seed.py) is how an empty database starts. This is how one that is already
running is brought up to the data files: an election loaded since, a correction, an election in
progress (its candidates, then its result). Each election is checked exactly as the seed checks it
and sent whole; the site replaces what it held for that election in one step, so a reader never
sees half of one. --withdraw is the way back from an election sent by mistake: the site drops it
and everything under it, and refuses if that would leave its jurisdiction with no result at all. A jurisdiction's
portraits (data/portraits/, see scripts/portraits.py) are sent the same way, all of them at once;
the site keeps any portrait made or changed in its admin, and takes none for that member.

The admin key is read from the environment (AUSPOL_ADMIN_KEY) or, for a local site, from .dev.vars.
It is never printed.
"""

import json
import os
import sys
import urllib.error
import urllib.parse
import urllib.request

sys.dont_write_bytecode = True  # no __pycache__ beside the scripts
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import build_seed  # noqa: E402
import contests as contest_data  # noqa: E402

APP = build_seed.APP


def local(site):
    """Whether a site is on this machine: by the host its address names, not by how the address
    begins (http://localhost.example.com is somewhere else)."""
    parts = urllib.parse.urlsplit(site)
    return parts.scheme in ("http", "https") and parts.hostname in ("localhost", "127.0.0.1", "::1")


def admin_key(site):
    key = os.environ.get("AUSPOL_ADMIN_KEY", "")
    path = os.path.join(APP, ".dev.vars")
    if not key and local(site) and os.path.exists(path):
        with open(path, encoding="utf-8") as handle:
            for line in handle:
                name, _, value = line.strip().partition("=")
                if name == "ADMIN_KEY":
                    key = value.strip().strip('"')
    if not key:
        sys.exit("no admin key: set AUSPOL_ADMIN_KEY")
    return key


def camel(column):
    head, *rest = column.split("_")
    return head + "".join(part.capitalize() for part in rest)


def fields(row, rename=(), drop=()):
    """A row as the import names its fields."""
    rename = dict(rename)
    return {rename.get(column, camel(column)): value for column, value in row.items() if column not in drop}


def requests_of(rows):
    """{election id: the import's request for it} from the rows a seed inserts."""
    of = lambda table: [row for name, row in rows if name == table]
    jurisdictions = {row["id"]: row for row in of("jurisdictions")}
    found = {}
    for election in of("elections"):
        identifier = election["id"]
        contests = []
        for contest in of("contests"):
            if contest["election_id"] != identifier:
                continue
            standing = sorted((c for c in of("candidates") if c["contest_id"] == contest["id"]), key=lambda c: c["sort_order"])
            entry = fields(contest, drop=("election_id",))
            entry["candidates"] = [fields(c, rename={"party_key": "key"}, drop=("contest_id", "sort_order")) for c in standing]
            contests.append(entry)
        found[identifier] = {
            "jurisdiction": fields(jurisdictions[election["jurisdiction_id"]]),
            "election": fields(election, drop=("jurisdiction_id",)),
            "parties": [fields(p, rename={"party_key": "key"}, drop=("election_id", "sort_order"))
                        for p in sorted(of("party_results"), key=lambda p: p["sort_order"]) if p["election_id"] == identifier],
            "contests": contests,
            "seats": [fields(seat, rename={"party_key": "key", "contest_id": "contest"}, drop=("election_id", "sort_order"))
                      for seat in sorted(of("seat_results"), key=lambda seat: seat["sort_order"]) if seat["election_id"] == identifier],
        }
    return found


def portraits_of(rows, jurisdiction):
    """The portraits import's request for a jurisdiction, from the rows a seed inserts."""
    return {"jurisdiction": jurisdiction,
            "portraits": [fields(row, drop=("jurisdiction_id", "created_at")) for table, row in rows
                          if table == "portraits" and row["jurisdiction_id"] == jurisdiction]}


def send(site, key, request, what="election"):
    body = json.dumps(request).encode("utf-8")
    call = urllib.request.Request(
        site.rstrip("/") + "/api/import/" + what, data=body, method="POST",
        headers={"Content-Type": "application/json", "X-Admin-Key": key, "User-Agent": "auspol-push"})
    try:
        with urllib.request.urlopen(call, timeout=120) as response:
            return json.loads(response.read().decode("utf-8"))
    except urllib.error.HTTPError as error:
        name = {"election": lambda: request["election"]["id"],
                "portraits": lambda: "%s's portraits" % request["jurisdiction"],
                "withdraw": lambda: "to withdraw %s" % request["election"]}[what]()
        sys.exit("%s refused %s: %d %s" % (site, name, error.code, error.read().decode("utf-8", "replace")[:300]))


def withdraw(site, key, election):
    done = send(site, key, {"election": election}, "withdraw")
    print("%s: withdrawn, with %d contests" % (done["election"], done["contests"]) if done["contests"]
          else "%s: the site did not hold it" % done["election"])


def main(arguments):
    if not arguments:
        sys.exit(__doc__)
    site, wanted = arguments[0], arguments[1:]
    if wanted[:1] == ["--withdraw"]:
        if len(wanted) < 2:
            sys.exit(__doc__)
        key = admin_key(site)
        for election in wanted[1:]:
            withdraw(site, key, election)
        return 0
    # "wa-portraits" asks for a jurisdiction's portraits and none of its elections.
    pictured = [w[:-len("-portraits")] for w in wanted if w.endswith("-portraits")]
    jurisdictions = [j for j in contest_data.jurisdictions()
                     if not wanted or j["id"] in wanted or any(w.startswith(j["id"] + "-") for w in wanted)]
    sql, problems, _ = build_seed.build(jurisdictions)
    if problems:
        print("The data files disagree; nothing sent:", file=sys.stderr)
        for problem in problems:
            print("  " + problem, file=sys.stderr)
        return 1
    requests = requests_of(sql.rows)
    chosen = [identifier for identifier in requests
              if not wanted or identifier in wanted or identifier.split("-", 1)[0] in wanted]
    missing = [w for w in wanted if "-" in w and w not in requests and not w.endswith("-portraits")]
    if missing:
        sys.exit("not loaded: %s" % ", ".join(missing))
    key = admin_key(site)
    for identifier in chosen:
        done = send(site, key, requests[identifier])
        print("%s: %d contests, %d candidates, %d seats%s" % (
            done["election"], done["contests"], done["candidates"], done["seats"],
            "" if requests[identifier]["election"]["stage"] == "final" else "; in progress, nothing counted"))
    # Portraits go after the elections: one is of a member, and the site has to hold the member.
    for jurisdiction in jurisdictions:
        if not wanted or jurisdiction["id"] in wanted or jurisdiction["id"] in pictured:
            done = send(site, key, portraits_of(sql.rows, jurisdiction["id"]), "portraits")
            kept = done.get("kept", 0)
            print("%s: %d portraits%s" % (done["jurisdiction"], done["portraits"], "; %d of the admin's own left as they are" % kept if kept else ""))
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
