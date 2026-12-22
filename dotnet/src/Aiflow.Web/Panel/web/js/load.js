// The offline banner and loading the state.
// Moved from the inline script of ui.html; it only declares (no init: it had no top-level statements).
import { S } from "./state.js";
import { $, SERVER, T, api, applyLang, esc, toast } from "./core.js";
import { isEnded } from "./columns.js";
import { render, selecting } from "./render.js";
import { ensureVersion, hhmm } from "./version.js";
import { loadSettings, psFoldersState, psTitle } from "./psettings.js";
import { syncPulse } from "./server.js";
import { checkPendingOpen } from "./boot.js";

// Нет связи: баннер над доской, данные остаются последними полученными и приглушены
let lastOk = 0, offTimer = null;
// строка состояния в шапке без связи: «служба не отвечает · данные на 02:23» (дизайн v2.2.0)
export function offSub() {
  return (SERVER ? T("сервер не отвечает", "the server does not respond") : T("служба не отвечает", "the service does not respond"))
    + (lastOk ? T(` · данные на ${hhmm(lastOk)}`, ` · data as of ${hhmm(lastOk)}`) : "");
}
// net — связи нет совсем (ответа нет); иначе служба ответила ошибкой, и баннер говорит её словами
function showOffline(text, net) {
  document.body.classList.add("is-off");
  $("sub").classList.add("off");
  $("sub").textContent = offSub();
  $("offline").dataset.text = text;
  $("offline").dataset.net = net ? "1" : "";
  $("offline").hidden = false;
  tickOffline();
  if (!offTimer) offTimer = setInterval(tickOffline, 1000);
}
// Ошибка и время данных — в role="alert" и меняются, только когда меняется текст; отсчёт — рядом, вне живой
// области: иначе экранный диктор читал бы баннер заново каждую секунду.
function tickOffline() {
  const box = $("offline"), net = box.dataset.net === "1", tm = lastOk ? hhmm(lastOk) : "";
  const left = Math.max(0, Math.ceil((S.lastLoad + (document.hidden ? 15000 : 5000) - Date.now()) / 1000));
  const head = net ? `<b>${T(SERVER ? "Сервер aiflow не отвечает." : "Служба не отвечает.", SERVER ? "The aiflow server does not respond." : "The service does not respond.")}</b>` : esc(box.dataset.text);
  const html = head + (tm ? " " + esc(net ? T(`Ниже — данные на ${tm};`, `Below is the data as of ${tm};`) : T(`Показаны данные на ${tm}.`, `Showing the data as of ${tm}.`)) : "");
  if ($("offtext")._h !== html) { $("offtext")._h = html; $("offtext").innerHTML = html; }
  $("offcount").textContent = net && tm ? T(`следующая попытка через ${left} с.`, `next try in ${left} s.`) : T(`Следующая попытка через ${left} с.`, `Next try in ${left} s.`);
  const note = net && !SERVER ? esc(T("Консоли сессий только показывают последний вывод. Проверить: ", "Session consoles only show the last output. Check: ")) + "<code>aiflow status</code>" : "";
  if ($("offnote")._h !== note) { $("offnote")._h = note; $("offnote").innerHTML = note; }
}
// последняя активная задача смержена — уведомление: доска опустела не просто так (дизайн v2.2.0, «проекты без задач»)
function lastMerged(prev, next) {
  if (!prev) return "";
  const live = new Set();
  for (const p of prev.projects) for (const t of p.tasks || []) if (!isEnded(t)) live.add(p.key + "|" + t.id);
  if (!live.size) return "";
  let merged = "";
  for (const p of next.projects) for (const t of p.tasks || []) {
    if (!isEnded(t)) return "";
    if (t.state === "merged" && live.has(p.key + "|" + t.id)) merged = t.id;
  }
  return merged;
}
function hideOffline() {
  lastOk = Date.now();
  if (offTimer) { clearInterval(offTimer); offTimer = null; }
  document.body.classList.remove("is-off");
  $("sub").classList.remove("off");
  $("offline").hidden = true;
}

// Запросы состояния идут внахлёст (опрос, /api/wait, фокус окна, действия). Ответ, который пришёл после ответа на более
// новый запрос, устарел: он не рисуется и баннер не трогает
let asked = 0, answered = 0;
export async function load() {
  const n = ++asked;
  const late = () => n < answered || (answered = n, false);
  try {
    const s = (await api("GET", "/api/state")).data;
    if (late()) return;
    hideOffline();
    if (s.lang && s.lang !== S.LANG) {  // язык сменили: в этой панели, в другой вкладке или командой
      applyLang(s.lang);
      S.verOk = false;
      if (S.tab === "settings") ensureVersion(true);
      if (S.psKey) { psTitle(); loadSettings(true); }  // тексты окна настроек — на новом языке, правки остаются
    }
    if (selecting()) { S.pendingState = s; return; }
    S.pendingState = null;  // отложенное на время выделения состояние старше этого
    const merged = lastMerged(S.last, s);
    render(s);
    psFoldersState();  // окно настроек открыто: статусы папок в карточках — по новому состоянию
    if (merged) toast(T(`Задача ${merged} смержена`, `Task ${merged} is merged`));
    syncPulse();
    checkPendingOpen();
    // сессии подтягиваются в фоне: пока их нет, спросить ещё раз через секунду
    if ((s.projects || []).some(p => p.sessions_loading)) setTimeout(load, 1000);
  } catch (e) {
    if (e.silent || late()) return;
    // ответ с ошибкой (на сервере — например, 403: пользователь не в разрешённой группе) — его текст
    showOffline(e.status ? e.message : "", !e.status);
    if (!S.last) bootFailed();
  }
}
// Первая загрузка не удалась: заглушка вместо доски говорит, что служба не отвечает (её заменит первый render)
function bootFailed() {
  const ttl = SERVER ? T("Сервер aiflow не отвечает", "The aiflow server does not answer") : T("Служба aiflow не отвечает", "The aiflow service does not answer");
  for (const el of document.querySelectorAll(".boot")) el.classList.add("off");
  for (const el of document.querySelectorAll("[data-boot-ttl]")) el.textContent = ttl;
  for (const el of document.querySelectorAll("[data-boot-tx]")) el.textContent = T("Повторяем попытку каждые несколько секунд.", "Trying again every few seconds.");
}
