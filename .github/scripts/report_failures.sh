#!/usr/bin/env bash
# Names the failing tests of one bam.test suite run for the framework-test workflow (bamtk#239), without letting the
# test output steer the runner (bamtk#241).
#
# Usage: report_failures.sh <suite-name> <log> <show-tail: 0|1>
#
# bam.test (bam.test#17 on) prints one bare line per failed test on stdout, after the Test Summary counts:
#   Failed: <Type.FullName>.<Method>: <ExceptionType.FullName>: <first message line, at most 300 chars>
# Older output shapes are matched too: a finished test's "Testing when ..." line ends in "failed", and a failing
# assertion line ends in upper-case FAILED. A passing test's because-line can end in lowercase "failed"
# ("and authentication failed"), so only those shapes match.
#
# Everything copied from the log is printed inside a ::stop-commands:: block with a random token, so a test that
# prints "::warning::", "::add-mask::" or "::stop-commands::" is shown as text instead of run as a workflow command.
# The token is drawn after the tests have run, so the test output cannot know it.
set -uo pipefail
name=$1
log=$2
show_tail=$3

token=$(od -An -N16 -tx1 /dev/urandom | tr -d ' \n')
quoted() {
  echo "::stop-commands::$token"
  cat
  echo "::$token::"
}

named=$(grep -E '^Failed: |Testing when .* failed *$| FAILED *$' "$log" | sed -E 's/^.*(Testing when)/\1/' | head -40 || true)
if [ -n "$named" ]; then
  printf '%s\n' "$named" | quoted
else
  echo "::warning::$name: no failing test is named in the output (a crash, a hang or an empty run prints none). See the unit-test-logs artifact."
fi
if [ "$show_tail" = 1 ]; then
  tail -60 "$log" | quoted
fi
