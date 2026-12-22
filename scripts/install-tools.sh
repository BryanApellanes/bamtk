#!/bin/bash
# Publishes the command-line tools this checkout builds (bamdb, bamtest) into ~/.bam/tools/<tool>/, the one place
# meant to be put on PATH (bamtk#330).
#
# Builds no longer write to the shared ~/.bam/build, so a PATH entry pointing there goes stale for good: it keeps
# running whatever was built last, before the change. A copy under ~/.bam/tools changes only when you run this script,
# from the checkout you choose, and INSTALLED_FROM records which commits it came from.
#
# A checkout with uncommitted changes is refused, because the installed tool would match no commit. Pass --dirty to
# install anyway; INSTALLED_FROM then says so.
#
# Usage: bash scripts/install-tools.sh [--dirty] [tool ...]   (options anywhere)     (default: bamdb bamtest)
#        BAM_TOOLS_HOME overrides ~/.bam/tools.
# Then put ~/.bam/tools/bamdb and ~/.bam/tools/bamtest on PATH, in place of the ~/.bam/build/.../net10.0 entries.
set -euo pipefail

ALLOW_DIRTY=0
TOOLS=()
for ARG in "$@"; do
    case "$ARG" in
        --dirty) ALLOW_DIRTY=1 ;;
        -*) echo "unknown option: $ARG (known: --dirty)" >&2; exit 1 ;;
        *) TOOLS+=("$ARG") ;;
    esac
done

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
TOOLS_HOME="${BAM_TOOLS_HOME:-$HOME/.bam/tools}"
[ -n "$TOOLS_HOME" ] && [ "$TOOLS_HOME" != "/" ] || { echo "FAIL: BAM_TOOLS_HOME must name a folder" >&2; exit 1; }

# dotnet on Git Bash is a Windows program; give it native paths.
native() {
    if command -v cygpath >/dev/null 2>&1; then cygpath -w "$1"; else printf '%s' "$1"; fi
}

project_for() {
    case "$1" in
        bamdb) echo "$ROOT/submodules/bamdb/bamdb/bamdb.csproj" ;;
        bamtest) echo "$ROOT/submodules/bamtest/bamtest/bamtest.csproj" ;;
        *) echo "unknown tool: $1 (known: bamdb bamtest)" >&2; return 1 ;;
    esac
}

[ "${#TOOLS[@]}" -gt 0 ] || TOOLS=(bamdb bamtest)
for TOOL in "${TOOLS[@]}"; do project_for "$TOOL" > /dev/null; done

DIRTY=""
if [ -n "$(git -C "$ROOT" status --porcelain --ignore-submodules=none)" ]; then
    if [ "$ALLOW_DIRTY" = 1 ]; then
        DIRTY=" (with uncommitted changes)"
        echo "warning: $ROOT has uncommitted changes; INSTALLED_FROM will say so" >&2
    else
        git -C "$ROOT" status --short --ignore-submodules=none >&2
        echo "FAIL: $ROOT has uncommitted changes, so the tools would match no commit. Commit them, or pass --dirty." >&2
        exit 1
    fi
fi

mkdir -p "$TOOLS_HOME"
STAGE=""
DEST=""
OLD=""
# On any exit: drop an unfinished stage, and put the old copy back if the swap stopped half way.
cleanup() {
    [ -z "$STAGE" ] || rm -rf -- "$STAGE"
    if [ -n "$OLD" ]; then
        if [ ! -e "$DEST" ]; then mv -- "$OLD" "$DEST"; else rm -rf -- "$OLD"; fi
    fi
}
trap cleanup EXIT

COMMIT="$(git -C "$ROOT" rev-parse --short HEAD)"
for TOOL in "${TOOLS[@]}"; do
    PROJECT="$(project_for "$TOOL")"
    [ -f "$PROJECT" ] || { echo "FAIL: $PROJECT is missing; run git submodule update --init first" >&2; exit 1; }
    DEST="$TOOLS_HOME/$TOOL"
    # Only replace a folder this script installed: it holds INSTALLED_FROM. Anything else there is left alone.
    if [ -e "$DEST" ] && [ ! -f "$DEST/INSTALLED_FROM" ]; then
        echo "FAIL: $DEST exists but wasn't installed by this script (no INSTALLED_FROM); move it away first" >&2
        exit 1
    fi
    # Stage next to the destination so the swap is a rename on one file system.
    STAGE="$(mktemp -d "$TOOLS_HOME/.$TOOL.new.XXXXXX")"
    echo "== $TOOL: publishing $PROJECT"
    # No package: bamdb packs on build from a folder that -o moves, and a tool install needs no .nupkg.
    dotnet publish "$(native "$PROJECT")" -c Release -o "$(native "$STAGE")" -p:GeneratePackageOnBuild=false --nologo -v quiet
    [ -f "$STAGE/$TOOL" ] || [ -f "$STAGE/$TOOL.exe" ] || { echo "FAIL: no $TOOL executable in the publish output" >&2; exit 1; }
    SUB="$(git -C "$(dirname "$PROJECT")" rev-parse --short HEAD)"
    printf 'bamtk %s, %s %s%s, installed %s\n' "$COMMIT" "$TOOL" "$SUB" "$DIRTY" "$(date -u +%Y-%m-%dT%H:%M:%SZ)" > "$STAGE/INSTALLED_FROM"
    # Swap: move the old copy aside, move the new one in, then delete the old one. A failed publish never gets here,
    # so the working tool stays in place.
    if [ -e "$DEST" ]; then
        OLD="$TOOLS_HOME/.$TOOL.old.$$"
        mv -- "$DEST" "$OLD"
    fi
    mv -- "$STAGE" "$DEST"
    STAGE=""
    if [ -n "$OLD" ]; then rm -rf -- "$OLD"; OLD=""; fi
    echo "   installed $DEST ($(cat "$DEST/INSTALLED_FROM"))"
done
echo "Put each $TOOLS_HOME/<tool> folder on PATH in place of any ~/.bam/build/.../<tool>/net10.0 entry."
