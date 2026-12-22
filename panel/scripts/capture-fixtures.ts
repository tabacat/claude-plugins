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
const HEAD = "// Captured from the demo panel by `npm run fixtures`: do not edit.\n";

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

async function ask(scenario: string, url: string, init: RequestInit = {}): Promise<unknown> {
  const answer = await fetch(backend + url, { ...init, headers: { ...init.headers, cookie: `aiflow_demo=${scenario}` } });
  if (!answer.ok) throw new Error(`${url}: ${answer.status} ${await answer.text()}`);
  return withoutHome(await answer.json());
}

async function save(name: string, text: string): Promise<void> {
  await writeFile(path.join(import.meta.dirname, "..", "src", "fixtures", `${name}.ts`), HEAD + text);
  console.log(`${name}.ts: ${Math.round(text.length / 1024)} kB`);
}

for (const name of [...SCENARIOS, ...GOALS]) {
  const state = (await ask(name, "/api/state")) as PanelState;
  const text = JSON.stringify(GOALS.includes(name) ? onlyGoal(state) : state, null, 1);
  await save(name, `import type { PanelState } from "../lib/types.ts";\n\nexport default ${text} satisfies PanelState as PanelState;\n`);
}

// The answers of the pages: actions want the token of the page.
const page = await (await fetch(backend)).text();
const token = /name="aiflow-token" content="([^"]*)"/.exec(page)?.[1];
if (!token) throw new Error(`${backend}: no token in the page`);
const get = (url: string, scenario = "board") => ask(scenario, url, { headers: { "X-Aiflow-Token": token } });
const act = (request: object, scenario = "board") =>
  ask(scenario, "/api/action", { method: "POST", body: JSON.stringify(request), headers: { "X-Aiflow-Token": token, "Content-Type": "application/json" } });

const project = { action: "get_project_config", project: "shop-api" };
const ANSWERS: [name: string, type: string, answer: unknown][] = [
  ["usage", "UsageReport", await get("/api/usage?period=week&project=")],
  ["daily", "DailyReport", await get("/api/daily?days=30&project=")],
  ["limitsEdge", "Limits", ((await get("/api/state", "limitsedge")) as { limits: unknown }).limits],
  ["version", "VersionInfo", ((await get("/api/version")) as { version: unknown }).version],
  ["machine", "MachineSettings", await act({ action: "get_machine_settings" })],
  ["tools", "ToolsAnswer", await act({ action: "get_tools" })],
  ["toolsSetup", "ToolsAnswer", await act({ action: "get_tools" }, "toolsetup")],
  ["toolsStates", "ToolsAnswer", await act({ action: "get_tools" }, "toolstates")],
  ["projectConfig", "ConfigAnswer", await act(project)],
  ["projectConfigTools", "ConfigAnswer", await act(project, "toolstates")],
  ["defaultConfig", "ConfigAnswer", await act({ action: "get_default_config" })],
];
await save("answers", `import type { Limits } from "../lib/types.ts";
import type { ConfigAnswer } from "../sections/project-settings/types.ts";
import type { MachineSettings, ToolsAnswer, VersionInfo } from "../sections/settings/types.ts";
import type { DailyReport } from "../sections/stats/stats.ts";
import type { UsageReport } from "../sections/usage/usage.ts";

export const capturedAt = "${new Date().toISOString()}";
${ANSWERS.map(([name, type, answer]) => `\nexport const ${name} = ${JSON.stringify(answer, null, 1)} satisfies ${type} as ${type};\n`).join("")}`);

const chat = await get(`/api/session/${CHAT}/history`, "console");
await save("chat", `import type { History } from "../sections/console/chat/types.ts";\n\nexport default ${JSON.stringify(chat, null, 1)} satisfies History as History;\n`);
