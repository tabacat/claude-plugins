// Windows: confirm and input dialogs, the session transcript, amend, files, cancel, add and remove project.
// Moved from the inline script of ui.html; main.js calls initDialogs() in the old statement order.
import { S } from "./state.js";
import { $, CLOSE, DESKTOP, T, TOKEN, api, esc, pl, plRu, postAction, toast, toastErr } from "./core.js";
import { act, newestCreatedFirst, time } from "./actions.js";
import { isEnded, setSel } from "./columns.js";
import { depTask } from "./deps.js";
import { hhmm } from "./version.js";
import { load } from "./load.js";

// ---------- окна ----------
// Фокус не уходит из окна по Tab; после закрытия возвращается туда, откуда окно открыли.
const FOCUSABLE = 'a[href], button:not([disabled]), input:not([disabled]), select:not([disabled]), textarea:not([disabled])';
export function trapTab(e, box) {
  if (e.key !== "Tab") return;
  const list = [...box.querySelectorAll(FOCUSABLE)].filter(el => el.offsetParent !== null);
  if (!list.length) return;
  const first = list[0], end = list[list.length - 1];
  if (!box.contains(document.activeElement)) { e.preventDefault(); first.focus(); }
  else if (e.shiftKey && document.activeElement === first) { e.preventDefault(); end.focus(); }
  else if (!e.shiftKey && document.activeElement === end) { e.preventDefault(); first.focus(); }
}
function restoreFocus(el) {
  // пункт меню исчезает при перерисовке, и фокус уходит на body: тогда — на запомненную кнопку «⋯»
  const to = el && el.isConnected && el !== document.body ? el : S.focusBack && document.querySelector(S.focusBack);
  S.focusBack = null;
  if (to) to.focus();
}
// Окно вместо prompt/confirm. o: title, body (разметка), ok, danger, cancel; read(form) — значение или {error}.
// Возвращает значение, true (окно без полей) или null (отмена: Esc, «Отмена», щелчок мимо окна).
let dialogs = 0;
export function dialog(o) {
  return new Promise(resolve => {
    const opener = document.activeElement, hid = "dlg" + (++dialogs);
    const scrim = document.createElement("div");
    scrim.className = "scrim" + (o.cls ? " " + o.cls + "-scrim" : "");
    scrim.innerHTML = `<form class="dialog${o.cls ? " " + o.cls + "-dlg" : ""}" role="dialog" aria-modal="true" aria-labelledby="${hid}" novalidate autocomplete="off">
      <div class="dh"><h2 id="${hid}">${esc(o.title)}</h2><button type="button" class="icon-btn" data-dlg-close aria-label="${T("Закрыть", "Close")}">${CLOSE}</button></div>
      ${o.body || ""}<div class="err" role="alert" hidden></div>
      <div class="df"><button type="button" data-dlg-close>${esc(o.cancel || T("Отмена", "Cancel"))}</button><button type="submit" class="${o.danger ? "danger" : "primary"}"${o.okDisabled ? " disabled" : ""}>${esc(o.ok)}</button></div></form>`;
    document.body.append(scrim);
    const form = scrim.firstElementChild, err = form.querySelector(".err");
    const keys = (e) => {
      if (e.key === "Escape") { e.preventDefault(); e.stopPropagation(); return done(null); }
      if (e.key === "Enter" && (e.ctrlKey || e.metaKey) && e.target.tagName === "TEXTAREA") { e.preventDefault(); return form.requestSubmit(); }
      trapTab(e, form);
    };
    const done = (v) => {
      scrim.remove();
      document.removeEventListener("keydown", keys, true);
      restoreFocus(opener);
      resolve(v);
    };
    document.addEventListener("keydown", keys, true);
    scrim.addEventListener("mousedown", e => { if (e.target === scrim) done(null); });
    form.addEventListener("click", e => { if (e.target.closest("[data-dlg-close]")) done(null); });
    // read может быть асинхронным (запрос к службе): пока он идёт, кнопка заблокирована
    form.addEventListener("submit", async e => {
      e.preventDefault();
      const sub = form.querySelector('button[type="submit"]');
      if (sub.disabled) return;
      sub.disabled = true;
      let v;
      try { v = o.read ? await o.read(form) : true; }
      finally { sub.disabled = false; }
      if (!scrim.isConnected) return;
      if (v && v.error) { err.textContent = v.error; err.hidden = false; return; }
      done(v);
    });
    if (o.setup) o.setup(form);
    ((o.focus && form.querySelector(o.focus)) || form.querySelector("textarea, label.f input, select") || form.querySelector('button[type="submit"]')).focus();
  });
}

export const field = (f, name) => f.elements.namedItem(name);
const listOf = (text) => String(text || "").split(",").map(x => x.trim()).filter(Boolean);

export function project(key) { return S.last && S.last.projects.find(p => p.key === key); }
export function findTask(key, id) { const p = project(key); return p && p.tasks.find(t => t.id === id); }
export function many() { return S.last && S.last.projects.length > 1; }

function suggestPaths(text) {
  const found = [];
  for (const m of String(text || "").matchAll(/[`"']([^`"'\s]+\/[^`"'\s]*)[`"']/g)) {
    let p = m[1].replace(/^\.\//, "");
    if (p.endsWith("/")) p += "**";
    if (!found.includes(p)) found.push(p);
  }
  return found;
}

export async function allowPaths(key, id) {
  const t = findTask(key, id);
  const cand = t && t.wants_paths && t.wants_paths.length ? t.wants_paths : suggestPaths(t && t.needs);
  const had = t && t.allowed_paths && t.allowed_paths.length
    ? `<p class="hint">${T("Уже разрешено: ", "Already allowed: ")}${t.allowed_paths.map(x => `<code>${esc(x)}</code>`).join(", ")}</p>` : "";
  const value = await dialog({
    title: T(`Разрешить пути для ${id}`, `Allow paths for ${id}`), ok: T("Разрешить", "Allow"),
    body: `<p class="paths">${T("Задаче нужны защищённые пути. Разрешение действует только для неё, и задача продолжит работу.",
      "The task needs protected paths. The permission applies to this task only, and the task then continues.")}</p>`
      + (cand.length ? `<div class="checks paths">${cand.map(x => `<label><input type="checkbox" name="p" value="${esc(x)}" checked><code>${esc(x)}</code></label>`).join("")}</div>` : "")
      + `<label class="f">${cand.length ? T("Другие пути", "Other paths") : T("Пути", "Paths")}<input name="more" spellcheck="false" placeholder="${T("glob от корня репозитория, через запятую", "globs from the repository root, comma-separated")}"></label>${had}`,
    read: f => {
      const list = [...f.querySelectorAll('input[name="p"]:checked')].map(x => x.value).concat(listOf(field(f, "more").value));
      return list.length ? list.join(", ") : { error: T("Отметьте или впишите хотя бы один путь.", "Tick or type at least one path.") };
    },
  });
  if (value) await act("allow_paths", key, id, value);
}

// «После…»: отмеченные задачи — те, после которых начнётся эта. Изменения уходят по одной: id или -id.
export async function afterTask(key, id) {
  const p = project(key), t = findTask(key, id);
  if (!p || !t) return;
  const cur = new Set(t.depends_on || []);
  const local = p.tasks.filter(x => x.id !== id && (!isEnded(x) || cur.has(x.id))).sort(newestCreatedFirst);
  const rows = local.map(x => `<label><input type="checkbox" name="d" value="${esc(x.id)}"${cur.has(x.id) ? " checked" : ""}><b>${esc(x.id)}</b><span class="tt">${esc(x.title || "")}</span><span class="st">${esc(x.label)}</span></label>`)
    .concat([...cur].filter(d => !local.some(x => x.id === d)).map(d => `<label><input type="checkbox" name="d" value="${esc(d)}" checked><b>${esc(d)}</b><span class="st">${depTask(p, d) ? esc(depTask(p, d).label) : T("не найдена", "not found")}</span></label>`));
  const value = await dialog({
    title: T(`Начать ${id} после…`, `Start ${id} after…`), ok: T("Сохранить", "Save"),
    body: `<p class="hint">${T("Задача начнётся, когда все отмеченные будут смержены; задача другого проекта — ещё и опубликована.",
      "The task starts when all the ticked ones are merged; a task of another project must also be published.")}</p>`
      + (rows.length ? `<div class="checks after">${rows.join("")}</div>` : "")
      + `<label class="f">${T("Задача другого проекта", "A task of another project")}<input name="ext" spellcheck="false" placeholder="${T("проект/id, через запятую", "project/id, comma-separated")}"></label>`,
    read: f => {
      const on = new Set([...f.querySelectorAll('input[name="d"]:checked')].map(x => x.value).concat(listOf(field(f, "ext").value)));
      const changes = [...on].filter(d => !cur.has(d)).concat([...cur].filter(d => !on.has(d)).map(d => "-" + d));
      return changes.length ? changes : { error: T("Ничего не изменилось.", "Nothing changed.") };
    },
  });
  if (value) for (const v of value) await act("after", key, id, v);
}

// Переписка любой сессии задачи — только чтение: панель не пишет в сессию и не будит её.
export const viewer = { key: null, id: null, sid: null, timer: null, shown: "", open: new Set(), subs: {} };
export const ROLE_NAME = { planner: () => T("Планировщик", "Planner"), worker: () => T("Исполнитель", "Worker"),
                    reviewer: () => T("Ревьюер", "Reviewer") };

function sessionLabel(s) {
  const live = s.state === "working" ? T(" · работает", " · working") : "";
  const why = s.purpose ? " · " + s.purpose : "";  // зачем будили: правки по ревью, CI…; у ревьюера — план или код
  const rounds = s.rounds > 1 ? T(` · раундов: ${s.rounds}`, ` · ${s.rounds} rounds`) : "";
  return `${(ROLE_NAME[s.role] || (() => s.role))()} ${s.n}${why} · ${time(s.started_at)}${s.model ? " · " + s.model : ""}${rounds}${live}`;
}

export function openSessions(key, id) {
  const t = findTask(key, id);
  const list = (t && t.sessions) || [];
  if (!list.length) return toast(T("У задачи ещё нет сессий", "The task has no sessions yet"));
  $("vsel").hidden = false;
  Object.assign(viewer, { mode: "", key, id, shown: "", open: new Set(), subs: {}, back: document.activeElement });
  $("vttl").textContent = `${id}: ${t.title || ""}`;
  $("vsel").innerHTML = list.map(s => `<option value="${esc(s.id)}">${esc(sessionLabel(s))}</option>`).join("");
  viewer.sid = list[list.length - 1].id;
  $("vsel").value = viewer.sid;
  $("viewer").hidden = false;
  $("vclose").focus();
  loadTranscript(true);
  clearInterval(viewer.timer);
  viewer.timer = setInterval(() => {  // работающая сессия дописывается: перечитываем
    const s = ((findTask(viewer.key, viewer.id) || {}).sessions || []).find(x => x.id === viewer.sid);
    if (s && s.state === "working") loadTranscript(false);
  }, 5000);
}

function closeSessions() {
  clearInterval(viewer.timer);
  viewer.mode = "";
  $("vsel").hidden = false;
  $("viewer").hidden = true;
  $("vmsgs").innerHTML = "";
  restoreFocus(viewer.back);
}

async function loadTranscript(scroll) {
  const box = $("vmsgs");
  const sid = viewer.sid;
  let data;
  try {
    data = (await api("GET", `/api/transcript?project=${encodeURIComponent(viewer.key)}&id=${encodeURIComponent(viewer.id)}&sid=${encodeURIComponent(sid)}`)).data;
  } catch (e) {
    box.innerHTML = `<div class="empty">${esc(T("Не удалось прочитать сессию: ", "Could not read the session: ") + e.message)}</div>`;
    return;
  }
  if (sid !== viewer.sid || $("viewer").hidden) return;  // пока читали, выбрали другую или закрыли
  const key = sid + ":" + data.total;
  if (key === viewer.shown) return;
  viewer.shown = key;
  const atEnd = box.scrollHeight - box.scrollTop - box.clientHeight < 40;
  const msgs = data.messages || [];
  const head = data.total > msgs.length ? `<div class="empty">${esc(T(`Показаны последние ${msgs.length} из ${data.total}`, `The last ${msgs.length} of ${data.total} are shown`))}</div>` : "";
  box.innerHTML = head + (msgs.length ? msgsHtml(msgs) : `<div class="empty">${esc(data.found ? T("В сессии ещё нет сообщений", "The session has no messages yet") : T("Журнал сессии не найден", "The session log is not found"))}</div>`);
  for (const aid of viewer.open) showSub(aid, false);  // раскрытые сабагенты остаются раскрытыми после перечитывания
  if (scroll || atEnd) box.scrollTop = box.scrollHeight;
}

export function msgsHtml(msgs) {
  return msgs.map(m => {
    // время сообщения — ЧЧ:ММ, как в макете переписки (кто пишет, видно по цвету пузыря)
    const when = `<span class="when">${esc(hhmm(m.at))}</span>`;
    const long = m.who === "user" && m.text.length > 1200;  // задание задачи — длинное: свёрнуто
    const body = long ? `<details><summary>${esc(m.text.slice(0, 300))}…</summary>${esc(m.text)}</details>` : esc(m.text);
    // вызов агента (Explore, aiflow:explorer…): его переписка — по кнопке, под строкой вызова
    const sub = m.agent ? `<button type="button" class="sub-btn" data-agent="${esc(m.agent)}">${viewer.open.has(m.agent) ? T("Сабагент: скрыть", "Subagent: hide") : T("Сабагент: показать", "Subagent: show")}</button></div><div class="sub" data-sub="${esc(m.agent)}" hidden>` : "";
    return `<div class="msg ${m.who}">${when}${body}${sub}</div>`;
  }).join("");
}

// Переписка сабагента: из кэша сразу, затем перечитать (агент работающей сессии ещё пишет)
async function showSub(aid, fresh) {
  const box = document.querySelector(`#vmsgs [data-sub="${CSS.escape(aid)}"]`);
  if (!box) return;
  box.hidden = false;
  if (viewer.subs[aid]) box.innerHTML = viewer.subs[aid];
  else box.innerHTML = `<div class="empty">${esc(T("Читаю…", "Reading…"))}</div>`;
  if (viewer.subs[aid] && !fresh) return;
  const sid = viewer.sid;
  let data;
  try {
    data = (await api("GET", `/api/transcript?project=${encodeURIComponent(viewer.key)}&id=${encodeURIComponent(viewer.id)}&sid=${encodeURIComponent(sid)}&agent=${encodeURIComponent(aid)}`)).data;
  } catch (e) {
    box.innerHTML = `<div class="empty">${esc(T("Не удалось прочитать сабагента: ", "Could not read the subagent: ") + e.message)}</div>`;
    return;
  }
  if (sid !== viewer.sid) return;
  const msgs = data.messages || [];
  viewer.subs[aid] = msgs.length ? msgsHtml(msgs) : `<div class="empty">${esc(data.found ? T("У сабагента ещё нет сообщений", "The subagent has no messages yet") : T("Журнал сабагента не найден", "The subagent log is not found"))}</div>`;
  const now = document.querySelector(`#vmsgs [data-sub="${CSS.escape(aid)}"]`);
  if (now && viewer.open.has(aid)) now.innerHTML = viewer.subs[aid];
}

export async function amendTask(key, id) {
  const t = findTask(key, id);
  const who = t && ["new", "planning", "plan_check", "plan_review"].includes(t.state)
    ? T("Правка уйдёт планировщику: он учтёт её в плане.", "The amendment goes to the planner: it takes it into the plan.")
    : T("Правка уйдёт в сессию задачи: исполнитель получит её сразу после текущего шага.", "The amendment goes to the task session: the worker gets it right after the current step.");
  const value = await dialog({
    title: T(`Дополнить ${id}`, `Amend ${id}`), ok: T("Отправить правку", "Send the amendment"),
    body: `<p class="hint">${who}</p><label class="f">${T("Что дополнить", "What to add")}<textarea name="text" rows="4"></textarea></label>`,
    read: f => field(f, "text").value.trim() || { error: T("Напишите текст правки.", "Write the amendment text.") },
  });
  if (value) await act("amend", key, id, value);
}

// Файлы — base64 в теле действия: панель и служба на одной машине, отдельный приём файлов не нужен
function fileData(f) {
  return new Promise((res, rej) => {
    const r = new FileReader();
    r.onload = () => res(String(r.result).replace(/^data:[^,]*,/, ""));
    r.onerror = () => rej(r.error);
    r.readAsDataURL(f);
  });
}

export function addFiles(key, id) {
  const input = document.createElement("input");
  input.type = "file";
  input.multiple = true;
  input.addEventListener("change", async () => {
    const list = Array.from(input.files || []);
    if (!list.length) return;
    const got = await dialog({
      title: T(`Файлы для ${id}`, `Files for ${id}`), ok: T("Приложить", "Attach"),
      body: `<div class="note">${list.map(f => esc(f.name)).join("<br>")}</div>
        <p class="hint">${T("Файлы лягут в папку задачи, а её сессия получит их пути.", "The files go to the task folder, and its session gets their paths.")}</p>
        <label class="f">${T("Что с ними сделать (можно оставить пустым)", "What to do with them (may be empty)")}<textarea name="note" rows="3"></textarea></label>`,
      read: f => ({ note: field(f, "note").value }),
    });
    if (!got) return;
    let files;
    try { files = await Promise.all(list.map(async f => ({ name: f.name, data: await fileData(f) }))); }
    catch (e) { return toastErr(T("Не удалось прочитать файл: ", "Could not read a file: ") + e); }
    await act("add_files", key, id, { files, note: got.note });
  });
  input.click();
}

export async function cancelTask(key, id) {
  const t = findTask(key, id);
  const parts = [];
  if (t && t.session && t.session.id) parts.push(T("Её сессии будут остановлены.", "Its sessions will be stopped."));
  if (t && t.pr) parts.push(T(`PR #${t.pr} будет закрыт, ветка останется.`, `PR #${t.pr} will be closed, the branch stays.`));
  parts.push(T("Вернуть задачу можно только поставив её заново.", "To bring the task back, give it again."));
  const ok = await dialog({
    title: T(`Снять задачу ${id}?`, `Cancel task ${id}?`), ok: T("Снять задачу", "Cancel the task"), cancel: T("Не снимать", "Keep it"), danger: true,
    body: `${t && t.title ? `<p><b>${esc(t.title)}</b></p>` : ""}<p>${esc(parts.join(" "))}</p>`,
  });
  if (ok) await act("cancel", key, id);
}

// сессии проекта, которые сейчас работают: сессия задачи и ревьюер
function liveSessions(p) {
  let n = 0;
  for (const t of p.tasks || []) {
    if (isEnded(t)) continue;
    // t.sessions — все живые сессии задачи (исполнитель и ревьюер, со state); reviewer_session состояния не несёт
    n += (t.sessions || []).filter(x => x && x.state === "working").length;
  }
  return n;
}

export async function forgetProject(key) {
  const p = project(key);
  if (!p) return;
  const n = liveSessions(p);
  const now = n ? " " + T(`Сейчас в работе ${n} ${plRu(n, "сессия", "сессии", "сессий")} — ${n === 1 ? "она доделает ход и остановится" : "они доделают ход и остановятся"}.`,
    `${n} ${pl(n, "session is", "sessions are")} working now — ${n === 1 ? "it finishes its turn and stops" : "they finish their turn and stop"}.`) : "";
  const ok = await dialog({
    title: T(`Убрать проект ${p.name} из службы?`, `Remove project ${p.name} from the service?`), ok: T("Убрать проект", "Remove project"), danger: true,
    body: `<p class="lead">${T("Очередь проекта перестанет обрабатываться, задачи и PR не трогаются.", "Its queue will no longer be processed; tasks and PRs are not touched.")}${esc(now)}</p>
      <div class="note">${T("Вернуть проект: <code>aiflow up</code> в его каталоге.", "To bring the project back: <code>aiflow up</code> in its folder.")}</div>`,
  });
  if (ok) await act("forget", key);
}

// «github.com/acme/webshop» из адреса origin (https или ssh)
function originShort(url) {
  return String(url || "").replace(/^[a-z+]+:\/\//i, "").replace(/^[^@/]+@/, "").replace(/^([^/:]+):(?!\d)/, "$1/").replace(/\.git$/, "");
}

// «Добавить проект»: папка → проверка службой → имя, базовая ветка, сессии → add_project
export async function addProject() {
  let probe = null, probed = "", seq = 0, timer = 0;
  const picker = DESKTOP && typeof window.aiflowDesktop.pickFolder === "function";
  const body = `<label class="lbl" for="addp-dir">${T("Папка с репозиторием", "Repository folder")}</label>
    <div class="dirrow"><input id="addp-dir" type="text" spellcheck="false" autocomplete="off" placeholder="C:\\Users\\…\\projects\\webshop">${picker ? `<button type="button" id="addp-pick">${T("Выбрать папку…", "Choose folder…")}</button>` : ""}</div>
    <div class="pchecks" id="addp-checks" aria-live="polite" hidden></div>
    <div class="pgrid"><label for="addp-name">${T("Имя проекта", "Project name")}</label><label for="addp-base">${T("Базовая ветка", "Base branch")}</label><label for="addp-par">${T("Сессий сразу", "Sessions at once")}</label>
      <input id="addp-name" type="text" readonly tabindex="-1"><select id="addp-base" disabled></select><select id="addp-par">${[1, 2, 3].map(n => `<option>${n}</option>`).join("")}</select></div>
    <p class="foot">${T("То же, что <code>aiflow up</code> в этой папке. Проект появится в списке слева; задачи можно давать сразу.",
      "The same as <code>aiflow up</code> in this folder. The project appears in the list on the left; you can give it tasks at once.")}</p>`;
  const r = await dialog({
    cls: "addp", title: T("Добавить проект", "Add project"), ok: T("Добавить проект", "Add project"), okDisabled: true, focus: "#addp-dir", body,
    setup(form) {
      const dir = form.querySelector("#addp-dir"), box = form.querySelector("#addp-checks"), err = form.querySelector(".err");
      const name = form.querySelector("#addp-name"), base = form.querySelector("#addp-base"), par = form.querySelector("#addp-par");
      const sub = form.querySelector('button[type="submit"]');
      const line = (mark, text, cls) => `<div class="l${cls ? " " + cls : ""}"><span class="m" aria-hidden="true">${mark}</span><span>${esc(text)}</span></div>`;
      const grid = form.querySelector(".pgrid");
      // нет папки или нет git — строки имени, ветки и сессий скрыты (макет add-project-bad)
      const show = (state, lines, noRepo) => { grid.hidden = !!noRepo; box.hidden = !state; box.className = "pchecks" + (state ? " " + state : ""); box.innerHTML = (lines || []).join(""); };
      const fill = (d) => {
        name.value = d ? d.name : "";
        base.innerHTML = d ? (d.branches || []).map(b => `<option${b === d.base ? " selected" : ""}>${esc(b)}</option>`).join("") : "";
        base.disabled = !d;
        if (d) {
          const c = Math.max(1, d.concurrency || 1);
          if (![...par.options].some(o => o.value === String(c))) par.insertAdjacentHTML("beforeend", `<option>${c}</option>`);
          par.value = String(c);
        }
      };
      const check = async () => {
        clearTimeout(timer);
        const v = dir.value.trim();
        if (v === probed) return;
        const my = ++seq;
        probed = v; probe = null; sub.disabled = true; err.hidden = true;
        if (!v) { show(""); fill(null); return; }
        show("wait", [line("…", T("проверяю…", "checking…"))]);
        let d;
        try { d = await postAction({ action: "probe_project", value: v }); }
        catch (e) { if (my === seq) { probed = ""; show("bad", [line("✗", e.message)]); fill(null); } return; }
        if (my !== seq) return;  // путь уже другой: ответ устарел
        if (!d.exists) { show("bad", [line("✗", T("папка не найдена", "folder not found"))], true); return fill(null); }
        if (!d.git) {
          show("bad", [line("✗", T("в папке нет git-репозитория — выберите корень репозитория или выполните git init",
            "the folder has no git repository — choose the root of the repository or run git init"))], true);
          return fill(null);
        }
        const lines = [line("✓", T(`git-репозиторий, ветка ${d.branch || "—"}`, `git repository, branch ${d.branch || "—"}`)),
          d.origin ? line("✓", T(`origin: ${originShort(d.origin_url)} — PR и CI будут видны`, `origin: ${originShort(d.origin_url)} — PRs and CI will be visible`))
            : line("!", T("origin не задан — PR и CI не будут видны", "no origin — PRs and CI will not be visible"), "warn")];
        fill(d);
        if (d.registered) { lines.push(line("✗", T("проект уже есть в службе", "the project is already in the service"))); return show("bad", lines); }
        lines.push(line("✓", T("в службе такого проекта ещё нет", "the service does not have this project yet")));
        if (d.initialized) lines.push(line("✓", T("aiflow в репозитории уже настроен — его настройки останутся", "aiflow is already set up in the repository — its settings stay")));
        show("ok", lines);
        probe = d; sub.disabled = false;
      };
      dir.addEventListener("input", () => { clearTimeout(timer); timer = setTimeout(check, 400); });
      dir.addEventListener("blur", check);
      // Enter в поле папки — проверить сейчас, а не отправить форму
      dir.addEventListener("keydown", e => { if (e.key === "Enter") { e.preventDefault(); check(); } });
      const pick = form.querySelector("#addp-pick");
      if (pick) pick.addEventListener("click", async () => {
        let f = null;
        try { f = await window.aiflowDesktop.pickFolder(); } catch (e) { /* окно выбора не открылось */ }
        if (f) { dir.value = f; check(); }
      });
      this.values = () => probe && { path: probe.path, base: base.value, concurrency: Number(par.value), name: probe.name };
    },
    async read() {
      const v = this.values();
      if (!v) return { error: T("Сначала укажите папку с git-репозиторием", "Choose the folder of a git repository first") };
      try { return { ...(await postAction({ action: "add_project", value: JSON.stringify(v) })), name: v.name }; }
      catch (e) { return { error: e.message }; }
    },
  });
  if (!r) return;
  toast(T(`Проект ${r.name} добавлен в службу`, `Project ${r.name} is added to the service`));
  // без перерисовки: нового проекта ещё нет в S.last, и checkSel снял бы выбор; load() ниже принесёт его
  if (r.key) setSel(r.key, false);
  load();
}

// Страница со старым токеном (служба перезапускалась на старой версии) — перезагрузить один раз.
export function staleToken() {
  let again = false;
  try { again = sessionStorage.getItem("aiflow-reloaded") === TOKEN; sessionStorage.setItem("aiflow-reloaded", TOKEN); } catch (e) {}
  if (again) toast(T("Нет доступа к панели: откройте её заново (aiflow ui --open)", "No access to the panel: open it again (aiflow ui --open)"));
  else location.reload();
}

// The top-level statements of this part of the old script, in their order.
export function initDialogs() {
  // Легенда индикаторов: окно по кнопке «?». Закрывают Esc, крестик и щелчок мимо окна; фокус — как у dialog().
  {
    const box = $("legend"), win = box.firstElementChild;
    let opener = null;
    const keys = (e) => {
      if (e.key === "Escape") { e.preventDefault(); e.stopPropagation(); return close(); }
      trapTab(e, win);
    };
    const close = () => {
      box.hidden = true;
      document.removeEventListener("keydown", keys, true);
      restoreFocus(opener);
    };
    $("helpbtn").addEventListener("click", () => {
      opener = document.activeElement;
      box.hidden = false;
      document.addEventListener("keydown", keys, true);
      win.querySelector("[data-legend-close]").focus();
    });
    box.addEventListener("mousedown", e => { if (e.target === box) close(); });
    win.addEventListener("click", e => { if (e.target.closest("[data-legend-close]")) close(); });
  }

  $("vmsgs").addEventListener("click", e => {
    const b = e.target.closest(".sub-btn");
    if (!b) return;
    const aid = b.dataset.agent;
    if (viewer.open.has(aid)) {
      viewer.open.delete(aid);
      const box = document.querySelector(`#vmsgs [data-sub="${CSS.escape(aid)}"]`);
      if (box) box.hidden = true;
      b.textContent = T("Сабагент: показать", "Subagent: show");
    } else {
      viewer.open.add(aid);
      b.textContent = T("Сабагент: скрыть", "Subagent: hide");
      showSub(aid, true);
    }
  });

  $("vsel").addEventListener("change", e => { viewer.sid = e.target.value; viewer.shown = ""; viewer.open = new Set(); viewer.subs = {}; loadTranscript(true); });
  $("vclose").addEventListener("click", closeSessions);
  $("viewer").addEventListener("click", e => { if (e.target.id === "viewer") closeSessions(); });
  document.addEventListener("keydown", e => {
    if ($("viewer").hidden) return;
    if (e.key === "Escape") return closeSessions();
    trapTab(e, $("viewer").querySelector(".box"));
  });
}
