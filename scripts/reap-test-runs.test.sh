#!/usr/bin/env bash
# Tests scripts/reap-test-runs.sh (bamtk#380), in a throwaway runs folder. Every case points the script at a folder
# under a temp directory; none points it at a real system or home folder (the root guard is tested with a temp HOME).
# Usage: bash scripts/reap-test-runs.test.sh
set -uo pipefail
here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
subject="$here/reap-test-runs.sh"
tmp="$(mktemp -d)"; trap 'rm -rf "$tmp"' EXIT
pass=0; fail=0
check() { if [ "$2" -eq 0 ]; then pass=$((pass + 1)); echo "ok   $1"; else fail=$((fail + 1)); echo "FAIL $1"; fi; }
old() { touch -d '30 days ago' "$1"; }

setup() {
    rm -rf "$tmp/runs" "$tmp/live"; mkdir -p "$tmp/runs" "$tmp/live"
    live="$(cd "$tmp/live" && pwd -P)"
    mkdir "$tmp/runs/live-old"; echo "$live" >"$tmp/runs/live-old/checkout"; old "$tmp/runs/live-old"
    mkdir "$tmp/runs/gone-new"; echo "$tmp/no-such-checkout" >"$tmp/runs/gone-new/checkout"
    mkdir "$tmp/runs/legacy-old"; echo report >"$tmp/runs/legacy-old/index.html"; old "$tmp/runs/legacy-old"
    mkdir "$tmp/runs/legacy-new"
    echo not-a-folder >"$tmp/runs/a-file"; old "$tmp/runs/a-file"
    mkdir -p "$tmp/outside"; echo keep >"$tmp/outside/keep.txt"; old "$tmp/outside"
    ln -s "$tmp/outside" "$tmp/runs/a-link" 2>/dev/null
}

setup
out=$(bash "$subject" --dry-run --root "$tmp/runs" 2>&1); rc=$?
[ $rc -eq 0 ] && [ -d "$tmp/runs/gone-new" ] && [ -d "$tmp/runs/legacy-old" ] \
  && [[ "$out" == *"would remove gone-new (checkout $tmp/no-such-checkout is gone)"* ]] \
  && [[ "$out" == *"would remove legacy-old (no checkout file and older than 14 days)"* ]] \
  && [[ "$out" == *"would remove 2 test run folder(s)"* ]]
check "--dry-run reports the two it would remove and removes nothing" $?

out=$(bash "$subject" --root "$tmp/runs" 2>&1); rc=$?
[ $rc -eq 0 ] && [ ! -e "$tmp/runs/gone-new" ] && [ ! -e "$tmp/runs/legacy-old" ] && [[ "$out" == *"removed 2 test run folder(s)"* ]]
check "removes a folder whose checkout is gone, and an old folder with no checkout file" $?
[ -d "$tmp/runs/live-old" ]
check "keeps a folder whose checkout still exists, however old" $?
[ -d "$tmp/runs/legacy-new" ]
check "keeps a folder with no checkout file that is newer than --days" $?
[ -f "$tmp/runs/a-file" ] && [ -f "$tmp/outside/keep.txt" ]
check "leaves files alone, and never follows a link out of the root" $?

setup
bash "$subject" --days 60 --root "$tmp/runs" >/dev/null 2>&1 && [ -d "$tmp/runs/legacy-old" ] && [ ! -e "$tmp/runs/gone-new" ]
check "--days sets the age limit for folders with no checkout file" $?

setup
BAM_TEST_RUNS_ROOT="$tmp/runs" bash "$subject" >/dev/null 2>&1 && [ ! -e "$tmp/runs/gone-new" ]
check "BAM_TEST_RUNS_ROOT is the default root" $?

out=$(bash "$subject" --root "$tmp/missing" 2>&1); rc=$?
[ $rc -eq 0 ] && [[ "$out" == *"nothing to reap"* ]]
check "a missing runs folder is not an error" $?

# The guard, against a temp HOME holding one old folder: the script must refuse and leave it.
mkdir -p "$tmp/home/old-project"; old "$tmp/home/old-project"
HOME="$tmp/home" bash "$subject" --root "$tmp/home" >/dev/null 2>&1; rc=$?
[ $rc -eq 2 ] && [ -d "$tmp/home/old-project" ]
check "refuses the home folder as a root, and removes nothing there" $?

setup
bash "$subject" --days x --root "$tmp/runs" >/dev/null 2>&1; [ $? -eq 2 ] && [ -d "$tmp/runs/legacy-old" ]
check "refuses a --days that isn't a whole number" $?
bash "$subject" --bogus --root "$tmp/runs" >/dev/null 2>&1; [ $? -eq 2 ] && [ -d "$tmp/runs/legacy-old" ]
check "refuses an unknown argument" $?

echo "$pass passed, $fail failed"
[ "$fail" -eq 0 ]
