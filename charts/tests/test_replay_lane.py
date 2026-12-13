import json
import unittest

from test_messagebus_topology import render, rendered_topics


# Replay lane from docs/production-cluster-plan.md Part 3: replayed passings bypass the live session subscriptions.
class ReplayLaneTests(unittest.TestCase):
    LANES = {
        "module-timing-processor": "Timing__Processor__Mode",
        "module-statistics-processor": "Statistics__Processor__Mode",
    }

    @classmethod
    def setUpClass(cls):
        cls.documents = render(release="velotime")

    def named(self, documents, kind, name):
        matches = [d for d in documents if d["kind"] == kind and d["metadata"]["name"] == name]
        self.assertEqual(1, len(matches), f"{kind} {name}")
        return matches[0]

    def test_each_processor_has_a_replay_deployment_of_the_same_image(self):
        for chart, mode_key in self.LANES.items():
            with self.subTest(chart=chart):
                live = self.named(self.documents, "Deployment", f"velotime-{chart}")
                replay = self.named(self.documents, "Deployment", f"velotime-{chart}-replay")
                live_container = live["spec"]["template"]["spec"]["containers"][0]
                replay_container = replay["spec"]["template"]["spec"]["containers"][0]
                self.assertEqual(live_container["image"], replay_container["image"])
                self.assertEqual(1, replay["spec"]["replicas"])
                self.assertNotEqual(live["spec"]["selector"], replay["spec"]["selector"])
                sources = replay_container["envFrom"]
                # The processor's own settings and Secret, then the replay ConfigMap last so its mode wins.
                self.assertEqual(
                    [f"velotime-{chart}", f"velotime-{chart}-replay"],
                    [s["configMapRef"]["name"] for s in sources if "configMapRef" in s])
                self.assertEqual(f"velotime-{chart}", next(s["secretRef"]["name"] for s in sources if "secretRef" in s))
                config = self.named(self.documents, "ConfigMap", f"velotime-{chart}-replay")
                self.assertEqual("Replay", config["data"][mode_key])
                live_sources = live_container["envFrom"]
                self.assertNotIn(f"velotime-{chart}-replay",
                                 [s["configMapRef"]["name"] for s in live_sources if "configMapRef" in s])

    def test_replay_lane_can_be_disabled_and_scaled(self):
        documents = render("module-timing-processor.replay.enabled=false",
                           "module-statistics-processor.replay.replicaCount=2",
                           "module-statistics-processor.replay.consumers=8", release="velotime")
        names = {d["metadata"]["name"] for d in documents}
        self.assertNotIn("velotime-module-timing-processor-replay", names)
        replay = self.named(documents, "Deployment", "velotime-module-statistics-processor-replay")
        self.assertEqual(2, replay["spec"]["replicas"])
        self.named(documents, "PodDisruptionBudget", "velotime-module-statistics-processor-replay")
        config = self.named(documents, "ConfigMap", "velotime-module-statistics-processor-replay")
        self.assertEqual("8", config["data"]["Statistics__Processor__ReplayConsumers"])

    def test_replay_lane_has_no_keda_objects_by_default(self):
        kinds = {d["kind"] for d in self.documents}
        self.assertNotIn("ScaledObject", kinds)
        self.assertNotIn("TriggerAuthentication", kinds)

    def test_autoscaling_scales_each_replay_lane_on_its_subscription(self):
        documents = render("module-timing-processor.replay.autoscaling.enabled=true",
                           "module-statistics-processor.replay.autoscaling.enabled=true",
                           "module-statistics-processor.replay.autoscaling.maxReplicas=3", release="velotime")
        lanes = {
            "module-timing-processor": ("velotime-agent", "timing-replay", 2),
            "module-statistics-processor": ("velotime-timing", "statistics-replay", 3),
        }
        for chart, (topic, subscription, max_replicas) in lanes.items():
            with self.subTest(chart=chart):
                name = f"velotime-{chart}-replay"
                deployment = self.named(documents, "Deployment", name)
                # KEDA owns the replica count, so an upgrade does not reset it.
                self.assertNotIn("replicas", deployment["spec"])
                scaled = self.named(documents, "ScaledObject", name)["spec"]
                self.assertEqual(name, scaled["scaleTargetRef"]["name"])
                self.assertEqual((0, max_replicas, 600), (scaled["minReplicaCount"], scaled["maxReplicaCount"], scaled["cooldownPeriod"]))
                trigger = scaled["triggers"][0]
                self.assertEqual("azure-servicebus", trigger["type"])
                self.assertEqual((topic, subscription, "500"), (
                    trigger["metadata"]["topicName"], trigger["metadata"]["subscriptionName"], trigger["metadata"]["messageCount"]))
                self.assertEqual(name, trigger["authenticationRef"]["name"])
                auth = self.named(documents, "TriggerAuthentication", name)["spec"]["secretTargetRef"]
                self.assertEqual([{"parameter": "connection", "name": "velotime-messagebus-management",
                                   "key": "ConnectionStrings__MessageBusManagement"}], auth)
                self.assertNotIn(name, {d["metadata"]["name"] for d in documents if d["kind"] == "PodDisruptionBudget"})

    def live_claims(self, documents):
        return self.named(documents, "ConfigMap", "velotime-module-statistics-processor")["data"].get(
            "Statistics__Recompute__Claims")

    def test_statistics_replay_lane_is_the_background_recompute_lane(self):
        config = self.named(self.documents, "ConfigMap", "velotime-module-statistics-processor-replay")
        self.assertEqual("Background", config["data"]["Statistics__Recompute__Claims"])
        timing = self.named(self.documents, "ConfigMap", "velotime-module-timing-processor-replay")
        self.assertNotIn("Statistics__Recompute__Claims", timing["data"])
        # An always-running lane drains background recomputes, so the live processor keeps to live passings.
        self.assertEqual("Live", self.live_claims(self.documents))

    def test_live_processor_claims_everything_unless_a_lane_drains_background_recomputes(self):
        cases = {
            "lane disabled": (["module-statistics-processor.replay.enabled=false"], None),
            "scaled on replays only": (["module-statistics-processor.replay.autoscaling.enabled=true"], None),
            "scaled on the recompute backlog": (["module-statistics-processor.replay.autoscaling.enabled=true",
                                                 "module-statistics-processor.replay.autoscaling.database.enabled=true"], "Live"),
            "explicit": (["module-statistics-processor.replay.enabled=false",
                          "module-statistics-processor.recompute.claims=Live"], "Live"),
        }
        for case, (settings, expected) in cases.items():
            with self.subTest(case=case):
                self.assertEqual(expected, self.live_claims(render(*settings, release="velotime")))

    def test_database_trigger_scales_the_statistics_lane_on_due_background_recomputes(self):
        documents = render("module-timing-processor.replay.autoscaling.enabled=true",
                           "module-timing-processor.replay.autoscaling.database.enabled=true",
                           "module-statistics-processor.existingSecret=module-statistics-processor",
                           "module-statistics-processor.replay.autoscaling.enabled=true",
                           "module-statistics-processor.replay.autoscaling.database.enabled=true",
                           "module-statistics-processor.replay.autoscaling.database.targetRows=50", release="velotime")
        name = "velotime-module-statistics-processor-replay"
        triggers = self.named(documents, "ScaledObject", name)["spec"]["triggers"]
        self.assertEqual(["azure-servicebus", "postgresql"], [t["type"] for t in triggers])
        database = triggers[1]
        self.assertEqual("SELECT count(*) FROM statistics.recompute_request WHERE claim_priority > 0 "
                         "AND (not_before_utc IS NULL OR not_before_utc <= now())", database["metadata"]["query"])
        self.assertEqual(("50", "0"), (database["metadata"]["targetQueryValue"],
                                       database["metadata"]["activationTargetQueryValue"]))
        self.assertEqual(f"{name}-database", database["authenticationRef"]["name"])
        auth = self.named(documents, "TriggerAuthentication", f"{name}-database")["spec"]["secretTargetRef"]
        self.assertEqual([{"parameter": "connection", "name": "module-statistics-processor", "key": "VELOTIMEDB_URI"}], auth)
        # Timing has no recompute queue: its lane keeps the Service Bus trigger only.
        timing = self.named(documents, "ScaledObject", "velotime-module-timing-processor-replay")["spec"]["triggers"]
        self.assertEqual(["azure-servicebus"], [t["type"] for t in timing])
        self.assertNotIn("velotime-module-timing-processor-replay-database",
                         {d["metadata"]["name"] for d in documents if d["kind"] == "TriggerAuthentication"})

    def test_topology_routes_replays_to_session_free_subscriptions(self):
        subscriptions = {
            (topic["name"], subscription["name"]): subscription
            for topic in rendered_topics(self.documents)
            for subscription in topic["subscriptions"]
        }
        lanes = {
            ("velotime-agent", "timing", "timing-replay"): ("PassingObservedV1", "ReplayRequestId"),
            ("velotime-timing", "statistics", "statistics-replay"): ("PassingRecordedV1", "Replay"),
        }
        for (topic, live_name, replay_name), (rule_name, header) in lanes.items():
            with self.subTest(topic=topic):
                live = subscriptions[(topic, live_name)]
                replay = subscriptions[(topic, replay_name)]
                self.assertTrue(live["requiresSession"])
                self.assertFalse(replay["requiresSession"])
                live_rule = next(r for r in live["rules"] if r["name"] == rule_name)
                replay_rules = {r["name"]: r["sqlFilter"] for r in replay["rules"]}
                self.assertEqual(f"MessageName = '{rule_name}' AND {header} IS NULL", live_rule["sqlFilter"])
                self.assertEqual({rule_name: f"MessageName = '{rule_name}' AND {header} IS NOT NULL"}, replay_rules)


if __name__ == "__main__":
    unittest.main()
