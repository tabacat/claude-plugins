// The last step of `npm run build`: the built page keeps its contract with the backend (placeholders, CSP).
import { readdir, readFile } from "node:fs/promises";
import path from "node:path";
import { NONCE, PLACEHOLDERS } from "../dev/page.ts";

/** What breaks the page under the backend's CSP or loses a value of the backend; empty when nothing does. */
export function pageProblems(html: string): string[] {
  const problems = PLACEHOLDERS.filter((name) => !html.includes(name)).map((name) => `the page has no ${name}`);
  const scripts = [...html.matchAll(/<script\b([^>]*)>([\s\S]*?)<\/script>/gi)];
  if (!scripts.length) problems.push("the page has no script");
  for (const [tag, attributes = "", text = ""] of scripts) {
    const shown = tag.slice(0, 120);
    if (!attributes.includes(`nonce="${NONCE}"`)) problems.push(`a script without the nonce: ${shown}`);
    if (!/\ssrc=/.test(attributes) || text.trim()) problems.push(`an inline script: ${shown}`);
  }
  for (const [tag] of html.matchAll(/<[a-z][^>]*\son[a-z]+\s*=[^>]*>/gi)) problems.push(`an inline handler: ${tag.slice(0, 120)}`);
  return problems;
}

export const usesEval = (code: string): boolean => /(?<![\w$.])eval\s*\(|\bnew\s+Function\s*\(/.test(code);

async function main(): Promise<void> {
  const dist = path.join(import.meta.dirname, "..", "dist");
  const problems = pageProblems(await readFile(path.join(dist, "index.html"), "utf8"));
  for (const file of await readdir(dist, { recursive: true }))
    if (file.endsWith(".js") && usesEval(await readFile(path.join(dist, file), "utf8"))) problems.push(`eval in ${file}`);
  if (problems.length) {
    console.error(`dist/index.html:\n${problems.map((problem) => `  ${problem}`).join("\n")}`);
    process.exitCode = 1;
  } else console.log("dist/index.html: placeholders and CSP are fine");
}

if (import.meta.main) await main();
