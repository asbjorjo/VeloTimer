import unittest

from test_messagebus_topology import render


PROCESSOR = "topology-test-module-statistics-processor"
ENABLED = (
    "global.oidcAuthority=https://auth.example.test/",
    "module-statistics-processor.azureIdentity.enabled=true",
    "module-statistics-processor.azureIdentity.keycloakClientId=velotime.azure.statistics-processor",
    "module-statistics-processor.azureIdentity.serviceBusNamespace=velotime-test.servicebus.windows.net",
)


def by_kind(documents, kind):
    return {doc["metadata"]["name"]: doc for doc in documents if doc["kind"] == kind}


def env(deployment):
    container = deployment["spec"]["template"]["spec"]["containers"][0]
    return {e["name"]: e.get("value") for e in container.get("env", [])}


# Keycloak-brokered Azure identity (docs/azure-workload-identity-plan.md): the Statistics processor gets its own
# ServiceAccount and a projected token for the Keycloak realm, which Keycloak swaps for an Entra client assertion.
class AzureIdentityTests(unittest.TestCase):
    def test_off_by_default(self):
        documents = render()
        self.assertNotIn(PROCESSOR, by_kind(documents, "ServiceAccount"))
        for name, deployment in by_kind(documents, "Deployment").items():
            if name == "cache-service":
                continue
            spec = deployment["spec"]["template"]["spec"]
            self.assertNotIn("serviceAccountName", spec, name)
            self.assertFalse([k for k in env(deployment) if k.startswith("AzureIdentity__")], name)

    def test_processor_and_replay_lane_share_one_service_account_and_token_audience(self):
        documents = render(*ENABLED)
        account = by_kind(documents, "ServiceAccount")[PROCESSOR]
        self.assertFalse(account["automountServiceAccountToken"])

        deployments = by_kind(documents, "Deployment")
        for name in (PROCESSOR, f"{PROCESSOR}-replay"):
            with self.subTest(deployment=name):
                spec = deployments[name]["spec"]["template"]["spec"]
                self.assertEqual(PROCESSOR, spec["serviceAccountName"])
                token = spec["volumes"][0]["projected"]["sources"][0]["serviceAccountToken"]
                self.assertEqual("https://auth.example.test/realms/velotime", token["audience"])
                self.assertLessEqual(token["expirationSeconds"], 3600)
                mount = spec["containers"][0]["volumeMounts"][0]
                values = env(deployments[name])
                self.assertEqual(f"{mount['mountPath']}/{token['path']}", values["AzureIdentity__TokenPath"])
                self.assertEqual("velotime.azure.statistics-processor", values["AzureIdentity__KeycloakClientId"])
                self.assertEqual("velotime-test.servicebus.windows.net", values["MessageBus__FullyQualifiedNamespace"])
                # Managed identity IDs come from the Secret unless set as values.
                self.assertNotIn("AzureIdentity__ClientId", values)

        # Other services keep the default ServiceAccount.
        self.assertNotIn("serviceAccountName", deployments["topology-test-module-timing-processor"]["spec"]["template"]["spec"])

    def test_managed_identity_values_and_required_settings(self):
        documents = render(*ENABLED, "module-statistics-processor.azureIdentity.clientId=client",
                           "module-statistics-processor.azureIdentity.tenantId=tenant")
        values = env(by_kind(documents, "Deployment")[PROCESSOR])
        self.assertEqual("client", values["AzureIdentity__ClientId"])
        self.assertEqual("tenant", values["AzureIdentity__TenantId"])

        with self.assertRaisesRegex(AssertionError, "oidcAuthority"):
            render(*ENABLED[1:])
        with self.assertRaisesRegex(AssertionError, "keycloakClientId"):
            render(ENABLED[0], ENABLED[1])


if __name__ == "__main__":
    unittest.main()
