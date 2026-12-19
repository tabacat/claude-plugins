// The «Usage» page: period, tiles, the project → task table; the stats rows and waiting actions.
// Moved from the inline script of ui.html; main.js calls initUsage() in the old statement order.
import { S } from "./state.js";
import { $, LOC, SERVER, T, api, esc, pl, pname } from "./core.js";
import { many } from "./dialogs.js";
import { dis, hitText, money, num, shortModel } from "./actions.js";
import { limCard, limProviders } from "./limits.js";
import { setHTML } from "./render.js";
import { showTab } from "./tabs.js";

// ---------- окно «Расход» (служба): период, плитки, таблица проект → задача ----------
// Фильтр — проект, выбранный слева (selProj); период помним между открытиями панели.
const U_PERIODS = [["week", "Эта неделя", "This week"], ["month", "30 дней", "30 days"], ["all", "Всё время", "All time"]];
export const upage = { period: "week", data: null, key: "", at: 0, busy: false, err: "", open: new Map() };
const uKey = () => upage.period + "|" + S.selProj;
export function setUsagePeriod(v) {
  if (!U_PERIODS.some(p => p[0] === v) || v === upage.period) return;
  upage.period = v;
  try { localStorage.setItem("aiflow.usagePeriod", v); } catch (e) {}
  renderUsagePage();
  loadUsage();
}
// загрузка раз в минуту, пока окно открыто, и сразу при смене периода или проекта; прежние данные видны, пока идёт новая
export async function loadUsage(force) {
  if (SERVER || upage.busy) return;
  // at ставится и при ответе, и при ошибке: после неудачной первой загрузки следующая попытка — тоже через минуту
  if (!force && upage.key === uKey() && Date.now() - upage.at < 60000) return;
  const key = uKey();
  upage.busy = true;
  renderUsagePage();
  try {
    upage.data = (await api("GET", `/api/usage?period=${encodeURIComponent(upage.period)}&project=${encodeURIComponent(S.selProj)}`)).data;
    upage.key = key; upage.at = Date.now(); upage.err = "";
  } catch (e) {
    if (!e.silent) upage.err = T("Не удалось получить расход: ", "Could not get the usage: ") + e.message;
    upage.at = Date.now();  // не повторять ошибку при каждой перерисовке: следующая попытка через минуту
    upage.key = key;
  } finally {
    upage.busy = false;
  }
  renderUsagePage();
  if (S.tab === "usage" && upage.key !== uKey()) loadUsage();  // период или проект сменили, пока шла загрузка
}
// токены: «1,2 млн», «340 тыс», меньше тысячи — как есть
function utok(t) {
  t = t || 0;
  if (t >= 1e6) return (t / 1e6).toLocaleString(LOC(), { minimumFractionDigits: 1, maximumFractionDigits: 1 }) + T(" млн", " M");
  if (t >= 1e3) return Math.round(t / 1e3).toLocaleString(LOC()) + T(" тыс", " k");
  return num(t);
}
const umoney = (v) => "$" + (v || 0).toLocaleString(LOC(), { minimumFractionDigits: 2, maximumFractionDigits: 2 });
function ruTasks(n) { const d = n % 10, h = n % 100; return d === 1 && h !== 11 ? "задача" : d >= 2 && d <= 4 && (h < 12 || h > 14) ? "задачи" : "задач"; }
function uCells(u) {
  return `<td>${u.cycles ? num(u.cycles) : "—"}</td><td>${utok(u.input)}</td><td>${utok(u.output)}</td><td>${utok(u.cache_read)}</td>`
    + `<td>${utok(u.cache_write)}</td><td>${hitText(u)}</td><td>${umoney(u.cost)}</td>`;
}
function uSum(list) {
  const s = { cycles: 0, input: 0, output: 0, cache_read: 0, cache_write: 0, cost: 0 };
  for (const t of list) for (const k in s) s[k] += t[k] || 0;
  return s;
}
// модель как в макете: «claude-opus-5-5» → «opus 5.5», «deepseek-v4 · opencode» → «deepseek v4 · opencode»
function uModel(m) {
  return String(m || "").replace(/(^|\s)claude-/g, "$1").replace(/-(\d+)-(\d+)(?=$|\s|-)/g, " $1.$2").replace(/(\S)-(?=\S)/g, "$1 ");
}
// проект развёрнут: так выбрал пользователь, иначе — выбранный слева проект или первые два
function uOpen(key, i) { return upage.open.has(key) ? upage.open.get(key) : S.selProj ? key === S.selProj : i < 2; }
function uTable(d) {
  const head = `<thead><tr><th>${T("Проект, задача", "Project, task")}</th><th>${T("Модель", "Model")}</th>`
    + `<th title="${esc(T("Сколько раз весь контекст ушёл на сервер и вернулся ответ", "How many times the whole context went to the server and a reply came back"))}">${T("Циклы", "Cycles")}</th>`
    + `<th>${T("Вход", "Input")}</th><th>${T("Выход", "Output")}</th><th>${T("Кэш: чтение", "Cache read")}</th><th>${T("Кэш: запись", "Cache write")}</th>`
    + `<th title="${esc(T("Доля входных токенов, взятых из кэша: чтение / (вход + чтение + запись)", "Share of input tokens served from the cache: read / (input + read + write)"))}">${T("Кэш, %", "Cache hit %")}</th>`
    + `<th>${T("Цена", "Cost")}</th></tr></thead>`;
  if (!d) return head + (upage.err && !upage.busy ? "<tbody></tbody>" : `<tbody><tr><td class="uempty" colspan="9">${T("Загрузка…", "Loading…")}</td></tr></tbody>`);
  const rows = d.rows || [];
  if (!rows.length) return head + `<tbody><tr><td class="uempty" colspan="9">${T("Нет расхода за период", "No usage in this period")}</td></tr></tbody>`;
  const body = [];
  rows.forEach((r, i) => {
    const tasks = r.tasks || [], open = uOpen(r.project, i);
    // в строке проекта — сами модели, без пометки «· opencode» (она есть в строках ревьюера)
    const models = [...new Set(tasks.map(t => uModel(t.model).replace(/ · opencode$/, "")).filter(Boolean))].join(", ");
    body.push(`<tr class="up" aria-expanded="${open}"><td data-uopen="${esc(r.project)}"><span class="chev" aria-hidden="true">›</span>${esc(r.name || r.project)}</td>`
      + `<td>${esc(models)}</td>${uCells(uSum(tasks))}</tr>`);
    if (open) for (const t of tasks) body.push(`<tr class="ur${t.kind === "reviewer" ? " rv" : ""}"><td>${esc(t.label || t.id)}</td><td>${esc(uModel(t.model))}</td>${uCells(t)}</tr>`);
  });
  const tot = d.totals || {};
  body.push(`<tr class="usum"><td>${T("Итого", "Total")}</td><td></td>${uCells({ ...uSum(rows.flatMap(r => r.tasks || [])), cost: tot.cost })}</tr>`);
  return head + `<tbody>${body.join("")}</tbody>`;
}
function uTiles(d) {
  const t = (d && d.totals) || {}, n = t.opencode_tasks || 0;
  const tile = (label, value, sub, tip) => `<div class="utile" title="${esc(tip)}"><div class="tl">${label}</div><div class="tv">${value}</div><div class="ts">${sub}</div></div>`;
  return `<div class="utiles">`
    + tile(T("Токены Claude", "Claude tokens"), utok(t.claude_tokens), T("вход + выход + запись в кэш", "input + output + cache write"),
      T("Без чтения из кэша: оно почти не тратит лимит", "Without cache reads: they barely use the limit"))
    + tile(T("Токены opencode", "opencode tokens"), utok(t.opencode_tokens), T(`ревью: ${n} ${ruTasks(n)}`, `review: ${n} ${pl(n, "task", "tasks")}`),
      T("Ревьюер opencode по всем задачам периода", "The opencode reviewer over all tasks of the period"))
    + tile(T("Кэш, %", "Cache hit %"), (t.cache_percent ?? 0) + "%", T("доля входа из кэша", "share of input from the cache"),
      T("чтение / (вход + чтение + запись)", "read / (input + read + write)"))
    + tile(T("Цена по тарифам API", "Cost at API prices"), umoney(t.cost), T("оценка; на подписке не платится", "an estimate; not paid on a subscription"),
      T("Для сравнения задач между собой", "To compare tasks with each other"))
    + `</div>`;
}
export function renderUsagePage() {
  const box = $("upage");
  if (SERVER || !S.last) return;
  // прежние данные видны, пока грузятся новые (бледнее); «Загрузка…» — только при самой первой загрузке
  const d = upage.data;
  const proj = S.selProj ? S.last.projects.find(p => p.key === S.selProj) : null;
  const at = upage.at && upage.data ? new Date(upage.at).toLocaleTimeString(LOC(), { hour: "2-digit", minute: "2-digit" }) : "";
  const head = `<div class="uhead"><h1>${T("Расход", "Usage")}${proj ? " — " + esc(pname(proj)) : ""}</h1>`
    + (proj ? `<button type="button" class="lk" data-usage-all>${T("Все проекты", "All projects")}</button>` : "")
    + (at ? `<span class="upd">${T("обновлено в ", "updated at ")}${at}</span>` : "") + `</div>`;
  // как в макете: раздел «Лимиты» с карточками, затем «Расход токенов» с переключателем периода справа
  const cards = "limits" in S.last ? `<h2 class="usec">${T("Лимиты", "Limits")}</h2>`
    + `<div class="lcards">${limProviders(S.last.limits).map(limCard).join("")}</div>` : "";
  const tokHead = `<div class="usech"><h2 class="usec">${T("Расход токенов", "Token usage")}</h2>`
    + `<div class="uper" role="radiogroup" aria-label="${esc(T("Период", "Period"))}">`
    + U_PERIODS.map(([v, ru, en]) => `<button type="button" role="radio" data-uperiod="${v}" aria-checked="${v === upage.period}">${T(ru, en)}</button>`).join("")
    + `</div></div>`;
  const unpriced = d && (d.unpriced || []).length ? T(" Без цены (не вошли в сумму): ", " No price (not in the total): ") + d.unpriced.map(shortModel).join(", ") + "." : "";
  const note = T("Учитываются сессии задачи, их сабагенты и ревьюер opencode. «Циклы» — сколько раз модель получила весь контекст сессии и ответила; у ревьюера это шаги opencode. Цена — оценка по тарифам API с учётом модели и кэша: на подписке вы платите не за токены, поэтому важнее лимиты выше. Свои тарифы — <code>prices</code> в <code>~/.aiflow/config.json</code>.",
    "Counts the task's sessions, their subagents and the opencode reviewer. “Cycles” is how many times the model got the whole session context and answered; for the reviewer these are opencode steps. Cost is an estimate at API prices by model and cache: on a subscription you do not pay per token, so the limits above matter more. Your own prices: <code>prices</code> in <code>~/.aiflow/config.json</code>.");
  setHTML(box, head + cards + tokHead + uTiles(d)
    + (upage.err ? `<p class="uerr" role="alert">${esc(upage.err)}</p>` : "")
    + `<div class="uwrap${upage.busy && d ? " loading" : ""}"><table class="ut">${uTable(d)}</table></div>`
    + `<p class="unote">${note}${esc(unpriced)}</p>`);
}
export function openUsage() { showTab("usage"); }

function hours(h) {
  return h == null ? "—" : h < 1 ? Math.round(h * 60) + T(" мин", " min") : h < 48 ? h.toFixed(1) + T(" ч", " h")
    : (h / 24).toFixed(1) + T(" дн", " d");
}

function statRows(rows) {
  return `<table>${rows.map(([n, text]) => `<tr><td class="n">${n}</td><td>${text}</td></tr>`).join("")}</table>`;
}

export function renderStats() {
  const blocks = [];
  for (const p of S.last.projects) {
    const s = p.stats;
    if (!s || !s.tasks) continue;
    const h = s.human, r = s.rounds, cols = [];
    const pct = Math.floor(h.tasks * 100 / s.tasks);
    cols.push(`<div><h4>${T(`Уходили к человеку: ${h.tasks} из ${s.tasks} задач (${pct}%), всего ${h.times} раз`,
      `Went to a human: ${h.tasks} of ${s.tasks} ${pl(s.tasks, "task", "tasks")} (${pct}%), ${h.times} ${pl(h.times, "time", "times")} in all`)}</h4>`
      + (h.codes.length ? statRows(h.codes.map(c => [c.n, esc(c.label)])) : T("ни разу", "never")) + `</div>`);
    if (s.stages.length) cols.push(`<div><h4>${T("Время в стадии", "Time in stage")}</h4>${statRows(s.stages.map(x => [hours(x.median), esc(x.label)]))}</div>`);
    const sum = [];
    if (r.reviewed) sum.push([r.average, T("раунда ревью до одобрения в среднем: ", "review rounds before approval on average: ")
      + Object.entries(r.by_round).map(([k, n]) => `${k} — ${n}`).join(", ")]);
    if (s.hours.tasks) sum.push([hours(s.hours.median), T(`от постановки до готовности (90% задач — до ${hours(s.hours.p90)})`,
      `from giving the task to done (90% of tasks within ${hours(s.hours.p90)})`)]);
    if (s.cost.tasks) sum.push([money(s.cost.median), T(`цена выполненной задачи, всего ${money(s.cost.total)}`,
      `cost of a finished task, ${money(s.cost.total)} in all`)]);
    if ((s.cycles || []).length) cols.push(`<div><h4>${T("Циклов модели на выполненную задачу", "Model cycles per finished task")}</h4>${statRows(s.cycles.map(c => [c.median, esc(c.label)]))}</div>`);
    if (sum.length) cols.push(`<div><h4>${T("Ревью, срок, цена", "Review, time, cost")}</h4>${statRows(sum)}</div>`);
    blocks.push(`<div class="st">${many() ? `<h3>${esc(pname(p))}</h3>` : ""}`
      + `<p>${T(`Задач: ${s.tasks} — выполнено ${s.finished}, снято ${s.cancelled}, идут ${s.active}`,
        `Tasks: ${s.tasks} — finished ${s.finished}, cancelled ${s.cancelled}, running ${s.active}`)}</p>`
      + `<div class="cols">${cols.join("")}</div></div>`);
  }
  $("stats").hidden = blocks.length === 0;
  setHTML($("statsbody"), blocks.join(""));
}

export function tone(t) {
  if (t.state === "merged" || t.state === "done" || t.state === "answered") return "done";
  if (t.state === "needs_human") return "fail";
  if (t.needs) return "waiting";
  if (t.state === "new" || t.state === "approved" || t.state === "ready" || t.state === "cancelled") return "idle";
  return "moving";
}

const REASONS = { manual: ["вручную", "manual"], rate_limit: ["лимит использования", "usage limit"],
  trust: ["нет доверия к папке", "folder not trusted"], base_missing: ["нет базовой ветки", "no base branch"] };
export function reasonName(r) { return REASONS[r] ? T(...REASONS[r]) : r; }

// Кнопки задачи, которая ждёт вас: одни и те же в «Ждут вас» и в бруске текущего шага.
// main — одобрить, ответить, повторить, разрешить пути; open — «Открыть сессию» (если не «Ответить»).
export function waitActs(p, t) {
  const k = esc(p.key), id = esc(t.id), d = dis(p.key, t.id), main = [];
  // план с открытыми вопросами планировщика не одобряется: вместо «Одобрить план» — вопросы и «Ответить»
  const qs = t.state === "plan_review" ? (t.questions || []) : [];
  // сервер не открывает сессии в терминале: «Ответить» и «Открыть сессию» — только у службы
  const answers = !SERVER && qs.length && t.session && t.session.id;
  if (t.state === "plan_review" && !qs.length) main.push(`<button type="button" class="s primary" data-act="approve" data-project="${k}" data-id="${id}"${d}>${T("Одобрить план", "Approve plan")}</button>`);
  if (answers) main.push(`<button type="button" class="s primary" data-act="open_session" data-project="${k}" data-id="${id}" title="${T("Откроет чат планировщика: ответьте там или напишите «реши сам»", "Opens the planner chat: answer there or write “decide yourself”")}">${T("Ответить", "Answer")}</button>`);
  if (t.state === "needs_human") main.push(`<button type="button" class="s primary" data-act="retry" data-project="${k}" data-id="${id}"${d}>${T("Повторить", "Retry")}</button>`);
  if (!SERVER && (t.asks_paths || (/защищ|protected|allow-path/i.test(t.needs || "") && !/classifier (denied|blocked)|auto[- ]mode classifier|permission (rule )?denied/i.test(t.needs || "")))) main.push(`<button type="button" class="s" data-allow="${id}" data-project="${k}"${d}>${T("Разрешить пути…", "Allow paths…")}</button>`);
  const open = !SERVER && t.session && t.session.id && !answers ? `<button type="button" class="s" data-act="open_session" data-project="${k}" data-id="${id}">${T("Открыть сессию", "Open session")}</button>` : "";
  return { main, open, qs };
}

// The top-level statements of this part of the old script, in their order.
export function initUsage() {
  try { const v = localStorage.getItem("aiflow.usagePeriod"); if (U_PERIODS.some(p => p[0] === v)) upage.period = v; } catch (e) {}
}
