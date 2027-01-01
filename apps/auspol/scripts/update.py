"""Bring each parliament's latest election up to what its commission now publishes, and send it to
a running site if anything has changed.

    python3 scripts/update.py wa --raw <directory> --to http://localhost:8787     # from the app directory
    python3 scripts/update.py qld tas --raw <directory> --to https://...          # several
    python3 scripts/update.py all --raw <directory> --to https://...              # every parliament

It runs the jurisdiction's loader (scripts/sources/<jurisdiction>.py) for the latest election in
its register whose result is in, asking the commission afresh: each run downloads into a new
directory under --raw. (An election in progress is not kept up from here: its candidates and then
its result are loaded by hand, see ELECTIONS.md.)
A by-election the commission has listed since, or a figure it has corrected, changes the
election's file under data/contests; the file is then checked as the seed checks it and sent
through the site's import (scripts/push.py). Nothing is sent if the loader or a check objects,
or if the file came out as it was. --force sends it anyway. One parliament's trouble does not stop
the others: each is reported, and the run ends with a failure if any had one.

The file is this tool's only record of what the site holds, so it is changed only when the site
has taken the change: if the site refuses it, or cannot be reached, the file is put back as it
was and the next run finds the change again and sends it again. With no --to the changed file is
kept and nothing is sent; send it with scripts/push.py.

This is the whole of keeping a site current, and is meant to be run on a schedule. Committing the
changed file is left to whoever runs it.
"""

import datetime
import os
import subprocess
import sys

sys.dont_write_bytecode = True  # no __pycache__ beside the scripts
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import contests as contest_data  # noqa: E402
import push  # noqa: E402

APP = contest_data.APP


def update(jurisdiction, raw, site, force):
    loader = os.path.join(APP, "scripts", "sources", jurisdiction + ".py")
    if not os.path.exists(loader):
        print("%s: there is no loader yet (scripts/sources/%s.py)" % (jurisdiction, jurisdiction))
        return 1
    election = contest_data.parliament(contest_data.register(jurisdiction))["id"]
    path = contest_data.path_of(jurisdiction, election)
    with open(path, encoding="utf-8") as handle:
        before = handle.read()

    raw = os.path.join(raw, jurisdiction, datetime.datetime.now(datetime.timezone.utc).strftime("%Y%m%dT%H%M%SZ"))
    done = subprocess.run([sys.executable, "-I", loader, election.split("-", 1)[1], "--raw", raw],
                          cwd=APP, capture_output=True, text=True)
    print(done.stdout.rstrip())
    with open(path, encoding="utf-8") as handle:
        after = handle.read()
    if done.returncode != 0:
        # What the loader would not vouch for is not kept either.
        if after != before:
            with open(path, "w", encoding="utf-8") as handle:
                handle.write(before)
        print(done.stderr.rstrip(), file=sys.stderr)
        print("%s: the loader objected; the file is as it was and nothing was sent" % election)
        return 1
    if after == before and not force:
        print("%s: nothing has changed" % election)
        return 0
    if not site:
        print("%s: changed; no site named (--to), so nothing was sent" % election)
        return 0
    try:
        sent = push.main([site, election])
    except SystemExit as stopped:  # push refuses by exiting: keep going with the other parliaments
        print("%s: not sent (%s)" % (election, stopped.code))
        sent = 1
    if sent != 0 and after != before:
        # Left changed, the file would tell the next run that nothing is new, and what the site
        # refused would never be sent again.
        with open(path, "w", encoding="utf-8") as handle:
            handle.write(before)
        print("%s: the file is as it was, so the next run sends it again" % election)
    return sent


def main(arguments):
    options = {"--raw": None, "--to": None}
    rest = []
    force = False
    while arguments:
        argument = arguments.pop(0)
        if argument in options:
            options[argument] = arguments.pop(0)
        elif argument == "--force":
            force = True
        else:
            rest.append(argument)
    if not rest or not options["--raw"]:
        sys.exit(__doc__)
    wanted = [j["id"] for j in contest_data.jurisdictions()] if rest == ["all"] else rest
    failed = [jurisdiction for jurisdiction in wanted
              if update(jurisdiction, options["--raw"], options["--to"], force) != 0]
    if failed:
        print("failed: %s" % ", ".join(failed))
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
