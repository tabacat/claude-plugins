// Server: nodes, the action log; the pulse, the badge and the install prompt.
// Moved from the inline script of ui.html; main.js calls initServer() in the old statement order.
import { S } from "./state.js";
import { $, DESKTOP, SERVER, T, api, esc, postAction, toast } from "./core.js";
import { dialog } from "./dialogs.js";
import { fullTime } from "./actions.js";
import { setHTML } from "./render.js";
import { failToast } from "./settings.js";
import { load } from "./load.js";

// ---------- сервер: ноды ----------
const nodesView = { list: null, error: "", renaming: null };
const NODE_STATUS = { pending: ["ждёт одобрения", "pending"], approved: ["одобрена", "approved"], revoked: ["отозвана", "revoked"] };
function errBlock(message, what) {
  return `<p class="err">${esc(message)}</p><button type="button" data-retry="${what}">${T("Повторить", "Retry")}</button>`;
}

export async function loadNodes() {
  if (!nodesView.list) setHTML($("nodesbody"), `<p class="muted">${T("Загрузка…", "Loading…")}</p>`);
  try {
    const d = (await api("GET", "/api/nodes")).data;
    nodesView.list = Array.isArray(d) ? d : d.nodes || [];
    nodesView.error = "";
  } catch (e) {
    if (e.silent) return;
    nodesView.error = e.message;
  }
  renderNodesTab();
}

function renderNodesTab() {
  const v = nodesView, box = $("nodesbody");
  if (v.error) return setHTML(box, errBlock(v.error, "nodes"));
  if (!v.list) return;
  if (!v.list.length) return setHTML(box, `<p class="muted">${T("Нод пока нет", "No nodes yet")}</p>`);
  const head = [T("Имя", "Name"), T("Отпечаток ключа", "Key fingerprint"), T("Статус", "Status"), T("В сети", "Online"),
    T("Версия плагина", "Plugin version"), T("Создана, одобрена", "Created, approved"), ""];
  const rows = v.list.map(n => {
    const id = esc(n.id), editing = v.renaming === n.id;
    const name = editing
      ? `<input id="nrename" maxlength="64" value="${esc(n.name || "")}" aria-label="${T("Имя ноды", "Node name")}"> `
        + `<button type="button" class="primary" data-node-act="save" data-node="${id}">${T("Сохранить", "Save")}</button> `
        + `<button type="button" data-node-act="norename" data-node="${id}">${T("Отмена", "Cancel")}</button>`
      : esc(n.name || n.id);
    const status = NODE_STATUS[n.status] ? T(...NODE_STATUS[n.status]) : String(n.status || "");
    const seen = n.online ? T("в сети", "online") : n.last_seen ? T("был в сети ", "last seen ") + fullTime(n.last_seen) : "—";
    const made = [n.created_at ? fullTime(n.created_at) : "",
      n.approved_at ? T("одобрена ", "approved ") + fullTime(n.approved_at) + (n.approved_by ? T(", ", " by ") + n.approved_by : "") : ""]
      .filter(Boolean).map(esc).join("<br>");
    const acts = [];
    if (n.status === "pending") acts.push(`<button type="button" class="primary" data-node-act="approve" data-node="${id}">${T("Одобрить", "Approve")}</button>`);
    if (n.status === "approved") acts.push(`<button type="button" class="danger" data-node-act="revoke" data-node="${id}">${T("Отозвать", "Revoke")}</button>`);
    if (!editing) acts.push(`<button type="button" data-node-act="rename" data-node="${id}">${T("Переименовать", "Rename")}</button>`);
    return `<tr><td>${name}</td><td class="mono">${esc(n.fingerprint || "")}</td><td>${esc(status)}</td>`
      + `<td><span class="ndot${n.online ? " on" : ""}"></span> ${esc(seen)}</td><td>${esc(n.plugin_version || "—")}</td>`
      + `<td>${made || "—"}</td><td class="acts">${acts.join("")}</td></tr>`;
  });
  setHTML(box, `<div class="wrap"><table><thead><tr>${head.map(h => `<th>${esc(h)}</th>`).join("")}</tr></thead><tbody>${rows.join("")}</tbody></table></div>`);
}

export async function nodeAction(what, id) {
  const n = (nodesView.list || []).find(x => x.id === id);
  if (what === "rename") {
    nodesView.renaming = id;
    renderNodesTab();
    const input = $("nrename");
    if (input) { input.focus(); input.select(); }
    return;
  }
  if (what === "norename") { nodesView.renaming = null; return renderNodesTab(); }
  let body = {};
  if (what === "save") {
    const name = $("nrename").value.trim();
    if (name.length < 1 || name.length > 64) return toast(T("Имя ноды — от 1 до 64 символов", "A node name is 1 to 64 characters"));
    body = { name };
    what = "rename";
  }
  if (what === "revoke" && !await dialog({
    title: T(`Отозвать ноду ${n ? n.name || n.id : id}?`, `Revoke node ${n ? n.name || n.id : id}?`),
    ok: T("Отозвать", "Revoke"), cancel: T("Не отзывать", "Keep it"), danger: true,
    body: `<p>${T("Нода больше не сможет присылать состояние и получать действия.", "The node can no longer send its state or receive actions.")}</p>`,
  })) return;
  try {
    await api("POST", `/api/nodes/${encodeURIComponent(id)}/${what}`, body);
  } catch (e) { return failToast(e); }
  nodesView.renaming = null;
  toast(T({ approve: "Нода одобрена", revoke: "Нода отозвана", rename: "Нода переименована" },
    { approve: "Node approved", revoke: "Node revoked", rename: "Node renamed" })[what]);
  loadNodes();
  setTimeout(load, 300);
}

// ---------- сервер: журнал действий ----------
export const auditView = { rows: [], next: null, error: "", loaded: false, busy: false };
export async function loadAudit(reset) {
  if (auditView.busy) return;
  auditView.busy = true;
  if (!auditView.loaded) setHTML($("auditbody"), `<p class="muted">${T("Загрузка…", "Loading…")}</p>`);
  try {
    const more = !reset && auditView.next != null;
    const d = (await api("GET", "/api/audit?limit=50" + (more ? "&before=" + encodeURIComponent(auditView.next) : ""))).data;
    auditView.rows = more ? auditView.rows.concat(d.rows || []) : d.rows || [];
    auditView.next = d.next ?? null;
    auditView.error = "";
    auditView.loaded = true;
  } catch (e) {
    if (e.silent) return;
    auditView.error = e.message;
  } finally { auditView.busy = false; }
  renderAudit();
}

function renderAudit() {
  const v = auditView, box = $("auditbody");
  $("auditmore").hidden = v.next == null || !!v.error;
  if (!v.rows.length) return setHTML(box, v.error ? errBlock(v.error, "audit") : `<p class="muted">${T("Записей нет", "No entries")}</p>`);
  const detail = d => d == null ? "" : typeof d === "string" ? d : JSON.stringify(d);
  const head = [T("Когда", "When"), T("Кто", "Who"), "IP", T("Действие", "Action"), T("Подробности", "Details")];
  const rows = v.rows.map(r => `<tr><td>${esc(fullTime(r.at) || r.at)}</td><td>${esc(r.actor)}</td><td class="mono">${esc(r.ip)}</td>`
    + `<td>${esc(r.action)}</td><td class="mono">${esc(detail(r.details))}</td></tr>`);
  setHTML(box, `<div class="wrap"><table><thead><tr>${head.map(h => `<th>${esc(h)}</th>`).join("")}</tr></thead><tbody>${rows.join("")}</tbody></table></div>`
    + (v.error ? errBlock(v.error, "audit") : ""));
}

// Перерисовка доски создаёт точки заново, и анимация начиналась бы с нуля каждые 5 с.
// Привязываем все кольца к началу таймлайна документа: фаза непрерывна при любой перерисовке.
export function syncPulse() {
  if (!document.getAnimations) return;
  for (const a of document.getAnimations()) if (a.animationName === "aiflow-pulse") a.startTime = 0;
}

// Установленное приложение: число задач, которые ждут человека, — на значке в панели задач.
let badge = -1;
// Окно aiflow на рабочем столе: значок navigator.setAppBadge там чёрный, поэтому рисуем свой — оранжевый круг с числом.
function badgeImage(n) {
  const c = document.createElement("canvas");
  c.width = c.height = 32;
  const g = c.getContext("2d");
  g.fillStyle = "rgb(217, 89, 38)";
  g.beginPath();
  g.arc(16, 16, 15, 0, Math.PI * 2);
  g.fill();
  const text = n > 9 ? "9+" : String(n);
  g.fillStyle = "#fff";
  g.font = `bold ${text.length > 1 ? 16 : 22}px "Segoe UI", sans-serif`;
  g.textAlign = "center";
  g.textBaseline = "middle";
  g.fillText(text, 16, 17);
  return c.toDataURL("image/png");
}
export function setBadge(n) {
  const desktop = window.aiflowDesktop;
  if (n === badge || !(desktop?.setBadge || navigator.setAppBadge)) return;
  badge = n;
  if (desktop?.setBadge) {
    desktop.setBadge(n, n ? badgeImage(n) : "", n ? T(`aiflow: ждут вас — ${n}`, `aiflow: waiting for you: ${n}`) : "");
    return;
  }
  (n ? navigator.setAppBadge(n) : navigator.clearAppBadge()).catch(() => {});
}
let installPrompt = null;

// The top-level statements of this part of the old script, in their order.
export function initServer() {
  $("nodesbody").addEventListener("keydown", e => {
    if (e.target.id !== "nrename") return;
    if (e.key === "Enter") { e.preventDefault(); nodeAction("save", nodesView.renaming); }
    if (e.key === "Escape") { e.preventDefault(); nodeAction("norename", nodesView.renaming); }
  });
  $("auditmore").addEventListener("click", () => loadAudit(false));

  $("logout").addEventListener("click", async () => {
    try { await api("POST", "/api/logout"); } catch (e) { return failToast(e); }
    location.reload();
  });

  // Язык интерфейса — один на всю службу: панель, уведомления и события очереди всех проектов.
  $("langsel").addEventListener("change", async () => {
    const sel = $("langsel");
    try {
      const d = await postAction({ action: "set_lang", value: sel.value });
      if (d.lang !== sel.value) {  // служба запущена с AIFLOW_LANG: он важнее настройки
        sel.value = S.LANG;
        return toast(T("Язык задан переменной AIFLOW_LANG службы", "The language is set by the service's AIFLOW_LANG variable"));
      }
      await load();
      toast(T("Язык интерфейса: русский", "Interface language: English"));
    } catch (err) { sel.value = S.LANG; failToast(err); }
  });

  // Установка: браузер сам сообщает, что страницу можно поставить приложением, — тогда показываем кнопку.
  // На сервере service worker не нужен: страницу «служба не запущена» показывать некому.
  if (!SERVER && "serviceWorker" in navigator) {
    navigator.serviceWorker.register("/sw.js").then(() => { document.documentElement.dataset.sw = "ok"; },
      (e) => { document.documentElement.dataset.sw = "error: " + e.message; });
  }
  window.addEventListener("beforeinstallprompt", (e) => {
    e.preventDefault();
    if (DESKTOP) return;  // в окне оболочки ставить нечего: «Установить приложение» остаётся скрытой
    installPrompt = e;
    $("install").hidden = false;
  });
  window.addEventListener("appinstalled", () => { $("install").hidden = true; toast(T("aiflow установлен: ищите его в меню «Пуск»", "aiflow is installed: find it in the Start menu")); });
  $("install").addEventListener("click", async () => {
    if (!installPrompt) return;
    installPrompt.prompt();
    await installPrompt.userChoice;
    installPrompt = null;
    $("install").hidden = true;
  });
}
