#!/usr/bin/env bash
# One bamtk test run for the test-results repo (bamtk#306). Run from the bamtk checkout root, with no submodules
# initialized:
#   run.sh <dest>
# It initializes the submodules the solution's projects reach (over https, no credential), runs run-tests.sh on a copy
# of bamtk.sln without the projects that are in, or reference, a private submodule, and writes the result folder to <dest> (record.sh).
# Exits with the test run's exit code, after the folder is written, so the job shows red when tests fail and the
# result is still recorded.
set -euo pipefail
dest="${1:?usage: run.sh <dest>}"
here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
[ -f bamtk.sln ] && [ -f .gitmodules ] || { echo "run this from the bamtk checkout root" >&2; exit 2; }
tmp="${RUNNER_TEMP:-$(mktemp -d)}"
skipped="$tmp/skipped.txt"
# The private submodules: a job with no GitHub credential can't fetch them. Every project in one, or reaching one through
# its references, is left out and listed in skipped.txt.
private="${BAMTK_PRIVATE_SUBMODULES-bambot,bam.openapi,bake,bamid}"
mapfile -t projects < <(grep -oE '"[^"]+\.csproj"' bamtk.sln | tr -d '"' | tr '\\' '/' | LC_ALL=C sort -u)
[ "${#projects[@]}" -gt 0 ] || { echo "no projects in bamtk.sln" >&2; exit 1; }
"${PYTHON:-python3}" -I .github/scripts/init_referenced_submodules.py --private "$private" --kept "$tmp/kept.txt" --skipped "$skipped" \
    "${projects[@]}"
echo "$(wc -l <"$tmp/kept.txt" | tr -d ' ') project(s) to build; $(wc -l <"$skipped" | tr -d ' ') left out"
# The private projects themselves, then each reference that pulled in a public project.
cut -f2 "$skipped" | sed 's#^references \(submodules/[^/]*\)/.*#references \1#' | LC_ALL=C sort | uniq -c
cp bamtk.sln bamtk.public.sln
if [ -s "$skipped" ]; then
    mapfile -t drop < <(cut -f1 "$skipped")
    dotnet sln bamtk.public.sln remove "${drop[@]}" >/dev/null
fi
# Keep run folders in the job's temp folder, not the account's ~/.bam, which nothing would clean.
export BAM_TEST_RUNS_ROOT="$tmp/runs"
log="$tmp/console.log"
code=0
BAMTK_TEST_SOLUTION="$PWD/bamtk.public.sln" BAM_ARG_STYLE=Posix bash run-tests.sh >"$log" 2>&1 || code=$?
# Test output must not issue workflow commands (bamtk#241).
token="tail-$RANDOM$RANDOM$RANDOM"
echo "::stop-commands::$token"; tail -40 "$log"; echo "::$token::"
bash "$here/record.sh" "$(bash scripts/test-run-dir.sh .)" "$log" "$code" "$skipped" "$dest"
exit "$code"
