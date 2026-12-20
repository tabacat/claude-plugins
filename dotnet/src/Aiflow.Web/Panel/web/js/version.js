// Settings: the version row, plugins and update checks.
// Moved from the inline script of ui.html; main.js calls initVersion() in the old statement order.
import { S } from "./state.js";
import { $, LOC, SERVER, T, api, esc, postAction, showEnded } from "./core.js";
import { addFiles, addProject, afterTask, allowPaths, amendTask, cancelTask, forgetProject, openSessions } from "./dialogs.js";
import { act, toggleProject, toggleUsage } from "./actions.js";
import { openUsage, renderUsagePage, setUsagePeriod, upage } from "./usage.js";
import { setSel } from "./columns.js";
import { goalLogDrop, goalMore, goalOpen, goalRoundsAdd, roundOpen, setGoalLog } from "./goals.js";
import { amLog, amRerun, ciClose, ciIcon, ciOpen, ciRerun } from "./ci.js";
import { setSteps, stepsDrop } from "./bricks.js";
import { gotoTask, openOutside, render, setMenu } from "./render.js";
import { openTaskForm } from "./settings.js";
import { openProjSettings } from "./psettings.js";
import { auditView, loadAudit, loadNodes, nodeAction } from "./server.js";
import { conItem } from "./console-panel.js";
import { loadStamped } from "./boot.js";

// Версия плагина и обновление: только локальная панель (can_update).
// Кнопка проверки доступна всегда; под ней кнопка установки и ссылка на релиз, только когда проверка нашла новую версию.
var autoChecked, verCan, verHint;
var verLatest, verLatestUrl, verBusy;  // var: applyLang вызывает paintVer раньше этой строки
var verUpdating, verCheckedAt, plugOc;
// время «получены в», «проверено в»: часы и минуты по местному времени
export function hhmm(at) { const d = new Date(at); return isNaN(d) ? "" : d.toLocaleTimeString(LOC(), { hour: "2-digit", minute: "2-digit" }); }
// Пока версии нет: лоадер и неактивная кнопка, а не пустая строка под заголовком
function versionLoading() {
  const t = $("vertext"), b = $("verbtn");
  if (t.dataset.loaded) return;  // уже показана: повторная загрузка настроек её не стирает
  t.innerHTML = ciIcon("run") + `<span class="ld">${T("Загрузка…", "Loading…")}</span>`;
  b.hidden = SERVER; b.disabled = true;
}
function versionFailed() {
  const t = $("vertext");
  if (t.dataset.loaded) return;
  t.innerHTML = `<span class="ld">${T("не удалось узнать", "unknown")}</span>`;
  $("verbtn").hidden = true;
}
function showVersion(v) {
  if (!v) return versionFailed();
  const t = $("vertext"), b = $("verbtn"), h = $("verhint");
  const first = !t.dataset.loaded;
  t.innerHTML = v.release_url ? `<a href="${esc(v.release_url)}" target="_blank" rel="noopener">${esc(v.build)}</a>` : esc(v.build);
  t.dataset.loaded = "1";
  verCan = !SERVER && !!v.can_update;
  if (first) {  // повторная загрузка настроек не стирает результат проверки и подсказку
    b.disabled = verBusy;
    b.title = "";
    verHint = !SERVER && !v.can_update && v.reason ? { k: "off", s: v.reason } : null;
  }
  // кнопки плагинов: установленные харнессы, у которых есть плагин; только локальная панель
  plugList = SERVER ? [] : (v.harnesses || []).filter(x => x.installed && x.plugin);
  plugOc = !SERVER;
  paintVer();
  maybeAutoCheck();
}
// Обновление плагина харнесса: своя строка, кнопка и состояние для каждого, отдельно от обновления приложения.
// Плагин opencode обновить из панели нечем (у opencode нет харнесса и версии плагина): строка есть, кнопка неактивна.
var plugList, plugState;  // var: applyLang вызывает paintVer → paintPlugins раньше этой строки
function plugRow(title, state, cls, btnAttrs, btn) {
  return `<div class="st-plug"><span class="st-ptext"><span class="st-ptitle">${esc(T("Плагин для ", "Plugin for ") + title)}</span>`
    + `<span class="st-pstate ${cls}">${esc(state)}</span></span><button type="button" ${btnAttrs}>${esc(btn)}</button></div>`;
}
function paintPlugins() {
  const box = $("plugrows");
  if (!box || !plugList) return;  // до инициализации переменных: рисовать нечего
  const rows = plugList.map(x => {
    const s = plugState[x.name] || {};
    const busy = s.k === "busy";
    const [state, cls] = busy ? [T("обновляю…", "updating…"), ""]
      : s.k === "done" ? [T("обновлён", "updated") + (s.s ? "\n" + s.s : ""), "st-ok"]
      : s.k === "err" ? [s.s, "st-err"] : [T("установлен", "installed"), ""];
    return plugRow(x.title, state, cls, `data-plugin="${esc(x.name)}"${busy ? " disabled" : ""}`,
      busy ? T("Обновляю…", "Updating…") : T("Обновить плагин", "Update plugin"));
  });
  if (plugOc) rows.push(plugRow("opencode", T("обновление из панели недоступно", "updating from the panel is unavailable"), "", "disabled",
    T("Обновить плагин", "Update plugin")));
  box.innerHTML = rows.join("");
  box.hidden = !rows.length;
}
async function runPluginUpdate(name) {
  if ((plugState[name] || {}).k === "busy") return;
  plugState[name] = { k: "busy" }; paintPlugins();
  try {
    const d = await postAction({ action: "update_plugin", harness: name });
    plugState[name] = { k: "done", s: d.output || "" };
  } catch (e) {
    plugState[name] = e.silent ? {} : { k: "err", s: e.message };
  }
  paintPlugins();
}
// Сама проверка обновления: один раз за загрузку страницы, когда открыта вкладка настроек и известно can_update
export function maybeAutoCheck() {
  if (SERVER || autoChecked || !verCan || verBusy || S.tab !== "settings") return;
  autoChecked = true;
  runVerCheck(true);
}
// Подсказка под версией хранится как состояние и рисуется заново при смене языка
function paintVerHint() {
  if (verBusy && !verUpdating) return;  // идёт проверка: лоадер не трогаем
  const h = $("verhint"), s = verHint;
  h.className = s && s.k === "err" && !verUpdating ? "st-hint st-err" : "st-hint";
  const checked = () => !verCheckedAt ? "" : T(`Проверено в ${hhmm(verCheckedAt)}. Задачи в работе не прервутся: служба дождётся конца хода сессий.`,
    `Checked at ${hhmm(verCheckedAt)}. Running tasks are not interrupted: the service waits for the sessions' turns to end.`);
  h.textContent = verUpdating ? T("Служба перезапустится сама; панель переподключится.", "The service restarts by itself; the panel reconnects.")
    : !s ? (verLatest ? checked() : "")
    : s.k === "off" ? T("Проверка обновления недоступна: ", "Update check unavailable: ") + s.s
    : s.k === "latest" ? checked()
    : s.k === "done" ? T(`Обновлено до ${s.v}. Плагины обновляются отдельно — ниже.`, `Updated to ${s.v}. Plugins are updated separately — below.`) + (s.s ? "\n" + s.s : "")
    : s.s;
}
// Подписи кнопок, состояние версии и ссылка: при смене языка, после загрузки версии и после проверки
export function paintVer() {
  const b = $("verbtn");
  b.textContent = T("Проверить обновление", "Check for updates");
  // кнопка проверки — пока новой версии нет; нашлась — вместо неё кнопка установки и ссылка
  if ($("vertext").dataset.loaded) b.hidden = SERVER || !verCan || !!verLatest;
  $("verupdrow").hidden = !verLatest;
  $("verupd").textContent = verUpdating ? T("Обновляю…", "Updating…") : T("Обновить до ", "Update to ") + verLatest;
  const a = $("verlink");
  a.hidden = !verLatestUrl;
  if (verLatestUrl) a.href = verLatestUrl;
  a.textContent = T("Что нового в ", "What's new in ") + verLatest;
  $("verstate").textContent = verUpdating ? " · " + T("обновляю…", "updating…")
    : verLatest ? " · " + T(`есть ${verLatest}`, `${verLatest} available`)
    : verHint && (verHint.k === "latest" || verHint.k === "done") ? " · " + T("актуальная", "up to date") : "";
  paintVerHint();
  paintPlugins();
}
function setVerBusy(on) {
  verBusy = on;
  $("verbtn").disabled = $("verupd").disabled = on;
}
async function runVerCheck(auto) {
  const h = $("verhint");
  setVerBusy(true); h.className = "st-hint";
  try {
    if (auto) { h.className = "st-hint hint busy"; h.innerHTML = ciIcon("run") + `<span class="ld">${T("Проверяю обновления…", "Checking for updates…")}</span>`; }
    else h.textContent = T("Проверяю…", "Checking…");
    const d = await postAction({ action: "check_update" });
    verCheckedAt = Date.now();
    verHint = d.update ? null : { k: "latest" };  // новая версия видна в кнопке установки и ссылке
    verLatest = d.update ? d.latest || "" : "";
    verLatestUrl = d.update ? d.latest_url || "" : "";
  } catch (e) {
    verHint = e.silent ? null : { k: "err", s: e.message };
  }
  finally { setVerBusy(false); paintVer(); }
}
async function runVerUpdate() {
  const to = verLatest;
  setVerBusy(true); verUpdating = true; paintVer();
  try {
    const d = await postAction({ action: "update_app" });
    verHint = { k: "done", s: d.output || "", v: to };
    verLatest = verLatestUrl = "";
  } catch (e) {
    verHint = e.silent ? null : { k: "err", s: e.message };
  }
  finally { verUpdating = false; setVerBusy(false); paintVer(); }
}

let versionSeq = 0, verLoading = false, verTried = false;
// Версия во вкладке: при показе вкладки и когда пришёл список проектов, а не только по toggle (он срабатывает до /api/state)
export function ensureVersion(retry) {
  if (verLoading || S.verOk || (!retry && verTried)) return;
  loadVersionRow();
}
async function loadVersionRow() {
  verLoading = true; verTried = true;
  versionLoading();
  try {
    if (await loadVersion()) { S.verOk = true; return; }
    // запрос версии не удался: берём её из настроек первого проекта
    const p = S.last && S.last.projects.find(x => !x.error);
    S.verNoProj = !p;
    if (p) {
      try {
        const d = (await api("GET", `/api/settings?project=${encodeURIComponent(p.key)}`)).data;
        if (d.version) { showVersion(d.version); S.verOk = true; return; }
      } catch (e) { /* ниже — «не удалось узнать» */ }
    }
    versionFailed();
  } finally { verLoading = false; }
}
// Версия — отдельным запросом: ответ настроек ждёт список моделей (opencode models), версия не должна
async function loadVersion() {
  const seq = ++versionSeq;
  try {
    const v = (await api("GET", "/api/version")).data.version;
    if (seq === versionSeq) showVersion(v);
    return true;
  } catch (e) { return false; }
}

// The top-level statements of this part of the old script, in their order.
export function initVersion() {
  document.addEventListener("click", (e) => {
    const sb = e.target.closest("[data-steps]");
    if (sb) return setSteps(S.openSteps === sb.dataset.steps ? null : sb.dataset.steps);
    if (S.openSteps) {  // окно «Все шаги»: ✕ и выбор сессии закрывают его, щелчок мимо (и по меткам CI) — закрывает и делает своё
      const inPop = e.target.closest(".steppop");
      if (inPop && !e.target.closest("[data-sstep], [data-steps-close]")) return;
      const ref = S.openSteps;
      stepsDrop();
      if (inPop && e.target.closest("[data-steps-close]")) return document.querySelector(`[data-steps="${CSS.escape(ref)}"]`)?.focus();
    }
    const gl = e.target.closest("[data-glog]");
    if (gl) return setGoalLog(S.openGoalLog === gl.dataset.glog ? null : gl.dataset.glog);
    if (S.openGoalLog) {  // «Журнал кругов»: ✕ и «решение» закрывают его, щелчок мимо — закрывает и делает своё
      const inPop = e.target.closest(".gpop");
      if (inPop && !e.target.closest("[data-act], [data-glog-close]")) return;
      const ref = S.openGoalLog;
      goalLogDrop();
      if (inPop && e.target.closest("[data-glog-close]")) return document.querySelector(`[data-glog="${CSS.escape(ref)}"]`)?.focus();
    }
    const gtg = e.target.closest("[data-gtoggle]");
    if (gtg) { goalOpen.set(gtg.dataset.gtoggle, gtg.getAttribute("aria-expanded") !== "true"); return S.last && render(S.last); }
    const grd = e.target.closest("[data-ground]");
    if (grd) { roundOpen.set(grd.dataset.ground, grd.getAttribute("aria-expanded") !== "true"); return S.last && render(S.last); }
    const gm = e.target.closest("[data-goal-more]");
    if (gm) return gm.disabled ? undefined : goalMore(gm.dataset.project, gm.dataset.goalMore);
    const gr = e.target.closest("[data-goal-rounds]");
    if (gr) return gr.disabled ? undefined : goalRoundsAdd(gr.dataset.project, gr.dataset.goalRounds, Number(gr.dataset.n));
    const cr = e.target.closest("[data-ci-rerun]");
    if (cr) return ciRerun(cr.dataset.ciRerun);
    const ar = e.target.closest("[data-am-rerun]");
    if (ar) return ar.disabled ? undefined : amRerun(ar.dataset.amRerun, Number(ar.dataset.amIndex));
    const al = e.target.closest("[data-am-log]");
    if (al) return amLog(al.dataset.amLog, Number(al.dataset.amIndex));
    const cc = e.target.closest("[data-ci]");
    if (cc) {  // щелчок закрепляет окно, второй — закрывает
      const ref = cc.dataset.ci;
      if (S.ciRef === ref && S.ciPinned) ciClose(); else ciOpen(ref, true, cc);
      return;
    }
    if (S.ciRef && !e.target.closest("#cipop")) ciClose();
    const mb = e.target.closest("[data-menu]");
    if (mb) return setMenu(S.openMenu === mb.dataset.menu ? null : mb.dataset.menu);
    if (S.openMenu) {  // клик по пункту выполняет его, клик мимо — просто закрывает меню
      const inMenu = e.target.closest(".task-menu");
      if (inMenu && e.target.closest(".menu-item:disabled")) return;
      // окно пункта вернёт фокус на кнопку «⋯»: сам пункт исчезнет при перерисовке
      if (inMenu) S.focusBack = `[data-menu="${CSS.escape(S.openMenu)}"]`;
      S.openMenu = null; if (S.last) render(S.last);
      if (!inMenu) return;
    }
    const hb = e.target.closest("[data-hl]");
    if (hb) {
      const ref = hb.dataset.hl;
      S.hl = S.hl === ref ? null : ref;
      if (S.last) render(S.last);
      if (S.hl && S.hl !== hb.closest("[data-row]")?.dataset.row) document.querySelector(`[data-row="${CSS.escape(S.hl)}"]`)?.scrollIntoView({ block: "center", behavior: "smooth" });
      return;
    }
    const gt = e.target.closest("[data-goto]");
    if (gt) return gotoTask(gt.dataset.goto);
    if (e.target.closest("#offretry")) return loadStamped();
    const out = !SERVER && e.target.closest('a[target="_blank"]');
    if (out && /^https?:\/\//.test(out.href) && e.button === 0 && !(e.ctrlKey || e.shiftKey || e.metaKey || e.altKey)) {
      e.preventDefault();
      return openOutside(out.href);
    }
    const tp = e.target.closest("[data-toggle-project]");
    if (tp) { toggleProject(tp.dataset.toggleProject); return S.last && render(S.last); }
    const tu = e.target.closest("[data-toggle-usage]");
    if (tu) { toggleUsage(tu.dataset.toggleUsage); return S.last && render(S.last); }
    if (e.target.closest("[data-usage-open]")) return openUsage();
    if (e.target.closest("[data-usage-all], [data-stats-all]")) return setSel("");
    const up = e.target.closest("[data-uperiod]");
    if (up) return setUsagePeriod(up.dataset.uperiod);
    const uo = e.target.closest("[data-uopen]");
    if (uo) {
      const k = uo.dataset.uopen, row = uo.closest("tr");
      upage.open.set(k, row.getAttribute("aria-expanded") !== "true");
      return renderUsagePage();
    }
    const tg = e.target.closest("[data-toggle-ended]");
    if (tg) {
      const k = tg.dataset.toggleEnded;
      showEnded.has(k) ? showEnded.delete(k) : showEnded.add(k);
      return S.last && render(S.last);
    }
    const fg = e.target.closest("[data-forget]");
    if (fg) return forgetProject(fg.dataset.forget);
    if (e.target.closest("#addproj, [data-addproj]")) return addProject();
    const cn = e.target.closest("[data-cancel]");
    if (cn) return cancelTask(cn.dataset.project, cn.dataset.cancel);
    const aft = e.target.closest("[data-after]");
    if (aft) return afterTask(aft.dataset.project, aft.dataset.after);
    const vs = e.target.closest("[data-sessions]");
    if (vs) return openSessions(vs.dataset.project, vs.dataset.sessions);
    const ss = e.target.closest("[data-sstep]");
    if (ss) return conItem(ss.dataset.project, ss.dataset.id, ss.dataset.sstep);
    const ext = e.target.closest("[data-ext]");  // «Во внешнем терминале»: external — Windows Terminal, не консоль панели
    if (ext) return act("open_session", ext.dataset.project, ext.dataset.id, undefined, undefined, ext.dataset.ext, true);
    // брусок без кнопок внутри: щелчок по нему — его сессия (кнопки и ссылки внутри делают своё)
    const bo = !e.target.closest("button, a") && e.target.closest("[data-bopen]");
    if (bo) return conItem(bo.dataset.project, bo.dataset.id, bo.dataset.bopen);
    const fls = e.target.closest("[data-files]");
    if (fls) return addFiles(fls.dataset.project, fls.dataset.files);
    const amd = e.target.closest("[data-amend]");
    if (amd) return amendTask(amd.dataset.project, amd.dataset.amend);
    const alw = e.target.closest("[data-allow]");
    if (alw) return allowPaths(alw.dataset.project, alw.dataset.allow);
    const ps = e.target.closest("[data-psettings]");
    if (ps) return openProjSettings(ps.dataset.psettings);
    const nt = e.target.closest("[data-newtask]");
    if (nt) return openTaskForm(nt.dataset.newtask);
    const na = e.target.closest("[data-node-act]");
    if (na) return nodeAction(na.dataset.nodeAct, na.dataset.node);
    const rt = e.target.closest("[data-retry]");
    if (rt) return rt.dataset.retry === "nodes" ? loadNodes() : loadAudit(!auditView.rows.length);
    const b = e.target.closest("[data-act]");
    if (b) act(b.dataset.act, b.dataset.project, b.dataset.id, undefined, undefined, b.dataset.sid);
  });
  autoChecked = false; verCan = false; verHint = null;
  verLatest = ""; verLatestUrl = ""; verBusy = false;
  verUpdating = false; verCheckedAt = null; plugOc = false;
  plugList = []; plugState = {};
  $("plugrows").addEventListener("click", e => {
    const b = e.target.closest("[data-plugin]");
    if (b) runPluginUpdate(b.dataset.plugin);
  });
  $("verbtn").addEventListener("click", () => runVerCheck(false));
  $("verupd").addEventListener("click", () => runVerUpdate());
  paintVer();
}
