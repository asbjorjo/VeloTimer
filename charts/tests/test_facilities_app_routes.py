import unittest

from test_messagebus_topology import render


# Apps read facilities, layouts and course points on the API host (docs/app-developer-guide.md). The route is off
# unless a cluster opts in, and then only anonymous GET reads and the API docs go out.
class FacilitiesAppRouteTests(unittest.TestCase):
    def route(self, documents):
        return [d for d in documents if d["kind"] == "HTTPRoute" and d["metadata"]["name"] == "module-facilities-api"]

    def docs_setting(self, documents):
        config = next(d for d in documents
                      if d["kind"] == "ConfigMap" and d["metadata"]["name"].endswith("module-facilities-api"))
        return config["data"]["OpenApi__Enabled"]

    def test_route_and_docs_are_off_by_default(self):
        documents = render()
        self.assertEqual([], self.route(documents))
        self.assertEqual("false", self.docs_setting(documents))

    def test_enabled_route_exposes_only_app_reads_and_docs(self):
        documents = render("module-facilities-api.httpRoute.enabled=true",
                           "module-facilities-api.httpRoute.hostnames[0]=api.example.test",
                           "module-facilities-api.openApi.enabled=true")
        route = self.route(documents)[0]["spec"]
        self.assertEqual(["api.example.test"], route["hostnames"])
        matches = [match for rule in route["rules"] for match in rule["matches"]]
        self.assertTrue(all(match.get("method") == "GET" for match in matches))
        self.assertEqual(
            {"/api/facilities/facility", "/api/facilities/coursepoint", "/api/facilities/subscriptions",
             "/api/facilities/openapi", "/api/facilities/swagger"},
            {match["path"]["value"] for match in matches})
        self.assertNotIn("/api/facilities", {match["path"]["value"] for match in matches})
        self.assertEqual("true", self.docs_setting(documents))


if __name__ == "__main__":
    unittest.main()
