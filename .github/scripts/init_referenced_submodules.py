"""Initialize only the bamtk submodules a project's build references, at the commits bamtk records.

bamtk has 40+ submodules, some private. A job that builds one project (bam, the bam-toolkit tool) needs only the
submodules its ProjectReference graph reaches. This script follows that graph from the given project(s), and
initializes each submodules/<name> the first time a reference lands in it, shallow and over https, then keeps
following the references of the projects it reached there. A private submodule in the graph fails the job by name
(no token is used), and so does a reference to a path that doesn't exist after its submodule is initialized.

Usage: python init_referenced_submodules.py <project.csproj> [...]   (run from the bamtk checkout root)
"""
import os
import re
import subprocess
import sys

REFERENCE = re.compile(r'<ProjectReference\s+Include="([^"]+)"')
SUBMODULE = re.compile(r"^submodules[\\/]([^\\/]+)[\\/]")


def run(*args):
    result = subprocess.run(args, capture_output=True, text=True)
    if result.returncode != 0:
        sys.exit(f"{' '.join(args)} failed ({result.returncode}): {result.stderr.strip()}")


def references_of(project):
    with open(project, encoding="utf-8-sig") as file:
        text = file.read()
    directory = os.path.dirname(project)
    return [os.path.relpath(os.path.normpath(os.path.join(directory, include.replace("\\", os.sep))))
            for include in REFERENCE.findall(text)]


def main():
    root = os.getcwd()
    if not os.path.isfile(os.path.join(root, ".gitmodules")):
        sys.exit("run this from the bamtk checkout root")
    pending = [os.path.relpath(os.path.abspath(p)) for p in sys.argv[1:]]
    if not pending:
        sys.exit(__doc__)
    initialized = set()
    seen = set()
    while pending:
        project = pending.pop()
        if project in seen:
            continue
        seen.add(project)
        if project.startswith(".."):
            sys.exit(f"{project} is outside the bamtk checkout")
        match = SUBMODULE.match(project)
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
        pending.extend(references_of(project))
    print(f"{len(seen)} project(s) reachable; initialized {len(initialized)} submodule(s): "
          + ", ".join(sorted(initialized)))


if __name__ == "__main__":
    main()
