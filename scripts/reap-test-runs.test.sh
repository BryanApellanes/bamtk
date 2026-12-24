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

# --keep (bamtk#437): a long-lived checkout with five run folders, its current HEAD's being the oldest.
rm -rf "$tmp/runs" "$tmp/repo"; mkdir -p "$tmp/runs"
git init -q "$tmp/repo" && git -C "$tmp/repo" -c user.name=t -c user.email=t@example.invalid commit -q --allow-empty -m init
repo="$(cd "$tmp/repo" && pwd -P)"; headsha="$(git -C "$repo" rev-parse --short=7 HEAD)"
n=0
for sha in "$headsha" 1111111 2222222 3333333 4444444; do
    n=$((n + 1)); d="$tmp/runs/$sha-abcdef01"; mkdir "$d"; echo "$repo" >"$d/checkout"; touch -d "$((10 - n)) days ago" "$d/checkout"
done
for sha in 5555555 6666666; do d="$tmp/runs/$sha-12345678"; mkdir "$d"; echo "$repo" >"$d/checkout"; done
out=$(bash "$subject" --root "$tmp/runs" 2>&1); rc=$?
[ $rc -eq 0 ] && [ -d "$tmp/runs/$headsha-abcdef01" ] && [ ! -e "$tmp/runs/1111111-abcdef01" ] \
  && [ -d "$tmp/runs/2222222-abcdef01" ] && [ -d "$tmp/runs/3333333-abcdef01" ] && [ -d "$tmp/runs/4444444-abcdef01" ] \
  && [[ "$out" == *"removed 1111111-abcdef01 (checkout $repo has newer run folders; keeping 3)"* ]]
check "keeps a live checkout's newest 3 run folders and its current HEAD's, and removes the rest" $?
[ -d "$tmp/runs/5555555-12345678" ] && [ -d "$tmp/runs/6666666-12345678" ]
check "counts each checkout id on its own" $?
bash "$subject" --keep 1 --dry-run --root "$tmp/runs" >"$tmp/keep1" 2>&1 && [ -d "$tmp/runs/2222222-abcdef01" ] \
  && grep -q 'would remove 2222222-abcdef01' "$tmp/keep1" && grep -q 'would remove 3333333-abcdef01' "$tmp/keep1" \
  && ! grep -q "would remove $headsha-abcdef01" "$tmp/keep1" && ! grep -q 'would remove 4444444-abcdef01' "$tmp/keep1"
check "--keep 1 keeps only the newest and the current HEAD's" $?
bash "$subject" --keep 0 --root "$tmp/runs" >/dev/null 2>&1; [ $? -eq 2 ]
check "refuses --keep 0" $?

# A tab in the root's path must not move a delete outside it: the path is rebuilt from the root, not parsed back.
tabbed="$tmp/x"$'\t'"y"
if mkdir -p "$tabbed/runs" "$tmp/x" 2>/dev/null; then
    echo keep >"$tmp/x/sibling.txt"
    for sha in 7777777 8888888 9999999 aaaaaab bbbbbbc; do
        d="$tabbed/runs/$sha-fedcba98"; mkdir "$d"; echo "$repo" >"$d/checkout"
    done
    touch -d '5 days ago' "$tabbed/runs/7777777-fedcba98/checkout"
    out=$(bash "$subject" --root "$tabbed/runs" 2>&1); rc=$?
    [ $rc -eq 0 ] && [ -f "$tmp/x/sibling.txt" ] && [ ! -e "$tabbed/runs/7777777-fedcba98" ] && [ -d "$tabbed/runs/8888888-fedcba98" ]
    check "a tab in the root's path removes only the right run folder and nothing beside the root" $?
else
    echo "skip a tab in the root's path (this file system refuses tabs in names)"
fi

# Inherited GIT_DIR (as in a hook) must not change which HEAD is read.
GIT_DIR="$tmp/no-such-git-dir" bash "$subject" --keep 1 --dry-run --root "$tmp/runs" >"$tmp/gitdir" 2>&1 \
  && ! grep -q "would remove $headsha-abcdef01" "$tmp/gitdir"
check "an inherited GIT_DIR doesn't hide the checkout's current HEAD" $?

# Git Bash with MSYS_NO_PATHCONV=1 exported must still find the checkout's current HEAD.
MSYS_NO_PATHCONV=1 bash "$subject" --keep 1 --dry-run --root "$tmp/runs" >"$tmp/nopathconv" 2>&1 \
  && ! grep -q "would remove $headsha-abcdef01" "$tmp/nopathconv"
check "MSYS_NO_PATHCONV=1 doesn't hide the checkout's current HEAD" $?

setup
bash "$subject" --days x --root "$tmp/runs" >/dev/null 2>&1; [ $? -eq 2 ] && [ -d "$tmp/runs/cccccccc" ]
check "refuses a --days that isn't a whole number" $?
bash "$subject" --bogus --root "$tmp/runs" >/dev/null 2>&1; [ $? -eq 2 ] && [ -d "$tmp/runs/cccccccc" ]
check "refuses an unknown argument" $?

echo "$pass passed, $fail failed"
[ "$fail" -eq 0 ]
