import unittest

from test_messagebus_topology import render


# The Timing and Statistics processors read Messaging:Consumer:MaxConcurrentSessions (app default 32). The chart only
# sets it when a cluster overrides messaging.consumer.maxConcurrentSessions, so the app default holds otherwise.
class ProcessorSessionsTests(unittest.TestCase):
    KEY = "Messaging__Consumer__MaxConcurrentSessions"
    PROCESSORS = ("module-timing-processor", "module-statistics-processor")

    def config(self, documents, processor):
        return next((d for d in documents
                     if d["kind"] == "ConfigMap" and d["metadata"]["name"].endswith(processor)), None)

    def test_app_default_when_unset(self):
        documents = render()
        for processor in self.PROCESSORS:
            with self.subTest(processor=processor):
                config = self.config(documents, processor)
                self.assertNotIn(self.KEY, (config or {}).get("data") or {})

    def test_override_reaches_each_processor(self):
        documents = render("module-timing-processor.messaging.consumer.maxConcurrentSessions=16",
                           "module-statistics-processor.messaging.consumer.maxConcurrentSessions=12")
        self.assertEqual("16", self.config(documents, "module-timing-processor")["data"][self.KEY])
        self.assertEqual("12", self.config(documents, "module-statistics-processor")["data"][self.KEY])


if __name__ == "__main__":
    unittest.main()
