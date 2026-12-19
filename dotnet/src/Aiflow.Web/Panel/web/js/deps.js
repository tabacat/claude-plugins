// Dependencies between tasks and the task state.
// Moved from the inline script of ui.html; it only declares (no init: it had no top-level statements).
import { S } from "./state.js";
import { T, esc } from "./core.js";
import { findTask } from "./dialogs.js";
import { time } from "./actions.js";
import { tone } from "./usage.js";
import { isEnded } from "./columns.js";

// ---------- зависимости между задачами ----------
// depends_on: «id» — задача этого проекта, «проект/id» — другого (проект — имя папки репозитория).
function depRef(p, d) {
  const i = d.lastIndexOf("/");
  if (i < 0) return { key: p.key, id: d };
  const name = d.slice(0, i), id = d.slice(i + 1);
  const q = S.last.projects.find(x => x.name === name || x.repo === name);
  return q ? { key: q.key, id } : { key: null, id, name };
}
export function depTask(p, d) { const r = depRef(p, d); return r.key ? findTask(r.key, r.id) : null; }
export const refOf = (key, id) => key + "|" + id;
export function taskAt(ref) { const i = ref.lastIndexOf("|"); return findTask(ref.slice(0, i), ref.slice(i + 1)); }
// граф «ждёт» (up) и «держит» (down): строится при каждой отрисовке по всем загруженным проектам
let depGraph = { up: new Map(), down: new Map() };
export function buildDeps() {
  const up = new Map(), down = new Map();
  const add = (m, a, b) => { if (!m.has(a)) m.set(a, []); m.get(a).push(b); };
  for (const p of S.last.projects) for (const t of p.tasks || []) for (const d of t.depends_on || []) {
    const r = depRef(p, d);
    if (!r.key) continue;
    add(up, refOf(p.key, t.id), refOf(r.key, r.id));
    add(down, refOf(r.key, r.id), refOf(p.key, t.id));
  }
  depGraph = { up, down };
}
export function related(start) {
  const seen = new Set([start]);
  for (const dir of [depGraph.up, depGraph.down]) {
    const stack = [start];
    while (stack.length) for (const n of dir.get(stack.pop()) || []) if (!seen.has(n)) { seen.add(n); stack.push(n); }
  }
  return seen;
}
function depKind(t) {
  if (!t) return "none";
  if (t.state === "cancelled" || t.state === "needs_human") return "fail";
  const tn = tone(t);
  return tn === "done" ? "done" : tn === "waiting" ? "wait" : tn === "moving" && !t.hold ? "run" : "hold";
}
// Чего задача в очереди ждёт сейчас (waits_for): каждая запись держит задачу, в том числе снятая зависимость.
// Служба дописывает к записи пояснение в скобках («x (снята)», «lib/x (идёт Publish)»): ссылка — до него,
// пояснение уходит в подсказку метки. Метки — в бруске текущего шага; самая тревожная (упала → ждёт вас → идёт)
// красит его пунктир.
export function blockersOf(p, t) {
  return (t.waits_for || []).map(raw => {
    const m = /^(.*?) \(([^()]*)\)$/.exec(String(raw)), d = m ? m[1] : String(raw), note = m ? m[2] : "";
    const r = depRef(p, d), dt = r.key ? findTask(r.key, r.id) : null;
    return { d, note, r, dt, kind: r.key ? depKind(dt) : "none" };
  });
}
const BLOCK_RANK = { fail: 3, wait: 2, run: 1 };
function worstBlocker(list) {
  let w = "";
  for (const b of list) if ((BLOCK_RANK[b.kind] || 0) > (BLOCK_RANK[w] || 0)) w = b.kind;
  return w;
}
export function blockerChip(p, b) {
  const note = b.note ? "\n" + b.note : "";
  if (!b.r.key) return `<span class="chip pill dep-none" data-tip="${esc(T("Проект не загружен в панели", "The project is not loaded in the panel") + note)}">${esc(b.r.name)} / ${esc(b.r.id)}</span>`;
  const ref = refOf(b.r.key, b.r.id), dt = b.dt;
  const label = b.r.key === p.key ? b.r.id : b.d;
  const tip = (dt ? `${dt.title || ""}\n${dt.label}${dt.needs ? ": " + dt.needs : ""}` : T("Задача не найдена", "The task is not found")) + note;
  return `<button type="button" class="chip pill dep-${b.kind}${S.hl === ref ? " on" : ""}" data-hl="${esc(ref)}" data-tip="${esc(tip)}">${esc(label)}</button>`;
}
// Номер текущего шага среди не пропущенных и их число: «3/6»; null, если стадия неизвестна
export function stepCount(t) {
  const stage = t.stage;
  if (!Number.isInteger(stage) || stage < 0 || stage >= S.STATIONS.length) return null;
  const skipped = new Set(t.skipped || []);
  let total = 0, n = 0;
  for (let i = 0; i < S.STATIONS.length; i++) if (!skipped.has(i)) { total++; if (i <= stage) n++; }
  if (!total || skipped.has(stage)) return null;
  return { n, total };
}

// ---------- состояние задачи ----------
// Вид задачи — одно решение для точки, слова состояния и цвета бруска текущего шага (первое совпадение).
// kind: run, wait, fail, hold, queue, blocked, merged, ok (выполнена, ответ дан), cancelled.
export function stateOf(p, t) {
  const s = t.state, blockers = (s === "new" || s === "approved") ? blockersOf(p, t) : [];
  const worst = worstBlocker(blockers);
  const of = (kind, word, wcls, dot) => ({ kind, word, wcls, dot, blockers, worst });
  if (s === "merged") return of("merged", T("смержена", "merged"), "merged", "merged");
  if (s === "done") return of("ok", T("выполнена", "done"), "done", "done");
  if (s === "answered") return of("ok", T("ответ дан", "answered"), "done", "done");
  if (s === "cancelled") return of("cancelled", T("снята", "cancelled"), "fail", "cancelled");
  if (s === "needs_human") return of("fail", T("застряла", "stuck"), "fail", "fail");
  if (t.hold) return of("hold", T("на паузе", "paused"), "idle", "idle");
  if (t.needs) return of("wait", T("ждёт вас", "waiting for you"), "waiting", "waiting");
  if (blockers.length) return of("blocked", T("ждёт задачу", "waiting for a task"), worst === "fail" ? "fail" : "idle", "blocked");
  if (s === "new" || s === "approved") return of("queue", T("в очереди", "queued"), "idle", "idle");
  return of("run", T("идёт", "running"), "moving", "moving");
}
const cap = (s) => s ? s[0].toUpperCase() + s.slice(1) : "";
// Что происходит, простыми словами: вторая строка бруска текущего шага
export function describe(t, st) {
  const s = t.state, when = time(t.state_at || t.updated_at);
  if (s === "needs_human") return cap(t.needs || T("нужен человек", "needs you")) + (t.action ? "\n" + T("Что сделать: ", "What to do: ") + t.action : "");
  if (t.needs) return cap(t.needs);
  if (st.blockers.length) return T("Начнётся после:", "Starts after:");
  if (s === "merged") return T(`Смержена ${when}`, `Merged ${when}`);
  if (s === "done") return T(`Выполнена ${when}`, `Done ${when}`);
  if (s === "answered") return T(`Ответ дан ${when}`, `Answered ${when}`);
  if (s === "cancelled") return T(`Снята ${when}`, `Cancelled ${when}`);
  if (t.activity) return cap(t.activity);
  if (s === "new") return T("Ждёт свободного места в очереди.", "Waiting for a free slot in the queue.");
  if (s === "planning") return T("Планировщик изучает код и пишет план.", "The planner reads the code and writes the plan.");
  if (s === "approved") return T("План одобрен, ждёт свободного исполнителя.", "The plan is approved, waiting for a free worker.");
  if (s === "in_progress") return T("Исполнитель пишет код и прогоняет проверки.", "The worker writes the code and runs the checks.");
  if (s === "ready") return T("PR ждёт ревьюера.", "The PR is waiting for the reviewer.");
  if (s === "in_review") return t.rounds ? T(`Ревьюер читает изменения, раунд ${t.rounds} из ${t.max_rounds}.`, `The reviewer reads the changes, round ${t.rounds} of ${t.max_rounds}.`)
    : T("Ревьюер читает изменения.", "The reviewer reads the changes.");
  if (s === "discussing") return T("Идёт обсуждение в сессии.", "A discussion is going on in the session.");
  return "";
}
export function holdsChip(p, t) {
  const me = refOf(p.key, t.id);
  const held = (depGraph.down.get(me) || []).map(taskAt).filter(x => x && !isEnded(x));
  if (!held.length) return "";
  return `<button type="button" class="chip pill holds${S.hl === me ? " on" : ""}" data-hl="${esc(me)}" data-tip="${esc(T("Ждут эту задачу: ", "Waiting for this task: ") + held.map(x => x.id).join(", "))}">${T(`держит ${held.length}`, `holds ${held.length}`)}</button>`;
}
