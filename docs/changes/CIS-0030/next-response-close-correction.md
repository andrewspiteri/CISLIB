---
title: "Pinned Next response-close correction"
type: document
status: draft
change_id: CIS-0030
cis:
  stable_id: cislib:change:cis-0030:next-response-close-correction
---

# Pinned Next response-close correction

The Configuration matrix exposed the remaining shutdown blocker after the first
three-case qualification passed. A retained portal GET had zero active BFF work,
status200 and headers sent, but its native response was closed without `finish`.
Next16.4.6's `createWriterFromResponse.close()` awaited a promise resolved only
by `finish`. Its abort path could therefore wait for an in-flight close that
could never finish. The actual handler remained owned and the parent test failed
at its existing180-second deadline. Those failed runs remain retained.

The correction resolves that private transport await on the actual response
`close` event as well as `finish`. The existing response AbortController still
distinguishes premature close from successful finish. Actual producer
`waitUntilForEnd` work remains awaited. No synthetic event, forced successful exit
or dropped handler/native callback is used.

This changes one installed file for the existing pinned dependency, prepared by
the ordinary portal build. Preparation admits only Next16.4.6 and the exact
original SHA-256
`bedc0f8cafeb73b6e48dcfd509ca21b42b9b2a5234aa7925a2283185ae486d07`;
the corrected source must have SHA-256
`a41ad25a8622cf75beec29c1f62a265aad76da33c12f23d9f049d7db6b1d28b2`.
An already corrected file is idempotent. Unknown versions/bytes fail closed.
Preparation writes a newly owned temporary file and atomically replaces only
this exact dependency file; normal startup verifies the corrected digest without
writing deployment files. Dependency upgrade/removal of the correction requires
explicit source review. Package versions and lockfiles remain unchanged.

This is a necessary refinement of the earlier application-only shutdown plan.
The pre-handoff bodyless-cancellation guard remains useful, but cannot settle a
framework pipe already running after handoff. The change is bounded to this
response lifetime defect, its actual HTTP regression, build/startup verification,
the affected Configuration journeys and documentation.

`next-response-drain.test.mjs` runs against the installed framework and a real
loopback HTTP server. Its normal control checks exact response bytes and actual
`finish`. Its failing-path control destroys the real response inside its public
`end()` call, joins every actual client/socket/server close, then awaits Next's
real pipe promise. The uncorrected source must fail with the promise pending;
the corrected source must settle while `finish` remains false. This directly
tests the cycle without pretending that an aborted response finished.

`rm09c-next-response-drain-red` reproduced the actual native-close facts and
required recorded failure restoration of its still-pending test worker. The
bounded regression then reported1 passed /1 cancelled /exit1 after5 seconds on
the original source. `rm09c-configuration-final-pure` passed131/131, including
that same bounded HTTP test on the corrected source: native closure joined,
`finish=false`, actual pipe settled in8.5812ms. The ordinary finished control
also passed with exact bytes. Both deadlines and failures remain retained.

`rm09c-next-response-drain-final-build` passed production compilation,
TypeScript and route generation. The rebuilt candidate's five Configuration
journeys have complete passing native executions, with independent SQL,
Operations, Audit and actual cleanup. See
[the testing results](configuration-testing.md) for exact reports and the
separate Windows process limitation. Earlier checkpoints remain separate.

## PR #23 service CI continuation — 2026-11-28

The earlier single-file correction and results above remain historical evidence.
[PR #23's retained service run](https://github.com/andrewspiteri/CISLIB/actions/runs/46185994481)
exposed another genuine handler join: the inspection journey completed its
browser and API assertions in about nine seconds, then shutdown reached zero
connections and zero runtime requests while one closed, aborted GET still
awaited its Next handler. The unchanged 180-second child deadline failed.
The independent service lane passed all 366 cases.

Pinned Next's static-file wrapper awaited only response `finish`. A new native
regression reproduced the pending promise after the real response, file stream,
client and server had all closed. The wrapper now waits for the post-stat
stream/no-stream decision and actual file-stream close, including a stream
created after an early disconnect. HEAD, conditional 304 and original errors
remain distinct. The existing pipe correction also covers Next's production
AppPage/AppRoute bundles and ESM copy; producer `waitUntilForEnd` and the original
abort outcome remain owned.

The same version/digest guard now checks six exact dependency copies. It validates
all candidate and corrected bytes before replacing any file. Preparation remains
idempotent and startup remains read-only. The five new static-file cases plus the
two existing response-pipe cases pass with pinned Node 24.16.0: seven passed,
zero failed, cancelled or skipped. Qualification also checked unknown-byte
rejection before any write and unchanged files on repeated preparation and
startup verification. CI runs this focused native file after the production
Portal build, alongside both required service selections.

This continuation uses ordinary PR verification. Completed CIS results,
authorizations, attempts and settled accounting remain unchanged.

The [subsequent full native run](https://github.com/andrewspiteri/CISLIB/actions/runs/46188972986)
confirmed the repaired inspection passed in 12.36 seconds, with zero remaining
handlers/connections/requests and actual host exit and stream joins. That Node
lane still failed one different instance-status case while decoding a response
observed at headers. Its fixture now observes Playwright's actual
`requestfinished` event before requiring a nonnull response, HTTP 200 and the
ready JSON body. Exact URL/method, the fifteen-second wait, all page/context/UI
assertions and failure checks remain unchanged. There is no retry or success
status filter; a completed error response still fails. The original generic
body-read error does not establish its precise cause.
