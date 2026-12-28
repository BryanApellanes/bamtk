"""Unit tests for third_party_notices.py against a fixture restore and package (bamtk#573).

Run: python3 -I -B bam/scripts/third_party_notices_test.py
"""
import contextlib
import io
import json
import os
import shutil
import sys
import tempfile
import unittest
import zipfile

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import third_party_notices  # noqa: E402

NUSPEC = """<?xml version="1.0" encoding="utf-8"?>
<package xmlns="http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd">
  <metadata>
    <id>{name}</id>
    <version>{version}</version>
    <authors>Fixture Authors</authors>
    {license}
    <projectUrl>https://example.invalid/{name}</projectUrl>
    <copyright>Copyright (c) Fixture</copyright>
  </metadata>
</package>
"""


class Fixture:
    def __init__(self, root):
        self.root = root
        self.packages = os.path.join(root, "packages")
        self.texts = os.path.join(root, "third-party")
        self.assets = os.path.join(root, "project.assets.json")
        self.notices = os.path.join(root, "THIRD-PARTY-NOTICES.txt")
        self.nupkg = os.path.join(root, "bam-toolkit.nupkg")
        os.makedirs(self.texts)
        self.target = {}
        self.libraries = {}

    def package(self, name, version, runtime, license_xml, files):
        path = os.path.join(self.packages, name.lower(), version)
        os.makedirs(path)
        with open(os.path.join(path, name.lower() + ".nuspec"), "w", encoding="utf-8") as file:
            file.write(NUSPEC.format(name=name, version=version, license=license_xml))
        for relative, text in files.items():
            os.makedirs(os.path.dirname(os.path.join(path, relative)), exist_ok=True)
            with open(os.path.join(path, relative), "w", encoding="utf-8", newline="") as file:
                file.write(text)
        key = f"{name}/{version}"
        self.target[key] = {"type": "package", "runtime": {f"lib/net8.0/{dll}": {} for dll in runtime}}
        self.libraries[key] = {"type": "package", "path": f"{name.lower()}/{version}"}

    def project(self, name):
        self.target[f"{name}/1.0.0"] = {"type": "project", "runtime": {f"bin/placeholder/{name}.dll": {}}}

    def write_assets(self):
        with open(self.assets, "w", encoding="utf-8") as file:
            json.dump({"targets": {"net10.0": self.target}, "libraries": self.libraries,
                       "packageFolders": {self.packages + os.sep: {}}}, file)

    def pack(self, binaries, notices):
        with zipfile.ZipFile(self.nupkg, "w") as archive:
            for binary in binaries:
                archive.writestr("tools/net10.0/any/" + binary, b"MZ")
            if notices is not None:
                archive.writestr("THIRD-PARTY-NOTICES.txt", notices)

    def run(self, mode):
        out = io.StringIO()
        err = io.StringIO()
        with contextlib.redirect_stdout(out), contextlib.redirect_stderr(err):
            try:
                code = third_party_notices.main([mode, "--package", self.nupkg, "--assets", self.assets,
                                                 "--notices", self.notices, "--texts", self.texts])
            except SystemExit as exit_:
                err.write(str(exit_.code))
                code = 2
        return code, out.getvalue() + err.getvalue()

    def read_notices(self):
        with open(self.notices, encoding="utf-8") as file:
            return file.read()


class ThirdPartyNoticesTest(unittest.TestCase):
    def setUp(self):
        self.root = tempfile.mkdtemp()
        self.fixture = Fixture(self.root)
        f = self.fixture
        f.package("Alpha", "1.0.0", ["Alpha.dll"], "<license type=\"expression\">MIT</license>",
                  {"LICENSE.txt": "MIT License\r\n\r\nCopyright (c) Alpha\r\n", "lib/net8.0/LICENSE.txt": "not this"})
        f.package("Beta", "2.0.0", ["Beta.dll"], "<licenseUrl>https://example.invalid/beta</licenseUrl>", {})
        f.package("Shared", "3.0.0", ["Shared.dll"], "<license type=\"expression\">MIT</license>",
                  {"LICENSE.txt": "MIT License\n\nCopyright (c) Alpha\n"})
        f.package("Unshipped", "1.0.0", ["_._"], "<license type=\"expression\">MIT</license>", {})
        f.package("Framework", "1.0.0", ["Framework.dll"], "<license type=\"expression\">MIT</license>",
                  {"LICENSE.txt": "MIT License\n\nCopyright (c) Framework\n"})
        f.project("bam")
        f.write_assets()
        beta = os.path.join(f.texts, "beta")
        os.makedirs(beta)
        with open(os.path.join(beta, "COPYING"), "w", encoding="utf-8") as file:
            file.write("Beta notice\n")
        with open(os.path.join(beta, "SOURCES"), "w", encoding="utf-8") as file:
            file.write("# fixture\nCOPYING https://example.invalid/beta/COPYING\n")
        self.binaries = ["Alpha.dll", "Beta.dll", "Shared.dll", "bam.dll"]
        f.pack(self.binaries, None)
        code, output = f.run("write")
        self.assertEqual(code, 0, output)
        f.pack(self.binaries, f.read_notices())

    def tearDown(self):
        shutil.rmtree(self.root)

    def test_write_lists_shipped_packages_with_their_texts(self):
        notices = self.fixture.read_notices()
        self.assertIn("Alpha 1.0.0\nFiles: Alpha.dll\nDeclared license: MIT", notices)
        self.assertIn("Copyright (c) Alpha", notices)
        self.assertIn("Beta notice", notices)
        self.assertIn("https://example.invalid/beta/COPYING", notices)
        self.assertNotIn("Unshipped", notices)
        # A package whose file the build host's shared framework provides is listed all the same, so the file is
        # the same on every host.
        self.assertIn("Framework 1.0.0\nFiles: Framework.dll", notices)
        self.assertNotIn("bam.dll", notices)
        self.assertNotIn("not this", notices)
        self.assertNotIn("\r", notices)

    def test_a_shared_text_is_printed_once(self):
        notices = self.fixture.read_notices()
        self.assertEqual(notices.count("MIT License\n\nCopyright (c) Alpha"), 1)
        self.assertIn("Texts: [1] LICENSE.txt in the Shared 3.0.0 package", notices)

    def test_check_passes_on_a_current_file(self):
        code, output = self.fixture.run("check")
        self.assertEqual(code, 0, output)

    def test_check_fails_on_a_missing_entry(self):
        f = self.fixture
        broken = f.read_notices().replace("Files: Beta.dll\n", "")
        f.pack(self.binaries, broken)
        with open(f.notices, "w", encoding="utf-8") as file:
            file.write(broken)
        code, output = f.run("check")
        self.assertEqual(code, 1, output)
        self.assertIn("has no entry for: Beta.dll", output)
        self.assertIn("is stale", output)

    def test_check_fails_when_the_package_has_no_notices(self):
        f = self.fixture
        f.pack(self.binaries, None)
        code, output = f.run("check")
        self.assertEqual(code, 1, output)
        self.assertIn("has no THIRD-PARTY-NOTICES.txt", output)

    def test_check_fails_on_a_stale_file(self):
        f = self.fixture
        with open(os.path.join(f.texts, "beta", "COPYING"), "w", encoding="utf-8") as file:
            file.write("Beta notice, changed\n")
        code, output = f.run("check")
        self.assertEqual(code, 1, output)
        self.assertIn("is stale", output)

    def test_a_file_no_package_owns_fails(self):
        f = self.fixture
        f.pack(self.binaries + ["Stray.dll"], f.read_notices())
        code, output = f.run("check")
        self.assertEqual(code, 2, output)
        self.assertIn("Stray.dll", output)

    def test_a_committed_text_without_a_source_fails(self):
        f = self.fixture
        with open(os.path.join(f.texts, "beta", "EXTRA"), "w", encoding="utf-8") as file:
            file.write("x\n")
        code, output = f.run("check")
        self.assertEqual(code, 2, output)
        self.assertIn("doesn't say where EXTRA comes from", output)


if __name__ == "__main__":
    unittest.main()
