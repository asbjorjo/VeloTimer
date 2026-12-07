import unittest

from test_messagebus_topology import render


# Per-host default sport (docs/multi-sport-plan.md "Default sport per host"): each webui.sportHosts entry gets its own
# route for its hostnames with the main route's rules, and every rule sets X-VeloTime-Sport for the WebUI.
class SportHostRouteTests(unittest.TestCase):
    def routes(self, documents):
        return {d["metadata"]["name"]: d for d in documents if d["kind"] == "HTTPRoute"}

    def test_no_sport_hosts_render_no_extra_routes(self):
        self.assertNotIn("webui-longtrackskating", self.routes(render()))

    def test_a_sport_host_gets_a_route_that_sets_the_sport_header_on_every_rule(self):
        routes = self.routes(render(
            "webui.httpRoute.hostnames[0]=veloti.me",
            "webui.sportHosts[0].sport=LongTrackSkating",
            "webui.sportHosts[0].hostnames[0]=skati.me"))
        main, skating = routes["webui"], routes["webui-longtrackskating"]
        self.assertEqual(["veloti.me"], main["spec"]["hostnames"])
        self.assertEqual(["skati.me"], skating["spec"]["hostnames"])
        self.assertEqual(main["spec"]["parentRefs"], skating["spec"]["parentRefs"])
        self.assertEqual([rule["matches"] for rule in main["spec"]["rules"]], [rule["matches"] for rule in skating["spec"]["rules"]])
        self.assertEqual([rule.get("timeouts") for rule in main["spec"]["rules"]], [rule.get("timeouts") for rule in skating["spec"]["rules"]])
        for rule in skating["spec"]["rules"]:
            header = rule["filters"][0]
            self.assertEqual("RequestHeaderModifier", header["type"])
            self.assertEqual([{"name": "X-VeloTime-Sport", "value": "LongTrackSkating"}], header["requestHeaderModifier"]["set"])
        for rule in main["spec"]["rules"]:
            self.assertNotIn("filters", rule)


if __name__ == "__main__":
    unittest.main()
