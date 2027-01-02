# This Source Code Form is subject to the terms of the Mozilla Public
# License, v. 2.0. If a copy of the MPL was not distributed with this
# file, You can obtain one at https://mozilla.org/MPL/2.0/.

"""Tests for the repository checks: each check must fail on a faulty case."""

import subprocess
import sys
import tempfile
import unittest
from pathlib import Path

SCRIPTS = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(SCRIPTS))

import check_headers
import check_links
import check_pr
import check_terms

HEADER_SLASH = (
    "// This Source Code Form is subject to the terms of the Mozilla Public\n"
    "// License, v. 2.0. If a copy of the MPL was not distributed with this\n"
    "// file, You can obtain one at https://mozilla.org/MPL/2.0/.\n"
)
HEADER_XML = (
    "<!--\n"
    "  This Source Code Form is subject to the terms of the Mozilla Public\n"
    "  License, v. 2.0. If a copy of the MPL was not distributed with this\n"
    "  file, You can obtain one at https://mozilla.org/MPL/2.0/.\n"
    "-->\n"
)


class TempRepo(unittest.TestCase):
    """Base class: a scratch directory used as the repository root."""

    def setUp(self):
        self._tmp = tempfile.TemporaryDirectory()
        self.root = Path(self._tmp.name)

    def tearDown(self):
        self._tmp.cleanup()

    def write(self, name: str, text: str) -> Path:
        path = self.root / name
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(text, encoding="utf-8", newline="\n")
        return path


class HeaderTests(TempRepo):
    def test_accepts_slash_comment_header(self):
        self.write("src/A.cs", HEADER_SLASH + "class A {}\n")
        self.assertEqual(check_headers.check(self.root), [])

    def test_accepts_xml_comment_header_after_declaration(self):
        self.write("Directory.Build.props", '<?xml version="1.0"?>\n' + HEADER_XML + "<Project />\n")
        self.assertEqual(check_headers.check(self.root), [])

    def test_rejects_missing_header(self):
        self.write("src/A.cs", "class A {}\n")
        self.assertEqual(len(check_headers.check(self.root)), 1)

    def test_rejects_altered_header(self):
        self.write("src/A.cs", HEADER_SLASH.replace("2.0", "1.1") + "class A {}\n")
        self.assertEqual(len(check_headers.check(self.root)), 1)

    def test_rejects_header_far_from_the_top(self):
        self.write("src/A.cs", "\n" * 30 + HEADER_SLASH)
        self.assertEqual(len(check_headers.check(self.root)), 1)

    def test_covers_every_source_extension(self):
        for ext in (".proto", ".props", ".targets", ".py", ".sh", ".ps1"):
            self.write(f"x/file{ext}", "content\n")
        self.assertEqual(len(check_headers.check(self.root)), 6)

    def test_ignores_other_files_and_build_output(self):
        self.write("README.md", "text\n")
        self.write("src/obj/Generated.cs", "class G {}\n")
        self.assertEqual(check_headers.check(self.root), [])


class TermsTests(TempRepo):
    def setUp(self):
        super().setUp()
        self.terms = check_terms.load_terms()
        self.assertTrue(self.terms)

    def test_detects_each_term_ignoring_case(self):
        for term in self.terms:
            with self.subTest(term=term):
                self.assertTrue(check_terms.check_text(f"see {term.upper()} here", self.terms))
                self.assertTrue(check_terms.check_text(f"see {term.lower()} here", self.terms))

    def test_accepts_clean_text(self):
        self.assertEqual(check_terms.check_text("A voxel engine.\n", self.terms), [])

    def test_repository_scan_reports_file_and_line(self):
        self.write("docs/a.md", f"clean\nmentions {self.terms[0]}\n")
        errors = check_terms.check_repository(self.root, terms=self.terms)
        self.assertEqual(len(errors), 1)
        self.assertIn("docs/a.md:2", errors[0])

    def test_repository_scan_checks_file_names(self):
        self.write(f"docs/{self.terms[0]}.md", "clean\n")
        self.assertEqual(len(check_terms.check_repository(self.root, terms=self.terms)), 1)

    def test_terms_file_is_excluded(self):
        config = self.write("config/terms.txt", "\n".join(self.terms))
        errors = check_terms.check_repository(self.root, terms_file=config, terms=self.terms)
        self.assertEqual(errors, [])


class LinkTests(TempRepo):
    def test_accepts_valid_links_and_anchors(self):
        self.write("docs/a.md", "# A\n\n[b](b.md) [section](b.md#second-part) [top](#a)\n")
        self.write("docs/b.md", "# B\n\n## Second part\n")
        self.assertEqual(check_links.check(self.root), [])

    def test_rejects_missing_file(self):
        self.write("docs/a.md", "# A\n\n[b](missing.md)\n")
        self.assertEqual(len(check_links.check(self.root)), 1)

    def test_rejects_unknown_anchor(self):
        self.write("docs/a.md", "# A\n\n[x](#nowhere)\n")
        self.assertEqual(len(check_links.check(self.root)), 1)

    def test_rejects_unknown_anchor_in_other_file(self):
        self.write("docs/a.md", "# A\n\n[x](b.md#nowhere)\n")
        self.write("docs/b.md", "# B\n")
        self.assertEqual(len(check_links.check(self.root)), 1)

    def test_ignores_external_links_and_code(self):
        self.write(
            "docs/a.md",
            "# A\n\n[web](https://example.com/x) [mail](mailto:a@b.c)\n"
            "`[no](nothing.md)`\n\n```\n[no](nothing.md)\n```\n",
        )
        self.assertEqual(check_links.check(self.root), [])

    def test_rejects_broken_reference_definition(self):
        self.write("docs/a.md", "# A\n\n[ref]: missing.md\n")
        self.assertEqual(len(check_links.check(self.root)), 1)

    def test_rejects_link_whose_text_spans_two_lines(self):
        self.write("docs/a.md", "# A\n\nSee [the other\npage](missing.md).\n")
        self.assertEqual(check_links.check(self.root), ["docs/a.md:4: broken link 'missing.md'"])


class RepositoryLinkTests(TempRepo):
    """Links to another repository, checked against a clone of it."""

    PAGES = "https://github.com/Example/pages"

    def setUp(self):
        super().setUp()
        self.write("pages/guide.md", "# Guide\n\n## First step\n")
        self.write("pages/src/Widget.cs", "class Widget {}\n")

    def check(self):
        return check_links.check(self.root / "code", {"Example/pages": self.root / "pages"})

    def test_accepts_files_folders_and_anchors(self):
        self.write(
            "code/a.md",
            f"[a]({self.PAGES}/blob/main/guide.md) [b]({self.PAGES}/blob/main/guide.md#first-step)\n"
            f"[c]({self.PAGES}/tree/main/src) [d]({self.PAGES}/blob/main/src/Widget.cs#L1)\n"
            f"[e]({self.PAGES}) [f]({self.PAGES}/tree/main)\n",
        )
        self.assertEqual(self.check(), [])

    def test_rejects_missing_file(self):
        self.write("code/a.md", f"[a]({self.PAGES}/blob/main/missing.md)\n")
        self.assertEqual(self.check(), [f"a.md:1: broken link '{self.PAGES}/blob/main/missing.md'"])

    def test_rejects_unknown_anchor(self):
        self.write("code/a.md", f"[a]({self.PAGES}/blob/main/guide.md#nowhere)\n")
        self.assertIn("unknown anchor '#nowhere'", self.check()[0])

    def test_ignores_the_case_of_the_repository(self):
        self.write("code/a.md", "[a](https://github.com/example/Pages/blob/main/missing.md)\n")
        self.assertEqual(len(self.check()), 1)

    def test_ignores_other_repositories_and_other_branches(self):
        self.write(
            "code/a.md",
            "[a](https://github.com/Example/other/blob/main/missing.md)\n"
            f"[b]({self.PAGES}/blob/v1/missing.md)\n",
        )
        self.assertEqual(self.check(), [])

    def test_checks_the_text_of_source_files(self):
        self.write(
            "code/a.cs",
            f"// See {self.PAGES}/blob/main/guide.md.\n"
            f'const string Help = "{self.PAGES}/blob/main/guide.md#";\n'
            f"// See {self.PAGES}/blob/main/missing.md.\n",
        )
        self.assertEqual(self.check(), [f"a.cs:3: broken link '{self.PAGES}/blob/main/missing.md'"])


class PullRequestTests(TempRepo):
    scopes = {"Core", "nBlocks", "Sdk", "Cli"}

    def check(self, title):
        return check_pr.check_title(title, self.scopes)

    def test_accepts_valid_titles(self):
        for title in (
            "feat(nBlocks): add block states",
            "fix(Core)!: reject cyclic dependencies",
            "chore: bootstrap repository",
            "ci: run link checks",
        ):
            with self.subTest(title=title):
                self.assertEqual(self.check(title), [])

    def test_rejects_unknown_type(self):
        self.assertTrue(self.check("feature: add block states"))

    def test_rejects_unknown_scope(self):
        self.assertTrue(self.check("feat(Nowhere): add block states"))

    def test_rejects_missing_description(self):
        self.assertTrue(self.check("feat(Core):"))
        self.assertTrue(self.check("add block states"))

    def test_rejects_uppercase_initial_and_final_period(self):
        self.assertTrue(self.check("feat(Core): Add block states"))
        self.assertTrue(self.check("feat(Core): add block states."))

    def test_rejects_long_title(self):
        self.assertTrue(self.check("feat(Core): " + "a" * 70))

    def test_scopes_come_from_existing_folders(self):
        (self.root / "src" / "nBlocks").mkdir(parents=True)
        (self.root / "tools" / "Nobara.Sdk").mkdir(parents=True)
        (self.root / "tools" / "Nobara.ResourceCompiler").mkdir(parents=True)
        self.assertEqual(check_pr.known_scopes(self.root), {"nBlocks", "Sdk", "ResourceCompiler"})

    def test_no_scope_is_known_without_folders(self):
        self.assertEqual(check_pr.known_scopes(self.root), set())


class RootOptionTests(TempRepo):
    """The scripts of this repository, run on another one with `--root`."""

    def run_script(self, script: str, *args: str) -> subprocess.CompletedProcess:
        return subprocess.run(
            [sys.executable, str(SCRIPTS / script), "--root", str(self.root), *args],
            capture_output=True,
            encoding="utf-8",
        )

    def assert_result(self, code: int, text: str, script: str, *args: str):
        result = self.run_script(script, *args)
        self.assertEqual(result.returncode, code, result.stdout + result.stderr)
        self.assertIn(text, result.stdout + result.stderr)

    def test_headers(self):
        self.write("src/A.cs", HEADER_SLASH + "class A {}\n")
        self.assert_result(0, "OK", "check_headers.py")
        self.write("src/B.cs", "class B {}\n")
        self.assert_result(1, "src/B.cs: missing", "check_headers.py")

    def test_links(self):
        self.write("README.md", "# A\n\n[a](#a)\n")
        self.assert_result(0, "OK", "check_links.py")
        self.write("docs/b.md", "[b](missing.md)\n")
        self.assert_result(1, "docs/b.md:1: broken link", "check_links.py")

    def test_links_to_a_clone(self):
        self.write("README.md", "[a](https://github.com/Example/pages/blob/main/a.md)\n")
        pages = self.root / "pages"
        pages.mkdir()
        self.assert_result(0, "OK", "check_links.py")
        self.assert_result(1, "broken link", "check_links.py", "--clone", f"Example/pages={pages}")
        (pages / "a.md").write_text("# A\n", encoding="utf-8")
        self.assert_result(0, "OK", "check_links.py", "--clone", f"Example/pages={pages}")
        self.assert_result(2, "does not exist", "check_links.py", "--clone", "Example/pages=nowhere")
        self.assert_result(2, "must look like", "check_links.py", "--clone", "pages")

    def test_terms_of_the_engine_apply_without_a_list(self):
        term = check_terms.load_terms()[0]
        self.write("README.md", "clean\n")
        self.assert_result(0, "OK", "check_terms.py")
        self.write("README.md", f"{term}\n")
        self.assert_result(1, "README.md:1: forbidden term", "check_terms.py")

    def test_terms_of_the_repository_replace_those_of_the_engine(self):
        self.write(".github/scripts/forbidden-terms.txt", "sprocket\n")
        self.write("README.md", f"{check_terms.load_terms()[0]}\n")
        self.assert_result(0, "OK", "check_terms.py")
        self.write("README.md", "a Sprocket\n")
        self.assert_result(1, "forbidden term 'sprocket'", "check_terms.py")
        self.assert_result(1, "forbidden term 'sprocket'", "check_pr.py", "--title", "feat: add a sprocket")

    def test_pull_request_scopes(self):
        self.assert_result(0, "OK", "check_pr.py", "--title", "feat(Cli): add a widget")
        (self.root / "src" / "Widgets").mkdir(parents=True)
        self.assert_result(0, "OK", "check_pr.py", "--title", "feat(Widgets): add a widget")
        self.assert_result(1, "unknown scope 'Cli'", "check_pr.py", "--title", "feat(Cli): add a widget")

    def test_folder_that_a_repository_above_ignores(self):
        subprocess.run(["git", "init", "-q", str(self.root)], check=True)
        self.write(".gitignore", "kit/\n")
        self.write("kit/src/B.cs", "class B {}\n")
        self.root = self.root / "kit"
        self.assert_result(1, "src/B.cs: missing", "check_headers.py")

    def test_pull_request_text(self):
        self.write(".github/scripts/forbidden-terms.txt", "sprocket\n")
        body = str(self.write("body.md", "a sprocket\n"))
        self.assert_result(1, "description: line 1", "check_pr.py", "--title", "feat: add a widget", "--body-file", body)
        self.assert_result(1, "line 1", "check_terms.py", "--text-file", body)

    def test_missing_folder(self):
        self.root = self.root / "missing"
        self.assert_result(2, "does not exist", "check_headers.py")


if __name__ == "__main__":
    unittest.main()
