#!/bin/bash
set -e

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
BAMTEST_PROJECT="$SCRIPT_DIR/submodules/bamtest/bamtest/bamtest.csproj"
# BAMTK_TEST_SOLUTION runs a solution other than bamtk.sln, such as test-results.yml's copy without the projects in
# private submodules (bamtk#306). Its project paths must be relative to this folder, as bamtk.sln's are. Such a checkout
# initializes only some submodules, so the build-output check allows the rest to be missing.
SOLUTION="${BAMTK_TEST_SOLUTION:-$SCRIPT_DIR/bamtk.sln}"

# Each run's reports, coverage and test databases go to ~/.bam/test/runs/<short sha>-<checkout id>/, so two checkouts at
# the same commit no longer delete and overwrite each other's run (bamtk#370). scripts/test-run-dir.sh names the folder.
RUN_DIR="$(bash "$SCRIPT_DIR/scripts/test-run-dir.sh" "$SCRIPT_DIR")"
# The run deletes RUN_DIR when it starts, so never go on without one.
[ -n "$RUN_DIR" ] || { echo "error: no test run folder" >&2; exit 2; }
# Test assemblies build inside this checkout (obj/ is git-ignored). Under ~/.bam/test/runs/<sha>/ they were shared by
# every checkout at the same commit, so two runs could delete and replace each other's assemblies (bamtk#330).
ASSEMBLY_DIR="$SCRIPT_DIR/obj/test-run/build"
COVERAGE_XML="$RUN_DIR/bamtk.coverage.cobertura.xml"
REPORT_DIR="$RUN_DIR/coverage-report"

# Determine argument style from BAM_ARG_STYLE or platform default
if [ -n "$BAM_ARG_STYLE" ]; then
    ARG_STYLE="$BAM_ARG_STYLE"
elif [[ "$(uname -s)" == MINGW* || "$(uname -s)" == MSYS* || "$(uname -s)" == CYGWIN* || "$OS" == "Windows_NT" ]]; then
    ARG_STYLE="Windows"
else
    ARG_STYLE="Posix"
fi

if [ "$ARG_STYLE" = "Windows" ]; then
    PREFIX="/"
    SEP=":"
else
    PREFIX="--"
    SEP="="
fi

# Export so bamtest also picks up the style
export BAM_ARG_STYLE="$ARG_STYLE"
# Prevent MSYS/Git Bash from mangling /arg into C:/Program Files/Git/arg
export MSYS_NO_PATHCONV=1

# Convert a shell path to a native path for the Windows .NET toolchain.
# On Git Bash/MSYS/Cygwin, dotnet/MSBuild are Windows executables and reject
# unix-style "/c/..." paths (treated as switches -> MSB1001). cygpath -w yields
# "C:\...". On Linux/macOS (no cygpath) the path is passed through unchanged.
to_native() {
    if command -v cygpath > /dev/null 2>&1; then
        cygpath -w "$1"
    else
        printf '%s' "$1"
    fi
}

# Remove other run folders whose checkout is gone, or that predate the checkout file and are older than 14 days
# (bamtk#380), and a live checkout's run folders beyond its newest 3, always keeping its current HEAD's (bamtk#437).
# It prints what it removed and can't fail the run.
# BAMTK_REAP_TEST_RUNS=0 skips it.
if [ "${BAMTK_REAP_TEST_RUNS:-1}" != 0 ]; then
    bash "$SCRIPT_DIR/scripts/reap-test-runs.sh" --root "$(dirname "$RUN_DIR")" || echo "warning: reaping old test run folders failed; continuing" >&2
fi

# Start each run from a clean slate. Stale artifacts left in a prior run's
# directory — most importantly a DAO test SQLite database in an outdated/invalid
# schema state — can cause spurious, non-deterministic test failures. Rotate the
# per-SHA run directory so every run regenerates its databases and assemblies.
rm -rf "$RUN_DIR" "$ASSEMBLY_DIR"
mkdir -p "$RUN_DIR" "$ASSEMBLY_DIR"
# Names the checkout this run came from, so a reader can tell two runs of the same commit apart.
(cd "$SCRIPT_DIR" && pwd -P) > "$RUN_DIR/checkout"

# Every project must build inside this checkout; a shared output folder lets other checkouts' builds leak in (bamtk#330).
if [ -n "${BAMTK_TEST_SOLUTION:-}" ]; then
    bash "$SCRIPT_DIR/scripts/check-build-output.sh" --allow-partial
else
    bash "$SCRIPT_DIR/scripts/check-build-output.sh"
fi

# Build bamtest
echo "Building bamtest..."
dotnet build "$(to_native "$BAMTEST_PROJECT")" -c Release -v quiet

# Build the whole solution first, so a compile error anywhere fails the run.
echo "Building solution..."
dotnet build "$(to_native "$SOLUTION")" -c Debug -v quiet

# Then give every test project its own output directory under the run directory.
# One flat --output directory let the last copy of a shared dependency win: an older
# Microsoft.Extensions.Options from Microsoft.Data.SqlClient overwrote the 10.0 copy
# that the Microsoft.Extensions.Logging 10 consumers need, so their tests failed at
# load time (bamtk#66). A directory per project keeps each one's resolved dependency
# set intact. bamtest's --assemblyDir discovery searches subdirectories, so it still
# finds every *tests.dll under $ASSEMBLY_DIR.
echo "Building test projects to $ASSEMBLY_DIR/<project>..."
TEST_PROJECTS="$(dotnet sln "$(to_native "$SOLUTION")" list | tr '\\' '/' | grep -E 'tests\.csproj$' || true)"
if [ -z "$TEST_PROJECTS" ]; then
    echo "ERROR: no *tests.csproj projects found in $SOLUTION" >&2
    exit 1
fi
while IFS= read -r TEST_PROJECT; do
    PROJECT_NAME="$(basename "$TEST_PROJECT" .csproj)"
    dotnet build "$(to_native "$SCRIPT_DIR/$TEST_PROJECT")" -c Debug \
        --output "$(to_native "$ASSEMBLY_DIR/$PROJECT_NAME")" -v quiet
done <<< "$TEST_PROJECTS"

# Determine the bamtest executable: the build output of this checkout's bamtest, wherever its csproj puts it.
# It used to be read from the shared ~/.bam/build, which any other checkout's build could overwrite (bamtk#330).
# Capture first and check the exit code: piping straight into tr would hide an MSBuild error behind "not found".
if ! BAMTEST_DIR="$(dotnet msbuild "$(to_native "$BAMTEST_PROJECT")" -p:Configuration=Release -getProperty:TargetDir)"; then
    echo "ERROR: could not read bamtest's output folder from $BAMTEST_PROJECT:" >&2
    echo "$BAMTEST_DIR" >&2
    exit 1
fi
BAMTEST_DIR="$(printf '%s' "$BAMTEST_DIR" | tr -d '\r')"
if command -v cygpath >/dev/null 2>&1; then BAMTEST_DIR="$(cygpath -u "$BAMTEST_DIR")"; fi
BAMTEST_BIN="${BAMTEST_DIR%/}/bamtest"
if [ -f "${BAMTEST_BIN}.exe" ]; then
    BAMTEST="${BAMTEST_BIN}.exe"
elif [ -f "$BAMTEST_BIN" ]; then
    BAMTEST="$BAMTEST_BIN"
else
    echo "ERROR: bamtest binary not found after build" >&2
    exit 1
fi

# Run tests from the run directory using pre-built assemblies
TEST_SWITCH="${1:-${PREFIX}ut}"
echo "Running tests ($ARG_STYLE style) from $ASSEMBLY_DIR..."
echo "Run directory: $RUN_DIR"
pushd "$RUN_DIR" > /dev/null

# BAMTK_TEST_RECORD (any non-empty value) has bamtest write the run's bam-test-run/1 JSON record (bamtest#10) to
# RUN_DIR/bam-test-run.json, beside the coverage it lists. Repo and commit come from GITHUB_REPOSITORY and GITHUB_SHA
# when set, otherwise from this checkout's git.
RECORD_ARGS=()
if [ -n "${BAMTK_TEST_RECORD:-}" ]; then
    RECORD_ARGS+=("${PREFIX}record${SEP}$(to_native "$RUN_DIR/bam-test-run.json")")
    [ -n "${GITHUB_REPOSITORY:-}" ] && RECORD_ARGS+=("${PREFIX}record-repo${SEP}$GITHUB_REPOSITORY")
    [ -n "${GITHUB_SHA:-}" ] && RECORD_ARGS+=("${PREFIX}record-commit${SEP}$GITHUB_SHA")
fi

"$BAMTEST" \
    "$TEST_SWITCH" \
    "${PREFIX}assemblyDir${SEP}$(to_native "$ASSEMBLY_DIR")" \
    "${PREFIX}coverage" \
    "${PREFIX}coverage-output${SEP}$(to_native "$COVERAGE_XML")" \
    "${PREFIX}coverage-format${SEP}cobertura" \
    ${RECORD_ARGS[@]+"${RECORD_ARGS[@]}"}

popd > /dev/null

# Generate HTML coverage report if coverage XML exists
if [ -f "$COVERAGE_XML" ]; then
    echo ""
    echo "Generating HTML coverage report..."

    # Install reportgenerator if not available
    if ! command -v reportgenerator &> /dev/null; then
        echo "Installing reportgenerator..."
        dotnet tool install --global dotnet-reportgenerator-globaltool
    fi

    reportgenerator \
        "-reports:$(to_native "$COVERAGE_XML")" \
        "-targetdir:$(to_native "$REPORT_DIR")" \
        "-reporttypes:Html" \
        "-title:bamtk Test Coverage"

    REPORT_FILE="$REPORT_DIR/index.html"
    if [ -f "$REPORT_FILE" ]; then
        echo ""
        echo "Coverage report: $REPORT_FILE"
    fi
else
    echo ""
    echo "No coverage XML found at $COVERAGE_XML — skipping report generation."
fi

echo ""
echo "Test run artifacts: $RUN_DIR"
