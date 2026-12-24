#!/usr/bin/env bash
# Removes old test run folders under the runs root (bamtk#380). run-tests.sh writes one folder per checkout and commit
# (bamtk#370), and nothing else ever removes them. A folder is removed when:
#   - its `checkout` file names a path that no longer exists (the worktree or review checkout is gone), or
#   - it has no `checkout` file (made before bamtk#378) and is older than --days (default 14), or
#   - its checkout still exists but has more than --keep (default 3) run folders: the newest --keep are kept, by when
#     each run started (its `checkout` file's time), and the rest go (bamtk#437). The folder for the checkout's
#     current HEAD is always kept, so a long-lived checkout keeps at most --keep + 1.
#
# Usage: reap-test-runs.sh [--dry-run] [--days N] [--keep K] [--root DIR]
#   --root defaults to $BAM_TEST_RUNS_ROOT, then ~/.bam/test/runs (the root scripts/test-run-dir.sh uses).
# Prints one line per folder removed (or, with --dry-run, that would be removed) and a total. Only folders directly
# under the root whose names look like run folders (<sha>, or <short sha>-<checkout id>: hex, scripts/test-run-dir.sh)
# are looked at; anything else, links and files are left alone. Exits 0 unless the arguments or the root are wrong.
#
# The root must be a folder named `runs`, and may not be a drive root or contain the home folder or this checkout: a
# mis-set BAM_TEST_RUNS_ROOT must never turn run-tests.sh into a recursive delete of unrelated folders.
set -euo pipefail

dry=0; days=14; keep=3; root="${BAM_TEST_RUNS_ROOT:-$HOME/.bam/test/runs}"
while [ $# -gt 0 ]; do
    case "$1" in
        --dry-run) dry=1 ;;
        --days) days="${2:?--days needs a number}"; shift ;;
        --keep) keep="${2:?--keep needs a number}"; shift ;;
        --root) root="${2:?--root needs a folder}"; shift ;;
        *) echo "usage: reap-test-runs.sh [--dry-run] [--days N] [--keep K] [--root DIR]" >&2; exit 2 ;;
    esac
    shift
done
[[ "$days" =~ ^[0-9]+$ ]] || { echo "--days must be a whole number: $days" >&2; exit 2; }
[[ "$keep" =~ ^[1-9][0-9]*$ ]] || { echo "--keep must be a whole number of at least 1: $keep" >&2; exit 2; }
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
reap() { # dir, why
    [ "$dry" -eq 1 ] || rm -rf -- "$1"
    echo "$verb ${1##*/} ($2)"
    count=$((count + 1))
}
# "<checkout id>\t<run start, epoch seconds>\t<folder name>\t<checkout path>" for folders whose checkout exists. The
# record holds the folder's name (hex and one dash, never a tab or newline), never its path: the path to remove is
# rebuilt below from the guarded root, so a tab or newline in the root can't move the delete outside it.
live=()
while IFS= read -r -d '' dir; do
    [ -L "$dir" ] && continue
    name="${dir##*/}"
    # Only run folders: <sha> (before bamtk#370) or <short sha>-<checkout id>.
    [[ "$name" =~ ^[0-9a-f]{7,40}(-[0-9a-f]{8})?$ ]] || continue
    why=""
    if [ -f "$dir/checkout" ] && [ ! -L "$dir/checkout" ]; then
        named="$(head -1 "$dir/checkout" | tr -d '\r')"
        if [ -n "$named" ] && [ ! -d "$named" ]; then
            why="checkout $named is gone"
        elif [ -n "$named" ] && [[ "$name" == *-* ]]; then
            live+=("${name##*-}"$'\t'"$(date -r "$dir/checkout" +%s)"$'\t'"$name"$'\t'"$named")
        fi
    elif [ -n "$(find "$dir" -maxdepth 0 -mtime +"$days" 2>/dev/null)" ]; then
        why="no checkout file and older than $days days"
    fi
    [ -n "$why" ] || continue
    reap "$dir" "$why"
done < <(find "$real" -mindepth 1 -maxdepth 1 -type d -print0)

# A checkout that still exists keeps its newest --keep run folders, and always its current HEAD's (bamtk#437).
if [ "${#live[@]}" -gt 0 ]; then
    previous=""; seen=0; head=""
    while IFS=$'\t' read -r id _ name named; do
        [[ "$name" =~ ^[0-9a-f]{7,40}-[0-9a-f]{8}$ ]] || continue
        dir="$real/$name"
        if [ "$id" != "$previous" ]; then
            previous="$id"; seen=0
            # The full HEAD; empty (so nothing counts as current, and only --keep applies) if git can't read it.
            # Inherited GIT_DIR/GIT_WORK_TREE (a hook) would point git at the wrong repository. cd rather than git -C:
            # under Git Bash with MSYS_NO_PATHCONV=1, a /c/... path handed to native git.exe isn't translated.
            head="$(cd -- "$named" 2>/dev/null && env -u GIT_DIR -u GIT_WORK_TREE -u GIT_INDEX_FILE git rev-parse HEAD 2>/dev/null || true)"
        fi
        seen=$((seen + 1))
        [ "$seen" -gt "$keep" ] || continue
        sha="${name%-*}"
        if [ -n "$head" ] && [[ "$head" == "$sha"* ]]; then continue; fi
        reap "$dir" "checkout $named has newer run folders; keeping $keep"
    done < <(printf '%s\n' "${live[@]}" | LC_ALL=C sort -t $'\t' -k1,1 -k2,2nr)
fi
echo "$verb $count test run folder(s) under $real"
