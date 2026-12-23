import unittest

from test_messagebus_topology import render, run

SETTING = "Statistics__Live__MaxFacilityStreamsPerAddress"
VALUE = "module-statistics-api.live.maxFacilityStreamsPerAddress"


# The per-address limit of the public facility live stream is only useful where clients' own addresses reach the
# gateway, so the chart leaves the API's default (no limit of its own) unless a cluster sets one.
class StatisticsLiveLimitTests(unittest.TestCase):
    def config(self, *settings):
        return next(d for d in render(*settings)
                    if d["kind"] == "ConfigMap" and d["metadata"]["name"].endswith("module-statistics-api"))["data"]

    def test_no_address_limit_by_default(self):
        self.assertNotIn(SETTING, self.config())

    def test_a_cluster_can_limit_streams_per_address(self):
        self.assertEqual("50", self.config(f"{VALUE}=50")[SETTING])

    def test_a_limit_below_one_is_refused(self):
        self.assertNotEqual(0, run(f"{VALUE}=0").returncode)


if __name__ == "__main__":
    unittest.main()
