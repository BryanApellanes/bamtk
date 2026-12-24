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
    mkdir "$tmp/runs/aaaaaaa-11111111"; echo "$live" >"$tmp/runs/aaaaaaa-11111111/checkout"; old "$tmp/runs/aaaaaaa-11111111"
    mkdir "$tmp/runs/bbbbbbb-22222222"; echo "$tmp/no-such-checkout" >"$tmp/runs/bbbbbbb-22222222/checkout"
    mkdir "$tmp/runs/cccccccc"; echo report >"$tmp/runs/cccccccc/index.html"; old "$tmp/runs/cccccccc"
    mkdir "$tmp/runs/ddddddd"
    echo not-a-folder >"$tmp/runs/a-file"; old "$tmp/runs/a-file"
    mkdir -p "$tmp/outside"; echo keep >"$tmp/outside/keep.txt"; old "$tmp/outside"
    ln -s "$tmp/outside" "$tmp/runs/a-link" 2>/dev/null
    mkdir "$tmp/runs/not-a-run"; echo keep >"$tmp/runs/not-a-run/keep.txt"; old "$tmp/runs/not-a-run"
}

setup
out=$(bash "$subject" --dry-run --root "$tmp/runs" 2>&1); rc=$?
[ $rc -eq 0 ] && [ -d "$tmp/runs/bbbbbbb-22222222" ] && [ -d "$tmp/runs/cccccccc" ] \
  && [[ "$out" == *"would remove bbbbbbb-22222222 (checkout $tmp/no-such-checkout is gone)"* ]] \
  && [[ "$out" == *"would remove cccccccc (no checkout file and older than 14 days)"* ]] \
  && [[ "$out" == *"would remove 2 test run folder(s)"* ]]
check "--dry-run reports the two it would remove and removes nothing" $?

out=$(bash "$subject" --root "$tmp/runs" 2>&1); rc=$?
[ $rc -eq 0 ] && [ ! -e "$tmp/runs/bbbbbbb-22222222" ] && [ ! -e "$tmp/runs/cccccccc" ] && [[ "$out" == *"removed 2 test run folder(s)"* ]]
check "removes a folder whose checkout is gone, and an old folder with no checkout file" $?
[ -d "$tmp/runs/aaaaaaa-11111111" ]
check "keeps a folder whose checkout still exists, however old" $?
[ -d "$tmp/runs/ddddddd" ]
check "keeps a folder with no checkout file that is newer than --days" $?
[ -f "$tmp/runs/a-file" ] && [ -f "$tmp/outside/keep.txt" ]
check "leaves files alone, and never follows a link out of the root" $?
[ -f "$tmp/runs/not-a-run/keep.txt" ]
check "keeps an old folder whose name isn't a run folder's" $?

setup
bash "$subject" --days 60 --root "$tmp/runs" >/dev/null 2>&1 && [ -d "$tmp/runs/cccccccc" ] && [ ! -e "$tmp/runs/bbbbbbb-22222222" ]
check "--days sets the age limit for folders with no checkout file" $?

setup
BAM_TEST_RUNS_ROOT="$tmp/runs" bash "$subject" >/dev/null 2>&1 && [ ! -e "$tmp/runs/bbbbbbb-22222222" ]
check "BAM_TEST_RUNS_ROOT is the default root" $?

out=$(bash "$subject" --root "$tmp/missing" 2>&1); rc=$?
[ $rc -eq 0 ] && [[ "$out" == *"nothing to reap"* ]]
check "a missing runs folder is not an error" $?

# The guards, against a temp HOME: each refused root holds an old run-shaped folder that must survive.
mkdir -p "$tmp/home/eeeeeee"; old "$tmp/home/eeeeeee"
HOME="$tmp/home" bash "$subject" --root "$tmp/home" >/dev/null 2>&1; rc=$?
[ $rc -eq 2 ] && [ -d "$tmp/home/eeeeeee" ]
check "refuses the home folder as a root, and removes nothing there" $?
mkdir -p "$tmp/home/.bam/fffffff"; old "$tmp/home/.bam/fffffff"
HOME="$tmp/home" bash "$subject" --root "$tmp/home/.bam" >/dev/null 2>&1; rc=$?
[ $rc -eq 2 ] && [ -d "$tmp/home/.bam/fffffff" ]
check "refuses a root not named runs (a mis-set ~/.bam), and removes nothing there" $?
mkdir -p "$tmp/up/runs/home" "$tmp/up/runs/1234567"; old "$tmp/up/runs/1234567"
out=$(HOME="$tmp/up/runs/home" bash "$subject" --root "$tmp/up/runs" 2>&1); rc=$?
[ $rc -eq 2 ] && [ -d "$tmp/up/runs/1234567" ] && [[ "$out" == *"contains the home folder"* ]]
check "refuses a runs folder that contains the home folder" $?

setup
bash "$subject" --days x --root "$tmp/runs" >/dev/null 2>&1; [ $? -eq 2 ] && [ -d "$tmp/runs/cccccccc" ]
check "refuses a --days that isn't a whole number" $?
bash "$subject" --bogus --root "$tmp/runs" >/dev/null 2>&1; [ $? -eq 2 ] && [ -d "$tmp/runs/cccccccc" ]
check "refuses an unknown argument" $?

echo "$pass passed, $fail failed"
[ "$fail" -eq 0 ]
