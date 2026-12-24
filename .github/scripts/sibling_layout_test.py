"""Unit tests for sibling_layout.py's reference parsing (bamtk#444). Offline: no git, no network.

Usage: python sibling_layout_test.py   (exits non-zero on any failure)
"""
import os
import sys
import tempfile
import unittest

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import sibling_layout  # noqa: E402


class ReferencesOf(unittest.TestCase):
    def setUp(self):
        self.root = tempfile.mkdtemp()
        self.project_dir = os.path.join(self.root, "bam.useraccounts", "bam.useraccounts.web")
        os.makedirs(self.project_dir)

    def write(self, *includes):
        project = os.path.join(self.project_dir, "bam.useraccounts.web.csproj")
        lines = "\n".join(f'    <ProjectReference Include="{include}" />' for include in includes)
        with open(project, "w", encoding="utf-8") as file:
            file.write(f"<Project>\n  <ItemGroup>\n{lines}\n  </ItemGroup>\n</Project>\n")
        return project

    def expected(self, *parts):
        return os.path.normpath(os.path.join(self.root, *parts))

    def test_relative_sibling_reference(self):
        project = self.write(r"..\..\bam.base\bam.base\bam.base.csproj")
        self.assertEqual(sibling_layout.references_of(project, self.root),
                         [self.expected("bam.base", "bam.base", "bam.base.csproj")])

    def test_framework_root_reference_resolves_to_the_layout_root(self):
        project = self.write(r"$(BamFrameworkRoot)bam.protocol\bam.protocol\bam.protocol.csproj")
        self.assertEqual(sibling_layout.references_of(project, self.root),
                         [self.expected("bam.protocol", "bam.protocol", "bam.protocol.csproj")])

    def test_forward_slashes_and_mixed_references(self):
        project = self.write("$(BamFrameworkRoot)bam.test/bam.test/bam.test.csproj",
                             r"..\bam.useraccounts\bam.useraccounts.csproj")
        self.assertEqual(sibling_layout.references_of(project, self.root),
                         [self.expected("bam.test", "bam.test", "bam.test.csproj"),
                          self.expected("bam.useraccounts", "bam.useraccounts", "bam.useraccounts.csproj")])

    def test_an_unknown_property_is_refused_by_name(self):
        project = self.write(r"$(SomeOtherRoot)bam.base\bam.base\bam.base.csproj")
        with self.assertRaises(SystemExit) as raised:
            sibling_layout.references_of(project, self.root)
        self.assertIn("$(SomeOtherRoot)", str(raised.exception.code))


if __name__ == "__main__":
    unittest.main()
