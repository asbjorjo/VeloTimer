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

    def test_timing_and_facilities_services_get_their_own_service_accounts(self):
        for chart in ("module-timing-processor", "module-timing-api", "module-facilities-api", "module-conditions-api",
                      "module-statistics-api"):
            with self.subTest(chart=chart):
                name = f"topology-test-{chart}"
                documents = render(
                    ENABLED[0],
                    f"{chart}.azureIdentity.enabled=true",
                    f"{chart}.azureIdentity.keycloakClientId=velotime.azure.{chart[len('module-'):]}",
                    f"{chart}.azureIdentity.serviceBusNamespace=velotime-test.servicebus.windows.net",
                )
                self.assertIn(name, by_kind(documents, "ServiceAccount"))
                deployments = {k: v for k, v in by_kind(documents, "Deployment").items() if k.startswith(name)}
                self.assertTrue(deployments)
                for deployment_name, deployment in deployments.items():
                    spec = deployment["spec"]["template"]["spec"]
                    self.assertEqual(name, spec["serviceAccountName"], deployment_name)
                    self.assertEqual("velotime-test.servicebus.windows.net",
                                     env(deployment)["MessageBus__FullyQualifiedNamespace"], deployment_name)

    def test_topology_job_uses_a_hook_service_account_and_keeps_the_secret_optional(self):
        topology = "topology-test-messagebus-topology"
        plain = by_kind(render(), "Job")[topology]
        secret_ref = plain["spec"]["template"]["spec"]["containers"][0]["env"][1]["valueFrom"]["secretKeyRef"]
        self.assertNotIn("optional", secret_ref)
        self.assertNotIn(topology, by_kind(render(), "ServiceAccount"))

        documents = render(
            ENABLED[0],
            "messageBusTopology.azureIdentity.enabled=true",
            "messageBusTopology.azureIdentity.keycloakClientId=velotime.azure.messagebus-topology",
            "messageBusTopology.azureIdentity.serviceBusNamespace=velotime-test.servicebus.windows.net",
            "messageBusTopology.azureIdentity.tenantId=tenant",
        )
        account = by_kind(documents, "ServiceAccount")[topology]
        # Hooks run before release resources, so the account must be a hook that sorts before the Job.
        self.assertEqual("pre-install,pre-upgrade", account["metadata"]["annotations"]["helm.sh/hook"])
        job = by_kind(documents, "Job")[topology]
        self.assertLess(int(account["metadata"]["annotations"]["helm.sh/hook-weight"]),
                        int(job["metadata"]["annotations"]["helm.sh/hook-weight"]))
        spec = job["spec"]["template"]["spec"]
        self.assertEqual(topology, spec["serviceAccountName"])
        container = spec["containers"][0]
        entries = {e["name"]: e for e in container["env"]}
        self.assertTrue(entries["ConnectionStrings__MessageBusManagement"]["valueFrom"]["secretKeyRef"]["optional"])
        self.assertEqual("velotime.azure.messagebus-topology", entries["AzureIdentity__KeycloakClientId"]["value"])
        self.assertEqual("https://auth.example.test/realms/velotime", entries["ConnectionStrings__keycloak"]["value"])
        self.assertEqual("tenant", entries["AzureIdentity__TenantId"]["value"])
        # The managed identity's client ID is not in values, so it comes from the job's Secret.
        self.assertEqual("AzureIdentity__ClientId", entries["AzureIdentity__ClientId"]["valueFrom"]["secretKeyRef"]["key"])
        token = next(v for v in spec["volumes"] if v["name"] == "pod-identity")["projected"]["sources"][0]
        self.assertEqual("https://auth.example.test/realms/velotime", token["serviceAccountToken"]["audience"])

    def test_keycloak_identity_alone_mounts_the_token_without_azure_settings(self):
        for chart in ("webui", "module-statistics-processor"):
            with self.subTest(chart=chart):
                name = f"topology-test-{chart}"
                documents = render(ENABLED[0], f"{chart}.keycloakIdentity.enabled=true")
                self.assertIn(name, by_kind(documents, "ServiceAccount"))
                deployments = {k: v for k, v in by_kind(documents, "Deployment").items() if k.startswith(name)}
                self.assertTrue(deployments)
                for deployment_name, deployment in deployments.items():
                    spec = deployment["spec"]["template"]["spec"]
                    self.assertEqual(name, spec["serviceAccountName"], deployment_name)
                    values = env(deployment)
                    self.assertEqual("/var/run/secrets/velotime/identity/token", values["KeycloakIdentity__TokenPath"])
                    self.assertFalse([k for k in values if k.startswith("AzureIdentity__")], deployment_name)
                    token = next(v for v in spec["volumes"] if v["name"] == "pod-identity")
                    self.assertEqual("https://auth.example.test/realms/velotime",
                                     token["projected"]["sources"][0]["serviceAccountToken"]["audience"])

    def test_both_identities_share_one_token(self):
        documents = render(*ENABLED, "module-statistics-processor.keycloakIdentity.enabled=true")
        values = env(by_kind(documents, "Deployment")[PROCESSOR])
        self.assertEqual(values["KeycloakIdentity__TokenPath"], values["AzureIdentity__TokenPath"])
        self.assertNotIn("KeycloakIdentity__Scope", values)
        self.assertNotIn("AzureIdentity__KeycloakScope", values)

    def test_one_client_for_azure_and_apis_requests_scopes(self):
        documents = render(*ENABLED, "module-statistics-processor.keycloakIdentity.enabled=true",
                           "module-statistics-processor.keycloakIdentity.scope=velotime",
                           "module-statistics-processor.azureIdentity.keycloakClientId=velotime.statistics.processor",
                           "module-statistics-processor.azureIdentity.keycloakScope=velotime.azure.statistics-processor")
        values = env(by_kind(documents, "Deployment")[PROCESSOR])
        self.assertEqual("velotime", values["KeycloakIdentity__Scope"])
        self.assertEqual("velotime.statistics.processor", values["AzureIdentity__KeycloakClientId"])
        self.assertEqual("velotime.azure.statistics-processor", values["AzureIdentity__KeycloakScope"])


if __name__ == "__main__":
    unittest.main()
