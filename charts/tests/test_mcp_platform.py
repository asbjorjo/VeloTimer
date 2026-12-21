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
        # Only the MCP endpoint itself is public; /health and /alive stay inside the cluster.
        self.assertEqual([{"path": {"type": "Exact", "value": "/"}}], route["spec"]["rules"][0]["matches"])
        self.assertEqual(1, len(self.named(documents, "Service", "mcp")))


if __name__ == "__main__":
    unittest.main()
