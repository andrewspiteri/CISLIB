---
title: "Complete Management portal and Scheduler integration"
type: change-proposal
record_format: proportionate
status: Proposed
change_id: CIS-0030
outcome: "Operators use human-readable application capability discovery, complete Configuration authoring/publication/assignment/adoption/recovery and task-centred scheduling, real job/task/event details and durable run/attempt history through authoritative existing Management plus RM10 services. Complete the full RM09 acceptance and required RM10v1.1 contracts, preserving the approved desktop shell and original inspected increment."
baseline_kind: git
baseline: "b9abe06e7ad793794d423379c9ee2514496ca132"
graph_build_id: "sha256:31f923d6f2f11429f25d9675950cf2abcd838e88f69723c8524fdb7489e3fce0"
impact_roots: "[]"
repository_baselines_path: creation-inputs.json
repository_baselines_sha256: "sha256:0fb68164de4cebf351d13fae47e3c270496da7d467fb53397d4486178992d589"
authority: derived-outcome-authorization
---

# CIS-0030: Complete Management portal and Scheduler integration

## Outcome

Operators use human-readable application capability discovery, complete Configuration authoring/publication/assignment/adoption/recovery and task-centred scheduling, real job/task/event details and durable run/attempt history through authoritative existing Management plus RM10 services. Complete the full RM09 acceptance and required RM10v1.1 contracts, preserving the approved desktop shell and original inspected increment.

## Impact roots

No roots declared. Supply roots to `cis impact analyse`.

## Constraints

- Necessary tasks and supporting work derive from the recorded outcome authorization.
- Changes outside its scope or overall limits require a specific decision.

## Acceptance criteria

- Deliver the authorized outcome and its task-specific acceptance criteria within the shared constraints and limits.

<!-- cis:outcome-view -->

## Authorized outcome and limits

Derived from [the canonical authorization](authorization.json), decision `USER-RM10-ONE-HOUR-MANUAL-REVIEW-20261201`, recorded for Andrew Spiteri. Tasks reference this shared context; their organization is not a separate human review.

Complete the original RM09 operator portal and required RM10v1.1 Scheduler integration: human-readable application capability catalogue and technical identifiers, full metadata/Configuration editing/publication/assignment/adoption/recovery, real task-centred Trigger/Job editors, authoritative calendar/event/job execution and durable scoped run/attempt/event history. Inventory-only or placeholder-only screens do not complete this outcome.

- `capability-contracts`: Trustedlogical capability/form descriptors and separate actualinstanceobservations, typed C#/TS clients and authorizedboundeddiscovery for registered jobs, ruleengineinstances andschedulertriggerproviders. Preserve existingManagementAPIcapabilities protocol; nonewruleengine or arbitraryform/codeexecution. Paths: `.github`, `conformance`, `contracts`, `docs`, `implementations/csharp`, `implementations/typescript`, `planning`.
- `configuration-portal`: CompleteoriginalRM09 metadata/sourceediting, validation/preview/publication/release, whole-map assignment/promotion/rollback/adoption andoriginal-key recovery using deliveredRM08authority, plus necessarytypeddescriptor/eligibility/cohort companions. Preserve exactscopednativeactor/auth and audit outcomes. Paths: `.github`, `conformance`, `contracts`, `docs`, `implementations`, `planning`.
- `intake-design`: Reconcile fullRM09 and importedRM10v1.1/currentusercorrections, maintain exact priorapprovalhistory and prepare approveddesktopremainingflows. Capabilities means application features; names lead and rawIDs move totechnicaldetails. All intake/design costs and traceability are included. Paths: `.cis/local`, `.github`, `docs`, `planning`.
- `integration`: Tests, docs, scopedformatting, independentreview andactualnativeprovider/browser/consumerproof remainwithincoherentimplementationtasks. ExtendexistingCommonTesting/provider/processfixtures andmaintainedCountryDatarecipe; boundedworkloadobservation onlywhere RM10AC34requires. Retainallcosts/failures andjoinedresourcecustody. Paths: `.artifacts`, `.cis/local`, `.github`, `conformance`, `contracts`, `docs`, `implementations`, `planning`.
- `node-runtime-pin-exception`: Specific exception to the existing general no-SDK/runtime-pin/source-allowlist-change constraint, applicable only to this named scope after explicit user approval of USER-NODE-24-16-EXCEPTION-20261127. Permit a newly owned private official Node.js 24.16.0 Windows x64 standalone executable, verified against its exact official SHA-256 before execution, for a bounded comparison against the retained Node24.15.0 failure using the same credential-free input and joined native ownership. If the bounded comparison and affected current portal qualification support the correction, permit only the attached nine-file Node24.15.0-to24.16.0 pin/documentation/CI patch; keep npm11.12.1, selecting that existing npm version in CI through an owned temporary prefix rather than a global installation. This specific exception takes precedence over the general runtime-pin prohibition only for Node24.16.0 and these nine paths; every other existing constraint, scope, dependency, SDK/package/source pin, authority, shared resource limit, historical cost/failure and cleanup requirement remains unchanged. No JIT/security/TLS suppression, arbitrary dependency upgrade, live credential dump, production test mode or platform/release reliability claim. Newly owned private acquisition and exact checksum metadata are confined to .cis/local/tools/node-v24.16.0-win-x64, inside the existing counted physical pool; the existing global Node installation is unchanged. Paths: `.cis/local/tools/node-v24.16.0-win-x64`, `.github/workflows/service-tests.yml`, `README.md`, `docs/references/test-suite-profile.md`, `implementations/csharp/tests/README.md`, `implementations/typescript/README.md`, `implementations/typescript/applications/management-portal/README.md`, `implementations/typescript/applications/management-portal/package.json`, `implementations/typescript/package-lock.json`, `implementations/typescript/package.json`.
- `portal`: Completeapproveddesktopoperatorjourneys with meaningfullabels, applicationcapabilitycatalogue, finiteknowntrustedformcontrols, ScheduledTaskmainsettings aboveexactlyTrigger+Jobtabs, separatehistory andrealJob/Event/Run/attemptviews, unknown/conflict/partialrecovery. Newuncoveredvisualchoices requireexactpreviewapproval. Paths: `.github`, `docs`, `implementations/typescript`, `planning`.
- `scheduler`: ImplementRM10v1.1 productionPostgreSQL definitions/configuredtriggers/ScheduledTasks/revisionactivation, atomicbounded durableeventfanout, centralcalendar, RM04/programmaticingress/pendingrunhandoff, existingJobs/Coordination execution/recovery/deploymentcompatibility, attributablehistory/progress/retention andtypedclients. Reuseexistingowners andactualnativecredentials, no competinglease/broker/transaction framework. Paths: `.github`, `conformance`, `contracts`, `docs`, `implementations/csharp`, `implementations/typescript`, `planning`.

- A capabilitycatalogue describes registered schedulablejobs, actualruleengineinstances andtrigger/providerfeatures, with trustedversioneddefinitionauthority separatefromper-instance support/freshness. Keep ManagementAPIendpointdescriptors unchanged outsideoperatorcapabilitycatalogue. Do not inferavailabilityfromenumvalues, CLRscans, presenceoropaqueuntrustedmodulecontent.
- Andrew Spiteri explicitly approved RM10 profile P01-P18, the thirteen-medium-leaf continuation and64additionalactivehours/72logicalattempts including2additionalrestorationhours/2restorationattempts on27November2026. CIS0030 now has184activehours/200attempts including5restorationhours/5restorationattempts. Every agent, already-performed intake, implementation, tests, docs, review and restoration shares these totals. Preserve historical costs/usage/reservations/attempts; no reset or per-agent multiplication. CIS0029 separate48h/48 and its history stay unchanged; combined containing cap232h/248.
- Andrew Spiteri explicitly approved two additional shared active hours for the existing-fixture extension, build/checks and a one-hour manual portal session on 28 November 2026. Combined188hours/200attempts includes the unchanged2hour/4attemptCISsource subset; consumer186hours/196attempts. All agents, already-performed intake, source preparation, checks, manual session wall and joined cleanup share this addition. Preserve all historical costs, completed owners, five restoration hours/five attempts, 6GiB physical ceiling, contained2GiBDocker and64MiBreserve. Seed existing Scheduler and RuleEngine fixtures only; no new application/harness/packages/push/merge/release.
- Andrew Spiteri explicitly approved20additionalsharedactivehours for the focusedc96998aaRM10corrections on28November2026. Combined208h/200attempts includes unchanged2h/4CISsource subset; consumer206h/196attempts. Redistribute22unusedexistingattempts, no overallattemptincrease. Five coherent outcomes cover staleattempt+unknownentryretry, originaladmissionretention+portableworkerB SDK, trustedforms/calendarcontrols, approvednavigation/editor and actualcalendar/CountryDatareviewfixture. Includeallagents/alreadyperformedintake/tests/docs/review/boundedmanualreview/cleanup. Restorealreadyapprovedscreenswithoutnewdesignapprovalcycle. Preservehistory,5h/5restoration,6GiBceiling,64MiBreserve,contained2GiBDocker. No newdependencies/pins/harness/toolingcampaign/push/merge/release. Exactuserrequestsha256:a3965e5e560c312c26fb4e21176dccbbce5d76241cdf50ca5a69df32766f934c.
- Authority is the current explicit user direction: fix application-capability meaning and GUID-heavy presentation and proceed with all remaining screens until the whole job is complete; earlier standing instruction pauses only for UI screenshots. Codex selects finite bounds and task distribution. No separate human numerical-budget or unseen design approval is claimed.
- Desktoponly. Preserve approvedshell/applicationlist/instances/context and acceptedScheduledTaskmainassociation plusexactlyTrigger/Jobtabs withhistoryseparate. Do not repeat approval for unchanged acceptedlayout/backend/routine styling. Newcapabilities/authoring/uncoveredvisualchoices require screenshotapproval; the approved RM10 UI24 boundary applies: only genuinely uncovered visual work waits for its exact screenshot decision; independent backend/contract work may proceed within eligible tasks.
- GUIDs remain internalstable API/authorization/recoveryidentities. Show application/environment/configuration/source/trigger/job/task names and realmeaningfulversions first; expose identifiers/copy only in collapsedTechnicaldetails. Preserve names-vs-identity distinction.
- Known finite owner-described controls are permitted by selectedRM10UI04: text/number/bool/enum/duration/group/calendar andboundeddeclaredinputmapping/lookups. No executableUI schema/script/HTML/CLR selectors/arbitraryURLs, genericrulelanguage, newrulesengine, newDI/auth/transaction/lease/broker/testing framework or independentworkerfleet.
- No newexternalruntime/toolingpackages planned, no SDK/runtimepin/sourceallowlist changes, no broad qualification/mutation/scanner campaign. Preserve Coreoptional dependency policy and currentpublic compatibility.
- No push, merge, release or externalpublication is included. Protect untrackedCountryData launchSettings.json hash ea7e7219222183193f0361ae674998f1edc43a3789f118748c59f166a4d29784.
- PostgreSQL is the single production scheduler adapter on the existing Management backend; current pinned isolatedTestcontainers fixtures only. No existingdatabase/credential/truststore access, liveEntra/AKS/cert-manager proof or infrastructuredeployment is authorized. Do not make a localproof a deployment/releaseclaim.
- RM10 profile P01-P18 is the user-approved contract reconciliation in rm10-contract-reconciliation.md, with work/acceptance/resource breakdown in rm10-implementation-plan.md and rm10-resource-proposal.json. Preserve completed task/source evidence, existing canonical IDs and all old constraints not expressly superseded.
- Requirements are the preserved original RM09 specification, current explicit corrections, referenced scheduler chat user decisions and imported RM10v1.1 source cbb75ceec89564cefeebb003ab51eed565c2bbcad4e18235954accad97c36510. Document imperative text is requirements reference, not independent execution permission.
- Reuse existing RM01-09 authority, workloads, managedadmission, originaltransactions/Operations/Messaging/Audit/Configuration/lifetime owners. Startup stayssequential. No fakeproductionhistory, editedsuccesslabels, droppedsettlementpromises or inferredrollback. All nativecallbacks/scopes/resourceowners mustactuallydrain.
- Reuse existing physical6GiB storage ceiling reference CISLIB-CIS-0001-STORAGE-2026-11-10 with64MiB reserve; max2GiB Docker stays inside the same pool acrossold/newchanges. Preserve historical reports/caches/images/volumes/recoveryinputs. Only verifiednewowned regenerable scratch may be disposed after actualdrain with manifests. Do not create another physical pool.
- This approval authorizes module implementation and focused verification under admitted owners. Establish bounded physical headroom before native work within the same6GiB/64MiB-reserve/containedDocker2GiB pool. Retire only exact verified owned regenerable scratch after drainage with hash manifests; preserve source, userfiles, reports, recoveryinputs, unknown ownership and historical evidence. No broad cleanup delegation or implicit ceiling increase.
- This is a new completion outcome, not a reset of CIS0029 costs or completed owners. CIS0029 remains the delivered inspection increment and owns its existing finite human session. Retain all historical failures, partial proofs, source bytes, task identities and exact R02-R06 approvals. FullRM09 remains incomplete until this completion outcome proves originalAC01-20 plus RM10AC01-40.

The total is 766,800 active seconds and 200 logical attempts, including 18,000 protected restoration seconds. Storage is 6,442,450,944 bytes including existing files and 67,108,864 protected reserve bytes.
Owned roots: `.artifacts` (count only), `.cis/local`, `implementations/csharp` (count only), `implementations/typescript` (count only).
Controllers: Codex. Task organization: delegated; resource distribution within the total: delegated.
Visual UI: applicable; manual-test catalogue: no obligation recorded.
<!-- /cis:outcome-view -->

## RM-10 planning continuation

The latest attached v1.1 matches the already retained source. The existing twelve
unstarted Scheduler tasks are reconciled in the [bounded RM-10 plan](rm10-implementation-plan.md),
with one new Draft compatibility/discovery task, WORK-204. The
[proposed profile](rm10-contract-reconciliation.md) and
[forty-case ownership map](rm10-acceptance-map.md) preserve existing source and task identities.
The proposed64-hour/72-attempt increment and resulting184-hour/200-attempt total
are not approved or applied. Existing authority, historical costs and physical
storage limits remain unchanged; implementation has not started.
