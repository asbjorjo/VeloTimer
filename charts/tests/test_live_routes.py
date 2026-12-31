import unittest

from test_messagebus_topology import render


# Live lap time streams (docs/live-rider-feed-plan.md) are Server-Sent Events that stay open for hours, so their
# routes on the shared gateway must not have a request timeout; everything else keeps the gateway default.
LIVE_PATHS = {
    "module-statistics-api": {"/api/statistics/me/live", "/api/statistics/coach/live", "/api/statistics/riders",
                              "/api/statistics/public/facilities", "/api/statistics/teams"},
    "webui": {"/api/me/live", "/api/coach/live", "/api/riders", "/api/teams", "/bff/facilities"},
}


class LiveRouteTests(unittest.TestCase):
    def route(self, documents, name):
        return next(d for d in documents if d["kind"] == "HTTPRoute" and d["metadata"]["name"] == name)

    def test_live_stream_paths_have_no_request_timeout_and_other_paths_keep_the_default(self):
        documents = render()
        for name, paths in LIVE_PATHS.items():
            with self.subTest(route=name):
                rules = self.route(documents, name)["spec"]["rules"]
                live = [rule for rule in rules if "timeouts" in rule]
                self.assertEqual(1, len(live))
                self.assertEqual({"request": "0s"}, live[0]["timeouts"])
                self.assertEqual(paths, {match["path"]["value"] for match in live[0]["matches"]})
                for rule in rules:
                    if rule is not live[0]:
                        self.assertNotIn("timeouts", rule)


if __name__ == "__main__":
    unittest.main()
