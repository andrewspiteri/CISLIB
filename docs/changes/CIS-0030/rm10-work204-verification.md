---
title: "RM-10 compatible contracts and discovery verification"
type: verification-record
status: Verified
change_id: CIS-0030
task_id: WORK-204
---

# WORK-204 verification

This increment adds compatible complete API discovery and the approved portable
Scheduler contract delta. It does not deliver the native Scheduler catalog,
calendar, event admission, worker dispatch or history store. Those remain with
the twelve retained dependent tasks and their real-provider/process obligations.

## Current verified results

| Check | Result | Exact retained evidence |
| --- | --- | --- |
| C# Release build and affected Unit tests |371 passed,0 failed,0 skipped;0 warnings/errors | `.artifacts/management-portal/CIS-0030/WORK-204/rm09c-rm10-204-csharp-verified-handoff/native.log` and `results/work204-unit.trx` |
| Pinned scoped C# whitespace apply/verification |Passed in the same successful phase | Same native invocation and retained command script `.cis/local/scheduler-intake/verify-work204-csharp.ps1` |
| Portable TypeScript build and browser import boundary |Passed | `.artifacts/management-portal/CIS-0030/WORK-204/rm09c-rm10-204-typescript-corrected/native.log` |
| Affected TypeScript wire/client tests |302 passed,0 failed,0 skipped | Same TypeScript log; no Node crash observed in this scoped check |
| Actual two-replica authenticated discovery fixture and strict TRX guard |15 passed,0 failed,0 skipped; strict guard passed; Integration Release build0 warnings/errors | `.artifacts/management-portal/CIS-0030/WORK-204/rm09c-rm10-204-native-discovery/native.log` and `results/work204-discovery.trx` |
| Independent source review |No unresolved required source finding | [Review and exact source snapshot](rm10-work204-review.md) |

The portable checks exercise111 generic and136 Scheduler literal conformance
cases, including closed commands, forbidden null/duplicate decoded names,
Int64 strings, exact timestamp/scalar boundaries, legacy64-item decoding,
complete-v1 page profiles, independent32/64 paging, active snapshots,
provenance privacy and the separate terminal-only reconciliation shape. Real
native REST client tests cover actual command selection, codecs, exact routes,
response binding, no automatic POST replay and joined ownership. CommonTesting
remains a finite consumer substitute, not evidence of SQL or native authority.

## Failures and corrections retained

- Initial C# builds found six test-source errors and then one missing test
  context argument. These were corrected; no product validation was disabled.
- The first executed C# pass returned361 passed/10 failed. Nine cases exposed a
  missing request-body selector for the new reconciliation command despite its
  standalone codec support. The selector is now present and those same nine
  actual-client cases pass. One discovery assertion incorrectly looked for
  unassembled query values in the exchange URL; it now inspects the native
  request's real Query collection.
- The first TypeScript launch failed before compilation because npm's child
  shell did not resolve Node. The retained correction invokes the same existing
  compiler commands through the absolute checksum-verified private Node24.16.0.
  Global Node, npm, package selections and scripts were not changed.
- The first executed TypeScript pass returned299 passed/2 failed. One generated
  negative vector had changed both supposedly different builds through an aliased
  source object; it now changes only the provenance. A standalone test also
  independently mutates each known build/executor field and checks inequality.
  The other assertion incorrectly expected a cancellation arriving during
  joined disposal to replace an already decoded HTTP result. It now verifies
  actual abort signalling, joined cleanup and preservation of the established
  result under the unchanged client transport contract.

All failed phase logs, test results, original metadata costs and controller
reflection remain retained. Corrections continue the same bounded logical
attempt; no success label, transport rule, check or historical cost was erased.

CIS plan validation passed with zero errors/warnings and the supported
InProgress-to-Complete transition succeeded for WORK-204. The engineering
completion-context command is not applicable because this repository has not
adopted engineering defaults; that policy was not introduced for this task.
A reflection initially attempted to close a nonexistent canonical provider
attempt. Its rejection is retained; the successful replacement records progress
with `closeAttempt:false`, preserving the genuinely settled ordinary-CLI attempt
in the existing local accounting overlay instead of inventing a provider run.

## Resource and authority boundary

The user approved the shared64-hour/72-attempt increment, including restoration,
under the existing6GiB physical ceiling. CIS recorded184hours/200attempts for
CIS-0030, including5restorationhours/5attempts, with64MiB storage reserve and
Docker at most2GiB inside the same pool. WORK-204 has its existing5-hour/6-attempt
envelope. Local ordinary-CLI accounting adds a conservative shared4-hour source
estimate for this increment to exact metadata/native journal costs, counting
all agents once within that estimate. All old owners and costs remain intact.

The native fixture used the existing pinned images already present locally,
isolated PostgreSQL/RabbitMQ, generated native credentials and two real HTTPS
product roots sharing the qualified backend/cursor authority. It verified the
complete installed inventory without advertising absent Scheduler handlers,
cross-replica continuation and endpoint/actor/application/page-size/policy/
inventory/epoch cursor boundaries. This is API-replica evidence; it is not the
separate two-worker-process execution proof required by162/169. All688 selected
tests passed across the three final phases. No Ubuntu or release qualification
is claimed by these Windows checks.

Only44 exact, drained, CIS-0030-owned regenerable Release folders were retired:
1,398 files/258,524,674 bytes, with pre-retirement hashes and successful build
ownership anchors. Source, restore assets, user files, all Debug outputs,
caches, reports and recovery inputs were preserved. The original summary's
OrderedDictionary measurement printed zero; the retained correction reconciles
the actual per-file manifest and absent targets. See the local manifest and
`release-scratch-retirement-correction.json` in `.cis/local/scheduler-intake/`.
Selective builds replaced only required outputs. The graph and its protected
backup were not compacted or deleted.

The final settled sample counted6,255,359,380 bytes, including1,622,988,608 Docker
bytes, leaving119,982,700 bytes above the64MiB reserve. Repository native process
count was zero. This is a settled sample, not a continuous peak measurement.
Source, Unit, Integration and Service output copies of Core had identical
SHA-256 `2963975baf05897e7f44ca0711578b58bf9fd2a595ef919104bacae0de086113`;
all45 reviewed source hashes still matched after final verification. The exact
storage and candidate manifests are retained as `work204-final-storage.json`
and `work204-candidate-hashes.json` in `.cis/local/scheduler-intake/`.

The five historical decomposed accounting roots still cannot receive their
approved increases because CIS validates them against only the current scope
basis while Plan legitimately preserves their approved historical basis. No
completed contract, ancestry, ledger or obsolete constraint was rewritten to
bypass this defect. A precise, bounded CIS source repair was prepared and
presented separately; it is not implemented or authorized by this record.

No push, merge, release, live database access, new package or external deployment
qualification is included. The unrelated CountryData launch settings remain
untracked and unchanged at SHA-256
`ea7e7219222183193f0361ae674998f1edc43a3789f118748c59f166a4d29784`.
