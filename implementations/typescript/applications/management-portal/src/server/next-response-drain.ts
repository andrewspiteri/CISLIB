import { createHash, randomUUID } from "node:crypto";
import { readFile, rename, unlink, writeFile } from "node:fs/promises";
import { createRequire } from "node:module";
import { dirname, join } from "node:path";

// Exact corrections for the pinned framework's shared and bundled response
// owners. Unknown versions/bytes fail closed; no fuzzy patch or runtime upgrade.
const require = createRequire(import.meta.url);
const manifest = require.resolve("next/package.json");
interface PinnedCorrection {
  readonly path: string;
  readonly originalSha: string;
  readonly correctedSha: string;
  readonly before: string;
  readonly after: string;
}
const pipeBefore = "    res.once('finish', ()=>{";
const pipeAfter = "    // An unfinished native close must also release an in-flight writer.close.\n    // The existing response AbortController preserves its aborted outcome.\n    res.once('close', ()=>{\n        finished.resolve();\n    });\n    res.once('finish', ()=>{";
const corrections: readonly PinnedCorrection[] = [
  {
    path: "dist/server/pipe-readable.js",
    originalSha: "bedc0f8cafeb73b6e48dcfd509ca21b42b9b2a5234aa7925a2283185ae486d07",
    correctedSha: "a41ad25a8622cf75beec29c1f62a265aad76da33c12f23d9f049d7db6b1d28b2",
    before: pipeBefore,
    after: pipeAfter
  },
  {
    path: "dist/esm/server/pipe-readable.js",
    originalSha: "d9c65e03222acac1a6ab146a36d2dcae8a12c0040a343b9f4c397a01c14a96c6",
    correctedSha: "af9cda3db231c9e0e0ff363b3db7a72129ff336983c5655dd80b3acf6aed2936",
    before: pipeBefore,
    after: pipeAfter
  },
  {
    path: "dist/compiled/next-server/app-page.runtime.prod.js",
    originalSha: "f2b9bc71da6c8b3c5b12c0e87d4e41616bb97d640a94832b2fae1f9da4b42a34",
    correctedSha: "e85ef370bcb3f4f3f08cc709bab7d8d87afb4bcd9265216cde05d02dd9ccc80c",
    before: "return e.once(\"finish\",()=>{s.resolve()}),new WritableStream",
    after: "return e.once(\"close\",()=>{s.resolve()}),e.once(\"finish\",()=>{s.resolve()}),new WritableStream"
  },
  {
    path: "dist/compiled/next-server/app-route.runtime.prod.js",
    originalSha: "95d5e4846badadba5954f2a86745d657314014b16924415534df12617fb2e2d0",
    correctedSha: "e8b6ff78e1a1d9271e07b6f2e98e62f6545ebfaa384a95be9c368f1e75b478f7",
    before: "return e.once(\"finish\",()=>{a.resolve()}),new WritableStream",
    after: "return e.once(\"close\",()=>{a.resolve()}),e.once(\"finish\",()=>{a.resolve()}),new WritableStream"
  },
  {
    path: "dist/server/serve-static.js",
    originalSha: "4c096633e79550acc528759680da9103092330eb86c6d4732131f7998d69ae13",
    correctedSha: "ef74821fbde3daf60871d35f0fc9ca15495ee5226bb101e396649a90cdec3a7a",
    before: staticBefore("(0, _send.default)"),
    after: staticAfter("(0, _send.default)")
  },
  {
    path: "dist/esm/server/serve-static.js",
    originalSha: "23f94bc491d0629907499557d48c284ac1bd049da98567699f7f8c7bffe8dbcf",
    correctedSha: "54a6131db9ff086dd9a5dd1f7e5e5e54e3f715c10799595806e1b2ba759d5231",
    before: staticBefore("send"),
    after: staticAfter("send")
  }
];

/** Build-time only; preserve producers, original errors and actual native stream closure. */
export async function prepareNextResponseDrain(): Promise<void> {
  const sources = await readPinnedSources();
  const pending: { path: string; bytes: Buffer }[] = [];
  // Validate every input and output before replacing any dependency file.
  for (const { correction, path, bytes } of sources) {
    const current = sha(bytes);
    if (current === correction.correctedSha) { continue; }
    if (current !== correction.originalSha) {
      throw new Error("The pinned Next response source is not the reviewed candidate.");
    }
    const text = new TextDecoder("utf-8", { fatal: true }).decode(bytes);
    if (text.split(correction.before).length !== 2) {
      throw new Error("The pinned Next response correction is unavailable.");
    }
    const corrected = Buffer.from(text.replace(correction.before, correction.after), "utf8");
    if (sha(corrected) !== correction.correctedSha) {
      throw new Error("The Next response correction did not match its reviewed bytes.");
    }
    pending.push({ path, bytes: corrected });
  }
  for (const { path, bytes } of pending) {
    await replacePinnedSource(path, bytes);
  }
  await requireNextResponseDrain();
}

/** Startup verifies only: deployed dependencies may remain read-only. */
export async function requireNextResponseDrain(): Promise<void> {
  for (const { correction, bytes } of await readPinnedSources()) {
    if (sha(bytes) !== correction.correctedSha) {
      throw new Error("Build the portal to prepare its pinned Next response-close corrections.");
    }
  }
}
async function readPinnedSources(): Promise<{ correction: PinnedCorrection; path: string; bytes: Buffer }[]> {
  const value: unknown = JSON.parse(await readFile(manifest, "utf8"));
  if (typeof value !== "object" || value === null || !("version" in value) || value.version !== "16.4.6") {
    throw new Error("The portal requires its reviewed Next version.");
  }
  return await Promise.all(corrections.map(async correction => {
    const path = join(dirname(manifest), correction.path);
    return { correction, path, bytes: await readFile(path) };
  }));
}
async function replacePinnedSource(path: string, bytes: Buffer): Promise<void> {
  const temporary = path + ".cis-response-drain-" + randomUUID() + ".tmp";
  let originalError: unknown;
  try {
    await writeFile(temporary, bytes, { flag: "wx" });
    await rename(temporary, path);
  } catch (error) { originalError = error; throw error; }
  finally {
    try { await unlink(temporary); }
    catch (error) {
      if (typeof error !== "object" || error === null || !("code" in error) || error.code !== "ENOENT") {
        throw originalError === undefined ? error : new AggregateError([originalError, error], "Next correction and temporary-file cleanup failed.");
      }
    }
  }
}

// send emits file before its synchronous response/source decision. Waiting for
// that decision also covers an abort which precedes the asynchronous stat.
function staticBefore(sender: string): string {
  return `    return new Promise((resolve, reject)=>{
        ${sender}(req, path, opts).on('directory', ()=>{
            // We don't allow directories to be read.
            const err = new Error('No directory access');
            err.code = 'ENOENT';
            reject(err);
        }).on('error', reject).pipe(res).on('finish', resolve);
    });`;
}
function staticAfter(sender: string): string {
  return `    return new Promise((resolve, reject)=>{
        let source;
        let sourceClosed = true;
        let sourceDecided = false;
        let responseFinished = res.writableFinished;
        let responseClosed = res.closed;
        let failure;
        let settled = false;
        function settle() {
            if (settled || !sourceDecided || !sourceClosed) return;
            if (failure) {
                settled = true;
                reject(failure);
            } else if (responseFinished || responseClosed) {
                settled = true;
                resolve();
            }
        }
        function fail(error) {
            failure ??= error;
            sourceDecided = true;
            if (source) source.destroy();
            settle();
        }
        const sender = ${sender}(req, path, opts);
        sender.on('directory', ()=>{
            const err = new Error('No directory access');
            err.code = 'ENOENT';
            fail(err);
        });
        sender.on('error', fail);
        sender.on('file', ()=>{
            // send creates its source synchronously after this event. HEAD and
            // conditional responses instead finish without opening a file.
            queueMicrotask(()=>{
                sourceDecided = true;
                settle();
            });
        });
        sender.on('stream', (stream)=>{
            source = stream;
            sourceClosed = stream.closed;
            stream.once('close', ()=>{
                sourceClosed = true;
                settle();
            });
            // The response can close while send is still awaiting its stat.
            // A subsequently created source must also actually close.
            if (responseClosed || res.destroyed) stream.destroy();
        });
        res.once('finish', ()=>{
            responseFinished = true;
            settle();
        });
        res.once('close', ()=>{
            responseClosed = true;
            if (source) source.destroy();
            settle();
        });
        sender.pipe(res);
    });`;
}
function sha(value: Uint8Array): string { return createHash("sha256").update(value).digest("hex"); }
