#!/usr/bin/env bash
# Stop hook: run the fast guard-rail suites (unit + architecture, no Docker) at the end of a turn,
# but only when .NET sources changed since the last green run.
#  - cd's to the project root, so a moved shell cwd cannot break it.
#  - skips docs-only, plan-only and frontend-only turns (hash of the .NET inputs vs the last green stamp).
#  - Release only: the same bin/obj as scripts/verify.sh and CI, so nothing compiles twice.
#  - exit 2 on a red run so Claude sees the failure; exit 0 when stop_hook_active is set, so it cannot loop.
set -uo pipefail

input="$(cat || true)"
if printf '%s' "$input" | grep -Eq '"stop_hook_active"[[:space:]]*:[[:space:]]*true'; then
  exit 0
fi

root="${CLAUDE_PROJECT_DIR:-$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)}"
cd "$root" || exit 0

sources=('*.cs' '*.csproj' '*.props' '*.slnx' 'global.json' 'nuget.config' '.editorconfig')

hash_cmd() { if command -v shasum >/dev/null 2>&1; then shasum -a 256; else sha256sum; fi; }

state="$(
  {
    git rev-parse HEAD 2>/dev/null
    git diff HEAD -- "${sources[@]}" 2>/dev/null
    git ls-files -o --exclude-standard -z -- "${sources[@]}" 2>/dev/null | xargs -0 cat 2>/dev/null
  } | hash_cmd | cut -d' ' -f1
)"

# Nothing changed in the .NET inputs compared with HEAD: nothing new to check.
if [ -z "$(git diff HEAD --name-only -- "${sources[@]}" 2>/dev/null)" ] \
   && [ -z "$(git ls-files -o --exclude-standard -- "${sources[@]}" 2>/dev/null)" ]; then
  exit 0
fi

key="$(printf '%s' "$root" | hash_cmd | cut -c1-12)"
stamp="${TMPDIR:-/tmp}/chatserver-stop-hook-$key.stamp"
if [ -f "$stamp" ] && [ "$(cat "$stamp")" = "$state" ]; then
  exit 0
fi

log="$(mktemp)"
trap 'rm -f "$log"' EXIT

for project in UnitTests ArchTests; do
  if ! dotnet test --project "tests/ChatServer.$project" --configuration Release --no-restore --verbosity quiet >"$log" 2>&1; then
    {
      echo "Stop hook: tests/ChatServer.$project failed (Release). Last lines:"
      tail -n 30 "$log"
    } >&2
    exit 2
  fi
done

printf '%s' "$state" >"$stamp"
exit 0
