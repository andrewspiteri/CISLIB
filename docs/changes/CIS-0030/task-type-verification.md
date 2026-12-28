# Scheduled Task type/search focused verification

1 December 2026. The approved type/search correction passes the focused checks on the working candidate following main merge `6cd0215c`. The fresh manual review session is a separate, bounded live owner; its actual cleanup is not yet a completed result.

| Check | Actual result |
| --- | --- |
| Search, typed Job inputs, editor and preview models | 34 passed, zero failed/skipped on the corrected run |
| TypeScript packages and portal types | Both exit 0 |
| Production portal build | Exit 0, pinned Node 24.16.0 and Next 16.4.6 |
| C# integration Release build | Exit 0, zero warnings/errors |
| Changed C# whitespace format and verification | Both exit 0 |
| Whole Task editing, settings and original-key recovery browser journey | Passed |
| Scoped run/event history browser journey | Passed |
| Weekly calendar, shared publisher, native adoption and Task activation browser journey | Passed on the final focused rerun |
| PostgreSQL original business/outgoing commit and result recovery | One passed, zero failed/skipped |

The original browser batch passed the editor and history cases but failed the calendar case. Its subsequent focused reruns retained four calendar failures before the final pass: source revision was requested while the other tab still held a local Configuration draft; an assertion looked for a label in collapsed diagnostics; and two fingerprint comparisons ran before asynchronous settings hydration, initially and after clear/reselection. The helper now finishes both settings owners before requesting fresh source authority, checks the visible selected trigger, and waits for the real settings field before comparing values. No production authorization or freshness gate was relaxed. The original model failure was also retained: an invalid-JSON assertion was corrected to admit the existing wire error type.

The passing calendar case retains actual native checks for local/no-write type selection and previews, keyboard/filter/clear behavior, bounded choices, denied/unavailable reads, explicit publisher-owned schedule creation, preserved Job arguments, Weekly Malta occurrences, real Configuration publication/deployment/adoption, source revision, uncertain Task Save recovery, separate activation and a foreign-publisher Task. Controlled browser responses test browser state; they do not supply backend authority. Existing PostgreSQL and RabbitMQ fixtures preserve durability, TLS and joined cleanup.

[Machine-readable evidence](task-type-verification.json) records exact TRX hashes, distinct case outcomes, source hashes and settled native costs. Retained phases are under `C:/miscwork/portfolio/cislib/.artifacts/management-portal/CIS-0030/WORK-214/`; browser screenshots and safe reports remain in the existing isolated fixture directories. The two unchanged passing browser cases were reused from the original batch; only the failing calendar case was rerun. Production UI source was unchanged during these browser-helper corrections.

[CIS reconciliation](task-type-cis-reconciliation.md) records the current foundation, exact approved cleanup and supported allocation. WORK-214 remains InProgress while the manual session owns resources. Its six-minute lease and thirteen-minute temporary hold fit the observed remainder of the same four-hour allocation; actual session cost is charged on return. Earlier costs, failures, attempts, restoration reserves and the physical 6 GiB ceiling are retained. The final manual result and drainage must be inspected before closing that owner.

These are focused Windows/native results, not full-suite, cross-platform or release qualification. No push or branch-to-main merge was performed.

The later explicit one-hour review request supersedes the short-session duration above. That earlier session passed and its fixture-owner cleanup settled. The fresh one-hour instance is ready under the supported213combined/211consumer-hour grant; fifteen verified unused minutes were redistributed from completed WORK-203 without reopening it. Same attempt/storage/restoration limits and all historical costs remain. See task-type-one-hour-review-authority.json and the current manualReview in task-type-verification.json. The existing fixture supports3600seconds; only the ignored launcher cap changed. No product rebuild, new package or harness was needed. Actual one-hour session cost and joined cleanup remain pending.
