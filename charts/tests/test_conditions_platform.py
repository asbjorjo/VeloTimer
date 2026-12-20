import unittest

from test_messagebus_topology import ROOT, render
from test_migration_hooks import container


class ConditionsPlatformTests(unittest.TestCase):
    """Atmospheric conditions (docs/atmospheric-conditions-plan.md): the Conditions API, its MET settings and its migration."""

    def named(self, documents, kind, app_name):
        return next(
            document for document in documents
            if document["kind"] == kind
            and (
                document["metadata"].get("labels", {}).get("app.kubernetes.io/name") == app_name
                or document["metadata"].get("name", "").endswith(app_name)
            )
        )

    def test_api_deploys_with_met_contact_and_runtime_secret(self):
        documents = render(
            "module-conditions-api.existingSecret=conditions-api-runtime",
            "module-conditions-api.met.contact=ops@example.net",
        )
        config = self.named(documents, "ConfigMap", "module-conditions-api")["data"]
        self.assertEqual("ops@example.net", config["Conditions__Met__Contact"])
        self.assertEqual("true", config["Conditions__Met__Enabled"])
        self.assertEqual("http://module-facilities-api/", config["services__module-facilities-api__http__0"])
        self.assertEqual("http://module-access-api/", config["services__module-access-api__http__0"])
        self.assertIn("OIDC_AUDIENCE", config)
        deployment = self.named(documents, "Deployment", "module-conditions-api")
        pod_container = container(deployment)
        self.assertIn("velotime-module-conditions-api:", pod_container["image"])
        self.assertEqual("conditions-api-runtime", pod_container["envFrom"][1]["secretRef"]["name"])

    def test_contact_is_left_out_until_set_and_fetching_can_be_turned_off(self):
        config = self.named(render("module-conditions-api.met.enabled=false"), "ConfigMap", "module-conditions-api")["data"]
        self.assertNotIn("Conditions__Met__Contact", config)
        self.assertEqual("false", config["Conditions__Met__Enabled"])

    def test_frost_client_id_goes_into_the_secret_and_observations_can_be_turned_off(self):
        documents = render("module-conditions-api.frost.clientId=frost-test-id")
        config = self.named(documents, "ConfigMap", "module-conditions-api")["data"]
        self.assertEqual("true", config["Conditions__Frost__Enabled"])
        self.assertNotIn("Conditions__Frost__ClientId", config)
        secret = self.named(documents, "Secret", "module-conditions-api")["stringData"]
        self.assertEqual("frost-test-id", secret["Conditions__Frost__ClientId"])

        documents = render("module-conditions-api.frost.enabled=false")
        self.assertEqual("false", self.named(documents, "ConfigMap", "module-conditions-api")["data"]["Conditions__Frost__Enabled"])
        self.assertNotIn("Conditions__Frost__ClientId", self.named(documents, "Secret", "module-conditions-api")["stringData"])

    def test_sensor_readings_need_a_message_bus_connection_only_when_given(self):
        def secret(*values):
            return self.named(render(*values), "Secret", "module-conditions-api")["stringData"]
        self.assertNotIn("ConnectionStrings__MessageBus", secret())
        self.assertEqual("Endpoint=sb://bus/", secret("module-conditions-api.secrets.MessageBus=Endpoint=sb://bus/")["ConnectionStrings__MessageBus"])

    def test_api_is_internal_only_and_webui_discovers_it(self):
        documents = render()
        self.assertFalse(any(
            document["kind"] == "HTTPRoute" and document["metadata"].get("name", "").endswith("module-conditions-api")
            for document in documents
        ))
        self.assertEqual("ClusterIP", self.named(documents, "Service", "module-conditions-api")["spec"]["type"])
        config = self.named(documents, "ConfigMap", "webui")["data"]
        self.assertEqual("http://module-conditions-api/", config["services__module-conditions-api__http__0"])
        # The Statistics processor copies hourly conditions for the analysis (phase 3).
        config = self.named(documents, "ConfigMap", "module-statistics-processor")["data"]
        self.assertEqual("http://module-conditions-api/", config["services__module-conditions-api__http__0"])

    def test_migration_job_follows_the_api_setting(self):
        jobs = [
            doc for doc in render()
            if doc["kind"] == "Job" and doc["metadata"].get("labels", {}).get("velotime.io/migration-domain") == "conditions"
        ]
        self.assertEqual(1, len(jobs))
        self.assertIn("velotime-module-conditions-migration:", container(jobs[0])["image"])
        self.assertNotIn("conditions", [
            doc["metadata"].get("labels", {}).get("velotime.io/migration-domain")
            for doc in render("module-conditions-api.migration.enabled=false")
            if doc["kind"] == "Job"
        ])

    def test_apphost_matches_chart_dependencies(self):
        apphost = (ROOT / "src/AppHost/AppHost.cs").read_text()
        self.assertIn("conditionsapi.WaitForCompletion(conditionsmigrator)", apphost)
        self.assertIn(".WithReference(conditionsapi)", apphost)


if __name__ == "__main__":
    unittest.main()
