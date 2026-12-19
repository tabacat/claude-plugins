// Settings: project settings, the machine, limits, the coordinator and the task form.
// Moved from the inline script of ui.html; main.js calls initSettings() in the old statement order.
import { S } from "./state.js";
import { $, SERVER, T, api, esc, pname, postAction, toast, toastErr } from "./core.js";
import { dialog, field, project, trapTab } from "./dialogs.js";
import { setProjSort } from "./actions.js";
import { ciIcon } from "./ci.js";
import { hhmm } from "./version.js";
import { load } from "./load.js";

// Модель ревьюера: <select> со всем списком; "" — по умолчанию, " other" — ручной ввод в #rmodel
const RM_OTHER = " other";  // с пробелом: не бывает id модели
let rmKnown = [];
function rmChoice() {
  const sel = $("rmsel");
  return sel.value === RM_OTHER ? $("rmodel").value.trim() : sel.value;
}
function fillModels(models, cur, failed) {
  const sel = $("rmsel");
  rmKnown = models;
  sel.innerHTML = "";
  sel.add(new Option(T("по умолчанию opencode", "opencode default"), ""));
  for (const m of models) sel.add(new Option(m, m));
  if (cur && !models.includes(cur)) sel.add(new Option(cur, cur));  // сохранённой модели нет в списке: не теряем
  sel.add(new Option(T("Другая…", "Other…"), RM_OTHER));
  const manual = failed || !models.length;
  sel.value = manual ? RM_OTHER : cur;
  $("rmodel").value = manual ? cur : "";
  $("rmcustomrow").hidden = sel.value !== RM_OTHER;
}
// Окно настроек проекта: статический элемент вне #projects, перерисовка доски его не трогает
let psFor = null, psSeq = 0;
const psBox = () => $("pset");
const psKeys = (e) => {
  if ([...document.querySelectorAll(".scrim")].some(s => s !== psBox() && !s.hidden)) return;  // поверх — другое окно (подтверждение): оно ловит клавиши само
  if (e.key === "Escape") { e.preventDefault(); e.stopPropagation(); return closeProjSettings(); }
  trapTab(e, psBox().firstElementChild);
};
export function psTitle() {
  const p = project(S.psKey);
  $("psttl").textContent = T("Настройки проекта", "Project settings") + (p ? " — " + pname(p) : "");
}
export function openProjSettings(key) {
  const box = psBox();
  if (box.hidden) {
    document.addEventListener("keydown", psKeys, true);
    document.body.classList.add("modal-open");
  }
  S.psKey = key; psFor = null;
  psTitle();
  $("psbody").hidden = true;
  box.hidden = false;
  $("psclose").focus();
  loadSettings(false);
}
function closeProjSettings() {
  const key = S.psKey;
  psBox().hidden = true;
  S.psKey = null; psFor = null; psSeq++;
  document.removeEventListener("keydown", psKeys, true);
  document.body.classList.remove("modal-open");
  // кнопка из доски могла быть перерисована, пока окно было открыто: ищем по ключу проекта
  const btn = [...document.querySelectorAll("[data-psettings]")].find(b => b.dataset.psettings === key);
  if (btn) btn.focus();
}

export async function loadSettings(refresh) {
  const key = S.psKey;
  if (!key) return;
  const seq = ++psSeq;
  const st = $("rmstatus"), msg = $("psmsg"), body = $("psbody");
  const first = psFor !== key;
  msg.hidden = true;
  st.className = "hint busy";
  st.innerHTML = ciIcon("run") + `<span class="ld">${refresh ? T("Запрашиваю opencode models…", "Running opencode models…") : T("Загрузка…", "Loading…")}</span>`;
  if (first) {
    msg.className = "hint busy"; msg.innerHTML = ciIcon("run") + `<span class="ld">${T("Загрузка…", "Loading…")}</span>`; msg.hidden = false;
  }
  const lock = [...body.querySelectorAll("input, select, button")];
  lock.forEach(el => el.disabled = true);
  body.hidden = first;
  try {
    const d = (await api("GET", `/api/settings?project=${encodeURIComponent(key)}` + (refresh ? "&refresh=1" : ""))).data;
    if (seq !== psSeq) return;
    msg.hidden = true; body.hidden = false;
    const input = $("rmodel");
    const cur = psFor !== key || !refresh ? d.reviewer_model : rmChoice();
    fillModels(d.models, cur, !!d.models_error);
    $("explorer").value = d.explorer || "aiflow";
    $("coordset").hidden = SERVER;  // на сервере «Дать задачу» — форма, чата координатора нет
    const cm = $("cmodel"), cmv = d.coordinator_model || "sonnet";
    if (![...cm.options].some(o => o.value === cmv)) cm.add(new Option(cmv, cmv));  // полный id из config.json
    cm.value = cmv;
    $("ceffort").value = d.coordinator_effort || "";
    $("projdesc").value = d.description || "";
    $("testcmd").value = d.test_command || "";
    input.dataset.saved = d.reviewer_model;
    psFor = key;
    st.className = "hint";
    if (!d.models_error && !d.models.length) {
      st.className = "hint err";
      st.textContent = T("Список моделей пуст: opencode models не вернул ни одной модели. Модель можно вписать вручную.",
        "The model list is empty: opencode models returned no models. You can type the model in.");
    }
    else if (d.models_error) {
      st.className = "hint err";
      st.textContent = T("Список моделей недоступен: ", "Model list unavailable: ") + d.models_error
        + T(". Модель можно вписать вручную.", ". You can type the model in.");
    }
    else st.textContent = T(`Сейчас: ${d.reviewer_model || "по умолчанию opencode"}. Доступно моделей: ${d.models.length}.`,
      `Now: ${d.reviewer_model || "opencode default"}. Models available: ${d.models.length}.`);
  } catch (e) {
    if (seq !== psSeq) return;
    st.className = "hint"; st.textContent = "";
    const text = e.silent ? "" : T("Не удалось загрузить настройки: ", "Could not load settings: ") + e.message;
    if (first) { msg.className = "hint err"; msg.textContent = text; msg.hidden = false; }  // формы нечем заполнить: ошибка вместо них
    else { body.hidden = false; st.className = "hint err"; st.textContent = text; }
  } finally { if (seq === psSeq) lock.forEach(el => el.disabled = false); }
}

// Сервер aiflow: подключение этой машины как ноды. Состояние приходит в /api/state (поле node)
export function showNode(n) {
  const joined = !!(n && n.origin);
  const form = !joined || ["revoked", "not_joined"].includes(n.status);
  $("nodeform").hidden = $("nodehint").hidden = !form;
  $("nodejoined").hidden = !joined;
  if (!joined) return;
  const bad = !!(n.error || n.status === "revoked");
  $("nodeinfo").innerHTML = `<b>${esc(n.origin)}</b>` + (n.state ? `<span class="st-muted"> · ${esc(n.state)}</span>` : "");
  $("nodeinfo").className = bad ? "err" : "";
  $("nodedot").className = bad ? "st-dot err" : "st-dot";
  $("nodefp").textContent = n.fingerprint ? T(`отпечаток ноды: ${n.fingerprint}`, `node fingerprint: ${n.fingerprint}`) : "";
}

export function failToast(err) { if (!err.silent) toastErr(T("Не получилось: ", "Failed: ") + err.message); }

// Разделы настроек: щелчок прокручивает к карточке, отмечает пункт и обводит карточку (по макету — без слежения за прокруткой)
function stPick(id, scroll) {
  const nav = [...document.querySelectorAll("#stnav [data-stsec]")];
  const shown = nav.filter(b => !b.hidden);
  if (!shown.some(b => b.dataset.stsec === id)) id = shown.length ? shown[0].dataset.stsec : "";
  for (const b of nav) b.setAttribute("aria-current", b.dataset.stsec === id ? "true" : "false");
  for (const c of document.querySelectorAll("#settings .st-card")) c.classList.toggle("cur", c.id === id);
  if (scroll && id) $(id).scrollIntoView({ behavior: matchMedia("(prefers-reduced-motion: reduce)").matches ? "auto" : "smooth", block: "start" });
}

// Настройки всей машины (консоль сессий, лимиты, ключ opencode): get_machine_settings не требует проекта — страница
// работает и без проектов. Только локальная панель: на сервере эти карточки скрыты.
let ms = null, msLoading = false;
const msControls = () => [...document.querySelectorAll("#stopen .st-opt, #stkeep, #stwarn, #stpace, #st-lim [name=stout], #stocbtn")];
function msLock(on) { for (const el of msControls()) el.disabled = on; }
function msError(text) {
  for (const id of ["stconerr", "stlimerr"]) { $(id).textContent = text; $(id).hidden = !text; }
}
function paintMachine() {
  if (!ms) return;
  for (const b of document.querySelectorAll("#stopen .st-opt")) b.setAttribute("aria-checked", b.dataset.open === ms.session_open ? "true" : "false");
  $("stkeep").checked = !!ms.console_keep_tabs;
  $("stwarn").value = String(ms.limits_warn_percent);
  $("stpace").checked = !!ms.limits_pace_notify;
  for (const r of document.querySelectorAll("#st-lim [name=stout]")) r.checked = r.value === ms.limits_on_exhausted;
  paintLimits();
}
export async function loadMachine() {
  if (SERVER || msLoading) return;
  msLoading = true;
  if (!ms) msLock(true);  // пока значений нет, менять нечего
  try {
    ms = await postAction({ action: "get_machine_settings" });
    msError("");
    msLock(false);
    paintMachine();
  } catch (e) {
    if (!ms) msError(e.silent ? "" : T("Не удалось загрузить настройки: ", "Could not load settings: ") + e.message);
  } finally { msLoading = false; }
}
// Сохранение сразу при изменении; ответ не читается: при успехе остаётся новое значение, при ошибке — прежнее
async function saveMachine(action, key, value) {
  if (!ms || ms[key] === value) return paintMachine();
  const old = ms[key];
  ms[key] = value;
  paintMachine();
  try { await postAction({ action, value }); }
  catch (e) { ms[key] = old; paintMachine(); failToast(e); }
}

// Строки Claude и opencode: план, источник и время данных из /api/state.limits.providers; не ok — пояснение службы
const LIM_SOURCE = {
  claude_code: ["данные из Claude Code на этом компьютере", "data from Claude Code on this computer"],
  opencode_api: ["по ключу opencode", "by the opencode key"],
};
function limParts(p) {
  if (!p) return { src: "", state: "", cls: "" };
  const parts = [];
  if (p.plan) parts.push(T("план ", "plan ") + p.plan);
  const s = LIM_SOURCE[p.source];
  if (s) parts.push(T(s[0], s[1]));
  const ok = p.status === "ok";
  return {
    src: parts.join(" · "),
    state: ok ? (p.fetched_at ? T("получены в ", "fetched at ") + hhmm(p.fetched_at) : "") : p.note || "",
    cls: ok ? "st-ok" : "st-warn",
  };
}
export function paintLimits() {
  if (SERVER) return;
  const list = (S.last && S.last.limits && S.last.limits.providers) || [];
  const c = limParts(list.find(p => p.id === "claude")), o = limParts(list.find(p => p.id === "opencode"));
  $("stlimclaude").innerHTML = !list.length ? `<span class="st-muted">${T("лимиты видны в панели службы", "limits are shown in the service panel")}</span>`
    : esc(c.src) + (c.state ? (c.src ? " · " : "") + `<span class="${c.cls}">${esc(c.state)}</span>` : "");
  const keySet = !!(ms && ms.opencode_key_set), noKey = !!ms && !keySet, st = $("stocstate");
  // как в макете: план и источник видны и без ключа, рядом — строка состояния «нет ключа»
  $("stlimoc").textContent = o.src;
  $("stlimoc").hidden = !o.src;
  if (noKey) { st.textContent = T("нет ключа — лимиты не видны", "no key — limits are not shown"); st.className = "st-src st-warn"; }
  else { st.textContent = o.state; st.className = "st-src " + o.cls; }
  st.hidden = !st.textContent;
  $("stocbtn").textContent = keySet ? T("Сменить ключ", "Change key") : T("Указать ключ", "Set key");
}

// Ключ opencode Go: вводится в поле пароля и уходит в set_opencode_key; страница его не показывает и не хранит
function ocKeyForm(open) {
  $("stockey").hidden = $("stockeyl").hidden = !open;  // заполнитель первой колонки — вместе с формой, иначе сетка съезжает
  $("stockeyin").value = "";
  $("stocbtn").setAttribute("aria-expanded", open ? "true" : "false");
  if (open) $("stockeyin").focus();
}

async function saveCoordinator() {
  const key = S.psKey;
  if (!key) return;
  try {
    const d = await postAction({ action: "set_coordinator_model", project: key, model: $("cmodel").value, effort: $("ceffort").value });
    toast(T(`Модель координатора: ${d.coordinator_model}${d.coordinator_effort ? ", effort " + d.coordinator_effort : ""} — со следующего «Дать задачу»`,
            `Coordinator model: ${d.coordinator_model}${d.coordinator_effort ? ", effort " + d.coordinator_effort : ""} — from the next “Give a task”`));
  } catch (err) { failToast(err); loadSettings(false); }
}

// Сервер: новая задача окном с формой — действие enqueue в проект ноды
export async function openTaskForm(key) {
  const list = (S.last ? S.last.projects : []).filter(p => !p.error);
  const p = project(key) || list[0];
  if (!p) return;
  const pick = list.length > 1 ? `<label class="f">${T("Проект", "Project")}<select name="proj">${list.map(q =>
    `<option value="${esc(q.key)}"${q.key === p.key ? " selected" : ""}>${esc(pname(q))}</option>`).join("")}</select></label>` : "";
  // тип (макет Dialog give-goal): enqueue принимает задачу и цель — «Вопрос» и «Обсуждение» макета не показываем
  const kinds = [["task", T("Задача", "Task")], ["goal", T("Цель", "Goal")]];
  const kindSeg = `<div class="ftype"><span id="ftypel">${T("Тип", "Type")}</span><div class="seg kindseg" role="radiogroup" aria-labelledby="ftypel">`
    + kinds.map(([v, label], i) => `<button type="button" role="radio" data-kind="${v}" aria-checked="${i === 0}">${esc(label)}</button>`).join("")
    + `</div><input type="hidden" name="kind" value="task"></div>`;
  const goalBox = `<div class="goalf" hidden><div class="grounds"><label for="fgrounds">${T("Кругов не больше", "Rounds at most")}</label><select id="fgrounds" name="rounds"><option>5</option><option selected>10</option><option>20</option></select></div>
      <p class="goalnote">${T("Сессия цели будет ставить задачи кругами и сама одобрять их планы — без вас, хоть ночью. После каждого круга она решает: следующий круг, цель достигнута или нужен человек. Вас позовут только в последнем случае.",
    "The goal session queues tasks in rounds and approves their plans itself — without you, even at night. After each round it decides: the next round, the goal is reached, or a human is needed. You are called only in the last case.")}</p></div>`;
  const got = await dialog({
    title: T(`Новая задача в ${p.name}`, `New task in ${p.name}`), ok: T("Дать задачу", "Give the task"),
    body: `${pick}<label class="f">${T("Название", "Title")}<input name="ttl" maxlength="200" autocomplete="off"></label>
      <label class="f">${T("Что сделать", "What to do")}<textarea name="text" rows="6"></textarea></label>${kindSeg}${goalBox}
      <p class="hint">${T("Задача уйдёт планировщику ноды. Ctrl+Enter — отправить.", "The task goes to the node's planner. Ctrl+Enter sends it.")}</p>`,
    setup: f => f.querySelector(".kindseg").addEventListener("click", e => {
      const b = e.target.closest("[data-kind]");
      if (!b) return;
      for (const x of f.querySelectorAll("[data-kind]")) x.setAttribute("aria-checked", String(x === b));
      field(f, "kind").value = b.dataset.kind;
      f.querySelector(".goalf").hidden = b.dataset.kind !== "goal";
    }),
    read: f => {
      const title = field(f, "ttl").value.trim(), text = field(f, "text").value.trim(), kind = field(f, "kind").value;
      if (!title || !text) return { error: T("Нужны название и текст задачи.", "A title and the task text are needed.") };
      return { key: field(f, "proj") ? field(f, "proj").value : p.key, title, text, kind, rounds: Number(field(f, "rounds").value) };
    },
  });
  if (!got) return;
  try {
    const value = got.kind === "goal" ? { title: got.title, text: got.text, kind: "goal", goal_rounds: got.rounds } : { title: got.title, text: got.text };
    await postAction({ action: "enqueue", project: got.key, value });
    toast(got.kind === "goal" ? T("Цель поставлена", "Goal given") : T("Задача поставлена", "Task given"));
    setTimeout(load, 600);
  } catch (err) { failToast(err); }
}

// The top-level statements of this part of the old script, in their order.
export function initSettings() {
  $("rmsel").addEventListener("change", () => {
    const other = $("rmsel").value === RM_OTHER;
    $("rmcustomrow").hidden = !other;
    if (other) $("rmodel").focus();
  });
  $("psclose").addEventListener("click", closeProjSettings);
  psBox().addEventListener("mousedown", e => { if (e.target === psBox()) closeProjSettings(); });

  $("projsort").addEventListener("change", () => setProjSort($("projsort").value));
  $("projsort").value = S.projSort;
  $("rmrefresh").addEventListener("click", () => loadSettings(true));
  $("rmform").addEventListener("submit", async (e) => {
    e.preventDefault();
    const key = S.psKey;
    if (!key) return;
    const value = rmChoice();
    const known = rmKnown;
    if (value && known.length && !known.includes(value) && !await dialog({
      title: T("Модели нет в списке", "The model is not in the list"), ok: T("Сохранить всё равно", "Save anyway"),
      body: `<p>${T(`Модели «${esc(value)}» нет в списке opencode models.`, `Model “${esc(value)}” is not in the opencode models list.`)}</p>`,
    })) return;
    const btn = $("rmsave"); btn.disabled = true;
    try {
      const d = await postAction({ action: "set_reviewer_model", project: key, value });
      fillModels(rmKnown, d.reviewer_model, false);
      $("rmodel").dataset.saved = d.reviewer_model;
      $("rmstatus").className = "hint";
      $("rmstatus").textContent = T(`Сейчас: ${d.reviewer_model || "по умолчанию opencode"}.`, `Now: ${d.reviewer_model || "opencode default"}.`);
      toast(T("Модель ревьюера сохранена", "Reviewer model saved"));
      setTimeout(load, 300);
    } catch (err) { failToast(err); }
    finally { btn.disabled = false; }
  });
  $("nodeform").addEventListener("submit", async (e) => {
    e.preventDefault();
    const value = $("nodein").value.trim();
    if (!value) return;
    const btn = $("nodebtn"); btn.disabled = true;
    try {
      const d = await postAction({ action: "node_join", value });
      $("nodein").value = "";
      toast(d.status === "approved" ? T("Подключено к серверу", "Connected to the server") : T("Заявка отправлена: ждёт одобрения на сервере", "Request sent: waits for approval on the server"));
      load();
    } catch (err) { failToast(err); }
    finally { btn.disabled = false; }
  });
  $("nodeleave").addEventListener("click", async () => {
    if (!await dialog({
      title: T("Отключиться от сервера?", "Disconnect from the server?"), ok: T("Отключить", "Disconnect"), danger: true,
      body: `<p>${T("Ключ ноды будет удалён. Чтобы подключиться снова, нужно новое одобрение на сервере.", "The node key is removed. Connecting again needs a new approval on the server.")}</p>`,
    })) return;
    try {
      await postAction({ action: "node_leave" });
      toast(T("Отключено от сервера", "Disconnected from the server"));
      load();
    } catch (err) { failToast(err); }
  });
  $("stnav").addEventListener("click", e => {
    const b = e.target.closest("[data-stsec]");
    if (b) stPick(b.dataset.stsec, true);
  });
  stPick("st-gen", false);  // на сервере «Общие» скрыты: первый видимый раздел
  $("stopen").addEventListener("click", e => {
    const b = e.target.closest("[data-open]");
    if (b && !b.disabled) saveMachine("set_session_open", "session_open", b.dataset.open);
  });
  $("stopen").addEventListener("keydown", e => {  // радиогруппа: стрелки переключают вариант
    if (!["ArrowDown", "ArrowUp", "ArrowLeft", "ArrowRight"].includes(e.key)) return;
    const opts = [...document.querySelectorAll("#stopen .st-opt")];
    const i = opts.indexOf(e.target.closest(".st-opt"));
    if (i < 0) return;
    e.preventDefault();
    const to = opts[(i + (e.key === "ArrowDown" || e.key === "ArrowRight" ? 1 : opts.length - 1)) % opts.length];
    to.focus();
    if (!to.disabled) saveMachine("set_session_open", "session_open", to.dataset.open);
  });
  $("stkeep").addEventListener("change", e => saveMachine("set_console_keep_tabs", "console_keep_tabs", e.target.checked));
  $("stwarn").addEventListener("change", e => saveMachine("set_limits_warn_percent", "limits_warn_percent", Number(e.target.value)));
  $("stpace").addEventListener("change", e => saveMachine("set_limits_pace_notify", "limits_pace_notify", e.target.checked));
  for (const r of document.querySelectorAll("#st-lim [name=stout]"))
    r.addEventListener("change", () => { if (r.checked) saveMachine("set_limits_on_exhausted", "limits_on_exhausted", r.value); });
  $("stocbtn").addEventListener("click", () => ocKeyForm($("stockey").hidden));
  $("stoccancel").addEventListener("click", () => { ocKeyForm(false); $("stocbtn").focus(); });
  $("stockeyin").addEventListener("keydown", e => {
    if (e.key !== "Escape") return;
    e.preventDefault(); e.stopPropagation();
    ocKeyForm(false); $("stocbtn").focus();
  });
  $("stockey").addEventListener("submit", async (e) => {
    e.preventDefault();
    const value = $("stockeyin").value.trim();
    if (!value) return;  // пустое значение удалило бы ключ: здесь только указать или сменить
    const btn = $("stocsave"); btn.disabled = true;
    try {
      await postAction({ action: "set_opencode_key", value });
      if (ms) ms.opencode_key_set = true;
      ocKeyForm(false);
      paintLimits();
      toast(T("Ключ opencode сохранён", "opencode key saved"));
    } catch (err) { failToast(err); }
    finally { btn.disabled = false; }
  });

  $("descform").addEventListener("submit", async (e) => {
    e.preventDefault();
    if (!S.psKey) return;
    try {
      await postAction({ action: "set_description", project: S.psKey, value: $("projdesc").value.trim() });
      toast(T("Описание проекта сохранено", "Project description saved"));
    } catch (err) { failToast(err); }
  });

  $("testform").addEventListener("submit", async (e) => {
    e.preventDefault();
    if (!S.psKey || SERVER) return;
    try {
      const d = await postAction({ action: "set_test_command", project: S.psKey, value: $("testcmd").value.trim() });
      $("testcmd").value = d.test_command;
      toast(d.test_command ? T("Команда тестов сохранена", "Test command saved") : T("Команда тестов убрана", "Test command removed"));
    } catch (err) { failToast(err); }
  });
  $("cmodel").addEventListener("change", saveCoordinator);
  $("ceffort").addEventListener("change", saveCoordinator);

  $("explorer").addEventListener("change", async () => {
    const sel = $("explorer"), key = S.psKey;
    if (!key) return;
    try {
      const d = await postAction({ action: "set_explorer", project: key, value: sel.value });
      toast(d.explorer === "project" ? T("Поиск по коду: как принято в проекте", "Code search: the project's own way")
        : T("Поиск по коду: aiflow:explorer", "Code search: aiflow:explorer"));
    } catch (err) { failToast(err); loadSettings(false); }
  });
}
