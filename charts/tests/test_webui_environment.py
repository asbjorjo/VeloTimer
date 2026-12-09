import unittest

from test_messagebus_topology import render


# The WebUI runs as Production unless a cluster opts into Development, and always trusts the gateway's forwarded
# scheme (TLS ends at the gateway; sign-in redirects, cookies and HSTS need https).
class WebUiEnvironmentTests(unittest.TestCase):
    def config(self, *settings):
        documents = render(*settings)
        return next(d for d in documents if d["kind"] == "ConfigMap" and d["metadata"]["name"].endswith("-webui"))["data"]

    def test_defaults_to_production(self):
        data = self.config()
        self.assertEqual("Production", data["ASPNETCORE_ENVIRONMENT"])
        self.assertEqual("Production", data["DOTNET_ENVIRONMENT"])
        self.assertEqual("true", data["ASPNETCORE_FORWARDEDHEADERS_ENABLED"])

    def test_a_cluster_can_choose_development(self):
        data = self.config("webui.environment=Development")
        self.assertEqual("Development", data["ASPNETCORE_ENVIRONMENT"])
        self.assertEqual("Development", data["DOTNET_ENVIRONMENT"])
        self.assertEqual("true", data["ASPNETCORE_FORWARDEDHEADERS_ENABLED"])


if __name__ == "__main__":
    unittest.main()
