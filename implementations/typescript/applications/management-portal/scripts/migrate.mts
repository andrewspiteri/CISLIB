import { readFile } from "node:fs/promises";
import { captureStoreConfig } from "../src/server/config.ts";
import { createSessionStore } from "../src/server/store.ts";
import type { PoolClient } from "pg";
import {
  checksum, initialSessionChecksum, initialSessionStep, inspectSessionStructure, readSessionHistory,
  recordSessionMigration, sessionContract, sessionExtension, sessionExtensionSql, verifySessionRuntime
} from "../src/server/session-schema.ts";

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
  schema = runtimeConfig.databaseSchema;
  const runtime = createSessionStore(runtimeConfig);
  try {
    const runtimeId = await runtime.pool.query(databaseIdentitySql());
    const login = runtimeId.rows[0];
    database = login.database;
    if (!status) {
      const ownerConfig = captureStoreConfig({
        ...process.env, CIS_PORTAL_SESSION_DATABASE: process.env.CIS_PORTAL_MIGRATION_DATABASE
      });
      const owner = createSessionStore(ownerConfig);
      try {
        phase = "credentials";
        const ownerId = await owner.pool.query(databaseIdentitySql());
        const deployment = ownerId.rows[0];
        if (deployment.database !== login.database || deployment.oid !== login.oid || deployment.address !== login.address ||
            deployment.port !== login.port || deployment.role === login.role) {
          throw new Error("Portal preparation and runtime require distinct roles on the same database.");
        }
        phase = "preparation";
        const client = await owner.pool.connect();
        try {
          await client.query("BEGIN");
          await client.query("SET LOCAL lock_timeout='1500ms'");
          await client.query("SELECT pg_advisory_xact_lock(hashtext($1))", [`cislib.portal.schema:${schema}`]);
          await prepare(client, schema, login.role, includeExtension);
          phase = "commit";
          unresolved = true;
          await client.query("COMMIT");
          unresolved = false;
        } catch (error) {
          await client.query("ROLLBACK").catch(() => undefined);
          if (!unresolved) { throw error; }
        } finally {
          client.release();
        }
      } finally {
        await owner.dispose();
      }
    }
    phase = "runtime verification";
    const history = await verifySessionRuntime(runtime.pool, schema);
    if (includeExtension && !history.some(row => row.step === sessionExtension)) {
      throw new Error("The release requires the portal session metadata extension.");
    }
    console.log(JSON.stringify({ target, database, schema, contract: sessionContract, outcome: "succeeded", history,
      ...(unresolved ? { observation: "Fresh runtime verification confirmed the target after a lost commit acknowledgement." } : {}) }));
  } finally {
    await runtime.dispose();
  }
} catch (error) {
  const driverError = error !== null && typeof error === "object" && "code" in error;
  const detail = !driverError && error instanceof Error ? error.message
    : driverError && typeof error.code === "string" && /^[A-Z0-9]{5}$/u.test(error.code)
      ? `PostgreSQL SQLSTATE ${error.code}.` : "Database operation did not settle successfully.";
  console.error(JSON.stringify({ target: /^[a-zA-Z0-9._-]{1,160}$/u.test(target) ? target : undefined,
    contract: sessionContract, database, schema, phase, detail,
    outcome: unresolved ? "unresolved" : "failed", next: "Correct the prerequisite and rerun the same preparation." }));
  process.exitCode = 1;
}

function databaseIdentitySql(): string {
  return `SELECT current_database() AS database, oid::text, coalesce(inet_server_addr()::text,'') AS address,
                 coalesce(inet_server_port(),0) AS port,current_user AS role
            FROM pg_database WHERE datname=current_database()`;
}

async function prepare(client: PoolClient, selected: string, runtimeRole: string, requireExtension: boolean): Promise<void> {
  const names = await inspectSessionStructure(client, selected);
  const history = await readSessionHistory(client, names);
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
  const verified = await inspectSessionStructure(client, selected);
  await readSessionHistory(client, verified);
}
