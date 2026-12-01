import unittest

from test_messagebus_topology import render


# The Statistics API serves its OpenAPI document and Swagger UI under /api/statistics only when OpenApi__Enabled is
# true. The chart keeps them off unless a cluster (dev) opts in with openApi.enabled.
class StatisticsApiDocsTests(unittest.TestCase):
    def setting(self, documents):
        config = next(d for d in documents
                      if d["kind"] == "ConfigMap" and d["metadata"]["name"].endswith("module-statistics-api"))
        return config["data"]["OpenApi__Enabled"]

    def test_docs_are_off_by_default(self):
        self.assertEqual("false", self.setting(render()))

    def test_docs_turn_on_with_open_api_enabled(self):
        self.assertEqual("true", self.setting(render("module-statistics-api.openApi.enabled=true")))


if __name__ == "__main__":
    unittest.main()
