// Step bricks of a task row and the «All steps» window.
// Moved from the inline script of ui.html; main.js calls initBricks() in the old statement order.
import { S } from "./state.js";
import { SERVER, STATIONS_EN, T, esc } from "./core.js";
import { dur, stepTitle, time } from "./actions.js";
import { isEnded } from "./columns.js";
import { blockerChip, describe, refOf, stepCount } from "./deps.js";
import { ciDot } from "./ci.js";
import { render } from "./render.js";
import { conKey, conTab } from "./console.js";
import { conItemOf } from "./console-panel.js";

let WIDE;
export function stepMin(t, i) { const s = (t.steps || []).find(x => x.step === i); return s && s.minutes ? s.minutes : 0; }
// Сессии задачи по шагам доски (session_steps из состояния): значок консоли на бруске, половинки раундов ревью, лента
// в шапке консоли. Только локальная панель: консоль и журналы сессий — у службы, на сервере их нет.
export const SS_ICON = `<svg width="14" height="14" viewBox="0 0 16 16" aria-hidden="true"><rect x="1.5" y="2.5" width="13" height="11" rx="1.5" fill="none" stroke="currentColor" stroke-width="1.3"/><path d="M4.5 6.5l2 1.75-2 1.75M8.5 10.5h3" fill="none" stroke="currentColor" stroke-width="1.3" stroke-linecap="round" stroke-linejoin="round"/></svg>`;
export const SS_ROLE = { planner: () => T("планировщик", "planner"), worker: () => T("исполнитель", "worker"), reviewer: () => T("ревьюер opencode", "opencode reviewer") };
export const ssRole = (s) => (SS_ROLE[s.role] || (() => s.role || ""))();
export const ssItems = (t) => SERVER ? [] : ((t && t.session_steps) || {}).items || [];
export const ssAttrs = (p, t, key) => `data-sstep="${esc(key)}" data-project="${esc(p.key)}" data-id="${esc(t.id)}"`;
// состояние половинки раунда: run | wait | fail | idle | done, нет сессии — next, одобренный раунд без правок — ok.
// idle — сессия закончила ход и жива (claude attach откроет её): вид как у пройденной, слово своё
const SS_MARK = { done: " ✓", idle: " ✓", run: " ●", wait: " !", fail: " ✗", next: "", ok: " ✓" };
export const ssWord = (s) => ({ done: T("пройдено", "passed"), idle: T("ждёт хода", "idle"), run: T("идёт", "running"), wait: T("ждёт вас", "waits for you"), fail: T("упало", "failed"),
  next: T("впереди", "ahead"), ok: T("одобрено", "approved") })[s];
// Сессия, которая продолжает sid (пробуждение подняло её новой сессией), — до конца цепочки; без продолжения — null
export function ssContinuation(items, sid) {
  let at = sid, next = null;
  for (let i = 0; i < 50; i++) {
    const n = items.find(x => x.kind === "claude" && x.continues === at);
    if (!n || n.sid === sid) break;
    next = at = n.sid;
  }
  return next;
}
// Сессии шага i по session_steps; последняя — та, что открывает брусок шага
const ssOfStep = (t, i) => ssItems(t).filter(s => s.step === i);
const ssLast = (list) => list.length ? list[list.length - 1] : null;
// Шаг, который показывает строка: текущий; у закрытой задачи — последний
const rowStep = (t) => Math.max(0, Math.min(t.stage ?? 0, S.STATIONS.length - 1));
// Текущая сессия задачи (её открывает голова строки): последняя сессия текущего шага; у шага без сессий («Ждёт ревью»,
// «Мерж», «Готово») — последняя сессия задачи
export function headItem(t) {
  return ssLast(ssOfStep(t, rowStep(t))) || ssLast(ssItems(t));
}
// Сессия для «Во внешнем терминале»: claude attach умеет только сессии Claude — последняя такая на текущем шаге, иначе
// последняя у задачи, иначе сессия задачи из состояния
export function extSid(t) {
  const claude = (list) => ssLast(list.filter(s => s.kind === "claude"));
  const s = claude(ssOfStep(t, rowStep(t))) || claude(ssItems(t));
  return s ? s.sid : (t.session && t.session.id) || "";
}
// Ключ сессии задачи, открытой сейчас в её вкладке консоли, или ""
export function openedKey(p, t) {
  if (SERVER) return "";
  const c = conTab(conKey(p.key, t.id)), s = c ? conItemOf(c) : null;
  return s ? s.key : "";
}
// Половинки раунда: [вид, ключ сессии или null, подпись, подсказка]
function ssHalves(r) {
  const st = (h) => h ? h.state : "next";
  const tip = (part, s, key) => T(`Раунд ${r.n}, ${part}: ${ssWord(s)}`, `Round ${r.n}, ${part}: ${ssWord(s)}`) + (key && !SERVER ? T(" — открыть консоль", " — open the console") : "");
  const rv = st(r.review), out = [[rv, r.review && r.review.key, T("ревью", "review"), tip(T("ревью (ревьюер opencode)", "review (opencode reviewer)"), rv, r.review)]];
  if (r.approved) out.push(["ok", null, T("одобрено", "approved"), T(`Раунд ${r.n}: одобрено, правок нет`, `Round ${r.n}: approved, no fixes`)]);
  else { const fx = st(r.fix); out.push([fx, r.fix && r.fix.key, T("правки", "fixes"), tip(T("правки (исполнитель)", "fixes (worker)"), fx, r.fix)]); }
  return out;
}
// Раунды на текущем бруске «Ревью»: метки lead (сессии прежних шагов), р<n> и две половинки; на сервере — подписи без
// кнопок. opened — ключ сессии, открытой в консоли (сплошная обводка половинки)
function ssRounds(p, t, opened, lead) {
  const rounds = ((t.session_steps || {}).rounds) || [];
  if (!rounds.length && !lead) return "";
  return `<div class="rnds" role="group" aria-label="${T("Раунды ревью", "Review rounds")}">` + lead + rounds.map(r =>
    `<span class="rnd"><span class="rn">${T("р", "r")}${r.n}</span>` + ssHalves(r).map(([s, key, label, tip]) => {
      const text = esc(label + SS_MARK[s]);
      const ring = key && key === opened ? " opened" : "";
      return key && !SERVER ? `<button type="button" class="rh ${s}${ring}" ${ssAttrs(p, t, key)} title="${esc(tip)}">${text}</button>`
        : `<span class="rh ${s}" title="${esc(tip)}"${key || s === "ok" ? "" : ` aria-disabled="true"`}>${text}</span>`;
    }).join("") + `</span>`).join("") + `</div>`;
}
const REVIEW = 5;  // «Ревью»: половинки раундов на его бруске, точка CI в окне «Все шаги» после него
const PLAN = 1, DISCUSS = 2, IMPL = 3;  // «План», «Обсуждение», «Реализация»
// вид метки сессии — как у половинки раунда (state сессии из session_steps.items)
const SS_TONE = { working: "run", waiting: "wait", failed: "fail", idle: "idle" };
const ssTone = (s) => SS_TONE[s.state] || "done";
// Сессии прежних шагов, которые брусок показывает метками [сессия, подпись]: на «Ревью» — разработка (последняя сессия
// «Реализации»); на «Плане» во время ревью плана и на «Обсуждении» — сам план (последняя сессия планировщика) и ревью
// плана, чтобы план открывался одним щелчком. На «Плане» без ревью брусок и так открывает план — меток нет
function ssLeads(t, stage) {
  if (stage === REVIEW) {
    const dev = ssLast(ssOfStep(t, IMPL).filter(s => !s.half));
    return dev ? [[dev, T("разработка", "development")]] : [];
  }
  if (stage !== PLAN && stage !== DISCUSS) return [];
  const onPlan = ssOfStep(t, PLAN), plan = ssLast(onPlan.filter(s => s.kind === "claude")), revs = onPlan.filter(s => s.kind === "reviewer");
  if (!plan || (stage === PLAN && !revs.length)) return [];
  return [[plan, T("план", "plan")], ...revs.map((s, j) => [s, T("ревью плана", "plan review") + (revs.length > 1 ? " " + (j + 1) : "")])];
}
// Метки ssLeads кнопками (ssItems на сервере пуст: там меток нет)
function ssLeadChips(p, t, stage, opened) {
  return ssLeads(t, stage).map(([s, label]) => {
    const k = ssTone(s), ring = s.key === opened ? " opened" : "";
    const tip = `${label}: ${ssWord(k)} · ${ssRole(s)}${s.started_at ? " · " + time(s.started_at) : ""}` + T(" — открыть консоль", " — open the console");
    return `<button type="button" class="rh lead ${k}${ring}" ${ssAttrs(p, t, s.key)} title="${esc(tip)}">${esc(label + SS_MARK[k])}</button>`;
  }).join("");
}
// Время на текущем шаге; раунд ревью — в описании («раунд 2 из 5»)
function stepWhen(t, i) {
  // a closed task (v2.2.0 StatesRows): the brick says when it was merged or cancelled
  if (isEnded(t) && (t.state === "merged" || t.state === "cancelled") && (t.state_at || t.updated_at))
    return time(t.state_at || t.updated_at);
  const live = !isEnded(t), m = live ? stepMin(t, i) : 0;
  return [m ? dur(m) : "", live && !t.rounds && t.review_lock ? T("на ревью", "in review") : ""].filter(Boolean).join(" · ");
}
// Брусок строки (дизайн v2.2.0): один — текущий шаг, у закрытой задачи — последний; остальные шаги — в окне «Все шаги».
// Щелчок по бруску (кроме кнопок внутри) открывает последнюю сессию шага, у шага без сессий — сессию головы строки.
// opened — ключ сессии в консоли (сплошная обводка), pv — ключ, который откроет голова строки (пунктир при наведении на неё)
export function bricks(p, t, st, extra, opened, pv) {
  const stage = rowStep(t);
  const spent = stepTitle(t, stage), when = stepWhen(t, stage);  // время и циклы шага — по наведению
  const desc = describe(t, st);
  const chips = st.blockers.map(b => blockerChip(p, b)).join("") + (extra.ci || "");
  const by = st.kind === "blocked" && st.worst ? " by-" + st.worst : "";
  // название бруска открывает то же, что голова строки, если её сессия на этом шаге; иначе последнюю сессию шага;
  // у шага без своих сессий (сессия планировщика записана на шаг «План», а задача уже на «Обсуждении») — то же, что голова
  const list = ssOfStep(t, stage), own = list.filter(s => !s.half), now = SERVER ? null : headItem(t);
  const target = now && now.step === stage ? now : ssLast(list) || now;
  const lead = ssLeadChips(p, t, stage, opened);
  const rounds = stage === REVIEW ? ssRounds(p, t, opened, lead)
    : lead ? `<div class="rnds" role="group" aria-label="${T("Сессии плана", "Plan sessions")}">${lead}</div>` : "";
  // пунктир при наведении на голову строки — всегда на текущем бруске
  const ring = opened && own.some(s => s.key === opened) ? " opened" : pv ? " pv" : "";
  const openTip = !target ? "" : own.length > 1
    ? T(`Открыть консоль — ${ssRole(target)} · ${time(target.started_at)} (сессий шага: ${own.length})`, `Open the console — ${ssRole(target)} · ${time(target.started_at)} (step sessions: ${own.length})`)
    : T(`Открыть консоль — ${ssRole(target)}`, `Open the console — ${ssRole(target)}`) + (target.started_at ? " · " + time(target.started_at) : "");
  const tip = [openTip, spent].filter(Boolean).join("\n");
  const count = own.length > 1 ? `<span class="bcount" title="${esc(T(`Сессий: ${own.length} — щелчок по названию открывает текущую, остальные в окне «Все шаги»`, `Sessions: ${own.length} — a click on the name opens the current one, the others are in the “All steps” window`))}">×${own.length}</span>` : "";
  // a closed task names its end («Смержена», «Снята на реализации»), the others the step
  const AT_RU = ["очереди", "плане", "обсуждении", "реализации", "ожидании ревью", "ревью", "мерже", "готовности"];
  const bname = t.state === "merged" ? T("Смержена", "Merged")
    : t.state === "cancelled" ? T("Снята на " + AT_RU[stage], "Cancelled at " + STATIONS_EN[stage]) : S.STATIONS[stage];
  const headIn = `<span class="bn">${esc(bname)}</span>${when ? `<span class="bt">${esc(when)}</span>` : ""}${count}`;
  const head = target ? `<button type="button" class="bh go" ${ssAttrs(p, t, target.key)} data-tip="${esc(tip)}" aria-label="${esc(S.STATIONS[stage] + ". " + openTip)}">${headIn}</button>`
    : `<span class="bh"${tip ? ` data-tip="${esc(tip)}"` : ""}>${headIn}</span>`;
  // щелчок по любому месту бруска открывает сессию; кнопки внутри (раунды, метки, действия) делают своё — см. version.js
  const body = target ? ` data-bopen="${esc(target.key)}" data-project="${esc(p.key)}" data-id="${esc(t.id)}"` : "";
  return `<div class="brick cur ${st.kind}${WIDE.has(st.kind) ? " wide" : ""}${by}${body ? " go" : ""}${ring}"${body}>`
    + head + rounds
    + (desc ? `<div class="note" data-tip="${esc(desc)}">${esc(desc)}</div>` : "")
    + (chips ? `<div class="bchips">${chips}</div>` : "")
    + (extra.acts ? `<div class="bacts">${extra.acts}</div>` : "") + `</div>`;
}
export function setSteps(ref) {
  S.openSteps = ref;
  if (ref) S.openMenu = null;
  if (S.last) render(S.last);
  if (ref) document.querySelector(".steppop .splink:not(:disabled), .steppop .spx")?.focus();
}
// Закрыть окно без перерисовки доски: щелчок мимо идёт дальше (метка CI, меню, брусок), и его элемент должен остаться в DOM —
// окно CI берёт его как якорь. Следующий render строит доску уже без окна
export function stepsDrop() {
  S.openSteps = null;
  document.querySelectorAll(".steppop").forEach(n => n.remove());
  document.querySelectorAll('.allsteps[aria-expanded="true"]').forEach(b => b.setAttribute("aria-expanded", "false"));
}
const SP_TONE ={ run: "run", wait: "wait", fail: "fail", hold: "idle", queue: "idle", blocked: "idle" };
// Кнопка «Все шаги» и её окно: шаги по порядку (пропущенные — нет), у каждого — его сессии, у «Ревью» — раунды.
// Открытая сессия — залитая кнопка «… · в консоли»; синяя точка и рамка у «Все шаги» — открыта сессия другого шага.
// Окно позиционируется в CSS по ближайшему .bwrap: годится для любой задачи по её данным (p, t, st)
export function stepsWin(p, t, st, opened) {
  const me = refOf(p.key, t.id), shown = rowStep(t), skipped = new Set(t.skipped || []), ended = isEnded(t);
  const steps = [];
  for (let i = 0; i < S.STATIONS.length; i++) if (!skipped.has(i) || i === shown) steps.push(i);
  if (steps.length < 2) return { btn: "", pop: "" };
  const elseOpen = !!opened && ssItems(t).some(s => s.key === opened && s.step !== shown);
  const open = S.openSteps === me;
  const tip = (elseOpen ? T("В консоли открыта сессия другого шага. ", "A session of another step is open in the console. ") : "")
    + T("Все шаги задачи и их сессии", "All steps of the task and their sessions");
  const btn = `<button type="button" class="allsteps${elseOpen ? " else" : ""}" data-steps="${esc(me)}" aria-haspopup="dialog" aria-expanded="${open}" title="${esc(tip)}">`
    + `<span>${T("Все шаги", "All steps")}</span>${elseOpen ? `<span class="sdot" aria-hidden="true"></span>` : ""}`
    + `<svg width="10" height="10" viewBox="0 0 10 10" aria-hidden="true"><path d="M2 3.5l3 3 3-3" fill="none" stroke="currentColor" stroke-width="1.4" stroke-linecap="round" stroke-linejoin="round"/></svg></button>`;
  if (!open) return { btn, pop: "" };
  const link = (key, label, tip, live) => {
    const on = !!key && key === opened, can = !!key && !SERVER, more = T(" — открыть консоль", " — open the console");
    return `<button type="button" class="splink${on ? " on" : live ? " live" : ""}"${can ? " " + ssAttrs(p, t, key) : " disabled"} title="${esc(tip + (can && !tip.endsWith(more) ? more : ""))}">`
      + esc(on ? label + T(" · в консоли", " · in the console") : label) + `</button>`;
  };
  const rounds = ((t.session_steps || {}).rounds) || [];
  // у закрытой задачи все шаги пройдены: текущего нет
  const cur = ended ? -1 : shown;
  const rows = steps.map(i => {
    const isCur = i === cur, past = ended || i < cur;
    const list = ssOfStep(t, i), own = list.filter(s => !s.half);
    const links = own.map((s, j) => link(s.key, ssRole(s) + (own.length > 1 ? " " + (j + 1) : ""), ssRole(s) + (s.started_at ? " · " + time(s.started_at) : ""), s.state === "working"));
    if (i === REVIEW) for (const r of rounds) for (const [s, key, label, tip] of ssHalves(r)) {
      if (!key && s === "next") continue;  // правок этого раунда ещё нет
      links.push(link(key, `${T("р", "r")}${r.n} ${label}${key ? SS_MARK[s] : ""}`, tip, s === "run"));  // «р2 одобрено» — без значка
    }
    const m = isCur ? "" : stepMin(t, i);
    const sub = [isCur ? stepWhen(t, i) : m ? dur(m) : "", isCur ? describe(t, st) : ""].filter(Boolean).join(" · ");
    const cls = isCur ? " cur k-" + (SP_TONE[st.kind] || "ink") : past ? " past" : "";
    const spent = stepTitle(t, i);
    return `<div class="sprow${cls}">`
      + `<span class="spmark" aria-hidden="true">${past ? "✓" : ""}</span>`
      + `<span class="spbody"><span class="spname"${spent ? ` title="${esc(spent)}"` : ""}>${esc(S.STATIONS[i])}${i === REVIEW && past ? ciDot(t) : ""}</span>${sub ? `<span class="spsub">${esc(sub)}</span>` : ""}</span>`
      + (links.length ? `<span class="splinks">${links.join("")}</span>` : "") + `</div>`;
  });
  const sc = ended ? null : stepCount(t);
  const pop = `<div class="steppop" role="dialog" aria-label="${T("Шаги задачи", "Task steps")} ${esc(t.id)}">`
    + `<div class="sph"><b>${T("Шаги задачи", "Task steps")}${sc ? ` · ${sc.n}/${sc.total}` : ""}</b>`
    + `<button type="button" class="spx" data-steps-close aria-label="${T("Закрыть", "Close")}">✕</button></div>${rows.join("")}</div>`;
  return { btn, pop };
}

// The top-level statements of this part of the old script, in their order.
export function initBricks() {
  WIDE = new Set(["run", "wait", "fail", "hold", "queue", "blocked", "cancelled"]);
}
