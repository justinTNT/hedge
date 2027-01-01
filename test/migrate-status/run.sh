#!/usr/bin/env bash
# The migrate command's exit status: it fails when the apply fails or no database is named, and
# it shows what wrangler wrote to stderr. (It used to ignore the child's exit code, never read
# its stderr, print "Migration applied locally." regardless and exit 0.)
#
#   test/migrate-status/run.sh <app directory>     # an app that has been generated; left as found
#
# wrangler is replaced by test/migrate-status/bin/npx, so nothing touches a real database.
set -uo pipefail
here=$(cd "$(dirname "$0")" && pwd)
cd "$1"
[ -n "$(ls -A migrations 2>/dev/null)" ] && { echo "!!! FAIL: $1 already has migrations; this check wants a fresh app"; exit 1; }
out=$(mktemp)
trap 'rm -f migrations/* "$out"; [ -f wrangler.toml.keep ] && mv wrangler.toml.keep wrangler.toml' EXIT
migrate() { PATH="$here/bin:$PATH" dotnet run --no-build --project src/Gen/Gen.fsproj -- migrate >"$out" 2>&1; }
fail() { echo "!!! FAIL: migrate $1"; cat "$out"; exit 1; }

migrate; code=$?
[ "$code" -ne 0 ] || fail "exited 0 when the apply failed"
grep -q "the reason it failed" "$out" || fail "hid what wrangler wrote to stderr"
grep -q "NOT applied" "$out" || fail "did not say the migration was not applied"
grep -q "Migration applied locally" "$out" && fail "claimed a failed apply was applied"
rm -f migrations/*

FAKE_APPLY=ok migrate; code=$?
[ "$code" -eq 0 ] || fail "exited $code when the apply succeeded"
grep -q "Migration applied locally" "$out" || fail "did not report a successful apply"
rm -f migrations/*

mv wrangler.toml wrangler.toml.keep && grep -v "database_name" wrangler.toml.keep > wrangler.toml
migrate; code=$?
[ "$code" -ne 0 ] || fail "exited 0 with no database named"
echo "--- migrate status OK (a failed apply and a missing database both fail, with the reason shown) ---"
