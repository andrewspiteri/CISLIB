import { randomBytes } from "node:crypto";
import { readFile } from "node:fs/promises";
import { captureStoreConfig } from "../src/server/config.ts";
import { createSessionStore } from "../src/server/store.ts";
import type { PoolClient } from "pg";
import {
  checksum, initialSessionChecksum, initialSessionStep, inspectSessionStructure,
  recordSessionMigration, sessionContract, sessionExtension, sessionExtensionSql, verifySessionRuntimeEndpoint,
  verifySessionRuntimeOnConnection
} from "../src/server/session-schema.ts";

type DatabaseIdentity = { database: string; oid: string; role: string; login: string; primary: boolean };

const arguments_ = process.argv.slice(2);
const status = arguments_.includes("--status");
const includeExtension = arguments_.includes("--session-metadata");
const target = process.env.CIS_PORTAL_RELEASE ?? sessionContract;
let schema: string | undefined;
let database: string | undefined;
let phase = "configuration";
let unresolved = false;
try {
  if (!/^[a-zA-Z0-9._-]{1,160}$/u.test(target) ||
      arguments_.some(argument => argument !== "--status" && argument !== "--session-metadata")) {
    throw new Error("Provide a bounded portal release ID and supported preparation options.");
  }
  const runtimeConfig = captureStoreConfig(process.env);
  const selected = runtimeConfig.databaseSchema;
  schema = selected;
  const history = await withDatabase(runtimeConfig, "runtime", async (runtime, checkRuntime) => {
    phase = "credentials";
    const login = await readDatabaseIdentity(runtime);
    database = login.database;
    if (!status) {
      const ownerConfig = captureStoreConfig({
        ...process.env, CIS_PORTAL_SESSION_DATABASE: process.env.CIS_PORTAL_MIGRATION_DATABASE
      });
      try {
        await withDatabase(ownerConfig, "deployment", async (owner, checkOwner) => {
          await owner.query("BEGIN");
          try {
            const deployment = await readDatabaseIdentity(owner);
            await verifyDatabasePair(owner, runtime, deployment, login);
            phase = "preparation";
            await owner.query("SET LOCAL lock_timeout='1500ms'");
            await owner.query("SELECT pg_catalog.pg_advisory_xact_lock(pg_catalog.hashtext($1))", [`cislib.portal.schema:${selected}`]);
            checkRuntime();
            checkOwner();
            await prepare(owner, selected, login.role, includeExtension);
            checkRuntime();
            checkOwner();
            phase = "commit";
            unresolved = true;
            await owner.query("COMMIT");
            unresolved = false;
          } catch (error) {
            await owner.query("ROLLBACK").catch(() => undefined);
            throw error;
          }
        });
      } catch (error) {
        if (!unresolved) { throw error; }
      }
    }
    phase = "runtime verification";
    checkRuntime();
    return await verifySessionRuntimeOnConnection(runtime, selected);
  });
  if (includeExtension && !history.some(row => row.step === sessionExtension)) {
    throw new Error("The release requires the portal session metadata extension.");
  }
  console.log(JSON.stringify({ target, database, schema, contract: sessionContract, outcome: "succeeded", history,
    ...(unresolved ? { observation: "Fresh runtime verification confirmed the target after a lost commit acknowledgement." } : {}) }));
} catch (error) {
  console.error(JSON.stringify({ target: /^[a-zA-Z0-9._-]{1,160}$/u.test(target) ? target : undefined,
    contract: sessionContract, database, schema, phase, detail: failureDetail(error),
    outcome: unresolved ? "unresolved" : "failed", next: "Correct the prerequisite and rerun the same preparation." }));
  process.exitCode = 1;
}

function failureDetail(error: unknown): string {
  const driverError = error !== null && typeof error === "object" && "code" in error;
  return !driverError && error instanceof Error ? error.message
    : driverError && typeof error.code === "string" && /^[A-Z0-9]{5}$/u.test(error.code)
      ? `PostgreSQL SQLSTATE ${error.code}.` : "Database operation did not settle successfully.";
}

async function withDatabase<T>(config: ReturnType<typeof captureStoreConfig>, label: "runtime" | "deployment",
  work: (connection: PoolClient, checkConnection: () => void) => Promise<T>): Promise<T> {
  const store = createSessionStore(config);
  let connectionFailure: Error | undefined;
  function recordConnectionFailure(): void {
    connectionFailure ??= new Error(`The portal ${label} database connection was lost.`);
  }
  function checkConnection(): void {
    if (connectionFailure !== undefined) { throw connectionFailure; }
  }
  store.pool.on("error", recordConnectionFailure);
  let result: T;
  try {
    const connection = await store.pool.connect();
    connection.on("error", recordConnectionFailure);
    let failed = true;
    try {
      result = await work(connection, checkConnection);
      failed = false;
    } finally {
      connection.release(failed || connectionFailure !== undefined);
      connection.off("error", recordConnectionFailure);
    }
  } catch (error) {
    try { await store.dispose(); }
    catch (cleanup) {
      throw new AggregateError([error, cleanup], `${failureDetail(error)} Database cleanup also failed.`);
    }
    throw error;
  }
  await store.dispose();
  checkConnection();
  return result;
}

async function readDatabaseIdentity(connection: PoolClient): Promise<DatabaseIdentity> {
  const result = await connection.query<DatabaseIdentity>(
    `SELECT pg_catalog.current_database() AS database, oid::text, current_user AS role, session_user AS login,
            NOT pg_catalog.pg_is_in_recovery() AS primary
       FROM pg_catalog.pg_database WHERE datname=pg_catalog.current_database()`);
  const identity = result.rows[0];
  if (identity === undefined) { throw new Error("Portal database identity is unavailable."); }
  return identity;
}

async function verifyDatabasePair(owner: PoolClient, runtime: PoolClient, deployment: DatabaseIdentity,
  login: DatabaseIdentity): Promise<void> {
  const mismatch = "Portal preparation and runtime require distinct roles on the same authoritative PostgreSQL primary.";
  if (!deployment.primary || !login.primary || deployment.database !== login.database || deployment.oid !== login.oid ||
      deployment.role === login.role || deployment.login === login.login) {
    throw new Error(mismatch);
  }

  // Advisory locks are database-local and the two-integer key space is separate from the schema lock.
  const nonce = randomBytes(8);
  const key = [nonce.readInt32BE(), nonce.readInt32BE(4)];
  const acquire = "SELECT pg_catalog.pg_try_advisory_xact_lock($1::integer,$2::integer) AS acquired";
  const held = await owner.query<{ acquired: boolean }>(acquire, key);
  if (held.rows[0]?.acquired !== true) { throw new Error("Could not establish portal database identity."); }
  await runtime.query("BEGIN READ ONLY");
  try {
    const probe = await runtime.query<{ acquired: boolean }>(acquire, key);
    if (probe.rows[0]?.acquired !== false) { throw new Error(mismatch); }
    await verifySessionRuntimeEndpoint(runtime);
  } finally {
    await runtime.query("ROLLBACK");
  }
}

async function prepare(client: PoolClient, selected: string, runtimeRole: string, requireExtension: boolean): Promise<void> {
  const { names, history } = await inspectSessionStructure(client, selected);
  const fresh = names.size === 0;
  if (fresh) {
    const sql = await readFile(new URL("../sql/001-sessions.sql", import.meta.url), "utf8");
    if (checksum(sql) !== initialSessionChecksum) { throw new Error("The packaged portal v1 installation content has changed."); }
    const namespace = await client.query<{ present: boolean }>(
      "SELECT EXISTS(SELECT 1 FROM pg_namespace WHERE nspname=$1) AS present", [selected]);
    if (!namespace.rows[0]?.present) { await client.query(`CREATE SCHEMA "${selected}"`); }
    await client.query(`SET LOCAL search_path TO "${selected}", pg_catalog`);
    await client.query(sql);
  }
  if (history.length === 0) {
    await client.query(`CREATE TABLE portal_schema_history (
      step text PRIMARY KEY, contract text NOT NULL, checksum text NOT NULL CHECK (checksum ~ '^[0-9a-f]{64}$'),
      provenance text NOT NULL CHECK (provenance IN ('installed','adopted','applied')),
      completed_at timestamptz NOT NULL DEFAULT clock_timestamp()
    )`);
    await recordSessionMigration(client, initialSessionStep, fresh ? "installed" : "adopted");
  }
  const hadExtension = names.has("session_metadata");
  if (requireExtension && !hadExtension) {
    await client.query(sessionExtensionSql);
  }
  if ((requireExtension || hadExtension) && !history.some(row => row.step === sessionExtension)) {
    await recordSessionMigration(client, sessionExtension, hadExtension ? "adopted" : "applied");
  }
  const role = `"${runtimeRole.replaceAll('"', '""')}"`;
  await client.query(`GRANT USAGE ON SCHEMA "${selected}" TO ${role};
    REVOKE ALL ON portal_schema_history FROM PUBLIC, ${role};
    GRANT SELECT ON portal_schema_version, portal_schema_history TO ${role};
    GRANT SELECT, INSERT, UPDATE, DELETE ON users,accounts,sessions,verification_token TO ${role}`);
  if (requireExtension || hadExtension) {
    await client.query(`GRANT SELECT ON session_metadata TO ${role}`);
  }
  await inspectSessionStructure(client, selected);
}
