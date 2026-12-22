// `npm run fixtures`: real answers of the demo panel (see README.md for how to start it) as typed files in src/fixtures.
import { writeFile } from "node:fs/promises";
import os from "node:os";
import path from "node:path";

const SCENARIOS = ["board", "noprojects"];
const backend = process.env.AIFLOW_PANEL_URL || "http://127.0.0.1:8766";

/** The demo names a folder in the home of the person who runs it: the fixtures are public. */
function withoutHome(value: unknown): unknown {
  if (typeof value === "string") return value.replaceAll(os.homedir(), "C:\\Users\\me");
  if (Array.isArray(value)) return value.map(withoutHome);
  if (value && typeof value === "object") return Object.fromEntries(Object.entries(value).map(([key, item]) => [key, withoutHome(item)]));
  return value;
}

for (const name of SCENARIOS) {
  const answer = await fetch(`${backend}/api/state`, { headers: { cookie: `aiflow_demo=${name}` } });
  if (!answer.ok) throw new Error(`${backend}/api/state: ${answer.status}`);
  const state = JSON.stringify(withoutHome(await answer.json()), null, 1);
  const file = path.join(import.meta.dirname, "..", "src", "fixtures", `${name}.ts`);
  await writeFile(
    file,
    `// Captured from the demo panel by \`npm run fixtures\`: do not edit.
import type { PanelState } from "../lib/types.ts";

export default ${state} satisfies PanelState as PanelState;
`,
  );
  console.log(`${path.basename(file)}: ${Math.round(state.length / 1024)} kB`);
}
