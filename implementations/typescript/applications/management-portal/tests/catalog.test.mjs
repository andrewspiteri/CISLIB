import test from "node:test";
import assert from "node:assert/strict";
import { catalogQuery, featureKey, featureQuery, participationLabel, validateCatalogRequestTransport } from "../src/portal-catalog.ts";
import { projectFeatureDefinition, projectFeatureParticipation } from "../src/server/projection.ts";

const key = { ownerApplication: "CountryData", kind: "job", executionScope: "scope / 日本語", definitionId: "job?opaque",
  definitionVersion: "9007199254740993" };
const contract = { name: "dormancy.input", version: 3 };

test("raw catalog queries reject malformed UTF8 instead of aliasing an exact replacement-character key", () => {
  for (const query of ["definitionId=%FF", "executionScope=%C3%28", "definitionId=%ED%A0%80", "definitionId=%", "kind=%GG"]) {
    assert.throws(() => catalogQuery(new URLSearchParams(query), false, query), query);
  }
  const valid = "definitionId=%EF%BF%BD&executionScope=literal%25scope";
  assert.deepEqual(catalogQuery(new URLSearchParams(valid), false, valid), { definitionId: "�", executionScope: "literal%scope" });
});

test("original native request validation rejects malformed bytes on all three catalog routes before query normalization", () => {
  for (const route of ["capability-definitions", "capability-definitions/", "capability-definition", "capability-definition/",
    "capability-participation", "capability-participation/", "capability%2Ddefinitions", "capability%2Ddefinitions/"]) {
    for (const query of ["definitionId=%FF", "executionScope=%C3%28", "definitionId=%ED%A0%80", "definitionId=%", "kind=%GG"]) {
      const request = new URL(`https://portal.example/api/portal/applications/00000000-0000-0000-0000-000000000001/${route}?${query}`);
      assert.throws(() => validateCatalogRequestTransport("GET", request.href), request.href);
      assert.throws(() => validateCatalogRequestTransport("GET", request.pathname + request.search), request.href);
    }
  }
  const request = new URL("https://portal.example/api/portal/applications/app/capability-definitions?definitionId=%FF");
  const normalized = new URL(request);
  normalized.search = normalized.searchParams.toString();
  assert.equal(normalized.searchParams.get("definitionId"), "�");
  assert.doesNotThrow(() => catalogQuery(normalized.searchParams, false, normalized.search));
  assert.throws(() => validateCatalogRequestTransport("GET", request.href), "The original transport must be checked before lossy normalization.");
});

test("original catalog transport preserves genuine replacement characters encoded percent and ordinary Unicode", () => {
  for (const route of ["capability-definitions", "capability-definitions/", "capability-definition", "capability-definition/",
    "capability-participation", "capability-participation/"]) {
    for (const query of ["definitionId=%EF%BF%BD", "executionScope=literal%25scope", "definitionId=%25FF", "definitionId=%E6%97%A5%E6%9C%AC%E8%AA%9E"]) {
      assert.doesNotThrow(() => validateCatalogRequestTransport("GET", `/api/portal/applications/app/${route}?${query}`));
    }
  }
});

test("the original transport guard leaves unrelated routes and nonGET requests with their existing owners", () => {
  for (const path of ["/api/auth/callback", "/applications", "/api/portal/applications/app/inventory",
    "/api/portal/applications/app/configuration", "/api/portal/applications/app/capability-definitions/extra"]) {
    assert.doesNotThrow(() => validateCatalogRequestTransport("GET", `${path}?definitionId=%FF`));
  }
  for (const method of ["POST", "PUT", "HEAD", "OPTIONS", undefined]) {
    assert.doesNotThrow(() => validateCatalogRequestTransport(method, "/api/portal/applications/app/capability-definitions?definitionId=%FF"));
  }
  assert.doesNotThrow(() => validateCatalogRequestTransport("GET", undefined));
});

test("browser projections discard compatible unknown fields at every copied metadata boundary", () => {
  const privateKey = { ...key, privateIdentity: "private key credential" };
  const privateContract = { ...contract, privateSettings: "private contract values" };
  const result = projectFeatureDefinition({ key: privateKey, displayName: "Dormancy", supportedOperations: ["inspect"],
    inputContract: privateContract, eventContract: privateContract, resultSummaryContract: privateContract,
    executionSupport: { currentContract: privateContract, supportedStarts: [privateContract], supportedRecoveries: [privateContract],
      checkpointContract: privateContract, originalResultContract: privateContract, privateToken: "private execution token" } });
  const participation = projectFeatureParticipation({ key: privateKey, registrationId: "registration", inventorySequence: "1",
    observedAtUtc: "observed", receivedAtUtc: "received", availability: "unknown",
    build: { applicationVersion: "2", buildId: "module", handlerId: "handler", sourceRevision: "revision", privateToken: "private build credential" } });
  assert.deepEqual(result.key, key);
  assert.deepEqual(result.executionSupport.supportedStarts, [contract]);
  assert.deepEqual(result.executionSupport.checkpointContract, contract);
  assert.deepEqual(participation.key, key);
  assert.deepEqual(participation.build, { applicationVersion: "2", buildId: "module", handlerId: "handler", sourceRevision: "revision" });
  assert.equal(JSON.stringify([result, participation]).includes("private"), false);
});

test("trusted feature projection retains exact contracts while omitting defaults values forms and producer identity", () => {
  const result = projectFeatureDefinition({ key, displayName: "Customer dormancy", supportedOperations: ["inspect", "configure"],
    configurationContract: { configurationId: "customer.settings", schemaVersion: "7", shape: { kind: "object", nullable: false,
      members: [{ name: "Password", required: true, shape: { kind: "string", nullable: false, allowedValues: ["private value"] } }] } },
    inputContract: contract, form: { fields: [{ path: "/members/Password", editor: "text", label: "Password" }] },
    executionSupport: { currentContract: contract, supportedStarts: [contract], supportedRecoveries: [], originalResultContract: contract },
    defaultsJson: '{"password":"private default"}', executor: { credential: "private native credential" } });
  assert.deepEqual(result.key, key);
  assert.equal(result.displayName, "Customer dormancy");
  assert.equal(result.configuration.schemaVersion, "7");
  assert.equal(result.configuration.memberCount, 1);
  assert.equal(result.supported, true);
  assert.deepEqual(result.executionSupport.originalResultContract, contract);
  for (const secret of ["private value", "private default", "private native credential", "Password"]) {
    assert.equal(JSON.stringify(result).includes(secret), false, secret);
  }
});

test("unknown feature kinds operations and editors remain unsupported declarations rather than available actions", () => {
  const definition = { key, displayName: "Registered feature", supportedOperations: ["inspect"] };
  assert.equal(projectFeatureDefinition({ ...definition, key: { ...key, kind: "futureKind" } }).supported, false);
  assert.equal(projectFeatureDefinition({ ...definition, supportedOperations: ["inspect", "executeEverything"] }).supported, false);
  assert.equal(projectFeatureDefinition({ ...definition, form: { fields: [{ editor: "dynamicScript" }] } }).supported, false);
  assert.equal("allowed" in projectFeatureDefinition(definition), false);
});

test("participation projects independent exact version reports without deriving identity or compatibility from legacy inventory", () => {
  const value = projectFeatureParticipation({ key, registrationId: "registration-a", inventorySequence: "9007199254740993",
    observedAtUtc: "observed", receivedAtUtc: "received", availability: "available", presence: "active", observationState: "stale",
    definitionState: "conflict", reportedDefinitionDigest: "digest", draining: true,
    build: { applicationVersion: "2.1", buildId: "module", handlerId: "handler" },
    jobDisplayName: "Do not turn this into a definition", currentLease: "not authority", actualProcessCount: 20 });
  assert.deepEqual(value.key, key);
  assert.equal(value.inventorySequence, "9007199254740993");
  assert.equal(value.definitionState, "conflict");
  assert.equal(value.presence, "active");
  assert.equal(value.observationState, "stale");
  assert.equal(participationLabel(value.presence), "Active registration");
  assert.equal(participationLabel(value.observationState), "Stale");
  assert.equal(participationLabel(value.availability), "Reported available");
  assert.equal(participationLabel(value.definitionState), "Definition conflict");
  assert.equal("currentLease" in value, false);
  assert.equal("actualProcessCount" in value, false);
  assert.equal("displayName" in value, false);
  const legacy = projectFeatureParticipation({ key, registrationId: "registration-b", inventorySequence: "1",
    observedAtUtc: "observed", receivedAtUtc: "received", availability: "unknown" });
  assert.equal(legacy.presence, undefined);
  assert.equal(legacy.observationState, undefined);
  assert.equal(legacy.definitionState, undefined);
  assert.equal(participationLabel(legacy.definitionState), "Not reported");
  for (const unknown of ["futureState", "__proto__", "constructor", "toString"]) {
    assert.equal(participationLabel(unknown), `Unsupported (${unknown})`);
  }
});

test("feature selectors retain all five ordinal fields and opaque Unicode independently of human labels", () => {
  assert.deepEqual(catalogQuery(new URLSearchParams(featureQuery(key)), true), key);
  assert.notEqual(featureKey(key), featureKey({ ...key, definitionVersion: "9007199254740994" }));
  assert.notEqual(featureKey(key), featureKey({ ...key, ownerApplication: "OtherApp" }));
  assert.notEqual(featureKey(key), featureKey({ ...key, executionScope: "other-scope" }));
  assert.equal(new URLSearchParams(featureQuery(key)).get("definitionId"), "job?opaque");
});

test("catalog queries reject duplicate filters incomplete keys noncanonical versions unknown fields and malformed cursors", () => {
  for (const query of ["kind=job&kind=triggerProvider", "definitionVersion=01", "definitionVersion=9223372036854775808",
    "ownerApplication=wrong-on-page", "cursor=with+space", "privateToken=secret", "__proto__=value", "constructor=value",
    "executionScope=%00", "kind=not+a+token", "definitionId=+++"]) {
    assert.throws(() => catalogQuery(new URLSearchParams(query), false), query);
  }
  assert.throws(() => catalogQuery(new URLSearchParams("kind=job&definitionId=opaque"), true));
  assert.throws(() => catalogQuery(new URLSearchParams({ ...featureQuery(key), cursor: "opaque" }), true));
  assert.throws(() => catalogQuery(new URLSearchParams({ executionScope: "😀".repeat(65) }), false));
  assert.deepEqual(catalogQuery(new URLSearchParams("kind=job&cursor=opaque.cursor"), false), { kind: "job", cursor: "opaque.cursor" });
});
