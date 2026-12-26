"""Flags pull request changes that break the release before them.

The chart's pre-upgrade hooks apply migrations and the message bus topology before
the new pods start, so the previous release keeps serving against the new schema and
topology until the rollout ends. Changes that the previous release cannot survive must
be split over two releases (expand/contract) or shipped as an announced maintenance
release. See "Compatibility rule for migrations and topology" in
docs/production-cluster-plan.md and "Maintenance releases" in docs/guides/deployment.md.

This check lists, for the changes between the merge base and HEAD:

- new EF migrations whose Up() drops or renames a table, column or schema, makes a
  column NOT NULL, or runs raw SQL that does;
- topology.json subscriptions or rules that were removed or whose filter changed;
- API contracts (api/specs) that were removed, or changed so that existing callers break.
  oasdiff compares them; it must be on the PATH. oasdiff-severity.txt raises removing an
  optional response field to breaking: most fields are optional in the contracts only
  because the hosts do not declare them required. The changes oasdiff is unsure about
  are printed as warnings and need no tick. It does not know x-enum-values, the named
  values of integer enums, so those are compared here.

When it finds any, the pull request description must tick one of the
"Release compatibility" boxes from the pull request template. The description is read
from the PR_BODY environment variable.

Usage: check-release-compat.py <base-ref>
"""
from dataclasses import dataclass
from pathlib import Path, PurePosixPath
import json
import os
import re
import subprocess
import sys
import tempfile

TOPOLOGY_PATH = "src/MessageBus.Topology/topology.json"
SPECS_PATH = "api/specs"
SEVERITY_LEVELS = Path(__file__).with_name("oasdiff-severity.txt")

# oasdiff's levels: 3 breaks callers, 2 may break them, 1 is for information.
BREAKING = 3
MAY_BREAK = 2

ACKNOWLEDGEMENT = re.compile(
    r"^\s*[-*]\s*\[[xX]\]\s*\*\*(Contract step|Maintenance release)\*\*", re.MULTILINE
)

DESTRUCTIVE_CALLS = {
    "DropTable": "drops a table",
    "DropColumn": "drops a column",
    "DropSchema": "drops a schema",
    "RenameTable": "renames a table",
    "RenameColumn": "renames a column",
}

DESTRUCTIVE_SQL = [
    (re.compile(r"\bDROP\s+(TABLE|SCHEMA|VIEW|MATERIALIZED\s+VIEW)\b", re.IGNORECASE), "raw SQL drops a table, view or schema"),
    (re.compile(r"\bDROP\s+COLUMN\b", re.IGNORECASE), "raw SQL drops a column"),
    (re.compile(r"\bALTER\s+(TABLE|SCHEMA|VIEW)\b[^;]*\bRENAME\b", re.IGNORECASE), "raw SQL renames a table, column or schema"),
    (re.compile(r"\bSET\s+NOT\s+NULL\b", re.IGNORECASE), "raw SQL makes a column NOT NULL"),
]


@dataclass(frozen=True)
class Finding:
    path: str
    line: int
    message: str
    warning_only: bool = False


def is_migration(path):
    parts = PurePosixPath(path).parts
    return (
        len(parts) >= 4
        and parts[0] == "src"
        and parts[-2] == "Migrations"
        and path.endswith(".cs")
        and not path.endswith(".Designer.cs")
        and not path.endswith("ModelSnapshot.cs")
    )


def matching_paren(text, start):
    """Index of the parenthesis closing the one at text[start]; skips string literals."""
    depth = 0
    index = start
    while index < len(text):
        char = text[index]
        if char == '"':
            verbatim = index > 0 and text[index - 1] == "@"
            index += 1
            while index < len(text):
                if verbatim and text[index] == '"':
                    if text[index + 1 : index + 2] == '"':
                        index += 2
                        continue
                    break
                if not verbatim and text[index] == "\\":
                    index += 2
                    continue
                if not verbatim and text[index] == '"':
                    break
                index += 1
        elif char == "(":
            depth += 1
        elif char == ")":
            depth -= 1
            if depth == 0:
                return index
        index += 1
    return len(text) - 1


def up_body(source):
    """The text of the Up() method, or "" when there is none."""
    match = re.search(r"protected\s+override\s+void\s+Up\s*\(", source)
    if not match:
        return "", 0
    open_brace = source.find("{", match.end())
    if open_brace < 0:
        return "", 0
    depth = 0
    for index in range(open_brace, len(source)):
        if source[index] == "{":
            depth += 1
        elif source[index] == "}":
            depth -= 1
            if depth == 0:
                return source[open_brace:index], open_brace
    return source[open_brace:], open_brace


def migration_findings(path, source):
    body, offset = up_body(source)
    findings = []

    def line_of(position):
        return source.count("\n", 0, offset + position) + 1

    for call in re.finditer(r"migrationBuilder\s*\.\s*(\w+)\s*(<[^>(]*>)?\s*\(", body):
        name = call.group(1)
        arguments = body[call.end() - 1 : matching_paren(body, call.end() - 1) + 1]
        if name in DESTRUCTIVE_CALLS:
            findings.append(Finding(path, line_of(call.start()), f"{name}: {DESTRUCTIVE_CALLS[name]}"))
        elif name == "AlterColumn":
            if re.search(r"\bnullable\s*:\s*false\b", arguments) and re.search(r"\boldNullable\s*:\s*true\b", arguments):
                findings.append(Finding(path, line_of(call.start()), "AlterColumn: makes a nullable column NOT NULL"))
        elif name == "Sql":
            for pattern, message in DESTRUCTIVE_SQL:
                if pattern.search(arguments):
                    findings.append(Finding(path, line_of(call.start()), f"Sql: {message}"))
    return findings


def topology_rules(document):
    """{(topic, subscription): {rule name: filter}} for a topology.json document."""
    subscriptions = {}
    for topic in document.get("MessageBusTopology", {}).get("Topics", []):
        for subscription in topic.get("subscriptions", []):
            rules = {
                rule["name"]: (rule.get("sqlFilter"), rule.get("correlationFilter"), rule.get("sqlAction"))
                for rule in subscription.get("rules", [])
            }
            subscriptions[(topic["name"], subscription["name"])] = rules
    return subscriptions


def topology_findings(base_document, head_document):
    if base_document is None:
        return []
    base = topology_rules(base_document)
    head = topology_rules(head_document or {})
    findings = []
    for (topic, subscription), rules in sorted(base.items()):
        if (topic, subscription) not in head:
            findings.append(Finding(TOPOLOGY_PATH, 1, f"removes subscription {topic}/{subscription}"))
            continue
        for rule, definition in sorted(rules.items()):
            new_definition = head[(topic, subscription)].get(rule)
            if new_definition is None:
                findings.append(Finding(TOPOLOGY_PATH, 1, f"removes rule {rule} from {topic}/{subscription}"))
            elif new_definition != definition:
                findings.append(Finding(TOPOLOGY_PATH, 1, f"changes rule {rule} on {topic}/{subscription}"))
    return findings


def contract_findings(path, changes):
    """Findings for one contract from the output of `oasdiff breaking --format json`."""
    return [
        Finding(
            path,
            (change.get("revisionSource") or {}).get("line", 1),
            f"{change.get('operation', '')} {change.get('path', '')}: {change['text']}".strip(),
            warning_only=change["level"] < BREAKING,
        )
        for change in changes
        if change["level"] >= MAY_BREAK
    ]


def named_values(document):
    """{schema or property path: {name: number}} for every x-enum-values in a contract."""
    found = {}

    def walk(node, path):
        if isinstance(node, dict):
            if isinstance(node.get("x-enum-values"), dict):
                found[path] = node["x-enum-values"]
            for key, value in node.items():
                walk(value, f"{path}.{key}" if path else key)
        elif isinstance(node, list):
            for index, value in enumerate(node):
                walk(value, f"{path}[{index}]")

    walk(document.get("components", {}).get("schemas", {}), "")
    return found


def enum_findings(path, base_document, head_document):
    head = named_values(head_document)
    findings = []
    for schema, values in sorted(named_values(base_document).items()):
        if schema not in head:
            # A schema that is gone altogether is for oasdiff to judge, through the operations that used it.
            if schema.split(".")[0] in head_document.get("components", {}).get("schemas", {}):
                findings.append(Finding(path, 1, f"{schema}: no longer names its values"))
            continue
        for name, number in values.items():
            if name not in head[schema]:
                findings.append(Finding(path, 1, f"{schema}: removes the value {name} ({number})"))
            elif head[schema][name] != number:
                findings.append(Finding(path, 1, f"{schema}: renumbers {name} from {number} to {head[schema][name]}"))
    return findings


def oasdiff(*args):
    output = subprocess.run(["oasdiff", *args, "--format", "json"], check=True, stdout=subprocess.PIPE, text=True).stdout
    return json.loads(output or "null")


def compare_contracts(base_source, path):
    with tempfile.NamedTemporaryFile("w", suffix=".yaml", encoding="utf-8") as base:
        base.write(base_source)
        base.flush()
        changes = oasdiff("breaking", base.name, path, "--severity-levels", str(SEVERITY_LEVELS)) or []
        return contract_findings(path, changes) + enum_findings(
            path, oasdiff("flatten", base.name), oasdiff("flatten", path)
        )


def git(*args):
    return subprocess.run(["git", *args], check=True, capture_output=True, text=True).stdout


def git_show(ref, path):
    result = subprocess.run(["git", "show", f"{ref}:{path}"], capture_output=True, text=True)
    return result.stdout if result.returncode == 0 else None


def collect(base_ref):
    merge_base = git("merge-base", base_ref, "HEAD").strip()
    added = git("diff", "--name-only", "--diff-filter=A", merge_base, "HEAD").splitlines()
    findings = []
    for path in sorted(p for p in added if is_migration(p)):
        with open(path, encoding="utf-8") as handle:
            findings.extend(migration_findings(path, handle.read()))
    base_topology = git_show(merge_base, TOPOLOGY_PATH)
    if base_topology is not None:
        with open(TOPOLOGY_PATH, encoding="utf-8") as handle:
            head_topology = json.load(handle)
        findings.extend(topology_findings(json.loads(base_topology), head_topology))
    changed = git("diff", "--name-only", "--no-renames", "--diff-filter=MD", merge_base, "HEAD", "--", SPECS_PATH)
    for path in changed.splitlines():
        if os.path.exists(path):
            findings.extend(compare_contracts(git_show(merge_base, path), path))
        else:
            findings.append(Finding(path, 1, "removes the API contract"))
    return findings


def main(argv):
    if len(argv) != 2:
        print(__doc__)
        return 2
    findings = collect(argv[1])
    acknowledged = bool(ACKNOWLEDGEMENT.search(os.environ.get("PR_BODY") or ""))
    summary = os.environ.get("GITHUB_STEP_SUMMARY")

    for finding in findings:
        if finding.warning_only:
            print(f"::warning file={finding.path},line={finding.line}::{finding.message}")
    findings = [finding for finding in findings if not finding.warning_only]
    if not findings:
        print("No destructive migrations, removed topology rules or breaking API changes.")
        return 0

    level = "warning" if acknowledged else "error"
    lines = ["## Release compatibility", ""]
    for finding in findings:
        print(f"::{level} file={finding.path},line={finding.line}::{finding.message}")
        lines.append(f"- `{finding.path}:{finding.line}` {finding.message}")
    lines.append("")
    if acknowledged:
        lines.append("Acknowledged in the pull request description.")
        print("Acknowledged in the pull request description.")
    else:
        message = (
            "The previous release, or an app built on the API, cannot run against these changes. Split them over two releases "
            "(expand/contract) and tick **Contract step**, or tick **Maintenance release**, under "
            "Release compatibility in the pull request description. "
            "See docs/production-cluster-plan.md#compatibility-rule-for-migrations-and-topology."
        )
        lines.append(message)
        print(f"::error ::{message}")
    if summary:
        with open(summary, "a", encoding="utf-8") as handle:
            handle.write("\n".join(lines) + "\n")
    return 0 if acknowledged else 1


if __name__ == "__main__":
    sys.exit(main(sys.argv))
