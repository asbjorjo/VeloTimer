"""Tests for check-release-compat.py. Run: python3 -m unittest discover -s .github/scripts/tests"""
from pathlib import Path
import importlib.util
import shutil
import tempfile
import unittest

SCRIPT = Path(__file__).resolve().parents[1] / "check-release-compat.py"
spec = importlib.util.spec_from_file_location("check_release_compat", SCRIPT)
compat = importlib.util.module_from_spec(spec)
spec.loader.exec_module(compat)


def migration(up, down=""):
    return f"""
public partial class Example : Migration
{{
    protected override void Up(MigrationBuilder migrationBuilder)
    {{
{up}
    }}

    protected override void Down(MigrationBuilder migrationBuilder)
    {{
{down}
    }}
}}
"""


def messages(source):
    return [finding.message for finding in compat.migration_findings("src/Module.X/Migrations/1_x.cs", source)]


def topology(rules):
    return {"MessageBusTopology": {"Topics": [{"name": "t", "subscriptions": [
        {"name": name, "rules": [{"name": r, "sqlFilter": f} for r, f in subscription_rules.items()]}
        for name, subscription_rules in rules.items()
    ]}]}}


class MigrationTests(unittest.TestCase):
    def test_additive_migration_passes(self):
        source = migration("""
            migrationBuilder.AddColumn<int>(name: "laps", table: "x", nullable: true);
            migrationBuilder.CreateIndex(name: "ix", table: "x", column: "laps");
            migrationBuilder.Sql("ALTER INDEX statistics.tmp RENAME TO ix;");
            migrationBuilder.Sql("DROP INDEX IF EXISTS statistics.old;");
        """)
        self.assertEqual(messages(source), [])

    def test_destructive_calls_are_flagged(self):
        source = migration("""
            migrationBuilder.DropColumn(name: "a", table: "x");
            migrationBuilder.DropTable(name: "y");
            migrationBuilder.RenameColumn(name: "b", table: "x", newName: "c");
            migrationBuilder.RenameTable(name: "z", newName: "w");
        """)
        self.assertEqual(
            [m.split(":")[0] for m in messages(source)],
            ["DropColumn", "DropTable", "RenameColumn", "RenameTable"],
        )

    def test_down_is_ignored(self):
        source = migration('migrationBuilder.AddColumn<int>(name: "a", table: "x");',
                           'migrationBuilder.DropColumn(name: "a", table: "x");')
        self.assertEqual(messages(source), [])

    def test_alter_to_not_null_is_flagged(self):
        source = migration("""
            migrationBuilder.AlterColumn<Guid>(
                name: "id", table: "x", type: "uuid", nullable: false,
                oldClrType: typeof(Guid), oldType: "uuid", oldNullable: true);
            migrationBuilder.AlterColumn<string>(
                name: "n", table: "x", nullable: true, oldNullable: false);
        """)
        self.assertEqual(messages(source), ["AlterColumn: makes a nullable column NOT NULL"])

    def test_raw_sql_is_flagged(self):
        source = migration('''
            migrationBuilder.Sql("""
                ALTER TABLE x DROP COLUMN IF EXISTS a;
                ALTER TABLE x ALTER COLUMN b SET NOT NULL;
                DROP TABLE IF EXISTS y CASCADE;
                ALTER TABLE x RENAME COLUMN c TO d;
                """);
        ''')
        self.assertEqual(len(messages(source)), 4)

    def test_line_numbers_point_at_the_call(self):
        source = migration('            migrationBuilder.DropTable(name: "y");')
        finding = compat.migration_findings("p.cs", source)[0]
        self.assertEqual(source.splitlines()[finding.line - 1].strip(), 'migrationBuilder.DropTable(name: "y");')

    def test_designer_and_snapshot_files_are_not_migrations(self):
        self.assertTrue(compat.is_migration("src/Module.Timing/Migrations/20261019105522_X.cs"))
        self.assertFalse(compat.is_migration("src/Module.Timing/Migrations/20261019105522_X.Designer.cs"))
        self.assertFalse(compat.is_migration("src/Module.Timing/Migrations/TimingDbContextModelSnapshot.cs"))
        self.assertFalse(compat.is_migration("src/Module.Timing/Service/X.cs"))


class TopologyTests(unittest.TestCase):
    def test_added_rules_pass(self):
        base = topology({"timing": {"A": "MessageName = 'A'"}})
        head = topology({"timing": {"A": "MessageName = 'A'", "B": "MessageName = 'B'"}, "new": {"C": "1=1"}})
        self.assertEqual(compat.topology_findings(base, head), [])

    def test_removed_and_changed_rules_are_flagged(self):
        base = topology({"timing": {"A": "MessageName = 'A'", "B": "MessageName = 'B'"}, "gone": {"C": "1=1"}})
        head = topology({"timing": {"A": "MessageName = 'A2'"}})
        self.assertEqual(
            [finding.message for finding in compat.topology_findings(base, head)],
            ["removes subscription t/gone", "changes rule A on t/timing", "removes rule B from t/timing"],
        )


class ContractTests(unittest.TestCase):
    def change(self, level):
        return {"level": level, "operation": "GET", "path": "/api/x", "text": "removed `a`", "revisionSource": {"line": 7}}

    def test_breaking_change_is_flagged_where_it_is(self):
        self.assertEqual(
            compat.contract_findings("api/specs/x.yaml", [self.change(3)]),
            [compat.Finding("api/specs/x.yaml", 7, "GET /api/x: removed `a`")],
        )

    def test_uncertain_change_only_warns(self):
        findings = compat.contract_findings("api/specs/x.yaml", [self.change(2), self.change(1)])
        self.assertEqual([finding.warning_only for finding in findings], [True])

    def test_removed_operation_has_no_line_in_the_new_contract(self):
        change = {"level": 3, "operation": "GET", "path": "/api/x", "text": "api removed"}
        self.assertEqual(compat.contract_findings("api/specs/x.yaml", [change])[0].line, 1)


CONTRACT = """openapi: 3.1.1
info: {title: Things, version: 1.0.0}
paths:
  /things:
    get:
      operationId: ListThings
      responses:
        '200':
          description: OK
          content:
            application/json:
              schema:
                $ref: '#/components/schemas/Thing'
components:
  schemas:
    Thing:
      type: object
      properties:
        name:
          type: string
        kind:
          $ref: '#/components/schemas/Kind'
    Kind:
      type: integer
      x-enum-values:
        Lap: 0
        Sprint: 1
"""


# The release-compat workflow installs oasdiff before it runs these; the checks job does not have it.
@unittest.skipUnless(shutil.which("oasdiff"), "oasdiff is not installed")
class OasdiffTests(unittest.TestCase):
    def messages(self, old, new):
        self.assertIn(old, CONTRACT)
        with tempfile.NamedTemporaryFile("w", suffix=".yaml", encoding="utf-8") as head:
            head.write(CONTRACT.replace(old, new))
            head.flush()
            findings = compat.compare_contracts(CONTRACT, head.name)
        return [finding.message for finding in findings if not finding.warning_only]

    def test_renamed_optional_response_field_is_flagged(self):
        found = self.messages("        name:\n", "        displayTitle:\n")
        self.assertEqual(len(found), 1)
        self.assertIn("name", found[0])

    def test_added_response_field_and_value_pass(self):
        self.assertEqual(self.messages("        name:\n", "        extra: {type: string}\n        name:\n"), [])
        self.assertEqual(self.messages("Sprint: 1\n", "Sprint: 1\n        Pace: 2\n"), [])

    def test_renumbered_and_removed_values_are_flagged(self):
        self.assertEqual(self.messages("Sprint: 1", "Sprint: 2"), ["Kind: renumbers Sprint from 1 to 2"])
        self.assertEqual(self.messages("        Sprint: 1\n", ""), ["Kind: removes the value Sprint (1)"])

    def test_dropping_the_named_values_is_flagged(self):
        self.assertEqual(
            self.messages("      x-enum-values:\n        Lap: 0\n        Sprint: 1\n", ""), ["Kind: no longer names its values"]
        )


class AcknowledgementTests(unittest.TestCase):
    def test_ticked_boxes_acknowledge(self):
        self.assertTrue(compat.ACKNOWLEDGEMENT.search("- [x] **Contract step**: drops x"))
        self.assertTrue(compat.ACKNOWLEDGEMENT.search("text\n- [X] **Maintenance release**: downtime"))
        self.assertFalse(compat.ACKNOWLEDGEMENT.search("- [ ] **Contract step**"))
        self.assertFalse(compat.ACKNOWLEDGEMENT.search("- [ ] **Maintenance release**"))


if __name__ == "__main__":
    unittest.main()
