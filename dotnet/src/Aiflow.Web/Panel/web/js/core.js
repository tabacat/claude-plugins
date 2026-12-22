// Page mode, language, the API client, small helpers and the toast.
// Moved from the inline script of ui.html; main.js calls initCore() in the old statement order.
import { S } from "./state.js";
import { staleToken } from "./dialogs.js";
import { render } from "./render.js";
import { paintVer } from "./version.js";
import { paintTools } from "./tools.js";

export let TOKEN;
// Одна страница на два режима: local — панель службы на этом компьютере; server — панель aiflow-server с проектами
// всех нод. На сервере нет терминала, транскриптов и статистики этого компьютера: такие возможности скрыты.
export let SERVER;
// Консоль, вынесенная в отдельное окно (/terminal/<id>, только локальная панель): страница показывает только её
export let CON_WIN;
export const T = (ru, en) => S.LANG === "en" ? en : ru;
export const LOC = () => T("ru-RU", "en-GB");
export const pl = (n, one, many) => n === 1 ? one : many;  // английское число: 1 task, 2 tasks
// русское число: 1 сессия, 2 сессии, 5 сессий, 11 сессий, 21 сессия
export const plRu = (n, one, few, many) => {
  const a = n % 10, b = n % 100;
  return a === 1 && b !== 11 ? one : a >= 2 && a <= 4 && (b < 12 || b > 14) ? few : many;
};
const STATIONS_RU = ["В очереди", "План", "Обсуждение", "Реализация", "Ждёт ревью", "Ревью", "Мерж", "Готово"];
export const STATIONS_EN = ["Queued", "Plan", "Discussion", "Coding", "Awaiting review", "Review", "Merge", "Done"];
export const $ = (id) => document.getElementById(id);

// Окно оболочки aiflow (Electron): мост window.aiflowDesktop есть только там. Шапка становится заголовком окна, кнопки
// окна берут цвета темы (--surface — фон, --ink — значки) и меняются вместе с темой системы. В браузере и PWA — как было.
export let DESKTOP;

// Неизменная разметка: русский текст — в самом элементе, английский — в data-en (data-en-title, data-en-placeholder).
export function applyLang(value) {
  S.LANG = value === "ru" ? "ru" : "en";
  document.documentElement.lang = S.LANG;
  S.STATIONS = T(STATIONS_RU, STATIONS_EN);
  for (const el of document.querySelectorAll("[data-en]")) {
    if (!el.hasAttribute("data-ru")) el.setAttribute("data-ru", el.innerHTML);
    el.innerHTML = T(el.getAttribute("data-ru"), el.getAttribute("data-en"));
  }
  for (const attr of ["title", "placeholder", "aria-label"]) for (const el of document.querySelectorAll(`[data-en-${attr}]`)) {
    if (!el.hasAttribute("data-ru-" + attr)) el.setAttribute("data-ru-" + attr, el.getAttribute(attr) || "");
    el.setAttribute(attr, T(el.getAttribute("data-ru-" + attr), el.getAttribute("data-en-" + attr)));
  }
  $("langsel").value = S.LANG;
  paintVer();  // кнопка установки не в data-en: её подпись содержит номер новой версии
  paintTools();  // строки инструментов рисуются из кода: их подписи — тоже
  // страница «служба не запущена» из кэша приложения берёт язык отсюда
  try { localStorage.setItem("aiflow.lang", S.LANG); } catch (e) {}
}

// Ошибка запроса к панели: текст — message сервера ({"error","message"}) или error службы.
// silent — о ней уже позаботились (страница перезагружается), сообщать не нужно. data — тело отказа (например, fields).
class ApiError extends Error {
  constructor(message, status, silent, data) { super(message); this.status = status || 0; this.silent = !!silent; this.data = data || null; }
}

// Все запросы панели — через этот помощник: токен, разбор ошибок, 401 на сервере (вход истёк — перезагрузка),
// 403 у службы, и на чтение тоже (страница со старым токеном — staleToken).
export async function api(method, path, body) {
  const opts = { method, cache: "no-store", headers: { "X-Aiflow-Token": TOKEN } };
  if (method !== "GET") { opts.headers["Content-Type"] = "application/json"; opts.body = JSON.stringify(body || {}); }
  const r = await fetch(path, opts);
  if (r.status === 401 && SERVER) { location.reload(); throw new ApiError(T("Нужен вход", "Sign-in needed"), 401, true); }
  if (r.status === 403 && !SERVER) { staleToken(); throw new ApiError("forbidden", 403, true); }
  let data = null;
  try { data = await r.json(); } catch (e) { /* не JSON */ }
  if (!r.ok) throw new ApiError((data && (data.message || data.error)) || r.statusText || String(r.status), r.status, false, data);
  return { status: r.status, data: data || {} };
}

// Действие панели. Сервер отвечает 202: команда ушла в очередь ноды. Тогда ждём её итога и возвращаем результат —
// тот же, что дала бы служба на ноде. bk — кнопки, которые неактивны, пока команда не дойдёт до конца.
export const inflight = new Set();
export async function postAction(body, bk) {
  const { status, data } = await api("POST", "/api/action", body);
  if (status !== 202 || !data.queued) return data;
  if (bk) { inflight.add(bk); if (S.last) render(S.last); }
  try { return await waitCommand(data.command); }
  finally { if (bk) { inflight.delete(bk); if (S.last) render(S.last); } }
}

async function waitCommand(cid) {
  toast(T("Команда в очереди", "Command queued"));
  let delivered = false;
  for (;;) {
    await new Promise(res => setTimeout(res, 2000));
    let c;
    try { c = (await api("GET", "/api/commands/" + encodeURIComponent(cid))).data; }
    catch (e) { if (e.status || e.silent) throw e; continue; }  // сеть моргнула — спросить ещё раз
    if (c.status === "delivered" && !delivered) { delivered = true; toast(T("Команда доставлена", "Command delivered")); }
    // result — {ok, data, error}: data — ответ службы на ноде (при отказе — его тело, например fields)
    const res = c.result || {};
    if (c.status === "failed" || c.status === "done" && res.ok === false)
      throw new ApiError((res.data && res.data.message) || res.error || T("команда не выполнена", "the command failed"), 0, false, res.data);
    if (c.status === "done") return res.data || {};
    if (c.status === "expired") throw new ApiError(T("нода не забрала команду", "the node did not pick up the command"));
  }
}

// Имя проекта для списков: на сервере проекты разных нод могут называться одинаково
const PR_STATES = {open: ["", "открыт", "open"], draft: ["pr-draft", "черновик", "draft"],
  merged: ["pr-merged", "смержен", "merged"], closed: ["pr-closed", "закрыт", "closed"]};
export const FOLDER = `<svg viewBox="0 0 16 16" aria-hidden="true"><path d="M1.5 4.2v8.3a1 1 0 0 0 1 1h11a1 1 0 0 0 1-1V6.2a1 1 0 0 0-1-1H7.8L6.3 3.2H2.5a1 1 0 0 0-1 1z" fill="none" stroke="currentColor" stroke-width="1.4" stroke-linejoin="round"/></svg>`;
export function folderBtn(k) {
  const tip = T("Открыть папку проекта", "Open the project folder");
  return `<button type="button" class="icon-btn" data-act="open_folder" data-project="${k}" title="${tip}" aria-label="${tip}">${FOLDER}</button>`;
}
// ссылка на PR — метка цвета состояния PR: открыт — зелёная, черновик — серая, смержен — фиолетовая, закрыт — красная
export function prButton(t) {
  const s = PR_STATES[t.pr_state];  // состояние не известно — зелёная, как была
  return `<a class="chip pr${s && s[0] ? " " + s[0] : ""}" href="${esc(t.pr_url)}" target="_blank" rel="noopener noreferrer"${s ? ` title="${T(s[1], s[2])}"` : ""}>PR #${esc(t.pr)}</a>`;
}
export const GEAR = `<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M12.22 2h-.44a2 2 0 0 0-2 2v.18a2 2 0 0 1-1 1.73l-.43.25a2 2 0 0 1-2 0l-.15-.08a2 2 0 0 0-2.73.73l-.22.38a2 2 0 0 0 .73 2.73l.15.1a2 2 0 0 1 1 1.72v.51a2 2 0 0 1-1 1.74l-.15.09a2 2 0 0 0-.73 2.73l.22.38a2 2 0 0 0 2.73.73l.15-.08a2 2 0 0 1 2 0l.43.25a2 2 0 0 1 1 1.73V20a2 2 0 0 0 2 2h.44a2 2 0 0 0 2-2v-.18a2 2 0 0 1 1-1.73l.43-.25a2 2 0 0 1 2 0l.15.08a2 2 0 0 0 2.73-.73l.22-.39a2 2 0 0 0-.73-2.73l-.15-.08a2 2 0 0 1-1-1.74v-.5a2 2 0 0 1 1-1.74l.15-.09a2 2 0 0 0 .73-2.73l-.22-.38a2 2 0 0 0-2.73-.73l-.15.08a2 2 0 0 1-2 0l-.43-.25a2 2 0 0 1-1-1.73V4a2 2 0 0 0-2-2z" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linejoin="round"/><circle cx="12" cy="12" r="3" fill="none" stroke="currentColor" stroke-width="1.8"/></svg>`;
export const CHEV = `<svg viewBox="0 0 12 12" aria-hidden="true"><path d="M4 2l4 4-4 4" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round" stroke-linejoin="round"/></svg>`;
export const WARN = `<svg viewBox="0 0 16 16" aria-hidden="true"><path d="M8 1.8l6.6 11.7H1.4z" fill="none" stroke="currentColor" stroke-width="1.4" stroke-linejoin="round"/><path d="M8 6.2v3.6M8 11.6v.1" stroke="currentColor" stroke-width="1.6" stroke-linecap="round"/></svg>`;
export const CLOSE = `<svg viewBox="0 0 16 16" aria-hidden="true"><path d="M3.5 3.5l9 9M12.5 3.5l-9 9" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round"/></svg>`;
export function pname(p) { return SERVER && p.node ? `${p.node.name || p.node.id} / ${p.name}` : p.name; }

export const esc =(s) => String(s ?? "").replace(/[&<>"']/g, c => ({"&":"&amp;","<":"&lt;",">":"&gt;",'"':"&quot;","'":"&#39;"}[c]));
// число из состояния, статистики или сессии: у значения другого типа — 0. Всё, что не число, идёт в разметку через esc
export const finite = (v) => Number.isFinite(v) ? v : 0;
export const showEnded = new Set();  // проекты, у которых список завершённых развёрнут

// undo — {label, run}: кнопка в сообщении (оно тогда держится дольше, чтобы успеть нажать); err — красное сообщение
export function toast(text, undo, err) {
  const t = $("toast"), s = document.createElement("span");
  s.textContent = text;
  t.replaceChildren(s);
  t.classList.toggle("err", !!err);
  t.classList.add("on");
  if (undo) {
    const b = document.createElement("button"); b.type = "button"; b.textContent = undo.label;
    b.addEventListener("click", () => { t.classList.remove("on"); undo.run(); });
    t.append(b);
  }
  clearTimeout(toast.h); toast.h = setTimeout(() => t.classList.remove("on"), undo ? 15000 : err ? 6000 : 2600);
}
export const toastErr = (text) => toast(text, null, true);

// The top-level statements of this part of the old script, in their order.
export function initCore() {
  TOKEN = document.querySelector('meta[name="aiflow-token"]').content;
  SERVER = document.querySelector('meta[name="aiflow-mode"]').content === "server";
  CON_WIN = SERVER ? "" : (document.querySelector('meta[name="aiflow-terminal"]') || {}).content || "";
  if (CON_WIN) document.documentElement.classList.add("conwin");
  // Язык интерфейса: служба подставляет его в страницу, а /api/state сообщает, если он сменился.
  S.LANG = document.querySelector('meta[name="aiflow-lang"]').content === "ru" ? "ru" : "en";
  S.STATIONS = STATIONS_RU;
  DESKTOP = !SERVER && !!window.aiflowDesktop;
  if (DESKTOP) {
    document.documentElement.classList.add("desktop");
    const titleBar = () => {
      const css = getComputedStyle(document.documentElement);
      const color = css.getPropertyValue("--surface").trim().toUpperCase();
      const symbolColor = css.getPropertyValue("--ink").trim().toUpperCase();
      try { window.aiflowDesktop.setTitleBar({ color, symbolColor }); } catch (e) {}
    };
    titleBar();
    matchMedia("(prefers-color-scheme: dark)").addEventListener("change", titleBar);
  }
  applyLang(S.LANG);
  if (SERVER) {
    // локальное прячется атрибутом hidden, а не удаляется: код, который их читает (applyLang → langsel), не ломается
    // координатор aiflow — сессия этой машины, в хабе его нет
    // настройки: на сервере только версия, без кнопок и канала обновлений; язык, инструменты, умолчания проектов, нода, консоль сессий и лимиты — этого компьютера
    for (const el of [$("st-gen"), $("stnav-gen"), $("st-tools"), $("stnav-tools"), $("st-def"), $("stnav-def"), $("st-node"), $("stnav-node"), $("st-con"), $("stnav-con"), $("st-lim"), $("stnav-lim")]) el.hidden = true;
    for (const el of [$("langrow"), $("chanrow"), $("noderow"), $("foot"), $("coordbtn"), document.querySelector('.tabs [data-tab="stats"]')]) el.hidden = true;
    for (const el of [$("logout"), document.querySelector('.tabs [data-tab="nodes"]'), document.querySelector('.tabs [data-tab="audit"]')]) el.hidden = false;
  }
}
