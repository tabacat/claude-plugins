// Lightbox: one image over the panel, scaled to fit (never above 100 %). Closes on Esc, backdrop click and ×;
// focus goes back to where it was (the terminal).
import { T } from "./core.js";

let box = null, back = null, keys = null;

export function closeLightbox() {
  if (!box) return;
  document.removeEventListener("keydown", keys, true);
  box.remove();
  const to = back;
  box = back = keys = null;
  if (to && to.isConnected) try { to.focus(); } catch (e) {}
}

export function openLightbox(src, alt) {
  if (box) { box.querySelector("img").src = src; box.querySelector("img").alt = alt || ""; return; }
  back = document.activeElement;
  box = document.createElement("div");
  box.id = "lightbox";
  box.setAttribute("role", "dialog");
  box.setAttribute("aria-modal", "true");
  const img = document.createElement("img");
  img.src = src;
  img.alt = alt || "";
  const x = document.createElement("button");
  x.type = "button";
  x.className = "lbx";
  x.textContent = "×";
  x.setAttribute("aria-label", T("Закрыть", "Close"));
  x.addEventListener("click", closeLightbox);
  box.addEventListener("mousedown", (e) => { if (e.target === box) closeLightbox(); });
  box.append(img, x);
  keys = (e) => { if (e.key === "Escape") { e.preventDefault(); e.stopPropagation(); closeLightbox(); } };
  document.addEventListener("keydown", keys, true);
  document.body.append(box);
  x.focus();
}
