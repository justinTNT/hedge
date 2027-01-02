#!/usr/bin/env bash
set -euo pipefail
root=$(cd "$(dirname "$0")/../.." && pwd)
cd "$root"
dotnet run --project test/BoundaryFixtures/Generate.fsproj
# Every statement the generator wrote for the probe's tables prepares against the schema it wrote for
# them: a statement naming a column the model does not make fails here.
python3 -I -B - test/BoundaryFixtures/generated/probe-schema.sql test/BoundaryFixtures/generated/probe-statements.sql <<'PY'
import sqlite3, sys
db = sqlite3.connect(":memory:")
try:
    db.executescript(open(sys.argv[1]).read())
except sqlite3.Error as error:
    print("FAIL: the generated schema does not load: %s" % error)
    sys.exit(1)
statements = [s for s in open(sys.argv[2]).read().split("\n") if s.strip()]
failed = []
for statement in statements:
    try:
        db.execute("EXPLAIN " + statement, [None] * statement.count("?")).fetchall()
    except sqlite3.Error as error:
        failed.append("%s\n    %s" % (error, statement))
if failed:
    print("FAIL: generated statements that do not prepare against the generated schema:")
    print("\n".join("  " + f for f in failed))
    sys.exit(1)
print("Generated table statements prepare against the generated schema: %d" % len(statements))
PY
dotnet fable test/BoundaryFixtures/Runtime.fsproj -o test/BoundaryFixtures/dist --noCache
node --test test/BoundaryFixtures/run.mjs
dotnet fable packages/hedge/src/Admin/Admin.fsproj -o apps/articles/dist/boundary-admin --noCache
node --test test/BoundaryFixtures/admin.test.mjs
