# RM-10 focused CIS closeout hold

Checkpoint: 28 November 2026. This records the primary control checkout at
`C:/miscwork/portfolio/cislib`; receipt paths below are relative to that checkout.
The isolated implementation candidate and its native verification remain separate.

WORK-206's original bounded manual session passed **1/0/0**, reached ordinary
expiry, drained and retained runner exit 0. Its `Complete` transition was rejected
with exit 2 and `applied: false`; the canonical task remains **InProgress**. The
rejection concerns foundation currentness, not a failed manual test. It does not
invalidate the eligible focused correction owners or qualify their newer behavior.

## Foundation currentness

- BRD status cannot establish currency because the primary authority graph is
  unavailable. Its explicit diagnostic requests a graph build.
- Technical intent is valid and document-Active, but effective-Stale because its
  approved BRD baseline is currently classified as unknown.
- The valid, document-Active solution-design pair inherits that stale technical
  intent. Its technical-intent version still matches the approved binding.
- UI direction is valid and document-Active, but effective-Stale through the
  unavailable current solution-design version. Its questionnaire is **complete:
  12 answered, 0 unanswered**, with the exact approved questionnaire hash.

This is a currentness hold. Technical intent and the solution-design pair have no
diff from their recorded approval commits `3eabd7f1` and `3c351284`; UI direction
and its questionnaire have no diff from their recorded current payload at
`87d18ba6`. The BRD working difference is one CIS-managed RM11 `Reference` evidence
row, preserving the authored product baseline.

| Retained approval/binding | Exact value |
| --- | --- |
| BRD approved content | `sha256:6190ff89fbcb18f0e009e516f8cd1bafa6855e5891713c66dbc9eed57e3bc5ce` |
| Technical-intent approved content | `sha256:6d31eb9fb1effa30260edd940f99eba1c27c87512f30ceee847ab5269890b1c5` |
| Solution-design/component-sheet approved bundle | `sha256:bb80fa7b9d396ec39a5ade1b76267044a7845f2f60625a934f2802c27ac08161` |
| Solution bundle's technical-intent version | `semantic-v1:90692b384b0041bb71ed8ae26100042726f34453dc27ead65f89fad14b52695c` |
| UI-direction approved content | `sha256:a44e8795a32b2a865b15b521f50bc29f0e0adc910befe4d8ae6f3163d8d31d50` |
| UI-direction's solution-design binding | `semantic-v1:0e7bfb36f4adfc4380abccde1d2acb97de9f16016df4cf35cb776d4ebfd65a42` |
| Current questionnaire and approved questionnaire binding | `sha256:0cd4cf05e3276732c73358b1b5d90439d31eea85017b829885f4736ea9527f89` |

## Retained receipts and resource boundary

All status commands used the existing `Invoke-Rm10Cis` wrapper, owner WORK-210,
`--workspace . --format json`. Their combined recorded metadata cost is 46,429 ms.

| Command / observation | Exit | Receipt under `.cis/local/scheduler-intake/` |
| --- | ---: | --- |
| `technical-intent status` — valid, Stale | 0 | `focused-foundation-ti-status-audit-v1.json` |
| `solution-design status` — valid, Stale | 0 | `focused-foundation-sd-status-audit-v1.json` |
| `ui-direction status` — valid, Stale | 0 | `focused-foundation-ui-status-audit-v1.json` |
| `brd status` — authority graph unavailable | 2 | `focused-foundation-brd-status-audit-v1.json` |
| `ui-direction questions status` — complete, not current | 5 | `focused-foundation-ui-questions-status-audit-v1.json` |
| WORK-206 `Complete` transition — rejected, not applied | 2 | `focused-manual206-complete.json` |

WORK-206's actual result remains at
`.artifacts/management-portal/CIS-0030/WORK-206/rm10-manual-review-serve-v2/results/manual-review.trx`
and its canonical task's completion evidence retains joined runner exit 0.
Command costs remain in
`.cis/local/configuration-publication-intake/metadata-costs.jsonl`.

Do not repeat the graph campaign to clear this status. The retained
`focused-derived-cache-retirement.json` records a transient counted-storage
overrun: **6,622,307,409 bytes** against the unchanged **6,442,450,944-byte** ceiling.
The newly derived database was 1,263,087,616 bytes and compiler cache 194,326,138
bytes against a 512 MiB forecast. Exact disposable-cache retirement and the older
primary graph disposition remain in that receipt and
`focused-retired-stale-graph.json`; source, approvals and historical reports remain
preserved.

No product reapproval, new graph generation, canonical status edit or source
change was performed for this closeout review. Foundation currentness remains
held; this note grants no additional storage or execution allocation. Final
correction verification and task evidence are recorded separately by their owners.
