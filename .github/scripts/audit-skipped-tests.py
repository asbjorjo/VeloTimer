"""Fails the CI integration job when tests skipped or a test project did not run.

With every integration variable set, a skipped test means a variable is missing or
misspelled, or a new skip condition was added. Only the reasons in ALLOWED_SKIPS
may skip there. Every test project must also have produced a TRX result with at
least one executed test, so a project dropping out of the solution is noticed.
See docs/ci-plan.md.
"""
from collections import defaultdict
from pathlib import Path
from xml.etree import ElementTree
import re
import sys

# Skip reasons that are expected in the integration job.
ALLOWED_SKIPS = [
    # Requirement tests pending a later plan phase (docs/replay-safe-statistics-plan.md).
    re.compile(r"^Pending "),
    # The Release WebUI publish test runs in its own CI job.
    re.compile(r"VELOTIME_TEST_RELEASE_PUBLISH"),
    # Browser harnesses are opt-in and need Playwright; not in CI yet (ci-plan decision 7).
    re.compile(r"VELOTIMER_PUBLIC_STATISTICS_BROWSER"),
    re.compile(r"VELOTIMER_DISPLAY_SETTINGS_BROWSER_HOST"),
]

# Projects whose tests all run in a CI job of their own (release-publish), so none run here.
OWN_JOB_PROJECTS = {"WebUI.Publish.Test"}


def local_name(tag):
    return tag.rsplit("}", 1)[-1]


def skip_reason(result):
    for element in result.iter():
        if local_name(element.tag) in ("Message", "StdOut") and element.text and element.text.strip():
            return element.text.strip()
    return "(no reason recorded)"


projects = sorted({p.parent.name for p in Path("src").glob("*/*.Test.csproj")} - OWN_JOB_PROJECTS)
executed = defaultdict(int)
unexpected = []
allowed = defaultdict(int)

for result_file in sorted(Path("src").glob("*/TestResults/*.trx")):
    project = result_file.parent.parent.name
    root = ElementTree.parse(result_file).getroot()
    for result in root.iter():
        if local_name(result.tag) != "UnitTestResult":
            continue
        name = result.get("testName", "(unnamed test)")
        if result.get("outcome") == "NotExecuted":
            reason = skip_reason(result)
            if any(pattern.search(reason) for pattern in ALLOWED_SKIPS):
                allowed[reason.splitlines()[0][:120]] += 1
            else:
                unexpected.append((project, name, reason))
        else:
            executed[project] += 1

for reason, count in sorted(allowed.items()):
    print(f"Allowed skip x{count}: {reason}")

missing = [project for project in projects if executed[project] == 0]
for project in missing:
    print(f"::error ::{project} produced no executed tests in this job.")

for project, name, reason in unexpected:
    print(f"::error ::Skipped in the integration job: {project} {name}: {reason}")

if missing or unexpected:
    print(f"{len(unexpected)} unexpected skips, {len(missing)} projects without executed tests.")
    sys.exit(1)

print(f"No unexpected skips; {sum(executed.values())} tests executed across {len(projects)} projects.")
