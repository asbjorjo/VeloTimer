import subprocess
import unittest

from test_migration_hooks import HELM, ROOT, migrations, render


def bootstrap(documents, kind="Job"):
    return [document for document in documents
            if document["kind"] == kind
            and document["metadata"].get("labels", {}).get("velotime.io/bootstrap") == "true"]


class BootstrapHookTests(unittest.TestCase):
    def test_disabled_by_default(self):
        documents = render()
        self.assertEqual([], bootstrap(documents))
        self.assertEqual([], bootstrap(documents, "Secret"))

    def test_runs_after_every_migration_without_init_containers(self):
        for upgrade in (False, True):
            with self.subTest(upgrade=upgrade):
                documents = render("bootstrap.enabled=true", "bootstrap.existingSecret=velotime-bootstrap",
                                   upgrade=upgrade)
                [job] = bootstrap(documents)
                annotations = job["metadata"]["annotations"]
                self.assertEqual("pre-install,pre-upgrade", annotations["helm.sh/hook"])
                self.assertEqual("before-hook-creation,hook-succeeded", annotations["helm.sh/hook-delete-policy"])
                migration_weights = [int(doc["metadata"]["annotations"]["helm.sh/hook-weight"])
                                     for doc in migrations(documents).values()]
                self.assertTrue(migration_weights)
                self.assertGreater(int(annotations["helm.sh/hook-weight"]), max(migration_weights))
                pod = job["spec"]["template"]["spec"]
                self.assertNotIn("initContainers", pod)
                self.assertEqual("Never", pod["restartPolicy"])
                [container] = pod["containers"]
                self.assertIn("velotime-bootstrap:", container["image"])
                self.assertEqual([{"secretRef": {"name": "velotime-bootstrap"}}], container["envFrom"])
                self.assertEqual([], bootstrap(documents, "Secret"))

    def test_chart_managed_secret_defaults_to_facilities_database(self):
        documents = render("bootstrap.enabled=true", "bootstrap.database.user=seed",
                           "bootstrap.database.password=pw")
        [secret] = bootstrap(documents, "Secret")
        [job] = bootstrap(documents)
        self.assertLess(int(secret["metadata"]["annotations"]["helm.sh/hook-weight"]),
                        int(job["metadata"]["annotations"]["helm.sh/hook-weight"]))
        self.assertEqual("before-hook-creation", secret["metadata"]["annotations"]["helm.sh/hook-delete-policy"])
        self.assertEqual("Host=postgres-service;port=5432;Username=seed;Password=pw;Database=velotimedb",
                         secret["stringData"]["ConnectionStrings__velotimedb"])
        self.assertEqual(secret["metadata"]["name"],
                         job["spec"]["template"]["spec"]["containers"][0]["envFrom"][0]["secretRef"]["name"])

    def test_invalid_settings_fail_schema_validation(self):
        for setting in ("bootstrap.backoffLimit=-1", "bootstrap.activeDeadlineSeconds=0", "bootstrap.unknown=x"):
            with self.subTest(setting=setting):
                result = subprocess.run([HELM, "template", "t", str(ROOT / "charts/velotime"),
                                         "--set", "bootstrap.enabled=true", "--set", setting],
                                        capture_output=True, text=True)
                self.assertNotEqual(0, result.returncode)


if __name__ == "__main__":
    unittest.main()
