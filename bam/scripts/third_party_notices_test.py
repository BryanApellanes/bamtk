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
        self.saved = (third_party_notices.PACKAGE_EXTRA_TEXTS, third_party_notices.PACKAGE_SKIPPED_TEXTS,
                      third_party_notices.OWN_LICENSE_IN, third_party_notices.REQUIRED_COMMITTED_TEXTS)
        third_party_notices.REQUIRED_COMMITTED_TEXTS = {}
        third_party_notices.PACKAGE_EXTRA_TEXTS = {}
        third_party_notices.PACKAGE_SKIPPED_TEXTS = {}
        third_party_notices.OWN_LICENSE_IN = {}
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
            file.write("# fixture\nversion 2.0.0\nCOPYING https://example.invalid/beta/COPYING\n")
        self.binaries = ["Alpha.dll", "Beta.dll", "Shared.dll", "bam.dll"]
        f.pack(self.binaries, None)
        code, output = f.run("write")
        self.assertEqual(code, 0, output)
        f.pack(self.binaries, f.read_notices())

    def tearDown(self):
        (third_party_notices.PACKAGE_EXTRA_TEXTS, third_party_notices.PACKAGE_SKIPPED_TEXTS,
         third_party_notices.OWN_LICENSE_IN, third_party_notices.REQUIRED_COMMITTED_TEXTS) = self.saved
        shutil.rmtree(self.root)

    def add_and_write(self, name, files, binaries=None):
        """Adds a package that ships name.dll, writes and packs; returns write's exit code and output."""
        f = self.fixture
        f.package(name, "1.0.0", [name + ".dll"], "<license type=\"expression\">MIT</license>", files)
        f.write_assets()
        self.binaries = self.binaries + [name + ".dll"] + (binaries or [])
        f.pack(self.binaries, None)
        code, output = f.run("write")
        if code == 0:
            f.pack(self.binaries, f.read_notices())
        return code, output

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


    def test_check_fails_on_a_package_with_only_a_third_party_notice(self):
        code, output = self.add_and_write("NoticeOnly", {"THIRD-PARTY-NOTICES.TXT": "Other people's terms\n"})
        self.assertEqual(code, 0, output)
        self.assertIn("no license text of its own for NoticeOnly 1.0.0", output)
        code, output = self.fixture.run("check")
        self.assertEqual(code, 1, output)
        self.assertIn("no license text of their own", output)
        self.assertIn("NoticeOnly 1.0.0", output)

    def test_check_fails_on_a_package_with_no_text(self):
        code, output = self.add_and_write("Bare", {})
        self.assertEqual(code, 0, output)
        code, output = self.fixture.run("check")
        self.assertEqual(code, 1, output)
        self.assertIn("Bare 1.0.0", output)

    def test_a_named_own_license_counts(self):
        third_party_notices.OWN_LICENSE_IN = {"named": ("NOTICE.txt",)}
        code, output = self.add_and_write("Named", {"NOTICE.txt": "Named's own license\n"})
        self.assertEqual(code, 0, output)
        code, output = self.fixture.run("check")
        self.assertEqual(code, 0, output)

    def test_an_extra_package_text_is_included(self):
        third_party_notices.PACKAGE_EXTRA_TEXTS = {"driver": ("info.txt",)}
        code, output = self.add_and_write("Driver", {"LICENSE.txt": "Driver license\n",
                                                     "info.txt": "Kerberos notice\n", "README.md": "not this\n"})
        self.assertEqual(code, 0, output)
        notices = self.fixture.read_notices()
        self.assertIn("Kerberos notice", notices)
        self.assertIn("info.txt in the Driver 1.0.0 package", notices)
        self.assertNotIn("not this", notices)
        code, output = self.fixture.run("check")
        self.assertEqual(code, 0, output)

    def test_a_named_extra_text_that_is_missing_fails(self):
        third_party_notices.PACKAGE_EXTRA_TEXTS = {"driver": ("info.txt",)}
        code, output = self.add_and_write("Driver", {"LICENSE.txt": "Driver license\n"})
        self.assertEqual(code, 2, output)
        self.assertIn("has no info.txt", output)

    def test_control_characters_are_refused(self):
        code, output = self.add_and_write("Rtf", {"LICENSE.txt": "Rtf license\n",
                                                  "ThirdPartyNotices.rtf": "{\\rtf1 notices}\x00\n"})
        self.assertEqual(code, 2, output)
        self.assertIn("control characters", output)
        self.assertIn("U+0000", output)

    def test_a_skipped_text_is_left_out(self):
        third_party_notices.PACKAGE_SKIPPED_TEXTS = {"rtf": {"ThirdPartyNotices.rtf": "RTF"}}
        code, output = self.add_and_write("Rtf", {"LICENSE.txt": "Rtf license\n",
                                                  "ThirdPartyNotices.rtf": "{\\rtf1 notices}\x00\n"})
        self.assertEqual(code, 0, output)
        self.assertNotIn("rtf1", self.fixture.read_notices())

    def test_another_projects_license_does_not_count_as_the_packages_own(self):
        code, output = self.add_and_write("Yaml", {"LICENSE-libyaml": "libyaml's license\n"})
        self.assertEqual(code, 0, output)
        self.assertIn("no license text of its own for Yaml 1.0.0", output)
        code, output = self.fixture.run("check")
        self.assertEqual(code, 1, output)
        self.assertIn("Yaml 1.0.0", output)

    def test_a_license_with_an_extension_counts(self):
        code, output = self.add_and_write("Dotted", {"LICENSE.md": "Dotted's license\n"})
        self.assertEqual(code, 0, output)
        code, output = self.fixture.run("check")
        self.assertEqual(code, 0, output)

    def test_format_characters_are_refused(self):
        code, output = self.add_and_write("Bidi", {"LICENSE.txt": "Bidi \u202elicense\n"})
        self.assertEqual(code, 2, output)
        self.assertIn("U+202E", output)

    def test_a_required_committed_text_that_is_present_passes(self):
        third_party_notices.REQUIRED_COMMITTED_TEXTS = {"beta": ("COPYING",)}
        code, output = self.fixture.run("check")
        self.assertEqual(code, 0, output)

    def test_a_required_committed_text_that_is_deleted_fails(self):
        f = self.fixture
        third_party_notices.REQUIRED_COMMITTED_TEXTS = {"beta": ("COPYING", "embedded-notice.txt")}
        code, output = f.run("check")
        self.assertEqual(code, 2, output)
        self.assertIn("needs embedded-notice.txt under bam/third-party/beta/", output)

    def test_a_required_committed_folder_that_is_deleted_fails(self):
        f = self.fixture
        third_party_notices.REQUIRED_COMMITTED_TEXTS = {"alpha": ("embedded-notice.txt",)}
        code, output = f.run("check")
        self.assertEqual(code, 2, output)
        self.assertIn("Alpha 1.0.0 needs embedded-notice.txt", output)

    def test_check_fails_on_control_characters_in_the_committed_file(self):
        f = self.fixture
        with open(f.notices, "a", encoding="utf-8") as file:
            file.write("\x1b[31m\n")
        code, output = f.run("check")
        self.assertEqual(code, 1, output)
        self.assertIn("U+001B", output)

    def test_a_committed_text_for_another_version_fails(self):
        f = self.fixture
        with open(os.path.join(f.texts, "beta", "SOURCES"), "w", encoding="utf-8") as file:
            file.write("version 1.9.0\nCOPYING https://example.invalid/beta/COPYING\n")
        code, output = f.run("check")
        self.assertEqual(code, 2, output)
        self.assertIn("is for Beta 1.9.0, but 2.0.0 is restored", output)

    def test_a_versioned_shared_library_is_checked(self):
        f = self.fixture
        f.pack(self.binaries + ["runtimes/linux-x64/native/libstray.so.1"], f.read_notices())
        code, output = f.run("check")
        self.assertEqual(code, 2, output)
        self.assertIn("libstray.so.1", output)


if __name__ == "__main__":
    unittest.main()
