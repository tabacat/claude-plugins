// `npm run fixtures`: real answers of the demo panel (see README.md for how to start it) as typed files in src/fixtures.
import { writeFile } from "node:fs/promises";
import os from "node:os";
import path from "node:path";
import type { PanelState } from "../src/lib/types.ts";

const SCENARIOS = ["board", "console", "noprojects", "rows"];
/** The board with a goal in each of its states: only the project with the goal, the others are those of "board". */
const GOALS = ["goal", "goalhuman", "goalout", "goaldeciding", "goalreached"];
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

function onlyGoal(state: PanelState): PanelState {
  const projects = state.projects.filter((project) => project.tasks?.some((task) => task.goal_info));
  if (!projects.length) throw new Error("the demo has no goal in this scenario");
  return { ...state, limits: null, project_groups: [], projects: projects.map((project) => ({ ...project, events: [], stats: null })) };
}

async function ask(url: string, headers: Record<string, string>): Promise<Response> {
  const answer = await fetch(backend + url, { headers });
  if (!answer.ok) throw new Error(`${backend}${url}: ${answer.status}`);
  return answer;
}

/** Writes an answer as a module whose default export has the type `type` of the module `from`. */
async function capture(name: string, answer: unknown, type: string, from: string): Promise<void> {
  const text = JSON.stringify(withoutHome(answer), null, 1);
  await writeFile(
    path.join(import.meta.dirname, "..", "src", "fixtures", `${name}.ts`),
    `// Captured from the demo panel by \`npm run fixtures\`: do not edit.
import type { ${type} } from "${from}";

export default ${text} satisfies ${type} as ${type};
`,
  );
  console.log(`${name}.ts: ${Math.round(text.length / 1024)} kB`);
}

for (const name of [...SCENARIOS, ...GOALS]) {
  const state = (await (await ask("/api/state", { cookie: `aiflow_demo=${name}` })).json()) as PanelState;
  await capture(name, GOALS.includes(name) ? onlyGoal(state) : state, "PanelState", "../lib/types.ts");
}

const cookie = "aiflow_demo=console";
const token = (await (await ask("/", { cookie })).text()).match(/"aiflow-token" content="([^"]*)"/)?.[1] ?? "";
const history = await ask(`/api/session/${CHAT}/history`, { cookie, "X-Aiflow-Token": token });
await capture("chat", await history.json(), "History", "../sections/console/chat/types.ts");
