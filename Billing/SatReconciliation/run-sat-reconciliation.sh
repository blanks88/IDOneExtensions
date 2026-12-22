#!/bin/sh
set -eu
exec dotnet /app/SatReconciliation.dll "$@"
