#!/bin/bash
# Validate the SQL Native Plants composes (the shared identity module's, with its grants and
# phone sessions) against the fresh schema.sql. Fresh only: the migrations here are the identity,
# contribution, field-note and phone-session ones, and none of them builds the five catalogue
# tables (plants and what hangs off them), so replaying them does not give schema.sql.
# The shared checker lives in packages/hedge/tools.
set -e
cd "$(dirname "$0")"
exec python3 ../../packages/hedge/tools/check_sql.py
