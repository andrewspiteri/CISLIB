import assert from "node:assert/strict";
import test from "node:test";
import { ConfigurationWireError } from "@cislib/management-client";
import { normalizeSchedulerRetry, readFriendlyMappings, removeFriendlyMapping, schedulerInputConstantText,
  setFriendlyMappingConstant } from "../src/scheduler-job-input-model.ts";

const scalar = (kind, nullable = false, extra = {}) => ({ kind, nullable, ...extra });
const required = (name, shape) => ({ name, required: true, shape });
const object = members => ({ kind: "object", nullable: false, members });
const reason = object([required("Reason", scalar("string"))]);

test("retry off is one total attempt and re-enabling an explicit None uses the three-attempt opt-in", () => {
  const initial = normalizeSchedulerRetry(true);
  assert.deepEqual(initial, { enabled: true, maximumAttempts: 3, initialDelayMs: "5000", maximumDelayMs: "60000" });
  const off = normalizeSchedulerRetry(false, initial);
  assert.deepEqual(off, { ...initial, enabled: false, maximumAttempts: 1 });
  assert.deepEqual(normalizeSchedulerRetry(true, off), initial);
  assert.deepEqual(initial, { enabled: true, maximumAttempts: 3, initialDelayMs: "5000", maximumDelayMs: "60000" }, "The captured policy is never mutated.");
  const custom = { enabled: true, maximumAttempts: 7, initialDelayMs: "10000", maximumDelayMs: "30000" };
  assert.deepEqual(normalizeSchedulerRetry(true, custom), custom);
  assert.deepEqual(normalizeSchedulerRetry(false, custom), { ...custom, enabled: false, maximumAttempts: 1 });
  assert.deepEqual(normalizeSchedulerRetry(true, { ...custom, initialDelayMs: "1", maximumDelayMs: "100000" }),
    { ...initial, maximumAttempts: 7 }, "Invalid timing never creates an aggressive or unbounded retry profile.");
});

test("the actual required Reason contract presents an unset argument without fabricating a value or resource", () => {
  const result = readFriendlyMappings(reason, []);
  assert.equal(result.fields.length, 1);
  assert.equal(result.fields[0].label, "Reason");
  assert.equal(result.fields[0].targetPath, "/Reason");
  assert.equal(result.fields[0].state, "unset");
  assert.equal(result.fields[0].rawJson, undefined);
  assert.equal(result.advancedCount, 0);
  const empty = readFriendlyMappings(undefined, []);
  assert.deepEqual(empty.fields, []);
});

test("editing one friendly argument retains unrelated advanced mappings and exact original JSON bytes", () => {
  const original = [
    { targetPath: "/Reason", kind: "constant", constantJson: '  "Morning \\u00e9"  ' },
    { targetPath: "/Amount", kind: "constant", constantJson: "9007199254740993.000100" },
    { targetPath: "/BusinessDate", kind: "transform", sourcePath: "/scheduledAtUtc", transformation: { name: "calendar-date", version: 1 }, parametersJson: '{ "zone" : "Europe/Malta" }' }
  ];
  const same = setFriendlyMappingConstant(reason, original, "/Reason", JSON.stringify("Morning é"));
  assert.equal(same, original, "Displaying or reapplying the same string must not normalize its original escaped bytes.");
  const changed = setFriendlyMappingConstant(reason, original, "/Reason", '"Evening refresh"');
  assert.equal(changed[0].constantJson, '"Evening refresh"');
  assert.equal(changed[1], original[1]);
  assert.equal(changed[2], original[2]);
  assert.equal(original[0].constantJson, '  "Morning \\u00e9"  ');
  const omitted = removeFriendlyMapping(reason, changed, "/Reason");
  assert.deepEqual(omitted, original.slice(1));
  assert.equal(readFriendlyMappings(reason, omitted).fields[0].state, "unset", "Clearing a required argument is omission, not an invented default.");
});

test("zero false null enum and large numeric tokens retain their distinct types without Number rounding", () => {
  const shape = object([
    required("Count", scalar("integer")), required("Amount", scalar("number")), required("Enabled", scalar("boolean")),
    required("Note", scalar("string", true)), required("Mode", scalar("string", false, { allowedValues: ["daily", "weekly"] }))
  ]);
  let mappings = [];
  for (const [path, token] of [["/Count", "0"], ["/Amount", "9007199254740993.000100"], ["/Enabled", "false"], ["/Note", "null"], ["/Mode", '"weekly"']]) {
    mappings = setFriendlyMappingConstant(shape, mappings, path, token);
  }
  assert.deepEqual(readFriendlyMappings(shape, mappings).fields.map(field => field.text), ["0", "9007199254740993.000100", "false", "null", "weekly"]);
  assert.equal(setFriendlyMappingConstant(shape, mappings, "/Amount", "9007199254740993.000100"), mappings);
  const explicitString = setFriendlyMappingConstant(shape, mappings, "/Note", '"null"');
  assert.equal(explicitString.find(mapping => mapping.targetPath === "/Note").constantJson, '"null"');
  for (const [path, token] of [["/Count", "1.5"], ["/Count", "01"], ["/Amount", "NaN"], ["/Enabled", "0"], ["/Mode", '"monthly"'], ["/Count", "null"]]) {
    assert.throws(() => setFriendlyMappingConstant(shape, mappings, path, token),
      error => error instanceof TypeError || error instanceof ConfigurationWireError);
  }
  assert.equal(mappings.find(mapping => mapping.targetPath === "/Count").constantJson, "0");
});

test("existing event transform duplicate and ancestor mappings cannot be silently replaced by a friendly constant", () => {
  const nested = object([required("Target", object([required("Name", scalar("string"))]))]);
  for (const [shape, targetPath, mappings] of [
    [reason, "/Reason", [{ targetPath: "/Reason", kind: "field", sourcePath: "/Reason" }]],
    [reason, "/Reason", [{ targetPath: "/Reason", kind: "transform", sourcePath: "/Date", transformation: { name: "format", version: 1 } }]],
    [reason, "/Reason", [{ targetPath: "/Reason", kind: "constant", constantJson: '"one"' }, { targetPath: "/Reason", kind: "constant", constantJson: '"two"' }]],
    [nested, "/Target/Name", [{ targetPath: "/Target", kind: "constant", constantJson: '{"Name":"Existing"}' }]],
    [reason, "/Reason", [{ targetPath: "/Reason", kind: "constant", constantJson: "false" }]]
  ]) {
    const before = JSON.stringify(mappings);
    assert.equal(readFriendlyMappings(shape, mappings).fields[0].state, "advanced");
    assert.throws(() => setFriendlyMappingConstant(shape, mappings, targetPath, '"Replacement"'), TypeError);
    assert.throws(() => removeFriendlyMapping(shape, mappings, targetPath), TypeError);
    assert.equal(JSON.stringify(mappings), before);
  }
});

test("declared paths are escaped exactly while optional nullable-object and collection arguments remain Advanced", () => {
  const shape = object([
    required("a/b~c", scalar("string")),
    { name: "Optional", required: false, shape: scalar("boolean") },
    required("Items", { kind: "array", nullable: false, element: scalar("string") }),
    required("NullableGroup", { kind: "object", nullable: true, members: [required("Name", scalar("string"))] })
  ]);
  const advanced = [{ targetPath: "/Items", kind: "constant", constantJson: '["retained"]' }];
  const model = readFriendlyMappings(shape, advanced);
  assert.deepEqual(model.fields.map(field => field.targetPath), ["/a~1b~0c"]);
  assert.equal(model.hasAdditionalFields, true);
  assert.equal(model.advancedCount, 1);
  const next = setFriendlyMappingConstant(shape, advanced, "/a~1b~0c", '"Selected"');
  assert.equal(next[0], advanced[0]);
  assert.throws(() => setFriendlyMappingConstant(shape, advanced, "/Optional", "false"), TypeError);
});

test("friendly values preserve the finite mapping and UTF8 token boundaries", () => {
  assert.throws(() => setFriendlyMappingConstant(reason, Array.from({ length: 64 }, (_, index) => ({
    targetPath: "/Other" + index, kind: "constant", constantJson: "0"
  })), "/Reason", '"New"'), TypeError);
  assert.throws(() => schedulerInputConstantText(scalar("string"), JSON.stringify("é".repeat(32768))), TypeError);
  for (const token of ['"\\uD800"', '"one" "two"', '"unterminated', "true,null"]) {
    assert.throws(() => schedulerInputConstantText(scalar("string"), token));
  }
});
