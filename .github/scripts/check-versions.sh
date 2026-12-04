#!/usr/bin/env bash
# Fails when csproj <Version> values would break Versionize in the publish workflow:
# every non-test project must declare <Version>, all must be equal, and the value must
# match the latest v* release tag reachable from HEAD (when tags are available), or be a
# newer version whose tag exists elsewhere (a squash-merged develop -> master promotion).
set -euo pipefail

cd "$(git rev-parse --show-toplevel)"

declare -A versions=()
missing=()
while IFS= read -r project; do
  version=$(grep -oP '(?<=<Version>)[^<]+' "$project" | head -n 1 || true)
  if [[ -z "$version" ]]; then
    case "$project" in
      *.Test.csproj) ;;
      *) missing+=("$project") ;;
    esac
    continue
  fi
  versions["$version"]+="$project"$'\n'
done < <(git ls-files '*.csproj')

status=0
if (( ${#missing[@]} > 0 )); then
  echo "::error ::These projects have no <Version>. Copy the current version from another csproj:"
  printf '  %s\n' "${missing[@]}"
  status=1
fi

if (( ${#versions[@]} > 1 )); then
  echo "::error ::Projects declare different <Version> values. Versionize needs them all equal:"
  # Name the most common version and list only the projects that differ from it.
  common="" common_count=0
  for version in "${!versions[@]}"; do
    count=$(printf '%s' "${versions[$version]}" | grep -c .)
    if (( count > common_count )); then common="$version" common_count=$count; fi
  done
  echo "  $common_count projects declare $common. These differ:"
  for version in "${!versions[@]}"; do
    [[ "$version" == "$common" ]] && continue
    printf '%s' "${versions[$version]}" | sed "s/^/    $version  /"
  done
  status=1
fi

if (( ${#versions[@]} == 1 )); then
  version="${!versions[*]}"
  if tag=$(git describe --tags --match 'v[0-9]*' --abbrev=0 2>/dev/null); then
    newest=$(printf '%s\n%s\n' "${tag#v}" "$version" | sort -V | tail -n 1)
    if [[ "$tag" != "v$version" && "$newest" == "$version" ]] && git rev-parse -q --verify "refs/tags/v$version" > /dev/null; then
      # A promotion squash-merged onto master: the version was released (tagged) on develop,
      # which isn't reachable from master's history, so master's newest reachable tag is older.
      echo "All projects declare $version, released as v$version (not reachable from HEAD; newest reachable tag is $tag)."
    elif [[ "$tag" != "v$version" ]]; then
      echo "::error ::Projects declare <Version>$version</Version>, but the latest release tag is $tag. Merge or rebase onto the current base branch, or copy ${tag#v}."
      status=1
    else
      echo "All projects declare $version, matching $tag."
    fi
  else
    echo "::notice ::No v* release tag reachable; skipped the tag comparison. All projects declare $version."
  fi
fi

exit "$status"
