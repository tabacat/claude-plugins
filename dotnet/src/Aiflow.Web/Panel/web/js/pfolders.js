// Подключённые папки в окне настроек проекта (макет ProjectSettings, раздел «Папки»): разметка карточек и формы,
// проверка формы, строка задания. Состояние окна (cur, форма, сообщения) держит psettings.js.
import { CLOSE, DESKTOP, FOLDER, LOC, T, esc, pl, plRu } from "./core.js";

export const ROLES = [["planner", "планировщик", "planner"], ["worker", "исполнитель", "worker"], ["reviewer", "ревьюер", "reviewer"]];
// ключи — в порядке службы: правка, возвращённая к исходному, не считается изменением
export const canon = (d) => ({ path: String(d.path ?? ""), label: String(d.label ?? ""), description: String(d.description ?? ""),
  access: d.access === "write" ? "write" : "read", roles: ROLES.map(r => r[0]).filter(r => (d.roles || []).includes(r)) });
export const normPath = (s) => String(s || "").trim().replace(/[\\/]+$/, "").toLowerCase();
export const newDraft = () => ({ path: "", label: "", description: "", access: "read", roles: ROLES.map(r => r[0]) });
export const stateOf = (list, path) => list.find(x => x.path && normPath(x.path) === normPath(path));
const canPick = () => DESKTOP && window.aiflowDesktop && typeof window.aiflowDesktop.pickFolder === "function";
const roleNames = (roles) => ROLES.filter(r => roles.includes(r[0])).map(r => T(r[1], r[2])).join(", ") || T("никто", "nobody");
const OPENED = () => T("· открыта в проводнике", "· opened in the file explorer");
export { OPENED as openedText };

function whenText(iso) {
  const d = new Date(iso);
  if (isNaN(d)) return "";
  return d.toLocaleDateString(LOC(), { day: "numeric", month: "short" }).replace(/\.$/, "") + T(" в ", " at ") + d.toLocaleTimeString(LOC(), { hour: "2-digit", minute: "2-digit" });
}

// st — запись папки из состояния службы (нет — путь ещё не сохранён)
function diskStatus(st) {
  if (!st) return { kind: "none", text: T("Проверится после сохранения", "Will be checked after saving") };
  if (st.status === "missing") return { kind: "miss", text: T("Не найдена на этом компьютере — задачи идут без неё", "Not found on this computer — tasks go without it") };
  const n = Number(st.files) || 0;
  const files = st.files_capped ? T("10 000+ файлов", "10,000+ files") : `${n.toLocaleString(LOC())} ${T(plRu(n, "файл", "файла", "файлов"), pl(n, "file", "files"))}`;
  const when = st.modified ? whenText(st.modified) : "";
  return { kind: "ok", text: `${T("Найдена", "Found")} · ${files}${when ? ` · ${T("изменена ", "modified ")}${when}` : ""}` };
}

export function cardHtml(d, i, st, opened) {
  const s = diskStatus(st), miss = s.kind === "miss", write = d.access === "write";
  const acc = write ? T("чтение и запись", "read and write") : T("только чтение", "read-only");
  return `<div class="ps-fc${miss ? " miss" : ""}" data-fcard="${i}"><div class="ps-fc1">${FOLDER}<span class="ps-fcl">${esc(d.label)}</span>`
    + `<span class="ps-acc${write ? " w" : ""}">${esc(acc)}</span><span class="ps-fcr">${T("получают: ", "receive: ")}${esc(roleNames(d.roles))}</span>`
    + `<span class="ps-fca"><button type="button" class="ps-b" data-fopen="${i}"${s.kind === "ok" ? "" : " disabled"} aria-label="${esc(T("Открыть папку " + d.label + " в проводнике", "Open the folder " + d.label + " in the file explorer"))}">${T("Открыть", "Open")}</button>`
    + `<button type="button" class="ps-b" data-fedit="${i}" aria-label="${esc(T("Изменить папку " + d.label, "Edit the folder " + d.label))}">${T("Изменить", "Edit")}</button>`
    + `<button type="button" class="ps-rm" data-fdel="${i}" title="${T("Отключить папку", "Detach the folder")}" aria-label="${esc(T("Отключить папку " + d.label, "Detach the folder " + d.label))}">${CLOSE}</button></span></div>`
    + `<code class="ps-fcp">${esc(d.path)}</code>` + (d.description ? `<div class="ps-fcd">${esc(d.description)}</div>` : "")
    + `<div class="ps-fcs"><span class="ps-fdot ${s.kind}" aria-hidden="true"></span><span class="ps-fst${miss ? " miss" : ""}">${esc(s.text)}</span>`
    + (miss ? `<button type="button" class="ps-b link" data-fedit="${i}">${T("Указать другой путь", "Set another path")}</button>` : "")
    + `<span class="ps-fop" role="status" data-fop="${esc(normPath(d.path))}">${opened && opened === normPath(d.path) ? OPENED() : ""}</span></div></div>`;
}

// первая причина, по которой форма не принимается, — в порядке макета; list — подключённые папки, idx — правимая
export function formProblem(dr, idx, list) {
  const path = dr.path.trim(), label = dr.label.trim();
  if (!path) return T("Укажите путь", "Enter a path");
  if (!label) return T("Дайте папке метку", "Give the folder a label");
  if (list.some((x, k) => k !== idx && normPath(x.path) === normPath(path))) return T("Эта папка уже подключена", "This folder is already attached");
  if (!dr.roles.length) return T("Выберите, кто получает папку", "Choose who receives the folder");
  return "";
}

// как строку увидит сессия (английский: так её собирает служба)
export function previewText(dr) {
  const desc = dr.description.trim();
  return "Folders attached to the project, outside the working copy — read them when relevant:\n"
    + `- ${dr.label.trim() || "<label>"} — ${dr.path.trim() || "<path>"} (${dr.access === "write" ? "read and write" : "read-only"})${desc ? ": " + desc : ""}`;
}

export function formHtml(fform, list) {
  const dr = fform.draft, isNew = fform.idx === "new", cur0 = isNew ? null : list[fform.idx], problem = formProblem(dr, fform.idx, list);
  const nm = cur0 ? cur0.label : "";
  const row = (name, body, top) => `<div class="ps-fr${top ? " top" : ""}"><span class="ps-fk">${name}</span>${body}</div>`;
  const seg = (attr, v, on, label, role) => `<button type="button" class="ps-seg"${role ? ` role="radio" aria-checked="${on}"` : ` aria-pressed="${on}"`} ${attr}="${v}">${label}</button>`;
  return `<div class="ps-ff" role="group" aria-label="${esc(isNew ? T("Новая папка", "New folder") : T("Изменить папку " + nm, "Edit the folder " + nm))}">`
    + `<div class="ps-ft">${esc(isNew ? T("Подключить папку", "Attach a folder") : T(`Папка «${nm}»`, `Folder “${nm}”`))}</div>`
    + row(T("Путь", "Path"), `<input type="text" class="ps-in mono ps-fpath" data-fp="path" value="${esc(dr.path)}" placeholder="${esc(T("C:\\папка или ~/папка", "C:\\folder or ~/folder"))}" aria-label="${esc(T("Путь к папке", "Folder path"))}" spellcheck="false" autocomplete="off">`
      + (canPick() ? `<button type="button" class="ps-b" data-fbrowse>${T("Выбрать…", "Choose…")}</button>` : ""))
    + row(T("Метка", "Label"), `<input type="text" class="ps-in ps-flabel" data-fp="label" value="${esc(dr.label)}" placeholder="${esc(T("например: UI", "for example: UI"))}" aria-label="${esc(T("Метка папки", "Folder label"))}" spellcheck="false" autocomplete="off">`
      + `<span class="ps-fhint">${T("Коротко: так папка подписана на странице проекта и в задачах.", "Short: this is how the folder is named on the project page and in tasks.")}</span>`)
    + row(T("Описание", "Description"), `<textarea class="ps-in ps-ta" data-fp="description" rows="2" placeholder="${esc(T("Что в папке и когда сессии к ней обращаться", "What is in the folder and when sessions should look at it"))}" aria-label="${esc(T("Описание папки", "Folder description"))}">${esc(dr.description)}</textarea>`, true)
    + row(T("Доступ", "Access"), `<div class="ps-segs" role="radiogroup" aria-label="${esc(T("Доступ сессий к папке", "Session access to the folder"))}">`
      + seg("data-facc", "read", dr.access === "read", T("Только чтение", "Read-only"), true) + seg("data-facc", "write", dr.access === "write", T("Чтение и запись", "Read and write"), true) + `</div>`)
    + row(T("Кто получает", "Receives"), `<div class="ps-segs" role="group" aria-label="${esc(T("Какие сессии получают папку", "Which sessions receive the folder"))}">`
      + ROLES.map(r => seg("data-frole", r[0], dr.roles.includes(r[0]), T(r[1], r[2]), false)).join("") + `</div>`)
    + `<div class="ps-fprev"><div class="ps-fpl">${T("Так сессия увидит папку в задании", "This is how the session sees the folder in its task")}</div><code data-fprev>${esc(previewText(dr))}</code></div>`
    + `<div class="ps-fr acts"><button type="button" class="ps-b pri" data-fsave${problem ? " disabled" : ""}>${isNew ? T("Подключить", "Attach") : T("Сохранить", "Save")}</button>`
    + `<button type="button" class="ps-b" data-fcancel>${T("Отмена", "Cancel")}</button><span class="ps-fprob" data-fprob>${esc(problem)}</span></div></div>`;
}
