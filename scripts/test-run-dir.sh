#!/usr/bin/env bash
# Prints the folder run-tests.sh writes a run's reports, coverage and test databases to (bamtk#370):
#   <root>/<short sha>-<checkout id>
# <root> is $BAM_TEST_RUNS_ROOT, default ~/.bam/test/runs. <checkout id> is the first 8 hex digits of the git blob hash
# of the checkout's physical path, so two checkouts at the same commit (the shared checkout, a bamtk worktree, a worktree
# on a submodule branch) get different folders, and the same checkout always gets the same one. The folder holds a
# `checkout` file naming the path, written by run-tests.sh, so a reader can tell the folders apart.
#
# Usage: test-run-dir.sh [checkout]   (default: the bamtk checkout this script belongs to)
set -euo pipefail

checkout="${1:-$(dirname "${BASH_SOURCE[0]}")/..}"
checkout="$(cd "$checkout" && pwd -P)"
sha="$(git -C "$checkout" rev-parse --short HEAD)"
# git hash-object is on every machine that runs this script (sha256sum isn't on macOS, shasum isn't in every image).
id="$(printf '%s' "$checkout" | git hash-object --stdin | cut -c1-8)"
root="${BAM_TEST_RUNS_ROOT:-$HOME/.bam/test/runs}"
printf '%s/%s-%s\n' "$root" "$sha" "$id"
