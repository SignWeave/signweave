"""Tests of release-notes.py. Run: python -m unittest discover -s .github/scripts"""
import importlib.util
import os
import unittest

spec = importlib.util.spec_from_file_location(
    "release_notes", os.path.join(os.path.dirname(os.path.abspath(__file__)), "release-notes.py"))
release_notes = importlib.util.module_from_spec(spec)
spec.loader.exec_module(release_notes)

CHANGELOG = """# Changelog

## [Unreleased]

## [1.0.0-beta.2] - 2026-01-02

What this version is about.

### Fixed

- `list(a. B)` works, e.g. `B` (#1, [the page](docs/a.md#b), addendum. Two). It did not, e.g. for a null. Now it does.
  - A detail. With more.

    And a paragraph of it.
- One sentence only

### Added

- Something! And why.

## [1.0.0-beta.1] - 2026-01-01

- Older
"""
AT_TAG = "https://github.com/SignWeave/signweave/blob/v1.0.0-beta.2"
FIRST = f"- `list(a. B)` works, e.g. `B` (#1, [the page]({AT_TAG}/docs/a.md#b), addendum. Two)."


class ReleaseNotesTests(unittest.TestCase):
    def test_a_section_that_fits_is_taken_as_it_is(self):
        written = release_notes.notes(CHANGELOG, "1.0.0-beta.2")
        self.assertTrue(written.startswith("What this version is about.\n\n### Fixed\n"))
        self.assertIn("And a paragraph of it.", written)
        self.assertNotIn("Older", written)
        self.assertNotIn("shortened", written)

    def test_links_into_the_repository_lead_to_the_tag(self):
        self.assertIn(f"[the page]({AT_TAG}/docs/a.md#b)", release_notes.notes(CHANGELOG, "1.0.0-beta.2"))

    def test_a_longer_section_loses_the_nested_points_first(self):
        whole = release_notes.notes(CHANGELOG, "1.0.0-beta.2")
        long = CHANGELOG.replace("And a paragraph of it.", "And a paragraph of it. " + "x" * 500)
        written = release_notes.notes(long, "1.0.0-beta.2", limit=len(whole) + 200)
        self.assertIn(f"({AT_TAG}/CHANGELOG.md)", written)
        self.assertIn("It did not, e.g. for a null. Now it does.\n- One sentence only\n", written)
        self.assertNotIn("A detail", written)
        self.assertNotIn("And a paragraph", written)

    def test_then_every_entry_keeps_its_first_sentence(self):
        long = CHANGELOG.replace("Now it does.", "Now it does. " + "x" * 2000)
        written = release_notes.notes(long, "1.0.0-beta.2", limit=1000)
        self.assertIn(f"{FIRST}\n- One sentence only\n", written)
        self.assertIn("### Added\n\n- Something!\n", written)

    def test_notes_that_do_not_fit_at_all_are_an_error(self):
        with self.assertRaisesRegex(ValueError, "GitHub accepts 100"):
            release_notes.notes(CHANGELOG, "1.0.0-beta.2", limit=100)

    def test_a_missing_or_empty_section_is_an_error(self):
        for version in ("1.0.0-beta.3", "1.0.0-beta", "Unreleased"):
            with self.subTest(version), self.assertRaisesRegex(ValueError, "no section"):
                release_notes.notes(CHANGELOG, version)

    def test_the_version_in_the_repository_has_notes_that_fit(self):
        version = release_notes.version_of(release_notes.read("Directory.Build.props"))
        written = release_notes.notes(release_notes.read("CHANGELOG.md"), version)
        self.assertLessEqual(len(written.encode()), release_notes.LIMIT)


if __name__ == "__main__":
    unittest.main()
