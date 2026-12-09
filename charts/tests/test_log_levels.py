import unittest

from test_messagebus_topology import render


PRODUCTION = (
    "global.logging.logLevel.Default=Warning",
    "global.logging.logLevel.Microsoft\\.Hosting\\.Lifetime=Warning",
    "global.logging.logLevel.VeloTime=Information",
    "bootstrap.enabled=true",
)


def containers(documents):
    for document in documents:
        if document["kind"] in ("Deployment", "Job"):
            for container in document["spec"]["template"]["spec"]["containers"]:
                yield document["metadata"]["name"], container


def log_levels(container):
    return {e["name"]: e.get("value") for e in container.get("env", []) if e["name"].startswith("Logging__")}


# global.logging.logLevel lets a cluster (production) quiet third-party categories in every VeloTime container;
# empty leaves the appsettings.json levels alone.
class LogLevelTests(unittest.TestCase):
    def test_no_overrides_by_default(self):
        for name, container in containers(render("bootstrap.enabled=true")):
            self.assertEqual({}, log_levels(container), name)

    def test_overrides_reach_every_deployment_and_job(self):
        expected = {
            "Logging__LogLevel__Default": "Warning",
            "Logging__LogLevel__Microsoft.Hosting.Lifetime": "Warning",
            "Logging__LogLevel__VeloTime": "Information",
        }
        found = list(containers(render(*PRODUCTION)))
        names = {name for name, _ in found}
        self.assertTrue(any(n.endswith("-webui") for n in names))
        self.assertTrue(any(n.endswith("-replay") for n in names))
        self.assertTrue(any("migration" in n for n in names))
        self.assertTrue(any("topology" in n for n in names))
        self.assertTrue(any("bootstrap" in n for n in names))
        for name, container in found:
            if container["image"].startswith("valkey") or "valkey" in container["image"]:
                continue
            self.assertEqual(expected, log_levels(container), name)


if __name__ == "__main__":
    unittest.main()
