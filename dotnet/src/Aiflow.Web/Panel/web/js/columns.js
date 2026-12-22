// The columns of the tasks tab: «Projects» on the left and «Current steps» on the right; markdown.
// Moved from the inline script of ui.html; main.js calls initColumns() in the old statement order.
import { S } from "./state.js";
import { $, CON_WIN, GEAR, SERVER, T, esc, pname, prButton } from "./core.js";
import { dis, dur, newestCreatedFirst, sortProjects, time } from "./actions.js";
import { waitActs } from "./usage.js";
import { goalActs, goalCur, goalLastSummary, goalNeedsYou, goalOutNote, goalRound, goalWaitMin, tasksWord } from "./goals.js";
import { blockerChip, describe, refOf, stateOf, stepCount } from "./deps.js";
import { amChip, amHook, ciChip, rowCdChip, rowCiChip } from "./ci.js";
import { stepMin } from "./bricks.js";
import { render, setHTML } from "./render.js";
import { groupRow, groupsOf, groupsOn, gripHTML, listBusy } from "./groups.js";
import { CON, conFit, conSave, conTab } from "./console.js";
import { conInfo, conName, conPaint } from "./console-panel.js";

// ---------- колонки вкладки задач: «Проекты» слева и «Текущие шаги» справа ----------
// Выбор слева — проект (S.selProj) или группа (S.selGroup), не оба сразу: писать их только через setSel и setGroup
export function saveSel() {
  try { localStorage.setItem("aiflow.selProject", S.selProj); localStorage.setItem("aiflow.selGroup", S.selGroup); } catch (e) {}
}
// paint=false — без перерисовки (проекта ещё нет в состоянии: перерисовка сняла бы выбор)
export function setSel(key, paint = true) {
  S.selProj = key || "";
  S.selGroup = "";
  S.stepScope = S.selProj ? "one" : "all";
  saveSel();
  if (paint && S.last) render(S.last);
}
export function setGroup(id) {
  if (id && S.selGroup === id && !S.selProj) return;  // второй щелчок двойного: перерисовка сбила бы переименование
  S.selGroup = id || "";
  S.selProj = "";
  S.stepScope = S.selGroup ? "group" : "all";
  saveSel();
  if (S.last) render(S.last);
}
// выбранная группа в состоянии s, или null
export function curGroup(s) { return (S.selGroup && groupsOf(s).find(g => g.id === S.selGroup)) || null; }
// выбранный проект пропал из состояния (убран из службы, нода ушла) или группа распалась: снова «Все проекты»
export function checkSel(s) {
  if (S.selGroup && !curGroup(s)) { S.selGroup = ""; if (S.stepScope === "group") S.stepScope = "all"; saveSel(); }
  if (!S.selProj || s.projects.some(p => p.key === S.selProj)) return;
  S.selProj = ""; S.stepScope = "all"; saveSel();
}
// Вид задачи в колонках: задача, которая ждёт вас, — в «Ждут вас», даже на паузе: её кнопки не должны теряться
function stepKind(t, st) { return st.kind === "fail" ? "fail" : t.needs ? "wait" : st.kind; }
let STEP_REST;
function stepGroup(kind) { return kind === "fail" || kind === "wait" ? "wait" : STEP_REST.has(kind) ? "rest" : "run"; }
// счёт незавершённых задач проекта по группам: подпись строки и полоса состояний
export function projCounts(p) {
  const c = { fail: 0, wait: 0, run: 0, goal: 0, rest: 0, live: 0, needs: 0 };
  for (const t of p.tasks || []) {
    if (isEnded(t)) continue;
    // строка самой цели — не задача: в счёт и в полосу не идёт, о ней говорит подпись «цель: круг …»;
    // цель, которой нужен человек, — в «ждут вас» (у «Все проекты» тоже)
    if (t.kind === "goal") { if (goalNeedsYou(t)) c.needs++; continue; }
    const st = stateOf(p, t), kind = stepKind(t, st);
    c.live++;
    if (t.needs || kind === "fail") c.needs++;
    // идущая задача цели — свой сегмент полосы: её ведёт цель, а не вы
    if (kind === "fail") c.fail++; else if (kind === "wait") c.wait++; else if (STEP_REST.has(kind)) c.rest++; else if (t.goal) c.goal++; else c.run++;
  }
  return c;
}
// сегменты полосы проекта в порядке дизайна: слово подсказки по каждому
const BAR = [["fail", ["застряли", "stuck"]], ["wait", ["ждут вас", "waiting for you"]], ["run", ["идут", "running"]],
  ["goal", ["ведёт цель", "led by a goal"]], ["rest", ["в очереди или на паузе", "queued or paused"]]];
export function projBar(c) {
  const segs = BAR.filter(([k]) => c[k]);
  const tip = segs.length ? segs.map(([k, w]) => `${T(...w)}: ${c[k]}`).join(" · ") : T("задач нет", "no tasks");
  // не .empty: это класс пустых состояний страницы
  return `<span class="pbar" role="img" aria-label="${esc(tip)}" title="${esc(tip)}">${segs.length ? segs.map(([k]) => `<i class="${k}" style="--n:${c[k]}"></i>`).join("") : `<i class="nil"></i>`}</span>`;
}
// подпись строки проекта: самое важное одно — пауза, красная ветка, ждут вас, сколько задач
function projSub(p, c) {
  if (p.error) return ["fail", p.error];
  if (p.paused) return ["", T("очередь на паузе", "queue paused")];
  const hold = p.review_hold;
  if (hold) return hold.rerun ? ["", T(`перезапуск сборки ${p.base}`, `rerun of the ${p.base} build`)] : ["fail", T(`${p.base} красная`, `${p.base} is red`)];
  // незавершённая цель проекта (макет BoardSplit): цель, которой нужен человек, — раньше «ждут вас: N из M»,
  // её круг — вместо простого «задач: N»
  const goal = (p.tasks || []).find(t => t.kind === "goal" && t.goal_info && !isEnded(t));
  if (goal && goalNeedsYou(goal)) return ["wait", T("цель ждёт вас", "the goal is waiting for you")];
  if (c.needs) return ["wait", T(`ждут вас: ${c.needs} из ${c.live}`, `waiting for you: ${c.needs} of ${c.live}`)];
  if (goal) return ["goal", T(`цель: круг ${goal.goal_info.round}/${goal.goal_info.max} · задач: ${c.live}`, `goal: round ${goal.goal_info.round}/${goal.goal_info.max} · tasks: ${c.live}`)];
  if (c.live) return ["", T(`задач: ${c.live}`, `tasks: ${c.live}`)];
  return ["none", T("задач нет", "no tasks")];
}
// Строка проекта. grip — группы включены: ручка перетаскивания и строка — цель броска;
// pos — место внутри раскрытой группы: "" — вне группы, "mid" или "last"
function projRow(p, c, grip, pos) {
  const k = esc(p.key), name = pname(p), sel = S.selProj === p.key;
  const giveTip = T(`Дать задачу в ${name}`, `Give a task to ${name}`);
  const give = p.error ? "" : `<button type="button" class="pi" ${SERVER ? `data-newtask="${k}"` : `data-act="open_orchestrator" data-project="${k}"`} title="${T("Дать задачу", "Give a task")}" aria-label="${esc(giveTip)}"><svg class="pl" viewBox="0 0 16 16" aria-hidden="true"><path d="M8 3v10M3 8h10" fill="none" stroke="currentColor" stroke-width="1.7" stroke-linecap="round"/></svg></button>`;
  const gear = p.error ? "" : `<button type="button" class="pi" data-psettings="${k}" title="${T("Настройки проекта", "Project settings")}" aria-label="${esc(T(`Настройки проекта ${name}`, `Project settings ${name}`))}">${GEAR}</button>`;
  const sub = projSub(p, c), acts = give + gear;
  const cls = (sel ? " sel" : "") + (acts ? " acts" : "") + (grip ? " grip" : "") + (pos ? " ingrp" : "") + (pos === "last" ? " last" : "");
  // кнопки «+» и шестерёнка — соседи кнопки выбора, не её потомки: внутри кнопки они пропали бы для экранного диктора;
  // ручка перетаскивания — тоже соседка: перетаскивать за потомка кнопки браузеры не дают
  return `<div class="prow${cls}"${grip ? ` data-dropkey="${k}"` : ""}>${grip ? gripHTML(p.key) : ""}<button type="button" class="ppick" data-pick="${k}" aria-pressed="${sel}">`
    + `<span class="pn" title="${esc(name)}">${esc(name)}</span>`
    + `<span class="psubrow"><span class="psub ${sub[0]}" title="${esc(sub[1])}">${esc(sub[1])}</span>${rowCiChip(p)}${rowCdChip(p)}</span>${projBar(c)}</button>`
    + (acts ? `<span class="pacts">${acts}</span>` : "") + `</div>`;
}
export function renderProjList(s) {
  if (listBusy()) return;  // идёт перетаскивание или переименование: список перестроится, когда оно кончится
  const list = sortProjects(s.projects), total = { fail: 0, wait: 0, run: 0, goal: 0, rest: 0, live: 0, needs: 0 };
  const counts = new Map(list.map(p => [p.key, projCounts(p)]));
  for (const c of counts.values()) for (const k in total) total[k] += c[k];
  // группа стоит там, где в выбранном порядке её первый проект; проекты внутри — в том же порядке
  const groups = groupsOf(s), grip = groupsOn(s), placed = new Set(), rows = [];
  for (const p of list) {
    if (placed.has(p.key)) continue;
    const g = groups.find(x => x.keys.includes(p.key));
    if (!g) { rows.push(projRow(p, counts.get(p.key), grip, "")); continue; }
    const ms = list.filter(x => g.keys.includes(x.key));
    for (const x of ms) placed.add(x.key);
    const sel = S.selGroup === g.id || (g.collapsed && ms.some(x => x.key === S.selProj));
    rows.push(groupRow(g, ms, ms.map(x => counts.get(x.key)), sel, grip));
    if (!g.collapsed) ms.forEach((x, i) => rows.push(projRow(x, counts.get(x.key), grip, i === ms.length - 1 ? "last" : "mid")));
  }
  const allSub = T(`задач в работе: ${total.live}`, `tasks in progress: ${total.live}`)
    + (total.needs ? T(` · ждут вас: ${total.needs}`, ` · waiting for you: ${total.needs}`) : "");
  const allSel = !S.selProj && !S.selGroup;
  const all = `<div class="prow${allSel ? " sel" : ""}"${grip ? " data-dropleave" : ""}><button type="button" class="ppick" data-pick="" aria-pressed="${allSel}">`
    + `<span class="pn">${T("Все проекты", "All projects")}</span>`
    + `<span class="psubrow"><span class="psub${total.needs ? " wait" : ""}">${esc(allSub)}</span></span>${projBar(total)}</button></div>`;
  // проектов нет: остаётся одна строка «Все проекты» с пояснением (дизайн v2.2.0)
  const none = `<div class="prow sel"><button type="button" class="ppick" data-pick="" aria-pressed="true"><span class="pn">${T("Все проекты", "All projects")}</span>`
    + `<span class="psubrow"><span class="psub none">${T("проектов нет", "no projects")}</span></span><span class="pbar" role="img" aria-label="${T("задач нет", "no tasks")}"><i class="flat"></i></span></button></div>`;
  setHTML($("plistrows"), list.length ? all + rows.join("") : none);
}

// Карточка текущего шага: задача, её шаг и что происходит; у задачи, которая ждёт вас, — все её кнопки
function stepCard(p, t, st, kind, showProj) {
  const k = esc(p.key), id = esc(t.id), me = refOf(p.key, t.id), d = dis(p.key, t.id);
  const sc = stepCount(t), stage = t.stage;
  const name = Number.isInteger(stage) && stage >= 0 && stage < S.STATIONS.length ? S.STATIONS[stage] : "";
  const m = Number.isInteger(stage) ? stepMin(t, stage) : 0;
  const when = m ? dur(m) : time(t.state_at || t.updated_at);
  const head = `<div class="s1"><span class="sdot"></span><button type="button" class="sid" data-goto="${esc(me)}" title="${T("Показать задачу на доске", "Show the task on the board")}">${id}</button>`
    + (showProj ? `<span class="sproj">· ${esc(pname(p))}</span>` : "")
    // метка CI PR — справа в первой строке, перед номером шага (дизайн StepItem)
    + (!isEnded(t) && [4, 5].includes(t.stage ?? 0) ? `<span class="sci">${ciChip(me, t)}</span>` : "")
    + (sc ? `<span class="sno" title="${esc(T(`Шаг ${sc.n} из ${sc.total}`, `Step ${sc.n} of ${sc.total}`))}">${sc.n}/${sc.total}</span>` : "") + `</div>`;
  const chat = !SERVER && t.session && t.session.id;
  const nameEl = chat
    ? `<button type="button" class="sname slink" data-act="open_session" data-project="${k}" data-id="${id}" title="${T(`Открыть сессию ${esc(t.session.role || "")} в терминале`, `Open the ${esc(t.session.role || "")} session in a terminal`)}">${esc(name)}</button>`
    : `<span class="sname">${esc(name)}</span>`;
  const line2 = name ? `<div class="s2">${nameEl}${when ? `<span class="stime">${esc(when)}</span>` : ""}</div>` : "";
  const acts = [];
  let body = "", open = false;
  if (t.needs || kind === "fail") {
    const wa = waitActs(p, t);
    acts.push(...wa.main);
    if (t.pr_url) acts.push(prButton(t));
    for (const s of (t.serve || []).filter(s => s.alive)) acts.push(serveChip(s));
    if (wa.open) acts.push(wa.open);
    const asked = wa.qs.length ? `<ol class="questions">${wa.qs.map(q => `<li><div class="md">${md(q)}</div></li>`).join("")}</ol>` : "";
    open = waitOpen.has(me);
    body = `<div class="wtext"><div class="wclip"><div class="md">${md(t.needs || describe(t, st))}</div><div class="impact">· ${esc(t.title)}</div>${asked}${t.action ? `<div class="todo"><b>${T("Что сделать:", "What to do:")}</b><div class="md">${md(t.action)}</div></div>` : ""}</div>`
      + `<button type="button" class="wmore quiet s" data-wmore="${esc(me)}" aria-expanded="${open}">${open ? T("Свернуть", "Collapse") : T("Показать полностью", "Show in full")}</button>`
      + (d ? `<div class="busy-note">${T("Принято, ждёт прохода очереди…", "Accepted, waiting for the queue pass…")}</div>` : "") + `</div>`;
  } else {
    const desc = describe(t, st);
    body = desc ? `<div class="snote" title="${esc(desc)}">${esc(desc)}</div>` : "";
    acts.push(...st.blockers.map(b => blockerChip(p, b)));
  }
  if (t.hold && !isClosed(t)) acts.push(`<button type="button" class="s${acts.some(a => a.includes(" primary")) ? "" : " primary"}" data-act="unhold" data-project="${k}" data-id="${id}"${d}>${T("Продолжить", "Resume")}</button>`);
  if (t.needs || kind === "fail") acts.push(`<button type="button" class="s danger" data-cancel="${id}" data-project="${k}"${d}>${T("Снять", "Cancel")}</button>`);
  const foot = (amHook(t) ? amChip(me, t) : "") + acts.join("");
  return `<div class="step ${kind}${open ? " open" : ""}" data-step="${esc(me)}">${head}${line2}${body}${foot ? `<div class="sfoot">${foot}</div>` : ""}</div>`;
}
// Карточка цели (макет StepItem kind goal): идущая — в «Цели», цель, которой нужен человек, — в «Ждут вас» с её кнопками
function goalCard(p, t, kind, showProj) {
  const g = t.goal_info, me = refOf(p.key, t.id), n = goalRound(t), cur = goalCur(p, t, n);
  const head = `<div class="s1"><span class="sdot"></span><button type="button" class="sid" data-goto="${esc(me)}" title="${T("Показать цель на доске", "Show the goal on the board")}">${esc(t.id)}</button>`
    + (showProj ? `<span class="sproj">· ${esc(pname(p))}</span>` : "")
    + `<span class="sno" title="${esc(T(`Задач цели сделано: ${g.finished} из ${g.tasks}`, `Goal tasks done: ${g.finished} of ${g.tasks}`))}">${T("сделано", "done")} ${esc(g.finished)}/${esc(g.tasks)}</span></div>`;
  let name, when, note;
  if (g.state === "human") {
    name = T("Цели нужен человек", "The goal needs a human");
    when = T(`ждёт ${dur(goalWaitMin(t))}`, `waiting ${dur(goalWaitMin(t))}`);
    note = t.needs || T("Цели нужен ваш ответ.", "The goal needs your answer.");
  } else if (g.state === "out") {
    name = T("Круги кончились", "Out of rounds");
    when = `${g.round} ${T("из", "of")} ${g.max}`;
    note = goalOutNote(g);
  } else {
    name = T(`Круг ${n} из ${g.max}`, `Round ${n} of ${g.max}`);
    when = g.state === "waiting" ? T(`идут ${tasksWord(cur.running)}`, `${tasksWord(cur.running)} running`) : T("решает круг", "deciding the round");
    note = goalLastSummary(g) || g.text || "";
  }
  const acts = goalActs(p, t);
  return `<div class="step ${kind}" data-step="${esc(me)}">${head}<div class="s2"><span class="sname">${esc(name)}</span><span class="stime">${esc(when)}</span></div>`
    + (note ? `<div class="snote" title="${esc(note)}">${esc(note)}</div>` : "")
    + (acts ? `<div class="sfoot">${acts}</div>` : "") + `</div>`;
}
const STEP_GROUPS = [["goal", ["Цели", "Goals"]], ["wait", ["Ждут вас", "Waiting for you"]], ["run", ["Идут", "Running"]],
  ["rest", ["В очереди, на паузе, ждут другие задачи", "Queued, paused, waiting for other tasks"]]];
export function renderSteps() {
  const s = S.last, one = S.stepScope === "one" && S.selProj, grp = S.stepScope === "group" ? curGroup(s) : null;
  const projects = sortProjects(one ? s.projects.filter(p => p.key === S.selProj) : grp ? s.projects.filter(p => grp.keys.includes(p.key)) : s.projects)
    .filter(p => !p.error);
  const items = [], keys = new Set();
  for (const p of projects) for (const t of (p.tasks || []).filter(t => !isEnded(t))) {
    if (t.kind === "goal" && t.goal_info) {  // цель: своя карточка; застрявшая (круги кончились) — красная, в «Ждут вас»
      const gs = t.goal_info.state, kind = gs === "out" ? "fail" : gs === "human" ? "wait" : "goal";
      items.push({ p, t, kind, g: kind === "goal" ? "goal" : "wait", goal: true });
      keys.add(refOf(p.key, t.id));
      continue;
    }
    const st = stateOf(p, t), kind = stepKind(t, st);
    items.push({ p, t, st, kind, g: stepGroup(kind) });
    keys.add(refOf(p.key, t.id));
  }
  for (const k of [...waitOpen]) if (!keys.has(k)) waitOpen.delete(k);
  // внутри группы: цели первыми (макет: цель, которой нужен человек, — первая в «Ждут вас»), застрявшие раньше ждущих,
  // дальше — новые сверху; проекты — в выбранном порядке
  const order = new Map(projects.map((p, i) => [p.key, i]));
  items.sort((a, b) => (a.goal ? 0 : 1) - (b.goal ? 0 : 1) || (a.kind === "fail" ? 0 : 1) - (b.kind === "fail" ? 0 : 1) || order.get(a.p.key) - order.get(b.p.key) || newestCreatedFirst(a.t, b.t));
  const html = STEP_GROUPS.map(([g, title]) => {
    const list = items.filter(x => x.g === g);
    if (!list.length) return "";
    return `<section class="sgroup"><h3 class="${g}">${T(...title)}<span class="c">${list.length}</span></h3>`
      + list.map(x => x.goal ? goalCard(x.p, x.t, x.kind, !one) : stepCard(x.p, x.t, x.st, x.kind, !one)).join("") + `</section>`;
  }).join("");
  setHTML($("steplist"), html || `<div class="empty">${s.projects.length ? T("Задач в работе нет.", "No tasks in progress.") : T("Проектов нет — задач тоже.", "No projects — no tasks either.")}</div>`);
  const waits = items.filter(x => x.g === "wait").length;
  $("stepscount").textContent = items.length;
  railStat.count = items.length;
  railStat.wait = waits;
  railPaint();
  $("stepsbtn").textContent = T(`Текущие шаги · ${items.length} · ждут вас ${waits}`, `Current steps · ${items.length} · waiting for you ${waits}`);
  // переключатель охвата: «Только <проект>» или «Группа «<имя>»» доступен, когда выбран проект или группа
  const sel = S.selProj && s.projects.find(p => p.key === S.selProj), g = curGroup(s);
  $("scopeonelbl").textContent = sel ? T(`Только ${pname(sel)}`, `Only ${pname(sel)}`)
    : g ? T(`Группа «${g.name}»`, `Group “${g.name}”`) : T("Выбранный проект", "Selected project");
  $("scopeone").disabled = !sel && !g;
  for (const b of document.querySelectorAll("[data-scope]")) b.setAttribute("aria-checked", String(b.dataset.scope === (one || grp ? "one" : "all")));
  paintSteps();
  measureSteps();
}
// Правая колонка свёрнута в полоску 44px (дизайн v2.2.0): состояние помнится в localStorage; уже 1440px полоски нет (CSS).
// Скрытая колонка остаётся в DOM: терминалы консолей и их соединения продолжают работать.
const RAIL_KEY = "aiflow.stepsRail";
let railOn = false;
const railStat = { count: 0, wait: 0 };
export function railPaint() {
  $("split").classList.toggle("rail", railOn && !CON_WIN);  // в оторванном окне консоли полоски нет
  const w = railStat.wait;
  const tip = T(`Текущие шаги: ${railStat.count}${w ? ` · ждут вас: ${w}` : ""}`, `Current steps: ${railStat.count}${w ? ` · waiting for you: ${w}` : ""}`);
  $("railsteps").title = tip;
  $("railsteps").setAttribute("aria-label", tip);
  $("railwait").hidden = !w;
  $("railwait").textContent = w;
  setHTML($("railcons"), CON.tabs.map(c => {
    const { st, cls } = conInfo(c);
    const dot = c.kind === "coordinator" && cls === "run" ? "coord" : cls;
    const name = conName(c);
    return `<button type="button" class="rcon" data-railcon="${esc(c.key)}" title="${esc(`${name} — ${st}`)}" aria-label="${esc(T(`Консоль ${name}`, `Console ${name}`))}">`
      + `<span class="cdot ${dot}" aria-hidden="true"></span><span class="rl">${esc(name)}</span></button>`;
  }).join(""));
}
export function railSet(on) {
  if (railOn === on || matchMedia("(max-width: 1439px)").matches) return;  // на узком экране свёрнутость не действует и не меняется
  railOn = on;
  try { localStorage.setItem(RAIL_KEY, on ? "1" : "0"); } catch (e) {}
  if (on && CON.wide) { CON.wide = false; conSave(); conPaint(); }  // «развернуть» консоль и полоска несовместимы: доске место возвращается
  else railPaint();
  if (!on) requestAnimationFrame(() => { conFit(conTab(CON.active)); measureSteps(); });
}
export function paintSteps() {
  $("steps").classList.toggle("open", S.stepsOpen);
  $("stepsbtn").setAttribute("aria-expanded", String(S.stepsOpen));
}
function setStepsOpen(on) {
  S.stepsOpen = on;
  paintSteps();
  measureSteps();
  if (on) $("stepstab").focus();
}
// Раскрытые описания карточек ("проект|id"): в памяти страницы, забываются, когда задача уходит из списка
const waitOpen = new Set();
// Кнопка «Показать полностью» нужна, только если текст реально не влез в свёрнутую высоту (скрытая колонка меряется нулём)
export function measureSteps() {
  const list = $("steplist");
  if (!list || !list.offsetParent) return;
  for (const it of list.querySelectorAll(".step:not(.open)")) {
    const c = it.querySelector(".wclip");
    it.classList.toggle("more", !!c && c.scrollHeight > c.clientHeight + 1);
  }
}
// Наведение на карточку подсвечивает строку задачи на доске
let hoverRow = null;
// Боковые колонки прилипают под шапкой: её высота меняется (перенос вкладок, окно оболочки)
let headEl;
function setHeadH() { document.documentElement.style.setProperty("--head-h", headEl.offsetHeight + "px"); }

// Markdown агентских текстов: сначала экранирование, потом безопасное подмножество (абзацы, списки, заголовки, код, ссылки http/https)
function mdInline(s) {
  const parts = []; let i = 0;
  s.replace(/`([^`\n]+)`/g, (m, c, at) => { parts.push(mdFmt(s.slice(i, at)), `<code>${esc(c)}</code>`); i = at + m.length; return m; });
  parts.push(mdFmt(s.slice(i)));
  return parts.join("");
}
function mdEmph(h) {
  return h.replace(/\*\*([^*\n]+?)\*\*/g, "<strong>$1</strong>")
    .replace(/(^|[^\w*])\*([^*\s][^*\n]*?)\*(?![\w*])/g, "$1<em>$2</em>")
    .replace(/(^|[^\w])_([^_\s][^_\n]*?)_(?!\w)/g, "$1<em>$2</em>");
}
function mdFmt(s) {
  const links = [];
  const h = esc(s).replace(/\[([^\]\n]+)\]\((https?:\/\/[^\s)]+)\)/g, (m, text, url) => {
    links.push(`<a href="${url}" target="_blank" rel="noopener noreferrer">${mdEmph(text)}</a>`);
    return `\u0000${links.length - 1}\u0000`;
  });
  return mdEmph(h).replace(/\u0000(\d+)\u0000/g, (m, n) => links[+n]);
}
// inline=true: без блоков (элемент списка вопросов)
function md(src, inline) {
  const lines = String(src ?? "").replace(/\r\n?/g, "\n").split("\n");
  if (inline) return lines.map(mdInline).join("<br>");
  const out = []; let para = [], list = null, code = null;
  const flush = () => {
    if (para.length) out.push(`<p>${para.map(mdInline).join("<br>")}</p>`);
    para = [];
    if (list) out.push(`<${list.tag}>${list.items.map(x => `<li>${mdInline(x)}</li>`).join("")}</${list.tag}>`);
    list = null;
  };
  for (const line of lines) {
    if (code) {
      if (/^\s*(```|~~~)/.test(line)) { out.push(`<pre><code>${esc(code.join("\n"))}</code></pre>`); code = null; } else code.push(line);
      continue;
    }
    if (/^\s*(```|~~~)/.test(line)) { flush(); code = []; continue; }
    if (!line.trim()) { flush(); continue; }
    const h = /^\s*#{1,6}\s+(.*)$/.exec(line);
    if (h) { flush(); out.push(`<div class="mdh">${mdInline(h[1])}</div>`); continue; }
    const li = /^\s*([-*+]|\d+[.)])\s+(.*)$/.exec(line);
    if (li) {
      const tag = /\d/.test(li[1]) ? "ol" : "ul";
      if (para.length || (list && list.tag !== tag)) flush();
      (list = list || { tag, items: [] }).items.push(li[2]);
      continue;
    }
    if (list) flush();
    para.push(line);
  }
  if (code) out.push(`<pre><code>${esc(code.join("\n"))}</code></pre>`);
  flush();
  return out.join("");
}
export function serveChip(s) {
  return `<a class="chip pill serve" href="${esc(s.url)}" target="_blank" rel="noopener noreferrer" title="${T("Процесс задачи (aiflow serve)", "Task process (aiflow serve)")}">${esc(s.name)} :${esc(s.port)}</a>`;
}

// Задача закончена (снята, смержена, выполнена) / ушла в «Завершённые задачи» (ещё и отвеченный вопрос).
// Одно определение для доски и для свёрнутой строки проекта: прежде строка считала «ответ дан» задачей в работе.
export const isClosed = t => t.state === "merged" || t.state === "done" || t.state === "cancelled";
// смерженная задача, у которой не прошли команды after_merge, ещё стоит на шаге «Мерж»: она не завершена
export const isEnded = t => (isClosed(t) && !t.scripts_pending) || t.state === "answered";

// задача цели, которой нет на этой доске: метка цели и круга (задачи своей цели — внутри её группы)
export function goalTag(t) {
  return t.goal ? `<span class="chip pill goal">${T("цель", "goal")} ${esc(t.goal)} · ${T("круг", "round")} ${esc(t.goal_round || 1)}</span>` : "";
}

// The top-level statements of this part of the old script, in their order.
export function initColumns() {
  try {
    S.selProj = localStorage.getItem("aiflow.selProject") || "";
    S.selGroup = S.selProj ? "" : localStorage.getItem("aiflow.selGroup") || "";
  } catch (e) {}
  // Чьи задачи в «Текущих шагах»: all — всех проектов, one — только выбранного, group — проектов выбранной группы.
  // Выбор проекта ставит one, группы — group, «Все проекты» — all.
  S.stepScope = S.selProj ? "one" : S.selGroup ? "group" : "all";
  STEP_REST = new Set(["queue", "hold", "blocked"]);
  try { railOn = localStorage.getItem(RAIL_KEY) === "1"; } catch (e) {}
  window.addEventListener("resize", measureSteps);
  document.addEventListener("click", e => {
    const b = e.target.closest("[data-wmore]");
    if (b) {
      const k = b.dataset.wmore;
      if (waitOpen.has(k)) waitOpen.delete(k); else waitOpen.add(k);
      if (S.last) renderSteps();
      return;
    }
    const sc = e.target.closest("[data-scope]");
    // вторая кнопка — «выбранное»: группа, если выбрана она, иначе проект
    if (sc && !sc.disabled) { S.stepScope = sc.dataset.scope === "one" && S.selGroup ? "group" : sc.dataset.scope; if (S.last) renderSteps(); return; }
    if (e.target.closest("#stepsbtn")) return setStepsOpen(!S.stepsOpen);
    if (e.target.closest("#stepsclose")) { setStepsOpen(false); return $("stepsbtn").focus(); }
    // щелчок мимо выезжающей панели — по доске, списку проектов или шапке — закрывает её; окна и меню поверх её не трогают
    if (S.stepsOpen && matchMedia("(max-width: 1439px)").matches && !e.target.closest("#steps") && e.target.closest(".board, .plist, header.top")
      && !e.target.closest(".task-menu, .steppop")) setStepsOpen(false);
    const pk = e.target.closest("[data-pick]");
    if (pk) setSel(pk.dataset.pick);
  });
  // Escape закрывает выезжающую панель, если не открыто ничего поверх (меню, окно CI, окно, переписка).
  // Слушатель на перехвате: обработчики меню и окна CI, снимающие их по Escape, ещё не сработали.
  document.addEventListener("keydown", e => {
    // в консоли Escape — клавиша для сессии (прервать ход), а не для панели
    if (e.key !== "Escape" || !S.stepsOpen || e.target.closest?.("#clog") || S.openMenu || S.openSteps || S.openGoalLog || S.ciRef || document.querySelector(".scrim:not([hidden]), #viewer:not([hidden]), #lightbox")) return;
    if (!matchMedia("(max-width: 1439px)").matches) return;
    setStepsOpen(false);
    $("stepsbtn").focus();
  }, true);
  document.addEventListener("mouseover", e => {
    const c = e.target.closest && e.target.closest(".step[data-step]");
    const row = c ? document.querySelector(`[data-row="${CSS.escape(c.dataset.step)}"]`) : null;
    if (row === hoverRow) return;
    if (hoverRow) hoverRow.classList.remove("hover");
    hoverRow = row;
    if (row) row.classList.add("hover");
  });
  headEl = document.querySelector("header.top");
  if (window.ResizeObserver) new ResizeObserver(setHeadH).observe(headEl);
  setHeadH();
}
