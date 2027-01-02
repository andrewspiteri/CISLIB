---
title: "WORK-001 independent foundation review"
type: review-record
status: draft
change_id: CIS-0018
cis:
  stable_id: cislib:change:cis-0018:review:work-001
---

# WORK-001 independent foundation review

The final frozen foundation source has no remaining required finding or material
optional correction. This conclusion covers the eleven Core Operations files,
three focused Unit source files, twelve shared canonical vectors and portable
contract. It does not establish a runtime coordinator, PostgreSQL journal,
maintenance, concrete observations, public helper or native passing result.

## Resolved required finding

The early review found one P2 passive-registration gap. Public definition
instances could be prefilled beyond the maximum while the installer checked
only equality with sixteen, and opaque definition/composition descriptors were
silently ignored or replaced. Metadata could then omit actual definitions.

The correction validates the entire relevant descriptor set before mutation:
opaque/keyed definition descriptors, overflow, duplicate aliases and malformed,
opaque, duplicate or mismatched composition are rejected without resolving a
factory. The add guard uses greater-than-or-equal to the maximum. Existing and
new composition snapshots retain one registration identity and copied ordinal
names. Focused source checks cover seventeen prefilled instances, duplicate
instances, opaque factories remaining uninvoked, keyed definitions and invalid
composition, including unchanged descriptor count on rejection. The finding is
resolved in source; actual test execution remains root's separate evidence.

## Contract and implementation fit

The public service has only Execute and independent GetResult as application
operations. Business Succeeded/Rejected, execution disposition and existing
RM-02 persistence facts remain distinct. Prepared has no commit claim. Store
claim/finalization methods are explicitly an infrastructure extension port,
not a public application claim/complete lifecycle. Scope data and constructed
caller/identity objects grant no authority. The normalizer receives the resolved
OperationScope and owns its typed snapshot; handlers do not receive a mutable
raw-input reference by accident of the API shape.

Identity limits preserve exact canonical application/environment values and
ordinal equality. Fingerprint/result bytes and configured lists are copied;
containers are read-only. Capability lists are explicit, finite and nonempty
where required. Optional maintenance remains disabled by an empty privileged
capability list. Registration invokes no scope resolver, normalizer or encoder,
opens no connection and registers no throwing durable-service placeholder.

The typed frame defines a fixed domain, big-endian versions and lengths, distinct
missing/null, invariant signed integers, normalized decimal coefficient/sign/
scale, strict UTF-8 NFC business text, copied bytes, ordered sequences and
unique normalized map keys sorted by UTF-8 bytes. Root depth, aggregate counts
including map keys, per-container entries and whole-frame limits are explicit.
The contract and hand-authored preimage vectors describe these same bytes.
Expected SHA-256 literals were filled independently by root; this reviewer did
not run a hashing/native test experiment. Source tests compare both encoded
preimages and digests and exercise culture, surrogate, normalization, ordering,
mutation and boundary behavior.

## Necessity and scope

No material product-responsibility or verification-machinery expansion was found.
A simpler operation-specific raw-byte encoder was considered; the selected
small closed typed frame supplies the requested cross-language decimal, text,
map and missing/null semantics without reflection, arbitrary JSON
canonicalization or a rules engine. Operation-specific normalizers still own
business defaults and field meaning. The existing DI provider, RM-01 authority,
RM-02 participant context and ordinary MSTest source remain the integration
boundaries. There is no new provider, scheduler, lifecycle framework, SQL engine,
application sample, runner or test harness in this slice. The runtime service
and real durability proof remain explicitly later owned work.

Early read-only review used six active minutes. Correction/final source and
contract review plus this record used approximately four further active minutes,
charged to WORK-001 review rather than WORK-005 authorship. No Core/test source,
Git/CIS task metadata, native process, database or credential was changed or
accessed by this reviewer. Root's in-progress formatting/build/test commands are
not represented here as passing evidence.

## Actual foundation evidence alignment

Root completed the pinned affected build and scoped style checks. Independent
read-only alignment confirmed both actual Windows and Ubuntu receipts have
28 executed/passed cases, zero failed or skipped, exactly the Canonical,
Contract and Registration Operations test classes, and the recorded TRX hashes:

- Windows: `5c7ffdd018bde458de232a02d6296a68a896e5dddbe320fb43f298abaca86048`.
- Ubuntu: `39482a3d48154bb444e85d4dc29d8880b4eefda336353092aec83c732bb41ede`.

Current source-project and Unit-output Core copies match the aggregate receipt:
`6bcf070211acae8ee20299a5de605d8b78e0f76df50fb00d50f110538b8a7d9d`.
The current Unit assembly, all fourteen recorded C# source files and shared-vector
file also match their recorded hashes. Runtime receipt pins both shared
frameworks to10.0.12 with roll-forward disabled under SDK10.0.401.
The aggregate evidence is retained at
`.artifacts/operations/CIS-0018/WORK-001/foundation-receipt.json`.

The first affected build exposed a nullable test-assertion diagnostic, corrected
with an explicit nonnull assertion. The first Windows run also exposed a real
nullable ReadOnlyMemory getter defect: the conditional's absent byte-array null
was converted implicitly into present empty memory. Root corrected the getter
with an explicit nullable null; the existing encoded-result/rejection regression
now passes in both current runs. The initial143-case run, its115 incidental
legacy passes and its27-new-pass/one-new-failure result remain historical failed
invocation evidence. Only the corrected exact namespace filter supplies the
current28-case foundation scope. These defects/failures are preserved, not
relabelled as passing or removed from accounting.

This evidence alignment used approximately two further active read-only minutes
and no native test/build invocation. It establishes only the current foundation
checkpoint; runtime coordinator, real PostgreSQL, maintenance, concrete telemetry
and public-package qualification remain later work.
