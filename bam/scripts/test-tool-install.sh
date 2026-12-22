#!/bin/bash
# Packs the bam-toolkit .NET tool, installs it into an empty tool path, and runs one command from each capability
# group (bamtk#179). Fails when any step fails or an output is missing.
#
# The feed, the tool path and the files commands write are in a scratch directory. The build itself goes to the
# projects' own bin/ and obj/ folders, as every bamtk build does (bamtk#330).
#
# Usage: bash bam/scripts/test-tool-install.sh [--keep]
#   --keep  leave the scratch directory in place and print its path.
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
PROJECT="$SCRIPT_DIR/../bam.csproj"
KEEP=0
[ "${1:-}" = "--keep" ] && KEEP=1

WORK="$(mktemp -d)"
cleanup() {
    if [ "$KEEP" = 1 ]; then
        echo "kept: $WORK"
    else
        rm -r -- "$WORK"
    fi
}
trap cleanup EXIT

# dotnet on Git Bash is a Windows program; give it native paths.
native() {
    if command -v cygpath >/dev/null 2>&1; then cygpath -w "$1"; else printf '%s' "$1"; fi
}

FEED="$WORK/feed"
TOOLS="$WORK/tools"
RUN="$WORK/run"
mkdir -p "$FEED" "$TOOLS" "$RUN"

fail() {
    echo "FAIL: $*" >&2
    exit 1
}

echo "== build"
# bam.csproj sets GeneratePackageOnBuild, and with that set `dotnet pack` doesn't build: it packs whatever is already
# in obj/ and the submodules' output. Build first so the package holds this checkout's code, and a clean checkout
# (a CI runner) has something to pack.
dotnet build "$(native "$PROJECT")" -c Release --nologo -v quiet

echo "== pack"
dotnet pack "$(native "$PROJECT")" -c Release --no-build -o "$(native "$FEED")" --nologo -v quiet
PACKAGE="$(ls "$FEED" | grep -E '^bam-toolkit\.[0-9].*\.nupkg$' | head -1 || true)"
[ -n "$PACKAGE" ] || fail "no bam-toolkit package in $FEED: $(ls "$FEED")"
VERSION="${PACKAGE#bam-toolkit.}"
VERSION="${VERSION%.nupkg}"
echo "packed $PACKAGE"

echo "== install into an empty tool path"
# The feed is the only source, so nothing can come from nuget.org.
cat > "$WORK/nuget.config" <<CONFIG
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <packageSources>
    <clear />
    <add key="local" value="$(native "$FEED")" />
  </packageSources>
</configuration>
CONFIG
dotnet tool install bam-toolkit --version "$VERSION" --tool-path "$(native "$TOOLS")" --configfile "$(native "$WORK/nuget.config")"

BAM="$TOOLS/bam"
[ -f "$BAM" ] || [ -f "$BAM.exe" ] || fail "the tool path has no bam command: $(ls "$TOOLS")"

run_bam() {
    # Run from the scratch directory so a command that writes files writes them there.
    (cd "$RUN" && "$BAM" "$@" </dev/null)
}

echo "== bam --help lists every capability group"
HELP="$(run_bam --help)" || fail "bam --help exited non-zero"
for group in generate; do
    grep -q "^  $group" <<<"$HELP" || fail "bam --help doesn't list '$group'"$'\n'"$HELP"
done
grep -q "service-client-init" <<<"$HELP" || fail "bam --help doesn't list generate's commands"

echo "== bam generate service-client-init"
run_bam generate service-client-init >/dev/null || fail "bam generate service-client-init exited non-zero"
[ -s "$RUN/BamServiceClientGenerationConfig.yaml" ] || fail "service-client-init wrote no config"

echo "== an unknown command exits non-zero"
if run_bam no-such-command >/dev/null 2>&1; then
    fail "bam no-such-command exited 0"
fi

echo "PASS: bam-toolkit $VERSION installs from an empty tool path and runs"
