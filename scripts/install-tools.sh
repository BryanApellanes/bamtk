#!/bin/bash
# Publishes the command-line tools this checkout builds (bamdb, bamtest) into ~/.bam/tools/<tool>/, the one place
# meant to be put on PATH (bamtk#330).
#
# Builds no longer write to the shared ~/.bam/build, so a PATH entry pointing there goes stale for good: it keeps
# running whatever was built last, before the change. A copy under ~/.bam/tools changes only when you run this script,
# from the checkout you choose, and the script prints which commit it came from.
#
# Usage: bash scripts/install-tools.sh [tool ...]     (default: bamdb bamtest)
# Then put ~/.bam/tools/bamdb and ~/.bam/tools/bamtest on PATH, in place of the ~/.bam/build/.../net10.0 entries.
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
TOOLS_HOME="${BAM_TOOLS_HOME:-$HOME/.bam/tools}"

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

TOOLS=("$@")
[ "${#TOOLS[@]}" -gt 0 ] || TOOLS=(bamdb bamtest)

COMMIT="$(git -C "$ROOT" rev-parse --short HEAD)"
for TOOL in "${TOOLS[@]}"; do
    PROJECT="$(project_for "$TOOL")"
    [ -f "$PROJECT" ] || { echo "FAIL: $PROJECT is missing; run git submodule update --init first" >&2; exit 1; }
    DEST="$TOOLS_HOME/$TOOL"
    STAGE="$(mktemp -d)"
    echo "== $TOOL: publishing $PROJECT"
    dotnet publish "$(native "$PROJECT")" -c Release -o "$(native "$STAGE")" --nologo -v quiet
    [ -f "$STAGE/$TOOL" ] || [ -f "$STAGE/$TOOL.exe" ] || { echo "FAIL: no $TOOL executable in the publish output" >&2; rm -rf -- "$STAGE"; exit 1; }
    # Replace the old copy only once the new one is complete, so a failed publish leaves the working tool in place.
    rm -rf -- "$DEST"
    mkdir -p "$TOOLS_HOME"
    mv -- "$STAGE" "$DEST"
    SUB="$(git -C "$(dirname "$PROJECT")" rev-parse --short HEAD)"
    printf 'bamtk %s, %s %s, installed %s\n' "$COMMIT" "$TOOL" "$SUB" "$(date -u +%Y-%m-%dT%H:%M:%SZ)" > "$DEST/INSTALLED_FROM"
    echo "   installed $DEST ($(cat "$DEST/INSTALLED_FROM"))"
done
echo "Put each $TOOLS_HOME/<tool> folder on PATH in place of any ~/.bam/build/.../<tool>/net10.0 entry."
