"""Initialize only the bamtk submodules a project's build references, at the commits bamtk records.

bamtk has 40+ submodules, some private. A job that builds one project (bam, the bam-toolkit tool) needs only the
submodules its ProjectReference graph reaches. This script follows that graph from the given project(s), and
initializes each submodules/<name> the first time a reference lands in it, shallow and over https, then keeps
following the references of the projects it reached there. A private submodule in the graph fails the job by name
(no token is used), and so does a reference to a path that doesn't exist after its submodule is initialized.
$(BamFrameworkRoot) in a reference is read as bamtk's submodules/ folder, which is what it resolves to inside bamtk.

With --private, the named submodules are never initialized. Instead, each given project whose graph reaches one is
left out: it's written to the --skipped file with the private project it reaches, and the projects kept are written
to the --kept file, one per line (bamtk#306's test-results job builds the kept ones).

Usage: python init_referenced_submodules.py <project.csproj> [...]   (run from the bamtk checkout root)
       python init_referenced_submodules.py --private a,b --kept <file> --skipped <file> <project.csproj> [...]
"""
import os
import re
import subprocess
import sys

REFERENCE = re.compile(r'<ProjectReference\s+Include="([^"]+)"')
SUBMODULE = re.compile(r"^submodules[\\/]([^\\/]+)[\\/]")
FRAMEWORK_ROOT = "$(BamFrameworkRoot)"


def run(*args):
    result = subprocess.run(args, capture_output=True, text=True)
    if result.returncode != 0:
        sys.exit(f"{' '.join(args)} failed ({result.returncode}): {result.stderr.strip()}")


def references_of(project, root):
    with open(project, encoding="utf-8-sig") as file:
        text = file.read()
    directory = os.path.dirname(project)
    found = []
    for include in REFERENCE.findall(text):
        include = include.replace("\\", os.sep)
        if include.startswith(FRAMEWORK_ROOT):
            path = os.path.join(root, "submodules", include[len(FRAMEWORK_ROOT):])
        else:
            path = os.path.join(directory, include)
        found.append(os.path.relpath(os.path.normpath(path)))
    return found


def parse(argv):
    options = {"--private": None, "--kept": None, "--skipped": None}
    projects = []
    i = 0
    while i < len(argv):
        if argv[i] in options:
            if i + 1 >= len(argv):
                sys.exit(f"{argv[i]} needs a value")
            options[argv[i]] = argv[i + 1]
            i += 2
        else:
            projects.append(argv[i])
            i += 1
    private = set(filter(None, (options["--private"] or "").split(","))) if options["--private"] is not None else None
    if private is not None and not (options["--kept"] and options["--skipped"]):
        sys.exit("--private needs --kept and --skipped")
    return private, options["--kept"], options["--skipped"], projects


def main():
    root = os.getcwd()
    if not os.path.isfile(os.path.join(root, ".gitmodules")):
        sys.exit("run this from the bamtk checkout root")
    private, kept_file, skipped_file, starts = parse(sys.argv[1:])
    starts = [os.path.relpath(os.path.abspath(p)) for p in starts]
    if not starts:
        sys.exit(__doc__)
    initialized = set()
    reached = set()
    kept, skipped = [], []
    for start in starts:
        pending, seen, blocked = [start], set(), None
        while pending and blocked is None:
            project = pending.pop()
            if project in seen:
                continue
            seen.add(project)
            if project.startswith(".."):
                sys.exit(f"{project} is outside the bamtk checkout")
            match = SUBMODULE.match(project)
            if match and private is not None and match.group(1) in private:
                blocked = project
                break
            if match and match.group(1) not in initialized:
                name = match.group(1)
                print(f"init submodules/{name}", flush=True)
                # The recorded URLs are ssh (git@github.com:); fetch over https with no credentials instead.
                run("git", "-c", "url.https://github.com/.insteadOf=git@github.com:",
                    "-c", "credential.helper=", "-c", "core.askPass=true",
                    "submodule", "update", "--init", "--depth", "1", "--", f"submodules/{name}")
                initialized.add(name)
            if not os.path.isfile(project):
                sys.exit(f"referenced project not found: {project}")
            pending.extend(references_of(project, root))
        if blocked is None:
            kept.append(start)
            reached |= seen
        else:
            skipped.append((start, blocked))
    if private is not None:
        with open(kept_file, "w", encoding="utf-8", newline="\n") as file:
            file.writelines(p.replace(os.sep, "/") + "\n" for p in kept)
        with open(skipped_file, "w", encoding="utf-8", newline="\n") as file:
            for p, b in skipped:
                why = (f"in private submodule {SUBMODULE.match(b).group(1)}" if p == b
                       else f"references {b.replace(os.sep, '/')}")
                file.write(f"{p.replace(os.sep, '/')}\t{why}\n")
    print(f"{len(reached)} project(s) reachable; initialized {len(initialized)} submodule(s): "
          + ", ".join(sorted(initialized))
          + (f"; left out {len(skipped)} project(s) that reach a private submodule" if private is not None else ""))


if __name__ == "__main__":
    main()
