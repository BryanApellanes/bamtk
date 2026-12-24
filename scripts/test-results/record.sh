#!/usr/bin/env bash
# Collects one test run into a result folder for the test-results repo (bamtk#306).
#   record.sh <run-dir> <console-log> <exit-code> <skipped-file> <dest>
# <dest> gets:
#   summary.txt         every "Test Summary" line from the log, then "exit <code>" and how many projects were left out
#   console.log.gz      the whole console output
#   coverage.cobertura.xml.gz, coverage.md   the run's merged Cobertura, bamtk.coverage.cobertura.xml (coverage.md
#                       needs reportgenerator on PATH). The per-project files beside it aren't kept. Without a merged
#                       file, the first *.cobertura.xml in byte order is kept instead, with a note on stderr.
#   skipped.txt         projects left out of the run and why (copied from <skipped-file>; empty means none)
#   bam-test-run.json   bamtest's bam-test-run/1 record (bamtest#10), when the run wrote one into <run-dir>. Its
#                       Coverage names are the run folder's: every project's <project>.coverage.cobertura.xml, then
#                       bamtk.coverage.cobertura.xml. Only that last, merged file is kept here, as coverage.cobertura.xml.gz.
#   run.txt             commit, framework repo, time, and the Actions run that made it
# Framework HTML is never written here (it isn't kept in git). Exits 0 whenever the folder was written, whatever the run's
# result; a failing run is still a result worth keeping.
set -euo pipefail
run_dir="${1:?usage: record.sh <run-dir> <console-log> <exit-code> <skipped-file> <dest>}"
log="${2:?}"; code="${3:?}"; skipped="${4:?}"; dest="${5:?}"
[[ "$code" =~ ^[0-9]+$ ]] || { echo "exit code must be a number: $code" >&2; exit 2; }
[ -f "$log" ] || { echo "no console log $log" >&2; exit 1; }
mkdir -p "$dest"
{
    grep -oE 'Test Summary: [0-9]+ passed, [0-9]+ failed, [0-9]+ skipped' "$log" || echo "no Test Summary line"
    echo "exit $code"
    echo "left out $(grep -c . "$skipped" || true) project(s); see skipped.txt"
} >"$dest/summary.txt"
gzip -9nc "$log" >"$dest/console.log.gz"
cp "$skipped" "$dest/skipped.txt"
# The run folder may not exist (the run never started); find then fails, which isn't an error here.
# The merged file by name: the per-project files are still beside it, and find's order isn't stable across systems.
cobertura=""
if [ -f "$run_dir/bamtk.coverage.cobertura.xml" ] && [ ! -L "$run_dir/bamtk.coverage.cobertura.xml" ]; then
    cobertura="$run_dir/bamtk.coverage.cobertura.xml"
else
    cobertura=$( (find "$run_dir" -maxdepth 1 -name '*.cobertura.xml' -type f 2>/dev/null || true) | LC_ALL=C sort | head -1)
    [ -z "$cobertura" ] || echo "no merged bamtk.coverage.cobertura.xml; keeping $(basename "$cobertura") as coverage.cobertura.xml.gz" >&2
fi
if [ -n "$cobertura" ]; then
    gzip -9nc "$cobertura" >"$dest/coverage.cobertura.xml.gz"
    if command -v reportgenerator >/dev/null 2>&1; then
        md=$(mktemp -d)
        if reportgenerator "-reports:$cobertura" "-targetdir:$md" -reporttypes:MarkdownSummaryGithub >/dev/null 2>&1 \
           && [ -f "$md/SummaryGithub.md" ]; then
            cp "$md/SummaryGithub.md" "$dest/coverage.md"
        else
            echo "reportgenerator wrote no Markdown summary" >&2
        fi
        rm -rf "$md"
    fi
fi
# bamtest writes the record only when BAMTK_TEST_RECORD is set and the run got that far; keep it when it's a regular file.
record="$run_dir/bam-test-run.json"
if [ -f "$record" ] && [ ! -L "$record" ]; then cp -- "$record" "$dest/bam-test-run.json"; fi
{
    echo "commit ${GITHUB_SHA:-$(git rev-parse HEAD 2>/dev/null || echo unknown)}"
    echo "repo ${GITHUB_REPOSITORY:-unknown}"
    echo "recorded $(date -u +%Y-%m-%dT%H:%M:%SZ)"
    [ -n "${GITHUB_RUN_ID:-}" ] && echo "run ${GITHUB_SERVER_URL:-https://github.com}/${GITHUB_REPOSITORY}/actions/runs/${GITHUB_RUN_ID}"
    echo "event ${GITHUB_EVENT_NAME:-local}"
} >"$dest/run.txt"
echo "recorded $(head -1 "$dest/summary.txt") into $dest"
