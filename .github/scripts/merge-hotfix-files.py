#!/usr/bin/env python3
"""Merge the project and chart files of a hotfix back into develop, keeping develop's versions.

The release rewrites the version lines of these files on both branches, so a plain merge conflicts
on them. Run during a `git merge --no-commit` of the hotfix release into develop: every csproj,
Chart.yaml and values.yaml is merged three-way with the version lines set to develop's, so other
hotfix changes (a PackageReference, a chart value) come across. A real conflict is listed and fails
the run; nothing is dropped silently.

Usage: merge-hotfix-files.py <develop ref> <master ref>
"""
import os
from pathlib import Path
import re
import subprocess
import sys
import tempfile

FILES = ("*.csproj", "charts/**/Chart.yaml", "charts/**/values.yaml")
PROJECT_VERSION = re.compile(rb"(?<=<Version>)[^<]+(?=</Version>)")
CHART_VERSION = re.compile(rb"(?m)^version:[^\r\n]*")
APP_VERSION = re.compile(rb"(?m)^appVersion:[^\r\n]*")
LIBRARY_VERSION = re.compile(rb"(- name: velotime-library\r?\n\s+version:)[^\r\n]*")
VERSION_PROJECT = "src/AppHost/VeloTime.AppHost.csproj"


def git(*args, check=True):
    return subprocess.run(["git", *args], check=check, capture_output=True)


def read(ref, path):
    result = git("show", f"{ref}:{path}", check=False)
    return result.stdout if result.returncode == 0 else None


def app_version(ref):
    match = PROJECT_VERSION.search(read(ref, VERSION_PROJECT) or b"")
    if not match:
        sys.exit(f"::error ::No <Version> in {VERSION_PROJECT} at {ref}.")
    return match.group()


def with_develop_versions(path, content, version, develop, develop_version):
    """Return content with the lines a release rewrites as they are on develop."""
    if path.endswith(".csproj"):
        return PROJECT_VERSION.sub(lambda _: develop_version, content)
    if path.endswith("values.yaml"):
        # Only the release's own image tag: subcharts carry older tags that releases leave alone.
        tag = re.compile(rb"(?m)^(\s+tag: *[\"']?)" + re.escape(version) + rb"(?=[\"']?\s*$)")
        return tag.sub(lambda match: match.group(1) + develop_version, content)
    for pattern in (CHART_VERSION, APP_VERSION, LIBRARY_VERSION):
        line = pattern.search(develop or b"")
        if line:
            content = pattern.sub(lambda _: line.group(), content)
    return content


def merge(develop, base, master):
    """Three-way merge; returns the content and whether it conflicted."""
    with tempfile.TemporaryDirectory() as folder:
        paths = []
        for name, content in (("develop", develop), ("base", base), ("master", master)):
            paths.append(os.path.join(folder, name))
            Path(paths[-1]).write_bytes(content)
        result = git("merge-file", "-p", "-L", "develop", "-L", "base", "-L", "master", *paths, check=False)
        # The exit code is the number of conflicts, or 128 and up for an error.
        if result.returncode >= 128:
            sys.exit(f"::error ::git merge-file failed: {result.stderr.decode()}")
        return result.stdout, result.returncode != 0


def main(develop_ref, master_ref):
    base_ref = git("merge-base", develop_ref, master_ref).stdout.decode().strip()
    versions = {ref: app_version(ref) for ref in (develop_ref, base_ref, master_ref)}
    develop_version = versions[develop_ref]
    paths = git("ls-files", "-z", "--", *(f":(glob)**/{f}" if "/" not in f else f":(glob){f}" for f in FILES))
    conflicts = []
    for path in sorted(set(filter(None, paths.stdout.decode().split("\0")))):
        develop, base, master = (read(ref, path) for ref in (develop_ref, base_ref, master_ref))
        if master is None:
            continue  # Only on develop: the merge kept it.
        master = with_develop_versions(path, master, versions[master_ref], develop, develop_version)
        if develop is None:
            merged = master  # Added by the hotfix.
        else:
            base = with_develop_versions(path, base or b"", versions[base_ref], develop, develop_version)
            merged, conflicted = merge(develop, base, master)
            if conflicted:
                conflicts.append(path)
        Path(path).write_bytes(merged)
    if conflicts:
        summary = "\n".join(
            ["### Back-merge needs a hand", "", "The hotfix and `develop` changed the same lines in:", ""]
            + [f"- {path}" for path in conflicts]
            + ["", "Merge `master` into `develop` locally, keep develop's versions, and push to `develop`."])
        print(summary)
        if os.environ.get("GITHUB_STEP_SUMMARY"):
            with open(os.environ["GITHUB_STEP_SUMMARY"], "a") as file:
                file.write(summary + "\n")
        print("::error ::The hotfix conflicts with develop in project or chart files; see the job summary.")
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main(*sys.argv[1:]))
