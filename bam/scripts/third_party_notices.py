"""Write and check bam/THIRD-PARTY-NOTICES.txt, the notices file packed at the root of the bam-toolkit package (bamtk#573).

The file lists every third-party NuGet package whose files ship in the package, with the license and notice texts each
one carries. Nothing in it is written by hand:
- the packages come from the restore (bam/obj/project.assets.json): every package with a runtime, native or resource
  asset, with the files those assets are packed as. That's the same on every build host, while the files actually
  packed aren't: a package's asset is left out when a shared framework on the build host already has it (on Windows,
  ASP.NET Core's includes System.Diagnostics.EventLog.Messages.dll; on Linux it doesn't). A file in the packed .nupkg
  that no package or bam project owns is an error;
- each package's declared license, copyright, authors and URLs come from its .nuspec;
- each package's texts are the license and notice files inside the package (LICENSE*, NOTICE*, THIRD-PARTY-NOTICES*,
  COPYING*, EULA* and the nuspec's <license type="file">), plus any texts committed under
  bam/third-party/<package id, lower case>/, for texts a package points to but doesn't carry (its license URL, or a
  notice in its sources). Each such folder has a SOURCES file naming where each of its texts was copied from.

Texts are copied verbatim; only line endings are normalized to LF. A text several packages share is printed once and
referred to by number.

Usage (from the bamtk checkout root, after a restore and a pack):
  python3 -I -B bam/scripts/third_party_notices.py write --package <bam-toolkit.nupkg>
  python3 -I -B bam/scripts/third_party_notices.py check --package <bam-toolkit.nupkg>

write regenerates bam/THIRD-PARTY-NOTICES.txt. check fails (exit 1) when a third-party file shipped in the package has
no entry in the notices file packed with it, when that packed file differs from bam/THIRD-PARTY-NOTICES.txt, or when
bam/THIRD-PARTY-NOTICES.txt differs from what write would produce (a stale file). --assets, --notices and --texts
override the default paths.
"""
import argparse
import json
import os
import posixpath
import re
import sys
import unicodedata
import xml.etree.ElementTree as ElementTree
import zipfile

HERE = os.path.dirname(os.path.abspath(__file__))
BAM = os.path.dirname(HERE)
DEFAULT_ASSETS = os.path.join(BAM, "obj", "project.assets.json")
DEFAULT_NOTICES = os.path.join(BAM, "THIRD-PARTY-NOTICES.txt")
DEFAULT_TEXTS = os.path.join(BAM, "third-party")
NOTICES_NAME = "THIRD-PARTY-NOTICES.txt"
TARGET_FRAMEWORK = "net10.0"
TOOL_ROOT = "tools/" + TARGET_FRAMEWORK + "/any/"
BINARY = re.compile(r"\.(dll|exe|dylib)$|\.so(\.[0-9]+)*$", re.IGNORECASE)
TEXT_NAME = re.compile(r"^(licen[cs]e|notice|third[-_]?party[-_]?notices?|thirdpartynotices|copying|eula)([-_.].*)?$",
                       re.IGNORECASE)
# The package's own license: LICENSE, COPYING or EULA, with or without one extension. A suffixed name such as
# LICENSE-libyaml is another project's license and doesn't count.
OWN_LICENSE_NAME = re.compile(r"^(licen[cs]e|copying|eula)(\.[a-z0-9]+)?$", re.IGNORECASE)
# Package files that hold notices under a name TEXT_NAME doesn't match, by package id (lower case). Each must exist.
PACKAGE_EXTRA_TEXTS = {
    # "The following software may be included in Oracle Data Provider for .NET": MIT Kerberos and other notices.
    "oracle.manageddataaccess.core": ("info.txt",),
    # Its README ends with the Bouncy Castle MIT license for code SharpCompress includes.
    "sharpcompress": ("README.md",),
    # Its README says it "includes a modified Bzip2 library, which is licensed under the Apache Software License,
    # Version 2.0"; that license's text is committed under bam/third-party/.
    "bouncycastle.cryptography": ("README.md",),
}
# Package files left out, by package id, each with the reason. Each must exist, so the list can't go stale silently.
PACKAGE_SKIPPED_TEXTS = {
    # RTF markup (with a NUL byte). The same license and notices as plain text are committed under bam/third-party/.
    "microsoft.codeanalysis.common": {"ThirdPartyNotices.rtf": "RTF"},
    "microsoft.codeanalysis.csharp": {"ThirdPartyNotices.rtf": "RTF"},
}
# Committed texts under bam/third-party/<id>/ that must stay, by package id: notices for third-party code compiled into
# the package's dll, found in its source rather than in the package. Each must exist, so deleting one (with its SOURCES
# line) fails instead of passing quietly.
REQUIRED_COMMITTED_TEXTS = {
    "bouncycastle.cryptography": ("Apache-LICENSE-2.0.txt", "bzip2-notice.txt", "Falcon-notice.txt",
                                  "JZlib-notice.txt", "JZlib-ZInputStream-notice.txt", "Blake2Fast-notice.txt",
                                  "Serpent-notice.txt"),
    "sharpcompress": ("DotNetZip-zlib-notice.txt", "DotNetZip-LICENSE", "bzip2-notice.txt", "Apache-LICENSE-2.0.txt",
                      "SixLabors-notice.txt", "ADC-notice.txt", "junrar-notice.txt", "UnRAR-license.txt",
                      "Deflate64-notice.txt", "dotnet-runtime-LICENSE.TXT", "zstd-LICENSE", "ZstdSharp-LICENSE",
                      "SharpZipLib-LICENSE.txt", "XZ.NET-license.txt", "managed-lzma-license.txt", "delharc-LICENSE-MIT"),
    "firebirdsql.data.firebirdclient": ("DotNetZip-zlib-notice.txt", "DotNetZip-LICENSE", "decimal-java-LICENSE.md",
                                        "Jaybird-ISCConstants-notice.txt", "Jaybird-BSD-3-Clause.txt",
                                        "Jaybird-LGPL-2.1-or-later.txt"),
    "snappier": ("Couchbase-port-note.txt", "Couchbase-notice.txt", "Apache-LICENSE-2.0.txt"),
    "yamldotnet": ("aspnetcore-ObjectPool-notice.txt", "aspnetcore-LICENSE.txt"),
    "handlebars.net": ("dotnet-DictionarySlim-notice.txt", "dotnet-runtime-LICENSE.TXT", "handlebars.js-LICENSE"),
    "newtonsoft.json": ("dotnet-polyfill-notice.txt", "dotnet-runtime-LICENSE.TXT"),
    "mongodb.driver": ("SaslPrep-notice.txt",),
    "dnsclient": ("ObjectPool-notice.txt", "dotnet-RowConfigReader-notice.txt", "Apache-LICENSE-2.0.txt",
                  "dotnet-runtime-LICENSE.TXT", "corefx-LICENSE.TXT"),
    # Ported code without a header of its own (bamtk#581 round 4).
    "zstdsharp.port": ("zstd-LICENSE",),
    "k4os.compression.lz4": ("LZ4-LICENSE",),
    "k4os.hash.xxhash": ("xxHash-notice.txt",),
    "npgsql": ("dotnet-runtime-LICENSE.TXT", "PostgreSQL-COPYRIGHT"),
    "microsoft.identity.client": ("ConcurrentHashSet-LICENSE",),
    "microsoft.data.sqlclient": ("dotnet-extensions-LICENSE.txt",),
    "yuicompressor.net": ("YUICompressor-LICENSE.TXT",),
    "ecmascript.net": ("YUICompressor-LICENSE.TXT",),
}
# Texts that hold the package's own license under a notice-like name, by package id. Empty today.
OWN_LICENSE_IN = {}
SKIP_DIRS = ("lib/", "ref/", "runtimes/", "build/", "buildtransitive/", "analyzers/", "contentfiles/", "tools/")
FILES_LINE = "Files: "
RULE = "=" * 100
SUBRULE = "-" * 100


class Package:
    def __init__(self, name, version, path):
        self.name = name
        self.version = version
        self.path = path
        self.assets = []
        self.shipped = []
        self.license = ""
        self.license_url = ""
        self.project_url = ""
        self.repository = ""
        self.copyright = ""
        self.authors = ""
        self.texts = []
        self.own_license = False


def fail(message):
    sys.exit("third_party_notices: " + message)


def read_text(path):
    with open(path, "rb") as file:
        data = file.read()
    return decode(data)


def decode(data):
    if data.startswith(b"\xff\xfe") or data.startswith(b"\xfe\xff"):
        text = data.decode("utf-16")
    else:
        try:
            text = data.decode("utf-8-sig")
        except UnicodeDecodeError:
            text = data.decode("cp1252")
    text = text.replace("\r\n", "\n").replace("\r", "\n")
    return text.rstrip("\n") + "\n"


def assembly_name(project):
    """The project's <AssemblyName>, or its file name without the extension, which MSBuild defaults it to."""
    with open(project, encoding="utf-8-sig") as file:
        match = re.search(r"<AssemblyName>\s*([^<$]+?)\s*</AssemblyName>", file.read())
    return match.group(1) if match else os.path.splitext(os.path.basename(project))[0]


def load_assets(assets_path):
    with open(assets_path, encoding="utf-8-sig") as file:
        assets = json.load(file)
    targets = assets.get("targets", {})
    if TARGET_FRAMEWORK not in targets:
        fail(f"{assets_path} has no {TARGET_FRAMEWORK} target (targets: {', '.join(targets)})")
    folders = list(assets.get("packageFolders", {}))
    libraries = assets.get("libraries", {})
    packages = []
    # The project itself (bam.dll and its apphost) and the projects it references are bam's own.
    root_project = assets.get("project", {}).get("restore", {}).get("projectPath", "")
    first_party = set()
    if root_project:
        root_assembly = assembly_name(root_project)
        first_party.update([root_assembly + ".dll", root_assembly + ".exe", root_assembly])
    for key, entry in targets[TARGET_FRAMEWORK].items():
        name, version = key.split("/", 1)
        library = libraries.get(key, {})
        if entry.get("type") == "project":
            project = library.get("path", "")
            if root_project and project:
                project = os.path.normpath(os.path.join(os.path.dirname(root_project), project))
            first_party.add((assembly_name(project) if os.path.isfile(project) else name) + ".dll")
            continue
        files = []
        for group in (entry.get("runtime", {}), entry.get("native", {})):
            files.extend(posixpath.basename(asset) for asset in group if not asset.endswith("/_._"))
        for asset, properties in entry.get("resource", {}).items():
            files.append(properties.get("locale", "") + "/" + posixpath.basename(asset))
        files.extend(asset for asset in entry.get("runtimeTargets", {}) if not asset.endswith("/_._"))
        path = None
        for folder in folders:
            candidate = os.path.join(folder, library.get("path", f"{name.lower()}/{version.lower()}"))
            if os.path.isdir(candidate):
                path = candidate
                break
        if path is None:
            fail(f"{key} isn't in any package folder ({', '.join(folders)}); restore first")
        package = Package(name, version, path)
        package.assets = files
        packages.append(package)
    return packages, first_party


def shipped_binaries(nupkg_path):
    with zipfile.ZipFile(nupkg_path) as archive:
        names = archive.namelist()
        notices = None
        if NOTICES_NAME in names:
            notices = decode(archive.read(NOTICES_NAME))
    binaries = sorted(name[len(TOOL_ROOT):] for name in names
                      if name.startswith(TOOL_ROOT) and BINARY.search(name))
    return binaries, notices


def read_nuspec(package):
    nuspecs = [name for name in os.listdir(package.path) if name.lower().endswith(".nuspec")]
    if not nuspecs:
        fail(f"{package.name} {package.version} has no .nuspec in {package.path}")
    root = ElementTree.parse(os.path.join(package.path, nuspecs[0])).getroot()
    metadata = None
    for child in root:
        if child.tag.split("}")[-1] == "metadata":
            metadata = child
    if metadata is None:
        fail(f"{package.name}'s .nuspec has no metadata")
    license_file = ""
    for child in metadata:
        tag = child.tag.split("}")[-1]
        value = (child.text or "").strip()
        if tag == "license":
            if child.get("type") == "file":
                license_file = value
                package.license = "see " + value
            else:
                package.license = value
        elif tag == "licenseUrl":
            package.license_url = value
        elif tag == "projectUrl":
            package.project_url = value
        elif tag == "copyright":
            package.copyright = " ".join(value.split())
        elif tag == "authors":
            package.authors = value
        elif tag == "repository":
            url = child.get("url", "")
            commit = child.get("commit", "")
            package.repository = url + (f" (commit {commit})" if url and commit else "")
    return license_file


def package_texts(package, license_file):
    key = package.name.lower()
    skipped = PACKAGE_SKIPPED_TEXTS.get(key, {})
    extras = PACKAGE_EXTRA_TEXTS.get(key, ())
    found = []
    for directory, subdirs, files in os.walk(package.path):
        relative_dir = os.path.relpath(directory, package.path).replace(os.sep, "/")
        relative_dir = "" if relative_dir == "." else relative_dir + "/"
        subdirs[:] = sorted(d for d in subdirs if not (relative_dir + d + "/").lower().startswith(SKIP_DIRS))
        for name in sorted(files):
            relative = relative_dir + name
            if TEXT_NAME.match(name) or relative == license_file.replace("\\", "/") or relative in extras:
                found.append(relative)
    for relative in list(extras) + list(skipped):
        if relative not in found:
            fail(f"{package.name} {package.version} has no {relative}, which this script names for it; update "
                 f"PACKAGE_EXTRA_TEXTS or PACKAGE_SKIPPED_TEXTS")
    texts = []
    for relative in sorted(set(found) - set(skipped), key=str.lower):
        texts.append((f"{relative} in the {package.name} {package.version} package",
                      read_text(os.path.join(package.path, relative)),
                      is_own_license(key, relative)))
    return texts


def is_own_license(key, relative):
    """True when the text is the package's own license: a LICENSE, COPYING or EULA file, or one named in OWN_LICENSE_IN.
    A notice file (NOTICE, THIRD-PARTY-NOTICES, info.txt) lists other people's terms and doesn't count."""
    return bool(OWN_LICENSE_NAME.match(posixpath.basename(relative))) or relative in OWN_LICENSE_IN.get(key, ())


def committed_texts(package, texts_root):
    key = package.name.lower()
    folder = os.path.join(texts_root, key)
    required = REQUIRED_COMMITTED_TEXTS.get(key, ())
    present = os.listdir(folder) if os.path.isdir(folder) else []
    missing = [name for name in required if name not in present]
    if missing:
        fail(f"{package.name} {package.version} needs " + ", ".join(missing) + f" under bam/third-party/{key}/ "
             f"(REQUIRED_COMMITTED_TEXTS)")
    if not present:
        return []
    sources_path = os.path.join(folder, "SOURCES")
    if not os.path.isfile(sources_path):
        fail(f"{folder} has no SOURCES file naming where its texts come from")
    sources = {}
    version = None
    for line in read_text(sources_path).splitlines():
        line = line.strip()
        if not line or line.startswith("#"):
            continue
        name, separator, source = line.partition(" ")
        if not separator or not source.strip():
            fail(f"{sources_path}: '{line}' isn't '<file> <source>'")
        if name == "version":
            version = source.strip()
        else:
            sources[name] = source.strip()
    if version is None:
        fail(f"{sources_path} has no 'version <package version>' line saying which version its texts are for")
    if version != package.version:
        fail(f"{sources_path} is for {package.name} {version}, but {package.version} is restored: copy the texts "
             f"{package.version} points to, and update its version line")
    names = sorted(name for name in os.listdir(folder) if name != "SOURCES")
    texts = []
    for name in names:
        if name not in sources:
            fail(f"{sources_path} doesn't say where {name} comes from")
        texts.append((f"{sources[name]} (copied to bam/third-party/{key}/{name})",
                      read_text(os.path.join(folder, name)),
                      is_own_license(key, name)))
    for name in sources:
        if name not in names:
            fail(f"{sources_path} names {name}, which isn't in {folder}")
    return texts


def collect(assets_path, nupkg_path, texts_root):
    packages, first_party = load_assets(assets_path)
    binaries, packed_notices = shipped_binaries(nupkg_path)
    owners = {}
    for package in packages:
        for asset in package.assets:
            owners.setdefault(asset, []).append(package)
    unowned = [binary for binary in binaries if binary not in owners and binary not in first_party]
    if unowned:
        fail("no restored package or bam project owns these files in the package: " + ", ".join(unowned))
    shipped = [package for package in packages if package.assets]
    for package in shipped:
        package.shipped = list(package.assets)
    for package in shipped:
        license_file = read_nuspec(package)
        texts = package_texts(package, license_file) + committed_texts(package, texts_root)
        package.own_license = any(own for _, _, own in texts)
        package.texts = [(origin, text) for origin, text, _ in texts]
    shipped.sort(key=lambda p: p.name.lower())
    third_party = sorted(binary for binary in binaries if binary in owners)
    return shipped, third_party, packed_notices


def control_characters(text):
    """Line numbers and code points of control characters other than tab and newline (NUL, ESC, RTF leftovers...),
    which a terminal printing the file (bam license --third-party, bamtk#580) would act on, and of format characters
    (Unicode category Cf: bidi overrides, zero-width characters), which change how the text it prints reads."""
    found = []
    for number, line in enumerate(text.split("\n"), start=1):
        for character in line:
            if character != "\t" and unicodedata.category(character) in ("Cc", "Cf"):
                found.append(f"line {number}: U+{ord(character):04X}")
                break
    return found


def render(packages):
    numbers = {}
    order = []
    for package in packages:
        for origin, text in package.texts:
            if text not in numbers:
                numbers[text] = len(order) + 1
                order.append((origin, text))
    lines = [
        "bam-toolkit: third-party notices",
        "",
        "The bam-toolkit package includes files from the third-party NuGet packages listed below. Each entry names the",
        "files the package can contribute (a file a shared framework already provides is left out), the license its",
        ".nuspec declares, and the license and notice texts it carries; the texts follow the list. bam's own license is",
        "in LICENSE.",
        "",
        "Generated by bam/scripts/third_party_notices.py from bam's restore and the packed files (bamtk#573); don't edit",
        "it by hand.",
        "",
        RULE,
        "Packages",
        RULE,
    ]
    for package in packages:
        lines.append("")
        lines.append(f"{package.name} {package.version}")
        lines.append(FILES_LINE + ", ".join(sorted(package.shipped)))
        lines.append("Declared license: " + (package.license or "none declared"))
        if package.license_url:
            lines.append("License URL: " + package.license_url)
        if package.copyright:
            lines.append("Copyright: " + package.copyright)
        if package.authors:
            lines.append("Authors: " + package.authors)
        if package.project_url:
            lines.append("Project: " + package.project_url)
        if package.repository:
            lines.append("Repository: " + package.repository)
        if package.texts:
            refs = []
            for origin, text in package.texts:
                refs.append(f"[{numbers[text]}] {origin}")
            lines.append("Texts: " + refs[0])
            lines.extend("       " + ref for ref in refs[1:])
        else:
            lines.append("Texts: none in the package; see the declared license.")
    lines.append("")
    lines.append(RULE)
    lines.append("Texts")
    lines.append(RULE)
    for number, (origin, text) in enumerate(order, start=1):
        lines.append("")
        lines.append(SUBRULE)
        lines.append(f"[{number}] {origin}")
        lines.append(SUBRULE)
        lines.append("")
        lines.append(text.rstrip("\n"))
    return "\n".join(lines) + "\n"


def listed_files(notices):
    listed = set()
    for line in notices.splitlines():
        if line.startswith(FILES_LINE):
            listed.update(item.strip() for item in line[len(FILES_LINE):].split(","))
    return listed


def main(argv):
    parser = argparse.ArgumentParser(description=__doc__.split("\n")[0])
    parser.add_argument("mode", choices=["write", "check"])
    parser.add_argument("--package", required=True, help="the packed bam-toolkit .nupkg")
    parser.add_argument("--assets", default=DEFAULT_ASSETS)
    parser.add_argument("--notices", default=DEFAULT_NOTICES)
    parser.add_argument("--texts", default=DEFAULT_TEXTS)
    args = parser.parse_args(argv)

    packages, third_party, packed_notices = collect(args.assets, args.package, args.texts)
    expected = render(packages)
    controls = control_characters(expected)
    if controls:
        fail("a text holds control characters (" + "; ".join(controls[:5]) + "); commit a plain-text copy under "
             "bam/third-party/ and skip the file in PACKAGE_SKIPPED_TEXTS")
    unlicensed = [f"{package.name} {package.version}" for package in packages if not package.own_license]
    if args.mode == "write":
        with open(args.notices, "w", encoding="utf-8", newline="\n") as file:
            file.write(expected)
        print(f"wrote {args.notices}: {len(packages)} packages, {len(third_party)} files")
        for name in unlicensed:
            print(f"  no license text of its own for {name}: commit one under bam/third-party/ ('check' fails)")
        return 0

    problems = []
    if unlicensed:
        problems.append("no license text of their own (a notice file listing other people's terms doesn't count): "
                        + ", ".join(unlicensed) + "; commit each package's license under bam/third-party/<id>/")
    if packed_notices is None:
        problems.append(f"the package has no {NOTICES_NAME} at its root")
    else:
        missing = [binary for binary in third_party if binary not in listed_files(packed_notices)]
        if missing:
            problems.append(f"the packed {NOTICES_NAME} has no entry for: " + ", ".join(missing))
    committed = read_text(args.notices) if os.path.isfile(args.notices) else None
    if committed is None:
        problems.append(f"{args.notices} doesn't exist")
    else:
        if control_characters(committed):
            problems.append(f"{args.notices} holds control characters: " + "; ".join(control_characters(committed)[:5]))
        if packed_notices is not None and packed_notices != committed:
            problems.append(f"the packed {NOTICES_NAME} differs from {args.notices}")
        if committed != expected:
            problems.append(f"{args.notices} is stale: run 'python3 -I -B bam/scripts/third_party_notices.py write "
                            f"--package <nupkg>' and commit it")
    if problems:
        for problem in problems:
            print("FAIL: " + problem, file=sys.stderr)
        return 1
    print(f"{NOTICES_NAME}: {len(packages)} packages cover all {len(third_party)} third-party files in the package")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
