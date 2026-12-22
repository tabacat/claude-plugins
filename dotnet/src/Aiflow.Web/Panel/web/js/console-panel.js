// Session consoles: tabs, the picker, the header and restoring.
// Moved from the inline script of ui.html; main.js calls initConsolePanel() in the old statement order.
import { S } from "./state.js";
import { $, CON_WIN, SERVER, T, api, esc, pname, toast, toastErr } from "./core.js";
import { ROLE_NAME, findTask, project } from "./dialogs.js";
import { railPaint } from "./columns.js";
import { blockersOf, refOf } from "./deps.js";
import { SS_ROLE, ssContinuation, ssItems, ssRole, ssWord } from "./bricks.js";
import { boardRepaint, setHTML } from "./render.js";
import { conLog } from "./conlog.js";
import { CON, CON_DOCK_KEY, CON_EXT, CON_HOME, CON_KEY, CON_NARROW, CON_OFF, CON_WIDE, conAction, conAdd, conCheck, conClaim, conConnect, conDropWs, conFit, conHeld, conIcon, conKey, conOpen, conOut, conOutAdd, conOutDrop, conOutSet, conSave, conShow, conTab, conTrustWatch } from "./console.js";
import { conMenuInit } from "./console-menu.js";
import { chatBindTab, chatInfo, chatPaint } from "./chat.js";

// Сессия вкладки задачи из session_steps: сессия Claude (или ревью opencode) с sid вкладки
export function conItemOf(c) {
  if (!c.task) return null;
  const items = ssItems(findTask(c.project, c.task));
  return items.find(s => s.kind === (c.kind === "reviewer" ? "reviewer" : "claude") && s.sid === c.sid) || null;
}
// Отпустить терминал вкладки: служба закрывает attach (сессия работает дальше), xterm остаётся для следующей консоли
export async function conDetach(c) {
  const id = c.terminal;
  conLog("detach", c);
  conDropWs(c);
  c.terminal = null;
  c.state = "exited";
  c.conn = "";
  if (CON_WIN) conOutDrop(id);
  boardRepaint();
  if (!id) return;
  try { await api("DELETE", "/api/terminal/" + encodeURIComponent(id)); }
  catch (e) { if (!e.silent && e.status !== 404) toastErr(T("Консоль не закрылась: ", "The console did not close: ") + e.message); }
}
// Щелчок по сессии шага (значок бруска, половинка раунда, точка, лента): та же вкладка задачи переключается на неё.
// Живая сессия Claude (идёт, ждёт ответа, ждёт хода) — в терминал; остановленная, у которой есть продолжение, — тоже
// в терминал: служба ответит moved и откроет продолжение; остановленная без продолжения — вкладка в терминале в
// состоянии «завершена» с «Продолжить» для этого sid; ревью opencode — терминал `opencode -s`, и у закрытой задачи
// (служба откажет — тост с ошибкой).
export async function conItem(project, task, key) {
  if (SERVER) return;
  const items = ssItems(findTask(project, task));
  const s = items.find(x => x.key === key);
  if (!s) return toast(T("Сессия не найдена: состояние обновится через несколько секунд", "The session is not found: the state updates in a few seconds"));
  const c = conTab(conKey(project, task));
  if (c && c.busy) return conShow(c.key);
  // сессия в держателе: open_session открывает её чат (история и «Продолжить сессию»), ничего не запуская
  if (s.chat) {
    if (c && c.kind === "chat" && c.sid === s.sid) return conShow(c.key);
    if (c && c.terminal) await conDetach(c);
    return conOpen("open_session", project, task, s.sid);
  }
  if (s.kind === "reviewer") {
    if (c && c.kind === "reviewer" && c.sid === s.sid && c.terminal && c.state === "running") return conShow(c.key);
    if (c) await conDetach(c);
    return conOpen("open_reviewer", project, task, s.sid);
  }
  const live = s.kind === "claude" && (s.state === "working" || s.state === "waiting" || s.state === "idle");
  const next = s.kind === "claude" && !live ? ssContinuation(items, s.sid) : null;
  if (live || next) {
    if (c && c.sid === (next || s.sid) && c.terminal && c.state === "running") return conShow(c.key);
    if (c) await conDetach(c);
    return conOpen("open_session", project, task, s.sid);
  }
  const tab = c || conAdd(project, task, "attach");
  if (tab.terminal) await conDetach(tab);
  if (tab.term) tab.term.reset();  // на экране остаётся не та сессия, которую выбрали
  Object.assign(tab, { kind: "attach", sid: s.sid, state: "exited", exitCode: null, conn: "" });  // «Продолжить» откроет именно её
  conLog("pick_ended", tab, { item: s.state });
  conShow(tab.key);
  boardRepaint();
}
const SS_DOT = { working: "run", waiting: "wait", failed: "fail" };
const CON_CHEV = "M2 3.5l3 3 3-3";
const conGoalSession = (t, s) => !!t && t.kind === "goal" && s.role === "planner";
function conLabel(t, s, items) {
  if (!conGoalSession(t, s)) return s.label || "";
  const k = items.filter(x => conGoalSession(t, x)).indexOf(s) + 1;
  return T(`Круг ${k} · решение`, `Round ${k} · decision`);
}
const conRoleOf = (t, s) => conGoalSession(t, s) ? T("сессия цели", "goal session") : ssRole(s);
// Группа списка: половинка раунда — «Ревью, раунд N»; сессия цели — её круг; остальные — шаг без номера и причины
function conGroup(t, s, items) {
  if (s.half && s.round) return T(`Ревью, раунд ${s.round}`, `Review, round ${s.round}`);
  if (conGoalSession(t, s)) return conLabel(t, s, items);
  return String(s.label || "").split(" · ")[0].replace(/\s+\d+$/, "");
}
const conRowLabel = (t, s) => conGoalSession(t, s) ? T("решение", "decision") : String(s.label || "").replace(/^[рr]\d+ · /, "");
function conPicker(c, item, roleText) {
  const t = c.task ? findTask(c.project, c.task) : null, items = ssItems(t);
  if (items.length < 2) return roleText ? `<span class="crole">${esc(roleText)}</span>` : "";
  const label = item ? conLabel(t, item, items) : T("Сессии", "Sessions"), role = item ? conRoleOf(t, item) : roleText;
  const btn = `<button type="button" class="cpickbtn" data-cact="pick" aria-haspopup="listbox" aria-expanded="${S.conPickOpen}" title="${T("Все сессии задачи по шагам", "All the task's sessions by step")}">`
    + `<span class="pl">${esc(label)}</span>${role ? `<span class="pr">· ${esc(role)}</span>` : ""}<span class="pn">${T(`сессий: ${items.length}`, `sessions: ${items.length}`)}</span>${conIcon(CON_CHEV, 10)}</button>`;
  if (!S.conPickOpen) return btn;
  let rows = "", group = null;
  for (const s of items) {
    const g = conGroup(t, s, items);
    if (g !== group) { group = g; rows += `<div class="pg" role="presentation">${esc(g)}</div>`; }
    const on = !!item && item.key === s.key;
    const meta = on ? T("открыта", "open") : s.state === "working" ? T("идёт", "running") : s.state === "waiting" ? T("ждёт вас", "waits for you")
      : s.state === "failed" ? T("упала", "failed") : "";
    rows += `<button type="button" class="po${on ? " on" : ""}" role="option" aria-selected="${on}" data-cpick="${esc(s.key)}">`
      + `<span class="cdot ${SS_DOT[s.state] || ""}"></span><span class="pt"><span class="pl">${esc(conRowLabel(t, s))}</span> <span class="pr">· ${esc(conRoleOf(t, s))}</span></span>`
      + `${meta ? `<span class="pm">${esc(meta)}</span>` : ""}</button>`;
  }
  return btn + `<div class="cpick" role="listbox" aria-label="${T("Сессии задачи", "The task's sessions")}">${rows}</div>`;
}
// Режим консоли по макету: live — идёт (с «Прервать»), idle — сессия ждёт хода (ввод открыт, без «Прервать»), ask — ждёт
// ответа, elsewhere — открыта в другом окне, ended — завершена (последний экран остаётся в терминале), none — сессии ещё нет;
// connect и error — подключение и обрыв связи (их в макете нет)
function conMode(c, cls) {
  if (c.state === "none") return "none";
  if (c.conn === "connecting") return "connect";
  if (c.conn === "error") return "error";
  if (c.state === "elsewhere") return "elsewhere";
  if (c.state === "exited") return "ended";
  return cls === "wait" ? "ask" : cls === "run" ? "live" : "idle";
}
// Роль, слово и цвет состояния вкладки. «Ждёт ответа» — только когда сама сессия ждёт ввода (task.session.waiting).
export function conInfo(c) {
  const item = conItemOf(c), t = item ? findTask(c.project, c.task) : null;
  const info = conTermInfo(c);
  if (item) info.role = conRoleOf(t, item);
  // консоль идёт, а сессия закончила ход: «ждёт хода», точка как у пройденной
  if (item && item.state === "idle" && info.cls === "run") Object.assign(info, { st: ssWord("idle"), cls: "" });
  return info;
}
function conTermInfo(c) {
  const t = c.task ? findTask(c.project, c.task) : null;
  const cur = t && t.session && t.session.id && t.session.id === c.sid ? t.session : null;
  const seen = cur || (t && (t.sessions || []).find(x => x.id === c.sid)) || {};
  const r = seen.role || (c.kind === "chat" && c.task ? c.role : null);
  const role = c.task ? (ROLE_NAME[r] ? ROLE_NAME[r]().toLowerCase() : "") : T("чат", "chat");
  if (c.state === "none") return { role, st: T("сессии ещё нет", "no session yet"), cls: "" };
  if (c.kind === "chat") return Object.assign({ role }, chatInfo(c));
  if (c.conn === "connecting") return { role, st: T("подключение…", "connecting…"), cls: "" };
  if (c.conn === "error") return { role, st: T("нет связи", "disconnected"), cls: "fail" };
  if (c.state === "elsewhere") return { role, st: T("открыта в другом окне", "open in another window"), cls: "" };
  if (c.state === "exited") return { role, st: T("завершена", "ended"), cls: c.exitCode ? "fail" : "" };
  if (cur && cur.waiting) return { role, st: T("ждёт ответа", "waiting for your answer"), cls: "wait" };
  return { role, st: T("идёт", "running"), cls: "run" };
}
export function conName(c) { return c.task ? c.task : T("Координатор", "Coordinator"); }
const CON_PIN = "M3.5 1.5h3l-.5 3 1.5 1.5h-5L4 4.5zM5 6v2.5";
export function conPaint() {
  // режим вкладок, а активной нет, хотя вкладки появились (открылась сама): показывается последняя
  if (!CON_WIN && CON.mode === "tabs" && !CON.active && CON.tabs.length) { CON.active = (conTab(conLastKey) || CON.tabs[0]).key; conSave(); }
  setHTML($("ctabs"), CON.tabs.map((c, i) => {
    const { role, cls } = conInfo(c), on = CON.active === c.key;
    const dot = c.kind === "coordinator" && cls === "run" ? "coord" : cls;
    const close = T(`Закрыть консоль ${conName(c)}`, `Close console ${conName(c)}`);
    // подпись вкладки — сессия шага («р2 ревью»), подсказка — «название — сессия, роль»
    const t = c.task ? findTask(c.project, c.task) : null, item = conItemOf(c);
    const label = item ? conLabel(t, item, ssItems(t)) : "";
    const tabRole = label ? label.replace(" · ", " ") : role;
    const tip = t ? `${t.title || c.task} — ${[label, role].filter(Boolean).join(", ")}` : conName(c);
    const pin = c.pinned ? `<span class="cpin" title="${T("Закреплена", "Pinned")}">${conIcon(CON_PIN, 10)}</span>` : "";
    return `<span class="ctab${on ? " on" : ""}${c.pinned ? " pinned" : ""}" role="none"><button type="button" class="stab" role="tab" id="ctab${i}" aria-selected="${on}" aria-controls="cbody" data-ctab="${esc(c.key)}" title="${esc(tip)}">`
      + `<span class="cdot ${dot}"></span>${pin}<span class="l">${esc(conName(c))}${tabRole ? ` <span class="r">${esc(tabRole)}</span>` : ""}</span></button>`
      + `<button type="button" class="cx" data-cclose="${esc(c.key)}" aria-label="${esc(close)}" title="${T("Закрыть консоль (сессия продолжит работать)", "Close the console (the session keeps running)")}">${conIcon("M2 2l6 6M8 2l-6 6", 10)}</button></span>`;
  }).join(""));
  railPaint();
  const coord = $("coordbtn");
  coord.classList.toggle("on", CON.active === "h");
  coord.setAttribute("aria-pressed", String(CON.active === "h"));
  const c = conTab(CON.active);
  const split = $("split");
  // режим вкладок без вкладок: «Открытых сессий нет» на месте консоли, колонка той же ширины
  const empty = !c && !CON_WIN && CON.mode === "tabs";
  const shown = !!c || empty;
  split.classList.toggle("con", shown);
  // ширина колонки — по наличию консолей и режима вкладок, а не по активной вкладке: переход консоль ↔ «Текущие шаги»
  // и закрытие последней вкладки её не меняют
  split.classList.toggle("cons", CON.tabs.length > 0 || shown);
  split.classList.toggle("wide", shown && CON.wide);
  $("stepstab").setAttribute("aria-selected", String(!shown));
  // «Вкладки» — переключатель режима над полосой вкладок; полоса видна только когда показана консоль
  const modeBtn = $("ctabsmode");
  modeBtn.setAttribute("aria-selected", String(shown));
  modeBtn.disabled = !CON.tabs.length && !shown;
  $("ctabscount").textContent = CON.tabs.length ? String(CON.tabs.length) : "";
  $("ctabs").hidden = !c;
  if (c) {
    conLastKey = c.key;
    // новая или выбранная вкладка прокручивает полосу к себе; перерисовка каждый тик прокрутку пользователя не трогает
    const mark = c.key + "|" + CON.tabs.length;
    if (mark !== conScrollMark) {
      conScrollMark = mark;
      const el = $("ctabs").querySelector(".ctab.on");
      if (el && el.scrollIntoView) el.scrollIntoView({ block: "nearest", inline: "nearest" });
    }
  } else conScrollMark = null;
  $("stepsbody").hidden = shown;
  $("cbody").hidden = !c;
  const ce = $("cempty");
  ce.hidden = !empty;
  if (empty) setHTML(ce, `<span>${T("Открытых сессий нет", "No open sessions")}</span>`
    + (CON.wide ? `<button type="button" class="cbtn" data-cact="wide">${T("Вернуть доску", "Bring the board back")}</button>` : ""));
  for (const x of CON.tabs) {
    if (x.el) x.el.hidden = x !== c || x.kind === "chat";
    if (x.chat) x.chat.el.hidden = x !== c || x.kind !== "chat";
  }
  $("clog").classList.toggle("chat", !!c && c.kind === "chat");
  if (!c) conShownKey = null;
  if (!c) return CON_WIN ? conWinGone() : undefined;
  $("cbody").setAttribute("aria-labelledby", "ctab" + CON.tabs.indexOf(c));
  const { role, st, cls } = conInfo(c);
  const mode = conMode(c, cls);
  const t = c.task ? findTask(c.project, c.task) : null;
  const p = project(c.project);
  if (CON_WIN) document.title = `${conName(c)} · aiflow`;
  const name = c.task && !CON_WIN
    ? `<button type="button" class="ctask" data-cgoto="${esc(refOf(c.project, c.task))}" title="${T("Показать задачу на доске", "Show the task on the board")}">${esc(c.task)}</button>`
    : `<span class="ctask">${esc(conName(c))}</span>`;
  const scope = c.project === CON_HOME ? T("все проекты", "all projects") : !c.task && p ? pname(p) : "";
  let roleText = c.project === CON_HOME ? T("общий чат aiflow · все проекты", "the shared aiflow chat · all projects") : [role, scope].filter(Boolean).join(" · ");
  // у задачи ещё нет сессии: роль той, что начнётся первой
  if (mode === "none" && c.task) roleText = (role || (t && (t.state === "new" || t.state === "planning") ? SS_ROLE.planner() : SS_ROLE.worker())) + T(" · ещё не начат", " · not started yet");
  const live = c.state === "running" && c.conn === "open";
  const item = conItemOf(c);
  const acts = [];
  // у чата своя кнопка «Остановить ход» в поле ввода: «Прервать» в шапке — только у терминала
  if (mode === "live" && c.kind !== "chat") acts.push(`<button type="button" class="cbtn" data-cact="esc" title="${T("Прервать ход сессии (Esc в консоли)", "Interrupt the session's turn (Esc in the console)")}">${T("Прервать", "Interrupt")}</button>`);
  if (c.conn === "error") acts.push(`<button type="button" class="cbtn" data-cact="reconnect">${T("Переподключиться", "Reconnect")}</button>`);
  else if (c.state === "exited" && !c.busy) acts.push(`<button type="button" class="cbtn" data-cact="again" title="${T("Открыть эту сессию в терминале и продолжить", "Open this session in the terminal and continue")}">${T("Продолжить", "Continue")}</button>`);
  // внешний терминал у консоли задачи — в меню «⋯» строки («Во внешнем терминале»), как в макете; у чата проекта строки
  // нет, и кнопка остаётся в шапке (координатор aiflow открывается только в панели)
  if (!c.task && c.project !== CON_HOME && c.state !== "none") {
    const ext = T("Открыть во внешнем терминале", "Open in an external terminal");
    acts.push(`<button type="button" class="cic" data-cact="external" aria-label="${ext}" title="${T("Открыть во внешнем терминале (claude attach)", "Open in an external terminal (claude attach)")}">${conIcon(CON_EXT, 16)}</button>`);
  }
  if (CON_WIN) {
    acts.push(`<button type="button" class="cbtn" data-cact="dock" title="${T("Вернуть консоль во вкладку панели и закрыть это окно", "Put the console back into a panel tab and close this window")}"${S.conDocking ? " disabled" : ""}>${T("Вернуть в панель", "Back to the panel")}</button>`);
  } else {
    if (c.terminal && c.state === "running") {
      const off = T("Вынести в окно", "Open in a window");
      acts.push(`<button type="button" class="cic" data-cact="tearoff" aria-label="${off}" title="${T("Вынести консоль в отдельное окно", "Open the console in its own window")}">${conIcon(CON_OFF, 16)}</button>`);
    }
    const wl = CON.wide ? T("Вернуть доску", "Bring the board back") : T("Развернуть консоль на место доски", "Expand the console over the board");
    acts.push(`<button type="button" class="cic" data-cact="wide" aria-label="${wl}" title="${wl}" aria-pressed="${CON.wide}">${conIcon(CON.wide ? CON_NARROW : CON_WIDE, 16)}</button>`);
  }
  setHTML($("chead"), `<span class="cdot ${cls}"></span>${name}${conPicker(c, item, roleText)}`
    + `<span class="cstate ${cls}">${st}</span><span class="cacts">${acts.join("")}</span>`);
  const bar = $("cbar");
  bar.hidden = c.state !== "elsewhere" || c.conn === "error";
  setHTML(bar, bar.hidden ? "" : `<span class="txt">${T("Сессия открыта в другом окне. Здесь видно, что она делает; писать можно, только забрав её сюда.",
    "The session is open in another window. You can see here what it does; to write to it, take it over here.")}</span>`
    + `<button type="button" class="s" data-cact="again">${T("Забрать сюда", "Take it here")}</button>`);
  const note = $("cnote");
  const ntext = c.kind === "trust" && c.state === "running" ? T("Claude Code ещё не доверяет папке aiflow: ответьте на запрос в консоли ниже — координатор откроется сам",
      "Claude Code does not trust the aiflow folder yet: answer the prompt in the console below — the coordinator opens by itself")
    : c.state === "none" ?T("У задачи ещё нет сессии — вкладка сама оживёт, когда сессия начнётся.", "The task has no session yet — the tab comes alive by itself when the session starts.")
    : c.state === "exited" && !c.busy ? T("Сессия завершена: служба перезапускалась или процесс закончился. «Продолжить» откроет её снова.",
      "The session has ended: the service restarted or the process finished. “Continue” opens it again.")
    : !c.term && c.conn === "error" ? T("Нет связи с консолью службы.", "No connection to the service console.") : "";
  // задача ждёт другую: системная строка, как в макете
  const waits = t && p ? blockersOf(p, t).map(b => b.d) : [];
  if (c.kind === "chat") {
    // чат показывает примечание шага пилюлей в пустой ленте
    note.hidden = true;
    c.note = c.state === "none" ? (waits.length ? T("Не начнётся, пока не готова: ", "Does not start until this is ready: ") + waits.join(", ") : ntext) : "";
    chatPaint(c);
    return;
  }
  note.hidden = !ntext;
  if (c.state === "none" && waits.length) setHTML(note, `<span class="sys">◆ ${esc(T("Не начнётся, пока не готова: ", "Does not start until this is ready: ") + waits.join(", "))}</span>`);
  else note.textContent = ntext;
  if (c.term) {
    c.term.options.disableStdin = !live;  // в другом окне и после конца консоль только для чтения
    // вкладку только что показали в активном окне: размер программы — этого окна (перерисовка той же вкладки — нет)
    const shownNow = conShownKey !== c.key;
    conShownKey = c.key;
    requestAnimationFrame(() => { conFit(c); if (shownNow && document.hasFocus()) conClaim(c); });
  }
}
var conLastKey = null, conScrollMark = null;  // последняя показанная вкладка («Вкладки» возвращает к ней); что уже прокручено в видимость
// «Вкладки» в переключателе режима: последняя показанная консоль, иначе первая
export function conShowLast() {
  if (CON.active) return;
  const c = conTab(conLastKey) || CON.tabs[0];
  if (c) conShow(c.key);
  else if (CON.mode !== "tabs") { CON.mode = "tabs"; conSave(); conPaint(); }
}
var conShownKey;  //вкладка консоли, показанная в этом окне при прошлой отрисовке (var: conPaint может идти раньше этой строки)
// Окно активировали — получило фокус или стало видимым: показанная в нём консоль забирает размер программы
export function conActivate() {
  if (document.hidden) return;
  const c = conTab(CON.active);
  if (c && c.term) conClaim(c);
}
// Окно консоли с id, которого у службы нет (консоль закрыта, служба перезапускалась) или служба не ответила
function conWinGone() {
  $("stepsbody").hidden = true;
  $("cbody").hidden = false;
  $("cbar").hidden = true;
  document.title = "aiflow";
  const note = $("cnote");
  if (!CON.gone) {  // список консолей ещё не пришёл
    note.hidden = true;
    return setHTML($("chead"), `<span class="cdot"></span><span class="cstate">${T("подключение…", "connecting…")}</span>`);
  }
  const head = CON.gone === "offline" ? T("Служба не отвечает", "The service does not respond") : T("Консоль не найдена", "Console not found");
  setHTML($("chead"), `<span class="cdot"></span><span class="ctask">${head}</span>`
    + `<span class="cacts"><button type="button" class="cbtn" data-cact="panel">${T("Открыть панель", "Open the panel")}</button></span>`);
  note.hidden = false;
  note.textContent = CON.gone === "offline" ? T("Окно подключится к консоли, когда служба aiflow ответит.", "The window connects to the console when the aiflow service responds.")
    : T("Этой консоли больше нет: её закрыли или служба перезапускалась. Сессию можно открыть снова из панели.",
      "This console is gone: it was closed or the service restarted. The session can be opened again from the panel.");
}
// Окно консоли: вкладка — из записи /api/terminals с id окна. Список вкладок панели (aiflow.consoles) окно не читает.
let conWinStarting = false;
export async function conWinStart() {
  if (conWinStarting) return;
  conWinStarting = true;
  let list = null;
  try { list = (await api("GET", "/api/terminals")).data.terminals || []; } catch (e) { /* служба не отвечает: conTick повторит */ }
  conWinStarting = false;
  const info = list && list.find(x => x.id === CON_WIN);
  if (!info) { if (list) conOutDrop(CON_WIN); CON.gone = list ? "missing" : "offline"; return conPaint(); }
  CON.gone = null;
  const c = conAdd(info.project, info.task || null, info.kind);
  Object.assign(c, { terminal: info.id, sid: info.sid, kind: info.kind, state: info.state, exitCode: info.exitCode ?? null });
  conOutAdd(info.id);  // окно открыли и по адресу, не из панели: панель тоже не должна вернуть себе эту консоль
  CON.active = c.key;
  if (info.state === "running") conConnect(c);
  else conPaint();
}
// После каждой загрузки состояния: слова состояний (ждёт ответа) и вкладки без сессии, у задачи которых она появилась
export function conTick() {
  // окно консоли, у которого служба не ответила при открытии: состояние снова пришло — спросить консоли ещё раз
  if (CON_WIN && CON.gone === "offline") conWinStart();
  for (const c of CON.tabs) {
    if (c.busy) continue;
    // служба снова отвечает: консоль, связь с которой оборвалась, пока она перезапускалась, — жива ли она ещё
    if (c.recheck && c.terminal && c.state === "running") { c.recheck = false; conCheck(c); continue; }
    if (c.revive) { conRevive(c); continue; }
    if (!c.task) continue;
    const t = findTask(c.project, c.task);
    if (c.state === "none") {
      if (t && t.session && t.session.id) conOpen("open_session", c.project, c.task, null, true);
    } else conFollow(c, t);
  }
  conPaint();
}
// Консоль шла, а служба перезапустилась (обновление приложения) и её терминала больше нет: вкладка один раз открывает
// свою сессию снова, не меняя активную вкладку. Чат координатора и ревью opencode открываются всегда, консоль
// `claude --resume` (её открыли «Продолжить») — тоже; attach — только если сессия задачи ещё жива: кончившуюся сессию
// open_session открыл бы через claude --resume, такая вкладка остаётся «завершена» с «Продолжить».
function conRevive(c) {
  if (c.state !== "exited") { c.revive = false; return; }
  const t = c.task ? findTask(c.project, c.task) : null;
  if (c.task && !t) return;  // состояние ещё не пришло: следующий conTick
  // служба только что запустилась и ещё читает сессии: живые сессии пока выглядят кончившимися — ждать
  if (c.kind === "attach" && (project(c.project) || {}).sessions_loading) return;
  const item = c.kind === "attach" ? conItemOf(c) : null;
  const live = !!item && (item.state === "working" || item.state === "waiting" || item.state === "idle");
  c.revive = false;
  if (c.kind === "attach" && !live) { conLog("revive", c, { why: "skipped: session is not live", item: item ? item.state : null }); conSave(); return; }
  conLog("revive", c, { item: item ? item.state : null });
  conOpen(conAction(c), c.project, c.task, c.task ? c.sid : null, true);
}
// Вкладка задачи в терминале, чью сессию остановило пробуждение: в состоянии есть сессия с continues == её sid —
// вкладка сама переходит к продолжению. open_session идёт со старым sid: служба ответит moved (и покажется тост);
// Без продолжения (задача кончилась или ждёт) open_session не зовём — он запустил бы claude --resume: вкладка остаётся
// в терминале, «завершена» с «Продолжить». Консоль resume (её открыли «Продолжить») не трогаем. Раз на sid.
// Сессия ждёт хода (idle: ход кончился, она жива): вкладка attach остаётся, пока claude attach идёт, а когда он
// закончился сам (exited или elsewhere) — один раз открывает ту же сессию заново (open_session).
async function conFollow(c, t) {
  if (!t || !c.sid || c.kind === "reviewer") return;
  const items = ssItems(t);
  const me = items.find(x => x.kind === "claude" && x.sid === c.sid);
  const old = c.sid;
  // each reason is logged once per sid (skipLog), so the log shows why a tab did not switch without a line per tick
  const skip = (why) => { if (c.skipLog !== old + why) { c.skipLog = old + why; conLog("follow", c, { why: "skipped: " + why, item: me ? me.state : null }); } };
  if (c.followed === c.sid) {
    // the reattach of an idle session ended by itself again: settle as «завершена» + «Продолжить», not as «в другом окне»
    if (me && me.state === "idle" && c.kind === "attach" && !c.busy && c.state === "elsewhere") {
      c.state = "exited";
      conLog("follow", c, { why: "idle, reattach ended: exited", item: me.state });
      conSave();
      conPaint();
    }
    return skip("already followed");
  }
  if (!me) return skip("no session item");
  const idle = me.state === "idle";
  if (!idle && me.state !== "ended" && me.state !== "failed") return skip("session is running");
  if (idle) {
    if (c.kind !== "attach") return skip("not an attach tab");
    if (c.busy) return skip("busy");
    if (c.terminal && c.state === "running") return skip("attach still running");  // пользователь смотрит в сессию, которая ждёт хода
    if (c.state !== "exited" && c.state !== "elsewhere") return skip("terminal not ended");
  } else if (!items.some(x => x.kind === "claude" && x.continues === old)) {
    if (c.kind !== "attach") return skip("not an attach tab");
  } else {
    c.followed = old;
    conLog("follow", c, { why: "continuation", item: me.state });
    if (c.terminal) await conDetach(c);  // attach остановленной сессии больше ничего не покажет
    conOpen("open_session", c.project, c.task, old, true);
    return;
  }
  c.followed = old;
  if (idle) {
    conLog("follow", c, { why: "idle, attach ended: reattach", item: me.state });
    if (c.terminal) await conDetach(c);
    // пока закрывали терминал, вкладку открыли снова («Продолжить», другая сессия): новую консоль не трогаем
    if (c.sid !== old || c.terminal || c.busy || c.kind !== "attach") return;
    conOpen("open_session", c.project, c.task, old, true);
    return;
  }
  // сессия кончилась без продолжения: терминал остаётся с последним экраном, «завершена» и «Продолжить»
  conLog("follow", c, { why: "no continuation", item: me.state });
  if (c.state === "elsewhere") c.state = "exited";
  conSave();
  conPaint();
}
// Вкладки после открытия окна: сохранённые в localStorage и консоли службы, которых среди них нет
export async function conRestore() {
  let saved = {};
  try { saved = JSON.parse(localStorage.getItem(CON_KEY) || "{}") || {}; } catch (e) {}
  let list = [], listed = false;
  try { list = (await api("GET", "/api/terminals")).data.terminals || []; listed = true; } catch (e) { /* служба не отвечает: вкладки «завершена» */ }
  // консоли, вынесенные в окна: окно ответило — её вкладка (и другие консоли той же задачи) остаётся у окна; не ответило
  // (окно закрыто, упало) — консоль возвращается вкладкой, как раньше
  let held = new Set();
  if (listed) {
    held = await conHeld(conOut().filter(id => list.some(x => x.id === id)));
    conOutSet([...held]);
  }
  const heldKeys = new Set(list.filter(x => held.has(x.id)).map(x => conKey(x.project, x.task || null)));
  list = list.filter(x => !heldKeys.has(conKey(x.project, x.task || null)));
  const alive = (c) => c.terminal && list.some(x => x.id === c.terminal);
  for (const s of Array.isArray(saved.tabs) ? saved.tabs : []) {
    if (!s || !s.project || conTab(conKey(s.project, s.task)) || heldKeys.has(conKey(s.project, s.task || null))) continue;
    const c = conAdd(s.project, s.task || null, s.kind || (s.task ? "attach" : "coordinator"));
    c.sid = s.sid || null;
    c.terminal = s.terminal || null;
    c.state = s.kind === "none" && !c.terminal ? "none" : "exited";  // старое поле view: "text" не читается: вкладка в терминале «завершена»
    c.role = s.role || null;
    // чат терминала не держит: история и поток открываются снова по sid; без sid — ждёт сессию, как вкладка «none»
    if (s.kind === "chat") chatBindTab(c, c.sid);
    // консоль шла, а служба ответила без неё (перезапускалась): conTick откроет сессию снова
    c.revive = !!s.live && listed && !!c.terminal && !list.some(x => x.id === c.terminal);
    c.pinned = !!s.pinned;
  }
  CON.tabs.sort((a, b) => (b.pinned ? 1 : 0) - (a.pinned ? 1 : 0));  // закреплённые — в начале (сортировка устойчива)
  // список идёт от старых к новым, у одной вкладки их бывает несколько (старый чат координатора, продолжение сессии):
  // идущая консоль важнее завершённой, из равных — более новая
  for (const info of list) {
    const c = conAdd(info.project, info.task || null, info.kind);
    const bound = alive(c) && c.terminal !== info.id ? list.find(x => x.id === c.terminal) : null;
    if (bound && bound.state === "running" && info.state !== "running") continue;
    Object.assign(c, { terminal: info.id, sid: info.sid, kind: info.kind, state: info.state, exitCode: info.exitCode ?? null, revive: false });
  }
  for (const c of CON.tabs) conLog("restore", c, { alive: !!alive(c), revive: !!c.revive });
  for (const c of CON.tabs) if (alive(c)) conConnect(c);
  for (const c of CON.tabs) if (c.kind === "trust" && alive(c) && c.state === "running") conTrustWatch(c);  // шаг доверия после перезагрузки панели
  CON.active = conTab(saved.active) ? saved.active : null;
  // режим вкладок без вкладок («Открытых сессий нет») тоже запоминается
  CON.mode = CON.active || saved.mode === "tabs" ? "tabs" : "steps";
  CON.wide = !!saved.wide && CON.mode === "tabs";
  // окно консоли вернуло её, но ни одна панель не ответила, и панелью стало само окно: показать эту вкладку
  let docked = null;
  try { docked = sessionStorage.getItem(CON_DOCK_KEY); sessionStorage.removeItem(CON_DOCK_KEY); } catch (e) {}
  if (docked && conTab(docked)) return conShow(docked);
  conSave();
  conPaint();
}

// The top-level statements of this part of the old script, in their order.
export function initConsolePanel() {
  // Список сессий задачи в шапке консоли (дизайн v2.2.0): кнопка «▾» с открытой сессией и числом сессий, под ней — все
  // сессии по шагам. Выбор идёт через conItem, как щелчок по бруску. Сессия цели — «Круг N · решение».
  S.conPickOpen = false;  // var: conShow может идти раньше этой строки
  conShownKey = null;
  // колесо мыши над полосой вкладок крутит её вбок
  const strip = $("ctabs");
  if (strip) strip.addEventListener("wheel", e => {
    if (!e.deltaY || e.deltaX || strip.scrollWidth <= strip.clientWidth) return;
    strip.scrollLeft += e.deltaY;
    e.preventDefault();
  }, { passive: false });
  conMenuInit(strip);
}
