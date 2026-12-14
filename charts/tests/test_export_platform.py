import unittest

from test_messagebus_topology import ROOT, render
from test_migration_hooks import container


class ExportPlatformTests(unittest.TestCase):
    """Session export (docs/session-export-plan.md): the Export API, its Strava settings and its migration."""

    def named(self, documents, kind, app_name):
        return next(
            document for document in documents
            if document["kind"] == kind
            and (
                document["metadata"].get("labels", {}).get("app.kubernetes.io/name") == app_name
                or app_name in document["metadata"].get("name", "")
            )
        )

    def test_api_deploys_with_keycloak_strava_settings_and_runtime_secret(self):
        documents = render(
            "global.oidcAuthority=https://auth.example.net/",
            "module-export-api.existingSecret=export-api-runtime",
            "module-export-api.strava.clientId=12345",
            "module-export-api.strava.redirectUri=https://velotime.example/export/strava/callback",
            "module-export-api.strava.webhookSubscriptionId=987",
        )
        config = self.named(documents, "ConfigMap", "module-export-api")["data"]
        self.assertEqual("https://auth.example.net/realms/velotime", config["ConnectionStrings__keycloak"])
        self.assertIn("OIDC_AUDIENCE", config)
        self.assertEqual("12345", config["Export__Strava__ClientId"])
        self.assertEqual("https://velotime.example/export/strava/callback", config["Export__Strava__RedirectUri"])
        self.assertEqual("987", config["Export__Strava__WebhookSubscriptionId"])
        self.assertEqual("false", config["Export__Strava__ManageWebhookSubscription"])
        self.assertNotIn("Export__Strava__ClientSecret", config)
        deployment = self.named(documents, "Deployment", "module-export-api")
        self.assertEqual(1, deployment["spec"]["replicas"])
        pod_container = container(deployment)
        self.assertIn("velotime-module-export-api:", pod_container["image"])
        self.assertEqual("export-api-runtime", pod_container["envFrom"][1]["secretRef"]["name"])
        self.assertEqual("/health", pod_container["readinessProbe"]["httpGet"]["path"])

    def test_api_runs_several_replicas_with_a_disruption_budget(self):
        documents = render("module-export-api.replicaCount=2")
        self.assertEqual(2, self.named(documents, "Deployment", "module-export-api")["spec"]["replicas"])
        self.named(documents, "PodDisruptionBudget", "module-export-api")

    def test_unset_subscription_id_is_left_out(self):
        config = self.named(render(), "ConfigMap", "module-export-api")["data"]
        self.assertNotIn("Export__Strava__WebhookSubscriptionId", config)

    def test_chart_managed_secret_has_database_and_strava_secrets(self):
        secret = self.named(render("module-export-api.strava.clientSecret=s3cret", "module-export-api.keyRingKey=a2V5"),
                            "Secret", "module-export-api")["stringData"]
        self.assertIn("ConnectionStrings__velotimedb", secret)
        self.assertEqual("a2V5", secret["Export__KeyRingKey"])
        self.assertEqual("s3cret", secret["Export__Strava__ClientSecret"])
        self.assertIn("Export__Strava__WebhookVerifyToken", secret)

    def test_api_is_internal_only_and_webui_discovers_it(self):
        documents = render()
        self.assertFalse(any(
            document["kind"] == "HTTPRoute" and document["metadata"].get("name", "").endswith("module-export-api")
            for document in documents
        ))
        self.assertEqual("ClusterIP", self.named(documents, "Service", "module-export-api")["spec"]["type"])
        config = self.named(documents, "ConfigMap", "webui")["data"]
        self.assertEqual("http://module-export-api/", config["services__module-export-api__http__0"])

    def test_export_migration_job_is_enabled_by_api_migration_setting(self):
        jobs = [
            doc for doc in render()
            if doc["kind"] == "Job" and doc["metadata"].get("labels", {}).get("velotime.io/migration-domain") == "export"
        ]
        self.assertEqual(1, len(jobs))
        self.assertIn("velotime-module-export-migration:", container(jobs[0])["image"])

    def test_apphost_matches_chart_dependencies(self):
        apphost = (ROOT / "src/AppHost/AppHost.cs").read_text()
        self.assertIn("exportapi.WaitForCompletion(exportmigrator)", apphost)
        self.assertIn(".WithReference(exportapi)", apphost)


if __name__ == "__main__":
    unittest.main()
