#!/bin/bash
# Fails when a project file in this checkout, or in any of its initialized submodules, sends build or pack output
# outside the checkout (bamtk#330).
#
# A build output folder shared by every checkout (it used to be ~/.bam/build) lets one worktree's build overwrite
# another's DLLs, so a test run can execute code from a different branch with nothing to say so. Each project now
# builds into its own bin/ and obj/; this keeps it that way.
#
# Checked: OutputPath, BaseOutputPath, IntermediatePackDir, PackageOutputPath and PublishDir in every tracked
# *.csproj, *.props and *.targets. A value is flagged when it is rooted at the user's home ($(HOME), $(HOMEDRIVE),
# $(HOMEPATH), $(USERPROFILE), ~) or names .bam/build.
#
# Not checked: the legacy Bam.Net trees nobody builds (submodules/bamdb/submodules, bamtest's legacy/ folder) and
# bake, which is parked mid-repurpose.
#
# Usage: bash scripts/check-build-output.sh [checkout]   (default: this script's checkout; exit 0 clean, 1 with a list)
set -euo pipefail

ROOT="$(cd "${1:-$(dirname "${BASH_SOURCE[0]}")/..}" && pwd)"
cd "$ROOT"

PROPS='OutputPath|BaseOutputPath|IntermediatePackDir|PackageOutputPath|PublishDir'
SHARED='\$\((HOME|HOMEDRIVE|HOMEPATH|USERPROFILE)\)|~[/\\]|\.bam[/\\]build'
EXCLUDE='^(submodules/bamdb/submodules/|submodules/bamtest/legacy/|submodules/bake/)'

list_files() {
    git ls-files -- '*.csproj' '*.props' '*.targets'
    git submodule foreach --quiet --recursive \
        'git ls-files -- "*.csproj" "*.props" "*.targets" | sed "s#^#$displaypath/#"'
}

FOUND=0
FILES=0
while IFS= read -r FILE; do
    [ -f "$FILE" ] || continue
    if grep -qE "$EXCLUDE" <<<"$FILE"; then continue; fi
    FILES=$((FILES + 1))
    HITS="$(grep -nE "<($PROPS)\b[^>]*>[^<]*($SHARED)" "$FILE" || true)"
    if [ -n "$HITS" ]; then
        FOUND=1
        while IFS= read -r HIT; do echo "$FILE:$HIT"; done <<<"$HITS"
    fi
done < <(list_files | tr '\\' '/' | sort -u)

if [ "$FOUND" = 1 ]; then
    echo "FAIL: the lines above send build or pack output outside the checkout (bamtk#330)." >&2
    echo "Remove the override so the project builds into its own bin/ and obj/." >&2
    exit 1
fi
echo "ok: $FILES project files, none sends build or pack output outside the checkout"
