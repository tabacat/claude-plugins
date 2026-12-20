// Окно настроек проекта (макет ProjectSettings v2.4): все опции .aiflow/config.json по разделам.
// Опции, их тексты и умолчания даёт служба (get_project_config); правки копятся в окне и уходят одним
// set_project_config — только изменённые ключи; «Сбросить» + «Сохранить» убирает ключ из файла.
// То же окно в режиме «по умолчанию для всех проектов» (макет DefaultSettings): файл службы ~/.aiflow/config.json,
// get_default_config / set_default_config; S.psKey тогда — DEFAULTS.
import { S } from "./state.js";
import { $, CLOSE, SERVER, T, esc, pl, plRu, pname, postAction, toastErr } from "./core.js";
import { dialog, project, trapTab } from "./dialogs.js";
import { load } from "./load.js";

const DOWN = `<svg viewBox="0 0 12 12" aria-hidden="true"><path d="M3 4.5l3 3 3-3" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round" stroke-linejoin="round"/></svg>`;
const CHECK = `<svg viewBox="0 0 16 16" aria-hidden="true"><path d="M3.5 8.5l3 3 6-7" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round"/></svg>`;
const MODEL_RE = /^[A-Za-z0-9][\w.\-]*\/[\w.:@+\-/]+$/;  // provider/model, как проверяет служба

let meta = null;          // ответ get_project_config: разделы, модели
let saved = {};           // ключ → {value, set}: что в файле
let cur = {};             // ключ → {value, set}: что показывает окно
let defs = {};            // ключ → встроенное умолчание
let errs = {};            // ключ → отказ службы
let sec = "gen", query = "", status = { kind: "" }, seq = 0, busy = false, pop = null, popQ = "";

export const DEFAULTS = "\u0000defaults";  // S.psKey окна умолчаний: не ключ проекта
const isDef = () => S.psKey === DEFAULTS;
const box = () => $("pset");
const J = (v) => JSON.stringify(v ?? null);
const keysOf = (f) => f.controls.map(c => c.key);
const isDirty = (k) => J(cur[k].value) !== J(saved[k].value) || cur[k].set !== saved[k].set;
const dirtyKeys = () => Object.keys(cur).filter(isDirty);
const nOpts = (n) => T(`${n} ${plRu(n, "опция", "опции", "опций")}`, `${n} ${pl(n, "option", "options")}`);
const fieldOf = (fid) => { const [s, i] = fid.split(":"); return meta.sections.find(x => x.id === s).fields[Number(i)]; };
const fidOfKey = (k) => {
  for (const s of meta.sections) {
    const i = s.fields.findIndex(f => keysOf(f).includes(k));
    if (i >= 0) return s.id + ":" + i;
  }
  return null;
};

function setValue(k, v) {
  // вернули умолчание ключу, которого в файле не было: в файл его не писать
  cur[k] = { value: v, set: !(J(v) === J(defs[k]) && !saved[k].set) };
  delete errs[k];
  status = { kind: "" };
}

// ---------- инструменты ролей: реестр CLI из models.tools (кэш детектора службы) ----------
const NAMES = { claude: "Claude Code", opencode: "opencode" };  // пока список инструментов не пришёл
// null — служба без реестра (сервер aiflow): инструмент показывается текстом; [] — кэш холодный, список догружается
const toolsList = () => meta && meta.models && Array.isArray(meta.models.tools) ? meta.models.tools : null;
const toolRow = (id) => (toolsList() || []).find(t => t.id === id) || null;
const toolName = (id) => { const t = toolRow(id); return t ? t.name : NAMES[id] || id; };
const isGone = (id) => { const l = toolsList(); return !!(l && l.length) && !toolRow(id); };  // нет такого CLI
function modelsOf(id) {
  if (id === "claude") return meta.claude_models.map(x => [x[0], x[1]]);
  const t = toolRow(id);
  const list = id === "opencode" && (meta.models.opencode || []).length ? meta.models.opencode : t ? t.models || [] : [];
  return list.map(x => [x, x]);
}
function effortsOf(id) {
  const t = toolRow(id);
  if (t) return t.efforts || null;
  return id === "claude" ? meta.efforts : null;
}
// строка роли: инструмент, модель, effort; инструмент роли — из окна (cur) или из умолчаний (defs)
function roleParts(f) {
  return { tc: f.controls.find(c => c.kind === "tool"), m: f.controls.find(c => c.kind === "model"), e: f.controls.find(c => c.kind === "effort") };
}
const curTool = (c) => String((c.tool_key && cur[c.tool_key] && cur[c.tool_key].value) || "claude");
const defTool = (c) => String((c.tool_key && defs[c.tool_key]) || "claude");
// пустая модель: у обязательной (роли сессий) — «выберите модель», иначе — модель самого инструмента
function modelLabel(id, v, required) {
  const own = T(`по умолчанию ${toolName(id)}`, `${toolName(id)} default`);
  if (id === "claude") { const m = meta.claude_models.find(x => x[0] === v); return m ? m[1] : v || (required ? T("выберите модель", "choose a model") : own); }
  return v || own;
}
function modelKnown(id, v) {
  if (id === "claude") return !!v;
  if (id !== "opencode") return true;
  const list = meta.models.opencode || [];
  return !v || !list.length || list.includes(v);
}
function hhmm(at) {
  const d = new Date(at);
  return isNaN(d) ? String(at) : d.toLocaleTimeString(T("ru-RU", "en-GB"), { hour: "2-digit", minute: "2-digit" });
}

// ---------- тексты значений: «по умолчанию: …» ----------
function valText(c, v) {
  switch (c.kind) {
    case "seg": { const ch = c.choices.find(x => J(x.value) === J(v)); return ch ? ch.label : String(v); }
    case "bool": return (v ? T("Включено", "On") : T("Выключено", "Off")).toLowerCase();
    case "num": return c.unit ? `${v} ${c.unit}` : String(v);
    case "list": return v && v.length ? T(`${v.length} ${plRu(v.length, "строка", "строки", "строк")}`, `${v.length} ${pl(v.length, "line", "lines")}`) : T("пусто", "empty");
    case "model": return modelLabel(defTool(c), v, c.required);
    case "effort": return "effort " + (v || T("по умолчанию", "default"));
    case "tool": return toolName(String(v || "claude"));
    default: return v === "" || v == null ? T("пусто", "empty") : String(v);
  }
}
function defText(f) {
  if (f.kind !== "role") return f.controls.map(c => valText(c, defs[c.key])).join(" · ");
  // инструмент назван первым: пустая модель — просто «модель по умолчанию»; effort — если инструмент его даёт
  const { m, e } = roleParts(f), id = defTool(m);
  const parts = [toolName(id), defs[m.key] ? modelLabel(id, defs[m.key]) : T("модель по умолчанию", "default model")];
  if (e && effortsOf(id)) parts.push(valText(e, defs[e.key]));
  return parts.join(" · ");
}

// ---------- разметка ----------
function navHtml() {
  const q = query.trim();
  return meta.sections.map(s => {
    const keys = s.fields.flatMap(keysOf), d = keys.filter(isDirty).length;
    return `<button type="button" class="ps-nav" data-sec="${esc(s.id)}"${!q && s.id === sec ? ' aria-current="true"' : ""}><span class="l">${esc(s.title)}</span>`
      + (d ? `<span class="dot" role="img" aria-label="${T("изменено: ", "changed: ")}${d}"></span>` : "")
      + `<span class="n">${keys.length}</span></button>`;
  }).join("");
}

function headHtml(f, fid) {
  const changed = keysOf(f).some(k => J(cur[k].value) !== J(defs[k]));
  return `<div class="ps-fh"><span class="ps-lbl" id="psl-${fid}">${esc(f.label)}</span>`
    + (changed ? `<span class="ps-nd"><span class="dot" aria-hidden="true"></span>${isDef() ? T("не как в aiflow", "not as in aiflow") : T("не по умолчанию", "not default")}</span>`
      + `<button type="button" class="ps-b link" data-reset="${fid}" aria-label="${esc(T(`Сбросить «${f.label}» к значению по умолчанию`, `Reset “${f.label}” to the default`))}">${T("Сбросить", "Reset")}</button>`
      + `<span class="ps-def">${T("по умолчанию: ", "default: ")}${esc(defText(f))}</span>` : "")
    + `<code class="ps-keys">${keysOf(f).map(esc).join(" · ")}</code></div>`;
}

function errHtml(f) {
  const list = f.controls.filter(c => errs[c.key]);
  return list.map(c => `<p class="ps-err" role="alert">${esc((f.controls.length > 1 ? c.key + ": " : "") + errs[c.key])}</p>`).join("");
}

function segsHtml(c, v, label) {
  return `<div class="ps-segs" role="radiogroup" aria-label="${esc(label)}">` + c.choices.map(ch => {
    const on = J(ch.value) === J(v);
    return `<button type="button" class="ps-seg" role="radio" aria-checked="${on}" tabindex="${on ? 0 : -1}" data-k="${esc(c.key)}" data-v="${esc(J(ch.value))}">${esc(ch.label)}</button>`;
  }).join("") + `</div>`;
}

function ctlHtml(c, f) {
  const v = cur[c.key].value, label = f.label + (c.cap ? " — " + c.cap : "");
  const cap = c.cap ? `<span class="ps-cap">${esc(c.cap)}</span>` : "";
  switch (c.kind) {
    case "seg": return `<div class="ps-w">${cap}${segsHtml(c, v, label)}</div>`;
    case "num": return `<div class="ps-w">${cap}<input type="number" class="ps-in num${String(v ?? "").length > 4 ? " wide" : ""}" data-k="${esc(c.key)}" step="1" min="${c.min}" value="${esc(v)}" aria-label="${esc(label)}">`
      + (c.unit ? `<span class="ps-unit">${esc(c.unit)}</span>` : "") + `</div>`;
    case "bool": return `<div class="ps-w"><button type="button" class="ps-sw" role="switch" aria-checked="${!!v}" data-k="${esc(c.key)}" aria-label="${esc(label)}"><span></span></button>`
      + `<span class="ps-swl">${v ? T("Включено", "On") : T("Выключено", "Off")}</span></div>`;
    default: return `<div class="ps-w txt" data-w="${c.width}">${cap}<input type="text" class="ps-in${c.mono ? " mono" : ""}" data-k="${esc(c.key)}" value="${esc(v)}"`
      + ` placeholder="${esc(c.placeholder)}" maxlength="${c.max}" spellcheck="false" autocomplete="off" aria-label="${esc(label)}"></div>`;
  }
}

function popItems(c) {
  const id = curTool(c), oc = id === "opencode", v = cur[c.key].value;
  const items = [...(c.required ? [] : [["", modelLabel(id, "")]]), ...modelsOf(id)];
  if (v && !items.some(x => x[0] === v)) items.push([v, v]);  // значение из файла, которого нет в списке, не теряется
  const q = popQ.trim().toLowerCase();
  const shown = q ? items.filter(x => x[0] && (x[0].toLowerCase().includes(q) || x[1].toLowerCase().includes(q))) : items;
  let html = "", group = null;
  for (const [mid, label] of shown) {
    // opencode: группа — провайдер до первой «/»; модель без «/» — в группе «opencode»
    const g = oc && mid ? (mid.includes("/") ? mid.split("/")[0] : "opencode") : "";
    if (g !== group && g) html += `<div class="ps-grp" role="presentation">${esc(g)}</div>`;
    group = g;
    const sel = mid === v;
    html += `<button type="button" class="ps-opt${sel ? " sel" : ""}${id !== "claude" && mid ? " mono" : ""}" role="option" aria-selected="${sel}" data-pick="${esc(mid)}" data-pk="${esc(c.key)}"><span>${esc(label)}</span>${sel ? CHECK : ""}</button>`;
  }
  if (!shown.length) {
    const typed = popQ.trim();
    html += `<p class="ps-none">${esc(T(`Нет моделей по запросу «${typed}»`, `No models match “${typed}”`))}</p>`;
    // список неполон или недоступен: модель можно вписать (у opencode — в виде provider/model)
    if (id !== "claude" && typed && (!oc || MODEL_RE.test(typed)))
      html += `<button type="button" class="ps-opt" role="option" aria-selected="false" data-pick="${esc(typed)}" data-pk="${esc(c.key)}"><span>${esc(T(`Взять «${typed}»`, `Use “${typed}”`))}</span></button>`;
  }
  return html;
}

function popHtml(c) {
  const id = curTool(c), t = toolRow(id), name = toolName(id);
  const err = id === "opencode" && meta.models.opencode_error || t && t.models_error;
  const note = err ? T("Список моделей недоступен: ", "Model list unavailable: ") + err
    : T(`Модели, доступные в ${name} на этом компьютере`, `Models available in ${name} on this computer`)
      + (t && t.models_at && id !== "claude" ? T(" · обновлено в ", " · updated at ") + hhmm(t.models_at) : "");
  const search = id === "opencode" || modelsOf(id).length > 8;
  return `<div class="ps-pop">` + (search ? `<input type="search" class="ps-in" data-popq value="${esc(popQ)}" placeholder="${esc(T("Найти модель или провайдера", "Find a model or provider"))}" aria-label="${esc(T("Найти модель", "Find a model"))}" spellcheck="false" autocomplete="off">` : "")
    + `<div class="ps-lb" role="listbox" aria-label="${esc(T("Модели", "Models"))}">${popItems(c)}</div><p class="ps-pnote">${esc(note)}</p></div>`;
}

// сегменты инструмента: подключённые; не подключённые и недоступные роли — неактивны, причина в подписи и подсказке
function toolSegsHtml(f, tc, id) {
  const label = f.label + " — " + T("инструмент", "tool"), list = toolsList();
  if (!tc || !list || !list.length)  // сервер aiflow или список ещё не пришёл: сохранённый инструмент текстом
    return `<div class="ps-segs" role="radiogroup" aria-label="${esc(label)}"><button type="button" class="ps-seg" role="radio" aria-checked="true">${esc(toolName(id))}</button></div>`;
  const seg = (v, text, on, off, title, cls = "") =>
    `<button type="button" class="ps-seg${off ? " off" : ""}${cls}" role="radio" aria-checked="${on}" aria-disabled="${off}" tabindex="${on ? 0 : -1}"`
    + ` title="${esc(title)}" data-tool="${esc(tc.key)}" data-v="${esc(v)}">${esc(text)}</button>`;
  const items = list.map(t => {
    const ok = t.state === "ok", soon = ok && tc.session && !t.session;
    const title = !ok ? T(`${t.name}: ${t.why}. Подключите в настройках aiflow → «Инструменты»`, `${t.name}: ${t.why}. Connect it in aiflow settings → “Tools”`)
      : soon ? T(`${t.name}: появится с запуском сессий на других CLI`, `${t.name}: comes with sessions on other CLIs`) : t.name;
    return seg(t.id, ok ? t.name : `${t.name} · ${t.why}`, t.id === id, !ok || soon, title);
  });
  if (!toolRow(id)) items.push(seg(id, `${id} · ${T("нет такого CLI", "no such CLI")}`, true, true,
    T(`${id}: такого CLI нет в настройках aiflow → «Инструменты»`, `${id}: no such CLI in aiflow settings → “Tools”`), " gone"));
  return `<div class="ps-segs" role="radiogroup" aria-label="${esc(label)}">${items.join("")}</div>`;
}

function roleHtml(f) {
  const { tc, m, e } = roleParts(f), id = curTool(m), name = toolName(id), t = toolRow(id), list = toolsList();
  const v = cur[m.key].value, efforts = effortsOf(id), mlabel = f.label + " — " + T("модель", "model");
  const effort = e && efforts ? `<div class="ps-w"><span class="ps-rc">effort</span>${segsHtml({ key: e.key, choices: [{ value: "", label: T("по умолчанию", "default") }, ...efforts.map(x => ({ value: x, label: x }))] }, cur[e.key].value, f.label + " — effort")}</div>`
    : `<span class="ps-noeff">${esc(isGone(id) ? T("нет такого CLI", "no such CLI") : T(`effort у ${name} не настраивается`, `${name} has no effort setting`))}</span>`;
  // нет списка моделей у инструмента: модель вписывается рукой
  const manual = id !== "claude" && id !== "opencode" && !modelsOf(id).length;
  const model = manual
    ? `<input type="text" class="ps-in mono ps-mi" data-k="${esc(m.key)}" value="${esc(v)}" placeholder="${esc(modelLabel(id, "", m.required))}" maxlength="200" spellcheck="false" autocomplete="off" aria-label="${esc(mlabel)}">`
    : `<button type="button" class="ps-dd${id !== "claude" ? " mono" : ""}${modelKnown(id, v) ? "" : " warn"}" data-model="${esc(m.key)}" aria-haspopup="listbox" aria-expanded="${pop === m.key}" aria-label="${esc(mlabel + ": " + modelLabel(id, v, m.required))}"><span>${esc(modelLabel(id, v, m.required))}</span>${DOWN}</button>`
      + (pop === m.key ? popHtml(m) : "");
  const merr = manual && t && t.models_error ? `<p class="ps-merr">${esc(T("Список моделей недоступен: ", "Model list unavailable: ") + t.models_error)}</p>` : "";
  const off = (list || []).filter(x => x.state !== "ok").map(x => x.name);
  const offNote = off.length ? `<p class="ps-off">${esc(off.length === 1
    ? T(`${off[0]} пока недоступен: подключите его в настройках aiflow, раздел «Инструменты».`, `${off[0]} is not available yet: connect it in aiflow settings, section “Tools”.`)
    : T(`${off.join(", ")} пока недоступны: подключите их в настройках aiflow, раздел «Инструменты».`, `${off.join(", ")} are not available yet: connect them in aiflow settings, section “Tools”.`))}</p>` : "";
  return `<div class="ps-role"><div class="ps-rl"><span class="ps-rc">${T("инструмент", "tool")}</span>${toolSegsHtml(f, tc, id)}</div>`
    + `<div class="ps-rl2"><div class="ps-mw"><span class="ps-rc">${T("модель", "model")}</span>${model}</div>${effort}</div>${merr}${offNote}</div>`;
}

function listHtml(f) {
  const c = f.controls[0], v = cur[c.key].value || [];
  const items = v.length ? `<ul class="ps-items${v.length > 8 ? " two" : ""}">` + v.map((x, i) =>
    `<li><code>${esc(x)}</code><button type="button" class="ps-rm" data-rm="${esc(c.key)}" data-i="${i}" aria-label="${esc(T("Удалить ", "Remove ") + x)}">${CLOSE}</button></li>`).join("") + `</ul>`
    : `<p class="ps-empty">${esc(c.empty)}</p>`;
  return `<div class="ps-list">${items}<div class="ps-add"><input type="text" class="ps-in mono" data-add="${esc(c.key)}" placeholder="${esc(c.placeholder)}" maxlength="${c.max}" spellcheck="false" autocomplete="off" aria-label="${esc(f.label)}">`
    + `<button type="button" class="ps-b" data-addbtn="${esc(c.key)}" disabled>${T("Добавить", "Add")}</button></div></div>`;
}

function fieldHtml(f, fid) {
  const body = f.kind === "role" ? roleHtml(f) : f.kind === "list" ? listHtml(f) : `<div class="ps-ctl">${f.controls.map(c => ctlHtml(c, f)).join("")}</div>`;
  return `<div class="ps-field" data-fid="${fid}">${headHtml(f, fid)}${body}${f.hint ? `<p class="ps-hint">${esc(f.hint)}</p>` : ""}${errHtml(f)}</div>`;
}

const match = (f, q) => (f.label + "\n" + f.hint + "\n" + keysOf(f).join("\n")).toLowerCase().includes(q);

function render() {
  if (!meta) return;
  const q = query.trim().toLowerCase();
  const shown = meta.sections.map(s => ({ s, fields: s.fields.map((f, i) => ({ f, fid: s.id + ":" + i })).filter(x => !q || match(x.f, q)) }))
    .filter(x => q ? x.fields.length : x.s.id === sec);
  const n = q ? shown.reduce((a, x) => a + x.fields.reduce((b, y) => b + y.f.controls.length, 0), 0) : Object.keys(cur).length;
  $("pssub").innerHTML = (isDef() ? T(`Файл службы <code>${esc(meta.file)}</code> · `, `Service file <code>${esc(meta.file)}</code> · `)
    : T(`Все опции файла <code>${esc(meta.file)}</code> · `, `All options of <code>${esc(meta.file)}</code> · `)) + esc(nOpts(n));
  $("psnav").innerHTML = navHtml();
  $("psbody").innerHTML = shown.length ? shown.map(x => `<section class="ps-sec" aria-labelledby="pss-${esc(x.s.id)}"><h3 id="pss-${esc(x.s.id)}">${esc(x.s.title)}</h3>`
    + (x.s.intro ? `<p class="ps-intro">${esc(x.s.intro)}</p>` : "") + `<div class="ps-card">${x.fields.map(y => fieldHtml(y.f, y.fid)).join("")}</div></section>`).join("")
    : `<div class="ps-nores"><p class="t">${esc(T(`Нет опций по запросу «${query.trim()}»`, `No options match “${query.trim()}”`))}</p>`
      + `<p class="n">${T("Ищется по названию, подсказке и ключу в конфиге, например <code>max_rounds</code>.", "Searched by name, hint and config key, for example <code>max_rounds</code>.")}</p>`
      + `<button type="button" class="ps-b" data-clearq>${T("Сбросить поиск", "Clear search")}</button></div>`;
  widths($("psbody"));
  foot();
}

// ширина текстовых полей — из описания опции (стили через CSSOM: атрибут style запрещён CSP)
function widths(root) {
  for (const el of root.querySelectorAll("[data-w]")) { el.style.flex = `1 1 ${el.dataset.w}px`; el.style.maxWidth = `${el.dataset.w}px`; }
}

function repaint(fid, focus) {
  const el = $("psbody").querySelector(`[data-fid="${fid}"]`);
  if (!el) return render();
  el.outerHTML = fieldHtml(fieldOf(fid), fid);
  const now = $("psbody").querySelector(`[data-fid="${fid}"]`);
  widths(now);
  $("psnav").innerHTML = navHtml();
  foot();
  const to = focus && now.querySelector(focus);
  if (to) to.focus();
}

// поле ввода не перерисовывается (курсор и выделение остаются): только строка заголовка, ошибки, меню и подвал
function refreshHead(fid) {
  const el = $("psbody").querySelector(`[data-fid="${fid}"]`);
  if (!el) return;
  const f = fieldOf(fid);
  el.querySelector(".ps-fh").outerHTML = headHtml(f, fid);
  for (const p of el.querySelectorAll(".ps-err")) p.remove();
  el.insertAdjacentHTML("beforeend", errHtml(f));
  $("psnav").innerHTML = navHtml();
  foot();
}

function foot() {
  const n = meta ? dirtyKeys().length : 0, st = $("psstatus");
  if (status.kind === "err") { st.className = "err"; st.textContent = status.text; }
  else if (n) { st.className = "dirty"; st.textContent = T("Не сохранено: ", "Not saved: ") + nOpts(n); }
  else if (status.kind === "saved") {
    st.className = "saved";
    st.textContent = isDef() ? T("Сохранено. Получат новые проекты и новые опции.", "Saved. New projects and new options get these values.")
      : T("Сохранено в .aiflow/config.json. Действует на сессии, запущенные после этого.", "Saved to .aiflow/config.json. Applies to sessions started after this.");
  }
  else { st.className = ""; st.textContent = meta ? T("Изменений нет", "No changes") : ""; }
  $("psundo").disabled = $("pssave").disabled = !n || busy;
}

// ---------- данные ----------
function fill(d, keep) {
  const was = cur;
  // подключённые папки правит свой редактор: окно их не показывает, не ищет и не считает
  const hidden = new Set(d.sections.flatMap(s => s.fields.filter(f => f.kind === "folders").flatMap(keysOf)));
  meta = { ...d, sections: d.sections.map(s => ({ ...s, fields: s.fields.filter(f => f.kind !== "folders") })) };
  meta.models = meta.models || {};  // старая нода без списков моделей
  saved = {}; cur = {}; defs = {};
  for (const o of d.options) {
    if (hidden.has(o.key)) continue;
    saved[o.key] = { value: o.value, set: !!o.is_set };
    defs[o.key] = o.default;
    cur[o.key] = keep && was[o.key] ? was[o.key] : { value: o.value, set: !!o.is_set };
  }
  if (!meta.sections.some(s => s.id === sec)) sec = meta.sections.length ? meta.sections[0].id : "";
  fetchTools();
}

// кэш детектора холодный (окно открыли с доски на свежей службе): get_tools в фоне, затем перерисовать строки ролей
async function fetchTools() {
  const list = toolsList();
  if (SERVER || !list || list.length) return;
  const key = S.psKey, was = meta;
  try {
    const d = await postAction({ action: "get_tools" });
    if (S.psKey !== key || meta !== was || !Array.isArray(d.tools)) return;
    meta.models.tools = d.tools.map(t => ({ id: t.id, name: t.name, state: t.state, why: t.why || "", models: t.models || [],
      models_at: t.models_at, models_error: t.models_error, efforts: t.efforts || null, session: !!t.session }));
    for (const el of [...$("psbody").querySelectorAll("[data-fid]")])
      if (fieldOf(el.dataset.fid).kind === "role") repaint(el.dataset.fid);
  } catch (e) { /* строки ролей остаются с инструментом текстом */ }
}

export function psTitle() {
  if (isDef()) { $("psttl").textContent = T("Настройки по умолчанию для всех проектов", "Defaults for all projects"); return; }
  const p = project(S.psKey);
  $("psttl").textContent = T("Настройки проекта", "Project settings") + (p ? " — " + pname(p) : "");
}

// запрос окна: проект или файл службы
const getReq = () => isDef() ? { action: "get_default_config" } : { action: "get_project_config", project: S.psKey };
const setReq = (value) => isDef() ? { action: "set_default_config", value } : { action: "set_project_config", project: S.psKey, value };

// keep — оставить несохранённые правки (перечитать тексты на новом языке)
export async function loadSettings(keep = true) {
  const key = S.psKey;
  if (!key) return;
  const my = ++seq;
  if (!meta) {
    $("pssub").textContent = "";
    $("psnav").innerHTML = "";
    $("psbody").innerHTML = `<p class="ps-msg" role="status">${T("Загрузка…", "Loading…")}</p>`;
    foot();
  }
  try {
    const d = await postAction(getReq());
    if (my !== seq || S.psKey !== key) return;
    fill(d, keep && !!meta);
    render();
  } catch (e) {
    if (my !== seq || S.psKey !== key) return;
    const text = e.silent ? "" : T("Не удалось загрузить настройки: ", "Could not load settings: ") + e.message;
    if (meta) { if (text) toastErr(text); return; }
    $("psbody").innerHTML = `<div class="ps-msg err" role="alert"><p>${esc(text)}</p><button type="button" class="ps-b" data-retry>${T("Повторить", "Retry")}</button></div>`;
  }
}

async function save() {
  const keys = dirtyKeys();
  if (!keys.length || busy) return;
  const set = {}, reset = [];
  for (const k of keys) { if (cur[k].set) set[k] = cur[k].value; else reset.push(k); }
  // список opencode models проверяет модель только у ревьюера на opencode
  const rm = set.reviewer_model, list = (meta.models && meta.models.opencode) || [];
  const rt = cur.reviewer_tool ? cur.reviewer_tool.value : "opencode";
  if (rt === "opencode" && rm && list.length && !list.includes(rm) && !await dialog({
    title: T("Модели нет в списке", "The model is not in the list"), ok: T("Сохранить всё равно", "Save anyway"),
    body: `<p>${T(`Модели «${esc(rm)}» нет в списке opencode models.`, `Model “${esc(rm)}” is not in the opencode models list.`)}</p>`,
  })) return;
  const key = S.psKey, my = seq;
  busy = true; foot();
  try {
    const d = await postAction(setReq({ set, reset }));  // value: сервер aiflow пересылает ноде только его
    if (my !== seq || S.psKey !== key) return;
    fill(d, false);
    errs = {}; status = { kind: "saved" }; pop = null;
    render();
    setTimeout(load, 300);
  } catch (e) {
    if (my !== seq || S.psKey !== key) return;
    errs = (e.data && e.data.fields) || {};
    const msg = e.silent ? "" : String(e.message || "");
    status = { kind: "err", text: msg.charAt(0).toUpperCase() + msg.slice(1) };
    // отказ в другом разделе: показать его
    const first = Object.keys(errs).map(fidOfKey).find(Boolean);
    if (first && !query.trim()) sec = first.split(":")[0];
    render();
  } finally { busy = false; foot(); }
}

function undo() {
  for (const k of Object.keys(saved)) cur[k] = { ...saved[k] };
  errs = {}; status = { kind: "" }; pop = null;
  render();
}

// ---------- открыть и закрыть ----------
const psKeys = (e) => {
  if ([...document.querySelectorAll(".scrim")].some(s => s !== box() && !s.hidden)) return;  // поверх — подтверждение: клавиши его
  if (e.key === "Escape") {
    e.preventDefault(); e.stopPropagation();
    if (pop) { const k = pop, fid = fidOfKey(k); pop = null; return repaint(fid, `[data-model="${CSS.escape(k)}"]`); }  // сначала — список моделей
    return closeProjSettings();
  }
  trapTab(e, box().firstElementChild);
};

export function openProjSettings(key) {
  const b = box();
  if (b.hidden) {
    document.addEventListener("keydown", psKeys, true);
    document.body.classList.add("modal-open");
  }
  S.psKey = key;
  $("psnote").hidden = !isDef();
  meta = null; saved = {}; cur = {}; defs = {}; errs = {};
  status = { kind: "" }; query = ""; pop = null; popQ = ""; sec = "gen"; busy = false;
  $("psq").value = "";
  psTitle();
  b.hidden = false;
  $("psclose").focus();
  loadSettings(false);
}

async function closeProjSettings() {
  const n = meta ? dirtyKeys().length : 0;
  if (n && !await dialog({
    title: T("Закрыть без сохранения?", "Close without saving?"), ok: T("Закрыть без сохранения", "Close without saving"),
    cancel: T("Вернуться", "Go back"), danger: true,
    body: `<p>${esc(T(`Не сохранено: ${nOpts(n)}. Эти изменения пропадут.`, `Not saved: ${nOpts(n)}. These changes will be lost.`))}</p>`,
  })) return;
  const key = S.psKey;
  box().hidden = true;
  S.psKey = null; meta = null; seq++;
  document.removeEventListener("keydown", psKeys, true);
  document.body.classList.remove("modal-open");
  // кнопка из доски могла быть перерисована, пока окно было открыто: ищем по ключу проекта
  const btn = key === DEFAULTS ? $("stdefbtn") : [...document.querySelectorAll("[data-psettings]")].find(b => b.dataset.psettings === key);
  if (btn) btn.focus();
}

function addItem(k) {
  const input = $("psbody").querySelector(`[data-add="${CSS.escape(k)}"]`), v = input ? input.value.trim() : "";
  if (!v) return;
  const list = [...(cur[k].value || [])];
  if (!list.includes(v)) list.push(v);  // повтор не добавляется
  setValue(k, list);
  repaint(fidOfKey(k), `[data-add="${CSS.escape(k)}"]`);
}

export function initProjSettings() {
  const b = box();
  b.addEventListener("mousedown", e => { if (e.target === b) closeProjSettings(); });
  $("psclose").addEventListener("click", closeProjSettings);
  $("psundo").addEventListener("click", undo);
  $("pssave").addEventListener("click", save);
  $("psq").addEventListener("input", () => { query = $("psq").value; pop = null; render(); $("psbody").scrollTop = 0; });

  b.addEventListener("click", e => {
    const t = e.target;
    if (pop && !t.closest(".ps-mw")) { const fid = fidOfKey(pop); pop = null; repaint(fid); }  // щелчок мимо списка моделей
    const el = t.closest("button");
    if (!el || el.disabled || !meta && !el.matches("[data-retry]")) return;
    const fid = el.closest("[data-fid]") && el.closest("[data-fid]").dataset.fid;
    if (el.matches("[data-retry]")) return loadSettings(false);
    if (el.matches("[data-sec]")) {
      sec = el.dataset.sec; query = ""; $("psq").value = ""; pop = null;
      render(); $("psbody").scrollTop = 0;
      const nav = $("psnav").querySelector(`[data-sec="${CSS.escape(sec)}"]`);
      if (nav) nav.focus();
      return;
    }
    if (el.matches("[data-clearq]")) { query = ""; $("psq").value = ""; render(); return $("psq").focus(); }
    if (el.matches("[data-reset]")) {
      for (const k of keysOf(fieldOf(fid))) { cur[k] = { value: defs[k], set: false }; delete errs[k]; }
      status = { kind: "" };
      return repaint(fid, "input, .ps-seg[aria-checked=true][data-k], .ps-sw, .ps-dd");
    }
    if (el.matches(".ps-seg[data-tool]")) {
      // другой инструмент: модель — первая из его списка (нет списка — пусто), effort — по умолчанию
      const k = el.dataset.tool, id = el.dataset.v;
      if (el.getAttribute("aria-disabled") === "true" || cur[k].value === id) return;
      const { m, e } = roleParts(fieldOf(fid)), first = modelsOf(id)[0];
      setValue(k, id);
      if (m) setValue(m.key, first ? first[0] : "");
      if (e) setValue(e.key, "");
      pop = null;
      return repaint(fid, `.ps-seg[data-tool="${CSS.escape(k)}"][aria-checked=true]`);
    }
    if (el.matches(".ps-seg[data-k]")) {
      setValue(el.dataset.k, JSON.parse(el.dataset.v));
      return repaint(fid, `.ps-seg[data-k="${CSS.escape(el.dataset.k)}"][aria-checked=true]`);
    }
    if (el.matches(".ps-sw")) {
      setValue(el.dataset.k, !cur[el.dataset.k].value);
      return repaint(fid, `.ps-sw[data-k="${CSS.escape(el.dataset.k)}"]`);
    }
    if (el.matches("[data-model]")) {
      const k = el.dataset.model;
      pop = pop === k ? null : k; popQ = "";
      repaint(fid, pop ? "[data-popq], .ps-opt.sel, .ps-opt" : `[data-model="${CSS.escape(k)}"]`);
      const p = pop && $("psbody").querySelector(".ps-pop");
      if (p) p.scrollIntoView({ block: "nearest" });  // список у нижнего края не прячется под прокруткой
      return;
    }
    if (el.matches("[data-pick]")) {
      const k = el.dataset.pk;
      setValue(k, el.dataset.pick); pop = null;
      return repaint(fid, `[data-model="${CSS.escape(k)}"]`);
    }
    if (el.matches("[data-rm]")) {
      const k = el.dataset.rm, list = [...(cur[k].value || [])];
      list.splice(Number(el.dataset.i), 1);
      setValue(k, list);
      return repaint(fid, `[data-add="${CSS.escape(k)}"]`);
    }
    if (el.matches("[data-addbtn]")) addItem(el.dataset.addbtn);
  });

  $("psbody").addEventListener("input", e => {
    const t = e.target, fid = t.closest("[data-fid]") && t.closest("[data-fid]").dataset.fid;
    if (!meta || !fid) return;
    if (t.matches("[data-popq]")) { popQ = t.value; t.parentElement.querySelector(".ps-lb").innerHTML = popItems(fieldOf(fid).controls.find(c => c.key === pop)); return; }
    if (t.matches("[data-add]")) { $("psbody").querySelector(`[data-addbtn="${CSS.escape(t.dataset.add)}"]`).disabled = !t.value.trim(); return; }
    if (!t.matches("input[data-k]")) return;
    const k = t.dataset.k;
    if (t.type === "number") {
      const n = Number(t.value);
      setValue(k, t.value.trim() !== "" && Number.isInteger(n) ? n : t.value);  // не число — служба откажет по полю
    } else setValue(k, t.value);
    refreshHead(fid);
  });

  $("psbody").addEventListener("keydown", e => {
    const t = e.target;
    if (t.matches("[data-add]") && e.key === "Enter") { e.preventDefault(); return addItem(t.dataset.add); }
    // радиогруппа и список моделей: стрелки
    const arrows = ["ArrowDown", "ArrowUp", "ArrowLeft", "ArrowRight"];
    if (!arrows.includes(e.key)) return;
    const fwd = e.key === "ArrowDown" || e.key === "ArrowRight";
    if (t.matches(".ps-seg[data-k]")) {
      const all = [...t.parentElement.querySelectorAll(".ps-seg")], i = all.indexOf(t);
      e.preventDefault();
      all[(i + (fwd ? 1 : all.length - 1)) % all.length].click();
      return;
    }
    if (t.matches(".ps-seg[data-tool]")) {  // инструмент: стрелки — по доступным
      const all = [...t.parentElement.querySelectorAll('.ps-seg[aria-disabled="false"]')], i = all.indexOf(t);
      e.preventDefault();
      if (all.length) all[i < 0 ? 0 : (i + (fwd ? 1 : all.length - 1)) % all.length].click();
      return;
    }
    if (t.closest(".ps-pop") && (e.key === "ArrowDown" || e.key === "ArrowUp")) {
      const all = [...t.closest(".ps-pop").querySelectorAll(".ps-opt")];
      if (!all.length) return;
      e.preventDefault();
      const i = all.indexOf(t);
      all[i < 0 ? 0 : (i + (fwd ? 1 : all.length - 1)) % all.length].focus();
    }
  });
}
