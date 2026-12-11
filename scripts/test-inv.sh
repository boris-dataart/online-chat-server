#!/usr/bin/env bash
# Run only the tests that name an invariant (test methods are named INV65_..., see CLAUDE.md "When changing behaviour").
#
#   scripts/test-inv.sh INV65 [INV66 ...]
#   scripts/test-inv.sh --no-integration INV65     skip the Docker-based project
#
# Assumes the solution is already built in Release (`dotnet build ChatServer.slnx --configuration Release`).
set -uo pipefail
cd "$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"

projects=(UnitTests ArchTests IntegrationTests)
ids=()
for arg in "$@"; do
  case "$arg" in
    --no-integration) projects=(UnitTests ArchTests) ;;
    INV[0-9]*) ids+=("$arg") ;;
    *) echo "usage: scripts/test-inv.sh [--no-integration] INV<nn> [INV<nn> ...]" >&2; exit 64 ;;
  esac
done
[ "${#ids[@]}" -gt 0 ] || { echo "usage: scripts/test-inv.sh [--no-integration] INV<nn> [INV<nn> ...]" >&2; exit 64; }

filters=()
for id in "${ids[@]}"; do
  filters+=(--filter-method "*${id}_*")   # the trailing underscore keeps INV6 from matching INV65_...
done

log="$(mktemp)"
trap 'rm -f "$log"' EXIT
ran=0
for project in "${projects[@]}"; do
  dotnet test --project "tests/ChatServer.$project" --configuration Release --no-build "${filters[@]}" >"$log" 2>&1
  code=$?
  case "$code" in
    0)  ran=1; echo "ok    $project: $(grep -E '^\s*total:' "$log" | tr -s ' ')" ;;
    8)  echo "none  $project: no test matched" ;;   # Microsoft.Testing.Platform: zero tests ran
    *)  echo "FAIL  $project (exit $code)"; tail -n 40 "$log"; exit 1 ;;
  esac
done
[ "$ran" -eq 1 ] || { echo "No test in any project is named for ${ids[*]}." >&2; exit 1; }
