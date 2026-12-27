import re
import unittest

from test_messagebus_topology import ROOT, render
from test_migration_hooks import container


# Every module API and WebUI load the caller's permission snapshot from the Access API
# (Module.Common, https+http://module-access-api), so each needs its http endpoint.
CONSUMERS = (
    "module-facilities-api",
    "module-statistics-api",
    "module-timing-api",
    "module-profiles-api",
    "module-notifications-api",
    "module-displays-api",
    "module-challenges-api",
    "webui",
)
APPHOST_CONSUMERS = (
    "facilityapi",
    "statisticsapi",
    "timingapi",
    "profilesapi",
    "notificationsapi",
    "displaysapi",
    "conditionsapi",
    "challengesapi",
)


class AccessPlatformTests(unittest.TestCase):
    def named(self, documents, kind, app_name):
        return next(
            document for document in documents
            if document["kind"] == kind
            and (
                document["metadata"].get("labels", {}).get("app.kubernetes.io/name") == app_name
                or document["metadata"].get("name", "").endswith(app_name)
            )
        )

    def test_api_deploys_with_keycloak_and_runtime_secret_and_no_other_api_or_bus(self):
        documents = render(
            "global.oidcAuthority=https://auth.example.net/",
            "module-access-api.existingSecret=access-api-runtime",
        )
        config = self.named(documents, "ConfigMap", "module-access-api")["data"]
        self.assertEqual("https://auth.example.net/realms/velotime", config["ConnectionStrings__keycloak"])
        self.assertIn("OIDC_AUDIENCE", config)
        self.assertFalse([key for key in config if key.startswith("services__module-")])
        deployment = self.named(documents, "Deployment", "module-access-api")
        pod_container = container(deployment)
        self.assertIn("velotime-module-access-api:", pod_container["image"])
        self.assertEqual(8080, pod_container["ports"][0]["containerPort"])
        self.assertEqual("access-api-runtime", pod_container["envFrom"][1]["secretRef"]["name"])
        self.assertEqual("/health", pod_container["readinessProbe"]["httpGet"]["path"])
        self.assertEqual("/alive", pod_container["livenessProbe"]["httpGet"]["path"])

    def test_chart_managed_secret_has_database_and_shared_cache_only(self):
        secret = self.named(render(), "Secret", "module-access-api")["stringData"]
        self.assertIn("ConnectionStrings__velotimedb", secret)
        self.assertTrue(secret["ConnectionStrings__cache"].startswith("cache-service:6379,user=default,"))
        self.assertNotIn("ConnectionStrings__MessageBus", secret)
        self.assertNotIn("CLIENT_SECRET", secret)

    def test_api_is_internal_only(self):
        documents = render()
        self.assertFalse(any(
            document["kind"] == "HTTPRoute"
            and document["metadata"].get("name", "").endswith("module-access-api")
            for document in documents
        ))
        self.assertEqual("ClusterIP", self.named(documents, "Service", "module-access-api")["spec"]["type"])

    def test_every_module_api_and_webui_discover_access_api(self):
        documents = render()
        for consumer in CONSUMERS:
            with self.subTest(consumer=consumer):
                config = self.named(documents, "ConfigMap", consumer)["data"]
                self.assertEqual("http://module-access-api/", config.get("services__module-access-api__http__0"))

    def test_access_migration_job_is_enabled_by_api_migration_setting(self):
        jobs = [
            doc for doc in render()
            if doc["kind"] == "Job"
            and doc["metadata"].get("labels", {}).get("velotime.io/migration-domain") == "access"
        ]
        self.assertEqual(1, len(jobs))
        self.assertIn("velotime-module-access-migration:", container(jobs[0])["image"])
        self.assertNotIn("access", [
            doc["metadata"]["labels"]["velotime.io/migration-domain"]
            for doc in render("module-access-api.migration.enabled=false")
            if doc["kind"] == "Job" and "velotime.io/migration-domain" in doc["metadata"].get("labels", {})
        ])

    def test_apphost_matches_chart_dependencies(self):
        apphost = (ROOT / "src/AppHost/AppHost.cs").read_text()
        access = apphost[apphost.index('AddProject<Projects.VeloTime_Module_Access_Api>'):]
        access = access[:access.index(";")]
        for reference in ("cache", "velotimedb", "keycloak"):
            self.assertIn(f".WithReference({reference})", access)
        self.assertNotIn("servicebusconnection", access)
        self.assertNotIn("CLIENT_SECRET", access)
        self.assertNotRegex(access, r"WithReference\(\w+api\)")
        self.assertIn("accessapi.WaitForCompletion(accessmigrator)", apphost)
        consumers = re.search(r"foreach \(var moduleapi in new\[\] \{([^}]*)\}\)\s*\{\s*moduleapi\.WithReference\(accessapi\);", apphost)
        self.assertIsNotNone(consumers)
        self.assertEqual(set(APPHOST_CONSUMERS), {name.strip() for name in consumers.group(1).split(",")})
        frontend = apphost[apphost.index('AddProject<Projects.VeloTime_WebUI_Mud>'):]
        frontend = frontend[:frontend.index(";")]
        self.assertIn(".WithReference(accessapi)", frontend)


if __name__ == "__main__":
    unittest.main()
