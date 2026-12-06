import unittest

from test_migration_hooks import render


# Module APIs check administration references against each other through
# Module.Common AdministrationReferences (https+http://module-{name}-api). Without
# an http endpoint the resolver falls back to https, which no service serves.
CALLERS = {
    "module-timing-api": ("facilities", "statistics"),
    "module-facilities-api": ("statistics", "timing", "displays", "notifications"),
    "module-displays-api": ("facilities", "statistics", "notifications"),
    "module-notifications-api": ("facilities",),
}


class AdministrationReferenceEndpointTests(unittest.TestCase):
    def test_module_apis_resolve_referenced_apis_over_http(self):
        documents = render()
        for chart, modules in CALLERS.items():
            config = next(
                document for document in documents
                if document["kind"] == "ConfigMap"
                and document["metadata"]["name"].endswith(chart)
            )
            for module in modules:
                with self.subTest(chart=chart, module=module):
                    self.assertEqual(
                        f"http://module-{module}-api/",
                        config["data"].get(f"services__module-{module}-api__http__0"),
                    )


if __name__ == "__main__":
    unittest.main()
