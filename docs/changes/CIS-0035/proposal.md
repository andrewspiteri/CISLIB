---
title: Measure finite PostgreSQL publication and no-reply processing
type: change-proposal
record_format: proportionate
status: Proposed
change_id: CIS-0035
outcome: "Measure and independently verify targeted reductions to PostgreSQL work for finite event publication and no-reply processing while preserving separate owner completion, exact fences, durability, expiry, retry and receiver custody."
baseline_kind: git
baseline: "25b4a828ce5f0d2f5ad968e350ff073e712cccb8"
authority: proposed
---

# CIS-0035 finite publication and no-reply processing

## Registration pending

This is a manual draft against the pinned CISLIB Git baseline.
The local CIS development binary `0.3.0+a1c8a876e30f387a20e6690286e7a18a0abb22b8`
requires a built graph for `cis change create`. Bounded graph attempts
stopped at 120 and 240 seconds. The latter wrote compiler analysis only.
The machine creation record, validated impact roots and graph publication
are pending. No approval or generated event is asserted.

## Outcome

Reduce redundant work in `CIS.Messaging.PostgreSql.PostgreSqlMessagingStore`
only where evidence demonstrates a benefit under the existing custody
contract.

## Acceptance criteria

- Measure the deployed PostgreSQL finite publication path before changing it. Keep immutable bytes, schema and activation guards, post-lock time, lease and admission fences, authoritative rollback and distinct pre-send and post-send commits.
- Evaluate no-reply processing separately. Keep the inbox, exact duplicate and conflict decisions, protected application effects and processing receipt in the same transaction. Preserve required reply or retry branches and failure classifications.
- Require fresh native failure and concurrency tests, unchanged coverage and mutation floors and independent matched consumer measurements before selection. Record uncertain or adverse outcomes. A provider probe alone cannot qualify integration.
- Keep shared changes separate from Ledger adoption. No dependency update, release, migration of a live store or workflow change is authorized by this proposal.

## Scope and evidence

Ledger CIS-0045 requests independent screening of F06 and F07. The input
was `CBS_Ledger_Phase_2_Common_Execution_Optimisation_Codex_Prompt_v1_0.md`
with SHA-256 `71f7b4757b45def97cc76bb547e1028b5b4344329dca4d0e32abecf2a54dd5e2`.
The [finite publication baseline](publisher.md) records the first probe
and pre-change regression tests. Receipt analysis proceeds separately.
L050 remains open.
