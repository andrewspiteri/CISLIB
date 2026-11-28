---
title: "RM-10 WORK-157 verification boundary"
type: verification-record
status: Draft
change_id: CIS-0030
task_id: WORK-157
native_evidence: primary-59-distinct-cases-passed-with-focused-reuse
---

# WORK-157 verification

The current primary Scheduler integration passes its pinned Release build with
zero warnings/errors and all16 pure deployment cases, including strict native
report verification. Focused PostgreSQL/RabbitMQ acceptance now supplies43
distinct passing cases, for59 total with zero unresolved failures or skips.
Earlier isolated-source checkpoints below retain their original
scope. Newer RuleEngine source and migrations are preserved.

The requirements baseline is the retained RM-10 v1.1 source, SHA-256 `cbb75ceec89564cefeebb003ab51eed565c2bbcad4e18235954accad97c36510`, and the approved P01–P18 profile in [the reconciliation](rm10-contract-reconciliation.md). WORK-157 does not complete RM-10 or advertise Scheduler HTTP handlers.

## Authored checks

All five files are in `implementations/csharp/tests/CIS.Core.IntegrationTests/Management`. They reuse ordinary MSTest and the existing isolated Management PostgreSQL/HTTPS fixtures; there is no new application or test framework.

The original39 authored Scheduler rows gained12 migration success/refusal rows
and one constant-shape row. Current selection therefore covers52 Scheduler rows
and seven affected existing migration/readiness rows:59 distinct checks.

| Class | Authored boundary | Evidence limit |
| --- | --- | --- |
| `ManagementSchedulerDeploymentTests` | Passive copied options, explicit positive lossless quota, exact inherited native mapping, closed trusted manifests, duplicate decoded names, unsupported versions and explicit absolute file selection. | Source and pure application configuration checks; no credential validation or database proof. |
| `ManagementSchedulerPersistenceTests` | Stable catalog identity, immutable five-part definitions, reconstructed store reads, exact application scoping, atomic immutable/quota refusal, concurrent immutable winner, inspect-only provider refusal and whole-item byte-limited definition pages. | Real original PostgreSQL participants; low-level participants do not select or qualify a complete authenticated backend. |
| `ManagementSchedulerMigrationTests` | Actual retained v4 layout, all nine v5 tables absent, fixed old column inventories, preserved old constraints and complete rows, read-only readiness refusal, explicit upgrade, idempotent explicit apply and actual reconstructed product host. Original metadata lookup/replay preserves Operations/Audit counts. | Genuine existing HTTPS metadata authentication/recovery plus native schema facts; no Scheduler HTTP route claim. |
| `ManagementSchedulerCompletionTests` | One original Scheduler trigger effect, operation result and outgoing Audit; actual native commit uncertainty, actual transaction-disposal failure, original-key fresh recovery/replay and native Messaging budget refusal rollback; exact source settings binding create/update denial, cross-application Task fallback binding checks, original replay without new association checks and native original-context read-failure rollback and successful Task save/retire/same-key replay through its actual normalizer/result codec/Audit owner. Returned prepared/unknown and recovered committed results pass through the real Scheduler wire codec. | Real SQL/Operations/Audit with a controlled caller accessor and target-asserting capability authorizer. This checks requested resources and atomicity, not native Scheduler credential projection. |
| `ManagementSchedulerActivationTests` | Cross-application source/Job association in one environment; native RM08 owner enrollment/adoption; PendingRestart, faulted and stale refusal; independent desired/active snapshots; source/assignment invalidation; incompatible provider/settings source replacement refuses atomically while an actual active revision remains (including when desired state moved to another source), then succeeds after explicit Task disable; current-ETag promotion/edit race; stop at full quota; candidate, complete static input size, required nested/overlapping input and object-versus-string resource-field validation; bounded disabled-draft Task pages and explicit oversized retained-pair exact/list/wire refusal; ordinary registration cleanup with retained exact settings, immutable identity and detached adoption proof. | RM08 enrollment/adoption uses genuine signed workload HTTPS. Scheduler persistence actions use explicit original participant methods; no Scheduler ingress/native worker execution claim. |

The original-operation fixture arms only the existing native fault boundary after actual Audit staging, so preliminary authority reads cannot consume the intended fault. Its Audit-refusal case fills the fixture-owned Messaging logical budget and checks that Scheduler changes, journal claim and outgoing Audit all roll back. No synthetic `TransactionCompletion` is substituted for a native outcome. The association-failure row temporarily renames one column only in its owned isolated schema, restores it in `finally`, and checks that a genuine native projection read failure rolls back the original claim without effect/Audit. Known post-arbitration association denial is a durable generic 409 decision with its Audit; top-level hidden-resource 404/native grant qualification belongs to WORK-172.

The migration fixture explicitly removes the three new cyclic current/desired/active revision constraints before dropping the nine new tables. It does not use `CASCADE` or merely lower a v5 version marker. The old v1/v2/v3 fixture setups receive the same exact new-table removal, while their genuine historical version values stay fixed. Current/future assertions use `ManagementSchema.Version` where appropriate.

Acceptance-map rows assigned to this leaf are contribution boundaries, not claims that every listed RM-10 acceptance scenario is complete. In particular AC11/AC12/AC13/AC40 have only their persistence, revision/control and protected-reference foundation portions here. Actual event acceptance, captured capsule construction, runtime handlers, interruption/worker recovery and complete end-to-end behavior remain with WORK-158/160/161/162 and their real native proofs.

## Native selection and result status

Focused new-case selector:

```text
FullyQualifiedName~ManagementSchedulerDeploymentTests|FullyQualifiedName~ManagementSchedulerPersistenceTests|FullyQualifiedName~ManagementSchedulerMigrationTests|FullyQualifiedName~ManagementSchedulerCompletionTests|FullyQualifiedName~ManagementSchedulerActivationTests
```

Also select the existing `ManagementBackendTests.ExplicitVersionOneUpgradePreservesMetadataOriginalJournalAndAuditAcrossActualHostReconstruction`, `ManagementConfigurationCatalogTests.CurrentVersionMigrationPreservesCatalogAndAuthorityAndVersionTwoUpgradePreservesApplications`, `ManagementConfigurationCreationTests.VersionThreeUpgradePreservesExistingRowsAndMarksThemAsTrustedManifestRatherThanNativeCreated` and affected `ManagementPersistenceTests` readiness/unsupported-schema cases. Root retains the actual command, source snapshot, native output, failures, corrections and owned drainage. Authored case counts alone establish no pass.

| Check | Status |
| --- | --- |
| Service Release compilation | Passed: pinned SDK10.0.401/runtime10.0.12, zero warnings/errors; canonical native phase `rm10-w157-isolated-service-build` |
| Integration compilation | Passed in actual primary: `rm10-w157-primary-integration-build-v2`, SDK10.0.401/runtime10.0.12, zero warnings/errors. v1's four missing-import errors and costs are retained. |
| Scoped whitespace format and verify | Passed in primary: original15-file selection, strict-codec pair, import verification and final `rm10-w157-primary-constant-format-v1` / `rm10-w157-primary-constant-format-verify-v1`. |
| Pure deployment cases | Passed16/16, zero failed/skipped: `rm10-w157-primary-deployment-v1`; existing strict verifier passed in `rm10-w157-primary-deployment-report-v1`. |
| Focused native PostgreSQL/HTTPS/original-operation cases | Passed43 distinct: retain30 unchanged SQL rows from `rm10-w157-primary-sql-v2`; all13 affected Activation rows passed `rm10-w157-primary-activation-v3` and strict verifier `rm10-w157-primary-activation-report-v1`. The original42-row run remains recorded as39 passed/3 failed, with its failures superseded by the corrected Activation run. |
| Independent final source review | Completed for the recorded isolated subsets plus actual primary composition, schema12 strict migration and constant-shape correction. Each reviewer excludes their own implementation. See `rm10-work157-review.md` and `rm10-work157-service-review.md`. |
| Actual owned fixture cleanup | Both native SQL runs joined cleanup without reported infrastructure/cleanup errors; all four owned PostgreSQL/RabbitMQ containers are absent and Docker returned to1,622,988,608 counted bytes. Reports, logs and failed attempts remain retained. |

## Boundaries carried forward

P16 limits each event, input and settings payload to 64 KiB; 256 KiB is the complete execution capsule. A large saved Task definition is metadata, not evidence that its complete mapped invocation is executable. The page test saves its large metadata explicitly disabled and confirms activate refuses disabled state. It then seeds only a fixture-owned retained desired/active pair to test native exact/list refusal before body materialization and public wire refusal; this is neither successful promotion nor a runnable mapped input. The store paging check stays separate from complete mapper/output validation. WORK-157 now rejects statically known aggregate constant output above 64 KiB in preview. WORK-158 must retain that check and enforce the complete actual mapped output limit, including event fields, at admission. WORK-158 owns complete mapped-output/admission validation; WORK-159 owns authoritative calendar evaluation; WORK-160 owns attempt/history/responsibility reservations; WORK-161/162 own native handler compatibility, original-result integration and worker recovery/drain. WORK-172 owns actual Scheduler HTTP routes, native grants and advertised installed features.

Logical Task source columns describe the desired source. Immutable Task revisions additionally retain an indexed exact captured source application/Trigger/revision, including the independent active snapshot. Subsequent event selection must join the actual active revision and current control state; a desired-source index or a derived pending display is not an active execution authority. Captured workload identity/adoption is historical evidence, not a reusable permit or binary attestation. Ordinary historical Task/Trigger capture does not pin old telemetry registrations indefinitely. Explicit pending execution responsibility may protect registrations separately in the later execution owner.

## Isolated verification location and pending storage decision

The verified service source is in the managed worktree `C:/Users/andrs/.codex/worktrees/rm10-scheduler-isolated/cislib`, based on `cedfbfcf0265ebabd7054ec2434a443958123d73`. Canonical CIS authority, work checkpoints, budget guards and native artifacts remain under `C:/miscwork/portfolio/cislib`. Native journal records retain the actual working directory. Concurrent Rule Engine edits in primary source are preserved and excluded from this isolated candidate.

All39 authored cases remain unexecuted. The full integration build has not launched: its forecast does not fit current counted headroom. The proposed exception for six historical temporary VSTest tool extractions is at the canonical `docs/changes/CIS-0030/rm10-storage-cache-cleanup-proposal.md`; no such extraction has been deleted. Existing reports, source, graph, recovery data, changed/unknown concurrent outputs and all resource limits remain preserved. All new worktree files count within the same physical6GiB ceiling; no extra pool is claimed.

## Resumed source and storage check — 28 November 2026

The17 persistence-review files and14 service-review files still match their
recorded isolated-source hashes. The pinned service build and format results
remain applicable; no new source correction or test pass is claimed. The three
retained service/Core assembly anchors also match exactly. All39 authored cases
still require integration compilation and actual native execution.

Fresh physical measurement, including both checkouts and contained Docker,
found6,389,290,597 bytes against the unchanged6GiB ceiling and64MiB reserve,
leaving13,948,517 bytes below the protected-reserve boundary. Verified new SDK
`obj/Release` scratch from the isolated build was then retired under existing
delegation:33 exact SDK-listed files,9,713,757 bytes, all bin anchors/source/
restore inputs/reports preserved. The hash manifest and result are retained in
`.cis/local/scheduler-intake/resume-owned-obj-retirement-20261128.json` and its
matching result. Native growth still requires fresh admission.

All six proposed historical VSTest extractions remain untouched. Their full
3,672-file/195,416,070-byte inventory matched, including hashes, exclusive
read-open checks, no reparse points and no observed live VSTest owner. This is a
point-in-time preflight, which must be repeated before any approved deletion.
The exact preservation-constraint exception is still awaiting Andrew Spiteri;
no full integration build, test replay or implicit resource increase occurred.

## Approved cleanup and current-primary integration

Andrew Spiteri approved the exact six historical VSTest folders on28November.
All3,672 lengths/hashes and drainage/path checks matched again;195,416,070 bytes
were retired with the original inventory and authorized result preserved.
Reports, source and recovery evidence were outside the exact selected roots.
The cold isolated integration build was still held before launch: other shared
workspace data grew during the pause, leaving only18,272,988 bytes above reserve
at the fresh05:29UTC sample. The6GiB ceiling and64MiB reserve were not raised.

To preserve newer RuleEngine source and avoid a second cold build, the reviewed
Scheduler-owned corrections were integrated into primary with before-hash
guards. The older isolated schema version was not copied over primary11.
An additive explicit schema12 upgrade now preserves each immutable revision
source, including an active source different from the current desired source;
RuleEngine migrations remain intact. The new migration/source refusal cases
still need compilation and actual native execution. Review additionally required
the existing strict snapshot codec before JSON source backfill, so duplicate or
unreadable bodies cannot be silently normalized. This correction is in progress.

Primary scoped formatting and verification passed before that final codec
correction. Unused current-owned isolated SDK DLL duplicates19,283,776 bytes and
three ended RM10 WORK204 Node caches3,254,104 bytes were retired with exact hash
manifests, preserving all source, PDBs, the three candidate assembly anchors,
logs, results and recovery inputs. The next qualification target is the actual
merged primary source; earlier isolated evidence is not a primary runtime pass.

## Primary native qualification continuation

The strict-codec review finding is corrected and independently cleared. Explicit
upgrade now streams each bounded immutable snapshot through the existing strict
decoder before extracting source references and requires its revision to match
the retained row. Seven additional refusal rows cover malformed JSON, duplicate
definition/Trigger/applicationId members, missing required data, mismatched
revision and a nonexistent source. Existing rollback assertions preserve body
bytes, schema version, metadata and RuleEngine rows. The reviewed production hash
is `270316827d29b0be4594751d63c44de406a7aa7d0a16cfce731747409ac03f38`.

The primary build first exposed two missing namespace imports in new test files;
they are corrected, and scoped verification plus the second normal full-project
incremental build passed. The current source snapshot is retained at
`.cis/local/scheduler-intake/work157-primary-native-source-20261128.json`; it
predates only those two import additions, which the final snapshot must record.
Both failed and successful phases remain costed in the existing native journal.

Andrew Spiteri separately approved the exact unused compiler-analysis cache
exception on28November. Rechecked length/hash, exclusive access, absence of
graph writers and protected sibling hashes matched; only169,141,788 bytes at
`.cis/local/graph/compiler-analysis.json` were removed. The graph database,
manifest, diagnostics and controls are byte-for-byte unchanged. Its exact
authorized result is retained beside the original proposal. This changed no
resource limit and gave no general graph cleanup authority. Fresh admission then
allowed the focused native database selection; its outcome is still pending.

## Current qualified result

The first native SQL selection completed42 rows:39 passed,3 failed,0 skipped.
All three failures exposed the same scalar-constant/object-payload mismatch in
Scheduler validation. The reviewed correction is local to Scheduler constants;
Configuration's object-only validator/hash, schemas, models, composition and
original transaction behavior are unchanged. After final format/verification,
the ordinary primary Integration Release build again passed with zero
warnings/errors (`rm10-w157-primary-integration-build-v3`).

All13 affected Activation rows then passed, including the new boolean/null/array
and wrong-shape regression. The existing strict service-report verifier accepted
that report with zero failures/skips. The other30 SQL rows do not exercise the
changed nonempty-constant branch and retain their genuine passing observations;
the16 already passed pure rows also remain applicable. No accepted historical
CISLIB test owner was reopened or rerun. This is59 distinct passing checks,
not71 unique checks and not an assertion that the original failed TRX passed.

`.cis/local/scheduler-intake/work157-primary-final-results-20261128.json`
retains the1917-input baseline, four expected source deltas, final assembly
anchors, exact report hashes and30 reused case identities. No unexpected source
inventory/hash drift was found. Both SQL runs used actual PostgreSQL18.7 and
TLS RabbitMQ4.4.1 with joined owned cleanup. The four container IDs are absent;
Docker returned to its initial counted footprint. Final measured ordinary
headroom was208,337,755 bytes above the64MiB protected reserve.

The existing shared source estimate now conservatively counts7hours for all
WORK157 controller/author/reviewer effort. Every native and metadata duration
remains additional. The existing invocation guard now includes both its old
`rm09c-` and current `rm10-` metadata prefixes;114,559 previously journaled
milliseconds therefore enter admission without resetting any history, attempt,
limit or separate source-repair subset. WORK157 uses the original WORK090 pool.

This closes only the persistence/catalog/coherent-activation foundation.
WORK158 is the next existing dependency: complete authenticated event/manual
admission and protected receipt recovery. It must read the exact active capture,
check current controls separately, and bound the actual mapped input/capsule;
desired display content and stored historical identity are not execution permits.

CIS records WORK157 Complete after plan validation with no errors/warnings and
resolved evidence/checklists. The first controller-progress input attempted to
close a nonexistent CIS native attempt and was refused without mutation; its
corrected checkpoint leaves the external direct-command attempt/cost history
intact. A ReadyForReview-to-Complete request was also refused; the supported
InProgress-to-Complete route then succeeded. These administrative failures and
their actual costs remain retained. No native case was rerun for closeout and
no new approval or resource grant was manufactured.
