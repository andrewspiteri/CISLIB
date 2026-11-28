import assert from "node:assert/strict";
import test from "node:test";
import { calendarCandidate, calendarLocalTimeToken, configurationCandidatePayload, configurationDurationText, configurationDurationToken,
  configurationMutationIdentity, presentConfigurationForm, selectCalendarForm, selectCalendarMissedPolicy, supportedCalendarForms } from "../src/configuration-form.ts";
import { setConfigurationValue } from "../src/configuration-draft.ts";

const member = (name, kind, nullable = false, extra = {}) => ({ name, required: false, shape: { kind, nullable, ...extra } });
const calendarShape = { kind: "object", nullable: false, members: [
  member("form", "string", false, { allowedValues: ["daily", "weekly", "fixedDelay"] }), member("missedRunPolicy", "string"),
  member("localTime", "string"), member("timeZoneId", "string"), member("weekdays", "array", false, { element: { kind: "integer", nullable: false } }),
  member("delayMs", "string"), member("initialDelayMs", "string"), member("runImmediately", "boolean"), member("failurePolicy", "string"),
  member("maximumCatchUp", "integer"), member("catchUpWindowMs", "string")
] };
const shape = { kind: "object", nullable: false, members: [
  member("Amount", "number"), member("Delay", "string", true), member("Settings", "object", true, { members: [member("Enabled", "boolean")] }),
  { name: "calendar", required: true, shape: calendarShape }
] };
const weekly = { form: "weekly", missedRunPolicy: "skip", localTime: "09:00:00.0000000", timeZoneId: "Europe/Malta", weekdays: [1, 2, 3, 4, 5] };
const nullableCalendarMembers = ["delayMs", "initialDelayMs", "localTime", "timeZoneId", "weekdays", "maximumCatchUp", "catchUpWindowMs"];
const nullableCalendarShape = { ...calendarShape, members: calendarShape.members.map(item => ({ ...item,
  required: item.name === "form" || item.name === "missedRunPolicy",
  shape: { ...item.shape, nullable: nullableCalendarMembers.includes(item.name) } })) };
const nullableShape = { kind: "object", nullable: false, members: [{ name: "calendar", required: true, shape: nullableCalendarShape }] };
const calendarForm = { fields: [{ path: "/calendar", editor: "calendar", label: "Schedule" }] };

test("registered groups labels ordering descriptions units and inherited read-only presentation do not rewrite source tokens", () => {
  const raw = '{"Amount":9007199254740993.0001,"Delay":"1.2300","Settings":{"Enabled":false},"calendar":' + JSON.stringify(weekly) + '}';
  const result = presentConfigurationForm(shape, raw, { groups: [{ id: "later", label: "Later", order: 2 }, { id: "first", label: "First", order: -1 }], fields: [
    { path: "/Amount", editor: "number", label: "Exact amount", groupId: "first", order: 2, unit: "count", description: "Original precision" },
    { path: "/Delay", editor: "duration", label: "Processing delay", groupId: "first", order: 1, unit: "seconds" },
    { path: "/Settings", editor: "group", label: "Fixed settings", readOnly: true, groupId: "later" },
    { path: "/calendar", editor: "calendar", label: "Schedule" }
  ] });
  assert.equal(result.supported, true);
  assert.deepEqual(result.groups.filter(group => group.id !== undefined).map(group => group.label), ["First", "Later"]);
  assert.deepEqual(result.groups.find(group => group.id === "first").fields.map(field => field.label), ["Processing delay", "Exact amount"]);
  const fields = result.groups.flatMap(group => group.fields);
  assert.equal(fields.find(field => field.path.join("/") === "Settings/Enabled").readOnly, true);
  assert.equal(fields.find(field => field.label === "Exact amount").rawValue, "9007199254740993.0001");
  assert.equal(fields.find(field => field.label === "Exact amount").hint.description, "Original precision");
  assert.equal(fields.filter(field => field.path[0] === "calendar").length, 1, "The fixed calendar component owns its weekday collection.");
});

test("future editor and unresolved named lookup metadata never silently activate a different renderer", () => {
  for (const field of [{ path: "/Amount", editor: "future-code", label: "Unknown" },
    { path: "/Delay", editor: "duration", label: "Unknown unit", unit: "ticks" },
    { path: "/Delay", editor: "text", label: "Unimplemented lookup", lookupId: "native-choice" },
    { path: "/NotDeclared", editor: "text", label: "Unrelated" }]) {
    const result = presentConfigurationForm(shape, "{}", { fields: [field] });
    assert.equal(result.supported, false);
    assert.equal(result.groups.length, 0);
    assert.ok(result.message.length > 0);
  }
});

test("exact JSON pointers bind hints to escaped member names rather than another field", () => {
  const declaration = { kind: "object", nullable: false, members: [member("a/b", "object", false, { members: [member("~name", "string")] })] };
  const result = presentConfigurationForm(declaration, '{"a/b":{"~name":"value"}}', { fields: [{ path: "/a~1b/~0name", editor: "text", label: "Declared name" }] });
  assert.equal(result.groups.flatMap(group => group.fields).find(field => field.label === "Declared name").rawValue, '"value"');
});

test("duration controls retain exact string or numeric digits in their declared unit and keep null distinct from omission", () => {
  assert.equal(configurationDurationToken("string", "9007199254740993.0001"), '"9007199254740993.0001"');
  assert.equal(configurationDurationToken("number", "1.2300e+40"), "1.2300e+40");
  assert.equal(configurationDurationToken("integer", "0"), "0");
  assert.throws(() => configurationDurationToken("string", "01"));
  const fields = presentConfigurationForm(shape, '{"Delay":null}').groups.flatMap(group => group.fields);
  const delay = fields.find(field => field.path[0] === "Delay");
  assert.equal(delay.present, true); assert.equal(delay.rawValue, "null"); assert.equal(configurationDurationText(delay), "");
  const missing = presentConfigurationForm(shape, "{}").groups.flatMap(group => group.fields).find(field => field.path[0] === "Delay");
  assert.equal(missing.present, false); assert.equal(missing.rawValue, undefined);
  assert.throws(() => configurationDurationText({ ...missing, rawValue: "123" }));
});

test("Weekly 09:00 Malta candidate can be built through finite controls without replacing unrelated exact JSON", () => {
  const original = '{ "Amount":9007199254740993.0001, "Escaped":"\\u00e9", "calendar":{"form":"fixedDelay","missedRunPolicy":"skip","delayMs":"1000.0001","initialDelayMs":"0","runImmediately":true,"failurePolicy":"continue"} }';
  let raw = selectCalendarForm(original, ["calendar"], "weekly");
  raw = setConfigurationValue(raw, ["calendar", "localTime"], calendarLocalTimeToken("09:00"));
  raw = setConfigurationValue(raw, ["calendar", "timeZoneId"], '"Europe/Malta"');
  raw = setConfigurationValue(raw, ["calendar", "weekdays"], "[1,2,3,4,5]");
  assert.ok(raw.includes('"Amount":9007199254740993.0001'));
  assert.ok(raw.includes('"Escaped":"\\u00e9"'));
  assert.deepEqual(calendarCandidate(shape, raw, ["calendar"]), { ...weekly, runImmediately: false, failurePolicy: "pause" });
  assert.equal(raw.includes('"delayMs"'), false); assert.equal(raw.includes('"initialDelayMs"'), false);
});

test("calendar schedule choices respect descriptor shape and time input preserves native tick precision", () => {
  assert.deepEqual(supportedCalendarForms(calendarShape), ["daily", "weekly", "fixedDelay"]);
  assert.deepEqual(supportedCalendarForms({ kind: "object", nullable: false, members: [member("form", "string"), member("delayMs", "string")] }), ["fixedDelay"]);
  assert.equal(calendarLocalTimeToken("09:00:12.1234567"), '"09:00:12.1234567"');
  for (const time of ["24:00", "09:60", "09:00:60", "09:00:00.12345678", "9:00"]) { assert.throws(() => calendarLocalTimeToken(time)); }
});

test("leaving bounded catch-up removes only its discriminator-specific parameters and incomplete calendars do not become preview candidates", () => {
  const raw = JSON.stringify({ calendar: { ...weekly, missedRunPolicy: "catchUpBounded", maximumCatchUp: 3, catchUpWindowMs: "60000.0001" } });
  assert.equal(calendarCandidate(shape, raw, ["calendar"]).catchUpWindowMs, "60000.0001");
  assert.deepEqual(calendarCandidate(shape, selectCalendarMissedPolicy(raw, ["calendar"], "skip"), ["calendar"]), weekly);
  assert.equal(calendarCandidate(shape, '{"calendar":{"form":"weekly","missedRunPolicy":"skip","weekdays":[]}}', ["calendar"]), undefined);
  const fixedOnly = { ...shape, members: [{ name: "calendar", required: true, shape: { ...calendarShape,
    members: calendarShape.members.map(item => item.name === "form" ? { ...item, shape: { ...item.shape, allowedValues: ["fixedDelay"] } } : item) } }] };
  assert.equal(calendarCandidate(fixedOnly, JSON.stringify({ calendar: weekly }), ["calendar"]), undefined, "A calendar beyond the registered shape is never offered for native preview.");
});

test("explicit nullable Calendar owner forms preview complete Daily Weekly and FixedDelay settings without rewriting source nulls", () => {
  const template = { delayMs: null, initialDelayMs: null, localTime: null, timeZoneId: null, weekdays: null,
    maximumCatchUp: null, catchUpWindowMs: null, runImmediately: false, failurePolicy: "pause" };
  for (const settings of [
    { form: "daily", missedRunPolicy: "skip", localTime: "09:00:00.0000000", timeZoneId: "Europe/Malta" }, weekly,
    { form: "fixedDelay", missedRunPolicy: "skip", delayMs: "1000.0001" },
    { ...weekly, missedRunPolicy: "catchUpBounded", maximumCatchUp: 3, catchUpWindowMs: "60000.0001" }
  ]) {
    const source = { ...template, ...settings };
    const raw = '{ "calendar":' + JSON.stringify(source) + ' }';
    const expected = { ...settings, runImmediately: false, failurePolicy: "pause" };
    assert.deepEqual(calendarCandidate(nullableShape, raw, ["calendar"], calendarForm), expected);
    assert.deepEqual(JSON.parse(raw).calendar, source, "Normalizing a private preview DTO cannot erase explicit source nulls.");
    assert.equal(configurationCandidatePayload(raw, true, true, false, 0), raw, "Whole-task candidate source remains the exact authored JSON.");
    const field = presentConfigurationForm(nullableShape, raw, calendarForm).groups.flatMap(group => group.fields).find(item => item.path[0] === "calendar");
    assert.equal(field.rawValue, JSON.stringify(source));
    assert.equal(calendarCandidate(shape, raw, ["calendar"], calendarForm), undefined, "Legacy nonnullable schemas remain strict.");
    assert.equal(calendarCandidate(nullableShape, raw, ["calendar"]), undefined, "Nullable metadata alone cannot opt an unregistered owner into translation.");
    assert.deepEqual(calendarCandidate(nullableShape, JSON.stringify({ calendar: expected }), ["calendar"], calendarForm), expected,
      "Actual omission remains omission; explicit null and missing source tokens are never conflated in the draft.");
  }
});

test("nullable Calendar preview translation rejects unknown members wrong types duplicate keys and required or strict optional nulls", () => {
  const source = { ...weekly, delayMs: null, initialDelayMs: null, maximumCatchUp: null, catchUpWindowMs: null,
    runImmediately: false, failurePolicy: "pause" };
  for (const change of [
    { form: null }, { missedRunPolicy: null }, { localTime: null }, { timeZoneId: null }, { weekdays: null },
    { futureOptional: null }, { runImmediately: null }, { failurePolicy: null }, { delayMs: 1000 },
    { maximumCatchUp: "3" }, { weekdays: [1, 1] }, { weekdays: ["1", 2] }, { weekdays: [7] }, { weekdays: [1.5] }
  ]) {
    assert.equal(calendarCandidate(nullableShape, JSON.stringify({ calendar: { ...source, ...change } }), ["calendar"], calendarForm), undefined);
  }
  const raw = JSON.stringify({ calendar: source });
  assert.equal(calendarCandidate(nullableShape, raw, ["calendar"], { fields: [{ path: "/anotherCalendar", editor: "calendar", label: "Different scope" }] }), undefined);
  const requiredDelay = { ...nullableShape, members: [{ name: "calendar", required: true, shape: { ...nullableCalendarShape,
    members: nullableCalendarShape.members.map(item => item.name === "delayMs" ? { ...item, required: true } : item) } }] };
  assert.equal(calendarCandidate(requiredDelay, raw, ["calendar"], calendarForm), undefined);
  assert.equal(calendarCandidate(nullableShape, raw.replace('"weekdays":[1,2,3,4,5]', '"weekdays":[1.0,2,3,4,5]'), ["calendar"], calendarForm), undefined,
    "A preview must not normalize noninteger lexical weekday tokens into integer wire values.");
  const bounded = JSON.stringify({ calendar: { ...source, missedRunPolicy: "catchUpBounded", maximumCatchUp: 3, catchUpWindowMs: "60000" } });
  assert.equal(calendarCandidate(nullableShape, bounded.replace('"maximumCatchUp":3', '"maximumCatchUp":3.0'), ["calendar"], calendarForm), undefined);
  assert.throws(() => calendarCandidate(nullableShape, raw.replace('"form":"weekly"', '"form":"weekly","form":"daily"'), ["calendar"], calendarForm));
});

test("nullable Calendar form switches explicitly mask inherited inactive fields while strict legacy keeps omission", () => {
  const original = '{ "Exact":9007199254740993.0001,"calendar":' + JSON.stringify({ ...weekly, missedRunPolicy: "catchUpBounded", maximumCatchUp: 3, catchUpWindowMs: "60000" }) + '}';
  let fixed = selectCalendarForm(original, ["calendar"], "fixedDelay", nullableCalendarShape);
  fixed = setConfigurationValue(fixed, ["calendar", "delayMs"], '"1000.0001"');
  const fixedSource = JSON.parse(fixed).calendar;
  for (const name of ["localTime", "timeZoneId", "weekdays", "maximumCatchUp", "catchUpWindowMs"]) {
    assert.equal(fixedSource[name], null, "An explicit null prevents Daily or catch-up defaults from returning during native composition.");
  }
  assert.ok(fixed.includes('"Exact":9007199254740993.0001'));
  assert.deepEqual(calendarCandidate(nullableShape, fixed, ["calendar"], calendarForm), {
    form: "fixedDelay", missedRunPolicy: "skip", delayMs: "1000.0001", runImmediately: false, failurePolicy: "pause"
  });
  const daily = selectCalendarForm(fixed, ["calendar"], "daily", nullableCalendarShape);
  for (const name of ["delayMs", "initialDelayMs", "weekdays"]) { assert.equal(JSON.parse(daily).calendar[name], null); }
  const skip = selectCalendarMissedPolicy(original, ["calendar"], "skip", nullableCalendarShape);
  assert.equal(JSON.parse(skip).calendar.maximumCatchUp, null); assert.equal(JSON.parse(skip).calendar.catchUpWindowMs, null);
  assert.deepEqual(calendarCandidate(nullableShape, skip, ["calendar"], calendarForm), weekly);
  const legacy = JSON.parse(selectCalendarForm(original, ["calendar"], "fixedDelay", calendarShape)).calendar;
  for (const name of ["localTime", "timeZoneId", "weekdays", "maximumCatchUp", "catchUpWindowMs"]) { assert.equal(name in legacy, false); }
  const legacySkip = JSON.parse(selectCalendarMissedPolicy(original, ["calendar"], "skip", calendarShape)).calendar;
  assert.equal("maximumCatchUp" in legacySkip, false); assert.equal("catchUpWindowMs" in legacySkip, false);
});

test("private whole-task candidates clear during pending controls, commands and session loss without normalizing invalid local JSON", () => {
  const exact = '{ "Delay":"1.2300", "Amount":9007199254740993 }';
  assert.equal(configurationCandidatePayload(exact, true, true, false, 0), exact);
  assert.equal(configurationCandidatePayload('{"Delay":', true, true, false, 0), '{"Delay":', "The authoritative preview rejects incomplete JSON; the browser does not replace it.");
  for (const args of [[false, true, false, 0], [true, false, false, 0], [true, true, true, 0], [true, true, false, 1]]) {
    assert.equal(configurationCandidatePayload(exact, ...args), undefined);
  }
});

test("actual committed configuration changes invalidate task preview even when the current request cleanup is uncertain", () => {
  const original = { family: "management.configuration.assignment.replace", key: "original", disposition: "applied", originalCompletion: "committed",
    target: {}, transport: { kind: "invalidResponse", cleanupSucceeded: false, mutationUncertain: false } };
  assert.equal(configurationMutationIdentity(original), "management.configuration.assignment.replace/original");
  for (const update of [{ originalCompletion: "unknown" }, { originalCompletion: "notCommitted" }, { disposition: "rejected" }, { disposition: "unresolved" }]) {
    assert.equal(configurationMutationIdentity({ ...original, ...update }), undefined);
  }
});
