#!/usr/bin/env python3
"""Prints the GitHub Release notes for one version from CHANGELOG.md.

A stable version's notes cover everything since the previous stable release: its own section
plus the prerelease sections below it (a promotion from develop). A prerelease gets its own
section. Entries are grouped under their headings, and an entry listed twice (a hotfix PR
merged with a merge commit lists both its commit and the merge) is kept once, preferring the
one that links the pull request.

Usage: release-notes.py <version> [CHANGELOG.md]
"""
import re
import sys

MARKER = re.compile(r'<a name="([^"]+)"></a>')


def main() -> int:
    version = sys.argv[1]
    path = sys.argv[2] if len(sys.argv) > 2 else "CHANGELOG.md"
    text = open(path, encoding="utf-8").read()
    markers = list(MARKER.finditer(text))
    names = [m.group(1) for m in markers]
    if version not in names:
        print(f"CHANGELOG has no section for {version}", file=sys.stderr)
        return 1
    start = names.index(version)
    end = start + 1
    if "-" not in version:
        while end < len(markers) and "-" in names[end]:
            end += 1
    sections = []
    for i in range(start, end):
        stop = markers[i + 1].start() if i + 1 < len(markers) else len(text)
        sections.append(text[markers[i].end():stop])

    groups: dict[str, list[str]] = {}
    heading = None
    for section in sections:
        for line in section.splitlines():
            if line.startswith("### "):
                heading = line[4:].strip()
                groups.setdefault(heading, [])
            elif line.startswith("* ") and heading is not None:
                groups[heading].append(line.rstrip())

    out = []
    for heading, entries in groups.items():
        kept: dict[str, str] = {}
        for entry in entries:
            key = entry.split(" ([", 1)[0]
            if key not in kept or ("/issues/" in entry and "/issues/" not in kept[key]):
                kept[key] = entry
        if kept:
            out.append(f"### {heading}\n\n" + "\n".join(kept.values()))
    print("\n\n".join(out) if out else "No changes.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
