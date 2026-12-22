#!/bin/sh
set -eu
umask 077

if [ "$#" -ne 2 ]; then
    echo "Uso: run-fiscal-inventory.sh CORTE-2026 DIRECTORIO" >&2
    exit 2
fi
cutoff=$1
case "$cutoff" in
    2026-0[1-9]-[0-3][0-9]|2026-1[0-2]-[0-3][0-9]) ;;
    *) echo "Indique un corte explícito de 2026 en formato AAAA-MM-DD." >&2; exit 2 ;;
esac

mkdir -p -- "$2"
output_dir=$(CDPATH='' cd -- "$2" && pwd -P)
script_dir=$(CDPATH='' cd -- "$(dirname -- "$0")" && pwd -P)
run_host() { dotnet "$script_dir/Billing.FiscalInventory.Host.dll" "$@"; }

sync_result=0
run_host sync "$cutoff" || sync_result=$?
case "$sync_result" in
    0) metadata_ready=true ;;
    1|3)
        # status enumera todos los lotes del corte aunque aún no tengan folio.
        state=$(run_host status "$cutoff") || exit "$?"
        month=${cutoff#2026-}
        month=${month%-*}
        metadata_ready=false
        if printf '%s\n' "$state" | awk -v month="$month" '
            $1 ~ /\/Metadata$/ { seen++; if ($2 == "Complete") complete++ }
            END { exit !(seen == 4 * month && complete == seen) }
        '; then
            metadata_ready=true
        fi
        ;;
    *) exit "$sync_result" ;;
esac

if [ "$metadata_ready" = true ]; then
    run_host report-metadata "$cutoff" "$output_dir/metadatos-$cutoff.csv"
fi
if [ "$sync_result" -ne 0 ]; then exit "$sync_result"; fi

# El host verifica cobertura antes de escribir y reemplaza los CSV y cada ZIP de forma atómica.
run_host packages "$cutoff" "$output_dir/paquetes-$cutoff"
run_host report "$cutoff" "$output_dir/conciliacion-$cutoff.csv"
