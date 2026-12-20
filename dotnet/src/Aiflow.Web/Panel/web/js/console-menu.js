// Context menu of a console tab (right click, ContextMenu key, Shift+F10): close the other tabs, pin / unpin.
import { T } from "./core.js";
import { CON, conClose, conSave, conShow, conTab } from "./console.js";
import { conPaint } from "./console-panel.js";

// Закрепление: закреплённые вкладки идут в начале полосы, после последней закреплённой (при закреплении и откреплении)
export function conPin(key) {
  const c = conTab(key);
  if (!c) return;
  c.pinned = !c.pinned;
  CON.tabs.splice(CON.tabs.indexOf(c), 1);
  CON.tabs.splice(CON.tabs.filter(x => x.pinned).length, 0, c);
  conSave();
  conPaint();
}
// «Закрыть остальные»: выбранная вкладка открывается, все остальные, кроме закреплённых, закрываются
export function conCloseOthers(key) {
  if (!conTab(key)) return;
  const rest = CON.tabs.filter(c => c.key !== key && !c.pinned).map(c => c.key);
  if (CON.active !== key) conShow(key);
  for (const k of rest) conClose(k);
}

let conMenu = null;
export function conMenuClose(back) {
  if (!conMenu) return;
  const key = conMenu.dataset.key;
  conMenu.remove();
  conMenu = null;
  if (back) { const b = [...document.querySelectorAll("#ctabs [data-ctab]")].find(x => x.dataset.ctab === key); if (b) b.focus(); }
}
function conMenuOpen(key, x, y) {
  conMenuClose();
  const c = conTab(key);
  if (!c) return;
  const others = CON.tabs.some(o => o.key !== key && !o.pinned);
  const m = document.createElement("div");
  m.className = "task-menu ctabmenu";
  m.setAttribute("role", "menu");
  m.setAttribute("aria-label", T("Вкладка консоли", "Console tab"));
  m.dataset.key = key;
  m.innerHTML = `<button type="button" class="menu-item" role="menuitem" data-cmenu="others"${others ? "" : " disabled"}>${T("Закрыть остальные", "Close other tabs")}</button>`
    + `<div class="menu-sep" role="separator"></div>`
    + `<button type="button" class="menu-item" role="menuitem" data-cmenu="pin">${c.pinned ? T("Открепить", "Unpin") : T("Закрепить", "Pin")}</button>`;
  document.body.append(m);
  m.style.left = Math.max(4, Math.min(x, innerWidth - m.offsetWidth - 4)) + "px";
  m.style.top = Math.max(4, Math.min(y, innerHeight - m.offsetHeight - 4)) + "px";
  conMenu = m;
  const first = m.querySelector(".menu-item:not(:disabled)");
  if (first) first.focus();
  m.addEventListener("click", e => {
    const b = e.target.closest("[data-cmenu]");
    if (!b || b.disabled) return;
    conMenuClose();
    if (b.dataset.cmenu === "others") conCloseOthers(key);
    else conPin(key);
  });
  m.addEventListener("keydown", e => {
    const items = [...m.querySelectorAll(".menu-item:not(:disabled)")];
    const i = items.indexOf(document.activeElement);
    if (e.key === "Escape") { e.preventDefault(); conMenuClose(true); }
    else if (e.key === "Tab") conMenuClose();
    else if (e.key === "ArrowDown" || e.key === "ArrowUp" || e.key === "Home" || e.key === "End") {
      e.preventDefault();
      if (!items.length) return;
      const n = e.key === "Home" ? 0 : e.key === "End" ? items.length - 1 : (i + (e.key === "ArrowDown" ? 1 : -1) + items.length) % items.length;
      items[n].focus();
    }
  });
}
// contextmenu comes from the right button and from the ContextMenu key / Shift+F10 (then there are no coordinates: the menu opens at the tab)
export function conMenuInit(strip) {
  if (strip) strip.addEventListener("contextmenu", e => {
    const tab = e.target.closest(".ctab");
    const b = tab && tab.querySelector("[data-ctab]");
    if (!b) return;
    e.preventDefault();
    const r = tab.getBoundingClientRect();
    const byKey = !e.clientX && !e.clientY;
    conMenuOpen(b.dataset.ctab, byKey ? r.left : e.clientX, byKey ? r.bottom : e.clientY);
  });
  document.addEventListener("pointerdown", e => { if (conMenu && !conMenu.contains(e.target)) conMenuClose(); }, true);
  document.addEventListener("keydown", e => { if (e.key === "Escape" && conMenu && !conMenu.contains(document.activeElement)) conMenuClose(); });
  window.addEventListener("resize", () => conMenuClose());
  window.addEventListener("scroll", () => conMenuClose(), true);
  window.addEventListener("blur", () => conMenuClose());
}
