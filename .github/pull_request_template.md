## Summary

<!-- What changes and why. Add "Closes #N" for every issue this fixes. -->

## Checks

<!-- Commands run and their results. -->

## Release compatibility

<!--
The previous release keeps running against this PR's migrations and topology during the
rollout. The release-compat check fails when a new migration drops, renames or makes a
column NOT NULL, when topology.json removes or changes a rule, or when an API contract in
api/specs changes so that existing callers break. Then tick one box and say what it covers. See docs/production-cluster-plan.md#compatibility-rule-for-migrations-and-topology.
-->

- [ ] **Contract step**: removes only what the release before already stopped using
- [ ] **Maintenance release**: needs downtime; announce it and follow docs/guides/deployment.md#maintenance-releases
