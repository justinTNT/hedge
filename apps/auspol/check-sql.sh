#!/bin/bash
# Validate auspol's hand-written SQL against BOTH the fresh schema.sql and the schema its
# migrations build, and assert the two agree (the live database is built by the migrations).
#
# auspol's Sql.fs computes its statements (shared fragments joined, a list of statements), so
# it is evaluated rather than read as text: --evaluate. The two functions that build an INSERT
# from a table, its columns and a row count are not prepared; the result line names them.
# The shared checker lives in packages/hedge/tools.
set -e
cd "$(dirname "$0")"
exec python3 ../../packages/hedge/tools/check_sql.py --migrations 'migrations/*.sql' --evaluate
