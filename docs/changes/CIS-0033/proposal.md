---
title: "Optional pre-transaction Messaging publication scheduling"
type: change-proposal
record_format: proportionate
status: Proposed
change_id: CIS-0033
outcome: "Gate publisher capacity and reservation work before opening a database transaction, wake on bounded coalesced hints and deadlines and keep store observation and recovery independent without changing existing consumers."
baseline_kind: git
baseline: "cb79ad06c591e479a8f5110a91b3a966d453368a"
graph_build_id: "sha256:a0a05f3a713ed0e1ade98593a4b115c1d43a5677034469bb1b3ff9091e4da7ab"
impact_roots: "[]"
repository_baselines_path: creation-inputs.json
repository_baselines_sha256: "sha256:94b1b78a770447d88d2d91fe957a5d29ce6c4d4e46bd4eb81f5117969578a49f"
authority: proposed
---

# CIS-0033: Optional pre-transaction Messaging publication scheduling

## Outcome

Gate publisher capacity and reservation work before opening a database transaction, wake on bounded coalesced hints and deadlines and keep store observation and recovery independent without changing existing consumers.

## Impact roots

The change affects the Messaging runtime, hosted registration and the existing publisher wait.
It adds an opt-in singleton schedule in CIS.Core. The original heartbeat, transport, settlement,
transaction and message contracts retain their responsibilities. See the [hosting guide](../../modules/messaging/hosting.md#optional-publisher-scheduling).

## Constraints

- Necessary tasks and supporting work derive from the recorded outcome authorization.
- Changes outside its scope or overall limits require a specific decision.

## Acceptance criteria

- Preserve the original hosting behaviour for consumers with no schedule.
- A passive or deferred host must open no publication transaction and request no publication credit. The independent, bounded health transaction must still run.
- A signal can interrupt the existing wait. Only the normal reservation, admission and settlement paths can change an outbox record.
- Stop joins the original workers, subscriptions and observation. Failed or stale observations and invalid schedules withdraw readiness. Verify these cases with the [Messaging tests](../../../implementations/csharp/tests/CIS.Core.UnitTests/Messaging/MessagePublisherTests.Schedule.cs).
- Andrew Spiteri authorized this separate development branch, its Ledger integration and dependency update. Release, production activation and changing the default are outside this scope.

## Verification

The Release Messaging unit selection passed 323 tests without skips on Windows, including passive transaction counts and credit, timed and coalesced wake, independent observation during a blocked send, fatal and transient failures, stale health, schedule rejection and shutdown. Earlier selections of 321 and 322 passed before adding further cases. Reproduce from `implementations/csharp` with `dotnet test tests/CIS.Core.UnitTests/CIS.Core.UnitTests.csproj -c Release --filter "FullyQualifiedName~.Messaging."`. The scoped unit selection does not certify whole-project coverage, mutation, deployment or provider failover. Ledger's CIS-0022 review holds broker integration and process-level evidence separately.
