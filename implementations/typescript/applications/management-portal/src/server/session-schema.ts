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
  readonly contract: string;
  readonly checksum: string;
  readonly provenance: "installed" | "adopted" | "applied";
}

interface SessionStructure {
  readonly names: ReadonlySet<string>;
  readonly history: SessionHistory[];
}

export function checksum(sql: string): string {
  return createHash("sha256").update(sql.replaceAll("\r\n", "\n")).digest("hex");
}

export async function inspectSessionStructure(connection: SessionConnection, schema: string): Promise<SessionStructure> {
  const objects = await connection.query<{ relname: string; kind: string; durable: boolean; owned: boolean }>(
    `SELECT c.relname,c.relkind AS kind,c.relpersistence='p' AND NOT c.relrowsecurity AS durable,
        c.relowner=n.nspowner AS owned
      FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace
      WHERE n.nspname=$1 AND c.relkind IN ('r','p','v','m','S','f')`, [schema]);
  const known = new Set([...Object.keys(baseColumns), ...Object.keys(extraColumns)]);
  const names = new Set(objects.rows.map(row => row.relname));
  if (objects.rows.some(row => !row.durable || (known.has(row.relname) ? row.kind !== "r"
    : !row.owned || (row.kind !== "r" && row.kind !== "S")))) {
    throw new Error("The selected portal schema contains foreign or incompatible relations.");
  }
  if (names.size === 0) { return { names, history: [] }; }
  if (Object.keys(baseColumns).some(name => !names.has(name))) {
    throw new Error("The selected portal schema has incomplete session structures.");
  }
  const knownNames = [...names].filter(name => known.has(name));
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
      WHERE n.nspname=$1 AND c.relname=ANY($2) AND a.attnum>0 AND NOT a.attisdropped`, [schema, knownNames]);
  const keys = await connection.query<{ relation: string; member: string }>(
    `SELECT c.relname AS relation, pg_get_constraintdef(x.oid) AS member
      FROM pg_constraint x JOIN pg_class c ON c.oid=x.conrelid JOIN pg_namespace n ON n.oid=c.relnamespace
      WHERE n.nspname=$1 AND c.relname=ANY($2) AND x.convalidated
        AND (x.conindid=0 OR EXISTS (
          SELECT 1 FROM pg_index i WHERE i.indexrelid=x.conindid AND i.indisvalid AND i.indisready AND i.indislive))`,
    [schema, knownNames]);
  const requiredColumns: Record<string, string[]> = { ...baseColumns, ...extraColumns };
  assertMembers(requiredColumns, columns.rows, names);
  assertMembers({ ...baseKeys, ...extraKeys }, keys.rows, names);
  if (columns.rows.some(row => row.requires_input && !requiredColumns[row.relation]?.includes(row.member)) ||
      ["accounts", "sessions", "users"].some(table => !columns.rows.some(row =>
        row.relation === table && row.member === "id:uuid!" && row.initial === "gen_random_uuid()"))) {
    throw new Error("The portal column defaults or required insert fields are incompatible.");
  }
  const expectedChecks = [
    "CHECK (((provider)::text = 'cis-management'::text))", "CHECK (((type)::text = 'oauth'::text))",
    "CHECK ((octet_length(access_token) <= 16384))", "CHECK ((refresh_token IS NULL))", "CHECK ((id_token IS NULL))"
  ];
  const accountChecks = keys.rows.filter(row => row.relation === "accounts").map(row => row.member);
  if (expectedChecks.some(check => !accountChecks.includes(check))) {
    throw new Error("The required portal account and token storage checks are incompatible.");
  }
  const expiry = await connection.query<{ valid: boolean }>(
    `SELECT i.indisvalid AND i.indisready AND i.indislive AND i.indrelid='sessions'::regclass
            AND pg_get_indexdef(i.indexrelid,1,false)='expires' AND i.indnkeyatts=1 AND i.indpred IS NULL AS valid
       FROM pg_index i WHERE i.indexrelid=to_regclass('sessions_expiry')`);
  if (expiry.rows[0]?.valid !== true) { throw new Error("The portal session expiry index is incompatible."); }
  if (!names.has("portal_schema_history") && [...names].some(name => !known.has(name))) {
    throw new Error("The selected portal schema contains foreign or incompatible relations.");
  }
  const history = names.has("portal_schema_history") ? await readSessionHistory(connection, schema, names, known) : [];
  return { names, history };
}

function assertMembers(expected: Record<string, string[]>, actual: { relation: string; member: string }[], names: Set<string>): void {
  for (const [relation, members] of Object.entries(expected)) {
    if (names.has(relation) && members.some(member => !actual.some(row => row.relation === relation && row.member === member))) {
      throw new Error(`Required portal structure is incompatible in ${relation}.`);
    }
  }
}

async function readSessionHistory(connection: SessionConnection, schema: string, names: Set<string>,
  known: Set<string>): Promise<SessionHistory[]> {
  const trust = await connection.query<{ trusted: boolean }>(
    `SELECT c.relowner=n.nspowner
       AND NOT EXISTS (SELECT 1 FROM pg_trigger t WHERE t.tgrelid=c.oid AND NOT t.tgisinternal)
       AND NOT EXISTS (SELECT 1 FROM aclexplode(c.relacl) acl
                       WHERE acl.grantee<>c.relowner AND acl.privilege_type<>'SELECT')
       AND NOT EXISTS (SELECT 1 FROM pg_attribute a CROSS JOIN LATERAL aclexplode(a.attacl) acl
                       WHERE a.attrelid=c.oid AND acl.grantee<>c.relowner AND acl.privilege_type<>'SELECT') AS trusted
      FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace
      WHERE n.nspname=$1 AND c.relname='portal_schema_history'`, [schema]);
  if (trust.rows[0]?.trusted !== true) {
    throw new Error("The portal session migration history requires protected schema-owner provenance.");
  }
  const history = await connection.query<SessionHistory & { owned_relations: unknown }>(
    `SELECT step,checksum,provenance,contract,to_jsonb(h)->'owned_relations' AS owned_relations
      FROM portal_schema_history h ORDER BY step COLLATE "C"`);
  const initial = history.rows.find(row => row.step === initialSessionStep);
  const extension = history.rows.find(row => row.step === sessionExtension);
  if (initial?.checksum !== initialSessionChecksum || initial.owned_relations !== null ||
    (initial.provenance !== "installed" && initial.provenance !== "adopted") ||
    (extension !== undefined && (extension.checksum !== extensionChecksum || extension.owned_relations !== null ||
      (extension.provenance !== "applied" && extension.provenance !== "adopted") || !names.has("session_metadata")))) {
    throw new Error("The portal session migration history is inconsistent or incompatible.");
  }
  const declared = new Set<string>();
  const completed: SessionHistory[] = [];
  for (const row of history.rows) {
    const knownStep = row.step === initialSessionStep || row.step === sessionExtension;
    const number = /^([0-9]{3,8})-[a-z][a-z0-9]*(?:-[a-z0-9]+)*$/u.exec(row.step)?.[1];
    if (row.contract !== sessionContract || !/^[0-9a-f]{64}$/u.test(row.checksum) ||
        (!knownStep && (row.step.length > 128 || number === undefined || Number(number) < 3 || row.provenance !== "applied"))) {
      throw new Error("The portal session migration history is inconsistent or incompatible.");
    }
    if (row.owned_relations !== null) {
      if (!Array.isArray(row.owned_relations)) {
        throw new Error("The portal session extension declarations are invalid.");
      }
      for (const relation of row.owned_relations) {
        if (typeof relation !== "string" || known.has(relation) || declared.has(relation) || !names.has(relation)) {
          throw new Error("The portal session extension declarations are invalid.");
        }
        declared.add(relation);
      }
    }
    completed.push({ step: row.step, checksum: row.checksum, provenance: row.provenance, contract: row.contract });
  }
  if ([...names].some(name => !known.has(name) && !declared.has(name))) {
    throw new Error("The selected portal schema contains foreign or incompatible relations.");
  }
  return completed;
}

export async function recordSessionMigration(connection: PoolClient, step: string, provenance: SessionHistory["provenance"]): Promise<void> {
  const digest = step === initialSessionStep ? initialSessionChecksum : extensionChecksum;
  await connection.query("INSERT INTO portal_schema_history(step,contract,checksum,provenance) VALUES ($1,$2,$3,$4)",
    [step, sessionContract, digest, provenance]);
}

export async function verifySessionRuntime(pool: Pool, schema: string): Promise<SessionHistory[]> {
  const connection = await pool.connect();
  let discard = false;
  try {
    return await verifySessionRuntimeOnConnection(connection, schema);
  } catch (error) {
    discard = true;
    throw error;
  } finally {
    connection.release(discard);
  }
}

export async function verifySessionRuntimeOnConnection(connection: PoolClient, schema: string): Promise<SessionHistory[]> {
  try {
    await connection.query("BEGIN ISOLATION LEVEL REPEATABLE READ READ ONLY");
    await verifySessionRuntimeEndpoint(connection);
    const history = await inspectRuntimeAccess(connection, schema);
    await connection.query("COMMIT");
    return history;
  } catch (error) {
    await connection.query("ROLLBACK").catch(() => undefined);
    throw error;
  }
}

export async function verifySessionRuntimeEndpoint(connection: PoolClient): Promise<void> {
  const result = await connection.query<{ primary: boolean; writable_by_default: boolean }>(
    `SELECT NOT pg_catalog.pg_is_in_recovery() AS primary,
            pg_catalog.current_setting('default_transaction_read_only') = 'off' AS writable_by_default`);
  const endpoint = result.rows[0];
  if (endpoint?.primary !== true) {
    throw new Error("Portal runtime requires the authoritative PostgreSQL primary.");
  }
  if (!endpoint.writable_by_default) {
    throw new Error("Portal runtime requires read-write PostgreSQL transactions by default.");
  }
}

async function inspectRuntimeAccess(connection: PoolClient, schema: string): Promise<SessionHistory[]> {
  const { names, history } = await inspectSessionStructure(connection, schema);
  if (history.length === 0 || (names.has("session_metadata") && !history.some(row => row.step === sessionExtension))) {
    throw new Error("Prepare the portal session schema explicitly before startup.");
  }
  const access = await connection.query<{ allowed: boolean }>(
    `SELECT has_schema_privilege($1,'USAGE') AND NOT has_schema_privilege($1,'CREATE')
          AND has_table_privilege('portal_schema_history','SELECT')
          AND NOT has_table_privilege('portal_schema_history','INSERT,UPDATE,DELETE,TRUNCATE,TRIGGER')
          AND NOT has_any_column_privilege('portal_schema_history','INSERT,UPDATE')
          AND NOT EXISTS (SELECT 1 FROM pg_namespace n WHERE n.nspname=$1 AND pg_has_role(session_user,n.nspowner,'MEMBER'))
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
