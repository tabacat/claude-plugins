// `npm run fixtures`: real answers of the demo panel (see README.md for how to start it) as typed files in src/fixtures.
import { writeFile } from "node:fs/promises";
import os from "node:os";
import path from "node:path";

const SCENARIOS = ["board", "console", "noprojects"];
/** The chat of the scenario "console". */
const CHAT = "opencode-5e1a2b3c";
const backend = process.env.AIFLOW_PANEL_URL || "http://127.0.0.1:8766";

/** The demo names a folder in the home of the person who runs it: the fixtures are public. */
function withoutHome(value: unknown): unknown {
  if (typeof value === "string") return value.replaceAll(os.homedir(), "C:\\Users\\me");
  if (Array.isArray(value)) return value.map(withoutHome);
  if (value && typeof value === "object") return Object.fromEntries(Object.entries(value).map(([key, item]) => [key, withoutHome(item)]));
  return value;
}

async function ask(url: string, headers: Record<string, string>): Promise<Response> {
  const answer = await fetch(backend + url, { headers });
  if (!answer.ok) throw new Error(`${backend}${url}: ${answer.status}`);
  return answer;
}

/** Writes an answer as a module whose default export has the type `type` of the module `from`. */
async function capture(name: string, answer: Response, type: string, from: string): Promise<void> {
  const text = JSON.stringify(withoutHome(await answer.json()), null, 1);
  await writeFile(
    path.join(import.meta.dirname, "..", "src", "fixtures", `${name}.ts`),
    `// Captured from the demo panel by \`npm run fixtures\`: do not edit.
import type { ${type} } from "${from}";

export default ${text} satisfies ${type} as ${type};
`,
  );
  console.log(`${name}.ts: ${Math.round(text.length / 1024)} kB`);
}

for (const name of SCENARIOS) await capture(name, await ask("/api/state", { cookie: `aiflow_demo=${name}` }), "PanelState", "../lib/types.ts");

const cookie = "aiflow_demo=console";
const token = (await (await ask("/", { cookie })).text()).match(/"aiflow-token" content="([^"]*)"/)?.[1] ?? "";
await capture("chat", await ask(`/api/session/${CHAT}/history`, { cookie, "X-Aiflow-Token": token }), "History", "../sections/console/chat/types.ts");
