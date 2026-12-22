#!/bin/bash
# Fails when a project file in this checkout, or in any of its submodules, sends build or pack output outside the
# checkout (bamtk#330).
#
# A build output folder shared by every checkout (it used to be ~/.bam/build) lets one worktree's build overwrite
# another's DLLs, so a test run can execute code from a different branch with nothing to say so. Each project now
# builds into its own bin/ and obj/; this keeps it that way.
#
# How it checks: an allowlist, not a list of bad paths. In every tracked *.csproj, *.props and *.targets (extensions in
# any case), with XML comments removed, each of these properties (names matched in any case, as MSBuild does)
#   OutputPath BaseOutputPath OutDir IntermediateOutputPath BaseIntermediateOutputPath MSBuildProjectExtensionsPath
#   ArtifactsPath IntermediatePackDir PackageOutputPath PublishDir
# must be empty, or start with $(MSBuildProjectDirectory) or $(IntermediatePackDir) and then use no property but
# $(Configuration), $(TargetFramework), $(MSBuildThisFileName), $(MSBuildProjectName) or $(IntermediatePackDir),
# with no "..". Its value must sit on one line (the tags may be split). Anything else is flagged: a home-folder
# variable, an absolute path, a property that holds a path built elsewhere, a property function. Separately, the
# text ".bam/build" (or .bam\build) anywhere outside a comment is flagged, and a listed file that can't be read stops
# the check.
#
# Limits: it reads project files, so it can't see a path passed on a command line (dotnet build --output), set in an
# environment variable MSBuild reads, or set by an imported file outside the checkout. It skips the legacy Bam.Net
# trees nobody builds (submodules/bamdb/submodules, bamtest's legacy/ folder) and bake, which is parked mid-repurpose.
#
# A top-level submodule that isn't initialized can't be read, so it fails the check unless --allow-partial is given
# (for CI jobs that initialize only what one build needs). The self-test is scripts/check-build-output.test.sh.
#
# Usage: bash scripts/check-build-output.sh [--allow-partial] [checkout]
#        (default checkout: this script's; exit 0 clean, 1 with a list of offending lines)
set -euo pipefail

ALLOW_PARTIAL=0
if [ "${1:-}" = "--allow-partial" ]; then ALLOW_PARTIAL=1; shift; fi
ROOT="$(cd "${1:-$(dirname "${BASH_SOURCE[0]}")/..}" && pwd)"
cd "$ROOT"

EXCLUDE='^(submodules/bamdb/submodules/|submodules/bamtest/legacy/|submodules/bake/)'

if [ -f .gitmodules ]; then
    MISSING="$(git submodule status | awk '$1 ~ /^-/ {print $2}' | grep -vE "$EXCLUDE" || true)"
    if [ -n "$MISSING" ]; then
        if [ "$ALLOW_PARTIAL" = 1 ]; then
            echo "note: $(wc -l <<<"$MISSING" | tr -d ' ') submodule(s) not initialized and not checked (--allow-partial)"
        else
            echo "$MISSING" | sed 's/^/not initialized: /' >&2
            echo "FAIL: these submodules can't be checked. Run git submodule update --init, or pass --allow-partial." >&2
            exit 1
        fi
    fi
fi

# Paths come out unquoted (core.quotePath=off) and extensions match in any case, so no project file is skipped for
# its name.
PATTERNS=(':(icase)*.csproj' ':(icase)*.props' ':(icase)*.targets')
list_files() {
    git -c core.quotePath=off ls-files -z -- "${PATTERNS[@]}"
    git submodule foreach --quiet --recursive \
        'git -c core.quotePath=off ls-files -z -- ":(icase)*.csproj" ":(icase)*.props" ":(icase)*.targets" | sed -z "s#^#$displaypath/#"'
}

# Reads NUL-separated file names on stdin; prints file:line: text for each offending element or line, and the count
# of files read on stderr. Exit 0 clean, 1 with findings; a listed file that can't be read stops the check (exit 2).
check_files() {
    perl -e '
        use strict; use warnings;
        my $props = qr/OutputPath|BaseOutputPath|OutDir|IntermediateOutputPath|BaseIntermediateOutputPath|MSBuildProjectExtensionsPath|ArtifactsPath|IntermediatePackDir|PackageOutputPath|PublishDir/i;
        # After the allowed root, only these properties may appear in a value.
        my $tail = qr/Configuration|TargetFramework|MSBuildThisFileName|MSBuildProjectName|IntermediatePackDir/i;
        my ($files, $found) = (0, 0);
        local $/ = "\0";
        while (my $file = <STDIN>) {
            chomp $file;
            next if $file eq "";
            open(my $fh, "<", $file) or do { print STDERR "cannot read $file: $!\n"; exit 2; };
            my $text = do { local $/; <$fh> };
            close $fh;
            $files++;
            $text =~ s/\r//g;
            # Blank out comments but keep their newlines, so line numbers stay right.
            $text =~ s{<!--.*?-->}{ (my $c = $&) =~ tr/\n//cd; $c }gse;
            my %bad;
            my $line_of = sub { my $pos = shift; return 1 + (substr($text, 0, $pos) =~ tr/\n//); };
            while ($text =~ m{\.bam[/\\]build}gi) { $bad{ $line_of->($-[0]) } = 1; }
            # Matched over the whole text, so a tag split over lines is still seen.
            while ($text =~ m{<\s*($props)(\s[^>]*)?>([^<]*)(</)?}g) {
                my ($attrs, $value, $closed, $at) = ($2, $3, defined $4, $-[0]);
                next if defined $attrs && $attrs =~ m{/\s*$};   # <OutputPath /> sets nothing
                my $bad = 0;
                $bad = 1 if !$closed || $value =~ /\n/;          # a value that spans lines is not read here
                (my $v = $value) =~ s/^\s+|\s+$//g;
                if (!$bad && $v ne "") {
                    if ($v =~ s/^\$\((MSBuildProjectDirectory|IntermediatePackDir)\)//i) {
                        $bad = 1 if $v =~ /\.\./;
                        while ($v =~ /\$\(([^)]*)\)?/g) { my $name = $1; $bad = 1 unless $name =~ /^(?:$tail)$/; }
                    } else {
                        $bad = 1;
                    }
                }
                $bad{ $line_of->($at) } = 1 if $bad;
            }
            if (%bad) {
                my @lines = split /\n/, $text, -1;
                for my $n (sort { $a <=> $b } keys %bad) {
                    (my $show = $lines[$n - 1] // "") =~ s/^\s+|\s+$//g;
                    print "$file:$n: $show\n";
                }
                $found = 1;
            }
        }
        print STDERR "$files\n";
        exit($found ? 1 : 0);
    '
}

COUNT_FILE="$(mktemp)"
trap 'rm -f -- "$COUNT_FILE"' EXIT
STATUS=0
list_files | tr '\\' '/' | { grep -zvE "$EXCLUDE" || true; } | sort -zu | check_files 2>"$COUNT_FILE" || STATUS=$?
FILES="$(tail -1 "$COUNT_FILE")"

if [ "$STATUS" != 0 ]; then
    [ "$STATUS" = 1 ] || { cat "$COUNT_FILE" >&2; echo "FAIL: the check itself failed (exit $STATUS)" >&2; exit 2; }
    echo "FAIL: the lines above can send build or pack output outside the checkout (bamtk#330)." >&2
    echo "Remove the override so the project builds into its own bin/ and obj/, or root it at \$(MSBuildProjectDirectory)." >&2
    exit 1
fi
echo "ok: $FILES project files, none sends build or pack output outside the checkout"
