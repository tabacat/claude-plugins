// Settings: the «Tools» card (the agent CLIs aiflow starts sessions with) and the first-run wizard.
// Local panel only: core.js hides the card and its nav item on the server, and the service refuses the actions there.
import { $, SERVER, T, esc, plRu, pl, postAction, toast, toastErr } from "./core.js";
import { dialog } from "./dialogs.js";

let tools = [], loaded = false, loading = false, loadErr = "";
const checking = new Set();      // the rows whose check runs: «Проверяю…»
let adding = false, copied = "", formErr = null, formBusy = false;
const plugBusy = {}, plugMsg = {};  // the plugin row of each CLI, by its id: «устанавливаю…»/«обновляю…», then the result
let loginWait = "";               // «Войти» opened a terminal: the next focus of the page checks this CLI again
let wizardTried = false;

// state → the chip: its text and its class (the colours are in settings.css)
const STATES = {
  ok: ["подключён", "connected"], login: ["нужен вход", "sign-in needed"], missing: ["не установлен", "not installed"],
  error: ["ошибка", "error"], off: ["отключён", "disabled"], checking: ["проверяю…", "checking…"],
};
const PLUGIN_INSTALL = "claude plugin install aiflow@aiflow-local";
const FORM = ["stcliname", "stclicmd", "stclimodels", "stcliresume", "stclisession"];  // the fields of «Другой CLI»

function modelsText(n) { return n + " " + T(plRu(n, "модель", "модели", "моделей"), pl(n, "model", "models")); }

function detail(t) {
  if (t.state === "off") return T("aiflow не запускает этот CLI; в настройках проектов он недоступен", "aiflow does not start this CLI; project settings do not offer it");
  if (t.state === "missing" && !t.path) return T("не найден в PATH", "not found in PATH");
  const parts = [];
  if (t.version) parts.push(T("версия ", "version ") + t.version);
  if (t.path) parts.push(t.path);
  // opencode: the login is its key, said as is; the others — «вход: …»
  if (t.login) parts.push(t.id === "opencode" ? t.login : T("вход: ", "sign-in: ") + t.login);
  if (t.custom && t.run) parts.push(T("команда: ", "command: ") + t.run);
  if (t.custom && t.resume) parts.push(T("продолжение: ", "continuation: ") + t.resume);
  return parts.join(" · ");
}

function btn(label, act, id, cls, busy) {
  return `<button type="button" class="st-sm${cls ? " " + cls : ""}" data-tl-act="${act}" data-id="${esc(id)}"${busy ? " disabled" : ""}>${esc(label)}</button>`;
}

function actions(t, state) {
  if (state === "checking") return [btn(T("Проверяю…", "Checking…"), "check", t.id, "", true)];
  const out = [];
  if (state === "ok") {
    if (!t.custom || t.models_command) out.push(btn(T("Обновить список моделей", "Refresh the model list"), "models", t.id));
    out.push(btn(T("Проверить", "Check"), "check", t.id), btn(T("Отключить", "Disable"), "disable", t.id, "danger"));
  } else if (state === "login") {
    out.push(btn(T("Войти", "Sign in"), "login", t.id, "primary"), btn(T("Проверить снова", "Check again"), "check", t.id));
  } else if (state === "missing") {
    out.push(btn(T("Проверить снова", "Check again"), "check", t.id));
  } else if (state === "error") {
    out.push(btn(T("Повторить", "Retry"), "check", t.id), btn(T("Отключить", "Disable"), "disable", t.id, "danger"));
  } else if (state === "off") {
    out.push(btn(T("Подключить", "Enable"), "enable", t.id, "primary"));
  }
  if (t.custom) out.push(btn(T("Удалить", "Remove"), "remove", t.id));
  return out;
}

// the harness of a CLI row: Claude Code's is claude-code, the others carry the id of their CLI
function harnessOf(id) { return id === "claude" ? "claude-code" : id; }

function pluginRow(t) {
  const p = t.plugin;
  if (!p) return "";
  const busy = plugBusy[t.id], msg = plugMsg[t.id];
  const old = p.installed && p.latest && p.version && p.version !== p.latest;
  const state = busy ? (p.installed ? T("обновляю…", "updating…") : T("устанавливаю…", "installing…"))
    : msg && msg.err ? msg.text
    : msg ? msg.done + (msg.text ? "\n" + msg.text : "")
    : p.installed ? T("установлен", "installed") + (p.version ? " · " + p.version : "") + (old ? " · " + T("устарел", "outdated") : "")
    : T("не установлен", "not installed");
  const cls = msg && msg.err ? " st-err" : msg ? " st-ok" : old ? " st-err" : "";
  // Claude Code installs its plugin from its own marketplace: the command to copy; the other CLIs: the button
  const copy = !p.installed && t.id === "claude"
    ? `<span class="tl-install"><code class="tl-code">${esc(PLUGIN_INSTALL)}</code>${btn(copied === "plugin" ? T("Скопировано", "Copied") : T("Копировать", "Copy"), "copy", "plugin", "tl-copy")}</span>` : "";
  const button = p.installed ? btn(busy ? T("Обновляю…", "Updating…") : T("Обновить плагин", "Update plugin"), "plugin", t.id, "", busy)
    : t.id !== "claude" ? btn(busy ? T("Устанавливаю…", "Installing…") : T("Установить", "Install"), "plugin-install", t.id, "primary", busy) : "";
  return `<div class="tl-plug"><span class="tl-ptext"><span class="tl-ptitle">${esc(T("Плагин aiflow для ", "The aiflow plugin for ") + t.name)}</span>`
    + `<span class="tl-pstate${cls}">${esc(state)}</span>${copy}</span>${button}</div>`;
}

function row(t) {
  const state = checking.has(t.id) ? "checking" : t.state;
  const chip = STATES[state] || STATES.error;
  const models = t.models || [];
  let extra = "";
  if (state === "ok" && models.length) {
    const shown = models.slice(0, 6).join(", ") + (models.length > 6 ? ", …" : "");
    extra += `<div class="tl-models"><b>${esc(modelsText(models.length))}</b><span> · ${esc(shown)}</span></div>`;
  } else if (state === "ok" && t.custom && !t.models_command) {
    extra += `<div class="tl-models"><span>${esc(T("Модель вводится вручную в настройках проекта", "The model is typed in the project settings"))}</span></div>`;
  }
  if (state === "ok" && t.models_error) extra += `<div class="tl-models st-err">${esc(t.models_error)}</div>`;
  if (state !== "missing") extra += pluginRow(t);
  if (state === "login") extra += `<div class="tl-note">${esc(T(`«Войти» откроет терминал с командой входа ${t.name}. Войдите там и вернитесь: aiflow проверит вход сам.`,
    `“Sign in” opens a terminal with the sign-in command of ${t.name}. Sign in there and come back: aiflow checks the sign-in by itself.`))}</div>`;
  if (state === "missing" && t.install) extra += `<div class="tl-install"><span class="st-hint">${esc(T("Установите и нажмите «Проверить снова»:", "Install it and press “Check again”:"))}</span>`
    + `<code class="tl-code">${esc(t.install)}</code>${btn(copied === t.id ? T("Скопировано", "Copied") : T("Копировать", "Copy"), "copy", t.id, "tl-copy")}</div>`;
  if (state === "error" && t.error) extra += `<div class="tl-errbox">${esc(t.error)}</div>`;
  return `<div class="tl-row" data-tool="${esc(t.id)}"><div class="tl-top">`
    + `<span class="tl-abbr" aria-hidden="true">${esc(t.abbr)}</span>`
    + `<span class="tl-main"><span class="tl-name"><span>${esc(t.name)}</span><span class="tl-chip tl-${esc(state)}"><span class="tl-dot" aria-hidden="true"></span>${esc(T(chip[0], chip[1]))}</span></span>`
    + `<span class="tl-detail">${esc(detail(t))}</span></span>`
    + `<span class="tl-acts">${actions(t, state).join("")}</span></div>${extra}</div>`;
}

export function paintTools() {
  const box = $("toolrows");
  if (!box || SERVER) return;
  box.innerHTML = !loaded
    ? `<span class="st-hint">${esc(loadErr || T("Проверяю инструменты…", "Checking the tools…"))}</span>`
    : tools.map(row).join("");
  $("tooladd").hidden = adding;
  $("toolform").hidden = !adding;
  const err = $("toolerr");
  err.hidden = !formErr;
  err.textContent = formErr ? formErr.text : "";
  for (const id of FORM) $(id).setAttribute("aria-invalid", formErr && formErr.field && $(id).dataset.field === formErr.field ? "true" : "false");
  $("toolsave").disabled = formBusy || !$("stcliname").value.trim() || !$("stclicmd").value.trim();
  $("toolsave").textContent = formBusy ? T("Проверяю…", "Checking…") : T("Добавить и проверить", "Add and check");
}

function apply(d) {
  if (!d || !Array.isArray(d.tools)) return;
  tools = d.tools;
  loaded = true;
  loadErr = "";
  paintTools();
}

// The card: when the settings tab opens (tabs.js) and after each action
export async function loadTools(refresh) {
  if (SERVER || loading) return;
  loading = true;
  if (!loaded) paintTools();
  try { apply(await postAction({ action: "get_tools", refresh: !!refresh })); }
  catch (e) { if (!e.silent && !loaded) { loadErr = T("Не удалось проверить инструменты: ", "Could not check the tools: ") + e.message; paintTools(); } }
  finally { loading = false; }
}

async function run(body, id) {
  if (id) { checking.add(id); paintTools(); }
  try { apply(await postAction(body)); }
  catch (e) { if (!e.silent) toastErr(e.message); }
  finally { if (id) { checking.delete(id); paintTools(); } }
}

async function act(a, id) {
  const t = tools.find(x => x.id === id);
  if (a === "check") return run({ action: "check_tool", id }, id);
  if (a === "models") return run({ action: "refresh_tool_models", id }, id);
  if (a === "enable" || a === "disable") return run({ action: "set_tool", id, enabled: a === "enable" });
  if (a === "copy") {
    const text = id === "plugin" ? PLUGIN_INSTALL : t && t.install;
    try { await navigator.clipboard.writeText(text || ""); } catch (e) { return toastErr(T("Не удалось скопировать", "Could not copy")); }
    copied = id; paintTools();
    setTimeout(() => { if (copied === id) { copied = ""; paintTools(); } }, 1500);
    return;
  }
  if (a === "login") {
    try {
      await postAction({ action: "tool_login", id });
      loginWait = id;
      toast(T(`Открыл терминал входа ${t ? t.name : id}`, `Opened the sign-in terminal of ${t ? t.name : id}`));
    } catch (e) { if (!e.silent) toastErr(e.message); }
    return;
  }
  if (a === "remove") {
    const ok = await dialog({ title: T(`Удалить ${t ? t.name : id}?`, `Remove ${t ? t.name : id}?`), ok: T("Удалить", "Remove"), danger: true,
      body: `<p>${esc(T("aiflow перестанет его запускать. Добавить его снова можно кнопкой «Добавить другой CLI».", "aiflow stops starting it. You can add it again with “Add another CLI”."))}</p>` });
    if (ok) return run({ action: "remove_tool", id });
    return;
  }
  if (a === "plugin" || a === "plugin-install") {
    if (plugBusy[id]) return;
    const install = a === "plugin-install";
    plugBusy[id] = true; delete plugMsg[id]; paintTools();
    try {
      const d = await postAction({ action: install ? "install_plugin" : "update_plugin", harness: harnessOf(id) });
      plugMsg[id] = { done: install ? T("установлен", "installed") : T("обновлён", "updated"), text: d.output || "" };
      // the version of the plugin: one forced check of this row
      checking.add(id);
      apply(await postAction({ action: "check_tool", id }));
    } catch (e) { if (e.silent) delete plugMsg[id]; else plugMsg[id] = { err: true, text: e.message }; }
    finally { delete plugBusy[id]; checking.delete(id); paintTools(); }
  }
}

function closeForm() {
  adding = false; formErr = null;
  for (const id of FORM) $(id).value = "";
  paintTools();
}

async function addTool() {
  if (formBusy) return;
  formBusy = true; formErr = null; paintTools();
  try {
    const d = await postAction({ action: "add_tool", name: $("stcliname").value, run: $("stclicmd").value, models: $("stclimodels").value,
      resume: $("stcliresume").value, session_re: $("stclisession").value });
    formBusy = false;
    apply(d);
    closeForm();
  } catch (e) {
    formBusy = false;
    if (!e.silent) formErr = { text: e.message, field: e.data && e.data.field };
    paintTools();
  }
}

// ---------- the wizard: the first open of the local panel ----------
// Once per page: while the service says setup_done false. «Подключить выбранные» and «Позже» both end it.
export async function toolsWizard() {
  if (SERVER || wizardTried) return;
  wizardTried = true;
  let d;
  try { d = await postAction({ action: "get_tools" }); } catch (e) { return; }
  apply(d);
  if (d.setup_done !== false) return;
  const found = tools.filter(t => !t.custom && t.state !== "missing");
  const body = found.length
    ? `<p class="tl-wtext">${esc(T("aiflow нашёл на этом компьютере CLI для сессий. Отметьте те, которыми он будет их запускать; выбор можно изменить в настройках, раздел «Инструменты».",
        "aiflow found CLIs for sessions on this computer. Tick the ones it will start sessions with; you can change the choice in Settings, section “Tools”."))}</p>`
      + `<div class="tl-wlist">${found.map(t => {
        const used = (t.used_by || []).length > 0;
        const on = used || t.state !== "off";
        return `<label class="st-check"><input type="checkbox" name="tl" value="${esc(t.id)}"${on ? " checked" : ""}${used ? " disabled" : ""}>`
          + `<span><b>${esc(t.name)}</b> <span class="st-muted">${esc(t.version ? T("версия ", "version ") + t.version : "")}${used ? esc(" · " + T("нужен ролям по умолчанию", "the default roles need it")) : ""}</span></span></label>`;
      }).join("")}</div>`
    : `<p class="tl-wtext">${esc(T("aiflow не нашёл ни одного CLI для сессий. Установите хотя бы Claude Code и откройте панель снова:", "aiflow found no CLI for sessions. Install at least Claude Code and open the panel again:"))}</p>`
      + tools.filter(t => !t.custom && t.install).slice(0, 2).map(t => `<div class="tl-install"><b>${esc(t.name)}</b><code class="tl-code">${esc(t.install)}</code></div>`).join("");
  const res = await dialog({
    title: T("Инструменты для сессий", "Tools for sessions"), cls: "tl-wiz", body,
    ok: T("Подключить выбранные", "Enable the selected"), cancel: T("Позже", "Later"), okDisabled: !found.length,
    read: async (form) => {
      const enable = [...form.querySelectorAll('input[name="tl"]')].filter(x => x.checked).map(x => x.value);
      try { apply(await postAction({ action: "finish_tools_setup", enable })); return true; }
      catch (e) { return { error: e.message }; }
    },
  });
  // «Позже», Esc or a click past the window: the wizard does not come back; the tools keep their defaults
  if (res === null) {
    try { apply(await postAction({ action: "finish_tools_setup" })); } catch (e) { /* the next open asks again */ }
  }
}

export function initTools() {
  if (SERVER) return;
  $("toolrows").addEventListener("click", e => {
    const b = e.target.closest("[data-tl-act]");
    if (b && !b.disabled) act(b.dataset.tlAct, b.dataset.id);
  });
  $("tooladd").addEventListener("click", () => { adding = true; paintTools(); $("stcliname").focus(); });
  $("toolcancel").addEventListener("click", closeForm);
  $("toolsave").addEventListener("click", addTool);
  for (const id of FORM) $(id).addEventListener("input", () => { if (formErr) formErr = null; paintTools(); });
  // back from the sign-in terminal: check the sign-in by itself
  window.addEventListener("focus", () => {
    if (!loginWait) return;
    const id = loginWait;
    loginWait = "";
    act("check", id);
  });
  paintTools();
}
