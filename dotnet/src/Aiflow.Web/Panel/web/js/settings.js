// Settings: the machine, limits, the node and the task form. The project settings window is psettings.js.
// Moved from the inline script of ui.html; main.js calls initSettings() in the old statement order.
import { S } from "./state.js";
import { $, SERVER, T, esc, pname, postAction, toast, toastErr } from "./core.js";
import { dialog, field, project } from "./dialogs.js";
import { setProjSort } from "./actions.js";
import { hhmm, recheckUpdate } from "./version.js";
import { load } from "./load.js";
import { DEFAULTS, openProjSettings } from "./psettings.js";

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
const msControls = () => [...document.querySelectorAll("#stopen .st-opt, #stkeep, #stwarn, #stpace, #stpoll, #st-lim [name=stout], #stocbtn, #stport, #sttick, #stchan .st-opt")];
function msLock(on) { for (const el of msControls()) el.disabled = on; }
function msError(text) {
  for (const id of ["stgenerr", "stconerr", "stlimerr"]) { $(id).textContent = text; $(id).hidden = !text; }
}
const portUrl = (p) => `http://127.0.0.1:${p}`;
let portMoving = false;  // пока панель переезжает на новый порт, подсказка показывает ход переезда
function portHint() {
  if (portMoving || !ms) return;
  $("stporthint").textContent = ms.ui_port
    ? T(`Адрес общей панели всех проектов: ${portUrl(ms.ui_port)}. Сменили — служба перенесёт панель на новый порт без перезапуска, эта страница перейдёт туда сама.`,
      `The address of the shared panel of all projects: ${portUrl(ms.ui_port)}. Change it and the service moves the panel to the new port without a restart; this page follows by itself.`)
    : T("Панель выключена: служба её не открывает.", "The panel is off: the service does not open it.");
}
function paintMachine() {
  if (!ms) return;
  $("stport").value = String(ms.ui_port);
  $("sttick").value = String(ms.tick_seconds);
  const chan = ms.update_channel === "prerelease" ? "prerelease" : "stable";  // нет ключа (старая служба) — стабильный
  for (const b of document.querySelectorAll("#stchan .st-opt")) b.setAttribute("aria-checked", b.dataset.chan === chan ? "true" : "false");
  portHint();
  for (const b of document.querySelectorAll("#stopen .st-opt")) b.setAttribute("aria-checked", b.dataset.open === ms.session_open ? "true" : "false");
  $("stkeep").checked = !!ms.console_keep_tabs;
  $("stwarn").value = String(ms.limits_warn_percent);
  $("stpace").checked = !!ms.limits_pace_notify;
  $("stpoll").checked = ms.claude_usage_poll !== false;  // нет ключа (старая служба) — включено, как по умолчанию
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
// Сохранение сразу при изменении; ответ не читается: при успехе остаётся новое значение, при ошибке — прежнее.
// true — значение изменилось и сохранено.
async function saveMachine(action, key, value) {
  if (!ms || ms[key] === value) { paintMachine(); return false; }
  const old = ms[key];
  ms[key] = value;
  paintMachine();
  try { await postAction({ action, value }); return true; }
  catch (e) { ms[key] = old; paintMachine(); failToast(e); return false; }
}

// Число из поля: целое в пределах или null (тогда поле возвращается к сохранённому значению)
function intOf(el, min, max) {
  const n = Number(el.value);
  return el.value.trim() !== "" && Number.isInteger(n) && n >= min && n <= max ? n : null;
}

// Порт панели: служба переносит панель без перезапуска; страница ждёт новый адрес до 15 с и переходит туда.
// Другой порт — другой источник: проверка — картинка нового адреса (CSP пускает картинки 127.0.0.1).
const probe = (url) => new Promise(ok => {
  const img = new Image();
  const t = setTimeout(() => { img.src = ""; ok(false); }, 1500);
  img.onload = () => { clearTimeout(t); ok(true); };
  img.onerror = () => { clearTimeout(t); ok(false); };
  img.src = `${url}icon-192.png?t=${Date.now()}`;
});
async function savePort() {
  const v = intOf($("stport"), 0, 65535);
  if (!ms) return;
  if (v === null) { toastErr(T("Порт — целое число от 0 до 65535", "The port is a whole number from 0 to 65535")); return paintMachine(); }
  if (v === ms.ui_port) return paintMachine();
  if (v === 0 && !await dialog({
    title: T("Выключить панель?", "Turn the panel off?"), ok: T("Выключить панель", "Turn the panel off"), danger: true,
    body: `<p>${T("Служба закроет панель, и эта страница перестанет отвечать. Вернуть панель: <code>aiflow ui</code> или <code>ui_port</code> в <code>~/.aiflow/config.json</code>.",
      "The service closes the panel and this page stops answering. To bring it back: <code>aiflow ui</code> or <code>ui_port</code> in <code>~/.aiflow/config.json</code>.")}</p>`,
  })) return paintMachine();
  let d;
  try { d = await postAction({ action: "set_ui_port", value: v }); }
  catch (e) { paintMachine(); return failToast(e); }
  ms.ui_port = d.ui_port;
  paintMachine();
  if (!d.url) return;  // порт 0 (или демо): переходить некуда
  portMoving = true;
  const hint = $("stporthint");
  hint.textContent = T(`Панель переезжает на ${d.url}…`, `The panel is moving to ${d.url}…`);
  const until = Date.now() + 15000;
  while (Date.now() < until) {
    if (await probe(d.url)) { location.href = d.url + location.hash; return; }
    await new Promise(r => setTimeout(r, 1000));
  }
  portMoving = false;
  hint.innerHTML = esc(T("Панель не ответила на новом адресе за 15 с. Откройте её сами: ", "The panel did not answer at the new address in 15 s. Open it yourself: "))
    + `<a class="st-link" href="${esc(d.url)}">${esc(d.url)}</a>`;
}

// Строки Claude и opencode: план, источник и время данных из /api/state.limits.providers; не ok — пояснение службы
const LIM_SOURCE = {
  claude_code: ["данные из Claude Code на этом компьютере", "data from Claude Code on this computer"],
  claude_api: ["от Claude по входу Claude Code, раз в 5 минут", "from Claude by the Claude Code login, every 5 minutes"],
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
  $("projsort").addEventListener("change", () => setProjSort($("projsort").value));
  $("projsort").value = S.projSort;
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
  // радиогруппа вариантов-карточек: щелчок выбирает вариант, стрелки переключают
  const radioGroup = (id, pick) => {
    $(id).addEventListener("click", e => {
      const b = e.target.closest(".st-opt");
      if (b && !b.disabled) pick(b);
    });
    $(id).addEventListener("keydown", e => {
      if (!["ArrowDown", "ArrowUp", "ArrowLeft", "ArrowRight"].includes(e.key)) return;
      const opts = [...$(id).querySelectorAll(".st-opt")];
      const i = opts.indexOf(e.target.closest(".st-opt"));
      if (i < 0) return;
      e.preventDefault();
      const to = opts[(i + (e.key === "ArrowDown" || e.key === "ArrowRight" ? 1 : opts.length - 1)) % opts.length];
      to.focus();
      if (!to.disabled) pick(to);
    });
  };
  // варианты канала рисуются здесь (ui.html упирается в предел размера); data-ru и data-en — для смены языка (applyLang)
  const chanOpt = (value, name, ru, en) => `<button type="button" role="radio" class="st-opt" data-chan="${value}" aria-checked="false">`
    + `<span class="st-odot" aria-hidden="true"></span><span class="st-otext"><span class="st-olabel">${name}</span>`
    + `<span class="st-hint" data-ru="${ru}" data-en="${en}">${T(ru, en)}</span></span></button>`;
  $("stchan").innerHTML = chanOpt("stable", "Stable", "Проверенные выпуски. Рекомендуется для работы.", "Tested releases. Recommended for work.")
    + chanOpt("prerelease", "Latest", "Каждый выпуск сразу, включая предварительные. Новое раньше, но бывают ошибки.",
      "Every release at once, pre-releases included. Newer sooner, but bugs happen.");
  radioGroup("stopen", b => saveMachine("set_session_open", "session_open", b.dataset.open));
  radioGroup("stchan", async b => { if (await saveMachine("set_update_channel", "update_channel", b.dataset.chan)) recheckUpdate(); });
  $("stport").addEventListener("change", savePort);
  $("sttick").addEventListener("change", e => {
    const v = intOf(e.target, 10, 86400);
    if (v === null) { toastErr(T("Интервал — целое число секунд, не меньше 10", "The interval is a whole number of seconds, at least 10")); return paintMachine(); }
    saveMachine("set_tick_seconds", "tick_seconds", v);
  });
  $("stdefbtn").addEventListener("click", () => openProjSettings(DEFAULTS));
  $("stkeep").addEventListener("change", e => saveMachine("set_console_keep_tabs", "console_keep_tabs", e.target.checked));
  $("stwarn").addEventListener("change", e => saveMachine("set_limits_warn_percent", "limits_warn_percent", Number(e.target.value)));
  $("stpace").addEventListener("change", e => saveMachine("set_limits_pace_notify", "limits_pace_notify", e.target.checked));
  $("stpoll").addEventListener("change", e => saveMachine("set_claude_usage_poll", "claude_usage_poll", e.target.checked));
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
}
