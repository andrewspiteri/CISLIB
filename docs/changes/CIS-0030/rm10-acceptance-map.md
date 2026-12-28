---
title: "RM-09 and RM-10 qualified acceptance cross-reference"
type: traceability
status: Verified
change_id: CIS-0030
---

# RM-09 and RM-10 acceptance cross-reference

This maps all 60 imported criteria to retained results for the current candidate;
it is not a new qualification run. Full requirements remain in
[the feature specification](feature-specification.md). Retained source hashes:
RM09 `1574ec2624247a95945b68f318e67d0ea4595b8fbd8e116eff149059ad502633`;
[RM10 v1.1](../../../planning/scheduler/sources/CISLIB_RM10_Application_Scheduler_and_Triggers_Specification_v1.1.md)
`cbb75ceec89564cefeebb003ab51eed565c2bbcad4e18235954accad97c36510`.

WORK-165, WORK-166 and WORK-169 are Complete. WORK-170 focused qualification
is complete: the maintained consumer and representative idle-scale cases pass.
CIS has recorded WORK-170 Complete. No executable successor is queued in the current plan.
Task completion and screenshots alone are not runtime evidence. Component
counts overlap and must not be added; earlier failed reports remain failed.

Each result qualifies its recorded source/build snapshot. WORK-169 records
later report, entry-accounting, checkpoint and drain corrections; WORK-165/166
record their current UI candidates. This working-tree candidate is not
identified by an older retained HEAD. S170 records the final native input snapshot
and current unchanged-input/reuse assessment. No single green all-60 suite or
immutable qualified commit is claimed by this working-tree cross-reference.

## Evidence references

Exact report paths, source/build hashes, strict guards, retained failures,
cleanup and unchanged-result reuse assessments remain in these existing records.
Local JSON filenames below are relative to their stated existing directory.

- **Design:** [R07 package](review-package.md) and native
  `.cis/local/configuration-publication-intake/rm09c-r07-user-approve.json`
  (`Approved`, `applied:true`); [R08](r08-user-approval.json),
  [R09](r09-user-approval.json) and
  [Instance status](instance-status-user-approval.json) retain separate exact
  renderer/PNG approvals. These establish design, not runtime.
- **Session / inspection:** `.cis/local/testing/rm09-completion/work156-evidence.json`
  (52 pure, 2 native) and `work173-evidence.json` in that directory
  (53 pure, one corrected native inspection). Actual OIDC/database-session/
  JWT/HTTPS/browser observations are separate from controlled UI response races.
- **Authority / metadata:** that directory's `work171-evidence.json`
  (corrected 41-case native grants/recovery), `work154-evidence.json`
  (48 cohort/discovery checks) and `work174-evidence.json`
  (75 pure, 2 native metadata/recovery cases).
- **Configuration:** [testing/exact reports](configuration-testing.md),
  [coverage matrix](configuration-coverage-matrix.md),
  [R09 verification](r09-implementation-verification.md),
  [Instance verification](instance-status-verification.md) and
  [follow-up verification](configuration-followup-verification.md).
  Four earlier successful reports contain 12 distinct native cases; four later
  browser boundaries passed separately, not as a new combined 16-case run.
  The follow-up/final reconciliation supersede earlier pending-status prose,
  without erasing the original results.
- **S204:** [contract/discovery verification](rm10-work204-verification.md),
  688 checks at its checkpoint; portable contracts alone do not prove scheduling.
- **S157 / S158:** [catalog](rm10-work157-verification.md),
  [admission](rm10-work158-verification.md) and
  `.cis/local/scheduler-intake/work157-primary-final-results-20261128.json`
  / `work158-final-results-20261128.json`: 59 / 25 distinct checks.
- **S159 / S160:** [calendar](rm10-work159-verification.md),
  [history](rm10-work160-verification.md) and
  `.cis/local/scheduler-intake/work159-160-final-results-20261128.json`:
  23 / 379 checks, 402 distinct within that combined checkpoint.
  The component transaction proof did not itself prove the complete native worker
  application identity or A/B processes; S161/S162/S169 supply distinct boundaries.
- **S161 / S162 / S172 / S175:** existing tasks
  [161](agent-tasks/WORK-161.md), [162](agent-tasks/WORK-162.md),
  [172](agent-tasks/WORK-172.md), [175](agent-tasks/WORK-175.md) and
  `.cis/local/scheduler-intake/work161-final-results-20261128.json`,
  `work162-final-results-20261128.json`, `work172-final-results-20261128.json`,
  `work175-final-results-20261128.json`: 128 / 166 / 493 / 1,007 checks.
  S175 includes four native API/migration cases and one native catalog browser
  case; participation is not binary attestation or execution authority.
- **S165 / S166:** [editor](agent-tasks/WORK-165.md),
  [history UI](agent-tasks/WORK-166.md) and
  `.cis/local/scheduler-intake/work165-final-results-20261128.json`
  / `work166-final-results-20261128.json`: 53 / 55 checks including two / one
  current native cases. Shared pure checks overlap. Native parents verify actual
  SQL/Operations/Audit and joined cleanup; screenshot inspection is separate.
- **S169:** [delivery/process task](agent-tasks/WORK-169.md) and
  `.cis/local/scheduler-intake/work169-final-results-20261128.json`:
  865 checks (357 C#, 205 Node, 298 schema, five native rows).
  Exact control/ingress/outcome rows remain from earlier batches under explicit
  unchanged-input assessments; the final process report is
  `WORK-169/rm10-w169-native-process-v7/results/work169-native-process-v7.trx`.
  No fabricated green combined native report replaces the failed batches.

- **S170:** [maintained-consumer/closeout task](agent-tasks/WORK-170.md) and
  `.cis/local/scheduler-intake/work170-final-results-20261128.json`,
  SHA-256 `6d96848dd9d69006ba136e189865be376f75c57e3fde77ce08281de4656a2723`:
  17 affected example cases and two distinct native cases pass; zero required
  failures/skips remain. The complete idle case is retained from
  `rm10-w170-native-consumer-idle-v3` (the actual report remains 1 passed/1 failed).
  CountryData passed separately in
  `WORK-170/rm10-w170-native-country-v4/results/work170-native-country-v4.trx`
  (1/1, strict guard). There is no synthetic green two-case batch.
  Exact current native inputs are
  `.cis/local/scheduler-intake/work170-native-source-v3-20261128.json`,
  SHA-256 `6efc8065958255c39cd1866dbf711b0c474e44369fc8b660e803db9ae3daae69`.
  `work170-current-reuse-v1-20261128.json` verifies eight unchanged example
  source/DLL inputs, unchanged Core/Service and 219 Portal outputs, six unchanged
  SDK source inputs and 46 recorded current SDK distribution files. Four scoped
  format-verification phases passed. Existing v2/v3/v4 cleanup records confirm
  joined processes and absent owned containers/volumes. Failed builds/reports and
  actual costs remain retained. Canonical WORK-170 closeout is recorded Complete.

## Accepted RM-09 replacements

**AC13:** [Andrew's exact R09 decision](r09-user-approval.json), recorded
26 November, approves the four-image version-list direction with a requested
read-only comparison. Manifest:
`e8833e1d6d84a8e584aa00b44f475e5dba861e806cceb597d9ce06e98a9031ae`.
[Reviewed scope](review-package-r09.md) and
[version plan](ux-r09-version-plan.md) replace the normal canary wizard with
Save version and separate Deploy of an exact retained pair; deploying an older
version is rollback. Existing targeting must be disclosed before whole-map
replacement. The later explicit user clarification fixes comparison against
the currently deployed version.
[Final reconciliation](configuration-obligation-reconciliation.md) records
WORK-150/167/181 Cancelled with replacement provenance, retaining useful completed
children, unmet original wizard criteria, failures and costs. It does not claim
the old wizard passed. Actual
`ActualVersionDeployClearsPinsConflictsAndRecoversCommittedDeliveryLoss`
in `rm09c-configuration-interrupted-cases` proves retained pin replacement,
conflict, exact-original recovery and generation-advancing rollback semantics.

**AC14:** [Andrew's separate Instance decision](instance-status-user-approval.json)
records “Approve this layout”, Instance / Configuration version in use / Status
columns and manifest
`d5fa9f40b97b812506b94224efa977067872a4bd499ea7c179a0425bde8180bc`.
This changes presentation, not observation meaning. The actual follow-up
`ActualInstanceStatusPreservesMixedObservationsAcrossPagingAndBrowserReadBoundaries`
retains mixed current states, desired/applied/history distinctions, natural
staleness, closed registrations, no-recipient targets and page-local counts.

## RM-09 criteria

| Acceptance | Actual qualified result / current disposition | Evidence boundary |
| --- | --- | --- |
| RM09-AC01 | Design; Configuration; S175/S165/S166 | Exact approved packages and native inspection/change journeys/API mappings. Approval alone is not runtime acceptance. |
| RM09-AC02 | Design's persisted exact approvals and unchanged artifacts; separate R08/R09/Instance decisions | Accepted approvals remain retained; routine fixes do not create another decision. This cross-reference claims no fresh restart experiment. |
| RM09-AC03 | Session / inspection; Authority | Actual OIDC/PKCE/database sessions and independently authorized JWT/HTTPS. Local production-path refusal tests are not external Entra deployment. |
| RM09-AC04 | Authority / metadata; Configuration; S172/S175/S165/S166 | Direct API, source/target, cursor, original-reference, URL and cross-application refusals; current read/write/recovery grants. |
| RM09-AC05 | Authority legacy/malformed companions; inspection; S175/S165/S166 | Unsupported/unknown stays explicit; opaque detail stays safe; observations install no definitions or grants. |
| RM09-AC06 | Session; native cohort/discovery; S175/S166 | Query-bound protected continuation, including 26-row catalog/history observations; counts describe authorized loaded pages. |
| RM09-AC07 | Inspection; Instance status; S175/S166 | Identity, presence, receipt freshness, desired/history and original producer remain distinct; inspection grants no ownership control. |
| RM09-AC08 | Metadata native edit/conflict/recovery | Display fields only; competing ETags preserve drafts for deliberate reconciliation. |
| RM09-AC09 | Metadata; Configuration; S165 | Actual commit followed by controlled delivery loss/reload/exact-original lookup; one effect/required Audit, separate current cleanup. |
| RM09-AC10 | Session; Metadata grant removal; Configuration session boundaries; S165/S166 | Actual cookie/user changes and unauthenticated refresh retire protected state. Controlled delay/401 cases remain UI-retirement evidence. |
| RM09-AC11 | Configuration preview/Save/pair tests; S165 | No-effect preview, exact immutable bytes and coherent references, Save without assignment and zero-registration creation. |
| RM09-AC12 | Configuration release-conflict and Deploy/pins/conflict; S165 | Fresh native grants/preconditions, preserved permitted drafts, explicit continuation and no automatic uncertain resubmission. |
| RM09-AC13 | Accepted R09 replacement above; native Deploy/pins/recovery/rollback | Superseded normal wizard, not a historical wizard pass; explicit targeting replacement and immutable generation-advancing rollback retained. |
| RM09-AC14 | Accepted Instance presentation above; follow-up mixed-state native case | Mixed current states, naturally stale/offline and desired/history stay distinct; no-recipient or old successful reports are not convergence. |
| RM09-AC15 | Session and Configuration unavailable-read boundaries | Dated snapshot, disabled writes, no queue, fresh reconnect. Controlled unavailable delivery after real reads is not infrastructure-outage qualification. |
| RM09-AC16 | Authority content/default grants; Metadata omission-to-clear; Configuration rights; S166 | Protected fields/summaries/capsules/event payloads omitted; redaction markers cannot preserve editable hidden values. |
| RM09-AC17 | S204/S175/S169 portable results; Configuration lexical JSON/ETag/URL; S165/S166 selectors | Exact integers/framing/prefixes/unknown states/body limits and malformed UTF-8 retain their C#/TS/browser boundaries. |
| RM09-AC18 | Native inspection; R09 900/1280/1920 widths; Instance focus; S175/S165/S166 | Actual desktop keyboard/panel/Back/focus/dirty-navigation checks and inspected screenshots; no mobile/exhaustive accessibility claim. |
| RM09-AC19 | Session; work155 bounded receipt evidence; Configuration storage refusal; S175/S165/S166 pages | Finite owners/caches/drafts/pages/originals; cancellation or restart never establishes remote rollback. |
| RM09-AC20 | Native Metadata/RM08 Configuration; S175 catalog, S165 editor, S166 history; S170 | Real provider/browser acceptance plus current unchanged-input/composition checks; no mock-only or inventory-only closure. Canonical WORK-170 closeout is recorded. |

## RM-10 criteria

| Acceptance | Retained owners / actual qualified result | Evidence boundary / remaining work |
| --- | --- | --- |
| RM10-AC01 | WORK-157/161/162; S157/S161/S162 | Passive registration/disabled inspection, real Jobs entry and authenticated bootstrap; unselected behavior retained. |
| RM10-AC02 | WORK-172/161; S172/S161 | Exact owner/scope/job/resource across native bindings; category/payload labels confer no handler authority. |
| RM10-AC03 | WORK-161; S161/S204 | Event-driven activation and existing occurrence/legacy calendar compatibility; no invented calendar metadata. |
| RM10-AC04 | WORK-159/158; S159/S158 | Real replica arbitration, atomic event/fanout/cursor and commit-boundary fault evidence. |
| RM10-AC05 | WORK-159; S159 | Daily/Weekly zones, unavailable/DST boundaries and shared preview/production evaluator; controlled time labelled. |
| RM10-AC06 | WORK-159; S159 | Due edits, pause/resume/misfire bounds and cursor arbitration retain committed instants and pending work. |
| RM10-AC07 | WORK-159/160; S159/S160 | FixedDelay predecessor/settlement boundaries; manual runs/extra associations cannot advance the designated predecessor. |
| RM10-AC08 | WORK-158/169; S158/S169 | Secured RM04 ingress, lost receipt, exact occurrence replay/conflict; no job-lifetime inbox transaction. |
| RM10-AC09 | WORK-158; S158 | Whole fanout rollback, real fault/quota/outgoing participants, actual 64/65 and input/capsule/aggregate limits. |
| RM10-AC10 | WORK-158; S158 | Zero-run receipt survives later task changes; first successful admission freezes the complete set. |
| RM10-AC11 | WORK-157/158; S157/S158 | Exact active capture and immutable selection/settings survive edits/replay; compact receipt disclosure does not require prunable capsules. |
| RM10-AC12 | WORK-161; S161 | Actual typed captured settings and independent live root; component scope does not imply a new facade enrollment proof. |
| RM10-AC13 | WORK-160/161/162; S158/S160/S161/S162 | Native pending control/admission serialization, distinct source/task/job/local-admission effects and protected references. |
| RM10-AC14 | WORK-172/161/162; S158/S161/S162/S172 | Genuine producer/requester/worker authority and reported instances; labels/creator/executor cannot impersonate each other. |
| RM10-AC15 | WORK-161/162; S161/S162/S169 | Shared-key exclusion/guarded effects, distinct A/B processes and resource bounds; no timeout-based permission. |
| RM10-AC16 | WORK-160/169; S160/S169 | Guarded effect/RM03/outgoing transaction, lost acknowledgement, fresh typed lookup and late evidence; original outcome versus failed cleanup. |
| RM10-AC17 | WORK-161/162; S161/S162/S169 | Held callbacks/scopes, renewal/dependency drain, loss/cancellation and joined custody; no inferred rollback or managed cleanup. |
| RM10-AC18 | WORK-160/162; S160/S162/S169 | Default no automatic callback replay, captured backoff and unresolved-start bounds; Busy/Deferred are not business starts or recovery evidence. |
| RM10-AC19 | WORK-162; S162/S169 | Actual managed bootstrap/control outage/rescan. S169's explicit local drain policy is separate from S162's genuine RM07 proof. |
| RM10-AC20 | WORK-169/162; S162/S169 | Authoritative responsibilities survive notification/transport/process interruption; committed outbox ownership survives closed new-work admission. |
| RM10-AC21 | WORK-158/165; S158/S165 | One manual target, original replay and native disabled/unauthorized refusal; admission is not callback completion. |
| RM10-AC22 | WORK-160/166; S160/S166/S169 | Same run across Task/Job history, distinct producer/resolver attempts, native 26-run filter/pages; no attempt-inflated success. |
| RM10-AC23 | WORK-160; S160/S169 | Ordered/duplicate/lower/conflicting/late reports, real SDK receipt compatibility, preserved entry/progress/cleanup/provenance; no Running resurrection. |
| RM10-AC24 | WORK-160/172/166; S158/S160/S172/S166 | Bounded progress/summary/pages and current exact-resource/content grants; receipt identities/counts disclosed all-or-nothing. |
| RM10-AC25 | WORK-160; S158/S160 | Selected/row-limited cleanup, protected unknown/original pins, receipt independence and full-quota reserved settlement; no invented replay cutoff. |
| RM10-AC26 | WORK-165; S165 | Actual selector/version drafts, two Trigger/Job tabs, mappings/preview, permissions/session and dirty-draft conflicts. |
| RM10-AC27 | WORK-157/165; S157/S165 | Trusted finite schema/calendar/mapper/lookup controls and native refusal; executable descriptors/observations cannot install definitions. |
| RM10-AC28 | WORK-157/165; S157/S158/S165 | Configuration Save/Deploy/typed adoption, coherent desired/active revisions, partial originals/shared impact and old captures. |
| RM10-AC29 | WORK-172/161/165; S161/S172/S165 | Exact inherited executor, unsupported delegation refusal, binding rechecks and sealed settings; policy publication is not host restart. |
| RM10-AC30 | WORK-166; S166 | Separate Task history/event navigation/run-attempt panel, native provenance/content redaction; no third contextual tab. |
| RM10-AC31 | WORK-157/158/160; S158/S160/S165/S166 | Original Transactions/Operations/Audit/Messaging and rollback policy; payload-free administrative Audit, no destination archive claim. |
| RM10-AC32 | WORK-204/161/170; S204/S161/S175/S169/S170 | Affected contracts/clients/adapters and 17 maintained-example cases qualified; current Core/Service/Portal/SDK unchanged-input checks retain prior results without rerunning accepted tests. |
| RM10-AC33 | WORK-170/169; S169/S170 | Real CountryApplication central calendar + public custom event, two Tasks/one Job, actual adopted settings, guarded typed prefixes and explicit continuation. One CountryData child; multi-instance/A-B proof is separately S169. |
| RM10-AC34 | WORK-159/160/162/170; S159/S160/S162/S170 | 201 real definitions/bindings/enabled active Tasks, main plus four 50-Task sources, eight completed native page-100 scans; no idle handler/owner/history growth, then one real callback/effect and joined cleanup. Runtime/source bounds, not OS-thread or zero-log measurement. |
| RM10-AC35 | WORK-204/170; S204/S170 and current guides | Accepted source/owners/adapters/migrations/layouts retained; exact current native snapshot/reuse records and all 60 criteria reconciled. Canonical WORK-170 closeout is recorded Complete. |
| RM10-AC36 | WORK-204/161/166; S161/S166/S169 | Actual loaded build/handler, original producer versus different resolver and immutable old attribution; explicit unknown, not binary attestation. |
| RM10-AC37 | WORK-162, supporting WORK-169; S162/S169 | Distinct A/B finite work plus public continuous duty between iterations, same key, actual renewal/cleanup/compatible handoff; local drain policy identified. |
| RM10-AC38 | WORK-169/162/166; S162/S169/S166 | Actual kill/join around commit/durable reports, fresh different-build typed recovery, one run/A producer and unknown/failed old cleanup. |
| RM10-AC39 | WORK-169/170; S169/S170 | S169 proves guarded cross-build compatibility/hard-16 conservation. Maintained consumer actually refuses a false digest before final effects, then validates its typed prefix and completes the same original under a fresh grant; no arbitrary instruction resume. |
| RM10-AC40 | WORK-157/162/166; S157/S162/S175/S166 | Old/new contract capture, passive compatibility and registration-scoped waiting; no retry burn, fleet inference or fabricated failure. |

## Current qualification and closeout boundary

No required implementation or focused-verification issue remains in this pass.
S170 supplies the maintained CountryData and hundreds-idle native observations,
actual source/currentness checks and this final cross-reference. Its supported
canonical task/accounting transition is Complete, confirmed by the supported CLI
receipt `rm10-w170-complete-v1` and post-close owner status. Passing tests alone
did not perform that transition. Earlier qualification
programmes and completed adoption owners were not restarted.

Selected evidence uses the recorded Windows/.NET/Node candidate and isolated
PostgreSQL/RabbitMQ/HTTPS/browser/child processes. Controlled local OIDC/Entra
mappings are not external federation/deployment proof. Component transaction
proofs keep their application-identity limit; S169 supplies separate native
worker/process proof. Compact receipts/provenance survive eligible detail pruning;
30-day detail and 180-day daily aggregates are distinct, with no assumed safe
duplicate replay cutoff. Default retry remains disabled; explicit continuation
does not reset original identity, limits or accounting.

No accepted CISLIB adoption test was rerun. These records establish no live
deployment, Ubuntu/release qualification, binary attestation, provider failover,
Audit archive, push, merge or publication. Unrelated RuleEngine changes and user
edits remain outside this acceptance pass.
