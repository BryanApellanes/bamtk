#!/bin/bash
# Self-test for scripts/check-build-output.sh (bamtk#330). Each case is a one-file throwaway git repo: every "bad" case
# must make the guard exit 1, every "good" case must pass. Also checks the uninitialized-submodule rule.
#
# Usage: bash scripts/check-build-output.test.sh   (exit 0 when every case behaves, 1 otherwise)
set -euo pipefail

GUARD="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)/check-build-output.sh"
WORK="$(mktemp -d)"
trap 'rm -rf -- "$WORK"' EXIT
FAILURES=0
CASE=0

new_repo() {
    CASE=$((CASE + 1))
    REPO="$WORK/case$CASE"
    mkdir -p "$REPO"
    git -C "$REPO" init -q; git -C "$REPO" config core.autocrlf false
}

project() {
    printf '<Project Sdk="Microsoft.NET.Sdk">\n  <PropertyGroup>\n%s\n  </PropertyGroup>\n</Project>\n' "$1"
}

# expect <0|1> <name> <file contents> [file name]
expect() {
    local want="$1" name="$2" body="$3" file="${4:-p/p.csproj}"
    new_repo
    mkdir -p "$REPO/$(dirname "$file")"
    printf '%s' "$body" > "$REPO/$file"
    git -C "$REPO" add -- "$file"
    local got=0
    bash "$GUARD" "$REPO" >"$WORK/out" 2>&1 || got=$?
    if [ "$got" = "$want" ]; then
        echo "pass: $name"
    else
        echo "FAIL: $name: wanted exit $want, got $got"; sed 's/^/    /' "$WORK/out"
        FAILURES=$((FAILURES + 1))
    fi
}

bad() { expect 1 "flags $1" "$(project "$2")" "${3:-}"; }
good() { expect 0 "passes $1" "$(project "$2")" "${3:-}"; }

# The two shapes the tree uses today, and harmless values.
good "the pack folder under the project" '    <IntermediatePackDir>$(MSBuildProjectDirectory)/obj/pack/$(Configuration)/$(MSBuildThisFileName)/</IntermediatePackDir>'
good "PublishDir under the pack folder" '    <PublishDir>$(IntermediatePackDir)$(TargetFramework)/</PublishDir>'
good "a lower-case allowed root" '    <outputpath>$(msbuildprojectdirectory)/bin/x/</outputpath>'
good "an empty value" '    <OutputPath></OutputPath>'
good "a self-closing element" '    <OutputPath />'
good "a commented-out override" '    <!-- was: <OutputPath>$(HOME)/.bam/build/$(Configuration)/</OutputPath> -->'
good "a multi-line comment" $'    <!--\n    <OutputPath>$(HOME)/.bam/build/</OutputPath>\n    -->'
good "an unrelated property" '    <TargetFramework>net10.0</TargetFramework>'

# The old shape, with and without a condition.
bad "OutputPath under HOME" '    <OutputPath>$(HOME)/.bam/build/$(Configuration)/</OutputPath>'
bad "OutputPath with a Condition" '    <OutputPath Condition="'"'"'$(OS)'"'"' == '"'"'Windows_NT'"'"'">$(HOMEDRIVE)$(HOMEPATH)/x/</OutputPath>'
# Names and variables in other cases, and other output properties.
bad "a lower-case name" '    <outputpath>$(home)/x/</outputpath>'
bad "UserProfile" '    <OutputPath>$(UserProfile)/x/</OutputPath>'
bad "LOCALAPPDATA" '    <OutputPath>$(LOCALAPPDATA)/x/</OutputPath>'
bad "OutDir" '    <OutDir>/tmp/shared/</OutDir>'
bad "BaseOutputPath" '    <BaseOutputPath>C:\shared\bin\</BaseOutputPath>'
bad "IntermediateOutputPath" '    <IntermediateOutputPath>$(HOME)/obj/</IntermediateOutputPath>'
bad "BaseIntermediateOutputPath" '    <BaseIntermediateOutputPath>$(HOME)/obj/</BaseIntermediateOutputPath>'
bad "MSBuildProjectExtensionsPath" '    <MSBuildProjectExtensionsPath>$(HOME)/obj/</MSBuildProjectExtensionsPath>'
bad "ArtifactsPath" '    <ArtifactsPath>$(HOME)/artifacts</ArtifactsPath>'
bad "PackageOutputPath" '    <PackageOutputPath>$(HOME)/nupkg</PackageOutputPath>'
bad "PublishDir" '    <PublishDir>$(HOME)/publish/</PublishDir>'
# Values built some other way.
bad "a path held in another property" $'    <BamOut>$(HOME)/out</BamOut>\n    <OutputPath>$(BamOut)/x/</OutputPath>'
bad "a property function" '    <OutputPath>$([System.Environment]::GetFolderPath(SpecialFolder.UserProfile))/x/</OutputPath>'
bad "an absolute path" '    <OutputPath>/var/build/</OutputPath>'
bad "a path that climbs out" '    <OutputPath>$(MSBuildProjectDirectory)/../../../shared/</OutputPath>'
bad "a value on the next line" $'    <OutputPath>\n      $(HOME)/x/</OutputPath>'
bad ".bam/build anywhere" '    <Foo>$(HOME)/.bam/build/thing</Foo>'
bad "a .props file" '    <OutputPath>$(HOME)/x/</OutputPath>' Directory.Build.props
bad "a .targets file" '    <OutputPath>$(HOME)/x/</OutputPath>' build/x.targets
# Shapes added in round 2 of the bamtk#368 review.
bad "an opening tag split over lines" $'    <OutputPath\n      >$(HOME)/x/</OutputPath>'
bad "a property name split from its value" $'    <OutputPath Condition="true"\n    >/var/build/</OutputPath>'
bad "another property after the allowed root" '    <OutputPath>$(MSBuildProjectDirectory)$(HOME)/x/</OutputPath>'
bad "a property function after the allowed root" '    <OutputPath>$(MSBuildProjectDirectory)$([System.IO.Path]::GetTempPath())</OutputPath>'
bad "a file name with non-ASCII letters" '    <OutputPath>$(HOME)/x/</OutputPath>' 'p/prüfung.csproj'
bad "an upper-case extension" '    <OutputPath>$(HOME)/x/</OutputPath>' 'P/P.CSPROJ'
good "the allowed root with its allowed properties" '    <OutputPath>$(MSBuildProjectDirectory)/bin/$(Configuration)/$(TargetFramework)/$(MSBuildProjectName)/</OutputPath>'
# Excluded trees stay excluded.
good "the parked bake" '    <OutputPath>$(HOME)/x/</OutputPath>' submodules/bake/bake.csproj

# An uninitialized submodule fails unless --allow-partial is given.
new_repo
printf '[submodule "submodules/lib"]\n\tpath = submodules/lib\n\turl = https://example.invalid/lib.git\n' > "$REPO/.gitmodules"
git -C "$REPO" add .gitmodules
git -C "$REPO" update-index --add --cacheinfo 160000,0123456789012345678901234567890123456789,submodules/lib
got=0; bash "$GUARD" "$REPO" >"$WORK/out" 2>&1 || got=$?
if [ "$got" = 1 ] && grep -q "not initialized: submodules/lib" "$WORK/out"; then echo "pass: fails on an uninitialized submodule"
else echo "FAIL: uninitialized submodule: got exit $got"; sed 's/^/    /' "$WORK/out"; FAILURES=$((FAILURES + 1)); fi
got=0; bash "$GUARD" --allow-partial "$REPO" >"$WORK/out" 2>&1 || got=$?
if [ "$got" = 0 ]; then echo "pass: --allow-partial skips it"
else echo "FAIL: --allow-partial: got exit $got"; sed 's/^/    /' "$WORK/out"; FAILURES=$((FAILURES + 1)); fi

# An initialized submodule is read: a bad file inside it fails the check, and is named by its path from the root.
new_repo
LIB="$WORK/lib$CASE"
git init -q "$LIB"; git -C "$LIB" config core.autocrlf false
mkdir -p "$LIB/x"; project '    <OutputPath>$(HOME)/x/</OutputPath>' > "$LIB/x/x.csproj"
git -C "$LIB" add x/x.csproj; git -C "$LIB" -c user.name=t -c user.email=t@t commit -qm x
git -C "$REPO" -c protocol.file.allow=always submodule add -q "$LIB" submodules/lib > /dev/null 2>&1
got=0; bash "$GUARD" "$REPO" >"$WORK/out" 2>&1 || got=$?
if [ "$got" = 1 ] && grep -q "^submodules/lib/x/x.csproj:" "$WORK/out"; then echo "pass: reads an initialized submodule"
else echo "FAIL: initialized submodule: got exit $got"; sed 's/^/    /' "$WORK/out"; FAILURES=$((FAILURES + 1)); fi

# A listed file that can't be read stops the check instead of being counted as clean.
new_repo
mkdir -p "$REPO/p"; project '    <OutputPath>$(MSBuildProjectDirectory)/bin/</OutputPath>' > "$REPO/p/p.csproj"
git -C "$REPO" add p/p.csproj; rm -f "$REPO/p/p.csproj"
got=0; bash "$GUARD" "$REPO" >"$WORK/out" 2>&1 || got=$?
if [ "$got" = 2 ] && grep -q "cannot read p/p.csproj" "$WORK/out"; then echo "pass: stops on a listed file it can't read"
else echo "FAIL: unreadable file: got exit $got"; sed 's/^/    /' "$WORK/out"; FAILURES=$((FAILURES + 1)); fi

if [ "$FAILURES" != 0 ]; then echo "$FAILURES case(s) failed" >&2; exit 1; fi
echo "all $((CASE)) cases behaved"
