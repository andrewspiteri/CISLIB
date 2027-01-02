---
title: "Bound PostgreSQL processing receipt completion work after growth"
type: change-proposal
record_format: proportionate
status: Proposed
change_id: CIS-0037
outcome: "Complete the exact transaction-owned receipt with bounded access after a tiny table grows, preserving the existing identity, reply, retention and delivery rules. Measure the cold, prepared, churned and ordinary paths in isolated PostgreSQL tests."
baseline_kind: git
baseline: "f345d4421a585f3b9ad984fe24ec085a6a0c73af"
graph_build_id: "sha256:15fba33783e3f679d3e9d0c1ba39217c369e73a637734a2bcba815a1c6eeae5a"
impact_roots: "[{\u0022Id\u0022:\u0022cislib::symbol::CIS.Messaging/project/implementations%2Fcsharp%2Fsrc%2FCIS.Core%2FCIS.Core.csproj/csharp/class/CIS.Messaging.PostgreSql.PostgreSqlMessagingStore\u0022,\u0022Kind\u0022:null}]"
repository_baselines_path: creation-inputs.json
repository_baselines_sha256: "sha256:4b1c912e91bac5c9bcee88ca8caf6e225f864d4aefba9f01efa256e639e31f12"
authority: proposed
---

# CIS-0037: Bound PostgreSQL processing receipt completion work after growth

## Outcome

Complete the exact transaction-owned receipt with bounded access after a tiny table grows, preserving the existing identity, reply, retention and delivery rules. Measure the cold, prepared, churned and ordinary paths in isolated PostgreSQL tests.

## Impact roots

- `cislib::symbol::CIS.Messaging/project/implementations%2Fcsharp%2Fsrc%2FCIS.Core%2FCIS.Core.csproj/csharp/class/CIS.Messaging.PostgreSql.PostgreSqlMessagingStore` (any kind)

## Constraints

- Necessary tasks and supporting work derive from the recorded outcome authorization.
- Changes outside its scope or overall limits require a specific decision.

## Acceptance criteria

- Keep the receipt UPDATE conditional on the installed contract, exact owner and delivery, operation binding and any required staged reply. Prove refusal, rollback, replay, retention and scheduled retry on the supported schemas.
- Reproduce the stale scan on a long-lived prepared connection and compare to a new one. Check one valid target, zero unrelated rows discarded and reuse of the primary key through measured growth and churn. Record small-table and first-use costs independently.
- Keep the command count and schema unchanged. Do not refresh statistics on the runtime path, override production planner policy or retain a transaction to cache a hint.
- Record matched observations, focused native and package results, changed-code verification and remaining limitations in the [verification record](verification.md). Keep provider approval and any subsequent Ledger adoption separate.
