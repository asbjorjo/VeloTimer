import os
from pathlib import Path
import subprocess
import unittest

import yaml


ROOT = Path(__file__).resolve().parents[2]
HELM = os.environ.get("HELM", "helm")


def render(*settings):
    command = [HELM, "template", "migration-test", str(ROOT / "charts/velotime-migration")]
    for setting in settings:
        command.extend(["--set", setting])
    result = subprocess.run(command, check=True, capture_output=True, text=True)
    return [document for document in yaml.safe_load_all(result.stdout) if document]


def deployments(documents):
    return [document for document in documents if document["kind"] == "Deployment"]


def jobs(documents):
    return [document for document in documents if document["kind"] == "Job"]


class LegacyAgentChartTests(unittest.TestCase):
    def test_agent_is_off_by_default(self):
        self.assertEqual([], deployments(render()))

    def test_users_migration_is_off_by_default(self):
        self.assertEqual([], jobs(render()))

    def test_enabled_users_migration_runs_as_a_hook_job(self):
        job, = jobs(render("velotime-users-migration.enabled=true"))
        self.assertEqual("pre-install,pre-upgrade", job["metadata"]["annotations"]["helm.sh/hook"])
        container, = job["spec"]["template"]["spec"]["containers"]
        self.assertRegex(container["image"], r"/velotime-users-migration:")

    def test_enabled_agent_runs_one_velotimer_v1_process(self):
        deployment, = deployments(render("velotime-agent-legacy.enabled=true"))
        spec = deployment["spec"]
        self.assertEqual(1, spec["replicas"])
        self.assertEqual("Recreate", spec["strategy"]["type"])
        self.assertEqual("true", deployment["metadata"]["annotations"]["reloader.stakater.com/auto"])
        container, = spec["template"]["spec"]["containers"]
        self.assertRegex(container["image"], r"/velotime-agent-legacy:")
        # Only the agent ID is in the chart; the enrollment code (with the in-cluster API address) and the agent
        # store come from the Secret, everything else from the Configuration tab.
        env = {item["name"]: item["value"] for item in container["env"]}
        # VELOTIME_AGENT and Agent__ApiUrl stay for the transition from images without remote configuration.
        self.assertEqual({"Agent__AgentId": "velotimer-v1", "VELOTIME_AGENT": "velotimer-v1",
                          "Agent__ApiUrl": "http://module-timing-api/"}, env)
        self.assertEqual([{"secretRef": {"name": "velotime-agent-legacy"}}], container["envFrom"])

    def test_empty_api_url_leaves_the_address_to_the_code(self):
        deployment, = deployments(render("velotime-agent-legacy.enabled=true", "velotime-agent-legacy.apiUrl="))
        container, = deployment["spec"]["template"]["spec"]["containers"]
        self.assertNotIn("Agent__ApiUrl", {item["name"] for item in container["env"]})

    def test_extra_env_adds_local_overrides(self):
        deployment, = deployments(render("velotime-agent-legacy.enabled=true",
                                         "velotime-agent-legacy.extraEnv.Logging__LogLevel__Default=Debug"))
        container, = deployment["spec"]["template"]["spec"]["containers"]
        self.assertIn({"name": "Logging__LogLevel__Default", "value": "Debug"}, container["env"])

    def test_agent_image_follows_the_agent_release_not_the_platform(self):
        # The agents ship on their own release train (agent/README.md); the agent release
        # workflow sets image.tag with each agent version.
        deployment, = deployments(render("velotime-agent-legacy.enabled=true", "global.image.tag=9.9.9",
                                         "velotime-agent-legacy.image.tag=1.2.3-alpha.4"))
        container, = deployment["spec"]["template"]["spec"]["containers"]
        self.assertTrue(container["image"].endswith("/velotime-agent-legacy:1.2.3-alpha.4"), container["image"])

if __name__ == "__main__":
    unittest.main()
