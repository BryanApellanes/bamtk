#!/usr/bin/env bash
# Tests scripts/test-run-dir.sh (bamtk#370). Each case builds throwaway git checkouts in a temp folder.
# Usage: bash scripts/test-run-dir.test.sh
set -uo pipefail

here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
subject="$here/test-run-dir.sh"
tmp="$(mktemp -d)"
trap 'rm -rf "$tmp"' EXIT
export BAM_TEST_RUNS_ROOT="$tmp/runs"
pass=0; fail=0

check() { # name, condition result (0 = pass)
    if [ "$2" -eq 0 ]; then pass=$((pass + 1)); echo "ok   $1"; else fail=$((fail + 1)); echo "FAIL $1"; fi
}

new_checkout() { # dir
    git init -q "$1"
    git -C "$1" -c user.name=t -c user.email=t@example.invalid commit -q --allow-empty -m init
}

new_checkout "$tmp/a"
git clone -q "$tmp/a" "$tmp/b"   # same commit, different checkout

a1="$(bash "$subject" "$tmp/a")"
a2="$(bash "$subject" "$tmp/a")"
b="$(bash "$subject" "$tmp/b")"
sha="$(git -C "$tmp/a" rev-parse --short HEAD)"

[ "$a1" = "$a2" ]; check "the same checkout always gets the same folder" $?
[ "$a1" != "$b" ]; check "two checkouts at the same commit get different folders" $?
case "$a1" in "$tmp/runs/$sha-"*) r=0 ;; *) r=1 ;; esac; check "the folder sits under the root and starts with the short sha" $r
case "$(basename "$a1")" in "$sha"-[0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f]) r=0 ;; *) r=1 ;; esac
check "the checkout id is 8 hex digits" $r

# A relative path and a path through a symlink name the same checkout as its physical path.
rel="$(cd "$tmp" && bash "$subject" a)"
[ "$rel" = "$a1" ]; check "a relative path gives the same folder" $?
if ln -s "$tmp/a" "$tmp/link-to-a" 2>/dev/null && [ -L "$tmp/link-to-a" ]; then
    [ "$(bash "$subject" "$tmp/link-to-a")" = "$a1" ]; check "a symlinked path gives the same folder" $?
else
    echo "skip a symlinked path gives the same folder (no symlinks here)"
fi

# A new commit in the same checkout gets a new folder; the checkout id stays.
git -C "$tmp/a" -c user.name=t -c user.email=t@example.invalid commit -q --allow-empty -m next
a3="$(bash "$subject" "$tmp/a")"
[ "$a3" != "$a1" ] && [ "${a3##*-}" = "${a1##*-}" ]; check "a new commit changes the sha part only" $?

# Without the override the root is ~/.bam/test/runs.
d="$(env -u BAM_TEST_RUNS_ROOT HOME="$tmp/home" bash "$subject" "$tmp/b")"
case "$d" in "$tmp/home/.bam/test/runs/"*) r=0 ;; *) r=1 ;; esac; check "the default root is ~/.bam/test/runs" $r

# Not a git checkout: the script fails rather than printing a folder.
mkdir -p "$tmp/plain"
out="$(bash "$subject" "$tmp/plain" 2>/dev/null)"; r=$?
[ $r -ne 0 ] && [ -z "$out" ]; check "a folder that isn't a checkout fails with no output" $?

echo "$pass passed, $fail failed"
[ "$fail" -eq 0 ]
