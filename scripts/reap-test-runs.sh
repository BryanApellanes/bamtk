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
# under the root whose names look like run folders (<sha>, or <short sha>-<checkout id>: hex, scripts/test-run-dir.sh)
# are looked at; anything else, links and files are left alone. Exits 0 unless the arguments or the root are wrong.
#
# The root must be a folder named `runs`, and may not be a drive root or contain the home folder or this checkout: a
# mis-set BAM_TEST_RUNS_ROOT must never turn run-tests.sh into a recursive delete of unrelated folders.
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
checkout="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd -P)"
refuse() { echo "refusing to reap $real: $1" >&2; exit 2; }
case "$real" in
    /|/[A-Za-z]|/[A-Za-z]/|[A-Za-z]:|[A-Za-z]:/|/cygdrive|/cygdrive/*|/mnt|/mnt/[A-Za-z]|/mnt/[A-Za-z]/) refuse "a drive or system root" ;;
esac
[ "${real##*/}" = runs ] || refuse "not a folder named runs"
# inside <a> <b>: true when <b> is <a> or lies under it.
inside() { case "$2/" in "$1"/*) return 0 ;; *) return 1 ;; esac; }
inside "$real" "$home" && refuse "it contains the home folder $home"
inside "$real" "$checkout" && refuse "it contains this checkout $checkout"

verb="removed"; [ "$dry" -eq 1 ] && verb="would remove"
count=0
while IFS= read -r -d '' dir; do
    [ -L "$dir" ] && continue
    name="${dir##*/}"
    # Only run folders: <sha> (before bamtk#370) or <short sha>-<checkout id>.
    [[ "$name" =~ ^[0-9a-f]{7,40}(-[0-9a-f]{8})?$ ]] || continue
    why=""
    if [ -f "$dir/checkout" ] && [ ! -L "$dir/checkout" ]; then
        named="$(head -1 "$dir/checkout" | tr -d '\r')"
        if [ -n "$named" ] && [ ! -d "$named" ]; then why="checkout $named is gone"; fi
    elif [ -n "$(find "$dir" -maxdepth 0 -mtime +"$days" 2>/dev/null)" ]; then
        why="no checkout file and older than $days days"
    fi
    [ -n "$why" ] || continue
    [ "$dry" -eq 1 ] || rm -rf -- "$dir"
    echo "$verb $name ($why)"
    count=$((count + 1))
done < <(find "$real" -mindepth 1 -maxdepth 1 -type d -print0)
echo "$verb $count test run folder(s) under $real"
