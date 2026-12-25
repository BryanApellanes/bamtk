#!/usr/bin/env bash
# The part of run.sh that runs project code, inside the .NET SDK container (bamtk#306). /src is the checkout, mounted
# read-only, and /work the scratch folder (HOME, TMPDIR and BAM_TEST_RUNS_ROOT point into it); nothing else on the host
# is mounted. It builds and tests a copy of /src in /work/src.
#   in-container.sh <skipped-file> <dest>
# Writes the result folder to <dest> and exits with the test run's exit code.
set -euo pipefail
skipped="${1:?usage: in-container.sh <skipped-file> <dest>}"
dest="${2:?usage: in-container.sh <skipped-file> <dest>}"
mkdir -p "$HOME" "$TMPDIR"
# /src is read-only; build on a copy.
rm -rf /work/src && cp -a /src/. /work/src && cd /work/src
# dotnet-coverage (bamtest --coverage calls it by name) and ReportGenerator, pinned.
dotnet tool install dotnet-coverage --version 18.12.0 --tool-path /work/tools >/dev/null
dotnet tool install dotnet-reportgenerator-globaltool --version 5.6.4 --tool-path /work/tools >/dev/null
# Node.js, pinned and checked against the published SHA-256: bam.useraccounts.web.tests runs its browser module under
# node, which the SDK image doesn't carry.
node_version=v22.24.0
node_sha256=041b90ba23e6cdf953295aa9eb437e4eba1e161eb492d52b63c1860ae428a463
curl -fsSL --retry 3 -o /work/node.tgz "https://nodejs.org/dist/$node_version/node-$node_version-linux-x64.tar.gz"
echo "$node_sha256  /work/node.tgz" | sha256sum -c - >/dev/null
# --no-same-owner: as root, tar keeps the archive's owners, which rootless podman maps to the runner account's
# subordinate uids, files the account can't delete afterwards (bamtk#477).
mkdir -p /work/node && tar -xzf /work/node.tgz -C /work/node --strip-components 1 --no-same-owner && rm -f /work/node.tgz
export PATH="/work/node/bin:/work/tools:$PATH"
cp bamtk.sln bamtk.public.sln
if [ -s "$skipped" ]; then
    mapfile -t drop < <(cut -f1 "$skipped")
    dotnet sln bamtk.public.sln remove "${drop[@]}" >/dev/null
fi
log=/work/console.log
code=0
BAMTK_TEST_RECORD=1 BAMTK_TEST_SOLUTION=/work/src/bamtk.public.sln BAM_ARG_STYLE=Posix bash run-tests.sh >"$log" 2>&1 || code=$?
bash scripts/test-results/record.sh "$(bash scripts/test-run-dir.sh .)" "$log" "$code" "$skipped" "$dest"
exit "$code"
