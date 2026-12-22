// What a run of tool calls did, in one line: "Read 5 files, ran 2 commands".
import { pl, plRu, T } from "../../../lib/lang.svelte.ts";
import type { ToolEvent } from "./types.ts";

type Action = "command" | "edit" | "agent" | "read" | "search" | "web" | "other";

/** The names that the agents give to their tools, in lower case. The kinds of ACP are here too. */
const ACTIONS: Record<string, Action> = {
  bash: "command", powershell: "command", shell: "command", execute: "command",
  edit: "edit", multiedit: "edit", write: "edit", notebookedit: "edit", apply_patch: "edit", patch: "edit", delete: "edit", move: "edit",
  agent: "agent", task: "agent",
  read: "read",
  grep: "search", glob: "search", search: "search", list: "search", lsp: "search",
  webfetch: "web", websearch: "web", web_search: "web", fetch: "web",
};
/** Changes and commands say more than what the agent looked at. */
const RANK: Record<Action, number> = { command: 0, edit: 0, agent: 0, read: 1, search: 1, web: 1, other: 2 };
const NAMED = 2;

const actionOf = (tool: ToolEvent): Action => ACTIONS[tool.name.toLowerCase()] ?? (tool.diff?.length ? "edit" : "other");

function pathsOf({ diff, input }: ToolEvent): string[] {
  if (diff?.length) return diff.map((file) => file.path);
  const path = input?.file_path ?? input?.filePath ?? input?.path ?? input?.notebook_path;
  return typeof path === "string" ? [path] : [];
}

/** A file that was read in three parts is one file. A call that names no file counts as one. */
function filesOf(tools: ToolEvent[]): number {
  const paths = new Set<string>();
  let unnamed = 0;
  for (const tool of tools) {
    const own = pathsOf(tool);
    if (!own.length) unnamed++;
    for (const path of own) paths.add(path);
  }
  return paths.size + unnamed;
}

const files = (n: number) => T(`${n} ${plRu(n, "файл", "файла", "файлов")}`, `${n} ${pl(n, "file", "files")}`);
const others = (n: number) => T(`ещё ${n} ${plRu(n, "действие", "действия", "действий")}`, `${n} other ${pl(n, "action", "actions")}`);

function phrase(action: Action, tools: ToolEvent[]): string {
  const n = tools.length;
  switch (action) {
    case "command":
      return T(`выполнил ${n} ${plRu(n, "команду", "команды", "команд")}`, `ran ${n} ${pl(n, "command", "commands")}`);
    case "edit":
      return T("изменил ", "edited ") + files(filesOf(tools));
    case "agent":
      return T(`запустил ${n} ${plRu(n, "агента", "агентов", "агентов")}`, `started ${n} ${pl(n, "agent", "agents")}`);
    case "read":
      return T("прочитал ", "read ") + files(filesOf(tools));
    case "search":
      return T(`искал в коде ${n} ${plRu(n, "раз", "раза", "раз")}`, `searched the code ${n} ${pl(n, "time", "times")}`);
    case "web":
      return T(`обратился к сети ${n} ${plRu(n, "раз", "раза", "раз")}`, `used the web ${n} ${pl(n, "time", "times")}`);
    case "other":
      return T(`сделал ${n} ${plRu(n, "действие", "действия", "действий")}`, `made ${n} ${pl(n, "call", "calls")}`);
  }
}

/** The two kinds of work that say most, in the order they began, and the number of the other calls. */
export function workSummary(tools: ToolEvent[]): string {
  const byAction = new Map<Action, ToolEvent[]>();
  for (const tool of tools) {
    const action = actionOf(tool);
    byAction.set(action, [...(byAction.get(action) ?? []), tool]);
  }
  const named = new Set([...byAction.keys()].sort((a, b) => RANK[a] - RANK[b]).slice(0, NAMED));
  const parts = [...byAction].filter(([action]) => named.has(action)).map(([action, its]) => phrase(action, its));
  const rest = tools.filter((tool) => !named.has(actionOf(tool))).length;
  if (rest) parts.push(others(rest));
  const line = parts.join(", ");
  return line.charAt(0).toUpperCase() + line.slice(1);
}

/** 45 s, 2 min 10 s, 1 h 5 min. */
export function workTime(ms: number): string {
  const seconds = Math.round(ms / 1000);
  const minutes = Math.floor(seconds / 60);
  const [s, min, h] = [T("с", "s"), T("мин", "min"), T("ч", "h")];
  const pair = (big: number, one: string, small: number, other: string) => `${big} ${one}` + (small ? ` ${small} ${other}` : "");
  if (!minutes) return `${Math.max(1, seconds)} ${s}`;
  return minutes < 60 ? pair(minutes, min, seconds % 60, s) : pair(Math.floor(minutes / 60), h, minutes % 60, min);
}
