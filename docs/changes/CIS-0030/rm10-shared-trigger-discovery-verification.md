# Shared trigger discovery verification

This continuation implements Andrew's 29 November clarification: any application may publish a Trigger that an authorized Task in another application consumes. Management's Calendar uses the same discovery path as ordinary application providers. It follows the [bounded continuation plan](rm10-shared-trigger-discovery-plan.md), preserving the accepted Task editor and publisher-owned configuration.

## Delivered boundary

The additive `available-triggers` and `available-trigger-providers` reads use a consumer application context and its actual environment. They retain each publisher's application ID, exact source/provider identity, current resource permissions, bounded whole pages and signed continuation. Publisher application-list visibility is unnecessary. Owner-scoped APIs retain their original behavior and older optional adapters report unsupported.

The Task's ordinary Trigger selector consumes these pages directly. Same Trigger UUIDs from different publishers remain distinct. Creating a source uses the provider's actual publisher, with separate write/configuration authority. Unknown kinds remain visible only as inert metadata; switching publishers cannot discard a selected configuration without acknowledging the draft. No provider copies, new dependencies, startup sequence or event-delivery framework were added.

The browser fixture uses a genuine Management-owned Calendar and an ordinary Billing publisher. The latter has a real published Configuration, release, assignment and signed workload adoption. Its event payload maps to a Country Services Job; publisher identity and consumer execution identity remain separate. The fixture admits actual pending runs and does not invent a business worker.

## Focused Windows observations

Receipts below are relative to the authority checkout's ignored `.artifacts/management-portal/CIS-0030/WORK-210/`.

| Check | Observation | Receipt |
| --- | --- | --- |
| Portable TypeScript SDK build | Passed | `rm10-shared-discovery-sdk-build-v1` |
| TypeScript Scheduler clients/wire | 217 passed, zero failed/skipped | `rm10-shared-discovery-ts-portal-v2/native.log` |
| Portal editor/preview models | 17 passed, zero failed/skipped | Same receipt |
| Browser-import compiler check and production portal build | Passed | Same receipt |
| Changed C# whitespace format and verification | Passed | `rm10-shared-discovery-csharp-build-v1` |
| Integration and Unit project builds | Passed, zero warnings/errors | Same receipt |
| Locked Architecture restore/build | Passed, zero warnings/errors | `rm10-shared-discovery-csharp-checks-v1` |
| C# Scheduler client/wire tests | 268 passed, zero failed/skipped | `rm10-shared-discovery-csharp-checks-v1/results/scheduler-unit.trx` |
| Management contract checks | 309 passed, zero failed/skipped | `rm10-shared-discovery-native-v2/results/management-contract.trx` |
| Native source sharing, authorization, paging and original results | Nine distinct cases passed, zero skipped | Eight retained passes in `rm10-shared-discovery-native-v1/results/shared-discovery-native.trx`; corrected boundary pass in `rm10-shared-discovery-native-v2/results/shared-provider-pages.trx` |
| History browser | Passed, zero skipped | `rm10-shared-discovery-native-v2/results/shared-discovery-browser.trx` |
| Current Calendar and Task editor browsers | Two passed, zero failed/skipped | `rm10-shared-discovery-final-browser/results/shared-discovery-browser.trx` |
| Final portal models and production build after source-freshness correction | 17 passed, zero failed/skipped; build passed | `rm10-shared-discovery-final-ui/native.log` |

The first TypeScript cleanup assertion incorrectly expected timeout to replace an already decoded response. The existing native TypeScript contract preserves that response while joining cleanup; the corrected test observes the actual deadline signal and pending disposal. C# retains its distinct native result semantics. No common-client runtime behavior was changed.

The initial Architecture build lacked its existing assets file; ordinary locked restore resolved it. Its first contract selection passed 308 cases and found a missing existing exact-inventory 501 OpenAPI example. That declaration now uses the actual `management.inventory.exact.unsupported` code. The initial provider-page fixture supplied 256 three-byte characters where the accepted scope limit is 256 UTF-8 bytes; the corrected boundary uses 85 such characters plus one ASCII byte. The first Calendar/editor browser attempts encountered strict locator ambiguity between the new Trigger control label and the existing Trigger tab panel; the helpers now select the actual combobox. Original failures and costs remain retained.

Further browser diagnostics identified the precise `trigger_configuration_changed` preview: selecting current source settings during a reread could retain the older Task reference. The control and handler now require a current read. The browser waits for the committed/current-revision observation and checks the actual preview request's exact selection. The new foreign Task helper also waits for each known committed native Save/Activate response before reading its result; an immediate pre-commit 404 was not a discovery permission failure. Fixed diagnostics retain bounded statuses/issue codes without payloads or credentials. One combined invocation built the final portal successfully, then used an incorrect relative C# working directory; no browser test launched from that command. The corrected native invocation passed both cases.

The final Calendar case proves both actual UI selection and native event admission: duplicate Trigger UUIDs from two publishers remain distinct, Billing's real settings stay publisher-owned, Country Services uses the actual adopted 45-second Job release, and the emitted `Reason` reaches the captured input. Native history retains publisher B and executor A separately. Replaying the event produces the same single pending run; publisher receipts disclose no consumer Run IDs. A pending run does not claim business worker execution. The separate unchanged History browser pass is retained; it was not rerun merely to increase a count.

## Review instance and limits

The prior manual instance was stopped after Andrew confirmed its JSON was saved/copied. The native runner returned, its known readonly-scope assertion failure remained recorded, and the exact live reservation settled before shared builds. Its observer source now checks its own restricted application grant.

A fresh review has been launched under WORK-211's third existing logical attempt, using a 14-minute lease, 19-minute test timeout and 24-minute temporary native hold. Its public readiness/expiry and actual lifecycle are recorded in `.cis/local/scheduler-intake/manual-review-live-receipt.json` and the exact control folder's `status.json`/`runner-complete.json`. Readiness and a live session do not establish a final native test pass; cleanup and actual wall-time settlement occur after stop/expiry.

The new fixture reached ready at `https://127.0.0.1:56989/applications`, with a visible Edge window and expiry **29 November 2026, 11:58:02 Malta time**. Its public health endpoint returned 200 and the Management operator provider was available. The hidden readonly session probe passed its real native read after 130 seconds. No generated credential or private JSON was read or exported for these checks. The fixture includes the existing Country/Billing Configuration, Scheduler history and Rule Engine data plus the Management Calendar and separately published catalogue source.

Source and native work share the unchanged allocation, attempts, physical ceiling and restoration reserves. All agents' effort is counted together. This is focused Windows development evidence; Linux, external deployment and full release qualification remain separate. The existing derived-graph lifecycle hold is recorded in [CIS closeout](rm10-focused-cis-closeout.md); no status or approval was fabricated. These local corrections have not been pushed or merged.
