// Строка роли окна настроек (psettings.js): инструмент, модель, effort; реестр CLI — из models.tools (кэш детектора службы).
// Состояние окна (ответ службы, значения, открытое меню моделей) даёт psettings.js через bindRole.
import { T, esc } from "./core.js";

const DOWN =`<svg viewBox="0 0 12 12" aria-hidden="true"><path d="M3 4.5l3 3 3-3" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round" stroke-linejoin="round"/></svg>`;
const CHECK = `<svg viewBox="0 0 16 16" aria-hidden="true"><path d="M3.5 8.5l3 3 6-7" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round"/></svg>`;
const MODEL_RE = /^[A-Za-z0-9][\w.\-]*\/[\w.:@+\-/]+$/;  // provider/model, как проверяет служба
const J = (v) => JSON.stringify(v ?? null);

let W = () => ({ meta: null, cur: {}, defs: {}, pop: null, popQ: "" });
// get() → { meta, cur, defs, pop, popQ } окна на момент вызова
export function bindRole(get) { W = get; }

// ---------- инструменты ролей ----------
const NAMES = { claude: "Claude Code", opencode: "opencode" };  // пока список инструментов не пришёл
// null — служба без реестра (сервер aiflow): инструмент показывается текстом; [] — кэш холодный, список догружается
export const toolsList = () => { const m = W().meta; return m && m.models && Array.isArray(m.models.tools) ? m.models.tools : null; };
const toolRow = (id) => (toolsList() || []).find(t => t.id === id) || null;
export const toolName = (id) => { const t = toolRow(id); return t ? t.name : NAMES[id] || id; };
const isGone = (id) => { const l = toolsList(); return !!(l && l.length) && !toolRow(id); };  // нет такого CLI
export function modelsOf(id) {
  const meta = W().meta;
  if (id === "claude") return meta.claude_models.map(x => [x[0], x[1]]);
  const t = toolRow(id);
  const list = id === "opencode" && (meta.models.opencode || []).length ? meta.models.opencode : t ? t.models || [] : [];
  return list.map(x => [x, x]);
}
export function effortsOf(id) {
  const t = toolRow(id);
  if (t) return t.efforts || null;
  return id === "claude" ? W().meta.efforts : null;
}
// строка роли: инструмент, модель, effort; инструмент роли — из окна (cur) или из умолчаний (defs)
export function roleParts(f) {
  return { tc: f.controls.find(c => c.kind === "tool"), m: f.controls.find(c => c.kind === "model"), e: f.controls.find(c => c.kind === "effort") };
}
const curTool = (c) => { const cur = W().cur; return String((c.tool_key && cur[c.tool_key] && cur[c.tool_key].value) || "claude"); };
export const defTool = (c) => String((c.tool_key && W().defs[c.tool_key]) || "claude");
// пустая модель: у обязательной (роли сессий) — «выберите модель», иначе — модель самого инструмента
export function modelLabel(id, v, required) {
  const own = T(`по умолчанию ${toolName(id)}`, `${toolName(id)} default`);
  if (id === "claude") { const m = W().meta.claude_models.find(x => x[0] === v); return m ? m[1] : v || (required ? T("выберите модель", "choose a model") : own); }
  return v || own;
}
function modelKnown(id, v) {
  if (id === "claude") return !!v;
  if (id !== "opencode") return true;
  const list = W().meta.models.opencode || [];
  return !v || !list.length || list.includes(v);
}
function hhmm(at) {
  const d = new Date(at);
  return isNaN(d) ? String(at) : d.toLocaleTimeString(T("ru-RU", "en-GB"), { hour: "2-digit", minute: "2-digit" });
}

// ---------- разметка ----------
export function segsHtml(c, v, label) {
  return `<div class="ps-segs" role="radiogroup" aria-label="${esc(label)}">` + c.choices.map(ch => {
    const on = J(ch.value) === J(v);
    return `<button type="button" class="ps-seg" role="radio" aria-checked="${on}" tabindex="${on ? 0 : -1}" data-k="${esc(c.key)}" data-v="${esc(J(ch.value))}">${esc(ch.label)}</button>`;
  }).join("") + `</div>`;
}

export function popItems(c) {
  const { cur, popQ } = W(), id = curTool(c), oc = id === "opencode", v = cur[c.key].value;
  const items = [...(c.required ? [] : [["", modelLabel(id, "")]]), ...modelsOf(id)];
  if (v && !items.some(x => x[0] === v)) items.push([v, v]);  // значение из файла, которого нет в списке, не теряется
  const q = popQ.trim().toLowerCase();
  const shown = q ? items.filter(x => x[0] && (x[0].toLowerCase().includes(q) || x[1].toLowerCase().includes(q))) : items;
  let html = "", group = null;
  for (const [mid, label] of shown) {
    // opencode: группа — провайдер до первой «/»; модель без «/» — в группе «opencode»
    const g = oc && mid ? (mid.includes("/") ? mid.split("/")[0] : "opencode") : "";
    if (g !== group && g) html += `<div class="ps-grp" role="presentation">${esc(g)}</div>`;
    group = g;
    const sel = mid === v;
    html += `<button type="button" class="ps-opt${sel ? " sel" : ""}${id !== "claude" && mid ? " mono" : ""}" role="option" aria-selected="${sel}" data-pick="${esc(mid)}" data-pk="${esc(c.key)}"><span>${esc(label)}</span>${sel ? CHECK : ""}</button>`;
  }
  if (!shown.length) {
    const typed = popQ.trim();
    html += `<p class="ps-none">${esc(T(`Нет моделей по запросу «${typed}»`, `No models match “${typed}”`))}</p>`;
    // список неполон или недоступен: модель можно вписать (у opencode — в виде provider/model)
    if (id !== "claude" && typed && (!oc || MODEL_RE.test(typed)))
      html += `<button type="button" class="ps-opt" role="option" aria-selected="false" data-pick="${esc(typed)}" data-pk="${esc(c.key)}"><span>${esc(T(`Взять «${typed}»`, `Use “${typed}”`))}</span></button>`;
  }
  return html;
}

function popHtml(c) {
  const { meta, popQ } = W(), id = curTool(c), t = toolRow(id), name = toolName(id);
  const err = id === "opencode" && meta.models.opencode_error || t && t.models_error;
  const note = err ? T("Список моделей недоступен: ", "Model list unavailable: ") + err
    : T(`Модели, доступные в ${name} на этом компьютере`, `Models available in ${name} on this computer`)
      + (t && t.models_at && id !== "claude" ? T(" · обновлено в ", " · updated at ") + hhmm(t.models_at) : "");
  const search = id === "opencode" || modelsOf(id).length > 8;
  return `<div class="ps-pop">` + (search ? `<input type="search" class="ps-in" data-popq value="${esc(popQ)}" placeholder="${esc(T("Найти модель или провайдера", "Find a model or provider"))}" aria-label="${esc(T("Найти модель", "Find a model"))}" spellcheck="false" autocomplete="off">` : "")
    + `<div class="ps-lb" role="listbox" aria-label="${esc(T("Модели", "Models"))}">${popItems(c)}</div><p class="ps-pnote">${esc(note)}</p></div>`;
}

// ограничения сессии на CLI, который aiflow ведёт сам: [ru, en]
const SESSION_HINTS = {
  codex: ["На Codex сессия спрашивает разрешение, только когда выходит из песочницы, и ждёт ответа человека. Защита поиска не работает; граница записи и команда тестов — только если Codex запускает хуки.",
    "On Codex the session asks for approval only to leave its sandbox, and waits for a human answer. The search guard does not work; the write fence and the test command only if Codex runs hooks."],
  qwen: ["На Qwen Code сессия не спрашивает разрешений ни в одном режиме, песочницы записи нет: файлы вне задачи охраняет только хук границы записи. Защита поиска не работает.",
    "On Qwen Code the session never asks in any mode and there is no write sandbox: only the write fence hook guards files outside the task. The search guard does not work."],
  antigravity: ["На Antigravity CLI сессия спрашивает разрешение на команды и записи по своему режиму и ждёт ответа человека (в bypassPermissions не спрашивает ничего); файлы вне задачи охраняет хук границы записи. Защита поиска не работает. Хуки aiflow пишутся в .agents/hooks.json рабочей копии и не попадают в коммиты.",
    "On Antigravity CLI the session asks for approval of commands and writes by its mode and waits for a human answer (in bypassPermissions it asks nothing); the write fence hook guards files outside the task. The search guard does not work. The aiflow hooks go into .agents/hooks.json of the worktree and stay out of commits."],
  opencode: ["На opencode сессия пишет в рабочей копии, папке задачи и подключённых папках без вопросов, другие папки закрыты (кроме bypassPermissions). Хуков aiflow нет: ни границы записи, ни защиты поиска; правка задачи приходит со следующим ходом.",
    "On opencode the session writes in the worktree, the job folder and the attached folders without asking; other folders are closed (except bypassPermissions). There are no aiflow hooks: no write fence, no search guard; an amendment comes with the next turn."],
  cursor: ["На Cursor CLI правила разрешений сессии пишутся в .cursor/cli.json рабочей копии и не попадают в коммиты (если проект хранит этот файл в git, нужен режим bypassPermissions). Хуков aiflow нет; правка задачи приходит со следующим ходом. Токены Cursor не сообщает.",
    "On Cursor CLI the permission rules of the session go into .cursor/cli.json of the worktree and stay out of commits (if the project tracks that file, choose bypassPermissions). There are no aiflow hooks; an amendment comes with the next turn. Cursor reports no tokens."],
  custom: ["На своём CLI aiflow не ограничивает запись и не запускает хуки; правка задачи приходит со следующим ходом. Ответ — последние строки вывода; без id сессии в выводе следующий ход получает краткую историю разговора.",
    "On a CLI you added aiflow sets no write limits and runs no hooks; an amendment comes with the next turn. The answer is the last lines of the output; without a session id in the output the next turn gets a short history."],
};
const sessionHint = (id) => SESSION_HINTS[String(id).startsWith("custom-") ? "custom" : id];

// сегменты инструмента: подключённые; не подключённые и недоступные роли — неактивны, причина в подписи и подсказке
function toolSegsHtml(f, tc, id) {
  const label = f.label + " — " + T("инструмент", "tool"), list = toolsList();
  if (!tc || !list || !list.length)  // сервер aiflow или список ещё не пришёл: сохранённый инструмент текстом
    return `<div class="ps-segs" role="radiogroup" aria-label="${esc(label)}"><button type="button" class="ps-seg" role="radio" aria-checked="true">${esc(toolName(id))}</button></div>`;
  const seg = (v, text, on, off, title, cls = "") =>
    `<button type="button" class="ps-seg${off ? " off" : ""}${cls}" role="radio" aria-checked="${on}" aria-disabled="${off}" tabindex="${on ? 0 : -1}"`
    + ` title="${esc(title)}" data-tool="${esc(tc.key)}" data-v="${esc(v)}">${esc(text)}</button>`;
  const items = list.map(t => {
    const ok = t.state === "ok", soon = ok && tc.session && !t.session, noReview = ok && tc.key === "reviewer_tool" && t.reviews === false;
    const title = !ok ? T(`${t.name}: ${t.why}. Подключите в настройках aiflow → «Инструменты»`, `${t.name}: ${t.why}. Connect it in aiflow settings → “Tools”`)
      : soon && t.custom ? T(`${t.name}: нужна команда продолжения — добавьте её в «Инструменты»`, `${t.name}: needs a continuation command — add it in “Tools”`)
      : soon ? T(`${t.name}: появится с запуском сессий на других CLI`, `${t.name}: comes with sessions on other CLIs`)
      : noReview ? T(`${t.name} не может быть ревьюером`, `${t.name} cannot be the reviewer`) : t.name;
    return seg(t.id, ok ? t.name : `${t.name} · ${t.why}`, t.id === id, !ok || soon || noReview, title);
  });
  if (!toolRow(id)) items.push(seg(id, `${id} · ${T("нет такого CLI", "no such CLI")}`, true, true,
    T(`${id}: такого CLI нет в настройках aiflow → «Инструменты»`, `${id}: no such CLI in aiflow settings → “Tools”`), " gone"));
  return `<div class="ps-segs" role="radiogroup" aria-label="${esc(label)}">${items.join("")}</div>`;
}

export function roleHtml(f) {
  const { cur, pop } = W(), { tc, m, e } = roleParts(f), id = curTool(m), name = toolName(id), t = toolRow(id), list = toolsList();
  const v = cur[m.key].value, efforts = effortsOf(id), mlabel = f.label + " — " + T("модель", "model");
  const effort = e && efforts ? `<div class="ps-w"><span class="ps-rc">effort</span>${segsHtml({ key: e.key, choices: [{ value: "", label: T("по умолчанию", "default") }, ...efforts.map(x => ({ value: x, label: x }))] }, cur[e.key].value, f.label + " — effort")}</div>`
    : `<span class="ps-noeff">${esc(isGone(id) ? T("нет такого CLI", "no such CLI") : T(`effort у ${name} не настраивается`, `${name} has no effort setting`))}</span>`;
  // нет списка моделей у инструмента: модель вписывается рукой
  const manual = id !== "claude" && id !== "opencode" && !modelsOf(id).length;
  const model = manual
    ? `<input type="text" class="ps-in mono ps-mi" data-k="${esc(m.key)}" value="${esc(v)}" placeholder="${esc(modelLabel(id, "", m.required))}" maxlength="200" spellcheck="false" autocomplete="off" aria-label="${esc(mlabel)}">`
    : `<button type="button" class="ps-dd${id !== "claude" ? " mono" : ""}${modelKnown(id, v) ? "" : " warn"}" data-model="${esc(m.key)}" aria-haspopup="listbox" aria-expanded="${pop === m.key}" aria-label="${esc(mlabel + ": " + modelLabel(id, v, m.required))}"><span>${esc(modelLabel(id, v, m.required))}</span>${DOWN}</button>`
      + (pop === m.key ? popHtml(m) : "");
  const merr = manual && t && t.models_error ? `<p class="ps-merr">${esc(T("Список моделей недоступен: ", "Model list unavailable: ") + t.models_error)}</p>` : "";
  const off = (list || []).filter(x => x.state !== "ok").map(x => x.name);
  const offNote = off.length ? `<p class="ps-off">${esc(off.length === 1
    ? T(`${off[0]} пока недоступен: подключите его в настройках aiflow, раздел «Инструменты».`, `${off[0]} is not available yet: connect it in aiflow settings, section “Tools”.`)
    : T(`${off.join(", ")} пока недоступны: подключите их в настройках aiflow, раздел «Инструменты».`, `${off.join(", ")} are not available yet: connect them in aiflow settings, section “Tools”.`))}</p>` : "";
  // сессия на другом CLI: что от Claude Code не переносится
  const hint = tc && tc.session && sessionHint(id);
  const codexNote = hint ? `<p class="ps-off">${esc(T(hint[0], hint[1]))}</p>` : "";
  return `<div class="ps-role"><div class="ps-rl"><span class="ps-rc">${T("инструмент", "tool")}</span>${toolSegsHtml(f, tc, id)}</div>`
    + `<div class="ps-rl2"><div class="ps-mw"><span class="ps-rc">${T("модель", "model")}</span>${model}</div>${effort}</div>${merr}${codexNote}${offNote}</div>`;
}
