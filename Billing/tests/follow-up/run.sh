#!/usr/bin/env bash
# Usage: run.sh /path/to/IDOneApi local_database_with_migrated_schema
set -euo pipefail
if [[ $# != 2 ]]; then echo "Usage: $0 IDOneApi LOCAL_SCHEMA_DATABASE" >&2; exit 2; fi
api=$(cd "$1" && pwd)
fixtures=$(cd "$(dirname "$0")" && pwd)
# Clone schema only and keep both processes away from production data and queues.
export PGHOST=localhost PGPORT="${PGPORT:-5432}"
db="idone_followup_$$_test"
createdb -- "$db"
trap 'dropdb -- "$db"' EXIT
pg_dump --schema-only --no-owner --no-acl --dbname="$2" | psql -Xq -v ON_ERROR_STOP=1 --dbname="$db"
export RAILS_ENV=test DATABASE_URL="postgresql://localhost:$PGPORT/$db" PGDATABASE="$db"
export PGUSER="$(psql -XAt -c 'select current_user')"
cd "$api"
bundle exec rails runner "$fixtures/verify.rb"
