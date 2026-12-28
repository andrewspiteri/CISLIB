# New Scheduled Task: searchable type-first selection

Status: **Approved for implementation**. Andrew explicitly approved these exact previews and the four-hour shared continuation using six reassigned attempts on 29 November; [the decision record](task-type-user-approval.json) binds the unchanged renderer and three frames. These synthetic previews establish design approval; implementation and passing application evidence remain separate. Earlier approved screenshots remain unchanged.

| Preview | Purpose |
| --- | --- |
| [Trigger tab](assets/task-type-trigger-preview.png) | Task name, enabled, searchable Trigger type and Job. Schedule trigger opens contextual calendar settings. Daily, Weekly and completion-based Fixed delay remain accessible. A new schedule is the default path; existing shared schedule reuse is secondary. |
| [Search open](assets/task-type-search-preview.png) | Type directly in the selector, with matching type and publisher labels. No separate application-search textbox. The same combobox behavior applies to Job and time-zone choices. |
| [Job tab](assets/task-type-job-preview.png) | Required work target and typed Job arguments remain visible with readable labels. Execution timeout remains persistent Job Configuration. Lower-level event-field mapping, locking options and retry policy sit under collapsed Advanced execution. |

The selected application remains Country Services. Its Job picker cannot silently select a different application's executable Job. Trigger providers/events may come from other authorized publishers; names and publisher identity participate in discovery/filtering. Editing a search string does not silently commit another selected identity. Keyboard, clear, no-match, paging, stale/session-loss and permission-denied behavior require implementation verification.

## Meaning and contract boundaries

- **Resource mapping** supplies the business target/partition used in shared execution eligibility and exclusivity. `country-cache` is the explicit maintained example's resource, not an inferred generic default. Required targets stay visible as **Work target** on the Job tab. Do not invent a value for an unknown Job.
- **Input mappings** supply per-run Job arguments from constants or compatible event fields. The preview's Reason is the actual CountryData Job's required string argument. Typed friendly controls may replace raw JSON pointers without changing invocation/persistent-setting separation.
- **Automatic business retry** is off when omitted: one total business attempt. A selected automatic policy permits up to three total attempts only under existing safe failure rules. Unknown completion still requires original-result recovery. The current checkbox incorrectly preserves incompatible attempt counts when toggled; implementation must normalize None/Automatic and test both directions.

The UI chooses a provider/type first; the native saved Task must still retain an actual publisher-owned Trigger reference. Selection and preview do not publish Configuration, create a source, activate a Task or start work. Creating/reusing a schedule must preserve the existing explicit Configuration/source-write operations, native adoption, independent Task Save/Activate and original-key recovery. Do not silently create a provider copy in the consuming application or grant publisher writes from read access. Event-only providers use their existing published source contract. Any additional visible action/state beyond this approved layout needs its own screenshot checkpoint.

Renderer: [render-task-type-search-preview.mjs](assets/render-task-type-search-preview.mjs). The [manifest](assets/task-type-preview-manifest.json) binds exact renderer/font/frame bytes. The renderer uses the existing checksum-verified Inter font and pinned Node 24.16.0 / Sharp 0.35.5 / libvips 8.18.7; no dependency is added. Root inspected all three 1600×1000 outputs; independent review required retaining Fixed delay, which is included in the final pack.

## Bounded implementation proposal

Propose one coherent new owner, WORK-214, for searchable type-first Task editing, necessary thin typed discovery support, exact source creation/reuse, the retry-toggle correction, meaningful unit/native/browser tests, documentation, formatting and review. Preserve existing contracts, truthful bounded filtering, publisher ownership, Job/application eligibility, private drafts, the sixteen-owner ceiling and sequential runtime startup. Do not add a framework, test harness, package, pin, deployment, push or merge.

Request **four additional shared active hours**, including implementation, all agents, tests, docs, review and restoration, raising the combined allocation from 208 to 212 hours. Redistribute **six unused existing logical attempts** without increasing the 200 combined ceiling. Keep the physical 6 GiB ceiling, contained 2 GiB Docker allowance, 64 MiB reserve and existing restoration totals unchanged. The current design intake/render/review is already counted as twelve shared source minutes under remaining WORK-210/211 capacity plus actual render/metadata costs; do not charge it again. No proposed extension or new execution owner is applied before approval.

The repository's AGENTS.md requires a legitimate owner with remaining finite time/storage allocation for native execution. Current correction owners have only a small remainder after this preview, insufficient for implementation and affected checks. This is why the screenshot decision also needs the concrete bounded continuation above. No earlier approval is treated as approving these new pixels or increasing a limit.
