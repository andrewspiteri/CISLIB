---
title: "RM-08 review corrections"
type: document
status: draft
change_id: CIS-0027
cis:
  stable_id: cislib:change:cis-0027:review-corrections
---

# RM-08 review corrections

The user supplied [this review of 842f60e8](review-842f60e8.md) after the initial
branch push and requested the described corrections. It identifies three P2
behavioral gaps. Source tracing independently confirmed each. This follow-up
preserves the reviewed requirements, all twelve completed implementation owners,
their costs and actual original evidence. It does not push or merge new changes.

Three coherent corrective tasks use delegated organization under the existing
implementation outcome:

| Owner | Change, regression and documentation |
| --- | --- |
| WORK-013 | Retain expired/untrusted prior authority before a control attempt replaces it. Prove that a held fresh Configuration read keeps admission closed after an unobserved authority gap; preserve healthy control and existing owner/session/stop fences. |
| WORK-014 | Restore the existing mapper's declared nested defaults after null and inside replacement collections. Keep data-only structural validation on the service, add explicit trusted per-object defaults where root JSON cannot express those defaults, and prove publication/release plus actual local acceptance. |
| WORK-015 | Retain bounded release/source-reference equality facts across same-cohort re-registration while discarding the old session token/envelope. Reject same-generation conflicts, permit unchanged content/new session and a genuinely changed cohort. |

WORK-013 receives two hours/two logical attempts, WORK-014 three hours/two
attempts and WORK-015 two hours/two attempts. These are transferred from unused
WORK-003 (two hours/two attempts), WORK-004 (three hours/two attempts) and
WORK-008 (two hours/two attempts). Donors remain above their recorded consumption
plus protected restoration. Every earlier restoration reservation is unchanged;
no additional reserve or external resource graph is created. Shared totals stay
76 active hours, 80 logical attempts and 8,100 restoration seconds, including all
agents, intake, implementation, native execution, review, documentation and CIS
metadata. The physical six-GiB ceiling, protected64MiB and counted Docker/cache
allowances remain unchanged. The applied canonical allocation records the
actual transfer; prior native/manual/metadata ledgers remain append-only.

Source work is independent across the admission, service-composition and local
snapshot files. Root serializes native builds/tests and CIS mutations. Existing
MSTest, real-provider fixtures and public Configuration APIs provide the proof;
no new framework, worker, timer, package, source mapping or test harness is added.
Runtime startup and actual owner teardown stay sequential.

The default-composition correction cannot safely infer a child type's declared
defaults from a root member that may be null, customized or an empty collection.
Finite object templates therefore belong to trusted local schema declarations
and the existing immutable stored definition, never metadata-only public shape
discovery. Templates are structural data, not executable CLR constructors or a
new validation language. Missing/invalid templates must fail clearly; flat
schemas retain their existing declaration. Full effective composition and
expansion budgets remain mandatory after partial-source validation.

## Validation observations

The current corrective candidate passed all1,142 selected Core Configuration and
Management units on Windows and separately on Ubuntu. Those selections include
six actual reporter/admission/Configuration bridge gap cases and eight added
same-cohort equality cases. All151 selected Linux contract/architecture cases
also passed. Linux used the retained pinned SDK/runtime and locked offline
packages with unchanged before/after input hashes; earlier candidate inputs and
receipts remain retained.

All101 selected actual PostgreSQL/native HTTPS/host integration cases passed,
including all16 new declared-default cases, the existing79 backend/publication/
release/snapshot/adoption/retention/persistence cases, five authenticated
bootstrap cases and the maintained CountryData workflow. The new native cases
publish sources, create and assign releases, fetch their exact source text and
digests, then perform the actual local Configuration commit. Declared defaults
match for null restoration, a customized captured parent and replacement
collections. Negative declaration, Unicode path, immutability and node/byte
expansion cases also passed. No skips or failed native cases remain in these
completed selections.

Native receipts below are relative to
`.artifacts/configuration-publication/CIS-0027/`:

| Check | Receipt |
| --- | --- |
| Windows1142 units | WORK-013/reviewed-core-corrections-unit-tests-final/results/reviewed-core.trx |
| Linux1142 units and151 contracts | WORK-013/linux-review-current/results/linux-units.trx; linux-contracts.trx |
| Actual provider/host101 cases | WORK-014/reviewed-service-provider-and-handoff/results/reviewed-service.trx |
| Current native parent references | WORK-014/reviewed-service-parent-build/native.log; final fixture-only rebuild at reviewed-service-fixture-rebuild/native.log |
| Final scoped whitespace verification | WORK-014/reviewed-corrections-format-verify, exit0 recorded in native-costs.jsonl; silent successful verification emits no log |

The first Core build stopped at strict MSTest argument-order analysis before
executing tests. An explicit actual-target local resolved that test-only naming
ambiguity. The first provider parent build compiled all actual references but
stopped at one nullable test declaration; an explicit non-null template assertion
resolved it. The final fixture-only rebuild reused those actual current service
and Core assemblies. Both original failures and their costs remain retained;
neither assertion nor compiler/analyzer policy was relaxed.

Independent review found and resolved one additional masking path in the first
fix: an unavailable prerequisite could consume an untrusted clock sample before
its gap was retained. The two observed-prerequisite regression rows now exercise
that case. Follow-up review confirms the correction and preservation of original
exception, event publication and stopping behavior. Same-cohort and service
composition reviews found no remaining finding.

Nested declarations now require explicit complete `objectDefaults` templates.
Flat constructor signatures and serialized bytes remain unchanged. Existing
provisioned schema identities cannot silently acquire different default data;
declare the corrected contract under a new schema version where needed. See the
[service guide](../../modules/management/configuration-service.md#declared-defaults-for-nested-objects).
Public shape metadata and HTTP/client contracts do not acquire default values or
new operations. No dependencies, pins, images, framework or external deployment
were added. Separate physical-process crash/federation/release qualification
limits from the initial acceptance record still apply.

The final review resource observation counts6,348,464,886 bytes under the
6,442,450,944-byte ceiling, leaving93,986,058 bytes after the fixed Docker/cache
allowances and protected64MiB are counted. No historical artifacts/global cache
were removed. Mixed conservative source estimates and actual native/CIS costs
total about50.03 active hours and17 logical attempts before the final three CIS
completion calls; those calls append their actual costs. All per-owner and shared
limits/reserves remain intact. Original specification and unrelated launch settings
hashes are unchanged. New changes are local; no further push or merge occurred.

All fifteen canonical tasks are now Complete through the supported CIS
transitions, including the three corrective owners. Their final completion costs
are appended to the existing ledger; total recorded shared use is about 50.12
hours of 76, with 17 logical attempts of 80. No old owner or result was reopened.
