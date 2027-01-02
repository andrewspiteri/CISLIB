---
title: "Verify PostgreSQL receipt anchors across fresh and prepared Messaging stores"
type: change-proposal
record_format: proportionate
status: Proposed
change_id: CIS-0036
outcome: "An empty handoff and reply require no finite-source query. Every populated reference remains protected across row visibility boundaries, repeated preparation and recovery."
baseline_kind: git
baseline: "ed39679f2f29b473468da726f869df1a06a374e4"
graph_build_id: "sha256:49d59c58118bbf9a26169aa726a0f3029848e77be98f526dce5f7da168f5032d"
impact_roots: "[{\u0022Id\u0022:\u0022cislib::symbol::CIS.Messaging/project/implementations%2Fcsharp%2Fsrc%2FCIS.Core%2FCIS.Core.csproj/csharp/class/CIS.Messaging.PostgreSql.PostgreSqlMessagingSchema\u0022,\u0022Kind\u0022:null}]"
repository_baselines_path: creation-inputs.json
repository_baselines_sha256: "sha256:3ec3a020a1e4e307cb027df06c6db44be29463f7da080b4935159e7cd557e961"
authority: proposed
---

# CIS-0036: Verify PostgreSQL receipt anchors across fresh and prepared Messaging stores

## Outcome

An empty handoff and reply require no finite-source query. Every populated reference remains protected across row visibility boundaries, repeated preparation and recovery.

## Impact roots

- `cislib::symbol::CIS.Messaging/project/implementations%2Fcsharp%2Fsrc%2FCIS.Core%2FCIS.Core.csproj/csharp/class/CIS.Messaging.PostgreSql.PostgreSqlMessagingSchema` (any kind)

## Constraints

- Necessary tasks and supporting work derive from the recorded outcome authorization.
- Changes outside its scope or overall limits require a specific decision.

## Acceptance criteria

- Prove that a claim and its completion avoid the finite-source lookup only when both references are null. Isolate trigger locks from other SQL.
- Keep handoff and reply checks independent of caller visibility. Reject hidden finite sources and invalid references while preserving ordinary receipts and rejection requirements.
- Preserve existing step checksums, verify the predecessor before owner execution and reject drift in functions or triggers. Prove interruption, rollback, repeatability and successful retry.
- Record focused native and package tests, separate service runs and documentation validation in the [verification record](verification.md). Keep Ledger installation and release qualification separate.
