import unittest

from test_messagebus_topology import render


# Rollout settings from docs/production-cluster-plan.md Part 2: no API gap during upgrades or node drains.
class RolloutSettingsTests(unittest.TestCase):
    HTTP_SERVICES = ("webui", "module-timing-api", "module-statistics-api", "module-facilities-api",
                     "module-profiles-api", "module-notifications-api", "module-displays-api", "module-access-api")
    PROCESSORS = ("module-timing-processor", "module-statistics-processor")

    @classmethod
    def setUpClass(cls):
        cls.documents = render()

    def deployment(self, documents, name):
        matches = [d for d in documents if d["kind"] == "Deployment" and d["metadata"]["name"].endswith(name)]
        self.assertEqual(1, len(matches), name)
        return matches[0]

    def test_every_deployment_rolls_without_losing_a_ready_pod_and_spreads_over_nodes(self):
        for name in self.HTTP_SERVICES + self.PROCESSORS:
            with self.subTest(deployment=name):
                spec = self.deployment(self.documents, name)["spec"]
                self.assertEqual({"maxUnavailable": 0, "maxSurge": 1}, spec["strategy"]["rollingUpdate"])
                spread = spec["template"]["spec"]["topologySpreadConstraints"][0]
                self.assertEqual("kubernetes.io/hostname", spread["topologyKey"])
                self.assertEqual("ScheduleAnyway", spread["whenUnsatisfiable"])
                self.assertEqual(spec["selector"]["matchLabels"], spread["labelSelector"]["matchLabels"])

    def test_every_deployment_restarts_when_its_secrets_or_config_maps_change(self):
        # Every VeloTime Deployment; the bundled Valkey (cache-service, off in the clusters) is a third-party chart.
        deployments = [d for d in self.documents
                       if d["kind"] == "Deployment" and d["metadata"]["name"] != "cache-service"]
        self.assertEqual(12, len(deployments))
        for deployment in deployments:
            with self.subTest(deployment=deployment["metadata"]["name"]):
                self.assertEqual("true", deployment["metadata"]["annotations"]["reloader.stakater.com/auto"])

    def test_http_services_have_probes_drain_and_min_ready(self):
        for name in self.HTTP_SERVICES:
            with self.subTest(deployment=name):
                spec = self.deployment(self.documents, name)["spec"]
                container = spec["template"]["spec"]["containers"][0]
                self.assertEqual(5, spec["minReadySeconds"])
                self.assertEqual("/alive", container["startupProbe"]["httpGet"]["path"])
                self.assertEqual("/health", container["readinessProbe"]["httpGet"]["path"])
                self.assertEqual("/alive", container["livenessProbe"]["httpGet"]["path"])
                self.assertEqual("http", container["readinessProbe"]["httpGet"]["port"])
                self.assertEqual(5, container["lifecycle"]["preStop"]["sleep"]["seconds"])
                self.assertEqual(30, spec["template"]["spec"]["terminationGracePeriodSeconds"])
                self.assertIn("cpu", container["resources"]["requests"])

    def test_processors_have_no_http_probes_and_a_longer_grace_period(self):
        for name in self.PROCESSORS:
            with self.subTest(deployment=name):
                spec = self.deployment(self.documents, name)["spec"]
                container = spec["template"]["spec"]["containers"][0]
                for key in ("startupProbe", "readinessProbe", "livenessProbe", "lifecycle"):
                    self.assertNotIn(key, container)
                self.assertNotIn("minReadySeconds", spec)
                self.assertEqual(60, spec["template"]["spec"]["terminationGracePeriodSeconds"])

    def test_disruption_budget_only_for_more_than_one_replica(self):
        self.assertEqual([], [d for d in self.documents if d["kind"] == "PodDisruptionBudget"])
        documents = render("webui.replicaCount=2", "module-timing-api.replicaCount=2")
        budgets = {d["metadata"]["name"]: d for d in documents if d["kind"] == "PodDisruptionBudget"}
        self.assertEqual(2, len(budgets))
        for name in ("webui", "module-timing-api"):
            budget = next(b for n, b in budgets.items() if n.endswith(name))
            self.assertEqual(1, budget["spec"]["maxUnavailable"])
            self.assertEqual(self.deployment(documents, name)["spec"]["selector"]["matchLabels"],
                             budget["spec"]["selector"]["matchLabels"])

    def test_cluster_overrides(self):
        documents = render("webui.rollout.preStopSleepSeconds=0", "webui.rollout.terminationGracePeriodSeconds=90",
                           "webui.probes.enabled=false", "webui.resources.requests.cpu=200m")
        spec = self.deployment(documents, "webui")["spec"]
        container = spec["template"]["spec"]["containers"][0]
        self.assertNotIn("lifecycle", container)
        self.assertNotIn("readinessProbe", container)
        self.assertEqual(90, spec["template"]["spec"]["terminationGracePeriodSeconds"])
        self.assertEqual("200m", container["resources"]["requests"]["cpu"])


if __name__ == "__main__":
    unittest.main()
