---
title: "RM-10 WORK-204 independent source review"
type: review-record
status: Draft
change_id: CIS-0030
task_id: WORK-204
reviewer: /root/rm10_runtime_reconcile
review_scope: source-only
native_evidence: pending-root-verification
---

# WORK-204 independent review

No unresolved required finding remains in the source reviewed below. This is an independent source review of the approved P03/P04/P14 contract and installed-discovery delta, not a native test result, task-completion approval or RM10 delivery claim. The reviewer did not implement this delta, run builds/tests, invoke CIS/Git, install tooling or mutate product source. The separately prepared local CIS accounting repair proposal is excluded from this review.

Requirements: the retained latest RM10 v1.1 source (SHA-256 `cbb75ceec89564cefeebb003ab51eed565c2bbcad4e18235954accad97c36510`) and the approved P01–P18 profile in `rm10-contract-reconciliation.md`. The file manifest below records the exact reviewed current bytes; later edits require the affected portion to be reviewed again.

## Required findings and disposition

| Finding | Required behavior | Disposition in reviewed source |
| --- | --- | --- |
| R204-01: fixed discovery page profiles differed between public codecs | C#, TypeScript and schema must agree on the fixed complete-v1 page boundary; a future advertisement is a different concern. | Resolved. `ManagementWire.Validation.cs` requires complete-v1 for both page DTOs; TypeScript `wire-validation.ts` now does the same; both schema profile fields use `const: complete-v1`. Four shared wrong/future-profile negative vectors and direct TypeScript public-codec assertions cover this boundary. |
| R204-02: reconciliation response omitted two exact C# echoes | A returned resolver record must match the detached command's observation and summary as well as its IDs, build and logical business outcome. | Resolved by the previously coordinated owner correction, confirmed independently. `ManagementSchedulerClient.Transport.cs` checks ObservedAtUtc and SummaryJson; the TypeScript client checks the corresponding fields. C# authored client cases include each mismatch and a positive case. |
| R204-03: terminal proof must never become ordinary callback admission | A read-only terminalReconciliation record, or an unsupported future admission kind, cannot be accepted as admitted/replayed execution. | Resolved by the previously coordinated owner correction, confirmed independently. Both wire validators and typed-client paths require an omitted legacy kind or execution for ordinary admitted/replayed responses. Terminal reconciliation results separately require recovery and settled/committed facts; their attempt records permit no enteredAt/acquisition observation. Authored shared/client negative cases retain this separation. |
| R204-04: advertisement lexical integers need both TypeScript parser stages | JSON 1.0 or 1e0 must not become an accepted integer advertisement after JavaScript numeric conversion. | Owner-found correction verified. `wire-json.ts` integerTokenPath captures apiDiscoveryVersion; `wire.ts` selects that token path for both ServiceInfo and Capabilities; positiveInt retains the positive Int32 bound. Four shared lexical negatives and direct TypeScript assertions cover 1.0/1e0 for both DTOs. Integer future advertisement version2 remains readable and inert. |
| R204-05: typed C# request handoff omitted the new reconciliation command | The typed client must carry the command through both its RestBody selector and the actual selected content codec; standalone wire support is insufficient. | Resolved in current source after the root's native run exposed the gap. `ManagementSchedulerClient.Transport.cs` Body now selects RestBody.Json for ManagementSchedulerReconciliationCommand, and ManagementSchedulerContentCodec already encodes that exact DTO. The nine meaningful real-route/response-echo cases exercise this request path; their final native result remains with the root. The initial source review inspected the wire codec and response checks but missed this separate request handoff. |
| R204-06: two authored TypeScript tests did not represent their stated expectation | A negative provenance vector must actually differ; cancellation during joined cleanup must preserve an already decoded HTTP result under the existing client contract. | Corrected test source without relaxing runtime validation or changing client-core transport semantics. The negative literal now has the same original attempt ID but distinct original/provenance build IDs. A separate ten-field mutation test asserts unequal build/executor structures before expecting rejection. The cleanup test observes the native abort signal, proves the promise waits for disposal, and retains established HTTP/result/cleanup facts. The root retains the initial two failures and focused retry evidence separately. |

All dispositions above describe the final source and authored checks. The root has reported initial native failures and is retaining their corrections and final verification separately; the reviewer has not promoted test sources or a corrected assertion into passing evidence. No additional optional change is required for this delivery boundary.

## Contract, compatibility and authority assessment

- P03 keeps legacy ServiceInfo/features and application implementedApis/callerHints bounded at64 as a named closed operation projection. The service validates the fixed operation set and duplicates; it does not silently take the first64 entries of a growing list. The separate complete inventory is finite (128 descriptors), sorted by operation ID and paged with default32/max64. Current source composes actual existing backend/configuration descriptors and the two installed discovery routes, without advertising unimplemented Scheduler handlers.
- Application discovery checks current application visibility before returning a page. Its hints are explicitly advisory; unresolved Configuration resource authority is not synthesized from an application grant. Signed continuations retain endpoint, actor/principal claims, security profile/policy, exact application, page size, complete inventory digest and existing namespace/authority/recovery epoch. A cursor is data, never a destination URL or execution permit.
- Existing required C# client interfaces and positional DTO constructors/Deconstruct members remain intact. Discovery and terminal reconciliation use optional companion ports. New attempt, active-snapshot, capsule and provenance data use additive optional members; legacy omission remains unknown rather than implying active content, compatibility or effect provenance. The TypeScript legacy Scheduler client port explicitly excludes the separate reconciliation methods.
- Desired Task definition/attribution and ActiveSnapshot remain distinct; snapshot revision must match ActiveRevision. Attempt business outcome, transaction completion, worker observation time, server receipt time and reported instance label are separate bounded facts. Revisions/sequences/attempt counts remain lossless Int64 text rather than JavaScript numbers or a clamp to the current policy ceiling.
- OriginalEffectProvenance is an independently disclosed relationship. Established provenance requires the original attempt/build/executor; unknown/redacted/unavailable states carry none of those identities. A matching visible attempt must agree on build/executor and cannot be the reserved terminal-reconciliation record. Later resolver metadata does not substitute for the original producing worker.
- Both clients use existing transport, finite entry deadlines, cancellation, response ownership/cleanup and read policy. Fixed page clients validate profile/application echoes. Mutating terminal reconciliation has no administrative operation key, ownership generation or automatic mutation retry. Reconciliation exact echoes use the detached request. Native capability checks and original-result proof remain server/worker responsibilities, not facts established by serialization.

## Responsibility and verification expansion

The reviewed delta stays within WORK-204: compatible portable contracts, optional clients/substitutes and real bounded API discovery. It introduces no scheduler runtime, replacement lease, transaction/DI/auth framework, new recovery authority or business callback retry owner.

P14 deliberately separates sixteen business starts from64 ordinary execution/continuation admissions and one separately reserved terminal-only record. Public history counters remain lossless and portable; representation bounds do not falsely claim that a production store already reserves or enforces this profile. The optional reconciliation command describes a fresh authenticated original-result observation, not evidence that such a lookup or transaction has occurred. A legacy capsule without OriginalResultContract acquires no inferred recovery compatibility.

Required later native responsibilities remain with their planned implementation owners: real trusted catalog/schema/installed Scheduler inventory (157), complete acceptance and byte/quota reservations (158), attempt/history authority and reserved65th record idempotency (160), actual native handler/typed original-result integration and original producing provenance (161), and worker rescan/recovery/drain compatibility (162), with ingress and consumer proof under169/170. At64, new effect/continuation admission must refuse while Pending/OutcomeUnknown and protected references remain; fresh authorized read-only lookup can resolve a committed original through the reserved record. These proofs are not discharged by WORK-204.

The present conformance catalogs contain111 generic and136 Scheduler cases. This count was inspected as static metadata; it is not an executed case count or a passing result. Focused current C#/TypeScript/real-discovery checks belong to the root's native evidence record. No new test framework, broad Cartesian testing campaign, deployment or release qualification is requested by this review.

## Exact reviewed file snapshot

Snapshot UTC: 2026-11-27T19:50:06.222753+00:00. Paths below are relative to the CISLIB repository root. SHA-256 values identify reviewed source, contract, documentation and authored checks.

| File | SHA-256 |
| --- | --- |
| `contracts/management/v1/README.md` | `b3b1f6033b224d2243ead7b8b6475e77d690e247f9ae0a579cdf843bd236c36f` |
| `contracts/management/v1/scheduler-contract.md` | `4ba91e968aeda30bf1e0a5582b73ed509b0f2b2bfc1efe8678be414e0e24944a` |
| `contracts/management/v1/contract.schema.json` | `fdda0c8ac0ac8cbda3b10e55d98f1be7c8ec2351fa6fc1e9110480e9c6fa4967` |
| `contracts/management/v1/scheduler.schema.json` | `0a74272267f0a3ab16180cdd63a9fe01b28c253cda604696715ce37b6bd0696f` |
| `contracts/management/v1/openapi.json` | `c06aac13ee66933592aaf77bf0421883618c1cd4c447c6d64ca89107f93427c4` |
| `conformance/management/v1/wire-cases.json` | `cddcae53602a06f758b6425e6931ca63fd98a625b167736f600d60b84144316f` |
| `conformance/management/v1/scheduler-cases.json` | `c5ff0230906eedef2b326de37f390a8606aa52cb3eefa95174fddf8a676785ff` |
| `implementations/csharp/src/CIS.Core/Management/Contracts/IManagementApiDiscoveryClient.cs` | `015c4b20a703292902487de27c934bbae00ef5d94770bfef91898ce1e7282782` |
| `implementations/csharp/src/CIS.Core/Management/Contracts/ManagementModels.cs` | `2bb4bf83ba4867ec8bc4f767bd20d8e85dbe96fe46ad42573e3037a8fcebeca5` |
| `implementations/csharp/src/CIS.Core/Management/Client/ManagementClient.ApiDiscovery.cs` | `24a4acbbf952561d5813a79d8a95fd558324d4d56c4fbc0cfb65f965ade4772c` |
| `implementations/csharp/src/CIS.Core/Management/Client/ManagementClient.cs` | `d817d4cdfd9897d539b7d6a6bb09757ddaa4c9ab3b090369ed3b1f9b787ad335` |
| `implementations/csharp/src/CIS.Core/Management/Client/ManagementSchedulerClient.cs` | `a3bcc32f9890e26890aac30dc9fd7cb75c3988a070729d916e8d05b3f2086334` |
| `implementations/csharp/src/CIS.Core/Management/Client/ManagementSchedulerClient.Transport.cs` | `f9b65cfb53032e261344d2cc617a1f7be9fdfcafc63a40e2859dc61a02c79fbf` |
| `implementations/csharp/src/CIS.Core/Management/Scheduler/IManagementSchedulerClient.cs` | `412875607693d3d3d2dd8c41dfdf4b14ca4ec5da9912db1286875e8810eaa372` |
| `implementations/csharp/src/CIS.Core/Management/Scheduler/ManagementSchedulerModels.cs` | `f1bc7611113335c79d863f9ab27bb1dadb69d8704285c5998a58b40d27243fba` |
| `implementations/csharp/src/CIS.Core/Management/Scheduler/ManagementSchedulerPrimitives.cs` | `50371e604e92bee621ac80ba3d460ee6c0ceefcca9f18716da27398e391aad8b` |
| `implementations/csharp/src/CIS.Core/Management/Wire/ManagementWire.Validation.cs` | `1b24237dbe3d52bd671e8a7bb38a4db119ac495bb3d95dee34214c5116b18b87` |
| `implementations/csharp/src/CIS.Core/Management/Wire/ManagementWire.Freeze.cs` | `862c488536419433e3bf35326903bf16ddf12a3ace09e17eea39cdbb0691c9d3` |
| `implementations/csharp/src/CIS.Core/Management/Wire/ManagementSchedulerWire.Commands.cs` | `fd11d92eac0368e5becb3c13c9492d7769b6ea1a8aab024f1fefb8c3a6542b41` |
| `implementations/csharp/src/CIS.Core/Management/Wire/ManagementSchedulerWire.Observations.cs` | `eea9dd16cd2556a421c8d1b05cc68cb3a0ca44687108db0ea2eb982b15e2fe03` |
| `implementations/csharp/applications/CIS.Management.Service/Http/ManagementEndpoints.ApiDiscovery.cs` | `a49ebf0fb5d252b7b43a4a4e09f6d27789f19fadb784fb963d13fcd33592d345` |
| `implementations/csharp/applications/CIS.Management.Service/Http/ManagementEndpoints.cs` | `990008b5e722ab3687d03892111749dc1a8aa5dd0cf759631449d6aa574f72e3` |
| `implementations/csharp/applications/CIS.Management.Service/Http/ManagementDiscoveryQuery.cs` | `bdb7bd454d7ac03d4c8018ece2c5e9d830b152544d2233bc735f70d584a41e12` |
| `implementations/csharp/applications/CIS.Management.Service/Http/ManagementCursor.cs` | `e6ba1e2ea618d8c9825776c643b95786e521294ac395ef76ea95c67aadbe569f` |
| `implementations/typescript/packages/management-client/src/models.ts` | `87e8ac0bb0dffe927095160b6553b72535d322abed49560c2cfe1c8b7ac0d468` |
| `implementations/typescript/packages/management-client/src/client.ts` | `6b4e5a9b18a8d8517f8f6737cdf727cadad45233d32ee06dbf4bbd144b5790a0` |
| `implementations/typescript/packages/management-client/src/wire-validation.ts` | `83b02a16562cff71acca13b87d59e682cc99acbcdf26cb75ba03423a83ec7403` |
| `implementations/typescript/packages/management-client/src/wire.ts` | `e8db1f4de6903ede9fc32fdd6173c324b1caf906d5a3aad1bc48cb5fa3a3086c` |
| `implementations/typescript/packages/management-client/src/wire-json.ts` | `448cb1d1637671b265e954c6a0935178a00ffeb95498c4757208117bed668838` |
| `implementations/typescript/packages/management-client/src/scheduler-models.ts` | `361199aba0f069e19ac8922dae5f8b03c80ac43c1fd76fe8d4927ed5ee5ee204` |
| `implementations/typescript/packages/management-client/src/scheduler-client.ts` | `95e9b8a5bc296881af948faa5869f42252e7fb5abb7a6c9a98b93fa23e76e7a1` |
| `implementations/typescript/packages/management-client/src/scheduler-wire-validation.ts` | `40b668a5f91f6ebed13488cb79fd63a4e16c28908b528d1f70546593097be196` |
| `implementations/csharp/tests/CIS.Core.UnitTests/Management/ManagementApiDiscoveryTests.cs` | `fa1bfb53c30617f143c68fb62df8b771f56884555fc9a92ce11f53593eefbdb7` |
| `implementations/csharp/tests/CIS.Core.UnitTests/Management/ManagementSchedulerWireTests.cs` | `361e033da09ac1adc84365617ef7a3a803709a7b4ae7d028afcbd564f7ce0ae8` |
| `implementations/csharp/tests/CIS.Core.UnitTests/Management/ManagementSchedulerClientTests.cs` | `4a6aecd4dca916f1f08536d27f464af46e98641a6bbf727cbfa1204b7dd2a85c` |
| `implementations/csharp/tests/CIS.Core.IntegrationTests/Management/ManagementApiDiscoveryTests.cs` | `26b810a09061ed7c473971da2f1bd7fba77da1d990dc08a85986b51e314d6b93` |
| `implementations/csharp/tests/CIS.Core.IntegrationTests/Management/ManagementDiscoveryBoundaryTests.cs` | `d5ee49da4fde8607614d5fb41f0228b5b1728c08a9e9a990469484f53a0cd1d3` |
| `implementations/typescript/tests/api-discovery.test.mjs` | `356bd2c740434965c2a821f50ea9974e191548d3c1ec1739aafd485c41f33a4e` |
| `implementations/typescript/tests/scheduler-reconciliation.test.mjs` | `eb653818f79f6af8f54cd818dad65a76baeaafd0707052747ea06f6d1220bc37` |
| `docs/modules/management/api-discovery.md` | `33dafa6f04857c1769f63156d49d2df401a2240682b6f78a86ae2313eadfbf90` |
| `implementations/csharp/src/CIS.Core/Management/Client/ManagementSchedulerContentCodec.cs` | `2445f88bfabd993632a63d2b0a373d1e3c1ce8395751ec0f26887e3db0ae686a` |
| `implementations/csharp/tests/CIS.Core.UnitTests/Management/ManagementWireTests.cs` | `6b872e43879456a6922f172970fa90ded7056f7c76fe5206f27b297f79ec2220` |
| `implementations/csharp/tests/CIS.Core.UnitTests/Management/ManagementClientTests.cs` | `8d725b596322cd0442f00774ad626db56a033f314d41633de068f09a2f26a940` |
| `implementations/typescript/tests/scheduler-wire.test.mjs` | `318f8a33730cf2a30ab7ced442496bfd4f6680b68f9ce56f175522a17b2adce9` |
| `implementations/typescript/packages/client-core/src/request.ts` | `3f6134fd6210bac1df6fbfd00850b1ce9d46f7a4c4c5c0f57f9c46aa53bcf215` |
