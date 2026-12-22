// The project header, events, node groups, the task menu, the tooltip and render.
// Moved from the inline script of ui.html; main.js calls initRender() in the old statement order.
import { S } from "./state.js";
import { $, CHEV, FOLDER, GEAR, LOC, SERVER, T, WARN, api, esc, folderBtn, pl, plRu, pname, postAction, showEnded, toastErr } from "./core.js";
import { many } from "./dialogs.js";
import { dis, fullTime, projClosed, renderUsage, sortProjects, time, toggleProject } from "./actions.js";
import { renderLimits } from "./limits.js";
import { reasonName, renderUsagePage } from "./usage.js";
import { checkSel, curGroup, isEnded, paintSteps, renderProjList, renderSteps, saveSel } from "./columns.js";
import { setGoalLog } from "./goals.js";
import { buildDeps, taskAt } from "./deps.js";
import { baseCiChip, ciRefresh } from "./ci.js";
import { setSteps } from "./bricks.js";
import { renderBoard } from "./board.js";
import { ensureVersion } from "./version.js";
import { paintLimits, showNode } from "./settings.js";
import { setBadge, syncPulse } from "./server.js";
import { renderTabs, showTab } from "./tabs.js";
import { offSub } from "./load.js";
import { conTick } from "./console-panel.js";

// что сказать про очередь без паузы: «идёт» — только когда в ней есть незавершённые задачи
function queueChip(p) {
  const open = (p.tasks || []).filter(t => !isEnded(t));
  if (!open.length) return `<span class="chip q-on q-none">${T("Задач в работе нет", "No tasks in progress")}</span>`;
  const waiting = open.filter(t => t.needs).length;
  return waiting === open.length ? `<span class="chip q-paused">${T("Очередь ждёт вас", "The queue is waiting for you")}</span>`
    : `<span class="chip q-on">${T("Очередь идёт", "Queue running")}</span>`;
}

function renderProject(p) {
  const k = esc(p.key);
  const forget = S.last.service && !SERVER ? `<button type="button" class="danger" data-forget="${k}" title="${T("Убрать проект из службы", "Remove the project from the service")}">${T("Убрать", "Remove")}</button>` : "";
  if (p.error) {
    return `<section class="project"><div class="phead"><h2>${esc(p.name)}</h2><span class="alert">${WARN}${esc(p.error)}</span>
      <span class="summary">${esc(p.root)}</span><div class="pacts">${forget}</div></div></section>`;
  }
  const mon = p.monitor_pid ? "" : `<span class="alert">${WARN}${T("Очередь не обрабатывается — выполните aiflow up", "The queue is not being processed — run aiflow up")}</span>`;
  const pz = p.paused;
  const reason = pz ? (pz.reasons || [pz.reason]).map(reasonName).join(", ") : "";
  // kept — причины паузы, которые кнопка не снимает (нет базовой ветки): они уходят сами
  const kept = (pz && pz.kept) || [];
  const stuck = pz && kept.length === (pz.reasons || [pz.reason]).length;  // других причин нет: кнопка бессильна
  const keptHint = kept.map(x => reasonName(x.reason) + " — " + x.lifts).join("; ");
  // hold — красная базовая ветка: очередь работает, ждут только ревью и мерж
  const hold = p.review_hold;
  // у записи, сделанной до 0.2.108, адреса сборки нет: тогда ведём на сборки базовой ветки
  const redUrl = hold && (/^https?:\/\//.test(hold.url || "") ? hold.url
    : /^https?:\/\//.test(p.repo_url || "") ? `${p.repo_url}/actions?query=${encodeURIComponent("branch:" + p.base)}` : "");
  // rerun — упавшие задания уже перезапущены: ветка не «красная», а ждёт итога перезапуска
  const holdState = hold ? `<span class="chip q-paused" title="${esc(hold.lifts)}">${T("Ревью и мерж ждут: ", "Review and merge wait: ")}${
    hold.rerun ? T(`перезапуск сборки ${esc(p.base)}`, `rerun of the ${esc(p.base)} build`) : T(`ветка ${esc(p.base)} красная`, `${esc(p.base)} is red`)}${
    redUrl ? ` · <a href="${esc(redUrl)}" target="_blank" rel="noopener noreferrer">${hold.rerun ? T("сборка", "build") : T("упавшая сборка", "failed build")}</a>` : ""}</span>` : "";
  const qstate = pz ? `<span class="chip q-paused"${kept.length ? ` title="${esc(keptHint)}"` : ""}>${T("Очередь на паузе", "Queue paused")}: ${esc(reason)}${pz.until ? T(", до ", ", until ") + time(pz.until) : ""}</span>`
    : holdState || queueChip(p);
  // сервер: «Дать задачу» — окно с формой (действие enqueue); служба — чат с координатором в терминале
  const give = SERVER ? `<button type="button" class="primary" data-newtask="${k}">${T("Дать задачу", "Give a task")}</button>`
    : `<button type="button" class="primary" data-act="open_orchestrator" data-project="${k}" title="${T("Открыть чат с координатором проекта: просто напишите там, что сделать", "Open the chat with the project coordinator: just write there what to do")}">${T("Дать задачу", "Give a task")}</button>`;
  const resumeLabel = T("Продолжить очередь", "Resume queue");
  // красная базовая ветка: решение за пользователем — поставить починку или продолжить ревью и мерж поверх неё
  const red = !SERVER && hold && (hold.reasons || []).includes("integration_red");  // сервер этих действий не передаёт
  const redBtns = !red ? "" : (hold.can_fix ? `<button type="button" data-act="fix_base" data-project="${k}"${dis(p.key, null)} title="${T("Поставить задачу, которая починит сборку ветки", "Add a task that fixes the branch build")} ${esc(p.base)}">${T("Поставить починку", "Add a fix task")}</button>` : "")
    + `<button type="button" data-act="accept_red" data-project="${k}"${dis(p.key, null)} title="${T(`Ревью и мерж пойдут, хотя ветка ${esc(p.base)} красная: её уже чинит другая задача или сборка падает не из-за кода. Покраснеет следующий коммит — пауза вернётся`, `Review and merge go on though ${esc(p.base)} is red: another task already fixes it, or the build fails for a reason outside the code. If the next commit turns red, the pause returns`)}">${T("Продолжить ревью и мерж", "Continue review and merge")}</button>`;
  const qbtn = give + redBtns + (stuck
    ? `<button type="button" disabled title="${esc(T("Кнопка эту паузу не снимает: ", "The button does not lift this pause: ") + keptHint)}">${resumeLabel}</button>`
    : `<button type="button" data-act="${pz ? "resume" : "pause"}" data-project="${k}"${dis(p.key, null)}>${pz ? resumeLabel : T("Пауза очереди", "Pause queue")}</button>`);
  // красная базовая ветка (integration_red, без своего заголовка и не перезапуск): короткий хвост, как в ProjectHeader макета;
  // как снять паузу (hold.lifts) — в подсказке метки. Остальные причины (раннеры, GitHub) и перезапуск — с hold.lifts
  const redTail = hold && !hold.title && !hold.rerun && (hold.reasons || []).includes("integration_red")
    ? T("ревью и мерж — после зелёной сборки", "review and merge — after a green build") : esc(hold && hold.lifts);
  const alerts = mon + (kept.length ? `<span class="alert warn">${WARN}${T("Очередь стоит", "The queue is stopped")}: ${esc(keptHint)}.${stuck ? T(" Кнопка «Продолжить очередь» эту паузу не снимает.", " The “Resume queue” button does not lift this pause.") : ""}</span>` : "")
    + (p.tick_error ? `<span class="alert">${WARN}${esc(p.tick_error.text)}${Number(p.tick_error.count) > 1 ? T(` — ${esc(p.tick_error.count)} раз подряд с ${time(p.tick_error.since)}`, ` — ${esc(p.tick_error.count)} times in a row since ${time(p.tick_error.since)}`) : ""}.${T(" Служба повторяет проход сама; надпись исчезнет, когда он пройдёт.", " The service retries the pass itself; this line goes away when it passes.")}</span>` : "")
    + (hold ? `<span class="alert warn">${WARN}${hold.title ? esc(hold.title[0].toUpperCase() + hold.title.slice(1)) : hold.rerun ? T(`Сборка ветки ${esc(p.base)} перезапущена`, `The ${esc(p.base)} build was rerun`) : T(`Ветка ${esc(p.base)} красная`, `${esc(p.base)} is red`)}${T(": задачи планируются и пишутся как обычно, ", ": tasks are planned and written as usual, ")}${redTail}.</span>` : "");
  const psTip = T("Настройки проекта", "Project settings");
  // шестерёнка — в заголовке, сразу за папкой (дизайн v2.2.0, ProjectHeader): справа только кнопки очереди
  const psBtn = `<button type="button" class="icon-btn pgear" data-psettings="${k}" title="${psTip}" aria-label="${psTip} ${esc(p.name)}">${GEAR}</button>`;
  // проект без задач — одна шапка, без доски (дизайн v2.2.0): сворачивать и разворачивать нечего
  const bare = !(p.tasks || []).length;
  const open = !bare && !projClosed.has(p.key);
  const fold = `<button type="button" class="icon-btn pfold" data-toggle-project="${k}"${bare ? " disabled" : ""} aria-expanded="${open}" title="${open ? T("Свернуть проект", "Collapse the project") : T("Развернуть проект", "Expand the project")}" aria-label="${open ? T("Свернуть проект", "Collapse the project") : T("Развернуть проект", "Expand the project")} ${esc(p.name)}">${CHEV}</button>`;
  // свёрнутый проект: вместо доски — сколько задач идёт и сколько ждёт вас
  const live = (p.tasks || []).filter(t => !isEnded(t));  // как доска: «Завершённые задачи» сюда не входят
  const waits = live.filter(t => t.needs).length;
  const folded = open ? "" : `<span class="summary">${T("задач в работе", pl(live.length, "task", "tasks") + " in progress")}: ${live.length}${waits ? T(`, ждут вас: <b>${waits}</b>`, `, <b>${waits}</b> waiting for you`) : ""}</span>`;
  return `<section class="project${open ? "" : " folded"}">
    <div class="phead">
      <h2>${fold}${/^https?:\/\//.test(p.repo_url || "") ? `<a href="${esc(p.repo_url)}" target="_blank" rel="noopener noreferrer" title="${T("Открыть репозиторий", "Open the repository")}">${esc(p.name)}</a>` : esc(p.name)}${SERVER ? "" : folderBtn(k)}${psBtn}</h2>
      <span class="base"><span>${T("база", "base")}</span><b>${esc(p.base)}</b>${baseCiChip(p)}<span>${T(`· до ${esc(p.concurrency)} сессий параллельно`,
        `· up to ${esc(p.concurrency)} ${pl(Number(p.concurrency), "session", "sessions")} in parallel`)}</span></span>
      ${qstate}${alerts}${folded}
      <div class="pacts">${qbtn}${forget}</div>
      ${folderRow(p)}
    </div>
    ${open ? renderBoard(p) : ""}
  </section>`;
}

// ---------- подключённые папки проекта: ряд чипов под заголовком ----------
// Сообщение рядом с чипами («Открыта в проводнике…») живёт в памяти страницы: фоновая перерисовка доски его не стирает.
const fnote = { k: "", text: "", h: 0 };

function folderRow(p) {
  const list = p.folders || [];
  if (!list.length) return "";
  const chips = list.map((f, i) => {
    const miss = f.status === "missing", write = f.access === "write";
    const sub = miss ? T("нет на диске", "missing") : write ? T("чтение и запись", "read and write") : "";
    // сервер пути не знает и открыть папку не может: чип — не кнопка, подсказка без пути
    const tip = SERVER ? (miss ? T("Папки нет на диске ноды — задачи идут без неё", "The folder is missing on the node's disk — tasks go without it") : f.description || "")
      : (miss ? T("Папки нет по этому пути — сессии задач её не получат: ", "No folder at this path — task sessions will not get it: ") : T("Открыть в проводнике: ", "Open in the file explorer: "))
        + f.path + (f.description ? "\n" + f.description : "");
    const inner = `${miss ? WARN : FOLDER}<b>${esc(f.label)}</b>${sub ? `<span class="fsub">${esc(sub)}</span>` : ""}`;
    const cls = `fchip${miss ? " miss" : ""}`;
    return SERVER ? `<span class="${cls}"${tip ? ` title="${esc(tip)}"` : ""}>${inner}</span>`
      : `<button type="button" class="${cls}" data-fchip="${i}" data-project="${esc(p.key)}" title="${esc(tip)}" aria-label="${esc((miss ? T("Папка не найдена: ", "Folder not found: ") : T("Открыть папку ", "Open the folder ")) + f.label)}">${inner}</button>`;
  }).join("");
  return `<div class="frow" role="group" aria-label="${T("Папки проекта", "Project folders")}"><span class="flbl">${T("Папки", "Folders")}</span>${chips}`
    + `<span class="fnote" role="status" data-fnote="${esc(p.key)}">${fnote.k === p.key ? esc(fnote.text) : ""}</span></div>`;
}

function showFolderNote(k, text, ms) {
  clearTimeout(fnote.h);
  fnote.k = k; fnote.text = text;
  const paint = () => { for (const el of document.querySelectorAll("[data-fnote]")) el.textContent = el.dataset.fnote === fnote.k ? fnote.text : ""; };
  paint();
  fnote.h = setTimeout(() => { fnote.k = ""; fnote.text = ""; paint(); }, ms);
}

// щелчок по чипу: найденную папку открывает проводник, пропавшую — объясняем, не обращаясь к службе
export async function folderChipClick(el) {
  const k = el.dataset.project, p = S.last && S.last.projects.find(x => x.key === k), f = p && (p.folders || [])[Number(el.dataset.fchip)];
  if (!f) return;
  if (f.status === "missing") {
    return showFolderNote(k, T(`Папки «${f.label}» нет по пути ${f.path} — задачи идут без неё. Путь меняется в настройках проекта → «Папки».`,
      `The folder “${f.label}” is not at ${f.path} — tasks go without it. Change the path in the project settings → “Folders”.`), 6000);
  }
  try {
    await postAction({ action: "open_attached_folder", project: k, value: f.path });
    showFolderNote(k, T("Открыта в проводнике: ", "Opened in the file explorer: ") + f.path, 2500);
  } catch (e) { if (!e.silent) toastErr(e.message); }
}

// Heading of a day group: «Сегодня, 19 декабря», «Вчера, 18 декабря», then the date (with the year when it is not the current one).
// The day is the LOCAL calendar day of the event, not the UTC date in the string.
function dayTitle(d, now) {
  const day = x => new Date(x.getFullYear(), x.getMonth(), x.getDate());
  const ago = Math.round((day(now) - day(d)) / 864e5);
  const date = d.toLocaleDateString(T("ru-RU", "en-US"), d.getFullYear() === now.getFullYear()
    ? { day: "numeric", month: "long" } : { day: "numeric", month: "long", year: "numeric" });
  return ago === 0 ? T("Сегодня, ", "Today, ") + date : ago === 1 ? T("Вчера, ", "Yesterday, ") + date : date;
}

// Events (already sorted, newest first) -> [{ key, title, items }], one group per local day, in the order of the events.
export function groupEventsByDay(events, now = new Date()) {
  const groups = [];
  for (const e of events) {
    const d = new Date(e.at);
    const ok = !isNaN(d);
    const key = ok ? `${d.getFullYear()}-${d.getMonth()}-${d.getDate()}` : "";
    let g = groups[groups.length - 1];
    if (!g || g.key !== key) groups.push(g = { key, title: ok ? dayTitle(d, now) : "—", items: [] });
    g.items.push(e);
  }
  return groups;
}

function renderEvents() {
  const all = [];
  for (const p of S.last.projects) for (const e of p.events || []) all.push({ ...e, proj: pname(p) });
  all.sort((a, b) => String(b.at).localeCompare(String(a.at)));
  const shown = all.slice(0, 60);
  const hm = at => { const d = new Date(at); return isNaN(d) ? "" : d.toLocaleTimeString(LOC(), { hour: "2-digit", minute: "2-digit" }); };
  $("evcount").textContent = shown.length ? T(`последние ${shown.length} ${plRu(shown.length, "событие", "события", "событий")}`, `last ${shown.length} ${pl(shown.length, "event", "events")}`) : "";
  setHTML($("evlist"), shown.length
    ? groupEventsByDay(shown).map(g => `<section aria-label="${esc(g.title)}"><h2>${esc(g.title)}</h2><ol>${g.items.map(e =>
      `<li data-kind="${esc(e.kind)}"><time>${hm(e.at)}</time><span class="evt">${many() ? `<span class="evp">${esc(e.proj)}</span>` : ""}<span class="tx">${esc(e.text)}</span></span></li>`).join("")}</ol></section>`).join("")
    : `<div class="evempty">${T("Событий пока нет.", "No events yet.")}</div>`);
}

function renderSettingsProjects() {
  if (S.tab === "settings") ensureVersion(S.verNoProj && S.last.projects.some(p => !p.error));  // версия может ждать список проектов (запасной источник)
  paintLimits();  // строки Claude и opencode в карточке «Лимиты» — из /api/state
}

// Сервер: проекты — под заголовком своей ноды; группы — в порядке нод, внутри группы — выбранный порядок проектов
function renderNodeGroups(projects) {
  const groups = new Map();
  for (const p of projects) {
    const n = p.node || { id: "", name: "" };
    if (!groups.has(n.id)) groups.set(n.id, { node: n, list: [] });
    groups.get(n.id).list.push(p);
  }
  return [...groups.values()].map(g => `<section class="node">${nodeHead(g.node)}${sortProjects(g.list).map(renderProject).join("")}</section>`).join("");
}

function nodeHead(n) {
  const seen = n.last_seen ? (n.online ? T("был в сети ", "last seen ") : T("снимок от ", "snapshot from ")) + fullTime(n.last_seen) : "";
  const bits = [n.online ? T("в сети", "online") : `<span class="offline">${T("офлайн", "offline")}</span>`];
  if (seen) bits.push(esc(seen));
  if (n.plugin_version) bits.push(T("плагин ", "plugin ") + esc(n.plugin_version));
  return `<div class="nodehead"><h2><span class="ndot${n.online ? " on" : ""}"></span>${esc(n.name || n.id || T("нода", "node"))}</h2>`
    + `<span class="sub">${bits.join(" · ")}</span></div>`;
}

// Перерисовывать блок, только если его разметка изменилась: иначе каждые 5 секунд
// сбрасывались бы выделение текста, фокус и прокрутка внутри блоков.
export function setHTML(el, html) {
  if (el._html === html) return;
  el._html = html;
  el.innerHTML = html;
}

// Пока пользователь выделяет текст, свежее состояние откладывается до снятия выделения.
export function selecting() {
  const sel = window.getSelection();
  return !!sel && !sel.isCollapsed && sel.toString().length > 0;
}
export function setMenu(mk) { S.openMenu = mk; if (S.last) render(S.last); if (mk) document.querySelector(".task-menu .menu-item:not(:disabled)")?.focus(); }
// Доска идёт за консолью: открыли, переключили или закрыли сессию — обводки бруска и метки «Все шаги» меняются сразу,
// а не на следующем опросе состояния. Один кадр на пачку вызовов; консоль не трогает — render строит доску и колонку
var boardRaf;
export function boardRepaint() {
  if (boardRaf) return;
  boardRaf = requestAnimationFrame(() => { boardRaf = 0; if (S.last && !selecting()) render(S.last); });
}
// Подсказка у элементов с data-tip: показывается сразу при наведении. Системная (title) ждёт около секунды,
// а по шагам доски водят курсором подряд.
let tip;

export function render(s) {
  S.last = s;
  const n = s.projects.length;
  buildDeps();
  if (S.hl && !taskAt(S.hl)) S.hl = null;
  if (SERVER) {
    const nn = new Set(s.projects.map(p => (p.node || {}).id)).size;
    $("title").textContent = "aiflow";
    $("sub").textContent = T(`сервер aiflow: нод ${nn}, проектов ${n}`,
      `aiflow server: ${nn} ${pl(nn, "node", "nodes")}, ${n} ${pl(n, "project", "projects")}`);
  } else if (s.service) {
    $("title").textContent = "aiflow";
    $("sub").textContent = T(`служба работает · проектов: ${n}`, `service running · projects: ${n}`)
      + (s.node && s.node.state ? " · " + s.node.state : "");  // адрес — отдельной строкой под названием
  } else {
    $("title").textContent = n ? s.projects[0].name : "aiflow";
    $("sub").innerHTML = `<span class="offline">${T("панель одного проекта, служба не запущена — aiflow up запустит её для всех проектов",
      "single-project panel, the service is not running — aiflow up starts it for all projects")}</span>`;
  }
  const na = $("nodeaddr"), nd = !SERVER && s.service ? s.node : null;
  na.hidden = !(nd && nd.origin);
  na.textContent = nd && nd.origin ? nd.origin : "";
  na.classList.toggle("err", !!(nd && (nd.error || nd.status === "revoked")));
  if (!SERVER) showNode(s.node);
  // перерисовка без связи (меню, сворачивание) не должна возвращать «служба работает»: успешная загрузка снимает is-off раньше
  if (document.body.classList.contains("is-off")) $("sub").textContent = offSub();
  checkSel(s);
  $("addproj").hidden = !(s.service && !SERVER);  // добавить проект может только общая панель службы
  renderProjList(s);
  renderSteps();
  if (!SERVER) conTick();
  setBadge(s.projects.reduce((sum, p) => sum + (p.tasks || []).filter(t => t.needs).length, 0));
  // выбран проект в левой колонке — на доске только он; выбрана группа — только её проекты
  const grp = curGroup(s);
  const shown = S.selProj ? s.projects.filter(p => p.key === S.selProj) : grp ? s.projects.filter(p => grp.keys.includes(p.key)) : s.projects;
  setHTML($("projects"), !n ? `<section class="empty-card">${FOLDER}<h2>${T("Проектов пока нет", "No projects yet")}</h2><p>${SERVER
    ? T("Ноды ещё не прислали проекты: запустите <code>aiflow up</code> в каталоге проекта на ноде.", "The nodes have not sent any projects yet: run <code>aiflow up</code> in a project folder on a node.")
    : T("Служба работает, но не знает ни одного проекта. Откройте терминал в папке проекта и выполните <code>aiflow up</code> — проект появится здесь и в списке слева сам.",
      "The service is running but knows no project. Open a terminal in a project folder and run <code>aiflow up</code> — the project appears here and in the list on the left by itself.")}</p>${s.service && !SERVER
    ? `<div class="go"><button type="button" class="primary" data-addproj>${T("Добавить проект", "Add project")}</button></div>`
      + `<p class="alt">${T("Или «+» у заголовка «Проекты» слева. Пока можно спросить координатора — кнопка наверху слева.",
        "Or the “+” next to the “Projects” heading on the left. Meanwhile you can ask the coordinator — the button at the top left.")}</p>` : ""}</section>`
    : SERVER ? renderNodeGroups(shown) : sortProjects(shown).map(renderProject).join(""));
  // расход: у сервера — прежняя таблица из состояния, у службы — лимиты слева и окно «Расход» по /api/usage
  if (SERVER) renderUsage(); else { renderLimits(s); renderUsagePage(); }
  renderEvents();
  renderSettingsProjects();
  renderTabs();
  ciRefresh();
}

// Карточка «Текущих шагов» → строка задачи на доске: вкладка задач, проект показан и развёрнут, задача и её связи подсвечены
export function gotoTask(ref) {
  const i = ref.lastIndexOf("|"), key = ref.slice(0, i), t = taskAt(ref);
  if (!t) return;
  showTab("tasks");
  if (S.selProj && S.selProj !== key) { S.selProj = ""; saveSel(); }  // доска показывает другой проект: снова все
  const grp = S.last && curGroup(S.last);
  if (grp && !grp.keys.includes(key)) {  // и другую группу: тоже снова все, и шаги — по всем проектам
    S.selGroup = ""; if (S.stepScope === "group") S.stepScope = "all"; saveSel();
  }
  if (S.stepsOpen && matchMedia("(max-width: 1439px)").matches) { S.stepsOpen = false; paintSteps(); }  // панель закрыла бы строку
  if (projClosed.has(key)) toggleProject(key);
  if (isEnded(t)) showEnded.add(key);
  S.hl = ref;
  if (S.last) render(S.last);
  // подсветка после перехода гаснет сама; если пользователь уже выделил другое — не трогаем
  clearTimeout(S.gotoHlTimer);
  S.gotoHlTimer = setTimeout(() => { if (S.hl === ref) { S.hl = null; if (S.last) render(S.last); } }, 2500);
  const row = document.querySelector(`[data-row="${CSS.escape(ref)}"]`);
  if (row) { row.scrollIntoView({ block: "center", behavior: "smooth" }); row.querySelector(".thead")?.focus?.({ preventScroll: true }); }
}

// Ссылки наружу открывает служба, в браузере по умолчанию: панель — окно приложения Edge или Chrome, и ссылка из
// него открылась бы в том же браузере. Служба не ответила — обычным способом. На сервере — обычная новая вкладка.
export async function openOutside(href) {
  try {
    await api("POST", "/api/action", { action: "open_url", value: href });
    return;
  } catch (e) { if (e.silent) return; }
  window.open(href, "_blank", "noopener");
}

// The top-level statements of this part of the old script, in their order.
export function initRender() {
  boardRaf = 0;
  document.addEventListener("keydown", e => {
    if (e.key === "Escape" && S.openSteps && !e.target.closest?.("#clog")) { const ref = S.openSteps; setSteps(null); document.querySelector(`[data-steps="${CSS.escape(ref)}"]`)?.focus(); return; }
    if (e.key === "Escape" && S.openGoalLog && !e.target.closest?.("#clog")) { const ref = S.openGoalLog; setGoalLog(null); document.querySelector(`[data-glog="${CSS.escape(ref)}"]`)?.focus(); return; }
    if (e.key === "Escape" && S.openMenu) { const mk = S.openMenu; setMenu(null); document.querySelector(`[data-menu="${CSS.escape(mk)}"]`)?.focus(); return; }
    if (e.key === "Escape" && S.hl && $("viewer").hidden) { S.hl = null; if (S.last) render(S.last); return; }
    // стрелки, Home и End ходят по пунктам открытого меню
    if (!S.openMenu || !["ArrowDown", "ArrowUp", "Home", "End"].includes(e.key)) return;
    const items = [...document.querySelectorAll(".task-menu .menu-item:not(:disabled)")];
    if (!items.length) return;
    e.preventDefault();
    const i = items.indexOf(document.activeElement), n = items.length;
    const to = e.key === "Home" ? 0 : e.key === "End" ? n - 1 : e.key === "ArrowDown" ? (i + 1) % n : (i - 1 + n) % n;
    items[to].focus();
  });
  tip = $("tip");
  document.addEventListener("mouseover", (e) => {
    const el = e.target.closest && !e.target.closest(".ci-chip, #cipop") ? e.target.closest("[data-tip]") : null;
    if (!el) { tip.hidden = true; return; }
    tip.textContent = el.dataset.tip;
    tip.hidden = false;
    const r = el.getBoundingClientRect(), w = tip.offsetWidth, h = tip.offsetHeight, gap = 6;
    // у карточки шага подсказка всегда над всей карточкой (а не над заголовком или описанием, на которые навели) и
    // по её левому краю; у остальных элементов — над самим элементом, по центру
    const card = el.closest(".brick"), a = card ? card.getBoundingClientRect() : r;
    tip.style.left = Math.max(8, Math.min(window.innerWidth - w - 8, card ? a.left : a.left + a.width / 2 - w / 2)) + "px";
    tip.style.top = (a.top - gap - h < 8 ? a.bottom + gap : a.top - gap - h) + "px";
  });
  document.addEventListener("scroll", () => { tip.hidden = true; }, true);
  document.addEventListener("mouseleave", () => { tip.hidden = true; });

  document.addEventListener("selectionchange", () => {
    if (S.pendingState && !selecting()) { const s = S.pendingState; S.pendingState = null; render(s); syncPulse(); }
  });
}
