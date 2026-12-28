# Scheduler Job input controls

`SchedulerJobInputs` edits the existing `SchedulerEditorDraft`. Its props are
`value`, `change`, `inputShape`, `disabled`, optional `advancedMappings`, optional
`advancedExecution` and optional `onPendingChanged(pending)`.

Pass the selected Job's actual authorized `inputShape`. Key the component by the
exact Job and source pair so unapplied numeric text cannot migrate between
selections. Keep it mounted across ordinary revalidation and tab switches.
The parent retains session, read-currentness, registered draft ownership and
native Preview/Save/Activate authority. Include pending arguments in its dirty,
navigation and Preview/Save/selection gates. Do not use that same pending flag
for `disabled`, because the user must still be able to apply or correct the text.

Required scalar arguments have ordinary controls. Existing event mappings,
transformations, duplicate/overlapping mappings, unsupported tokens, optional
arguments and collections stay in the supplied Advanced mapping editor. No
mapping is replaced merely by viewing a friendly field. Unchanged strings retain
their original JSON escapes and untouched numeric tokens retain their digits.
Omission and explicit null remain distinct. Numeric edits apply only after a
valid declared scalar token is supplied; native preview remains authoritative.

Work target is the existing explicit constant or event-field mapping. No target
or default is inferred from the selected Job. Persistent settings, including an
owner-declared execution timeout, remain in the existing Configuration component.

The retry toggle calls `normalizeSchedulerRetry`: Off has one total attempt;
enabling from Off uses three total attempts and the bounded 5–60-second profile.
An already enabled compatible policy retains its declared limit and timing.
Retry eligibility and recovery of unknown completion remain native decisions.
