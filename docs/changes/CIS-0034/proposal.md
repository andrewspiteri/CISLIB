---
title: "Atomic operation persistence and PostgreSQL round trips"
type: change-proposal
record_format: proportionate
status: Proposed
change_id: CIS-0034
outcome: "Reduce redundant database work and compose one qualified prepared original with its domain mutation, lifecycle protection and Messaging on the existing explicit owner."
baseline_kind: git
baseline: "cb79ad06c591e479a8f5110a91b3a966d453368a"
graph_build_id: "sha256:a0a05f3a713ed0e1ade98593a4b115c1d43a5677034469bb1b3ff9091e4da7ab"
impact_roots: "[{\u0022Id\u0022:\u0022cislib::symbol::CIS.Operations/project/implementations%2Fcsharp%2Fsrc%2FCIS.Core%2FCIS.Core.csproj/csharp/class/CIS.Operations.PostgreSql.PostgreSqlOperationJournal\u0022,\u0022Kind\u0022:null},{\u0022Id\u0022:\u0022cislib::symbol::CIS.Messaging/project/implementations%2Fcsharp%2Fsrc%2FCIS.Core%2FCIS.Core.csproj/csharp/class/CIS.Messaging.PostgreSql.PostgreSqlMessagingStore\u0022,\u0022Kind\u0022:null}]"
repository_baselines_path: creation-inputs.json
repository_baselines_sha256: "sha256:7049bc6187a7e04e61f839258f47f8caee41e6dda273a2f6560f6a9020ffc1d9"
authority: proposed
---

# CIS-0034: Atomic operation persistence and PostgreSQL round trips

## Outcome

Reduce redundant database work and compose one qualified prepared original with its domain mutation, lifecycle protection and Messaging on the existing explicit owner.

## Impact roots

- `cislib::symbol::CIS.Operations/project/implementations%2Fcsharp%2Fsrc%2FCIS.Core%2FCIS.Core.csproj/csharp/class/CIS.Operations.PostgreSql.PostgreSqlOperationJournal` (any kind)
- `cislib::symbol::CIS.Messaging/project/implementations%2Fcsharp%2Fsrc%2FCIS.Core%2FCIS.Core.csproj/csharp/class/CIS.Messaging.PostgreSql.PostgreSqlMessagingStore` (any kind)

## Constraints

- Necessary tasks and supporting work derive from the recorded outcome authorization.
- Changes outside its scope or overall limits require a specific decision.

## Acceptance criteria

- Preserve RM-02 completion, RM-03 identity, exact recovery, current authority, lifecycle protection, Messaging custody and retention across supported layouts.
- Remove redundant ordinary client checks while retaining native activation, role, time and budget evidence. Show the difference in a matched native screen.
- Offer an additive single-command path for one qualified PostgreSQL original. Prove conditional evidence, independent public package consumption, rollback, concurrency, disclosure and cleanup on the applicable boundaries.
- Record outcomes and remaining limits for CB-AC01 through CB-AC10 in the [verification record](verification.md). No release, workflow or Ledger adoption is included.

## Provenance and scope

The owner supplied [specification v1.0](source-v1.0.md) on 25 December 2026 as
`CISLIB_Atomic_Operation_Persistence_and_Round_Trip_Optimization_Specification_v1_0.md`.
Original SHA-256 `254d58ce766e99f6cfaaebeb2044bdf384a403367ff43a096a56aced831008bc`.
The assigned change is CIS-0034 on `codex/atomic-operation-persistence`.
The imported brief records external objectives. The [v1 integration guide](integration.md)
defines the implemented subset. Product decisions, workflow spending, migration
authority and release status remain with their owners.
