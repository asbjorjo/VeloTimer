"""Tests for merge-hotfix-files.py. Run: python3 -m unittest discover -s .github/scripts/tests"""
from pathlib import Path
import os
import subprocess
import sys
import tempfile
import unittest

SCRIPT = Path(__file__).resolve().parents[1] / "merge-hotfix-files.py"
APP_HOST = "src/AppHost/VeloTime.AppHost.csproj"
COMMON = "src/Module.Common/VeloTime.Module.Common.csproj"
CHART = "charts/velotime/Chart.yaml"
VALUES = "charts/velotime/values.yaml"


def project(version, *packages):
    references = "".join(f'    <PackageReference Include="{name}" />\n' for name in packages)
    return f"<Project>\n  <Version>{version}</Version>\n  <ItemGroup>\n{references}  </ItemGroup>\n</Project>\n"


def chart(version, app_version, library="0.2.3"):
    return (f'name: velotime\nversion: {version}\nappVersion: "{app_version}"\ndependencies:\n'
            f"  - name: velotime-library\n    version: {library}\n")


def values(tag, replicas=1, memory="256Mi"):
    return f"global:\n  image:\n    tag: {tag}\nreplicas: {replicas}\na: 1\nb: 2\nc: 3\nmemory: {memory}\n"


class MergeHotfixFilesTests(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.root = Path(folder.name)
        self.git("init", "-q", "-b", "master")
        self.git("config", "user.email", "test@example.invalid")
        self.git("config", "user.name", "Test")
        self.commit({
            APP_HOST: project("2.6.0"), COMMON: project("2.6.0", "A", "B", "C", "D"),
            CHART: chart("2.6.0", "2.6.0"), VALUES: values("2.6.0")})
        self.git("branch", "develop")

    def git(self, *args, check=True):
        return subprocess.run(["git", *args], cwd=self.root, check=check, capture_output=True, text=True)

    def commit(self, files):
        for path, content in files.items():
            target = self.root / path
            target.parent.mkdir(parents=True, exist_ok=True)
            target.write_text(content)
        self.git("add", "-A")
        self.git("commit", "-q", "-m", "change")

    def back_merge(self, hotfix, develop):
        self.commit({APP_HOST: project("2.6.1"), CHART: chart("2.6.1", "2.6.1"), VALUES: values("2.6.1"), **hotfix})
        self.git("checkout", "-q", "develop")
        self.commit({
            APP_HOST: project("2.7.0-alpha.0"), CHART: chart("2.6.0", "2.7.0-alpha.0"),
            VALUES: values("2.7.0-alpha.0"), **develop})
        self.git("merge", "--no-commit", "-X", "theirs", "master")
        environment = {k: v for k, v in os.environ.items() if k != "GITHUB_STEP_SUMMARY"}
        return subprocess.run([sys.executable, str(SCRIPT), "develop", "master"], cwd=self.root,
                              capture_output=True, text=True, env=environment)

    def read(self, path):
        return (self.root / path).read_text()

    def test_hotfix_package_reference_comes_across_with_develops_version(self):
        result = self.back_merge({COMMON: project("2.6.1", "A", "B", "C", "D", "Pin")},
                                 {COMMON: project("2.7.0-alpha.0", "New", "A", "B", "C", "D")})
        self.assertEqual(0, result.returncode, result.stdout + result.stderr)
        self.assertEqual(project("2.7.0-alpha.0", "New", "A", "B", "C", "D", "Pin"), self.read(COMMON))
        self.assertEqual(project("2.7.0-alpha.0"), self.read(APP_HOST))

    def test_project_added_by_the_hotfix_gets_develops_version(self):
        self.assertEqual(0, self.back_merge({"src/New/New.csproj": project("2.6.1", "A")}, {}).returncode)
        self.assertEqual(project("2.7.0-alpha.0", "A"), self.read("src/New/New.csproj"))

    def test_chart_changes_merge_and_release_lines_stay_develops(self):
        result = self.back_merge(
            {VALUES: values("2.6.1", memory="512Mi"), CHART: chart("2.6.1", "2.6.1", library="0.2.4")},
            {VALUES: values("2.7.0-alpha.0", replicas=2)})
        self.assertEqual(0, result.returncode, result.stdout + result.stderr)
        self.assertEqual(values("2.7.0-alpha.0", replicas=2, memory="512Mi"), self.read(VALUES))
        self.assertEqual(chart("2.6.0", "2.7.0-alpha.0"), self.read(CHART))

    def test_develops_own_removal_is_kept(self):
        self.assertEqual(0, self.back_merge({COMMON: project("2.6.1", "A", "B", "C", "D")},
                                            {COMMON: project("2.7.0-alpha.0", "A", "B")}).returncode)
        self.assertEqual(project("2.7.0-alpha.0", "A", "B"), self.read(COMMON))

    def test_conflicting_change_fails_and_names_the_file(self):
        result = self.back_merge({VALUES: values("2.6.1", memory="512Mi")},
                                 {VALUES: values("2.7.0-alpha.0", memory="1Gi")})
        self.assertEqual(1, result.returncode)
        self.assertIn(f"- {VALUES}", result.stdout)
        self.assertNotIn(COMMON, result.stdout)


if __name__ == "__main__":
    unittest.main()
