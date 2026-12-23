#!/usr/bin/env bash
# The part of run.sh that runs project code, inside the .NET SDK container (bamtk#306). /src is the checkout and
# /work the scratch folder (HOME, TMPDIR and BAM_TEST_RUNS_ROOT point into it); nothing else on the host is mounted.
#   in-container.sh <skipped-file> <dest>
# Writes the result folder to <dest> and exits with the test run's exit code.
set -euo pipefail
skipped="${1:?usage: in-container.sh <skipped-file> <dest>}"
dest="${2:?usage: in-container.sh <skipped-file> <dest>}"
mkdir -p "$HOME" "$TMPDIR"
# dotnet-coverage (bamtest --coverage calls it by name) and ReportGenerator, pinned.
dotnet tool install dotnet-coverage --version 18.12.0 --tool-path /work/tools >/dev/null
dotnet tool install dotnet-reportgenerator-globaltool --version 5.6.4 --tool-path /work/tools >/dev/null
export PATH="/work/tools:$PATH"
cp bamtk.sln bamtk.public.sln
if [ -s "$skipped" ]; then
    mapfile -t drop < <(cut -f1 "$skipped")
    dotnet sln bamtk.public.sln remove "${drop[@]}" >/dev/null
fi
log=/work/console.log
code=0
BAMTK_TEST_SOLUTION=/src/bamtk.public.sln BAM_ARG_STYLE=Posix bash run-tests.sh >"$log" 2>&1 || code=$?
bash scripts/test-results/record.sh "$(bash scripts/test-run-dir.sh .)" "$log" "$code" "$skipped" "$dest"
exit "$code"
