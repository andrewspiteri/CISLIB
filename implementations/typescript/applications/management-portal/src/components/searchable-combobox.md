# SearchableCombobox component API

`SearchableCombobox` is a controlled choice with a private local search query. It
uses the existing React dependency and accepts already authorized, public option
metadata. The component does not issue requests, infer authority or publish a
selection while the operator types.

```tsx
<SearchableCombobox
  label="Trigger"
  options={choices}
  selectedKey={selectedKey}
  pinnedOption={selectedChoice}
  onSelectionChange={chooseOrClear}
  scopeKey={exactConsumerAndProtectedContext}
  disabled={writePending}
  stale={readIsStale}
  denied={permissionLost}
  loading={pageLoading}
  hasMore={nextCursor !== undefined}
  onLoadMore={loadNextPage}
/>
```

An option contains `key`, `label`, optional `description`, and optional `disabled`.
The key is an opaque native identity: use the complete publisher/Trigger tuple or
exact registered definition key. Labels can collide. Search matches label and
description text without changing keys. Disabled options remain visible but
cannot be committed by pointer or keyboard.

`selectedKey` is the current controlled selection. `pinnedOption` is admitted only
when its key exactly matches that selection; an actual loaded option with the
same key takes precedence. Typing, moving the active option, closing the popup or
changing page never calls `onSelectionChange`. Choosing an eligible option calls
it with the exact key. The separate **Clear** button calls it with `undefined`.
The caller owns any draft guard, preview invalidation and actual domain mutation.
Pass `clearable={false}` when the caller intentionally supplies no clear action.

Arrow keys open the list and move through enabled matches. Enter opens a closed
list or commits the active current match. Page Down loads the next available page
while focus stays in the input and the private query remains intact. Escape closes an open popup, discards
its private query and preserves selection. Tab closes without committing. The
input exposes `combobox`, `aria-expanded`, `aria-controls` and the active option;
the popup exposes `listbox` and options with selected/disabled state. Labels and
control IDs remain independent of loaded option text.

`scopeKey` must include the actual owner/target and protected session context.
Changing it masks and clears the previous query, popup and active option during
render and cleanup. `disabled`, `stale` and `denied` also clear that private
interaction state. Denial additionally masks option labels and the selected
label. These transitions never clear or reinterpret a caller's controlled native
selection. Supply only current-scope authorized option and pinned metadata.

The query is limited to 128 code units. `maximumChoices` defaults to 500 and can
be reduced to any positive integer through 500. At most that many supplied
entries are examined; duplicate keys collapse. A matching off-page pin remains
within the same count limit. If choices would be excluded, the model marks the
list as truncated and the UI states that search covers only loaded choices.

`hasMore` and `onLoadMore` expose an explicit **Load more choices** action. The
callback owns its request, cursor, failure handling and bounded page accumulation.
The component preserves the local query during loading, prevents duplicate load
actions while `loading`, and stops loading at its choice limit. It never scans
application pages or represents a local miss as a search of all native records.
`placeholder` and `emptyMessage` can customize the two corresponding labels.

Styles use only the `searchable-combobox` class prefix. The caller's stylesheet
positions `.searchable-combobox-popup`, bounds and scrolls
`.searchable-combobox-list`, highlights `[data-active="true"]`, and distinguishes
`[aria-disabled="true"]` from an eligible option. The popup stays inside its
component; no additional portal, package or global private-query store is used.

`tests/searchable-combobox.test.mjs` covers exact publisher collisions, filtering,
keyboard choice admission, stale/disabled observations, pins, local limits and
private-context reset through the same model helpers used by the component.
Rendered keyboard/focus and visual checks belong to the existing browser fixture.
