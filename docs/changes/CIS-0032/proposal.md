---
title: "CISLIB online migration corrections"
type: change-proposal
record_format: proportionate
status: Proposed
change_id: CIS-0032
outcome: "Prepare independently deployed PostgreSQL consumers with verified additive migrations, scoped activation and data-preserving rollback."
baseline_kind: git
baseline: "3f7394caf4a53da204524ba12a11e1c6a48fbdbf"
graph_build_id: "sha256:8115fede9bf34409a1d7e85e24041ed398a25e82f1579625823003881b7882a2"
impact_roots: "[{\u0022Id\u0022:\u0022cislib::symbol::CIS.Operations/project/implementations%2Fcsharp%2Fsrc%2FCIS.Core%2FCIS.Core.csproj/csharp/class/CIS.Operations.PostgreSql.PostgreSqlOperationSchema\u0022,\u0022Kind\u0022:null},{\u0022Id\u0022:\u0022cislib::symbol::CIS.Messaging/project/implementations%2Fcsharp%2Fsrc%2FCIS.Core%2FCIS.Core.csproj/csharp/class/CIS.Messaging.PostgreSql.PostgreSqlMessagingSchema\u0022,\u0022Kind\u0022:null},{\u0022Id\u0022:\u0022cislib::symbol::CIS.Coordination/project/implementations%2Fcsharp%2Fsrc%2FCIS.Core%2FCIS.Core.csproj/csharp/class/CIS.Coordination.PostgreSql.PostgreSqlCoordinationSchema\u0022,\u0022Kind\u0022:null}]"
repository_baselines_path: creation-inputs.json
repository_baselines_sha256: "sha256:a80953fcc08c55cc13ab7c150394a969fa3286d50ef981fbbb5f285c0af036ba"
authority: proposed
---

# CIS-0032: CISLIB online migration corrections

## Outcome

Prepare independently deployed PostgreSQL consumers with verified additive migrations, scoped activation and data-preserving rollback.

## Impact roots

- `cislib::symbol::CIS.Operations/project/implementations%2Fcsharp%2Fsrc%2FCIS.Core%2FCIS.Core.csproj/csharp/class/CIS.Operations.PostgreSql.PostgreSqlOperationSchema` (any kind)
- `cislib::symbol::CIS.Messaging/project/implementations%2Fcsharp%2Fsrc%2FCIS.Core%2FCIS.Core.csproj/csharp/class/CIS.Messaging.PostgreSql.PostgreSqlMessagingSchema` (any kind)
- `cislib::symbol::CIS.Coordination/project/implementations%2Fcsharp%2Fsrc%2FCIS.Core%2FCIS.Core.csproj/csharp/class/CIS.Coordination.PostgreSql.PostgreSqlCoordinationSchema` (any kind)

## Constraints

- Necessary tasks and supporting work derive from the recorded outcome authorization.
- Changes outside its scope or overall limits require a specific decision.

## Acceptance criteria

- Release preparation installs or adopts selected module-owned layouts, verifies
  the target contract and effective runtime access, and gates rollout on success.
- Online changes preserve legacy-compatible operation for unrelated owners.
  Activation admits only compatible lifecycle and messaging consumers for the
  selected data scope and preserves committed evidence across rollback.
- Native evidence covers PostgreSQL state, interruption and recovery,
  historical consumers, Management accounting and portal readiness.
  See the [verification record](verification.md).
