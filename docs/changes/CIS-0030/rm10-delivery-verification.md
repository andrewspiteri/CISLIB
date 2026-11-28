# Scheduler branch delivery verification

The user requested a new branch and push on28November2026. The delivery branch is based on current remote main `3bf5973e6f42f1aceed37d063149bdbb8b3874bc`, which already includes the RM11 Rule Engine merge. The primary checkout and private CountryData launch settings remain untouched. No main merge or release is included.

The isolated candidate preserves main's newer Rule Engine schema-update browser journey, Audit/counter fixes and documentation. Its only RuleEngine-named source delta is the Scheduler Configuration invalidation call. The completed Scheduler implementation, clients, examples, tests, guides and CIS records accompany the branch.

Integration review found that main's version11 schema has no Scheduler relations. Explicit migration now installs Scheduler storage only for that genuinely absent layout, retains complete legacy Scheduler catalogs, and rejects partial layouts without resetting data. Three real-provider cases verify absent storage, catalog-only storage and an orphan view, including original authority, Configuration, Rule Engine, Operations and Audit preservation, idempotence and original-result recovery.

| Check | Actual result |
| --- | --- |
| Pinned Release integration build | Zero warnings/errors, `rm10-push-integration-build-v4`, SDK10.0.401/runtime10.0.12 |
| Scoped whitespace formatting/verification | Passed for the changed C# integration files |
| Migration and discovery selection | 18 passed, zero failures/skips; strict service-report guard passed |
| Merged browser consumers | Two Node24.16.0 syntax checks passed; no new full browser matrix is claimed |
| Final drainage observation | No containers or owned native processes; historical twelve-volume baseline retained |
| Scope review | Main's newer fixes preserved; private/generated/cache/runtime outputs excluded from the commit |

The first selection retained15 passing and three failed rows caused by stale historical-layout fixtures. Their setup now explicitly removes later Scheduler tables in foreign-key order, without `CASCADE` or weaker assertions. The final18-row report is independently green; prior failures remain retained. The final invocation's immediate cleanup check observed a transient container and exited1 after the green tests/guard/syntax checks. Subsequent inspection found that container absent and no owned process; no manual container deletion or test rerun was used to clear it.

Exact local records remain under `.cis/local/scheduler-intake/push-final-verification.json` and `.artifacts/management-portal/CIS-0030/WORK-205/`. The final TRX SHA-256 is `f97d1bec5e442ced7770d77e99237d17cb3bbc3ca70bc2e68149d7bb581fad35`. WORK-205 uses only unused capacity redistributed from WORK-110; all agents, already-performed intake and actual costs share the existing total. The6GiB ceiling, restoration reserves, historical costs and original completed results remain intact.

Prior module evidence and its limits remain in [the acceptance cross-reference](rm10-acceptance-map.md). These focused delivery checks do not establish Linux, external deployment or full release qualification, or a new combined all-scope result.
