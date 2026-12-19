// Goals (kind: goal).
// Moved from the inline script of ui.html; it only declares (no init: it had no top-level statements).
import { S } from "./state.js";
import { SERVER, T, esc, postAction, toast } from "./core.js";
import { dialog, field } from "./dialogs.js";
import { dis, dur, fullTime, time } from "./actions.js";
import { isClosed } from "./columns.js";
import { refOf, stateOf } from "./deps.js";
import { openedKey, stepsWin } from "./bricks.js";
import { render } from "./render.js";
import { failToast } from "./settings.js";
import { load } from "./load.js";

// ---------- цель (kind: goal, макет v2.2.0 GoalRow) ----------
// Состояние цели — goal_info.state из службы: deciding, waiting, human, out, reached, stopped
const plural = (n, one, few, many) => { const a = n % 10, b = n % 100; return a === 1 && b !== 11 ? one : a >= 2 && a <= 4 && (b < 12 || b > 14) ? few : many; };
export const tasksWord = n => T(`${n} ${plural(n, "задача", "задачи", "задач")}`, `${n} task${n === 1 ? "" : "s"}`);
const roundsWord = n => T(`${n} ${plural(n, "круг", "круга", "кругов")}`, `${n} round${n === 1 ? "" : "s"}`);
export const goalNeedsYou = t => !!t.goal_info && (t.goal_info.state === "human" || t.goal_info.state === "out");
// Круг, который показывает цель: сессия цели решает следующий за последним поставленным (и ждёт человека, решая его)
export function goalRound(t) {
  const g = t.goal_info, r = g.round || 0;
  const next = g.state === "deciding" || (g.state === "human" && t.state === "goal_working");
  return next ? Math.max(1, Math.min(r + 1, g.max || r + 1)) : Math.max(r, 1);
}
// Счёт задач круга n: из журнала службы, у круга без записи — по задачам цели на доске
export function goalCur(p, t, n) {
  const e = (t.goal_info.log || []).find(x => x.round === n);
  if (e) return e;
  const of = (p.tasks || []).filter(c => c.goal === t.id && (c.goal_round || 1) === n);
  const merged = of.filter(c => c.state === "merged" || c.state === "done").length, human = of.filter(c => c.state === "needs_human").length;
  const running = of.filter(c => !isClosed(c) && c.state !== "needs_human").length;
  return { round: n, at: null, summary: "", tasks: of.map(c => c.id), total: of.length, merged, running, human, dropped: of.length - merged - running - human };
}
// Круги журнала по порядку; текущий круг без записи (сессия ещё ставит его задачи) — последним
export function goalRounds(p, t, n) {
  const list = [...(t.goal_info.log || [])].sort((a, b) => a.round - b.round);
  if (!list.some(e => e.round === n)) list.push(goalCur(p, t, n));
  return list;
}
// Итог круга по счёту его задач
export function roundResult(e, human) {
  if (e.running > 0) return T(`идут ${e.running}`, `${e.running} running`);
  if (e.human > 0) return T("ждёт человека", "waits for a human");
  if (!e.total) return human ? T("ждёт человека", "waits for a human") : T("решает", "deciding");
  if (e.merged === e.total) return e.total === 1 ? T("смержена", "merged") : T("все смержены", "all merged");
  return T(`смержено ${e.merged} из ${e.total}`, `${e.merged} of ${e.total} merged`);
}
export const goalLastSummary = g => { const l = [...(g.log || [])].sort((a, b) => a.round - b.round).filter(e => e.summary); return l.length ? l[l.length - 1].summary : ""; };
export const goalWaitMin = t => { const at = Date.parse(t.state_at || t.updated_at || ""); return isNaN(at) ? 0 : Math.max(0, (Date.now() - at) / 60000); };
export const goalOutNote = g => T(`Цель не достигнута за ${roundsWord(g.max)}: можно дать ещё круги или снять цель.`, `The goal was not reached in ${roundsWord(g.max)}: you can give more rounds or cancel the goal.`);
export const goalChip = (t, n) => { const g = t.goal_info; return `${T("цель", "goal")} · ${T("круг", "round")} ${n} ${T("из", "of")} ${g.max} · ${T("сделано", "done")} ${g.finished}/${g.tasks}`; };
// Слово состояния и его цвет (класс tword)
export const GOAL_WORD = { deciding: [["решает круг", "deciding"], "goal"], waiting: [["идёт", "running"], "goal"], human: [["ждёт вас", "waiting for you"], "waiting"],
  reached: [["достигнута", "reached"], "ok"], out: [["застряла", "stuck"], "fail"], stopped: [["снята", "cancelled"], "fail"] };
// Кнопки цели: ей нужен человек — «Ответить» (в консоли сессии цели) и «Ещё круги…»; круги кончились — «Ещё 5 кругов» и «Снять цель»
export function goalActs(p, t) {
  const g = t.goal_info, k = esc(p.key), id = esc(t.id), d = dis(p.key, t.id);
  if (g.state === "human") return (!SERVER && t.session && t.session.id ? `<button type="button" class="s primary" data-act="open_session" data-project="${k}" data-id="${id}" title="${T("Ответ даётся в консоли сессии цели", "The answer is given in the goal session's console")}">${T("Ответить", "Answer")}</button>` : "")
    + `<button type="button" class="s" data-goal-more="${id}" data-project="${k}"${d}>${T("Ещё круги…", "More rounds…")}</button>`;
  if (g.state === "out") return `<button type="button" class="s primary" data-goal-rounds="${id}" data-n="5" data-project="${k}"${d}>${T("Ещё 5 кругов", "5 more rounds")}</button>`
    + `<button type="button" class="s ghost" data-cancel="${id}" data-project="${k}"${d}>${T("Снять цель", "Cancel the goal")}</button>`;
  return "";
}
// Брусок сессии цели: что она делает сейчас; название открывает её консоль
export function goalBrick(p, t, n, cur) {
  const g = t.goal_info, k = esc(p.key), id = esc(t.id);
  let name, when, note;
  switch (g.state) {
    case "waiting":
      name = T(`Ждёт круг ${n}`, `Waits for round ${n}`);
      when = T(`идут ${cur.running} из ${cur.total}`, `${cur.running} of ${cur.total} running`);
      note = T("Когда задачи круга закончатся, сессию цели разбудят с их итогами.", "When the round's tasks finish, the goal session is woken with their results.");
      break;
    case "human":
      name = T("Нужен человек", "A human is needed");
      when = T(`ждёт ${dur(goalWaitMin(t))}`, `waiting ${dur(goalWaitMin(t))}`);
      note = t.needs || T("Цели нужен ваш ответ.", "The goal needs your answer.");
      break;
    case "reached":
      name = T("Цель достигнута", "Goal reached");
      when = T(`за ${roundsWord(g.round)}`, `in ${roundsWord(g.round)}`);
      note = t.answer || goalLastSummary(g) || T("Сессия цели подтвердила результат.", "The goal session confirmed the result.");
      break;
    case "out":
      name = T("Круги кончились", "Out of rounds");
      when = `${g.round} ${T("из", "of")} ${g.max}`;
      note = goalOutNote(g);
      break;
    case "stopped":
      name = T("Цель снята", "Goal cancelled");
      when = roundsWord(g.round);
      note = T("Сессия цели остановлена: новых кругов не будет.", "The goal session is stopped: no more rounds.");
      break;
    default:
      name = T(`Решает круг ${n}`, `Deciding round ${n}`);
      when = T("сессия цели работает", "the goal session is working");
      note = n > 1 ? T(`Смотрит итоги круга ${n - 1} и ставит задачи следующего.`, `Reviews the results of round ${n - 1} and queues the tasks of the next one.`)
        : T("Сессия цели изучает проект и ставит задачи первого круга.", "The goal session studies the project and queues the tasks of the first round.");
  }
  const tip = g.state === "human" ? T("Открыть сессию цели — она ждёт ответа", "Open the goal session — it waits for an answer") : T(`Открыть сессию цели — круг ${n}`, `Open the goal session — round ${n}`);
  const headIn = `<span class="bn">${esc(name)}</span>${when ? `<span class="bt">${esc(when)}</span>` : ""}`;
  const head = !SERVER && t.session && t.session.id ? `<button type="button" class="bh go" data-act="open_session" data-project="${k}" data-id="${id}" title="${esc(tip)}">${headIn}</button>` : `<span class="bh">${headIn}</span>`;
  const acts = goalActs(p, t);
  return `<div class="brick goal g-${esc(g.state)}">${head}<div class="note" data-tip="${esc(note)}">${esc(note)}</div>${acts ? `<div class="bacts">${acts}</div>` : ""}</div>`;
}
export const goalOpen = new Map();
// Раскрытые и свёрнутые круги цели: ключ «ссылка цели#круг»; без записи — раскрыт только текущий круг
export const roundOpen = new Map();
const CHEV_S = `<svg class="gr-chev" width="10" height="10" viewBox="0 0 12 12" aria-hidden="true"><path d="M4 2l4 4-4 4" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round" stroke-linejoin="round"/></svg>`;
// Строка смерженной задачи прошлого круга: id, название, когда смержена, метка PR; справа место под «Все шаги».
// Задачи нет в данных — только её id
function pastTask(p, c, id) {
  if (!c) return `<div class="gr-it"><span class="gr-ok" aria-hidden="true">✓</span><span class="gr-id">${esc(id)}</span></div>`;
  const at = c.state_at || c.updated_at;
  const meta = at ? `<span class="gr-meta" title="${esc(fullTime(at))}">${T("смержена", "merged")} ${esc(time(at))}</span>` : "";
  const pr = c.pr ? (c.pr_url ? `<a class="chip pr pr-merged" href="${esc(c.pr_url)}" target="_blank" rel="noopener noreferrer">PR #${esc(c.pr)}</a>` : `<span class="chip pr pr-merged">PR #${esc(c.pr)}</span>`) : "";
  // the same button and window as a live row: the window comes from bricks.js (it opens under the line, over the card width)
  const sw = stepsWin(p, c, stateOf(p, c), openedKey(p, c));
  return `<div class="gr-it"><span class="gr-ok" aria-hidden="true">✓</span><span class="gr-id">${esc(c.id)}</span><span class="gr-title">${esc(c.title)}</span>`
    + `<span class="gr-end">${meta}${pr}<span class="gr-steps">${sw.btn}</span></span>${sw.pop}</div>`;
}
// Все круги цели строками: прошлые (свёрнуты, внутри их смерженные задачи), текущий (раскрыт, внутри curBody) и будущие до лимита (свёрнуты).
// Достигнутая цель — все круги прошлые, у снятой будущих кругов нет
export function goalRoundList(p, t, n, curBody) {
  const g = t.goal_info, me = refOf(p.key, t.id), done = g.state === "reached", stopped = g.state === "stopped";
  const log = new Map(goalRounds(p, t, n).map(e => [e.round, e]));
  const last = done ? Math.max(n, ...log.keys()) : stopped ? n : Math.max(g.max || 0, n, ...log.keys());
  const byId = new Map((p.tasks || []).map(c => [c.id, c]));
  let html = "";
  for (let r = 1; r <= last; r++) {
    const kind = done || r < n ? "past" : r === n ? "cur" : "future", e = log.get(r), key = `${me}#${r}`;
    const open = roundOpen.has(key) ? roundOpen.get(key) : kind === "cur";
    const ids = e && e.tasks ? e.tasks : [];
    const sum = kind === "future" ? T("впереди", "ahead") : e && e.summary ? e.summary : ids.join(", ");
    const res = kind === "future" || !e ? "" : kind === "past" && !e.total ? T("задач не было", "no tasks") : roundResult(e, kind === "cur" && g.state === "human") + (e.total ? " · " + tasksWord(e.total) : "");
    let body = "";
    if (open) {
      if (kind === "future") body = `<div class="gr-note">${esc(T(`Задачи круга поставит сессия цели, когда закончится круг ${r - 1}.`, `The goal session queues the round's tasks when round ${r - 1} ends.`))}</div>`;
      else if (kind === "cur") body = curBody;
      else {
        const items = ids.map(id => [id, byId.get(id)]).filter(([, c]) => !c || c.state === "merged" || c.state === "done");
        body = items.length ? `<div class="gcard gr-items">${items.map(([id, c]) => pastTask(p, c, id)).join("")}</div>` : `<div class="gr-note">${esc(T("В этом круге задач не было.", "There were no tasks in this round."))}</div>`;
      }
    }
    html += `<div class="gr ${kind}${open ? " open" : ""}"><button type="button" class="gr-head" data-ground="${esc(key)}" aria-expanded="${open}" title="${esc((open ? T("Свернуть круг ", "Collapse round ") : T("Показать круг ", "Show round ")) + r)}">`
      + `${CHEV_S}<span class="gr-mark" aria-hidden="true">${kind === "past" ? "✓" : ""}</span><span class="gr-n">${esc(T(`Круг ${r}`, `Round ${r}`))}</span>`
      + `<span class="gr-sum">${esc(sum)}</span><span class="gr-res">${esc(res)}</span></button>${open ? `<div class="gr-body">${body}</div>` : ""}</div>`;
  }
  return `<div class="gr-list">${html}</div>`;
}
export function setGoalLog(ref) {
  S.openGoalLog = ref;
  if (ref) { S.openMenu = null; S.openSteps = null; }
  if (S.last) render(S.last);
  if (ref) document.querySelector(".gpop .spx")?.focus();
}
export function goalLogDrop() {
  S.openGoalLog = null;
  document.querySelectorAll(".gpop").forEach(n => n.remove());
  document.querySelectorAll('.glog[aria-expanded="true"]').forEach(b => b.setAttribute("aria-expanded", "false"));
}
// Кнопка «Журнал кругов» и её окно: что сессия цели решила в каждом круге, его задачи и «решение» — консоль сессии цели
export function goalLog(p, t, n) {
  const me = refOf(p.key, t.id), open = S.openGoalLog === me, k = esc(p.key), id = esc(t.id);
  const btn = `<button type="button" class="glog" data-glog="${esc(me)}" aria-haspopup="dialog" aria-expanded="${open}" title="${T("Что сессия цели решила в каждом круге", "What the goal session decided in each round")}">`
    + `<span>${T("Журнал кругов", "Round log")}</span><svg width="10" height="10" viewBox="0 0 10 10" aria-hidden="true"><path d="M2 3.5l3 3 3-3" fill="none" stroke="currentColor" stroke-width="1.4" stroke-linecap="round" stroke-linejoin="round"/></svg></button>`;
  if (!open) return { btn, pop: "" };
  const can = !SERVER && t.session && t.session.id, human = t.goal_info.state === "human";
  const rows = goalRounds(p, t, n).map(e => {
    const isCur = e.round === n, list = e.tasks || [];
    return `<div class="grow${isCur ? " cur" : ""}"><span class="gmark" aria-hidden="true">${esc(e.round)}</span><span class="gbody">`
      + `<span class="gname">${esc(T(`Круг ${e.round} · `, `Round ${e.round} · `) + roundResult(e, isCur && human))}</span>`
      + (e.summary ? `<span class="gsum">${esc(e.summary)}</span>` : "")
      + `<span class="gtasks">${esc(list.length ? T("задачи: ", "tasks: ") + list.join(", ") : T("задач пока нет", "no tasks yet"))}</span></span>`
      + `<button type="button" class="gdec"${can ? ` data-act="open_session" data-project="${k}" data-id="${id}"` : " disabled"} title="${T("Сессия цели в этом круге — открыть консоль", "The goal session in this round — open the console")}">${T("решение", "decision")}</button></div>`;
  }).join("");
  const pop = `<div class="gpop" role="dialog" aria-label="${esc(T(`Журнал кругов цели ${t.id}`, `Round log of goal ${t.id}`))}">`
    + `<div class="gph"><b>${esc(T("Журнал кругов", "Round log") + " · " + goalChip(t, n))}</b><button type="button" class="spx" data-glog-close aria-label="${T("Закрыть", "Close")}">✕</button></div>`
    + rows + `<div class="gfoot">${T("Задачи цели идут без вас: их планы одобряет очередь. Цель позовёт, если ей нужен человек.", "The goal's tasks run without you: the queue approves their plans. The goal calls you if it needs a human.")}</div></div>`;
  return { btn, pop };
}
// «Ещё круги…»: окно с числом кругов (5 / 10 / 20), действие goal_rounds; «Ещё 5 кругов» — сразу
export async function goalMore(key, id) {
  const n = await dialog({
    title: T(`Ещё круги для цели ${id}`, `More rounds for goal ${id}`), ok: T("Дать круги", "Give the rounds"),
    body: `<label class="f">${T("Сколько кругов добавить", "How many rounds to add")}<select name="n"><option selected>5</option><option>10</option><option>20</option></select></label>`,
    read: f => Number(field(f, "n").value),
  });
  if (n) return goalRoundsAdd(key, id, n);
}
export async function goalRoundsAdd(key, id, n) {
  try {
    await postAction({ action: "goal_rounds", project: key, id, value: n });
    toast(T(`Цели ${id}: ещё кругов — ${n}`, `Goal ${id}: ${n} more rounds`));
    setTimeout(load, 600);
  } catch (err) { failToast(err); }
}
