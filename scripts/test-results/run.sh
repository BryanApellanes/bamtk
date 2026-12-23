#!/usr/bin/env bash
# One bamtk test run for the test-results repo (bamtk#306). Run from the bamtk checkout root, with no submodules
# initialized:
#   run.sh <dest>
# On the host it initializes the submodules the solution's projects reach (git over https, no credential; no project
# code runs), leaving out every project that is in, or references, a private submodule. The build and the tests then
# run in a container (in-container.sh) that sees only this checkout and a scratch folder: not the account's home, its
# ssh keys or the other runners on it. The result folder is copied to <dest>.
# Exits with the test run's exit code, after <dest> is written, so failing tests show red and are still recorded.
#   OCI                  container engine (default podman)
#   BAMTK_TEST_IMAGE     .NET SDK image, pinned by digest (default below)
#   BAMTK_TEST_MEMORY    container memory limit (default 12g)
#   BAMTK_PRIVATE_SUBMODULES  comma-separated (default bambot,bam.openapi,bake,bamid)
set -euo pipefail
# The account's own git config (url rewrites, credential helpers) must not steer these fetches.
export GIT_CONFIG_NOSYSTEM=1 GIT_CONFIG_GLOBAL=/dev/null
dest="${1:?usage: run.sh <dest>}"
here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
[ -f bamtk.sln ] && [ -f .gitmodules ] || { echo "run this from the bamtk checkout root" >&2; exit 2; }
image="${BAMTK_TEST_IMAGE:-mcr.microsoft.com/dotnet/sdk:10.0@sha256:75e4e163eab3277548a21815b44d3ac4aef3ecfd86150ab7543ba9074555dc2e}"
tmp="${RUNNER_TEMP:-$(mktemp -d)}"
work="$tmp/test-work"
rm -rf "$work"; mkdir -p "$work/home" "$work/tmp"
skipped="$work/skipped.txt"
private="${BAMTK_PRIVATE_SUBMODULES-bambot,bam.openapi,bake,bamid}"
mapfile -t projects < <(grep -oE '"[^"]+\.csproj"' bamtk.sln | tr -d '"' | tr '\\' '/' | LC_ALL=C sort -u)
[ "${#projects[@]}" -gt 0 ] || { echo "no projects in bamtk.sln" >&2; exit 1; }
"${PYTHON:-python3}" -I .github/scripts/init_referenced_submodules.py --private "$private" --kept "$work/kept.txt" \
    --skipped "$skipped" "${projects[@]}"
echo "$(wc -l <"$work/kept.txt" | tr -d ' ') project(s) to build; $(wc -l <"$skipped" | tr -d ' ') left out"
# The private projects themselves, then each reference that pulled in a public project.
cut -f2 "$skipped" | sed 's#^references \(submodules/[^/]*\)/.*#references \1#' | LC_ALL=C sort | uniq -c
code=0
"${OCI:-podman}" run --rm --memory "${BAMTK_TEST_MEMORY:-12g}" --pids-limit 8192 \
    -v "$PWD:/src" -v "$work:/work" -w /src \
    -e HOME=/work/home -e TMPDIR=/work/tmp -e BAM_TEST_RUNS_ROOT=/work/runs \
    -e DOTNET_NOLOGO=1 -e DOTNET_CLI_TELEMETRY_OPTOUT=1 \
    -e GITHUB_SHA -e GITHUB_REPOSITORY -e GITHUB_RUN_ID -e GITHUB_SERVER_URL -e GITHUB_EVENT_NAME \
    "$image" bash scripts/test-results/in-container.sh /work/skipped.txt /work/result >"$work/container.log" 2>&1 || code=$?
log="$work/console.log"; [ -f "$log" ] || log="$work/container.log"
# Test output must not issue workflow commands (bamtk#241).
token="tail-$RANDOM$RANDOM$RANDOM"
# Show the failing tests and each project's result line; when there are none (the run stopped early), the log's tail.
echo "::stop-commands::$token"
results=$({ grep -E -A3 '^Testing .* failed $' "$log" | head -60; grep -E '^ +\[(PASS|FAIL)\] |^ +Total: |^ +Result: ' "$log"; } | awk '!seen[$0]++' || true)
if [ -n "$results" ]; then printf '%s\n' "$results"; else tail -40 "$log"; fi
echo "::$token::"
mkdir -p "$dest"
if [ -f "$work/result/summary.txt" ]; then
    cp -R "$work/result"/. "$dest"/
    echo "recorded $(head -1 "$dest/summary.txt") into $dest"
else
    # The container stopped before recording (no image, a tool install failed): record what it printed.
    [ "$code" != 0 ] || code=1
    bash "$here/record.sh" "$work/none" "$work/container.log" "$code" "$skipped" "$dest"
fi
exit "$code"
