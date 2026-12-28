import assert from "node:assert/strict";
import test from "node:test";
import { boundSearchableComboboxQuery, createSearchableComboboxState, currentSearchableComboboxState,
  maximumSearchableComboboxChoices, maximumSearchableComboboxQueryLength, moveSearchableComboboxActive,
  searchableComboboxModel, selectableSearchableComboboxOption } from "../src/searchable-combobox-model.ts";

const triggerId = "33333333-3333-4333-8333-333333333333";
const publisherA = JSON.stringify(["11111111-1111-4111-8111-111111111111", triggerId]);
const publisherB = JSON.stringify(["22222222-2222-4222-8222-222222222222", triggerId]);
const calendarKey = JSON.stringify(["Management", "triggerProvider", "management.scheduler", "calendar", "2"]);
const first = { key: publisherA, label: "Invoice published", description: "managed-a · Billing" };
const second = { key: publisherB, label: "Catalogue published", description: "managed-b · Catalogue" };
const calendar = { key: calendarKey, label: "Management calendar", description: "Daily, Weekly and FixedDelay" };

test("search filters labels and publisher descriptions while retaining exact selected identities", () => {
  const options = [first, second, calendar];
  const model = searchableComboboxModel({ options, selectedKey: publisherA, query: " PUBLISHED managed-B " });
  assert.deepEqual(model.matches, [second]);
  assert.equal(model.selected, first);
  assert.equal(model.selected.key, publisherA);
  assert.notEqual(first.key, second.key);
  assert.deepEqual(options, [first, second, calendar]);
  assert.equal(selectableSearchableComboboxOption(model, publisherA), undefined,
    "An active choice from an older query cannot be committed after the query excludes it.");
  assert.equal(selectableSearchableComboboxOption(model, publisherB), second);
  assert.deepEqual(searchableComboboxModel({ options, query: triggerId }).matches, [],
    "Opaque native identities are never substituted for visible search text.");
});

test("query matching normalizes visible text without normalizing or rewriting opaque keys", () => {
  const option = { key: " Exact/Owner~Key ", label: "Ｍanagement calendar", description: "Europe/Malta" };
  const model = searchableComboboxModel({ options: [option], selectedKey: option.key, query: "management MALTA" });
  assert.equal(model.matches[0], option);
  assert.equal(model.selected.key, " Exact/Owner~Key ");
  assert.equal(searchableComboboxModel({ options: [option], selectedKey: option.key.trim() }).selected, undefined);
});

test("arrow navigation skips disabled observations and commits only a current eligible match", () => {
  const unknown = { key: "future", label: "Future provider", disabled: true };
  const model = searchableComboboxModel({ options: [first, unknown, second] });
  let active = moveSearchableComboboxActive(model.matches, undefined, "next");
  assert.equal(active, publisherA);
  active = moveSearchableComboboxActive(model.matches, active, "next");
  assert.equal(active, publisherB);
  assert.equal(selectableSearchableComboboxOption(model, active), second);
  assert.equal(moveSearchableComboboxActive(model.matches, active, "next"), publisherA);
  assert.equal(moveSearchableComboboxActive(model.matches, publisherA, "previous"), publisherB);
  assert.equal(moveSearchableComboboxActive(model.matches, undefined, "previous"), publisherB);
  assert.equal(selectableSearchableComboboxOption(model, unknown.key), undefined);
  assert.equal(model.options[1], unknown, "Unsupported choices remain visible as inert observations.");
  const allDisabled = searchableComboboxModel({ options: [unknown] });
  assert.equal(moveSearchableComboboxActive(allDisabled.matches, undefined, "next"), undefined);
  assert.equal(selectableSearchableComboboxOption(allDisabled, "future"), undefined);
});

test("a revalidated loaded page cannot commit an option that disappeared or became disabled", () => {
  const before = searchableComboboxModel({ options: [first, second] });
  const active = moveSearchableComboboxActive(before.matches, publisherA, "next");
  assert.equal(active, publisherB);
  assert.equal(selectableSearchableComboboxOption(searchableComboboxModel({ options: [first] }), active), undefined);
  assert.equal(selectableSearchableComboboxOption(searchableComboboxModel({ options: [first, { ...second, disabled: true }] }), active), undefined);
});

test("an exact pinned selection survives paging and fresh loaded metadata takes precedence", () => {
  const pinned = { ...second, label: "Earlier authorized catalogue label" };
  const offPage = searchableComboboxModel({ options: [first], selectedKey: publisherB, pinnedOption: pinned });
  assert.equal(offPage.selected, pinned);
  assert.deepEqual(offPage.options.map(option => option.key), [publisherB, publisherA]);
  const loaded = searchableComboboxModel({ options: [first, second], selectedKey: publisherB, pinnedOption: pinned });
  assert.equal(loaded.selected, second);
  assert.equal(loaded.options.filter(option => option.key === publisherB).length, 1);
  const wrongOwner = searchableComboboxModel({ options: [first], selectedKey: publisherA, pinnedOption: pinned });
  assert.deepEqual(wrongOwner.options, [first]);
  assert.equal(wrongOwner.selected, first);
});

test("bounded loaded choices retain an exact pin and report undisplayed choices instead of inventing global search", () => {
  const options = [first, second, calendar];
  const model = searchableComboboxModel({ options, selectedKey: calendarKey, pinnedOption: calendar, maximumChoices: 2, query: "Invoice" });
  assert.equal(model.maximumChoices, 2);
  assert.equal(model.options.length, 2);
  assert.equal(model.selected, calendar);
  assert.equal(model.truncated, true);
  assert.equal(model.atLimit, true);
  assert.deepEqual(model.matches, [first]);
  assert.equal(selectableSearchableComboboxOption(model, publisherB), undefined);
  assert.deepEqual(searchableComboboxModel({ options: [first, first, second] }).options, [first, second]);
  assert.equal(searchableComboboxModel({ options: [] }).atLimit, false);
  for (const maximumChoices of [0, -1, 1.5, Infinity, maximumSearchableComboboxChoices + 1]) {
    assert.throws(() => searchableComboboxModel({ options, maximumChoices }), RangeError);
  }
});

test("disabled, stale or denied private state is masked immediately and cannot resurrect after reopening", () => {
  const original = { scopeKey: "session-a/consumer-a", open: true, query: "private catalogue search", activeKey: publisherB };
  const blocked = currentSearchableComboboxState(original, original.scopeKey, true);
  assert.deepEqual(blocked, createSearchableComboboxState(original.scopeKey));
  assert.equal(currentSearchableComboboxState(blocked, original.scopeKey, false), blocked);
  assert.equal(original.query, "private catalogue search", "Render-time masking does not mutate another owner or its original state.");
  const changed = currentSearchableComboboxState(original, "session-b/consumer-a", false);
  assert.deepEqual(changed, createSearchableComboboxState("session-b/consumer-a"));
  assert.deepEqual(currentSearchableComboboxState(changed, original.scopeKey, false), createSearchableComboboxState(original.scopeKey));
  const closed = createSearchableComboboxState(original.scopeKey);
  assert.equal(currentSearchableComboboxState(closed, original.scopeKey, true), closed);
});

test("opening, filtering and Escape-style closure change local interaction state without changing the selected choice", () => {
  const selectedKey = publisherA;
  const closed = createSearchableComboboxState("scope");
  const typed = { ...closed, open: true, query: "Catalogue", activeKey: publisherB };
  const model = searchableComboboxModel({ options: [first, second], selectedKey, query: typed.query });
  assert.equal(model.selected.key, selectedKey);
  assert.deepEqual(model.matches, [second]);
  assert.deepEqual(createSearchableComboboxState(typed.scopeKey), closed);
  assert.equal(searchableComboboxModel({ options: [first, second], selectedKey }).selected.key, selectedKey);
  const bounded = boundSearchableComboboxQuery("x".repeat(5000));
  assert.equal(bounded.length, maximumSearchableComboboxQueryLength);
});
