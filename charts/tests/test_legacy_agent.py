import os
from pathlib import Path
import re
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
        documents = render("velotime-agent-legacy.enabled=true", "velotime-agent-legacy.cutoverUtc=2027-01-01T00:00:00Z")
        deployment, = deployments(documents)
        spec = deployment["spec"]
        self.assertEqual(1, spec["replicas"])
        self.assertEqual("Recreate", spec["strategy"]["type"])
        self.assertEqual("true", deployment["metadata"]["annotations"]["reloader.stakater.com/auto"])
        container, = spec["template"]["spec"]["containers"]
        self.assertRegex(container["image"], r"/velotime-agent-legacy:")
        env = {item["name"]: item["value"] for item in container["env"]}
        self.assertEqual("velotimer-v1", env["VELOTIME_AGENT"])
        # Enrolls with the in-cluster Timing API; the enrollment code comes from the Secret.
        self.assertEqual("http://module-timing-api/", env["Agent__ApiUrl"])
        self.assertEqual("sola-arena", env["Legacy__TrackSlug"])
        self.assertEqual("2027-01-01T00:00:00Z", env["Legacy__CutoverUtc"])
        self.assertEqual([{"secretRef": {"name": "velotime-agent-legacy"}}], container["envFrom"])

    def test_agent_image_follows_the_agent_release_not_the_platform(self):
        # The agents ship on their own release train (agent/README.md); the agent release
        # workflow keeps this tag equal to <AgentVersion>.
        props = (ROOT / "agent/Directory.Build.props").read_text()
        agent_version = re.search(r"<AgentVersion>([^<]+)</AgentVersion>", props).group(1)
        deployment, = deployments(render("velotime-agent-legacy.enabled=true", "global.image.tag=9.9.9"))
        container, = deployment["spec"]["template"]["spec"]["containers"]
        self.assertTrue(container["image"].endswith(f"/velotime-agent-legacy:{agent_version}"), container["image"])

    def test_cutover_is_omitted_when_unset(self):
        deployment, = deployments(render("velotime-agent-legacy.enabled=true"))
        container, = deployment["spec"]["template"]["spec"]["containers"]
        self.assertNotIn("Legacy__CutoverUtc", {item["name"] for item in container["env"]})

    def test_empty_api_url_keeps_static_mode(self):
        deployment, = deployments(render("velotime-agent-legacy.enabled=true", "velotime-agent-legacy.apiUrl="))
        container, = deployment["spec"]["template"]["spec"]["containers"]
        self.assertNotIn("Agent__ApiUrl", {item["name"] for item in container["env"]})


if __name__ == "__main__":
    unittest.main()
