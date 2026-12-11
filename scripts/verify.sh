#!/usr/bin/env bash
# Run the CI `build-and-test` steps in CI order (Release, warnings are errors) and print one line per step.
# A failing step prints the tail of its output and stops the run.
#
#   scripts/verify.sh               build, unit, arch, integration, load-harness dry run
#   scripts/verify.sh --frontend    the same, then the `frontend` job (npm ci, lint, typecheck, test, build)
#   scripts/verify.sh --fast        build, unit, arch only (no Docker needed)
set -uo pipefail
cd "$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"

frontend=0
fast=0
for arg in "$@"; do
  case "$arg" in
    --frontend) frontend=1 ;;
    --fast) fast=1 ;;
    *) echo "usage: scripts/verify.sh [--fast] [--frontend]" >&2; exit 64 ;;
  esac
done

log="$(mktemp)"
trap 'rm -f "$log"' EXIT
total_start=$SECONDS

step() {
  local name="$1"; shift
  local start=$SECONDS
  if "$@" >"$log" 2>&1; then
    printf 'ok    %-22s %3ss\n' "$name" "$((SECONDS - start))"
  else
    printf 'FAIL  %-22s %3ss\n' "$name" "$((SECONDS - start))"
    tail -n 40 "$log"
    exit 1
  fi
}

dotnet_step() { step "$1" dotnet "${@:2}"; }

dotnet_step "build"       build ChatServer.slnx --configuration Release
dotnet_step "unit tests"  test --project tests/ChatServer.UnitTests --configuration Release --no-build
dotnet_step "arch tests"  test --project tests/ChatServer.ArchTests --configuration Release --no-build

if [ "$fast" -eq 0 ]; then
  if ! docker info >/dev/null 2>&1; then
    echo "FAIL  integration tests      Docker is not running (Testcontainers needs it); integration tests and load dry run NOT verified" >&2
    exit 1
  fi
  dotnet_step "integration tests" test --project tests/ChatServer.IntegrationTests --configuration Release --no-build
  dotnet_step "load dry run"      run --project tests/ChatServer.LoadTests --configuration Release --no-build -- --dry-run
fi

if [ "$frontend" -eq 1 ]; then
  fe() { step "frontend $1" bash -c "cd src/frontend && $2"; }
  fe "npm ci"     "npm ci --no-audit --no-fund"
  fe "lint"       "npm run lint"
  fe "typecheck"  "npm run typecheck"
  fe "tests"      "npm test"
  fe "build"      "npm run build"
fi

echo "all steps passed in $((SECONDS - total_start))s"
