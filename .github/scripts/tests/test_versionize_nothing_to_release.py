"""Tests for versionize-nothing-to-release.sh. Run: python3 -m unittest discover -s .github/scripts/tests"""
from pathlib import Path
import subprocess
import unittest

SCRIPT = Path(__file__).resolve().parents[1] / "versionize-nothing-to-release.sh"


def nothing_to_release(output):
    result = subprocess.run(["bash", str(SCRIPT)], input=output, text=True, capture_output=True)
    return result.returncode == 0


class NothingToReleaseTests(unittest.TestCase):
    def test_insignificant_commits(self):
        self.assertTrue(nothing_to_release("Version was not affected by commits since last release (2.3.0-alpha.2)\n"))

    def test_prerelease_right_after_stable_release(self):
        # The message Versionize printed on PR #207 after the 2.3.0 back-merge.
        self.assertTrue(nothing_to_release(
            "Semantic versioning conflict: the next version 2.3.0-alpha.0 would be lower than the current version "
            "2.3.0. This can be caused by using a wrong pre-release label or release as version\n"))

    def test_conflict_with_a_different_version_is_an_error(self):
        self.assertFalse(nothing_to_release(
            "Semantic versioning conflict: the next version 2.2.0-alpha.0 would be lower than the current version "
            "2.3.0. This can be caused by using a wrong pre-release label or release as version\n"))

    def test_other_failure_is_an_error(self):
        self.assertFalse(nothing_to_release("error: could not read CHANGELOG.md\n"))

    def test_empty_output_is_an_error(self):
        self.assertFalse(nothing_to_release(""))


if __name__ == "__main__":
    unittest.main()
