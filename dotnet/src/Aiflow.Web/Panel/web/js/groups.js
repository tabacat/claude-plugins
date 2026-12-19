// Project groups in the «Проекты» column (design BoardSplit, left column): the group rows, drag-and-drop of a project
// by its grip, collapse and rename. The groups live on the machine (/api/state → project_groups); every change goes
// through the project_groups action, and its answer replaces the groups at once.
import { S } from "./state.js";
import { $, T, esc, pname, postAction, toastErr } from "./core.js";
import { groupCiChip } from "./ci.js";
import { render } from "./render.js";
import { projBar, setGroup } from "./columns.js";

// Groups are on when the state carries them (the remote panel does not) and the panel is online: actions would fail offline
export function groupsOn(s) { return Array.isArray(s && s.project_groups) && !document.body.classList.contains("is-off"); }
export function groupsOf(s) { return (s && Array.isArray(s.project_groups) && s.project_groups) || []; }
const groupOfKey = k => groupsOf(S.last).find(g => g.keys.includes(k));

// While a project is dragged or a group renamed, the list is not rebuilt: a new node would end the drag or drop the typing
let drag = null, renaming = null;
export function listBusy() { return !!drag || !!renaming; }

export function gripHTML(k) {
  return `<span class="pgrip" draggable="true" data-drag="${esc(k)}" aria-hidden="true" title="${T("Перетащите на другой проект, чтобы объединить в группу", "Drag onto another project to group them")}">`
    + `<svg viewBox="0 0 8 14" aria-hidden="true"><circle cx="2" cy="2.5" r="1.2"/><circle cx="6" cy="2.5" r="1.2"/><circle cx="2" cy="7" r="1.2"/><circle cx="6" cy="7" r="1.2"/><circle cx="2" cy="11.5" r="1.2"/><circle cx="6" cy="11.5" r="1.2"/></svg></span>`;
}

const GFOLDER = `<svg class="gico" viewBox="0 0 16 16" aria-hidden="true"><path d="M1.5 4.5a1 1 0 0 1 1-1h3.2l1.5 1.5h6.3a1 1 0 0 1 1 1v6.5a1 1 0 0 1-1 1h-11a1 1 0 0 1-1-1z" fill="none" stroke="currentColor" stroke-width="1.4" stroke-linejoin="round"/></svg>`;
const GCHEV = `<svg viewBox="0 0 12 12" aria-hidden="true"><path d="M4 2l4 4-4 4" fill="none" stroke="currentColor" stroke-width="1.7" stroke-linecap="round" stroke-linejoin="round"/></svg>`;

// The sub line of a collapsed group, by priority: red base branches, waiting for you, tasks and running ones, no tasks
function groupSub(ms, c) {
  const red = ms.filter(p => p.review_hold && !p.review_hold.rerun).map(pname);
  if (red.length) return ["fail", T(`${red.join(", ")}: ветка красная`, `${red.join(", ")}: the branch is red`)];
  if (c.needs) return ["wait", T(`ждут вас: ${c.needs} · задач: ${c.live}`, `waiting for you: ${c.needs} · tasks: ${c.live}`)];
  const run = c.run + c.goal;
  if (c.live) return ["", T(`задач: ${c.live}`, `tasks: ${c.live}`) + (run ? T(` · идут ${run}`, ` · ${run} running`) : "")];
  return ["none", T("задач нет", "no tasks")];
}

// A group row: the header (chevron, folder, name, count); collapsed — the summary of its projects (ms, in the list order;
// cs — their counts). sel: the group is selected, or it is collapsed and holds the selected project
export function groupRow(g, ms, cs, sel, drop) {
  const id = esc(g.id), name = esc(g.name), open = !g.collapsed;
  const c = { fail: 0, wait: 0, run: 0, goal: 0, rest: 0, live: 0, needs: 0 };
  for (const x of cs) for (const k in c) c[k] += x[k];
  const tog = open ? T(`Свернуть группу ${g.name}`, `Collapse group ${g.name}`) : T(`Развернуть группу ${g.name}`, `Expand group ${g.name}`);
  let body;
  if (open) {
    // раскрытая: подписи нет; строка для исхода перетаскивания появляется только над целью
    body = `<span class="psubrow gout" hidden><span class="psub"></span></span>`;
  } else {
    const sub = groupSub(ms, c), names = ms.map(pname).join(" · ");
    body = `<span class="psubrow"><span class="psub ${sub[0]}" title="${esc(sub[1])}">${esc(sub[1])}</span>${groupCiChip(ms)}</span>`
      + `<span class="gmem" title="${esc(names)}">${esc(names)}</span>${projBar(c)}`;
  }
  return `<div class="pgroup ${open ? "open" : "shut"}${sel ? " sel" : ""}"${drop ? ` data-dropgroup="${id}"` : ""}>`
    + `<button type="button" class="gpick" data-pickgroup="${id}" aria-pressed="${sel}" aria-expanded="${open}" title="${T("Показать задачи всех проектов группы", "Show the tasks of all projects of the group")}">`
    + `<span class="gline">${GFOLDER}<span class="gn" data-gname="${id}" title="${esc(T(`${g.name} — двойной щелчок, чтобы переименовать`, `${g.name} — double click to rename`))}">${name}</span><span class="gcount">${g.keys.length}</span></span>`
    + body + `</button>`
    + `<button type="button" class="gtog" data-gtoggle="${id}" aria-expanded="${open}" aria-label="${esc(tog)}" title="${esc(tog)}">${GCHEV}</button></div>`;
}

// ---------- the action ----------
async function groupAction(body) {
  try {
    const r = await postAction({ action: "project_groups", ...body }, null);
    if (S.last && Array.isArray(r && r.project_groups)) S.last.project_groups = r.project_groups;
  } catch (e) {
    if (!e.silent) toastErr(T("Группы не изменились: ", "The groups did not change: ") + e.message);
  }
  rebuild();
}
function rebuild() {
  const rows = $("plistrows");
  if (rows) rows._html = null;  // список меняли руками (перетаскивание, поле имени): строим заново
  if (S.last) render(S.last);
}

// ---------- drag-and-drop ----------
// The drop target under the pointer: a project row, a group row, or a «leave» place («Все проекты», the header, the drop box)
function targetOf(el) {
  const t = el && el.closest && el.closest("[data-dropkey], [data-dropgroup], [data-dropleave], #plisthead");
  if (!t) return null;
  if (t.dataset.dropkey) return { el: t, kind: "proj", id: t.dataset.dropkey };
  if (t.dataset.dropgroup) return { el: t, kind: "group", id: t.dataset.dropgroup };
  // заголовок «Проекты» подсвечивает строку «Все проекты»: исход тот же
  return { el: t.id === "plisthead" ? (document.querySelector("#plistrows [data-dropleave]") || t) : t, kind: "leave" };
}
// What the drop does: { body, text, tip } or null (nothing would change: itself, its own group, an ungrouped project out)
function outcome(t) {
  const key = drag.key, own = groupOfKey(key);
  if (t.kind === "leave") {
    if (!own) return null;
    return { body: { op: "leave", key }, text: "", tip: T(`Отпустите, чтобы убрать ${key} из группы`, `Release to take ${key} out of the group`) };
  }
  if (t.kind === "group") {
    const g = groupsOf(S.last).find(x => x.id === t.id);
    if (!g || (own && own.id === g.id)) return null;
    return { body: { op: "join", key, target: g.id }, text: T(`+ ${key} в группу`, `+ ${key} to the group`),
      tip: T(`Отпустите — ${key} войдёт в группу «${g.name}»`, `Release — ${key} joins the group “${g.name}”`) };
  }
  if (t.id === key) return null;
  const tg = groupOfKey(t.id);
  if (tg && own && tg.id === own.id) return null;
  return tg
    ? { body: { op: "join", key, target: t.id }, text: T(`+ ${key} в группу «${tg.name}»`, `+ ${key} to the group “${tg.name}”`),
      tip: T(`Отпустите — ${key} войдёт в группу «${tg.name}»`, `Release — ${key} joins the group “${tg.name}”`) }
    : { body: { op: "join", key, target: t.id }, text: T(`+ ${key} — новая группа`, `+ ${key} — a new group`),
      tip: T(`Отпустите — ${t.id} и ${key} станут группой`, `Release — ${t.id} and ${key} become a group`) };
}
let over = null;
function setOver(t, o) {
  const el = t && t.el;
  if (over && over.el === el) return;
  if (over) {  // вернуть прежней цели её подпись
    const p = over;
    p.el.classList.remove("drop");
    p.el.title = p.title;
    if (p.sub) { p.sub.textContent = p.text; p.sub.title = p.subTitle; }
    if (p.row) p.row.hidden = p.rowHidden;
  }
  over = null;
  if (!el) return;
  const sub = o.text ? el.querySelector(".psubrow .psub") : null, row = sub && sub.closest(".psubrow");
  over = { el, title: el.title, sub, text: sub && sub.textContent, subTitle: sub && sub.title, row, rowHidden: row && row.hidden };
  el.classList.add("drop");
  el.title = o.tip;
  if (sub) { sub.textContent = o.text; sub.title = o.text; row.hidden = false; }
}
function dropBox(key) {
  const box = document.createElement("div");
  box.className = "pdropbox";
  box.dataset.dropleave = "";
  box.textContent = T(`Перетащите сюда, чтобы убрать ${key} из группы`, `Drag here to take ${key} out of the group`);
  return box;
}
function endDrag() {
  if (!drag) return;
  setOver(null);
  drag = null;
  rebuild();
}

// ---------- rename ----------
function startRename(id) {
  const g = groupsOf(S.last).find(x => x.id === id);
  const name = document.querySelector(`[data-gname="${CSS.escape(id)}"]`);
  if (!g || !name || renaming) return;
  renaming = id;
  const input = document.createElement("input");
  input.type = "text";
  input.className = "grename";
  input.value = g.name;
  input.maxLength = 60;
  input.setAttribute("aria-label", T("Название группы", "Group name"));
  name.closest(".pgroup").append(input);
  input.focus();
  input.select();
  let done = false;
  const finish = save => {
    if (done) return;
    done = true;
    const value = input.value.trim();
    renaming = null;
    input.remove();
    if (save && value && value !== g.name) groupAction({ op: "rename", id, value });
    else rebuild();
  };
  input.addEventListener("keydown", e => {
    if (e.key === "Enter") { e.preventDefault(); finish(true); }
    else if (e.key === "Escape") { e.preventDefault(); e.stopPropagation(); finish(false); }
  });
  input.addEventListener("blur", () => finish(true));
}

// The top-level statements of this module.
export function initGroups() {
  document.addEventListener("click", e => {
    const tg = e.target.closest("[data-gtoggle]");
    if (tg) {
      const g = groupsOf(S.last).find(x => x.id === tg.dataset.gtoggle);
      if (g) groupAction({ op: "collapse", id: g.id, value: !g.collapsed });
      return;
    }
    const pg = e.target.closest("[data-pickgroup]");
    if (pg && !renaming) setGroup(pg.dataset.pickgroup);
  });
  document.addEventListener("dblclick", e => {
    const n = e.target.closest && e.target.closest("[data-gname]");
    if (n) { e.preventDefault(); startRename(n.dataset.gname); }
  });
  document.addEventListener("dragstart", e => {
    const grip = e.target.closest && e.target.closest("[data-drag]");
    if (!grip) return;
    if (!groupsOn(S.last) || renaming) { e.preventDefault(); return; }
    const key = grip.dataset.drag;
    drag = { key };
    e.dataTransfer.effectAllowed = "move";
    try { e.dataTransfer.setData("text/plain", key); } catch (x) { /* старые движки */ }
    grip.closest(".prow")?.classList.add("dragging");
    $("plistrows")._html = null;
    // проект из группы: внизу списка — место, куда его можно вынести
    if (groupOfKey(key)) $("plistrows").append(dropBox(key));
  });
  document.addEventListener("dragover", e => {
    if (!drag) return;
    const t = targetOf(e.target), o = t && outcome(t);
    if (!o) { setOver(null); return; }
    e.preventDefault();
    e.dataTransfer.dropEffect = "move";
    setOver(t, o);
  });
  document.addEventListener("drop", e => {
    if (!drag) return;
    e.preventDefault();
    const t = targetOf(e.target), o = t && outcome(t);
    endDrag();
    if (o) groupAction(o.body);
  });
  document.addEventListener("dragend", endDrag);
}
