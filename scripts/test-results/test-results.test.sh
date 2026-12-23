#!/usr/bin/env bash
# Tests scripts/test-results/{record,push}.sh and .github/scripts/init_referenced_submodules.py --private (bamtk#306). run.sh needs dotnet and the network; the
# pull_request leg of test-results.yml runs it. Usage: bash scripts/test-results/test-results.test.sh
set -uo pipefail
export GIT_CONFIG_NOSYSTEM=1 GIT_CONFIG_GLOBAL=/dev/null
here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
tmp="$(mktemp -d)"; trap 'rm -rf "$tmp"' EXIT
pass=0; fail=0
check() { if [ "$2" -eq 0 ]; then pass=$((pass + 1)); echo "ok   $1"; else fail=$((fail + 1)); echo "FAIL $1"; fi; }
unset GITHUB_SHA GITHUB_RUN_ID GITHUB_REPOSITORY GITHUB_EVENT_NAME

# --- init_referenced_submodules.py --private (real local submodules; file:// needs protocol.file.allow)
init="$here/../../.github/scripts/init_referenced_submodules.py"
py="${PYTHON:-python3}"   # PYTHON=python where python3 is missing or a stub (Windows)
export GIT_CONFIG_COUNT=1 GIT_CONFIG_KEY_0=protocol.file.allow GIT_CONFIG_VALUE_0=always
g() { git -c user.name=t -c user.email=t@x.invalid "$@"; }
lib() { # name, then "path<TAB>references" pairs: each path gets a csproj referencing the given includes
    local name="$1"; shift; git init -q -b main "$tmp/src/$name"
    while [ $# -gt 0 ]; do
        mkdir -p "$tmp/src/$name/$(dirname "$1")"
        { echo '<Project>'; for r in $2; do echo "  <ItemGroup><ProjectReference Include=\"$r\" /></ItemGroup>"; done; echo '</Project>'; } >"$tmp/src/$name/$1"
        shift 2
    done
    g -C "$tmp/src/$name" add -A && g -C "$tmp/src/$name" commit -q -m init
}
lib base 'base/base.csproj' ''
lib maui 'maui/maui.csproj' '$(BamFrameworkRoot)base\base\base.csproj'
lib secret 'secret/secret.csproj' '..\..\base\base\base.csproj'
lib uses 'uses/uses.csproj' '..\..\base\base\base.csproj' 'uses.tests/uses.tests.csproj' '..\..\secret\secret\secret.csproj'
git init -q -b main "$tmp/super"; mkdir -p "$tmp/super/app"
printf '<Project><ItemGroup><ProjectReference Include="..\\submodules\\uses\\uses\\uses.csproj" /></ItemGroup></Project>\n' >"$tmp/super/app/app.csproj"
for n in base maui secret uses; do g -C "$tmp/super" submodule add -q "file://$tmp/src/$n" "submodules/$n" >/dev/null 2>&1; done
g -C "$tmp/super" add -A && g -C "$tmp/super" commit -q -m init
git clone -q "file://$tmp/super" "$tmp/c" 2>/dev/null
out=$(cd "$tmp/c" && "$py" -I "$init" --private secret --kept "$tmp/kept" --skipped "$tmp/skipped" \
  app/app.csproj submodules/maui/maui/maui.csproj submodules/secret/secret/secret.csproj submodules/uses/uses/uses.csproj \
  submodules/uses/uses.tests/uses.tests.csproj 2>&1); rc=$?
[ $rc -eq 0 ] && [ -f "$tmp/kept" ]; check "private mode runs to the end ($(tail -1 <<<"$out"))" $?
[ "$(cat "$tmp/kept")" = "$(printf 'app/app.csproj\nsubmodules/maui/maui/maui.csproj\nsubmodules/uses/uses/uses.csproj')" ]
check "keeps the projects that don't reach the private submodule" $?
[ "$(cat "$tmp/skipped")" = "$(printf 'submodules/secret/secret/secret.csproj\tin private submodule secret\nsubmodules/uses/uses.tests/uses.tests.csproj\treferences submodules/secret/secret/secret.csproj')" ]
check "skips a project in it, and one that references it, saying which" $?
[ -f "$tmp/c/submodules/base/base/base.csproj" ] && [ ! -e "$tmp/c/submodules/secret/secret/secret.csproj" ]
check "initializes what the kept projects reach, through \$(BamFrameworkRoot) too, and never the private one" $?
git clone -q "file://$tmp/super" "$tmp/c2" 2>/dev/null
(cd "$tmp/c2" && "$py" -I "$init" submodules/maui/maui/maui.csproj >/dev/null 2>&1) && [ -f "$tmp/c2/submodules/base/base/base.csproj" ]
check "without --private it still works as before" $?
(cd "$tmp/c2" && "$py" -I "$init" --private secret app/app.csproj >/dev/null 2>&1); [ $? -ne 0 ]
check "--private without --kept and --skipped is refused" $?
unset GIT_CONFIG_COUNT GIT_CONFIG_KEY_0 GIT_CONFIG_VALUE_0

# --- record.sh
mkdir -p "$tmp/run"; printf '<coverage line-rate="0.5"/>\n' >"$tmp/run/bamtk.coverage.cobertura.xml"
printf 'building\nTest Summary: 10 passed, 1 failed, 2 skipped\nTest Summary: 5 passed, 0 failed, 0 skipped\n' >"$tmp/log"
printf 'a.csproj\tbambot is private\n' >"$tmp/sk"
bash "$here/record.sh" "$tmp/run" "$tmp/log" 3 "$tmp/sk" "$tmp/d1" >/dev/null 2>&1
check "record.sh exits 0 for a failing run" $?
[ "$(cat "$tmp/d1/summary.txt")" = "$(printf 'Test Summary: 10 passed, 1 failed, 2 skipped\nTest Summary: 5 passed, 0 failed, 0 skipped\nexit 3\nleft out 1 project(s); see skipped.txt')" ]
check "summary.txt has every Test Summary line and the exit code" $?
[ "$(gzip -dc "$tmp/d1/console.log.gz")" = "$(cat "$tmp/log")" ] && [ "$(gzip -dc "$tmp/d1/coverage.cobertura.xml.gz")" = '<coverage line-rate="0.5"/>' ]
check "the log and the Cobertura are kept gzipped" $?
cmp -s "$tmp/sk" "$tmp/d1/skipped.txt" && grep -q '^event local$' "$tmp/d1/run.txt" && ! ls "$tmp/d1" | grep -qi html
check "skipped.txt and run.txt are written, and no HTML" $?
mkdir -p "$tmp/run2"; printf 'crash\n' >"$tmp/log2"
bash "$here/record.sh" "$tmp/run2" "$tmp/log2" 134 "$tmp/sk" "$tmp/d2" >/dev/null 2>&1 \
  && [ "$(cat "$tmp/d2/summary.txt")" = "$(printf 'no Test Summary line\nexit 134\nleft out 1 project(s); see skipped.txt')" ] && [ ! -e "$tmp/d2/coverage.cobertura.xml.gz" ]
check "a crash with no summary and no coverage is still recorded" $?
bash "$here/record.sh" "$tmp/run" "$tmp/log" abc "$tmp/sk" "$tmp/d3" >/dev/null 2>&1; [ $? -ne 0 ]
check "a non-numeric exit code is refused" $?

# --- push.sh, against a local bare repo
git init -q --bare -b main "$tmp/remote.git"
git clone -q "$tmp/remote.git" "$tmp/seed" 2>/dev/null
(cd "$tmp/seed" && echo readme >README.md && git add README.md && git -c user.name=t -c user.email=t@x.invalid commit -q -m init && git push -q origin HEAD:main)
export TEST_RESULTS_URL="file://$tmp/remote.git"
bash "$here/push.sh" exists bamtk abc123 2>/dev/null; [ $? -eq 1 ]
check "exists says no for an unrecorded commit" $?
bash "$here/push.sh" push "$tmp/d1" bamtk abc123 >/dev/null 2>&1
check "push records a folder" $?
bash "$here/push.sh" exists bamtk abc123; check "exists says yes once recorded" $?
[ "$(git -C "$tmp/remote.git" show main:bamtk/abc123/summary.txt | sed -n 3p)" = "exit 3" ] && [ "$(git -C "$tmp/remote.git" show main:README.md)" = readme ]
check "the folder lands at <folder>/<commit>/ and other files stay" $?
before=$(git -C "$tmp/remote.git" rev-parse main)
out=$(bash "$here/push.sh" push "$tmp/d2" bamtk abc123 2>&1); [ "$before" = "$(git -C "$tmp/remote.git" rev-parse main)" ] && [[ "$out" == *"already recorded"* ]]
check "a commit already recorded is left alone" $?
bash "$here/push.sh" push "$tmp/d2" bamtk def456 >/dev/null 2>&1 && [ -n "$(git -C "$tmp/remote.git" ls-tree main bamtk/abc123/)" ] && [ -n "$(git -C "$tmp/remote.git" ls-tree main bamtk/def456/)" ]
check "a second commit adds a folder beside the first" $?
bash "$here/push.sh" push "$tmp/d1" bamtk '../x' >/dev/null 2>&1; [ $? -eq 2 ]
check "a commit name with a path in it is refused" $?
rc=0; for bad in .git -rf .hidden; do bash "$here/push.sh" push "$tmp/d1" bamtk "$bad" >/dev/null 2>&1; [ $? -eq 2 ] || rc=1; done
check "names starting with . or - are refused" $rc
export TEST_RESULTS_RETRY_DELAY=0
printf '#!/bin/sh\nf="%s/rejected-once"\n[ -f "$f" ] && exit 0\n: >"$f"; echo "rejecting once" >&2; exit 1\n' "$tmp" >"$tmp/remote.git/hooks/pre-receive"
chmod +x "$tmp/remote.git/hooks/pre-receive"
out=$(bash "$here/push.sh" push "$tmp/d1" bamtk aaa111 2>&1); rc=$?
[ $rc -eq 0 ] && [[ "$out" == *"attempt 1 of 3"* ]] && [ -n "$(git -C "$tmp/remote.git" ls-tree main bamtk/aaa111/)" ]
check "a push rejected once is retried and lands" $?
printf '#!/bin/sh\necho "always rejecting" >&2\nexit 1\n' >"$tmp/remote.git/hooks/pre-receive"
out=$(bash "$here/push.sh" push "$tmp/d1" bamtk bbb222 2>&1); rc=$?
[ $rc -eq 1 ] && [ "$(grep -c 'push rejected' <<<"$out")" = 3 ] && [[ "$out" == *"could not push bamtk/bbb222"* ]] \
  && [ -z "$(git -C "$tmp/remote.git" ls-tree main bamtk/bbb222/)" ]
check "a push rejected three times gives up with exit 1" $?
rm -f "$tmp/remote.git/hooks/pre-receive"
mkdir -p "$tmp/emptydir"; bash "$here/push.sh" push "$tmp/emptydir" bamtk 0a0a >/dev/null 2>&1; [ $? -ne 0 ]
check "an empty result folder is refused" $?
TEST_RESULTS_URL=git@github.com:x/y.git TEST_RESULTS_KEY="$tmp/nokey" bash "$here/push.sh" exists bamtk abc >/dev/null 2>&1; [ $? -ne 0 ]
check "over ssh, a missing key file fails before any network call" $?

echo "$pass passed, $fail failed"
[ "$fail" -eq 0 ]
