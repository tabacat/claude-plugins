// The width of the right column, notification links and polling.
// Moved from the inline script of ui.html; main.js calls initBoot() in the old statement order.
import { S } from "./state.js";
import { $, CON_WIN, SERVER, T, TOKEN, toast } from "./core.js";
import { findTask } from "./dialogs.js";
import { act } from "./actions.js";
import { railPaint, railSet } from "./columns.js";
import { gotoTask } from "./render.js";
import { showTab } from "./tabs.js";
import { load } from "./load.js";
import { toolsWizard } from "./tools.js";
import { CON, conAction, conClose, conConnect, conDock, conFit, conOpen, conOpenHome, conSave, conSend, conShow, conTab, conTearOff } from "./console.js";
import { conActivate, conItem, conPaint, conRestore, conShowLast, conWinStart } from "./console-panel.js";

// Ширина правой колонки: своя без консолей (--steps-w) и пока открыта хоть одна консоль (--con-w), хранится в localStorage.
// Выбор — по классу cons, не по активной вкладке: переход консоль ↔ «Текущие шаги» ширину не меняет.
// Колонка не уже SIDE_MIN и оставляет доске не меньше SIDE_BOARD (в выезжающей панели — 100vw по CSS).
const SIDE_KEY = "aiflow.sideW", SIDE_MIN = 300, SIDE_BOARD = 360;
let sideW;
const sideMax = () => Math.max(SIDE_MIN, window.innerWidth - (window.innerWidth >= 1440 ? 312 + SIDE_BOARD : 0));
const sideClamp = (w) => Math.min(sideMax(), Math.max(SIDE_MIN, w));
// сохранённая ширина ограничивается по текущему окну при каждом применении: окно могло стать уже
function sideApply() {
  for (const k of ["steps", "con"]) {
    if (Number.isFinite(sideW[k])) document.documentElement.style.setProperty(`--${k}-w`, `${Math.round(sideClamp(sideW[k]))}px`);
    else document.documentElement.style.removeProperty(`--${k}-w`);
  }
}

// Кнопки системного уведомления ведут сюда: #open=<задача> открывает её сессию, #approve и #retry одобряют
// план и повторяют задачу. Одобрение и повтор — только с токеном панели в адресе (k): иначе любая страница
// могла бы выполнить их, открыв такой адрес.
// Ссылка #open= на задачу без сессии: одна ожидающая, в странице (не на диске); проверяется при каждом обновлении
let pendingOpen = null;
export function checkPendingOpen() {
  if (!pendingOpen) return;
  const { proj, id, since } = pendingOpen;
  const t = findTask(proj, id);
  if (t && t.session && t.session.id) { pendingOpen = null; return act("open_session", proj, id); }
  const ended = !t || ["merged", "cancelled", "done", "answered"].includes(t.state);
  if (ended || Date.now() - since > 15 * 60 * 1000) {
    pendingOpen = null;
    toast(T(`Сессия задачи ${id} так и не запустилась — ссылка больше не ждёт`, `The session of task ${id} never started — the link no longer waits`));
  }
}
function openFromLink() {
  const h = new URLSearchParams(location.hash.slice(1));
  const proj = h.get("project") || "";
  const open = h.get("open"), approve = h.get("approve"), retry = h.get("retry");
  const redAct = h.get("fixbase") ? "fix_base" : h.get("acceptred") ? "accept_red" : "";  // ответ на вопрос о красной ветке
  if (!open && !approve && !retry && !redAct) return;
  history.replaceState(null, "", location.pathname);
  showTab("tasks");  // кнопка уведомления — про задачу: её доска на вкладке задач
  if (open && SERVER) return;  // сервер сессий не открывает
  if (open) {
    const t = findTask(proj, open);
    if (t && !(t.session && t.session.id)) {  // задачу только что поставили: сессия запустится на проходе очереди
      pendingOpen = { proj, id: open, since: Date.now() };
      return toast(T("Сессия задачи ещё не запущена — откроется, как только запустится", "The task session has not started yet — it opens as soon as it starts"));
    }
    pendingOpen = null;
    return act("open_session", proj, open);
  }
  if (h.get("k") !== TOKEN) return toast(T("Кнопка уведомления устарела — действие не выполнено, сделайте его здесь",
    "The notification button is out of date — nothing was done; do it here"));
  if (redAct) return act(redAct, proj);
  act(approve ? "approve" : "retry", proj, approve || retry, undefined, true);
}
export const loadStamped = () => { S.lastLoad = Date.now(); return load(); };

// The top-level statements of this part of the old script, in their order.
export function initBoot() {
  sideW = (() => { try { const v = JSON.parse(localStorage.getItem(SIDE_KEY) || "{}"); return v && typeof v === "object" ? v : {}; } catch (e) { return {}; } })();
  sideApply();
  railPaint();
  window.addEventListener("resize", sideApply);
  (() => {
    const grip = $("stepsgrip");
    const kind = () => $("split").classList.contains("cons") ? "con" : "steps";
    grip.addEventListener("pointerdown", (e) => {
      if (e.button !== 0) return;
      e.preventDefault();
      grip.setPointerCapture(e.pointerId);
      grip.classList.add("drag");
      document.body.classList.add("sdrag");
      const k = kind(), right = $("steps").getBoundingClientRect().right;
      const move = (ev) => { sideW[k] = sideClamp(right - ev.clientX); sideApply(); };
      const up = () => {
        grip.removeEventListener("pointermove", move);
        grip.classList.remove("drag");
        document.body.classList.remove("sdrag");
        try { localStorage.setItem(SIDE_KEY, JSON.stringify(sideW)); } catch (x) {}
      };
      grip.addEventListener("pointermove", move);
      grip.addEventListener("lostpointercapture", up, { once: true });
    });
    grip.addEventListener("dblclick", () => {
      delete sideW[kind()];
      sideApply();
      try { localStorage.setItem(SIDE_KEY, JSON.stringify(sideW)); } catch (x) {}
    });
  })();
  if (!SERVER) {
    new ResizeObserver(() => conFit(conTab(CON.active))).observe($("clog"));
    window.addEventListener("focus", conActivate);
    document.addEventListener("visibilitychange", conActivate);
    if (CON_WIN) conWinStart();
    else conRestore();
  }
  document.addEventListener("keydown", e => { if (e.key === "Escape" && S.conPickOpen) { S.conPickOpen = false; conPaint(); } });
  document.addEventListener("click", e => {
    // открытый список сессий закрывает любой щелчок мимо него
    if (S.conPickOpen && !e.target.closest(".cpick, .cpickbtn")) { S.conPickOpen = false; conPaint(); }
    if (e.target.closest("#stepstab")) return (CON.active || CON.mode === "tabs") && conShow(null);
    if (e.target.closest("#ctabsmode")) return conShowLast();
    if (e.target.closest("#coordbtn")) { railSet(false); return conOpenHome(); }
    // свёрнутая колонка: доска снова на месте
    if (e.target.closest("#stepsrail")) { CON.wide = false; conSave(); railSet(true); return conPaint(); }
    const pk = e.target.closest("[data-cpick]");
    if (pk) {
      const pc = conTab(CON.active);
      S.conPickOpen = false;
      conPaint();
      return pc && pc.task && conItem(pc.project, pc.task, pk.dataset.cpick);
    }
    if (e.target.closest("#railexp")) return railSet(false);
    if (e.target.closest("#railsteps")) { railSet(false); return (CON.active || CON.mode === "tabs") && conShow(null); }
    const rc = e.target.closest("[data-railcon]");
    if (rc) { railSet(false); return conShow(rc.dataset.railcon); }
    const ct = e.target.closest("[data-ctab]");
    if (ct) return conShow(ct.dataset.ctab);
    const cc = e.target.closest("[data-cclose]");
    if (cc) return conClose(cc.dataset.cclose);
    const cg = e.target.closest("[data-cgoto]");
    if (cg) { CON.wide = false; conSave(); conPaint(); return gotoTask(cg.dataset.cgoto); }
    const ca = e.target.closest("[data-cact]");
    if (ca && ca.dataset.cact === "panel") return location.assign("/");
    if (ca && ca.dataset.cact === "wide") { CON.wide = !CON.wide; conSave(); return conPaint(); }  // и в «Открытых сессий нет»
    const c = ca && conTab(CON.active);
    if (!c) return;
    const a = ca.dataset.cact;
    if (a === "esc") { conSend(c, new Uint8Array([27])); c.term?.focus(); }
    else if (a === "reconnect") conConnect(c);
    else if (a === "again") conOpen(conAction(c), c.project, c.task, c.sid);  // завершённая сессия — та же, открывается в терминале заново
    else if (a === "external") act(conAction(c), c.project, c.task || undefined, undefined, undefined, c.sid || undefined, true);
    else if (a === "pick") { S.conPickOpen = !S.conPickOpen; conPaint(); }
    else if (a === "wide") { CON.wide = !CON.wide; conSave(); conPaint(); }
    else if (a === "tearoff") conTearOff(c);
    else if (a === "dock") conDock();
  });
  loadStamped().then(openFromLink, openFromLink);  // первая загрузка тоже с отметкой: отсчёт до повтора идёт от неё
  // первый запуск локальной панели: мастер инструментов, пока служба отвечает setup_done false (окно консоли его не показывает)
  if (!SERVER && !CON_WIN) toolsWizard();
  window.addEventListener("hashchange", openFromLink);
  setInterval(() => { if (!document.hidden || Date.now() - S.lastLoad >= 15000) loadStamped(); }, 5000);
  // Панель отставала от системного уведомления до 5 секунд: о событии она узнавала только своим опросом. Служба
  // отвечает на /api/wait, как только очередь изменилась, — обновляемся сразу. Опрос выше остаётся запасным.
  if (!SERVER) (async () => {
    let gen = null;
    for (;;) {
      try {
        const r = await fetch(gen === null ? "/api/wait" : "/api/wait?gen=" + gen, { cache: "no-store" });
        if (!r.ok) throw new Error(r.status);
        const g = (await r.json()).gen;
        if (gen !== null && g !== gen) loadStamped();
        gen = g;
      } catch (e) {  // служба перезапущена или недоступна: баннер офлайна покажет обычный опрос
        gen = null;
        await new Promise(res => setTimeout(res, 5000));
      }
    }
  })();
  showTab(S.tab);
  document.addEventListener("visibilitychange", () => { if (!document.hidden) loadStamped(); });
  window.addEventListener("focus", () => { if (Date.now() - S.lastLoad > 1000) loadStamped(); });
}
