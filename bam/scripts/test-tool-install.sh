#!/bin/bash
# Packs the bam-toolkit .NET tool, installs it into an empty tool path, and runs one command from each capability
# group (bamtk#179). Fails when any step fails or an output is missing.
#
# The feed, the tool path and the files commands write are in a scratch directory. The build itself goes to the
# projects' own bin/ and obj/ folders, as every bamtk build does (bamtk#330).
#
# The build sets ContinuousIntegrationBuild, so the package's assemblies and .pdb files hold no build-machine paths
# (bamtk#274): this is the package nuget-publish.yml publishes.
#
# Usage: bash bam/scripts/test-tool-install.sh [--keep] [--package-out <dir>]
#   --keep               leave the scratch directory in place and print its path.
#   --package-out <dir>  once every check passes, copy the package that was installed (and its .snupkg) into <dir>,
#                        which must be empty or not exist yet. nuget-publish.yml publishes exactly these files.
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
PROJECT="$SCRIPT_DIR/../bam.csproj"
KEEP=0
PACKAGE_OUT=""
while [ $# -gt 0 ]; do
    case "$1" in
        --keep) KEEP=1 ;;
        --package-out)
            [ $# -ge 2 ] || { echo "--package-out needs a directory" >&2; exit 2; }
            PACKAGE_OUT="$2"
            shift
            ;;
        *) echo "unknown argument: $1" >&2; exit 2 ;;
    esac
    shift
done
if [ -n "$PACKAGE_OUT" ] && [ -e "$PACKAGE_OUT" ] && [ -n "$(ls -A "$PACKAGE_OUT")" ]; then
    echo "--package-out $PACKAGE_OUT isn't empty" >&2
    exit 2
fi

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
# `dotnet pack --no-build` packs whatever is already in obj/ and the submodules' output (bam.csproj doesn't pack on
# build). Build first so the package holds this checkout's code, and a clean checkout
# (a CI runner) has something to pack. ContinuousIntegrationBuild is a global property, so it reaches every referenced
# project too.
dotnet build "$(native "$PROJECT")" -c Release -p:ContinuousIntegrationBuild=true --nologo -v quiet

echo "== pack"
dotnet pack "$(native "$PROJECT")" -c Release --no-build -o "$(native "$FEED")" --nologo -v quiet
PACKAGE="$(ls "$FEED" | grep -E '^bam-toolkit\.[0-9].*\.nupkg$' | head -1 || true)"
[ -n "$PACKAGE" ] || fail "no bam-toolkit package in $FEED: $(ls "$FEED")"
VERSION="${PACKAGE#bam-toolkit.}"
VERSION="${VERSION%.nupkg}"
echo "packed $PACKAGE"

echo "== the package holds no build-machine paths"
# Each assembly names its .pdb; without ContinuousIntegrationBuild that name is the absolute path under the checkout.
# Portable .pdb files store source paths as separate components, so this grep finds a leak through the .dll files;
# that's enough to catch a build without ContinuousIntegrationBuild.
ROOT="$(cd "$SCRIPT_DIR/../.." && pwd)"
UNPACKED="$WORK/unpacked"
mkdir -p "$UNPACKED"
if [ -x /c/Windows/System32/tar.exe ]; then
    /c/Windows/System32/tar.exe -xf "$(native "$FEED/$PACKAGE")" -C "$(native "$UNPACKED")"
else
    unzip -q "$FEED/$PACKAGE" -d "$UNPACKED"
fi
for form in "$ROOT" "$(native "$ROOT")" "$(native "$ROOT" | tr '\\' /)"; do
    LEAKS="$(grep -r -l -a -F -- "$form" "$UNPACKED" || true)"
    [ -z "$LEAKS" ] || fail "the package holds the checkout path $form in:"$'\n'"$LEAKS"
done

echo "== THIRD-PARTY-NOTICES.txt covers every third-party file in the package"
# Fails when a packed third-party file has no entry, or bam/THIRD-PARTY-NOTICES.txt is stale (bamtk#573).
[ -f "$UNPACKED/LICENSE" ] || fail "the package has no LICENSE at its root"
PYTHON=""
# Windows has a python3 that only opens the Store; take the first one that runs.
for candidate in python3 python; do
    if "$candidate" -I -c "" >/dev/null 2>&1; then PYTHON="$candidate"; break; fi
done
[ -n "$PYTHON" ] || fail "no python3 to check THIRD-PARTY-NOTICES.txt"
"$PYTHON" -I -B "$SCRIPT_DIR/third_party_notices.py" check --package "$FEED/$PACKAGE" \
    || fail "THIRD-PARTY-NOTICES.txt doesn't match the package (see above)"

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

if [ -n "$PACKAGE_OUT" ]; then
    SYMBOLS="bam-toolkit.$VERSION.snupkg"
    [ -f "$FEED/$SYMBOLS" ] || fail "no $SYMBOLS beside $PACKAGE in $FEED: $(ls "$FEED")"
    mkdir -p "$PACKAGE_OUT"
    cp "$FEED/$PACKAGE" "$FEED/$SYMBOLS" "$PACKAGE_OUT/"
    echo "copied $PACKAGE and $SYMBOLS to $PACKAGE_OUT"
fi

echo "PASS: bam-toolkit $VERSION installs from an empty tool path and runs"
