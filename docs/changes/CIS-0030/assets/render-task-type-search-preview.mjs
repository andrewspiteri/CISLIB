// Synthetic design review only. No portal, provider or application state is changed.
import { createHash } from "node:crypto";
import { readFileSync, writeFileSync } from "node:fs";
import { createRequire } from "node:module";
import path from "node:path";
import { fileURLToPath } from "node:url";

const directory = path.dirname(fileURLToPath(import.meta.url));
const modules = process.env.CIS_SHARP_NODE_MODULES;
if (!modules) { throw new Error("Select the existing pinned design runtime."); }
const sharp = createRequire(path.join(modules, "..", "cis-design-runtime.cjs"))("sharp");
const sha = value => createHash("sha256").update(value).digest("hex");
const fontSource = readFileSync(path.join(directory, "render-rm09-ux-r09-screens.mjs"), "utf8");
const font = /const embeddedFontBase64 = "([A-Za-z0-9+/=]+)";/.exec(fontSource)?.[1];
const fontSha = "4989b125924991b90d05b2d16e0e388c48f7d5bb8b30539bbf9c755278d0ccaf";
if (!font || sha(Buffer.from(font, "base64")) !== fontSha) { throw new Error("Retain the verified Inter font."); }
const fontPath = path.join(modules, "..", "fonts", "InterVariable.ttf");
if (sha(readFileSync(fontPath)) !== fontSha) { throw new Error("Design runtime font mismatch."); }
await sharp({ text: { text: "CIS", fontfile: fontPath, font: "Inter Variable", rgba: true } }).png().toBuffer();

const c = { ink: "#0F172A", text: "#334155", muted: "#64748B", border: "#CBD5E1", blue: "#2563EB", soft: "#F8FAFC", white: "#FFFFFF" };
const esc = value => String(value).replaceAll("&", "&amp;").replaceAll("<", "&lt;").replaceAll('"', "&quot;");
const rect = (x, y, w, h, fill = c.white, stroke = c.border, radius = 7) => `<rect x="${x}" y="${y}" width="${w}" height="${h}" rx="${radius}" fill="${fill}" stroke="${stroke}"/>`;
const text = (value, x, y, size = 15, color = c.text, weight = 400) => `<text x="${x}" y="${y}" font-family="Inter Variable" font-size="${size}" font-weight="${weight}" fill="${color}">${esc(value)}</text>`;
const line = (x1, y, x2, color = c.border) => `<path d="M ${x1} ${y} H ${x2}" stroke="${color}"/>`;
const field = (label, value, x, y, w, combo = false) => text(label, x, y - 13, 14, c.ink, 550) + rect(x, y, w, 44) + text(value, x + 15, y + 28) + (combo ? text("⌄", x + w - 27, y + 27, 18, c.muted) : "");
const button = (label, x, y, w, primary = false) => rect(x, y, w, 42, primary ? c.blue : c.white, primary ? c.blue : c.border) + text(label, x + 19, y + 27, 14, primary ? c.white : c.text, 550);

function content(mode) {
  const job = mode === "job";
  let out = text("Applications  /  Country Services  /  Scheduled Tasks", 248, 132, 13, c.muted)
    + text("New Scheduled Task", 248, 183, 30, c.ink, 650)
    + text("Country Services · Development", 248, 213, 15, c.muted)
    + rect(248, 248, 1304, 648)
    + field("Task name", "Morning cache refresh", 280, 300, 970)
    + rect(1290, 312, 18, 18, c.blue, c.blue, 3) + text("✓", 1293, 327, 14, c.white, 650) + text("Enabled", 1318, 328, 15, c.ink)
    + field("Trigger type", mode === "search" ? "sched" : "Schedule trigger", 280, 399, 600, true)
    + field("Job", "Refresh country cache", 920, 399, 600, true)
    + text("Published by Central Management", 280, 468, 12, c.muted)
    + text("Country Services · Catalogue maintenance", 920, 468, 12, c.muted)
    + text("Trigger", 280, 529, 15, job ? c.muted : c.blue, 600)
    + text("Job", 393, 529, 15, job ? c.blue : c.muted, 600)
    + line(280, 549, 1520)
    + line(job ? 390 : 280, 549, job ? 431 : 341, c.blue);
  if (job) {
    out += field("Work target", "country-cache", 280, 604, 600)
      + text("Runs targeting this cache share the same execution lock.", 280, 672, 12, c.muted)
      + field("Reason", "Morning catalogue refresh", 280, 714, 600)
      + field("Execution timeout", "30 seconds", 920, 714, 600, true)
      + text("Passed to this Job for each run.", 280, 782, 12, c.muted)
      + text("Saved Job settings", 920, 782, 12, c.muted)
      + line(280, 815, 1520)
      + text("›  Advanced execution", 280, 850, 15, c.text, 550)
      + text("Event-field mapping, locking options and retries · Retries off", 510, 850, 12, c.muted);
  } else {
    out += text("Calendar schedule", 280, 593, 20, c.ink, 600)
      + text("Create a new schedule for this task", 280, 620, 13, c.muted)
      + text("Use an existing shared schedule", 1263, 620, 12, c.blue)
      + button("Daily", 280, 642, 85) + rect(371, 642, 95, 42, "#EFF6FF", c.blue) + text("Weekly", 389, 669, 14, c.blue, 600)
      + button("Fixed delay", 472, 642, 140);
    ["Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun"].forEach((day, i) => {
      const x = 670 + i * 100;
      out += rect(x, 653, 18, 18, i < 5 ? c.blue : c.white, i < 5 ? c.blue : c.border, 3)
        + (i < 5 ? text("✓", x + 3, 668, 14, c.white, 650) : "") + text(day, x + 27, 668, 14);
    });
    out += field("Local time", "09:00", 280, 731, 300)
      + field("Time zone", "Europe/Malta", 620, 731, 520, true)
      + field("Missed runs", "Skip missed runs", 280, 823, 600, true);
  }
  out += button("Cancel", 1248, 925, 110) + button("Preview task", 1374, 925, 178, true)
    + text("Preview validates the complete task before saving.", 248, 952, 12, c.muted);
  if (mode === "search") {
    out += rect(280, 449, 600, 140, c.white, c.blue)
      + rect(288, 457, 584, 82, "#EFF6FF", "#EFF6FF", 5)
      + text("Schedule trigger", 304, 487, 16, c.ink, 600)
      + text("Central Management · Calendar", 304, 516, 13, c.muted)
      + text("1 matching type · Search also matches publisher names", 304, 568, 12, c.muted);
  }
  return out;
}
function svg(mode) {
  return `<svg xmlns="http://www.w3.org/2000/svg" width="1600" height="1000"><defs><style>@font-face{font-family:'Inter Variable';src:url(data:font/ttf;base64,${font}) format('truetype');}</style></defs>`
    + rect(0, 0, 1600, 1000, c.soft, c.soft, 0) + rect(0, 0, 200, 1000, c.ink, c.ink, 0)
    + text("CIS", 24, 50, 28, c.white, 650) + text("Management", 24, 79, 16, "#CBD5E1")
    + rect(16, 133, 168, 44, "#1E293B", "#1E293B") + text("Applications", 34, 161, 14, c.white, 600)
    + text("Design preview", 24, 965, 12, "#94A3B8") + rect(200, 0, 1400, 88, c.white, c.border, 0)
    + text("Management", 248, 51, 17, c.text, 600) + text("SYNTHETIC DESIGN PREVIEW", 1339, 50, 11, c.muted, 550)
    + content(mode) + "</svg>";
}
const frames = [];
for (const mode of ["trigger", "search", "job"]) {
  const name = `task-type-${mode}-preview.png`;
  const output = path.join(directory, name);
  await sharp(Buffer.from(svg(mode))).png().toFile(output);
  const info = await sharp(output).metadata();
  const stats = await sharp(output).stats();
  if (info.width !== 1600 || info.height !== 1000 || stats.channels.every(channel => channel.stdev === 0)) { throw new Error("Invalid design output."); }
  frames.push({ path: name, width: info.width, height: info.height, bytes: readFileSync(output).length, sha256: sha(readFileSync(output)) });
}
writeFileSync(path.join(directory, "task-type-preview-manifest.json"), JSON.stringify({ synthetic: true, status: "PausedForReview; no production implementation", rendererSha256: sha(readFileSync(fileURLToPath(import.meta.url))), fontSha256: fontSha, runtime: { node: process.version, sharp: sharp.versions.sharp, libvips: sharp.versions.vips }, frames }, null, 2));
console.log(JSON.stringify({ synthetic: true, frames: frames.length, width: 1600, height: 1000 }));
