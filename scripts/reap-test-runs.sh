#!/usr/bin/env bash
# Removes old test run folders under the runs root (bamtk#380). run-tests.sh writes one folder per checkout and commit
# (bamtk#370), and nothing else ever removes them. A folder is removed when:
#   - its `checkout` file names a path that no longer exists (the worktree or review checkout is gone), or
#   - it has no `checkout` file (made before bamtk#378) and is older than --days (default 14).
# A folder whose checkout still exists is never removed, however old.
#
# Usage: reap-test-runs.sh [--dry-run] [--days N] [--root DIR]
#   --root defaults to $BAM_TEST_RUNS_ROOT, then ~/.bam/test/runs (the root scripts/test-run-dir.sh uses).
# Prints one line per folder removed (or, with --dry-run, that would be removed) and a total. Only folders directly
# under the root are looked at; links and files are left alone. Exits 0 unless the arguments or the root are wrong.
set -euo pipefail

dry=0; days=14; root="${BAM_TEST_RUNS_ROOT:-$HOME/.bam/test/runs}"
while [ $# -gt 0 ]; do
    case "$1" in
        --dry-run) dry=1 ;;
        --days) days="${2:?--days needs a number}"; shift ;;
        --root) root="${2:?--root needs a folder}"; shift ;;
        *) echo "usage: reap-test-runs.sh [--dry-run] [--days N] [--root DIR]" >&2; exit 2 ;;
    esac
    shift
done
[[ "$days" =~ ^[0-9]+$ ]] || { echo "--days must be a whole number: $days" >&2; exit 2; }
[ -d "$root" ] || { echo "no runs folder at $root; nothing to reap"; exit 0; }
real="$(cd "$root" && pwd -P)"
home="$(cd "$HOME" && pwd -P)"
# Guard against a root that would take unrelated folders with it.
case "$real" in
    /|"$home"|/c|/c/|[A-Za-z]:|[A-Za-z]:/) echo "refusing to reap $real: not a runs folder" >&2; exit 2 ;;
esac

verb="removed"; [ "$dry" -eq 1 ] && verb="would remove"
count=0
while IFS= read -r -d '' dir; do
    [ -L "$dir" ] && continue
    name="${dir##*/}"
    why=""
    if [ -f "$dir/checkout" ] && [ ! -L "$dir/checkout" ]; then
        checkout="$(head -1 "$dir/checkout" | tr -d '\r')"
        if [ -n "$checkout" ] && [ ! -d "$checkout" ]; then why="checkout $checkout is gone"; fi
    elif [ -n "$(find "$dir" -maxdepth 0 -mtime +"$days" 2>/dev/null)" ]; then
        why="no checkout file and older than $days days"
    fi
    [ -n "$why" ] || continue
    [ "$dry" -eq 1 ] || rm -rf -- "$dir"
    echo "$verb $name ($why)"
    count=$((count + 1))
done < <(find "$real" -mindepth 1 -maxdepth 1 -type d -print0)
echo "$verb $count test run folder(s) under $real"
