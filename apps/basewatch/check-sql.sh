#!/bin/bash
# Validate Basewatch's hand-written SQL against the fresh schema.sql. Basewatch composes no
# module, and no migration file is committed for it, so schema.sql is the one schema to check.
# The shared checker lives in packages/hedge/tools.
set -e
cd "$(dirname "$0")"
exec python3 ../../packages/hedge/tools/check_sql.py
