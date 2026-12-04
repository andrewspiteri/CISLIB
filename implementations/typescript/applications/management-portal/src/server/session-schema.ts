import { createHash } from "node:crypto";
import type { Pool, PoolClient } from "pg";

type SessionConnection = Pool | PoolClient;

export const sessionContract = "portal.sessions.v1";
export const initialSessionStep = "001-sessions";
export const initialSessionChecksum = "3b7b5f9ec7ffc66085fa61f854e15ff6826e1a553af7b47655ea90e2e9c51ad2";
export const sessionExtension = "002-session-metadata";
export const sessionExtensionSql = `CREATE TABLE session_metadata (
  session_id uuid PRIMARY KEY REFERENCES sessions(id) ON DELETE CASCADE,
  last_seen_at timestamptz NULL
);`;
const extensionChecksum = checksum(sessionExtensionSql);
const baseColumns = {
  portal_schema_version: ["version:integer!"],
  users: ["id:uuid!", "name:character varying(256)", "email:character varying(320)", "emailVerified:timestamp with time zone", "image:text"],
  accounts: [
    "id:uuid!", "userId:uuid!", "provider:character varying(64)!", "type:character varying(16)!",
    "providerAccountId:character varying(80)!", "access_token:text", "expires_at:bigint", "refresh_token:text",
    "id_token:text", "scope:character varying(2048)", "session_state:character varying(512)", "token_type:character varying(32)"
  ],
  sessions: ["id:uuid!", "userId:uuid!", "expires:timestamp with time zone!", "sessionToken:character varying(255)!"],
  verification_token: ["identifier:text!", "token:text!", "expires:timestamp with time zone!"]
};
const extraColumns = {
  portal_schema_history: ["step:text!", "contract:text!", "checksum:text!", "provenance:text!", "completed_at:timestamp with time zone!"],
  session_metadata: ["session_id:uuid!", "last_seen_at:timestamp with time zone"]
};
const baseKeys = {
  portal_schema_version: ["PRIMARY KEY (version)"],
  users: ["PRIMARY KEY (id)", "UNIQUE (email)"],
  accounts: ["PRIMARY KEY (id)", 'UNIQUE (provider, "providerAccountId")',
    'FOREIGN KEY ("userId") REFERENCES users(id) ON DELETE CASCADE'],
  sessions: ["PRIMARY KEY (id)", 'UNIQUE ("sessionToken")', 'FOREIGN KEY ("userId") REFERENCES users(id) ON DELETE CASCADE'],
  verification_token: ["PRIMARY KEY (identifier, token)"]
};
const extraKeys = {
  portal_schema_history: ["PRIMARY KEY (step)"],
  session_metadata: ["PRIMARY KEY (session_id)", "FOREIGN KEY (session_id) REFERENCES sessions(id) ON DELETE CASCADE"]
};

export interface SessionHistory {
  readonly step: string;
  readonly checksum: string;
  readonly provenance: "installed" | "adopted" | "applied";
}

export function checksum(sql: string): string {
  return createHash("sha256").update(sql.replaceAll("\r\n", "\n")).digest("hex");
}

export async function inspectSessionStructure(connection: SessionConnection, schema: string): Promise<Set<string>> {
  const objects = await connection.query<{ relname: string; ordinary: boolean }>(
    `SELECT c.relname,c.relkind='r' AND c.relpersistence='p' AND NOT c.relrowsecurity AS ordinary
      FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace
      WHERE n.nspname=$1 AND c.relkind IN ('r','p','v','m','S','f') ORDER BY c.relname LIMIT 10`, [schema]);
  const allowed = new Set([...Object.keys(baseColumns), ...Object.keys(extraColumns)]);
  const names = new Set(objects.rows.map(row => row.relname));
  if (objects.rows.some(row => !row.ordinary || !allowed.has(row.relname))) {
    throw new Error("The selected portal schema contains foreign or incompatible relations.");
  }
  if (names.size === 0) { return names; }
  if (Object.keys(baseColumns).some(name => !names.has(name))) {
    throw new Error("The selected portal schema has incomplete session structures.");
  }
  const version = await connection.query<{ version: number; schema: string }>(
    "SELECT version,current_schema() AS schema FROM portal_schema_version LIMIT 2");
  if (version.rows.length !== 1 || version.rows[0]?.version !== 1 || version.rows[0]?.schema !== schema) {
    throw new Error("The portal session protocol marker is invalid.");
  }
  const columns = await connection.query<{ relation: string; member: string; requires_input: boolean; initial: string | null }>(
    `SELECT c.relname AS relation, a.attname || ':' || format_type(a.atttypid,a.atttypmod)
         || CASE WHEN a.attnotnull THEN '!' ELSE '' END AS member,
        a.attnotnull AND d.oid IS NULL AND a.attidentity='' AND a.attgenerated='' AS requires_input,
        pg_get_expr(d.adbin,d.adrelid) AS initial
      FROM pg_attribute a JOIN pg_class c ON c.oid=a.attrelid JOIN pg_namespace n ON n.oid=c.relnamespace
        LEFT JOIN pg_attrdef d ON d.adrelid=a.attrelid AND d.adnum=a.attnum
      WHERE n.nspname=$1 AND c.relname=ANY($2) AND a.attnum>0 AND NOT a.attisdropped`, [schema, [...names]]);
  const keys = await connection.query<{ relation: string; member: string }>(
    `SELECT c.relname AS relation, pg_get_constraintdef(x.oid) AS member
      FROM pg_constraint x JOIN pg_class c ON c.oid=x.conrelid JOIN pg_namespace n ON n.oid=c.relnamespace
      WHERE n.nspname=$1 AND c.relname=ANY($2) AND x.convalidated`, [schema, [...names]]);
  const requiredColumns: Record<string, string[]> = { ...baseColumns, ...extraColumns };
  assertMembers(requiredColumns, columns.rows, names);
  assertMembers({ ...baseKeys, ...extraKeys }, keys.rows, names);
  if (columns.rows.some(row => row.requires_input && !requiredColumns[row.relation]?.includes(row.member)) ||
      ["accounts", "sessions", "users"].some(table => !columns.rows.some(row =>
        row.relation === table && row.member === "id:uuid!" && row.initial === "gen_random_uuid()"))) {
    throw new Error("The portal column defaults or required insert fields are incompatible.");
  }
  const expectedChecks = [
    "CHECKprovider='cis-management'", "CHECKtype='oauth'", "CHECKoctet_lengthaccess_token<=16384",
    "CHECKrefresh_tokenISNULL", "CHECKid_tokenISNULL"
  ];
  const accountChecks = keys.rows.filter(row => row.relation === "accounts")
    .map(row => row.member.replaceAll("::text", "").replace(/[()\s]/gu, ""));
  if (expectedChecks.some(check => !accountChecks.includes(check))) {
    throw new Error("The required portal account and token storage checks are incompatible.");
  }
  const expiry = await connection.query<{ valid: boolean }>(
    `SELECT i.indisvalid AND i.indisready AND i.indislive AND i.indrelid='sessions'::regclass
            AND pg_get_indexdef(i.indexrelid,1,false)='expires' AND i.indnkeyatts=1 AND i.indpred IS NULL AS valid
       FROM pg_index i WHERE i.indexrelid=to_regclass('sessions_expiry')`);
  if (expiry.rows[0]?.valid !== true) { throw new Error("The portal session expiry index is incompatible."); }
  return names;
}

function assertMembers(expected: Record<string, string[]>, actual: { relation: string; member: string }[], names: Set<string>): void {
  for (const [relation, members] of Object.entries(expected)) {
    if (names.has(relation) && members.some(member => !actual.some(row => row.relation === relation && row.member === member))) {
      throw new Error(`Required portal structure is incompatible in ${relation}.`);
    }
  }
}

export async function readSessionHistory(connection: SessionConnection, names: Set<string>): Promise<SessionHistory[]> {
  if (!names.has("portal_schema_history")) { return []; }
  const history = await connection.query<SessionHistory & { contract: string }>(
    "SELECT step,checksum,provenance,contract FROM portal_schema_history ORDER BY step LIMIT 3");
  const initial = history.rows[0];
  const extension = history.rows[1];
  if (history.rows.length > 2 || history.rows.some(row => row.contract !== sessionContract)
    || initial?.step !== initialSessionStep || initial.checksum !== initialSessionChecksum ||
    (initial.provenance !== "installed" && initial.provenance !== "adopted") ||
    (extension !== undefined && (extension.step !== sessionExtension || extension.checksum !== extensionChecksum ||
      (extension.provenance !== "applied" && extension.provenance !== "adopted") || !names.has("session_metadata")))) {
    throw new Error("The portal session migration history is inconsistent or incompatible.");
  }
  return history.rows;
}

export async function recordSessionMigration(connection: PoolClient, step: string, provenance: SessionHistory["provenance"]): Promise<void> {
  const digest = step === initialSessionStep ? initialSessionChecksum : extensionChecksum;
  await connection.query("INSERT INTO portal_schema_history(step,contract,checksum,provenance) VALUES ($1,$2,$3,$4)",
    [step, sessionContract, digest, provenance]);
}

export async function verifySessionRuntime(connection: SessionConnection, schema: string): Promise<SessionHistory[]> {
  const names = await inspectSessionStructure(connection, schema);
  const history = await readSessionHistory(connection, names);
  if (history.length === 0 || (names.has("session_metadata") && history.length !== 2)) {
    throw new Error("Prepare the portal session schema explicitly before startup.");
  }
  const access = await connection.query<{ allowed: boolean }>(
    `SELECT has_schema_privilege($1,'USAGE') AND NOT has_schema_privilege($1,'CREATE')
          AND has_table_privilege('portal_schema_history','SELECT')
          AND NOT has_table_privilege('portal_schema_history','INSERT,UPDATE,DELETE,TRUNCATE,TRIGGER')
          AND NOT EXISTS (
              SELECT 1 FROM unnest(ARRAY['users','accounts','sessions','verification_token']) AS t(relation)
              CROSS JOIN unnest(ARRAY['SELECT','INSERT','UPDATE','DELETE']) AS p(privilege)
              WHERE NOT has_table_privilege(t.relation,p.privilege))
          AND ($2=false OR has_table_privilege(to_regclass('session_metadata'),'SELECT')) AS allowed`,
    [schema, names.has("session_metadata")]);
  if (access.rows[0]?.allowed !== true) {
    throw new Error("The portal runtime role lacks required session access or can modify migration history.");
  }
  return history;
}
