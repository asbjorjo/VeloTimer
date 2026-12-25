import unittest

from test_messagebus_topology import render


class StatisticsApiRouteTests(unittest.TestCase):
    """The API host's routes mark every request as coming from outside the cluster (OutsideCallers.cs)."""

    def test_every_rule_marks_requests_from_outside(self):
        documents = render("module-statistics-api.httpRoute.enabled=true",
                           "module-statistics-api.httpRoute.hostnames[0]=api.example.test")
        route = next(document for document in documents
                     if document["kind"] == "HTTPRoute" and document["metadata"]["name"] == "module-statistics-api")
        self.assertEqual(2, len(route["spec"]["rules"]))
        for rule in route["spec"]["rules"]:
            self.assertEqual([{
                "type": "RequestHeaderModifier",
                "requestHeaderModifier": {"set": [{"name": "X-VeloTime-Outside", "value": "true"}]},
            }], rule["filters"])


if __name__ == "__main__":
    unittest.main()
