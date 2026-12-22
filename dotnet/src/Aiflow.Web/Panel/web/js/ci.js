// CI checks: chips, rings, the checks window, the base branch and the auto-merge log.
// Moved from the inline script of ui.html; main.js calls initCi() in the old statement order.
import { S } from "./state.js";
import { $, T, api, esc, postAction, toast, toastErr } from "./core.js";
import { viewer } from "./dialogs.js";
import { dur, time } from "./actions.js";
import { taskAt } from "./deps.js";
import { setHTML } from "./render.js";
import { load } from "./load.js";

// ---------- проверки CI ----------
// Состояние проверки по статусам заданий последнего коммита PR (t.ci_checks, его собирает служба).
const CI_BUCKETS = ["fail", "action", "run", "queue", "ok", "cancel", "skip"];
const CI_WORDS = { fail: ["упало", "failed"], action: ["ждёт действия", "needs action"], run: ["идёт", "running"], queue: ["в очереди", "queued"],
  ok: ["прошло", "passed"], cancel: ["отменено", "cancelled"], skip: ["пропущено", "skipped"] };
let CI_FAIL;
function ciBucket(s) {
  s = String(s || "").toLowerCase();
  return CI_FAIL.has(s) ? "fail" : s === "in_progress" ? "run" : s === "action_required" ? "action" : s === "success" ? "ok"
    : s === "cancelled" ? "cancel" : ["skipped", "neutral", "stale"].includes(s) ? "skip" : "queue";
}
function ciWord(b) { return T(...CI_WORDS[b]); }
// слово у задания — по статусу, счётчики и полоса — по группе
const CI_STATUS_WORDS = { success: ["прошла", "passed"], failure: ["упала", "failed"], timed_out: ["время вышло", "timed out"],
  startup_failure: ["не запустилась", "failed to start"], in_progress: ["идёт", "running"], queued: ["в очереди", "queued"],
  waiting: ["ждёт", "waiting"], pending: ["ожидает", "pending"], requested: ["запрошена", "requested"],
  action_required: ["нужно действие", "action required"], cancelled: ["отменена", "cancelled"], skipped: ["пропущена", "skipped"],
  neutral: ["нейтрально", "neutral"], stale: ["устарела", "stale"] };
function ciStatusWord(s) { const w = CI_STATUS_WORDS[String(s || "").toLowerCase()]; return w ? T(...w) : String(s || ""); }
// ok ✓, fail ✗, run … (что-то идёт или ждёт), wait ? (проверок ещё нет)
function ciHook(t) {
  const jobs = (t.ci_checks && t.ci_checks.jobs) || [];
  if (!jobs.length) return { cls: "wait", mark: "?", text: T("проверок пока нет", "no checks yet") };
  const bs = jobs.map(j => ciBucket(j.status));
  if (bs.includes("fail")) return { cls: "fail", mark: "✗", text: T("есть упавшие проверки", "some checks failed") };
  if (bs.some(b => b === "run" || b === "queue" || b === "action")) return { cls: "run", mark: "…", text: T("проверки идут", "checks are running") };
  return { cls: "ok", mark: "✓", text: T("проверки прошли", "checks passed") };
}
// Круг как на GitHub: дуги по корзинам в порядке RING_ORDER, длина дуги — доля заданий; пустой круг — проверок нет
const RING_ORDER = ["ok", "fail", "action", "run", "queue", "cancel"];
function ciRing(counts) {
  const total = RING_ORDER.reduce((s, b) => s + (counts[b] || 0), 0);
  let at = 0, arcs = "";
  if (total) for (const b of RING_ORDER) {
    const n = counts[b] || 0;
    if (!n) continue;
    const len = n / total * 100;
    arcs += `<circle class="r-${b}" cx="8" cy="8" r="6" pathLength="100" stroke-dasharray="${len.toFixed(2)} ${(100 - len).toFixed(2)}" stroke-dashoffset="${(-at).toFixed(2)}"/>`;
    at += len;
  }
  return `<svg class="ci-ring" viewBox="0 0 16 16" aria-hidden="true"><circle class="tr" cx="8" cy="8" r="6"/>${arcs}</svg>`;
}
// Метка: «CI», круг и «прошло/всего»; пропущенные задания в счёт не идут
function ciChipHTML(cls, ref, label, name, counts) {
  const total = RING_ORDER.reduce((s, b) => s + (counts[b] || 0), 0);
  const num = total ? `<b aria-hidden="true">${counts.ok || 0}/${total}</b>` : "";
  return `<button type="button" class="ci-chip ci-${cls}" data-ci="${esc(ref)}" aria-haspopup="dialog" aria-label="${esc(label)}">${name} ${ciRing(counts)}${num}</button>`;
}
function ciCounts(t) {
  const counts = {};
  ((t.ci_checks && t.ci_checks.jobs) || []).forEach(j => { const b = ciBucket(j.status); counts[b] = (counts[b] || 0) + 1; });
  return counts;
}
export function ciChip(me, t) {
  const h = ciHook(t), counts = ciCounts(t);
  const total = RING_ORDER.reduce((s, b) => s + (counts[b] || 0), 0);
  const n = total ? T(` (прошло ${counts.ok || 0} из ${total})`, ` (${counts.ok || 0} of ${total} passed)`) : "";
  return ciChipHTML(h.cls, me, T(`Проверки CI: ${h.text}${n}`, `CI checks: ${h.text}${n}`), "CI", counts);
}
export function ciDot(t) {
  if (!t.ci_checks) return "";
  const h = ciHook(t);
  return `<span class="cidot ci-${h.cls}" data-tip="${esc(T(`CI: ${h.text}`, `CI: ${h.text}`))}" role="img" aria-label="${esc(T(`CI: ${h.text}`, `CI: ${h.text}`))}"></span>`;
}
const CI_ICONS = {
  ok: `<circle cx="8" cy="8" r="7"/><path class="m" d="M4.8 8.2l2.1 2.1 4.3-4.6"/>`,
  fail: `<circle cx="8" cy="8" r="7"/><path class="m" d="M5.5 5.5l5 5M10.5 5.5l-5 5"/>`,
  action: `<circle cx="8" cy="8" r="7"/><path class="m" d="M8 4.3v4.4M8 11.2v.4" style="stroke-width:1.8"/>`,
  run: `<circle class="t" cx="8" cy="8" r="6.2"/><path class="a" d="M8 1.8a6.2 6.2 0 0 1 6.2 6.2"/>`,
  queue: `<circle cx="8" cy="8" r="6.2"/><circle class="d" cx="8" cy="8" r="1.6"/>`,
  cancel: `<circle cx="8" cy="8" r="6.3"/><path d="M3.8 12.2l8.4-8.4"/>`,
  skip: `<circle cx="8" cy="8" r="6.3"/><path d="M5 8h6"/>`,
};
export function ciIcon(b) { return `<svg class="cji ${b}" viewBox="0 0 16 16" aria-hidden="true">${CI_ICONS[b]}</svg>`; }
function ciSecs(j) {
  const a = Date.parse(j.started_at), z = Date.parse(j.completed_at);
  if (isNaN(a) || isNaN(z) || z < a) return "";
  const s = Math.round((z - a) / 1000);
  return s < 60 ? s + T(" с", " s") : Math.floor(s / 60) + T(" мин ", " min ") + (s % 60 ? (s % 60) + T(" с", " s") : "");
}
// «запущен N мин назад»: от начала самого раннего задания до сейчас
function ciAgo(iso) {
  const ms = Date.now() - Date.parse(iso);
  if (isNaN(ms)) return "";
  const d = dur(Math.max(0, ms / 60000));
  return T(`запущен ${d} назад`, `started ${d} ago`);
}
const ciBusy = new Set();
// Метка скриптов шага (after_merge) — того же вида, что метка CI; её ref — ref задачи с суффиксом
const AM_SUFFIX = "#am";
// Метка CI/CD базовой ветки в заголовке проекта: её ref — ключ проекта с суффиксом
const BASE_SUFFIX = "#base";
const baseRef = ref => ref.endsWith(AM_SUFFIX) ? ref.slice(0, -AM_SUFFIX.length) : ref.endsWith(BASE_SUFFIX) ? ref.slice(0, -BASE_SUFFIX.length) : ref;
const projectAt = key => ((S.last && S.last.projects) || []).find(p => p.key === key);
const BASE_CI_MARK = { ok: "✓", fail: "✗", run: "…" };
const BASE_CI_WORDS = { ok: ["зелёный", "green"], fail: ["красный", "red"], run: ["идёт", "running"] };
const BASE_CI_BUCKET = { ok: "ok", fail: "fail", run: "run" };
export function baseCiChip(p) {
  const b = p.base_ci;
  if (!b || !BASE_CI_MARK[b.state]) return "";
  // счёт по workflow; без списка workflow — один сегмент по общему состоянию
  const counts = {}, wfs = b.workflows || [];
  (wfs.length ? wfs.map(w => w.state) : [b.state]).forEach(s => { const k = BASE_CI_BUCKET[s] || "queue"; counts[k] = (counts[k] || 0) + 1; });
  const total = RING_ORDER.reduce((s, k) => s + (counts[k] || 0), 0);
  const label = T(`CI/CD ветки ${b.branch}: ${BASE_CI_WORDS[b.state][0]} (прошло ${counts.ok || 0} из ${total})`,
    `CI/CD of branch ${b.branch}: ${BASE_CI_WORDS[b.state][1]} (${counts.ok || 0} of ${total} passed)`);
  return " " + ciChipHTML(b.state, p.key + BASE_SUFFIX, label, "CI", counts);
}
// Метка CI базовой ветки в строке проекта слева: только показывает (строка сама — кнопка выбора), подробности — на метке в заголовке проекта
const ROW_CI_WORDS = { ok: ["прошёл", "passed"], fail: ["упал", "failed"], run: ["идёт", "running"] };
export function rowCiChip(p) {
  const b = p.base_ci;
  if (!b || !ROW_CI_WORDS[b.state]) return "";
  const counts = {}, wfs = b.workflows || [];
  (wfs.length ? wfs.map(w => w.state) : [b.state]).forEach(s => { const k = BASE_CI_BUCKET[s] || "queue"; counts[k] = (counts[k] || 0) + 1; });
  const total = RING_ORDER.reduce((s, k) => s + (counts[k] || 0), 0);
  const tip = T(`CI ${b.branch}: ${ROW_CI_WORDS[b.state][0]}`, `CI ${b.branch}: ${ROW_CI_WORDS[b.state][1]}`);
  return `<span class="ci-chip pci ci-${b.state}" role="img" aria-label="${esc(tip)}" title="${esc(tip)}">CI ${ciRing(counts)}${total ? `<b aria-hidden="true">${counts.ok || 0}/${total}</b>` : ""}</span>`;
}
// Метка CI свёрнутой группы: худшее состояние её проектов (упал → идёт → ждёт → прошёл), счёт проверок — сумма;
// только показывает, в подсказке — CI каждого проекта. Ни у одного проекта CI нет — нет метки
const GROUP_CI_WORST = ["fail", "run", "wait", "ok"];
export function groupCiChip(ps) {
  const withCi = ps.filter(p => p.base_ci && ROW_CI_WORDS[p.base_ci.state]);
  if (!withCi.length) return "";
  const state = GROUP_CI_WORST.find(s => withCi.some(p => p.base_ci.state === s)) || "ok";
  const counts = {};
  for (const p of withCi) {
    const b = p.base_ci, wfs = b.workflows || [];
    (wfs.length ? wfs.map(w => w.state) : [b.state]).forEach(s => { const k = BASE_CI_BUCKET[s] || "queue"; counts[k] = (counts[k] || 0) + 1; });
  }
  const total = RING_ORDER.reduce((s, k) => s + (counts[k] || 0), 0);
  const list = withCi.map(p => `${p.key} — ${T(...ROW_CI_WORDS[p.base_ci.state])}`).join(", ");
  const tip = T(`CI проектов группы: ${list}`, `CI of the group projects: ${list}`);
  return `<span class="ci-chip pci ci-${state}" role="img" aria-label="${esc(tip)}" title="${esc(tip)}">CI ${ciRing(counts)}${total ? `<b aria-hidden="true">${counts.ok || 0}/${total}</b>` : ""}</span>`;
}
// Метка CD в строке проекта: итог workflow после мержа последней задачи; нет данных — нет метки
const ROW_CD = { ok: ["✓", "ok", "прошёл", "passed"], fail: ["✗", "fail", "упал", "failed"], running: ["…", "run", "идёт", "running"] };
export function rowCdChip(p) {
  const c = ROW_CD[p.cd];
  if (!c) return "";
  const tip = T(`CD после последнего мержа в ${p.base}: ${c[2]}`, `CD after the last merge into ${p.base}: ${c[3]}`);
  return `<span class="ci-chip pci ci-${c[1]}" role="img" aria-label="${esc(tip)}" title="${esc(tip)}">CD <b aria-hidden="true">${c[0]}</b></span>`;
}
function basePopHTML(ref) {
  const p = projectAt(baseRef(ref)), b = p && p.base_ci;
  if (!b) return "";
  const head = `<div class="ci-title"><b>CI/CD · ${esc(b.branch)}</b>${b.sha ? `<code>${esc(String(b.sha).slice(0, 7))}</code>` : ""}${b.checked_at ? `<span class="when">${T("проверено ", "checked ")}${esc(time(b.checked_at))}</span>` : ""}</div>`;
  const rows = (b.workflows || []).map(w => {
    const k = BASE_CI_BUCKET[w.state] || "queue", word = (BASE_CI_WORDS[w.state] || ["", ""]);
    const when = w.at ? ciAgo(w.at) : "";
    const nm = /^https?:\/\//.test(w.url || "") ? `<a href="${esc(w.url)}" target="_blank" rel="noopener">${esc(w.name)}</a>` : esc(w.name);
    return `<div class="ci-job is-${k}"><span class="ic">${ciIcon(k)}</span><span><span class="nm" title="${esc(w.name)}">${nm}</span>${when ? `<span class="nt">${esc(when)}</span>` : ""}</span><span class="st">${esc(T(...word))}</span></div>`;
  }).join("");
  const link = /^https?:\/\//.test(b.url || "") ? `<div class="ci-foot"><a href="${esc(b.url)}" target="_blank" rel="noopener">${T("Открыть на GitHub", "Open on GitHub")}</a></div>` : "";
  return `<div class="ci-head">${head}</div><div class="ci-list">${rows}</div>${link}`;
}
export const amHook = t => (t.step_scripts || []).find(s => s.hook === "after_merge");
const AM_MARK = { ok: "✓", fail: "✗", run: "…", wait: "?" };
function amText(h) {
  return h.status === "ok" ? T("скрипты прошли", "scripts passed") : h.status === "fail" ? T("скрипт не прошёл", "a script failed")
    : h.status === "run" ? T("скрипты идут", "scripts are running") : T("скрипты ждут запуска", "scripts are waiting to start");
}
export function amChip(me, t) {
  const h = amHook(t);
  if (!h) return "";
  const label = T(`Скрипты шага: ${amText(h)}`, `Step scripts: ${amText(h)}`);
  return `<button type="button" class="ci-chip ci-${esc(h.status)}" data-ci="${esc(me + AM_SUFFIX)}" aria-haspopup="dialog" aria-label="${esc(label)}">after_merge <b aria-hidden="true">${AM_MARK[h.status] || "?"}</b></button>`;
}
const AM_BUCKET = { ok: "ok", fail: "fail", run: "run", wait: "queue", skip: "skip" };
const AM_WORDS = { ok: ["выполнен", "done"], fail: ["не прошёл", "failed"], run: ["выполняется…", "running…"], wait: ["ждёт", "waiting"], skip: ["пропущен", "skipped"] };
function amPopHTML(ref) {
  const t = taskAt(baseRef(ref)), h = t && amHook(t);
  if (!h) return "";
  const rows = h.scripts.map((s, i) => {
    const b = AM_BUCKET[s.status] || "queue", w = AM_WORDS[s.status] || AM_WORDS.wait;
    const fin = s.status === "ok" || s.status === "fail";
    const meta = [T(...w), s.code != null && fin ? T("код ", "code ") + s.code : "", s.at && s.status !== "wait" ? time(s.at) : "",
      fin ? ciSecs({ started_at: s.started, completed_at: s.at }) : ""].filter(Boolean).join(" · ");
    const dis = h.busy || amBusy.has(ref) ? " disabled" : "";
    const out = s.status === "wait" ? "" : `<button type="button" class="s" data-am-log="${esc(ref)}" data-am-index="${i}">${T("Вывод", "Output")}</button> `;
    const btn = out + `<button type="button" class="s" data-am-rerun="${esc(ref)}" data-am-index="${i}"${dis}>${T("Запустить", "Rerun")}</button>`;
    return `<div class="ci-job is-${b}"><span class="ic">${ciIcon(b)}</span><span><span class="nm" title="${esc(s.cmd)}"><code>${esc(s.cmd)}</code></span><span class="nt">${esc(meta)}</span></span><span class="st">${btn}</span></div>`;
  }).join("");
  const passed = h.scripts.filter(s => s.status === "ok").length;
  const count = T(`${passed}/${h.scripts.length} прошли`, `${passed}/${h.scripts.length} passed`);
  return `<div class="ci-head"><div class="ci-title"><b>after_merge</b><span class="when">${esc(count)} · ${esc(amText(h))}</span></div></div><div class="ci-list">${rows}</div>`;
}
// Вывод команды after_merge — в окне просмотра (#viewer) вместо переписки сессии; пока команда идёт, текст обновляется
export async function amLog(ref, index) {
  const base = baseRef(ref), i = base.lastIndexOf("|"), key = base.slice(0, i), id = base.slice(i + 1);
  const t = taskAt(base), s = t && amHook(t) && amHook(t).scripts[index];
  Object.assign(viewer, { mode: "log", key, id, index, shown: "", back: document.activeElement });
  $("vttl").textContent = `${id}: ${s ? s.cmd : "after_merge"}`;
  $("vsel").hidden = true;
  $("vmsgs").innerHTML = `<div class="empty">${esc(T("Загрузка…", "Loading…"))}</div>`;
  $("viewer").hidden = false;
  $("vclose").focus();
  clearInterval(viewer.timer);
  const mine = `${key}|${id}|${index}`;
  const same = () => viewer.mode === "log" && !$("viewer").hidden && `${viewer.key}|${viewer.id}|${viewer.index}` === mine;
  const again = async () => {
    if (!same()) return;
    const h = taskAt(base) && amHook(taskAt(base));
    const cur = h && h.scripts[index];
    await loadAmLog();
    // опрос идёт, пока строка не станет итоговой (ждёт — тоже ждём); нет задачи или скрипта — хватит
    if (same() && (!cur || ["ok", "fail", "skip"].includes(cur.status))) clearInterval(viewer.timer);
  };
  await again();
  if (!same()) return;  // пока читали, окно закрыли или открыли другой вывод
  clearInterval(viewer.timer);
  viewer.timer = setInterval(again, 3000);
}
async function loadAmLog() {
  const box = $("vmsgs"), mine = `${viewer.key}|${viewer.id}|${viewer.index}`;
  if (viewer.mode !== "log" || $("viewer").hidden) return;
  let data;
  try {
    data = (await api("GET", `/api/script_log?project=${encodeURIComponent(viewer.key)}&id=${encodeURIComponent(viewer.id)}&hook=after_merge&index=${viewer.index}`)).data;
  } catch (e) {
    toastErr(T("Не удалось прочитать вывод: ", "Could not read the output: ") + e.message);
    box.innerHTML = `<div class="empty">${esc(T("Не удалось прочитать вывод: ", "Could not read the output: ") + e.message)}</div>`;
    return;
  }
  if (viewer.mode !== "log" || mine !== `${viewer.key}|${viewer.id}|${viewer.index}` || $("viewer").hidden) return;
  const note = data.truncated ? `<div class="empty">${esc(T("показан конец вывода", "showing the end of the output"))}</div>` : "";
  const body = data.missing ? `<div class="empty">${esc(T("Вывод не сохранён", "No output saved"))}</div>`
    : data.text ? `<pre style="white-space:pre-wrap;word-break:break-word;font-family:var(--mono,monospace);margin:0">${esc(data.text)}</pre>`
    : `<div class="empty">${esc(T("Скрипт ничего не вывел", "The script printed nothing"))}</div>`;
  const atEnd = box.scrollHeight - box.scrollTop - box.clientHeight < 40;
  box.innerHTML = note + body;
  if (atEnd) box.scrollTop = box.scrollHeight;
}
const amBusy = new Set();
export async function amRerun(ref, index) {
  const base = baseRef(ref), i = base.lastIndexOf("|");
  amBusy.add(ref); ciRefresh();
  try {
    await postAction({ action: "rerun_script", project: base.slice(0, i), id: base.slice(i + 1), hook: "after_merge", index }, null);
    toast(T("Скрипты запущены заново", "Scripts rerun requested"));
    setTimeout(load, 1500);
  } catch (e) {
    if (!e.silent) toastErr(T("Не запустилось: ", "Could not rerun: ") + e.message);
  } finally { amBusy.delete(ref); ciRefresh(); }
}
function ciPopHTML(ref) {
  if (ref.endsWith(AM_SUFFIX)) return amPopHTML(ref);
  if (ref.endsWith(BASE_SUFFIX)) return basePopHTML(ref);
  const t = taskAt(ref);
  if (!t) return "";
  const cc = t.ci_checks || {}, jobs = cc.jobs || [], counts = {};
  jobs.forEach(j => { const b = ciBucket(j.status); counts[b] = (counts[b] || 0) + 1; });
  const head = `<div class="ci-title"><b>CI${t.pr ? " · PR #" + esc(t.pr) : ""}</b>${cc.sha ? `<code>${esc(String(cc.sha).slice(0, 7))}</code>` : ""}${cc.started_at ? `<span class="when">${esc(ciAgo(cc.started_at))}</span>` : ""}</div>`;
  if (!jobs.length) return `<div class="ci-head">${head}</div><div class="ci-none">${T("проверок нет", "no checks")}</div>`
    + (cc.url && /^https?:\/\//.test(cc.url) ? `<div class="ci-foot"><a href="${esc(cc.url)}" target="_blank" rel="noopener">${T("Открыть на GitHub", "Open on GitHub")}</a></div>` : "");
  const bar = CI_BUCKETS.filter(b => counts[b]).map(b => `<span class="b-${b}" style="flex:${counts[b]}"></span>`).join("");
  const cnt = CI_BUCKETS.filter(b => counts[b]).map(b => `<span class="ci-cnt"><span class="ci-sw b-${b}"></span>${counts[b]} ${esc(ciWord(b))}</span>`).join("");
  const groups = new Map();
  jobs.forEach(j => {
    const g = [j.workflow, j.event].filter(Boolean).join(" · ") || T("статусы", "statuses");
    if (!groups.has(g)) groups.set(g, []);
    groups.get(g).push(j);
  });
  let list = "";
  // заголовок группы, как в CIChecks макета: имя workflow жирным, событие — обычным начертанием после точки
  for (const [g, js] of groups) {
    const wf = js[0].workflow, ev = js[0].event;
    list += wf ? `<div class="ci-gh"><b>${esc(wf)}</b>${ev ? `<span>· ${esc(ev)}</span>` : ""}</div>` : `<div class="ci-gh"><b>${esc(g)}</b></div>`;
    for (const j of js) {
      const b = ciBucket(j.status), secs = ciSecs(j);
      list += `<div class="ci-job is-${b}">${`<span class="ic">${ciIcon(b)}</span>`}<span><span class="nm" title="${esc(j.name)}">${esc(j.name)}</span>${j.note ? `<span class="nt">${esc(j.note)}</span>` : ""}</span>`
        + `<span class="st">${esc(ciStatusWord(j.status))}${secs ? " · " + esc(secs) : ""}</span></div>`;
    }
  }
  const canRerun = jobs.some(j => ciBucket(j.status) === "fail" && j.run_id), busy = ciBusy.has(ref);
  const link = cc.url && /^https?:\/\//.test(cc.url) ? `<a href="${esc(cc.url)}" target="_blank" rel="noopener">${T("Открыть на GitHub", "Open on GitHub")}</a>` : "";
  const rerun = canRerun ? `<button type="button" class="s" data-ci-rerun="${esc(ref)}"${busy ? " disabled" : ""}>${busy ? T("Перезапуск…", "Rerunning…") : T("Перезапустить упавшие", "Rerun failed")}</button>` : "";
  return `<div class="ci-head">${head}<div class="ci-bar" aria-hidden="true">${bar}</div><div class="ci-counts">${cnt}</div></div>`
    + `<div class="ci-list">${list}</div>` + (link || rerun ? `<div class="ci-foot">${link}${rerun}</div>` : "");
}
// одно окно за раз: открывается наведением или щелчком по метке; щелчок закрепляет его
let cipop;
// ciEl — метка, у которой открыто окно: одна и та же метка CI стоит и на доске, и в карточке текущего шага
let ciTimer = 0, ciEl = null;
function ciPlace() {
  const a = ciEl && ciEl.isConnected && ciEl.dataset.ci === S.ciRef ? ciEl : S.ciRef && document.querySelector(`[data-ci="${CSS.escape(S.ciRef)}"]`);
  if (!a) return ciClose();
  const r = a.getBoundingClientRect(), w = cipop.offsetWidth, h = cipop.offsetHeight;
  cipop.style.left = Math.max(8, Math.min(window.innerWidth - w - 8, r.left)) + "px";
  const below = r.bottom + 6, above = r.top - 6 - h;
  cipop.style.top = (below + h > window.innerHeight - 8 && above >= 8 ? above : Math.max(8, below)) + "px";
}
export function ciOpen(ref, pin, el) {
  clearTimeout(ciTimer);
  S.ciPinned = (S.ciPinned && S.ciRef === ref) || pin;
  S.ciRef = ref;
  if (el) ciEl = el;
  ciBusyRender(ref);
  cipop.hidden = false;
  ciPlace();
}
function ciBusyRender(ref) { setHTML(cipop, ciPopHTML(ref)); }
export function ciClose() { clearTimeout(ciTimer); S.ciRef = null; ciEl = null; S.ciPinned = false; cipop.hidden = true; }
export function ciRefresh() {
  if (!S.ciRef) return;
  if (S.ciRef.endsWith(BASE_SUFFIX) ? !(projectAt(baseRef(S.ciRef)) || {}).base_ci : !taskAt(baseRef(S.ciRef))) return ciClose();
  ciBusyRender(S.ciRef);
  ciPlace();
}
function ciLater() { clearTimeout(ciTimer); if (!S.ciPinned) ciTimer = setTimeout(ciClose, 180); }
export async function ciRerun(ref) {
  const i = ref.lastIndexOf("|");
  ciBusy.add(ref); ciRefresh();
  try {
    await postAction({ action: "rerun_ci", project: ref.slice(0, i), id: ref.slice(i + 1) }, null);
    toast(T("Упавшие проверки перезапущены", "Failed checks rerun"));
    setTimeout(load, 1500);
  } catch (e) {
    if (!e.silent) toastErr(T("Не перезапустилось: ", "Could not rerun: ") + e.message);
  } finally { ciBusy.delete(ref); ciRefresh(); }
}

// The top-level statements of this part of the old script, in their order.
export function initCi() {
  CI_FAIL = new Set(["failure", "timed_out", "startup_failure"]);
  cipop = $("cipop");
  document.addEventListener("mouseover", e => {
    const c = e.target.closest && e.target.closest("[data-ci]");
    if (c) return ciOpen(c.dataset.ci, false, c);
    if (e.target.closest && e.target.closest("#cipop")) clearTimeout(ciTimer);
  });
  document.addEventListener("mouseout", e => {
    if (!S.ciRef || S.ciPinned) return;
    const to = e.relatedTarget;
    if (to && to.closest && to.closest("[data-ci], #cipop")) return;
    if (e.target.closest && e.target.closest("[data-ci], #cipop")) ciLater();
  });
  document.addEventListener("focusin", e => {
    const c = e.target.closest && e.target.closest("[data-ci]");
    if (c) ciOpen(c.dataset.ci, false, c);
  });
  document.addEventListener("focusout", e => {
    if (!S.ciRef || S.ciPinned) return;
    const to = e.relatedTarget;
    if (!to || !(to.closest && to.closest("[data-ci], #cipop"))) ciLater();
  });
  document.addEventListener("keydown", e => {
    if (e.key !== "Escape" || !S.ciRef) return;
    const ref = S.ciRef;
    ciClose();
    document.querySelector(`[data-ci="${CSS.escape(ref)}"]`)?.focus({ preventScroll: true });
  });
  window.addEventListener("resize", () => { if (S.ciRef) ciPlace(); });
  document.addEventListener("scroll", e => { if (S.ciRef && !(e.target.closest && e.target.closest("#cipop"))) ciPlace(); }, true);
}
