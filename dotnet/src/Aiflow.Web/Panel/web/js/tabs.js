// Tabs.
// Moved from the inline script of ui.html; main.js calls initTabs() in the old statement order.
import { S } from "./state.js";
import { $, SERVER, T } from "./core.js";
import { loadUsage } from "./usage.js";
import { measureSteps } from "./columns.js";
import { ensureVersion, maybeAutoCheck } from "./version.js";
import { loadMachine } from "./settings.js";
import { loadAudit, loadNodes } from "./server.js";
import { daily, fillProjects, loadDaily } from "./stats.js";

// ---------- вкладки ----------
// вкладки, которые видны в этом режиме: статистика — у службы, ноды и журнал — у сервера
let TABS;

export function showTab(name, focus) {
  if (!TABS.includes(name)) return;
  S.tab = name;
  for (const b of document.querySelectorAll(".tabs [data-tab]")) {
    const on = b.dataset.tab === name;
    b.setAttribute("aria-selected", on ? "true" : "false");
    b.tabIndex = on ? 0 : -1;
    if (on && focus) b.focus();
  }
  for (const el of document.querySelectorAll(".tabpanel")) el.hidden = el.dataset.panel !== name;
  try { localStorage.setItem("aiflow.tab", name); } catch (e) {}
  if (location.hash.slice(1) !== name) history.replaceState(null, "", "#" + name);
  measureSteps();
  if (name === "stats") loadDaily();
  if (name === "usage" && !SERVER) loadUsage();
  if (name === "nodes") loadNodes();
  if (name === "audit") loadAudit(true);
  if (name === "settings") { ensureVersion(true); maybeAutoCheck(); loadMachine(); }
}

// после каждой отрисовки: счётчик «ждут вас» на вкладке задач и пустые вкладки
export function renderTabs() {
  const waiting = (S.last ? S.last.projects : []).reduce((sum, p) => sum + (p.tasks || []).filter(t => t.needs).length, 0);
  $("tabwait").hidden = !waiting;
  $("tabwait").textContent = waiting;
  $("tabwait").title = T(`Ждут вас: ${waiting}`, `Waiting for you: ${waiting}`);
  $("usage-empty").hidden = !SERVER || !$("usage").hidden;  // у службы своё окно «Расход» со своими пустыми состояниями
  $("upage").hidden = SERVER;
  // окно «Расход» живёт вместе с доской: раз в минуту, пока открыто, и сразу после смены проекта слева
  if (S.tab === "usage" && !SERVER && document.visibilityState === "visible") loadUsage();
  const keys = (S.last ? S.last.projects : []).map(p => p.key).join(",");
  if (keys !== daily.keys) { daily.keys = keys; fillProjects(); }
  if (S.tab === "stats") loadDaily();  // раз в минуту: графики живут вместе с доской
}

// The top-level statements of this part of the old script, in their order.
export function initTabs() {
  TABS = [...document.querySelectorAll(".tabs [data-tab]")].filter(b => !b.hidden).map(b => b.dataset.tab);
  S.tab = (() => {
    const h = location.hash.slice(1);
    if (TABS.includes(h)) return h;
    try { const s = localStorage.getItem("aiflow.tab"); if (TABS.includes(s)) return s; } catch (e) {}
    return "tasks";
  })();

  document.querySelector(".tabs").addEventListener("click", e => {
    const b = e.target.closest("[data-tab]");
    if (b) showTab(b.dataset.tab);
  });
  document.querySelector(".tabs").addEventListener("keydown", e => {
    const i = TABS.indexOf(S.tab);
    const to = e.key === "ArrowRight" ? TABS[(i + 1) % TABS.length] : e.key === "ArrowLeft" ? TABS[(i + TABS.length - 1) % TABS.length]
      : e.key === "Home" ? TABS[0] : e.key === "End" ? TABS[TABS.length - 1] : null;
    if (to) { e.preventDefault(); showTab(to, true); }
  });
  window.addEventListener("hashchange", () => showTab(location.hash.slice(1)));
}
