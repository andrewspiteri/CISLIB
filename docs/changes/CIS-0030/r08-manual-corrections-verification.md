---
title: "R08 manual-review corrections — 26 November 2026"
type: verification-record
status: draft
change_id: CIS-0030
cis:
  stable_id: cislib:change:cis-0030:r08-manual-corrections-verification
---

# R08 manual-review corrections — 26 November 2026

The requested repairs retain the approved desktop direction. Application details
contain table overflow, place a supplied description below the title and return
to the exact application Instances route after a newly confirmed known metadata
commit. Back uses the same route. Conflict, unknown original, detached callback,
changed target and newer draft cases retain their independent recovery rules.

Configuration drafts separate local editing from permission to submit a new
effect. A new override copies the exact authorized default-assigned Shared
publication once, without overwriting a retained or dirty draft. The optional
Modified timestamp is the selected assigned Application publication's creation
time, or the selected Shared publication's time if Application is absent. It is
withheld without independent source metadata authority. It is never inferred
from latest history, another cohort or assignment time.

The editor calls an immutable one-document publication an Application JSON
version. A release selects a coherent Shared + Application pair; explicit
assignment remains separate. New labels do not combine native effects or keys.

The test-only manual issuer now caps newly redeemed credentials to the remaining
fixed review lease (at most one hour). Automatic test tokens remain 600 seconds.
Production continues to cap its session at one hour and at the delegated access
token's expiry minus 30 seconds; no refresh token is retained. Actual sanitized
stored deadlines establish that cap, but do not establish the exact cause of the
user's reported two-minute logout. A separate readonly identity owns the single
130-second continuity observation, with immediate rejection custody and joined
timer/request cleanup. Browser custody closes before graceful host shutdown.

## Focused native observations

All results use the pinned SDK/Node and existing native fixtures. Prior failed
observations and their costs remain retained.

| Phase | Observed result |
| --- | --- |
| `rm09c-r08-corrections-integration-build` | Release build, zero warnings/errors |
| `rm09c-r08-corrections-sdk-build` | TypeScript project build passed |
| `rm09c-r08-corrections-unit` | 119 passed, zero failed/skipped |
| `rm09c-r08-corrections-contracts` | 107 passed, zero failed/skipped |
| `rm09c-r08-corrections-provider` | 10 real-provider tests passed, zero failed/skipped |
| `rm09c-r08-provider-report-guard` | TRX guard verified all ten service tests |
| `rm09c-r08-corrections-sdk-tests` | 136 actual tests passed across five selected existing files; an old unmatched Administration selector was not an executed file |
| `rm09c-r08-corrections-current-pure` | 28 focused portal tests passed |
| `rm09c-r08-corrections-portal-build` | Production Next build and strict TypeScript check passed |
| `rm09c-r08-manual-data-format`, `rm09c-r08-manual-data-format-verify` | Scoped ordinary whitespace formatting and verification passed |
| `rm09c-r08-manual-data-integration-build` | Manual-only data/wiring Release build, zero warnings/errors |
| `rm09c-r08-manual-profile-pure` | Seven finite-lease, chooser, cancellation and failure-ownership tests passed |
| `rm09c-manual-repairs-20261126-190331-run` | One native seeded manual fixture passed; readonly continuity observed HTTP 200 after 131,225 ms, then requested stop closed browser, host and fixture custody successfully |
| `rm09c-r08-manual-profile-native-report-guard` | TRX guard verified that one native service test, zero skips |
| `rm09c-r08-signout-protected-state-tests` | 30 actual session/protected-state/finite-manual-profile tests passed, zero failed/skipped |
| `rm09c-r08-signout-portal-build` | Corrected production build and strict TypeScript check passed |
| `rm09c-r08-user-repairs-seeded-browser` | All 12 actual browser checks passed against real native data, including resize, metadata Back/commit return, sign-out form/revocation, separate-user isolation, exact Shared copy/date, editable retained-original draft and unchanged assignment |
| `rm09c-r08-user-repairs-api-close-browser` | The same 12 checks passed again after correcting consumer close order |
| `rm09c-api-close-20261126-192002-run` | One native fixture passed (TRX elapsed 98.610 seconds), zero failures/skips; browser, API contexts, host, fixture and assembly cleanup joined |
| `rm09c-r08-api-close-native-report-guard` | TRX guard verified the passed native fixture with zero skips |

The first `rm09c-r08-user-repairs-native-first` browser attempt reached a real
metadata commit and navigation, then failed because the observer tried to read
the old document's response body. The test-only correction captures that one
actual PUT before forwarding its unchanged response, retaining all strict
business, single-write, original-key, return and cleanup assertions. Independent
review found no required issue in the correction.

The second and third repair attempts failed with the previously observed Windows
Node exit `3221226505` (`0xC0000409`), before the new Configuration assertions.
Process/streams/IPC and fixture volumes drained, but graceful host stop was false.
The numeric code alone does not establish its local cause. These are failed
attempts, not passing browser acceptance. No runtime pin/flag change or broad
qualification campaign was performed.

The prior 50061 manual review ended by its owned timeout during shutdown; its
runner and cleanup records remain unchanged. The new manual-only dataset uses
native assigned publications/releases/maps and registration/observation/close
APIs; see [review data](../../modules/management/portal-manual-review-data.md).
The initial browser smoke inspected the two named applications, regional versions,
Configuration metadata and reported job, then failed waiting for the native
sign-out form. Source review identified a protected-state/navigation race that
requires a product correction; this smoke is retained as failed. A subsequent
owned qualification lease is stopped before rebuilding that affected host.
Final manual readiness and eventual cleanup are recorded separately.
WORK-186 remains active while its finite lease is live;
The later passed browser/native qualification establishes the selected
WORK-187/188 behavior; their closure is limited to these corrections. This is not
whole-portal, Scheduler or release qualification.

The sign-out repair captures the validated same-origin destination before local
protected state clears and prevents the changed anchor's default activation.
The maintained Auth.js form and CSRF-protected POST still perform native session
revocation. The passed browser check observes that form, then a protected BFF
401 with neither context nor value, followed by real reauthentication.

The 12-check browser success belongs to
`rm09c-review-signout-20261126-191403`; its parent native test subsequently hung
at graceful host stop despite closed visible/headless browsers. The controller
verified the exact owned server's ancestry/PID/creation date, retained a
restoration manifest, terminated only that owned server, then observed actual
native joins, disposed fixture owners, removed volumes and an exited process
tree. The native test remains failed; its original runner record is unchanged.

Source review found API contexts were still disposed after awaiting host exit.
The test-only ordering correction now joins every consumer API-context disposal
before disconnect, after all consumer assertions and the readonly probe join.
Confirmed closes are idempotent; failures retain their actual errors and a
finally fallback. No production server, runtime pin or timeout changed. This
corrects an inverse ownership order; it does not retrospectively establish the
old hang's exact cause. The fresh API-close qualification passed the same 12 UI
checks and then completed actual graceful stop with hostExited/hostNativeJoined,
browserClosed and the original successful runner cleanup record. Its deliberate
stop cancelled the readonly continuity timer after 59,325 ms; that cancellation
is not another 130-second pass. The earlier genuine 131,225 ms observation stays
separate.

The current source manifest has 48 bounded candidate files at
`.cis/local/testing/rm09-completion/r08-corrections-current-candidate.json`,
SHA-256 `6e557db4396139e5725d70bbed9fcb0176dc8acee3cd701fb028ccdf46611c4e`.
Relevant independent reviews cover timestamp authorization, local draft/Shared
copy, metadata callback/navigation, the one-response observer, native parent
effect assertions, realistic native data, sign-out navigation, the combined
manual smoke and API-context close order. Historical manifests/reviews are not
rewritten as current runs. The user's untracked CountryData launch settings
remain byte-identical to the protected intake hash.

## Clean user review handoff

The fresh `rm09c-manual-final-20261126-192324` fixture is ready at
`https://127.0.0.1:60945/applications`, expiring
`2026-11-26T20:24:10.828Z` (21:24 Malta). Entry and the actual `/healthz`
route both returned 200. Its separate readonly continuity identity observed
HTTP 200 after 131,615 ms without rotating the visible user's identity. The
fixture opened its own visible Edge context. No smoke authoring mutations ran
against this fresh dataset.

The retained current/compatibility pointers identify CIS-0030/WORK-186, its
finite 3,600-second lease and 4,200,000-ms admission envelope. Actual final wall
time and cleanup are pending until requested stop or expiry; they are not
pre-recorded as success. WORK-186 remains InProgress for that ownership. Existing
launcher accounting records completion and actual native costs on return.

CIS accepted WORK-187 and WORK-188 as Complete, each with valid=true and zero
blockers, limited to the selected corrections and evidence above. Their native
transition/status records remain in the existing intake directory. Broader
rollout/adoption and the Windows Node qualification failures remain separate;
no push, merge or release occurred.
