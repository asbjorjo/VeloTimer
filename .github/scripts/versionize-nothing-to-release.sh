#!/usr/bin/env bash
# Reads Versionize output on stdin and exits 0 when it only says there is nothing to release, 1 otherwise.
#
# Versionize reports "nothing to release" in two ways:
# - "Version was not affected by commits since last release" with --exit-insignificant-commits.
# - Right after a stable release X.Y.Z, a prerelease run with no version-bumping commits (only docs, chore, ...)
#   derives X.Y.Z-<label>.0 and rejects it as lower than X.Y.Z. A feat or fix would have bumped past X.Y.Z, so
#   only an unchanged X.Y.Z counts. Callers must not use this with --release-as, where the version is chosen.
set -euo pipefail

output=$(cat)

if grep -q "Version was not affected by commits since last release" <<< "$output"; then
  exit 0
fi

semver='[0-9]+\.[0-9]+\.[0-9]+'
pattern="next version (${semver})-[0-9A-Za-z.-]+ would be lower than the current version (${semver})\."
if [[ $output =~ $pattern ]] && [[ "${BASH_REMATCH[1]}" == "${BASH_REMATCH[2]}" ]]; then
  exit 0
fi

exit 1
