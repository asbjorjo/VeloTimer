import unittest

from test_migration_hooks import render


def timing_config(*settings):
    return next(
        document for document in render(*settings)
        if document["kind"] == "ConfigMap" and document["metadata"]["name"].endswith("module-timing-api")
    )["data"]


# Enrollment codes carry the API address (docs/agent-remote-configuration-plan.md, section 1).
class AgentEnrollmentAddressTests(unittest.TestCase):
    def test_in_cluster_codes_use_the_timing_service_by_default(self):
        data = timing_config()
        self.assertEqual("http://module-timing-api/", data["Agents__InternalApiUrl"])
        # No public address unless the environment sets one: Timing then issues bare codes.
        self.assertNotIn("Agents__EnrollmentApiUrl", data)

    def test_environment_sets_the_public_address(self):
        data = timing_config("module-timing-api.agents.enrollmentApiUrl=https://api.veloti.me/")
        self.assertEqual("https://api.veloti.me/", data["Agents__EnrollmentApiUrl"])


if __name__ == "__main__":
    unittest.main()
