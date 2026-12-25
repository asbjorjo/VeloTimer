import unittest

from test_messagebus_topology import render, run

SETTING = "FacilityLive__MaxStreamsPerAddress"
VALUE = "webui.live.maxStreamsPerAddress"


# Like the Statistics API's limit (test_statistics_live_limits.py): only useful where clients' own addresses reach the
# gateway, so off unless a cluster sets one.
class WebUiLiveLimitTests(unittest.TestCase):
    def config(self, *settings):
        return next(d for d in render(*settings)
                    if d["kind"] == "ConfigMap" and d["metadata"]["name"].endswith("-webui"))["data"]

    def test_no_address_limit_by_default(self):
        self.assertNotIn(SETTING, self.config())

    def test_a_cluster_can_limit_streams_per_address(self):
        self.assertEqual("100", self.config(f"{VALUE}=100")[SETTING])

    def test_a_limit_below_one_is_refused(self):
        self.assertNotEqual(0, run(f"{VALUE}=0").returncode)


if __name__ == "__main__":
    unittest.main()
