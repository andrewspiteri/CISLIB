---
title: "R08 implementation checkpoint"
type: document
status: draft
change_id: CIS-0030
cis:
  stable_id: cislib:change:cis-0030:r08-implementation-checkpoint
---

# R08 implementation checkpoint

This records authored source and its present proof boundary. R08 implementation
and native/browser acceptance are separate observations. Root owns serialized
builds, native execution, evidence reconciliation and eventual completion; this
checkpoint does not declare the portal or its remaining outcomes Complete.

## Exact approval and custody

Andrew's [R08 user approval](r08-user-approval.json), recorded
2026-11-26T15:24:49.8543840Z, identifies the five exact synthetic frames, renderer
`309502759a49b9fb53b01ff7455df64f98a7fda08942afdd9d32f5234b5bd6b5`
and preview manifest. It approves that supplemental desktop direction and stated
scope. It is not a new global native design approval, passing production
screenshot run, provider qualification or approval of unseen replacements. R07
bytes and decisions remain retained.

The earlier manual session is closed: `manual-active-session.json` records
`closed`/`expired`. Its owned legacy directory
`.artifacts/management-portal/CIS-0029/WORK-006/rm09c-manual-20261126-143509/`
contains `fixture-cleanup.json` confirming disposed per-test owners and
`runner-complete.json` confirming exit0 and joined test/assembly cleanup.
Ownership remained CIS-0030/WORK-181. No old manual portal remains live, and that
manual review does not supply current R08 acceptance.

## Authored behavior

- Readable application tab paths retain exact UUID selectors. Configuration
  detail/editor/assignment/adoption URLs retain exact Configuration/schema and
  optional source selectors. Legacy UUID and `?tab=` links remain accepted;
  contradictory/duplicate selectors are refused. Slugs are cosmetic, support
  renamed/colliding labels, and reserve `new` for creation without losing a real
  Configuration ID named `new`. Back/refresh retain exact selection and page
  cursor. Reported job details keep their separate `/jobs/details` route and
  complete registration/report/job/resource selectors.
- A bounded metadata-only summary page supplies actual assigned-origin labels.
  Row action hints are loaded for the selected dropdown independently of JSON.
  Details follow the default release's exact selected layer and publication,
  never newest history, a browser merge or substituted defaults. Protected,
  unavailable, absent, mixed and unassigned states remain distinct.
- Application-only authoring uses the exact JSON buffer. Common content remains
  read only. The whitespace formatter preserves all numeric/string tokens and
  member order, validates through the existing lexical boundary, and refuses
  invalid or oversized output without changing the input. First release review
  requires an explicit shared publication or absence. Existing immutable
  Application publications can form a separate release without republishing;
  raw edits clear that reference intent.
- Native creation uses explicit `createGeneric`/`reuseGeneric`, current strong
  creation ETag, original key and independently granted Create/OperationsRead.
  Its server-owned generic-v1 schema is a nonnullable empty-member object with
  `{}` defaults. Provenance/fingerprint checks restrict application-level grant
  alternatives to actual native-created generic resources. Creation, source
  publication, coherent release and whole-map assignment are four separate
  effects and original-result identities. Creation supplies no creator privilege
  and does not create an application or enroll a runtime.
- Current/Past instance sections partition one authorized bounded page. Only
  explicit native `closed` presence enters Past; stale/future observations
  remain uncertain unclosed rows. Each row retains its own registration/version.
  No physical-fleet count or complete retained-history query is claimed.

The portable SDK adds the optional creation/summary companion without adding
mandatory members to existing substitutes. C# hosting still returns the same
Configuration client/native transport owner; the new companion is discoverable
on that instance like the existing Editor/BindingRead companions. The four
TypeScript methods use the already constructed administration client, lower
caller bounds, per-call credentials and one deadline through actual cleanup.
Writes do not retry automatically. Canonical schemas/OpenAPI and fourteen new
literal vectors accompany the source; the Configuration catalog now contains
95 vectors. Neither that count nor authored tests proves a provider execution.

## Independent review and frozen source

The independent UI review accepted exact native creation context → protected
memory seed → separately reviewed publication. Only a known applied publication
matching the current reviewed payload/source releases the parent's retained
draft. Creation or recovery alone does not discard the JSON. Direct original
lookup does not prefetch an application, editor or content permission. The
final two affordances were separately re-read: lazy read-only history binds its
selection to URL/session epoch/actual source IDs and uses its own authorized
reads; Continue updates the readable editor address with exact selectors only,
preserving mounted memory and keeping payloads/credentials out of history.

These are source handoff hashes, before any later parent-owned formatting or
verification changes; subsequent evidence must identify its actual candidate:

| Source | SHA-256 |
| --- | --- |
| Portal `src/portal-routes.ts` | `76f48dc3dc7b74fccccdf98b0797419a86c254a456e6c555c274144891d501d0` |
| SDK `src/configuration-administration-client.ts` | `54c8b98c15c2e885da2b4caeb6bd5e2b98b7c1dc8284b24b0ac1ec8b3b525108` |
| Canonical `contract.schema.json` | `13bb50745a2a14196af7f61f0fef2c6948d4bf1b00cd29b245a1d9af543c2815` |
| Canonical `configuration-cases.json` | `33e5fd8db1b859b95d9ebb9b0ec5ff0024a1bce9700dc383a99ac9987524c1dc` |
| Portal `configuration-details.tsx`, final affordance review | `8e1dc0c0d0f047d5bec93403d599e8211f38a7ed329996b83bab783f6cda932b` |
| Portal `new-configuration.tsx`, final affordance review | `0174ccf029c2858f204006e80bc8160872ae7b92e14fbc57800904ed7f71b23f` |
| Native `tests/native-r08-checks.mjs`, including editor-address assertion | `f21959b9fd78fa647ea3d1d1b6b9fe0b78f371f28c98d82dd2efc5603f3dada8` |

Portal files are under `implementations/typescript/applications/management-portal/`;
SDK files are under `implementations/typescript/packages/management-client/`.
The canonical schema is `contracts/management/v1/contract.schema.json`; vectors
are `conformance/management/v1/configuration-cases.json`.

## Recorded verification and remaining boundary

Root recorded the following passing observations; they are separate runs and
must not be added into an invented single-suite total:

| Check | Recorded result |
| --- | --- |
| Backend build | Passed, zero warnings/errors |
| Focused C# unit / contract checks | 115 / 103 passed |
| Portable Configuration SDK | Build and 131 checks passed at the retained SDK checkpoint |
| Portal pure checks | 144 passed; the 13 route/draft and 3 instance cases are included, not extra totals |
| Corrected native provider batch | 15 passed; report guard accepted |
| Additional required-Audit rollback | 1 passed; report guard accepted |
| Final production shell-copy build / strict TypeScript | Passed |
| Corrected R08 native desktop | 1 passed, 0 skipped, 51 seconds; report guard accepted with total 1 / skipped 0 |

The R08 desktop run exercised actual creation commit followed by controlled
delivery loss and same-key recovery, exact large-integer/Unicode JSON memory
transfer, separate publication/release/default assignment and the exact pinned
assigned layer. Its independent C# parent SQL/Audit assertions passed: native
generic provenance, exact payload bytes/SHA, source/map revisions, four distinct
journal originals and six Configuration Audits including two retained lookup
seeds. The actual host exited with code 0 and its native owner/issuer cleanup joined.
Reports retain IDs/keys/SHA only. The browser evidence at
`.artifacts/management-portal/CIS-0029/WORK-005/browser-451a32d3-6224-4b05-af4f-97eb8238e378/browser-evidence.json`
separates **22 actual native stories** from **6 controlled browser stories**.
Those stories are internal to one passing native fixture case, not 28 more
provider/test results. The path is the existing fixture's legacy evidence path;
current execution ownership remains CIS-0030.

The recorded passing R08 candidate manifest is
`.cis/local/testing/rm09-completion/r08-final-inputs.json`, SHA-256
`87cb67bf75323ad004e269e6219707bcb460ded47977377478bcc07c6c710132`.
It identifies 157 source files, four built inputs and production BUILD_ID
`VQrFX1lyLt8_YB5gDaQhG`. It retains the earlier manifest instead of replacing
its history. The subsequent follow-up corrections below require their own
candidate record; this manifest is not rewritten as proof of those changes.
WORK-182 reached native Complete/valid/zero blockers through the
supported ReadyForReview → InProgress → Complete closure. The exact human
screenshot decision remains separate from that task lifecycle result.

The first provider batch's **4 passed/11 failed**, the first R08 Past-row locator
failure with clean host exit 0, empty-format invalid-proof attempt and initial
TypeScript/Next build failure remain retained with their costs. The corrected
Past locator preserved its 0.9.0/Closed assertions; it did not change product
behavior. Earlier Windows Node fast-fail failures retain their unknown cause.
Neither the clean corrected R08 run nor the separate provider passes establish
a platform/runtime fix, external deployment or release qualification.

The later WORK-181/WORK-168 authoring/rollout batch finished with **0 passed /
2 failed**. Both hosts exited with code 0 and joined cleanup, without a new Node
fast-fail. Authoring completed its browser flows but failed a parent assertion
that expected compact JSON whitespace; the narrow assertion correction retains
the exact digest, values and effect counts. Rollout exposed a real BFF defect:
an explicit native ContentRead denial was displayed as unavailable after an
anti-enumeration publication 404. The source correction preserves positive
redaction for the exact selected layer and independently authorizes another
layer. That two-case batch remains failed, with both narrow corrections retained.

The subsequent combined authoring/R08/rollout batch finished with **0 passed /
3 failed**. Authoring and R08 joined their native owners after Node exit
3221226505; the cause remains unknown. Rollout exited cleanly with code 0 after
reaching Canary, promotion, controlled lost delivery, concurrent-map conflict,
rollback and adoption. Its final failure was two nested scoped `has` locators,
not the displayed Faulted state. Only the inner locator roots were changed to
the page root; the strict native state assertions remain unchanged. Separate
fresh ordinary C# phases followed, with the results recorded below. Runtime
pins/flags are unchanged; this failed combined batch is not relabelled green.

The two-file manual-only shared-data seed has a passing scoped format/verify
and C# build with zero warnings/errors. It provisions an actual Common
publication, Common-only coherent release and default assignment at generation
1, with exact Operator A grants and Operator B unchanged. Ordinary fixture
behavior is unchanged. This authored dataset is not a live handoff: new manual
startup/visibility and custody proof remain pending; the previous lease remains
expired/drained.
Owning implementation-task closure and graph/evidence reconciliation remain
parent-owned. Runtime pins/flags are unchanged. This work adds no Scheduler
runtime, new DI/Configuration framework or test harness. Push, merge and release
remain outside this checkpoint. See [verification](verification.md) for later
recorded results rather than inferring them from this source summary.

## Accepted R08 scope and remaining work

The later fresh isolated **R08 case passed in 52 seconds**, and the separate
existing **authoring case passed in 53 seconds**. Each saved native TRX guard
accepted total 1 / skipped 0, and each parent final SQL/Audit assertion passed.
The corrected layer-permission model run separately passed six cases, comprising
five rechecked stories and one new permission matrix; it is not a final 145-case
portal batch. Production/strict TypeScript passed for that correction.

The accepted R08 snapshot is
`.cis/local/testing/rm09-completion/r08-final-isolated-inputs.json`, SHA-256
`1d4eada93fc0d0f5f316ab3c193c995419fbb26aff85a1edf2bc4cfdb2f5f267`,
with **158 source files and four built inputs**. Its separate acceptance record,
`.cis/local/testing/rm09-completion/r08-accepted-evidence.json`, has SHA-256
`8ec3a794b6e5b4e862aab209bd25d47ebd58d6309d4e73309d3f42e852f33780`.
Earlier manifests, failures and their costs remain unchanged. WORK-183 and
WORK-184 reached native Complete/valid/zero blockers; WORK-182 was already
Complete. WORK-185 closure is parent-owned and was in progress at this update.
These results accept the bounded R08 implementation scope only.

The separate fresh rollout case **failed after 46 seconds** with Node exit
3221226505 during metadata editing, before rollout. Native custody joined with
`hostStopped=false`. Its exact cause is unknown. Original WORK-181/WORK-168
rollout/adoption acceptance and final parent rollout SQL/Audit remain pending;
there is no green combined three-case batch, platform diagnosis, whole-portal
completion or Scheduler runtime claim. The manual-only Shared fixture is built
and source-reviewed, and a finite 3,600-second lease request is prepared. No new
manual session is live or handed off at this checkpoint.

## Final R08 closure and live review

Native CIS accepted WORK-182, WORK-183, WORK-184 and WORK-185 as Complete,
valid with zero blockers. This closes only the approved R08 iteration.
`r08-native-closeout.json` retains each native transition result/hash and the
scoped evidence. Original WORK-181/168 rollout/adoption acceptance remains
InProgress: the last fresh rollout host exited with observed code 3221226505;
its native custody joined, but its complete SQL/Audit/adoption assertions did
not pass. Separate current R08 and authoring native stories each passed,
including their report guards and final parent assertions. No combined green
three-case batch or resolved Node cause is claimed.

The updated local review instance was verified ready at
[Applications](https://127.0.0.1:50061/applications), with entry and health both
HTTP 200 and its isolated visible Edge opened. It expires on **26 November 2026
at 19:30:27 Europe/Malta**. Choose Operator A, managed-a, Configuration;
`shared.features` has a genuine Common-only assigned publication and its row
menu offers the application Override workflow. Existing `shared.settings`
retains the cohort/report examples. Operator B stays read only.

Current live pointer: `.cis/local/testing/rm09-completion/manual-active-session.json`.
The finite session remains owned by CIS-0030/WORK-181 under WORK-150, with a
3,600-second lease inside its 4,200,000-ms startup/lease/cleanup envelope. Its
runner records actual wall and joined cleanup only on expiry or explicit stop;
resources are intentionally live at handoff. No Scheduler implementation,
external deployment, push, merge or release was performed.
