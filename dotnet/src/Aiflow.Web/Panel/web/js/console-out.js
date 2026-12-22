// Terminals moved out to their own windows in this browser profile (localStorage "aiflow.consoles.out").
// Терминалы, вынесенные в окна этого профиля браузера: панель после перезагрузки не возвращает себе те, чьё окно ещё
// отвечает (console.js, conRestore).
const CON_OUT = "aiflow.consoles.out";
export function conOut() {
  try { const v = JSON.parse(localStorage.getItem(CON_OUT) || "[]"); return Array.isArray(v) ? v.filter(x => typeof x === "string") : []; }
  catch (e) { return []; }
}
export function conOutSet(ids) { try { localStorage.setItem(CON_OUT, JSON.stringify([...new Set(ids)])); } catch (e) {} }
export const conOutAdd = (id) => { if (id) conOutSet([...conOut(), id]); };
export const conOutDrop = (id) => { if (id) conOutSet(conOut().filter(x => x !== id)); };
