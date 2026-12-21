import unittest

from test_messagebus_topology import render
from test_migration_hooks import container


class McpPlatformTests(unittest.TestCase):
    """The MCP server for AI assistants (docs/mcp-server-plan.md, phase 1): off by default, its own host when on."""

    def named(self, documents, kind, name):
        return [document for document in documents
                if document["kind"] == kind and document["metadata"].get("name", "").endswith(name)
                and not document["metadata"]["name"].endswith("-" + name + "-x")]

    def test_off_by_default(self):
        documents = render()
        self.assertEqual([], [d for d in documents if d["metadata"].get("name", "").endswith("-mcp") or d["metadata"].get("name") == "mcp"])

    def test_on_deploys_the_server_behind_its_host_with_the_api_addresses(self):
        documents = render("mcp.enabled=true", "mcp.httpRoute.hostnames[0]=mcp.example.net")
        deployment = self.named(documents, "Deployment", "mcp")
        self.assertEqual(1, len(deployment))
        pod_container = container(deployment[0])
        self.assertIn("velotime-mcp:", pod_container["image"])
        self.assertEqual({"maxUnavailable": 0, "maxSurge": 1}, deployment[0]["spec"]["strategy"]["rollingUpdate"])
        config = self.named(documents, "ConfigMap", "mcp")[0]["data"]
        for module in ("statistics", "facilities", "conditions", "access"):
            self.assertEqual(f"http://module-{module}-api/", config[f"services__module-{module}-api__http__0"])
        self.assertNotIn("services__module-export-api__http__0", config)
        route = self.named(documents, "HTTPRoute", "mcp")[0]
        self.assertEqual(["mcp.example.net"], route["spec"]["hostnames"])
        self.assertEqual("mcp", route["spec"]["rules"][0]["backendRefs"][0]["name"])
        # Only the MCP endpoints and the Protected Resource Metadata are routed; /health and /alive stay inside.
        # /public is the endpoint without sign-in (the track tools only).
        self.assertEqual([{"path": {"type": "Exact", "value": "/"}},
                          {"path": {"type": "Exact", "value": "/public"}},
                          {"path": {"type": "PathPrefix", "value": "/.well-known/oauth-protected-resource"}}],
                         route["spec"]["rules"][0]["matches"])
        self.assertEqual(1, len(self.named(documents, "Service", "mcp")))
        # No Keycloak sign-in until oauth.resource is set.
        self.assertNotIn("Mcp__OAuth__Resource", config)

    def test_oauth_names_the_resource_and_the_realm_and_signs_the_exchange_with_the_pod_identity(self):
        documents = render("mcp.enabled=true", "global.oidcAuthority=https://auth.example.net",
                           "mcp.oauth.resource=https://mcp.example.net/", "mcp.keycloakIdentity.enabled=true")
        config = self.named(documents, "ConfigMap", "mcp")[0]["data"]
        self.assertEqual("https://mcp.example.net/", config["Mcp__OAuth__Resource"])
        self.assertEqual("velotime.mcp.server", config["Mcp__OAuth__ClientId"])
        self.assertEqual("velotime-mcp", config["Mcp__OAuth__Scope"])
        self.assertEqual("https://auth.example.net/realms/velotime", config["ConnectionStrings__keycloak"])
        deployment = self.named(documents, "Deployment", "mcp")[0]
        env = {item["name"]: item.get("value") for item in container(deployment).get("env", [])}
        self.assertEqual("/var/run/secrets/velotime/identity/token", env["KeycloakIdentity__TokenPath"])
        # The ServiceAccount Keycloak binds the exchange client to (release velotime: velotime-mcp).
        self.assertTrue(deployment["spec"]["template"]["spec"]["serviceAccountName"].endswith("-mcp"))
        self.assertEqual(1, len(self.named(documents, "ServiceAccount", "mcp")))

    def test_webui_shows_the_server_address_only_when_set(self):
        self.assertNotIn("Mcp__Url", self.named(render(), "ConfigMap", "webui")[0]["data"])
        config = self.named(render("webui.mcpUrl=https://mcp.example.net/"), "ConfigMap", "webui")[0]["data"]
        self.assertEqual("https://mcp.example.net/", config["Mcp__Url"])


if __name__ == "__main__":
    unittest.main()
