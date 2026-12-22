// Queue actions with the busy state, formatting helpers, project sorting and the usage cells of a row.
// Moved from the inline script of ui.html; main.js calls initActions() in the old statement order.
import { S } from "./state.js";
import { $, LOC, SERVER, T, esc, finite, inflight, pl, pname, postAction, toast, toastErr } from "./core.js";
import { findTask, project } from "./dialogs.js";
import { railSet } from "./columns.js";
import { render, setHTML } from "./render.js";
import { load } from "./load.js";
import { conOpen } from "./console.js";

// Действия, которые очередь применит на ближайшем проходе: до тех пор кнопки задачи
// (или очереди проекта) заблокированы, чтобы не нажать дважды и не гадать, сработало ли.
let QUEUED;
// действия над очередью проекта, а не над задачей: блокировка кнопок — одна на проект
const QUEUE_ACTS = ["pause", "resume", "accept_red", "fix_base"];
const BUSY_MS = 3 * 60 * 1000;
// Блокировка переживает перезагрузку страницы и другие окна панели: хранится в localStorage.
// Так было: после перезагрузки кнопки снова становились активными, пока очередь ещё выполняла нажатое.
class SavedBusy extends Map {
  set(k, v) { super.set(k, v); this.save(); return this; }
  delete(k) { const r = super.delete(k); if (r) this.save(); return r; }
  save() { try { localStorage.setItem("aiflow.busy", JSON.stringify([...this])); } catch (e) { /* хранилище недоступно */ } }
}
let busy;
function busyKey(key, id) { return key + ":" + (id || "queue"); }
function sigOf(key, id) {
  if (!id) { const p = project(key); return JSON.stringify(p ? p.paused || null : null); }
  // Блокировка снимается, когда задача сменила состояние, а не при любой перемене: нажатие само меняет задачу
  // сразу (разрешённые пути, текст «что нужно»), а сделает дело только проход очереди. Так было: «Разрешить пути…»
  // дописывал пути, страница считала, что всё сделано, и кнопки оживали, пока очередь ещё повторяла задачу.
  // Вопросы планировщика — тоже перемена: одобрение с ними очередь отклонит, и ждать тогда нечего.
  const t = findTask(key, id);
  // пауза задачи состояние не меняет: блокировка кнопки снимается, когда пауза поставлена или снята
  // одобрение плана записывается в задачу сразу (plan_approved), не дожидаясь прохода очереди: это тоже перемена
  return t ? t.state + "|" + (t.questions || []).length + "|" + !!t.hold + "|" + !!t.plan_approved : "gone";
}
function isBusy(key, id) {
  if (inflight.has(busyKey(key, id))) return true;  // команда сервера ещё не дошла до итога
  const t = id && findTask(key, id);
  if (t && t.pending && t.pending.length) return true;  // команда задачи ждёт прохода очереди
  const b = busy.get(busyKey(key, id));
  if (!b) return false;
  if (Date.now() > b.until || sigOf(key, id) !== b.sig) { busy.delete(busyKey(key, id)); return false; }
  return true;
}
export function dis(key, id) { return isBusy(key, id) ? " disabled" : ""; }

// Отменить действие из уведомления, пока очередь его не выполнила
async function undoAct(key, id, cid, bk) {
  try {
    const d = await postAction({ action: "undo", project: key, id, value: cid });
    busy.delete(bk); if (S.last) render(S.last);
    toast(d.cmd === "approve" ? T("Одобрение плана отменено", "Plan approval cancelled") : T("Повтор отменён", "Retry cancelled"));
  } catch (e) {
    if (!e.silent) toast(T("Отменить не получилось: ", "Could not cancel: ") + e.message);
  }
}

// «Продолжить очередь» снимает не всякую паузу: если причина остаётся, говорим об этом, а не «продолжает»
function resumeToast(key) {
  const pz = (project(key) || {}).paused;
  const kept = (pz && pz.kept) || [];
  return kept.length ? T("Очередь всё ещё стоит: ", "The queue is still stopped: ") + kept.map(x => x.lifts).join("; ")
    : T("Очередь продолжает", "Queue resumed");
}

// external — открыть во внешнем терминале (wt.exe); иначе локальная панель открывает сессию у себя, в консоли справа
export async function act(action, key, id, value, later, sid, external) {
  if (!SERVER && !external && (action === "open_session" || action === "open_orchestrator")) { railSet(false); return conOpen(action, key, id, sid); }
  const queued = QUEUED.has(action);
  const bk = busyKey(key, QUEUE_ACTS.includes(action) ? null : id);
  // снятие с зависимыми: их кнопки этого проекта тоже заняты, пока снятие не прошло
  let along = [];
  if (action === "cancel" && value) {
    try { along = (JSON.parse(value).confirmed || []).filter(x => !String(x).includes("/")); } catch (e) { /* без зависимых */ }
  }
  if (queued) {
    busy.set(bk, { sig: sigOf(key, QUEUE_ACTS.includes(action) ? null : id), until: Date.now() + BUSY_MS });
    for (const dep of along) busy.set(busyKey(key, dep), { sig: sigOf(key, dep), until: Date.now() + BUSY_MS });
    if (S.last) render(S.last);
  }
  try {
    const d = await postAction({ action, project: key, id, value, later: later || undefined, sid: sid || undefined },
      id || QUEUE_ACTS.includes(action) ? bk : null);
    const focused = /уже открыт|already open/.test(d.where || "");  // вкладка уже была: её окно выведено вперёд
    if (action === "open_orchestrator") return toast(focused ? T("Чат с координатором уже открыт — вывел его на передний план", "The coordinator chat is already open — brought it to the front")
      : (d.started ? T("Запустил координатора и открыл чат", "Started the coordinator and opened the chat") : T("Открыл чат с координатором", "Opened the coordinator chat"))
        + T(": напишите в нём, что сделать", ": write there what to do"));
    if (action === "open_session" || action === "open_reviewer") return toast(focused ? T("Вкладка сессии уже открыта — вывел её на передний план", "The session tab is already open — brought it to the front")
      : d.moved ? T(`Эта сессия остановлена: открыто её продолжение — ${d.where}`, `That session is stopped: its continuation is opened — ${d.where}`)
      : T(`Сессия открыта: ${d.where}`, `Session opened: ${d.where}`));
    if (later && d.undo) {  // кнопка уведомления: до прохода очереди действие можно отменить
      toast(action === "approve" ? T("План будет одобрен на ближайшем проходе очереди", "The plan will be approved on the next queue pass")
        : T("Повтор поставлен в очередь", "Retry queued"), { label: T("Отменить", "Cancel"), run: () => undoAct(key, id, d.undo, bk) });
      setTimeout(load, 600);
      return;
    }
    if (action === "cancel" && d.queued) { toast(T("Снятие применится после текущего прохода очереди", "The cancel applies after the current queue pass")); setTimeout(load, 600); return; }
    if (action === "cancel" && d.warnings && d.warnings.length) { toast(T("Снята, но: ", "Cancelled, but: ") + d.warnings.join("; ")); setTimeout(load, 600); return; }
    if (action === "cancel" && d.cancelled && d.cancelled.length > 1) { toast(T(`Снято задач: ${d.cancelled.length}`, `Tasks cancelled: ${d.cancelled.length}`)); setTimeout(load, 600); return; }
    toast(T({ add_files: "Файлы приложены — их пути получит сессия задачи", after: "Порядок задач изменён", amend: "Дополнение принято — его получит сессия задачи", allow_paths: "Пути разрешены, задача продолжит работу", cancel: "Задача снята", hold: "Задача на паузе", unhold: "Задача продолжает", approve: "План одобрен", retry: "Повтор поставлен", pause: "Очередь на паузе", forget: "Проект убран из службы" },
      { add_files: "Files attached — the task session will get their paths", after: "Task order changed", amend: "Amendment accepted — the task session will get it", allow_paths: "Paths allowed, the task continues", cancel: "Task cancelled", hold: "Task paused", unhold: "Task resumed", approve: "Plan approved", retry: "Retry queued", pause: "Queue paused", forget: "Project removed from the service" })[action]
      || (action === "resume" ? resumeToast(key)
        : action === "accept_red" ? T("Ревью и мерж продолжают: покраснеет следующий коммит — пауза вернётся", "Review and merge continue: if the next commit turns red, the pause returns")
        : action === "fix_base" ? T("Задача на починку будет поставлена на ближайшем проходе очереди", "The fix task is added on the next queue pass")
        : T("Готово", "Done")));
    setTimeout(load, 600);
  } catch (e) {
    if (queued) { busy.delete(bk); for (const dep of along) busy.delete(busyKey(key, dep)); if (S.last) render(S.last); }
    if (e.silent) return;
    const cmd = e.data && e.data.command;  // терминал не открылся: служба назвала команду, которой сессию открывают руками
    if (cmd) {
      navigator.clipboard?.writeText(cmd);
      return toastErr(T(`Не открылось (${e.message}). Команда скопирована: ${cmd}`, `Did not open (${e.message}). Command copied: ${cmd}`));
    }
    toastErr(T("Не получилось: ", "Failed: ") + e.message);
  }
}

export function fullTime(iso) {
  const d = new Date(iso);
  return isNaN(d) ? "" : d.toLocaleString(LOC(), { day: "numeric", month: "long", year: "numeric", hour: "2-digit", minute: "2-digit" });
}

export function time(iso) {
  const d = new Date(iso);
  if (isNaN(d)) return "";
  const today = new Date().toDateString() === d.toDateString();
  return today ? d.toLocaleTimeString(LOC(), { hour: "2-digit", minute: "2-digit" })
    : d.toLocaleDateString(LOC(), { day: "numeric", month: "short" });
}

// tokens, num, money и rowMoney отдают только текст числа: их ответ идёт в разметку без esc
export function tokens(n) {
  n = finite(n);
  return n >= 1e6 ? (n / 1e6).toFixed(1) + "M" : n >= 1e3 ? Math.round(n / 1e3) + "k" : String(n);
}
export function num(n) { return finite(n).toLocaleString(LOC()); }
export function shortModel(m) { return String(m || "?").replace(/^claude-/, ""); }

export function money(v) { return !Number.isFinite(v) ? "—" : "$" + (v >= 100 ? v.toFixed(0) : v >= 0.995 ? v.toFixed(2) : v > 0 ? v.toFixed(3) : "0"); }
// цена в строке задачи — центы, как в макете («$0.31»); меньше цента — как money
export function rowMoney(v) { return Number.isFinite(v) && v >= 0.01 && v < 100 ? "$" + v.toFixed(2) : money(v); }

// какие проекты в расходе свёрнуты до одной строки — помним между открытиями панели
const usageClosed = new Set();
// какие проекты на доске свёрнуты до заголовка — тоже помним между открытиями
export const projClosed = new Set();
export function toggleProject(key) {
  projClosed.has(key) ? projClosed.delete(key) : projClosed.add(key);
  try { localStorage.setItem("aiflow.projClosed", JSON.stringify([...projClosed])); } catch (e) {}
}

export function toggleUsage(key) {
  usageClosed.has(key) ? usageClosed.delete(key) : usageClosed.add(key);
  try { localStorage.setItem("aiflow.usageClosed", JSON.stringify([...usageClosed])); } catch (e) {}
}

const USAGE_KEYS = ["input", "output", "cache_read", "cache_write"];
// доля входных токенов из кэша, %: чтение / (вход + чтение + запись); та же формула, что cache_hit_rate в aiflow_usage.py
export function cacheHit(u) {
  const read = finite(u && u.cache_read), total = finite(u && u.input) + read + finite(u && u.cache_write);
  return total > 0 ? read / total * 100 : null;
}
export function hitText(u) { const r = cacheHit(u); return r == null ? "—" : Math.round(r) + "%"; }
function usageCells(u) { return `<td>${u.cycles ? num(u.cycles) : "—"}</td>` + USAGE_KEYS.map(k => `<td>${num(u[k])}</td>`).join("") + `<td class="hit">${hitText(u)}</td>`; }
function usageSum(models) {
  const s = { input: 0, output: 0, cache_read: 0, cache_write: 0, cycles: 0 };
  for (const u of Object.values(models || {})) {
    for (const k of USAGE_KEYS) s[k] += finite(u[k]);
    s.cycles += finite(u.cycles);
  }
  return s;
}
// циклы модели задачи: число для доски и разбивка по ролям для подсказки
const CYCLE_ROLES = { planner: ["планировщик", "planner"], worker: ["исполнитель", "worker"], reviewer: ["ревьюер", "reviewer"],
  subagents: ["сабагенты", "subagents"] };
function cycleRole(k) { return CYCLE_ROLES[k] ? T(...CYCLE_ROLES[k]) : k; }
export function cyclesTotal(t) { return Object.values(t.cycles || {}).reduce((a, b) => a + finite(b), 0); }
export function dur(min) {
  return min < 1 ? T("меньше минуты", "under a minute") : min < 90 ? Math.round(min) + T(" мин", " min")
    : min < 2880 ? (min / 60).toFixed(1) + T(" ч", " h") : (min / 1440).toFixed(1) + T(" дн", " d");
}
// подсказка шага доски: сколько задача на нём провела и сколько циклов модели там прошло, по ролям
export function stepTitle(t, i) {
  const s = (t.steps || []).find(x => x.step === i);
  if (!s) return "";
  const parts = [];
  if (s.minutes) parts.push(dur(s.minutes) + (s.human_minutes >= 1
    ? T(` (из них ждала вас ${dur(s.human_minutes)})`, ` (${dur(s.human_minutes)} of it waiting for you)`) : ""));
  const c = Object.entries(s.cycles || {});
  if (c.length) parts.push(T("циклы модели — ", "model cycles: ") + c.map(([k, n]) => `${cycleRole(k)} ${n}`).join(", "));
  return parts.length ? `${S.STATIONS[i]}: ${parts.join(" · ")}` : "";
}
export function cyclesTitle(t) {
  return T("Циклы модели — сколько раз весь контекст ушёл на сервер и вернулся ответ: ",
    "Model cycles — how many times the whole context went to the server and a reply came back: ")
    + Object.entries(t.cycles || {}).map(([k, n]) => `${cycleRole(k)} ${n}`).join(", ");
}
function byOutput(models) { return Object.entries(models || {}).sort((a, b) => b[1].output - a[1].output); }
// строки по моделям: первая несёт подпись, цена каждой модели своя
// более новые задачи — сверху: по последнему обновлению (даты в ISO, UTC — сравниваются как строки)
export function newestFirst(a, b) {
  return String(b.updated_at || b.created_at || "").localeCompare(String(a.updated_at || a.created_at || ""));
}

// активные задачи — по дате создания: по обновлению строки прыгали бы при каждой смене стадии
export function newestCreatedFirst(a, b) {
  return String(b.created_at || b.updated_at || "").localeCompare(String(a.created_at || a.updated_at || ""));
}

// Порядок проектов, выбранный в шапке: по алфавиту, по последней смене состояния задачи, по самой новой задаче.
// Задачи внутри проекта не сортируются: активные — новые сверху, завершённые — недавно обновлённые сверху.
const PROJ_SORTS = ["name", "status", "newest"];
// время проекта для порядка по времени: самое позднее среди его задач; проект без задач и с ошибкой — ""
function projStamp(p) {
  if (p.error) return "";
  let best = "";
  for (const t of p.tasks || []) {
    const v = String((S.projSort === "status" ? t.state_at || t.updated_at : t.created_at) || "");
    if (v > best) best = v;
  }
  return best;
}
function projOrder(a, b) {
  const byName = String(a.name || "").localeCompare(String(b.name || ""), S.LANG, { sensitivity: "base" })
    || String(a.key).localeCompare(String(b.key));
  if (S.projSort === "name") return byName;
  return projStamp(b).localeCompare(projStamp(a)) || byName;  // новое сверху; "" — в конце
}
export const sortProjects = (list) => [...list].sort(projOrder);
export function setProjSort(v) {
  S.projSort = PROJ_SORTS.includes(v) ? v : "name";
  try { localStorage.setItem("aiflow.projSort", S.projSort); } catch (e) {}
  $("projsort").value = S.projSort;
  if (S.last) render(S.last);
}

function modelRows(first, models, cls, attrs = "") {
  return byOutput(models).map(([m, u], i) =>
    `<tr class="${cls}"${attrs}><td>${i === 0 ? first : ""}</td><td>${esc(shortModel(m))}</td>${usageCells(u)}<td class="cost">${money(u.cost)}</td></tr>`).join("");
}

export function renderUsage() {
  const rows = [], total = {}, unpriced = new Set();
  let grand = 0, shown = 0;
  for (const p of sortProjects(S.last.projects)) {
    const tasks = (p.tasks || []).filter(t => Object.keys(t.usage || {}).length).sort(newestFirst);
    const coord = (p.coordinator && p.coordinator.usage) || {};
    if (!tasks.length && !Object.keys(coord).length) continue;
    shown++;
    grand += finite(p.cost);
    (p.unpriced || []).forEach(m => unpriced.add(m));
    for (const [m, u] of Object.entries(p.usage || {})) {
      const s = total[m] ||= { input: 0, output: 0, cache_read: 0, cache_write: 0, cycles: 0, cost: 0 };
      for (const k of USAGE_KEYS) s[k] += finite(u[k]);
      s.cycles += finite(u.cycles);
      s.cost = !Number.isFinite(u.cost) || s.cost == null ? null : s.cost + u.cost;
    }
    // строка проекта: итог по всем моделям, по клику сворачивает задачи
    const open = !usageClosed.has(p.key), k = esc(p.key);
    rows.push(`<tr class="u-proj" aria-expanded="${open}"><td data-toggle-usage="${k}"><span class="chev">▸</span> ${esc(pname(p))}</td>`
      + `<td>${T("задач", pl(tasks.length, "task", "tasks"))}: ${tasks.length}</td>${usageCells(usageSum(p.usage))}<td class="cost">${money(p.cost)}</td></tr>`);
    if (!open) continue;
    if (Object.keys(p.usage || {}).length > 1) rows.push(modelRows(T("по моделям", "by model"), p.usage, "u-task sum"));
    if (Object.keys(coord).length) rows.push(modelRows(T("координатор (чат «Дать задачу»)", "coordinator (“Give a task” chat)"), coord, "u-task"));
    for (const t of tasks) rows.push(modelRows(esc(t.id), t.usage, "u-task"));
  }
  if (shown > 1) {
    rows.push(`<tr class="sum"><td>${T("Всего", "Total")}</td><td></td>${usageCells(usageSum(total))}<td class="cost">${money(grand)}</td></tr>`);
    rows.push(modelRows(T("по моделям", "by model"), total, "sum"));
  }
  $("usage").hidden = rows.length === 0;
  setHTML($("usagebody"), rows.join(""));
  $("unpriced").textContent = unpriced.size ? T(" Без цены (не вошли в сумму): ", " No price (not in the total): ")
    + [...unpriced].map(shortModel).join(", ") + "." : "";
}

// The top-level statements of this part of the old script, in their order.
export function initActions() {
  QUEUED = new Set(["approve", "retry", "allow_paths", "cancel", "pause", "resume", "accept_red", "fix_base", "hold", "unhold"]);
  busy = new SavedBusy();
  try {
    for (const [k, v] of JSON.parse(localStorage.getItem("aiflow.busy") || "[]"))
      if (v && v.until > Date.now()) Map.prototype.set.call(busy, k, v);
  } catch (e) { /* испорченная запись — без блокировок */ }
  addEventListener("storage", e => {  // нажали в другом окне панели
    if (e.key !== "aiflow.busy") return;
    try {
      Map.prototype.clear.call(busy);
      for (const [k, v] of JSON.parse(e.newValue || "[]")) Map.prototype.set.call(busy, k, v);
    } catch (err) { /* как есть */ }
    if (S.last) render(S.last);
  });
  try { JSON.parse(localStorage.getItem("aiflow.usageClosed") || "[]").forEach(k => usageClosed.add(k)); } catch (e) {}
  try { JSON.parse(localStorage.getItem("aiflow.projClosed") || "[]").forEach(k => projClosed.add(k)); } catch (e) {}
  try { const v = localStorage.getItem("aiflow.projSort"); if (PROJ_SORTS.includes(v)) S.projSort = v; } catch (e) {}
}
