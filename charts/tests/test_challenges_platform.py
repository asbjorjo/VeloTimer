import json
import unittest

from test_messagebus_topology import ROOT, render
from test_migration_hooks import container


class ChallengesPlatformTests(unittest.TestCase):
    """Challenges (docs/challenges-plan.md): the Challenges API, its Statistics client and its migration."""

    def named(self, documents, kind, app_name):
        return next(
            document for document in documents
            if document["kind"] == kind
            and (
                document["metadata"].get("labels", {}).get("app.kubernetes.io/name") == app_name
                or app_name in document["metadata"].get("name", "")
            )
        )

    def test_api_deploys_with_keycloak_the_services_it_reads_and_a_runtime_secret(self):
        documents = render(
            "global.oidcAuthority=https://auth.example.net/",
            "module-challenges-api.existingSecret=challenges-api-runtime",
            "module-challenges-api.replicaCount=2",
        )
        config = self.named(documents, "ConfigMap", "module-challenges-api")["data"]
        self.assertEqual("https://auth.example.net/realms/velotime", config["ConnectionStrings__keycloak"])
        self.assertIn("OIDC_AUDIENCE", config)
        self.assertEqual({f"services__module-{module}-api__http__0" for module in ("statistics", "facilities", "notifications", "access")},
                         {key for key in config if key.startswith("services__module-")})
        deployment = self.named(documents, "Deployment", "module-challenges-api")
        self.assertEqual(2, deployment["spec"]["replicas"])
        self.named(documents, "PodDisruptionBudget", "module-challenges-api")
        pod_container = container(deployment)
        self.assertIn("velotime-module-challenges-api:", pod_container["image"])
        self.assertEqual("challenges-api-runtime", pod_container["envFrom"][1]["secretRef"]["name"])
        self.assertEqual("/health", pod_container["readinessProbe"]["httpGet"]["path"])

    def test_chart_managed_secret_has_database_cache_and_client_secret(self):
        secret = self.named(render("module-challenges-api.secrets.clientSecret=s3cret"), "Secret",
                            "module-challenges-api")["stringData"]
        self.assertIn("ConnectionStrings__velotimedb", secret)
        self.assertTrue(secret["ConnectionStrings__cache"].startswith("cache-service:6379,user=default,"))
        self.assertEqual("s3cret", secret["CLIENT_SECRET"])
        self.assertNotIn("CLIENT_SECRET", self.named(render(), "Secret", "module-challenges-api")["stringData"])

    def test_pod_identity_can_replace_the_client_secret(self):
        documents = render("module-challenges-api.keycloakIdentity.enabled=true",
                           "global.oidcAuthority=https://auth.example.net/")
        spec = self.named(documents, "Deployment", "module-challenges-api")["spec"]["template"]["spec"]
        self.assertTrue(spec["serviceAccountName"].endswith("module-challenges-api"))
        self.assertIn("KeycloakIdentity__TokenPath", [entry["name"] for entry in spec["containers"][0]["env"]])

    def test_api_is_internal_only_and_webui_discovers_it(self):
        documents = render()
        self.assertFalse(any(
            document["kind"] == "HTTPRoute" and document["metadata"].get("name", "").endswith("module-challenges-api")
            for document in documents
        ))
        self.assertEqual("ClusterIP", self.named(documents, "Service", "module-challenges-api")["spec"]["type"])
        config = self.named(documents, "ConfigMap", "webui")["data"]
        self.assertEqual("http://module-challenges-api/", config["services__module-challenges-api__http__0"])
        # Info screens read a challenge without a token, which only works while the API has no route from outside.
        displays = self.named(documents, "ConfigMap", "module-displays-api")["data"]
        self.assertEqual("http://module-challenges-api/", displays["services__module-challenges-api__http__0"])

    def test_migration_job_follows_the_api_migration_setting(self):
        def jobs(*values):
            return [
                doc for doc in render(*values)
                if doc["kind"] == "Job"
                and doc["metadata"].get("labels", {}).get("velotime.io/migration-domain") == "challenges"
            ]

        self.assertIn("velotime-module-challenges-migration:", container(jobs()[0])["image"])
        self.assertEqual([], jobs("module-challenges-api.migration.enabled=false"))

    def test_apphost_and_development_realm_have_the_service_client(self):
        apphost = (ROOT / "src/AppHost/AppHost.cs").read_text()
        self.assertIn("challengesapi.WaitForCompletion(challengesmigrator)", apphost)
        self.assertIn(".WithReference(challengesapi)", apphost)
        realm = json.loads((ROOT / "config/keycloak/realms/velotime-realm.json").read_text())
        client = next(c for c in realm["clients"] if c["clientId"] == "velotime.challenges.api")
        self.assertTrue(client["serviceAccountsEnabled"])
        user = next(u for u in realm["users"] if u.get("serviceAccountClientId") == client["clientId"])
        self.assertEqual(["challenges-api"], user["realmRoles"])


if __name__ == "__main__":
    unittest.main()
