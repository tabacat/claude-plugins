// The row of a role: a tool, one of its models and an effort. The lists come with the config.
import type { ListOption } from "../../kit/ListBox.svelte";
import { T } from "../../lib/lang.svelte.ts";
import type { ConfigAnswer, ConfigField, RoleTool } from "./types.ts";

/** provider/model, as the service checks it. */
const OPENCODE_MODEL = /^[A-Za-z0-9][\w.-]*\/[\w.:@+/-]+$/;
const KNOWN: Record<string, string> = { claude: "Claude Code", opencode: "opencode" };

export const roleParts = ({ controls }: ConfigField) => ({
  tool: controls.find(({ kind }) => kind === "tool"),
  model: controls.find(({ kind }) => kind === "model"),
  effort: controls.find(({ kind }) => kind === "effort"),
});

export const findTool = (config: ConfigAnswer, id: string): RoleTool | undefined => config.models?.tools?.find((tool) => tool.id === id);
export const toolName = (config: ConfigAnswer, id: string): string => findTool(config, id)?.name ?? KNOWN[id] ?? id;
/** The file names a tool that aiflow does not have. */
export const isGone = (config: ConfigAnswer, id: string): boolean => !!config.models?.tools?.length && !findTool(config, id);

const provider = (model: string): string => (model.includes("/") ? model.split("/")[0]! : "opencode");

export function modelsOf(config: ConfigAnswer, id: string): ListOption[] {
  if (id === "claude") return config.claude_models.map(([value, label]) => ({ value, label }));
  const own = id === "opencode" ? config.models?.opencode : undefined;
  const models = own?.length ? own : findTool(config, id)?.models ?? [];
  return models.map((value) => ({ value, label: value, ...(id === "opencode" && { group: provider(value) }) }));
}

export function effortsOf(config: ConfigAnswer, id: string): string[] | null {
  const tool = findTool(config, id);
  return tool ? tool.efforts ?? null : id === "claude" ? config.efforts : null;
}

/** An empty model is the tool's own default, but a session on Claude Code needs one. */
export function modelLabel(config: ConfigAnswer, id: string, model: string, required = false): string {
  if (id === "claude" && model) return config.claude_models.find(([value]) => value === model)?.[1] ?? model;
  if (id === "claude" && required) return T("выберите модель", "choose a model");
  return model || T(`по умолчанию ${toolName(config, id)}`, `${toolName(config, id)} default`);
}

/** The list of opencode is complete, so a model that is not in it is doubtful. */
export function isKnown(config: ConfigAnswer, id: string, model: string): boolean {
  if (id === "claude") return model !== "";
  const list = config.models?.opencode;
  return id !== "opencode" || !model || !list?.length || list.includes(model);
}

export const canTake = (id: string) => (id === "claude" ? false : id === "opencode" ? (text: string) => OPENCODE_MODEL.test(text) : true);

/** Why the role cannot use the tool; empty when it can. */
export function refusal(tool: RoleTool, needs: { session: boolean; review: boolean }): string {
  const { name, why } = tool;
  if (tool.state !== "ok") return T(`${name}: ${why}. Подключите в настройках aiflow → «Инструменты»`, `${name}: ${why}. Connect it in aiflow settings → “Tools”`);
  if (needs.session && !tool.session)
    return tool.custom ? T(`${name}: нужна команда продолжения — добавьте её в «Инструменты»`, `${name}: needs a continuation command — add it in “Tools”`)
      : T(`${name}: появится с запуском сессий на других CLI`, `${name}: comes with sessions on other CLIs`);
  return needs.review && tool.reviews === false ? T(`${name} не может быть ревьюером`, `${name} cannot be the reviewer`) : "";
}

/** What a session loses on a CLI that is not Claude Code. */
export function sessionHint(id: string): string {
  switch (id.startsWith("custom-") ? "custom" : id) {
    case "codex":
      return T("На Codex сессия спрашивает разрешение, только когда выходит из песочницы, и ждёт ответа человека. Защита поиска не работает; граница записи и команда тестов — только если Codex запускает хуки.",
        "On Codex the session asks for approval only to leave its sandbox, and waits for a human answer. The search guard does not work; the write fence and the test command only if Codex runs hooks.");
    case "qwen":
      return T("На Qwen Code сессия не спрашивает разрешений ни в одном режиме, песочницы записи нет: файлы вне задачи охраняет только хук границы записи. Защита поиска не работает.",
        "On Qwen Code the session never asks in any mode and there is no write sandbox: only the write fence hook guards files outside the task. The search guard does not work.");
    case "antigravity":
      return T("На Antigravity CLI сессия спрашивает разрешение на команды и записи по своему режиму и ждёт ответа человека (в bypassPermissions не спрашивает ничего); файлы вне задачи охраняет хук границы записи. Защита поиска не работает. Хуки aiflow пишутся в .agents/hooks.json рабочей копии и не попадают в коммиты.",
        "On Antigravity CLI the session asks for approval of commands and writes by its mode and waits for a human answer (in bypassPermissions it asks nothing); the write fence hook guards files outside the task. The search guard does not work. The aiflow hooks go into .agents/hooks.json of the worktree and stay out of commits.");
    case "opencode":
      return T("На opencode сессия пишет в рабочей копии, папке задачи и подключённых папках без вопросов, другие папки закрыты (кроме bypassPermissions). Хуков aiflow нет: ни границы записи, ни защиты поиска; правка задачи приходит со следующим ходом.",
        "On opencode the session writes in the worktree, the job folder and the attached folders without asking; other folders are closed (except bypassPermissions). There are no aiflow hooks: no write fence, no search guard; an amendment comes with the next turn.");
    case "cursor":
      return T("На Cursor CLI правила разрешений сессии пишутся в .cursor/cli.json рабочей копии и не попадают в коммиты (если проект хранит этот файл в git, нужен режим bypassPermissions). Хуков aiflow нет; правка задачи приходит со следующим ходом. Токены Cursor не сообщает.",
        "On Cursor CLI the permission rules of the session go into .cursor/cli.json of the worktree and stay out of commits (if the project tracks that file, choose bypassPermissions). There are no aiflow hooks; an amendment comes with the next turn. Cursor reports no tokens.");
    case "custom":
      return T("На своём CLI aiflow не ограничивает запись и не запускает хуки; правка задачи приходит со следующим ходом. Ответ — последние строки вывода; без id сессии в выводе следующий ход получает краткую историю разговора.",
        "On a CLI you added aiflow sets no write limits and runs no hooks; an amendment comes with the next turn. The answer is the last lines of the output; without a session id in the output the next turn gets a short history.");
    default: return "";
  }
}
