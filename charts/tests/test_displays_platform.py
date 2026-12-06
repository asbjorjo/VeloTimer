import unittest

from test_messagebus_topology import ROOT, render
from test_migration_hooks import container


class DisplaysPlatformTests(unittest.TestCase):
    def named(self, documents, kind, app_name):
        return next(
            document for document in documents
            if document["kind"] == kind
            and (
                document["metadata"].get("labels", {}).get("app.kubernetes.io/name") == app_name
                or app_name in document["metadata"].get("name", "")
            )
        )

    def test_api_deploys_with_keycloak_facilities_statistics_discovery_and_runtime_secret(self):
        documents = render(
            "global.oidcAuthority=https://auth.example.net/",
            "module-displays-api.existingSecret=displays-api-runtime",
        )
        config = self.named(documents, "ConfigMap", "module-displays-api")["data"]
        self.assertEqual("http://module-facilities-api/", config["services__module-facilities-api__http__0"])
        self.assertEqual("http://module-statistics-api/", config["services__module-statistics-api__http__0"])
        self.assertEqual("https://auth.example.net/realms/velotime", config["ConnectionStrings__keycloak"])
        self.assertIn("OIDC_AUDIENCE", config)
        deployment = self.named(documents, "Deployment", "module-displays-api")
        pod_container = container(deployment)
        self.assertIn("velotime-module-displays-api:", pod_container["image"])
        self.assertEqual(8080, pod_container["ports"][0]["containerPort"])
        self.assertEqual("displays-api-runtime", pod_container["envFrom"][1]["secretRef"]["name"])
        self.assertEqual("/health", pod_container["readinessProbe"]["httpGet"]["path"])
        self.assertEqual("/alive", pod_container["livenessProbe"]["httpGet"]["path"])

    def test_chart_managed_secret_has_database_and_shared_cache(self):
        secret = self.named(render(), "Secret", "module-displays-api")["stringData"]
        self.assertIn("ConnectionStrings__velotimedb", secret)
        self.assertTrue(secret["ConnectionStrings__cache"].startswith("cache-service:6379,user=default,"))

    def test_api_is_internal_only(self):
        documents = render()
        self.assertFalse(any(
            document["kind"] == "HTTPRoute"
            and document["metadata"].get("name", "").endswith("module-displays-api")
            for document in documents
        ))
        self.assertEqual("ClusterIP", self.named(documents, "Service", "module-displays-api")["spec"]["type"])

    def test_webui_discovers_displays_api(self):
        config = self.named(render(), "ConfigMap", "webui")["data"]
        self.assertEqual("http://module-displays-api/", config["services__module-displays-api__http__0"])

    def test_displays_migration_job_is_enabled_by_api_migration_setting(self):
        jobs = [
            doc for doc in render()
            if doc["kind"] == "Job"
            and doc["metadata"].get("labels", {}).get("velotime.io/migration-domain") == "displays"
        ]
        self.assertEqual(1, len(jobs))
        self.assertIn("velotime-module-displays-migration:", container(jobs[0])["image"])
        self.assertNotIn("displays", [
            doc["metadata"]["labels"]["velotime.io/migration-domain"]
            for doc in render("module-displays-api.migration.enabled=false")
            if doc["kind"] == "Job" and "velotime.io/migration-domain" in doc["metadata"].get("labels", {})
        ])

    def test_apphost_matches_chart_dependencies(self):
        apphost = (ROOT / "src/AppHost/AppHost.cs").read_text()
        self.assertIn("displaysapi.WaitForCompletion(displaysmigrator)", apphost)
        self.assertIn("displaysapi.WithReference(facilityapi).WithReference(statisticsapi)", apphost)
        self.assertIn(".WithReference(displaysapi)", apphost)


if __name__ == "__main__":
    unittest.main()
