#!/usr/bin/env bash
# Fails when csproj <Version> values would break Versionize in the publish workflow:
# every non-test project must declare <Version>, all must be equal, and the value must
# match the latest v* release tag reachable from HEAD (when tags are available), or be a
# newer version whose tag exists elsewhere (a develop -> master promotion squash-merged before 2.3.0).
#
# The agent projects under agent/ are a release train of their own (agent/README.md): they declare
# no <Version> of their own and share <AgentVersion> from agent/Directory.Build.props, which must
# match the latest agent-v* tag reachable from HEAD.
set -euo pipefail

cd "$(git rev-parse --show-toplevel)"

declare -A versions=()
missing=()
agent_declared=()
while IFS= read -r project; do
  version=$(grep -oP '(?<=<Version>)[^<]+' "$project" | head -n 1 || true)
  if [[ "$project" == agent/* ]]; then
    [[ -n "$version" ]] && agent_declared+=("$project")
    continue
  fi
  if [[ -z "$version" ]]; then
    case "$project" in
      *.Test.csproj) ;;
      *) missing+=("$project") ;;
    esac
    continue
  fi
  versions["$version"]+="$project"$'\n'
done < <(git ls-files '*.csproj')

# Prints the newer of two SemVer versions. `sort -V` alone ranks 2.1.0 below 2.1.0-alpha.152,
# but a release is newer than its prereleases.
newer_version() {
  local a="$1" b="$2" a_core="${1%%-*}" b_core="${2%%-*}"
  if [[ "$a_core" != "$b_core" ]]; then
    printf '%s\n%s\n' "$a_core" "$b_core" | sort -V | tail -n 1 | grep -qxF "$a_core" && echo "$a" || echo "$b"
  elif [[ "$a" == "$a_core" ]]; then
    echo "$a"
  elif [[ "$b" == "$b_core" ]]; then
    echo "$b"
  else
    printf '%s\n%s\n' "$a" "$b" | sort -V | tail -n 1
  fi
}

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
    newest=$(newer_version "${tag#v}" "$version")
    if [[ "$tag" != "v$version" && "$newest" == "$version" ]] && git rev-parse -q --verify "refs/tags/v$version" > /dev/null; then
      # A promotion squash-merged onto master (up to 2.2.0; later ones are merge commits): the
      # version was released (tagged) on develop,
      # which isn't reachable from master's history, so master's newest reachable tag is older.
      # Or develop after the release back-merge: v$version is on master's squash commit, which
      # git describe ranks behind develop's nearer prerelease tags.
      echo "All projects declare $version, released as v$version (nearest tag from HEAD is $tag)."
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

if (( ${#agent_declared[@]} > 0 )); then
  echo "::error ::Agent projects take their version from agent/Directory.Build.props. Remove <Version> from:"
  printf '  %s\n' "${agent_declared[@]}"
  status=1
fi

if [[ -f agent/Directory.Build.props ]]; then
  agent_version=$(grep -oP '(?<=<AgentVersion>)[^<]+' agent/Directory.Build.props | head -n 1 || true)
  if [[ -z "$agent_version" ]]; then
    echo "::error ::agent/Directory.Build.props declares no <AgentVersion>."
    status=1
  elif agent_tag=$(git describe --tags --match 'agent-v[0-9]*' --abbrev=0 2>/dev/null); then
    if [[ "$agent_tag" != "agent-v$agent_version" ]]; then
      echo "::error ::agent/Directory.Build.props declares <AgentVersion>$agent_version</AgentVersion>, but the latest agent release tag is $agent_tag. Merge or rebase onto the current base branch, or copy ${agent_tag#agent-v}."
      status=1
    else
      echo "Agent projects declare $agent_version, matching $agent_tag."
    fi
  else
    echo "::notice ::No agent-v* release tag reachable; skipped the agent tag comparison. Agent projects declare $agent_version."
  fi
fi

exit "$status"
