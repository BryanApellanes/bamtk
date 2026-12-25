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
oci="${OCI:-podman}"
work="$tmp/test-work"
# clear_work: an earlier run can leave files owned by one of the account's subordinate uids (rootless podman maps
# the container's other users there), which plain rm can't delete; podman unshare can, without sudo (bamtk#477).
clear_work() { rm -rf "$work" 2>/dev/null || "$oci" unshare rm -rf "$work" >/dev/null 2>&1 || [ ! -e "$work" ]; }
if ! clear_work; then
    # Never let a leftover fail the run before the tests start: work in a fresh folder and say so.
    echo "::warning::couldn't clear $work; using a fresh work folder (remove the old one on the runner)"
    work="$(mktemp -d "$tmp/test-work.XXXXXX")"
fi
mkdir -p "$work/home" "$work/tmp"
skipped="$work/skipped.txt"
private="${BAMTK_PRIVATE_SUBMODULES-bambot,bam.openapi,bake,bamid}"
mapfile -t projects < <(grep -oE '"[^"]+\.csproj"' bamtk.sln | tr -d '"' | tr '\\' '/' | LC_ALL=C sort -u)
[ "${#projects[@]}" -gt 0 ] || { echo "no projects in bamtk.sln" >&2; exit 1; }
"${PYTHON:-python3}" -I .github/scripts/init_referenced_submodules.py --private "$private" --kept "$work/kept.txt" \
    --skipped "$skipped" "${projects[@]}"
echo "$(wc -l <"$work/kept.txt" | tr -d ' ') project(s) to build; $(wc -l <"$skipped" | tr -d ' ') left out"
# The private projects themselves, then each reference that pulled in a public project.
cut -f2 "$skipped" | sed 's#^references \(submodules/[^/]*\)/.*#references \1#' | LC_ALL=C sort | uniq -c
# The host keeps its own copy of the skip list; the container gets another one.
cp "$skipped" "$tmp/skipped.host.txt"
name="${BAMTK_TEST_CONTAINER:-bamtk-test-results-$$}"
cleanup() { "$oci" rm -f -i "$name" >/dev/null 2>&1 || true; }
trap cleanup EXIT INT TERM
cleanup
# The checkout is mounted read-only: the container builds a copy of it under /work, so nothing it does can change the
# scripts, .git or files the host uses afterwards. /work is the only place it writes, and the host reads back only
# the expected result files, as regular files (below). --timeout kills it if it runs past the job's budget.
code=0
"$oci" run --rm --name "$name" --init --timeout "${BAMTK_TEST_TIMEOUT:-4800}" \
    --memory "${BAMTK_TEST_MEMORY:-12g}" --pids-limit 8192 \
    -v "$PWD:/src:ro" -v "$work:/work" -w /work \
    -e HOME=/work/home -e TMPDIR=/work/tmp -e BAM_TEST_RUNS_ROOT=/work/runs \
    -e DOTNET_NOLOGO=1 -e DOTNET_CLI_TELEMETRY_OPTOUT=1 \
    -e GITHUB_SHA -e GITHUB_REPOSITORY -e GITHUB_RUN_ID -e GITHUB_SERVER_URL -e GITHUB_EVENT_NAME \
    "$image" bash /src/scripts/test-results/in-container.sh /work/skipped.txt /work/result >"$tmp/container.log" 2>&1 || code=$?
cleanup
# regular <path>: true for a regular file that isn't a link (the container could have left a link or a FIFO).
regular() { [ -f "$1" ] && [ ! -L "$1" ]; }
log="$tmp/container.log"
if regular "$work/console.log"; then head -c 209715200 "$work/console.log" >"$tmp/console.log"; log="$tmp/console.log"; fi
# Test output must not issue workflow commands (bamtk#241).
token="tail-$RANDOM$RANDOM$RANDOM"
# Show the failing tests and each project's result line; when there are none (the run stopped early), the log's tail.
echo "::stop-commands::$token"
results=$({ grep -E -A3 '^Testing .* failed $' "$log" | head -60; grep -E '^ +\[(PASS|FAIL)\] |^ +Total: |^ +Result: ' "$log"; } | awk '!seen[$0]++' || true)
if [ -n "$results" ]; then printf '%s\n' "$results"; else tail -40 "$log"; fi
echo "::$token::"
mkdir -p "$dest"
if [ -d "$work/result" ] && [ ! -L "$work/result" ] && regular "$work/result/summary.txt"; then
    for f in summary.txt console.log.gz coverage.cobertura.xml.gz coverage.md bam-test-run.json run.txt; do
        if regular "$work/result/$f"; then cp -- "$work/result/$f" "$dest/$f"
        elif [ -e "$work/result/$f" ] || [ -L "$work/result/$f" ]; then echo "::warning::left out $f: not a regular file"; fi
    done
    cp "$tmp/skipped.host.txt" "$dest/skipped.txt"
    # bamtest logs a failed record write without failing the run; say so here, since the folder is kept for good.
    [ -f "$dest/bam-test-run.json" ] || echo "::warning::the run left no bam-test-run.json; this folder has no test run record"
    echo "recorded $(head -1 "$dest/summary.txt") into $dest"
else
    # The container stopped before recording (no image, a tool install failed, killed) or left something other than a
    # regular summary.txt: record what it printed.
    [ "$code" != 0 ] || code=1
    bash "$here/record.sh" "$work/none" "$log" "$code" "$tmp/skipped.host.txt" "$dest"
fi
# Leave nothing behind for the next run, or for the runner's own cleanup of its temp folder.
clear_work || echo "::warning::couldn't clear $work after the run"
exit "$code"
