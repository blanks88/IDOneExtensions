#!/usr/bin/env bash
# Verify the three simulated SAT days using only the public reconciler contract.
set -euo pipefail
here=$(cd "$(dirname "$0")" && pwd)
export PGHOST=localhost PGPORT="${PGPORT:-5432}" PGDATABASE="idone_followup_$$_test"
export PGUSER="${PGUSER:-$(id -un)}"
createdb -- "$PGDATABASE"
trap 'dropdb -- "$PGDATABASE"' EXIT
psql -Xq -v ON_ERROR_STOP=1 -f "$here/reconciler-schema.sql"
psql -Xq -v ON_ERROR_STOP=1 <<'SQL'
INSERT INTO sales_invoices(id, company_id, folio, status, total, created_at, updated_at)
VALUES (1,1,101,1,25,'2026-01-05',now()), (2,1,102,1,25,'2026-01-05',now()),
       (3,1,103,1,25,'2026-01-05',now()), (4,2,901,1,25,'2026-01-05',now());
INSERT INTO fiscal_cfdis(id, company_id, stampable_type, stampable_id, uuid, re, rr, total, status, created_at, updated_at)
SELECT n, i.company_id, 'Sales::Invoice', i.id, '10000000-0000-0000-0000-' || lpad(n::text,12,'0'),
       'AAA010101AAA', 'BBB010101BBB', '25', 3, '2026-01-05', now()
FROM (VALUES (1,1),(2,1),(3,2),(4,3),(5,4)) AS stamps(n, invoice)
JOIN sales_invoices i ON i.id = stamps.invoice;
SQL

# Per UUID in the two branches, then the commercial status of invoice 101.
expected=(
  'Vigente/Solicitud rechazada,Vigente/En proceso,Cancelado/Cancelado con aceptación,Vigente/En proceso,Vigente/En proceso|0'
  'Cancelado/Cancelado con aceptación,Vigente/En proceso,Cancelado/Cancelado con aceptación,Vigente/En proceso,Vigente/En proceso|0'
  'Cancelado/Cancelado con aceptación,Cancelado/Cancelado con aceptación,Cancelado/Cancelado con aceptación,Vigente/En proceso,Vigente/En proceso|1'
)
for day in 1 2 3; do
  dotnet run --file "$here/SyncFixture.cs" -- "$day"
  actual=$(psql -XAt -v ON_ERROR_STOP=1 <<'SQL'
SELECT string_agg((sat_observation->>'state') || '/' || (sat_observation->>'request_status'), ',' ORDER BY id),
       (SELECT status FROM sales_invoices WHERE folio=101) FROM fiscal_cfdis;
SQL
)
  if [[ "$actual" != "${expected[day-1]}" ]]; then
    printf 'Day %s: unexpected persisted statuses: %s\n' "$day" "$actual" >&2
    exit 1
  fi
  echo "Verified database after simulated SAT day $day"
done
