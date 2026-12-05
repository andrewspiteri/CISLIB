import { spawn, type ChildProcess } from "node:child_process";
import { once } from "node:events";
import { fileURLToPath } from "node:url";

let active: ChildProcess | undefined;
let interrupted = false;
const stop = (signal: NodeJS.Signals) => {
  interrupted = true;
  active?.kill(signal);
};
process.on("SIGINT", stop);
process.on("SIGTERM", stop);

async function run(path: string, environment: NodeJS.ProcessEnv, arguments_: string[]): Promise<number> {
  active = spawn(process.execPath, [fileURLToPath(new URL(path, import.meta.url)), ...arguments_], {
    stdio: "inherit", env: environment
  });
  const [code] = await once(active, "close") as [number | null];
  active = undefined;
  return code ?? 1;
}

try {
  const release = process.env.CIS_PORTAL_RELEASE;
  if (!release || !/^[a-zA-Z0-9._-]{1,160}$/u.test(release)) {
    throw new Error("Provide the portal artifact release ID in CIS_PORTAL_RELEASE.");
  }
  const result = await run("./migrate.mts", process.env, process.argv.slice(2));
  if (result === 0 && !interrupted && !process.argv.includes("--status")) {
    const runtime = { ...process.env };
    delete runtime.CIS_PORTAL_MIGRATION_DATABASE;
    process.exitCode = await run("../server.mts", runtime, []);
  } else {
    process.exitCode = interrupted ? 1 : result;
  }
} finally {
  process.off("SIGINT", stop);
  process.off("SIGTERM", stop);
}
