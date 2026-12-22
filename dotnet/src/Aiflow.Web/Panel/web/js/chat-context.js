// The context of a holder session: the button in the chat footer and the window «Контекст» it opens. The data are the
// events `usage` and `context` of aiflow-events/1 and the compaction threshold in the session status. Only what the CLI
// reports is shown. The percentage is counted against the threshold, because the session compacts at it.
import { T, esc, finite } from "./core.js";

const OPTIONS = [200000, 300000, 500000];
const OPENCODE_OPTIONS = [100000, 150000, 200000];
const WARN = 80;  // с этой доли порога полоса и число жёлтые
const RESERVE = "autocompact_buffer", FREE = "free_space";
const CX_CLOSE = "M3.5 3.5l9 9M12.5 3.5l-9 9";
const CX_CHEV = "M3.5 2l3 3-3 3";

// Ключ категории → класс цвета (chat.css) и название. Неизвестный ключ показывается своим именем
const CATEGORY = {
  messages: ["msg", () => T("Сообщения", "Messages")],
  mcp_tools: ["mcp", () => T("Инструменты MCP", "MCP tools")],
  system_tools: ["tools", () => T("Системные инструменты", "System tools")],
  system_prompt: ["prompt", () => T("Системный промпт", "System prompt")],
  mcp_instructions: ["", () => T("Инструкции MCP-серверов", "MCP server instructions")],
  memory_files: ["", () => T("Файлы памяти", "Memory files")],
  skills: ["", () => T("Скиллы", "Skills")],
  custom_agents: ["", () => T("Агенты", "Agents")],
  "opencode:chat": ["msg", () => T("Сообщения", "Messages")],
  "opencode:reasoning": ["", () => T("Размышления", "Reasoning")],
  "opencode:baseline": ["prompt", () => T("Системный промпт", "System prompt")],
  "opencode:files": ["tools", () => T("Инструменты: файлы", "Tools: files")],
  "opencode:shell": ["tools", () => T("Инструменты: команды", "Tools: shell")],
  "opencode:agents": ["tools", () => T("Инструменты: агенты", "Tools: agents")],
  "opencode:codemode": ["tools", () => T("Инструменты: код", "Tools: code mode")],
  "opencode:cm_catalog": ["", () => T("Каталог инструментов", "Tool catalogue")],
  "opencode:mcp": ["mcp", () => T("Инструменты MCP", "MCP tools")],
  "opencode:media": ["", () => T("Изображения и файлы", "Images and files")],
  "opencode:compaction": ["", () => T("Сводка сжатия", "Compaction summary")],
  "opencode:notices": ["", () => T("Служебные сообщения", "Notices")],
  "opencode:skills": ["", () => T("Скиллы", "Skills")],
  "opencode:agents_global": ["", () => T("AGENTS.md, общий", "AGENTS.md, global")],
  "opencode:agents_local": ["", () => T("AGENTS.md проекта", "AGENTS.md of the project")],
};
const colour = (key) => (CATEGORY[key] && CATEGORY[key][0]) || "other";
const label = (key) => CATEGORY[key] ? CATEGORY[key][1]() : key.replace(/^opencode:/, "");

const short = (n) => n.toFixed(1).replace(/\.0$/, "");
const kText = (n) => n >= 999950 ? short(n / 1e6) + "M" : n >= 1000 ? short(n / 1000) + "K" : String(n);
export const kTok = (n) => kText(finite(n));  // только текст числа: идёт в разметку без esc
export const contextState = () => ({ open: false, groups: new Set(), want: null });

// Сколько занято, от чего считать и что CLI рассказал о составе. null — ни одного usage ещё не было. События берутся по
// seq: строка с прежним id стоит в ленте на старом месте. После сжатия прежние числа неверны, пока не придут новые
export function contextInfo(ch) {
  let usage = null, sized = null, snap = null, compacted = 0;
  for (const e of ch.events.values()) {
    if (e.kind === "usage") {
      if (e.context != null && (!usage || e.seq > usage.seq)) usage = e;
      if (e.window && (!sized || e.seq > sized.seq)) sized = e;
    } else if (e.kind === "context") snap = e;
    else if (e.kind === "system" && e.code === "compacted") compacted = Math.max(compacted, e.seq);
  }
  if (!usage) return null;
  if (snap && snap.seq < compacted) snap = null;
  const s = ch.status || {};
  const used = usage.seq > compacted ? usage.context : snap ? snap.used : null;
  const window = (sized && sized.window) || (snap && snap.window) || 0;
  const own = (snap && snap.threshold) || 0;  // порог самого CLI
  const threshold = (s.compact ? ch.ctx.want || s.window || 0 : own) || window;
  // без окна модели доля не показывается: только токены
  const base = window ? threshold : 0;
  return { used, window, own, threshold, base, snap, pct: base && used !== null ? Math.round(used / base * 100) : null };
}

export function contextButton(ch) {
  const i = contextInfo(ch);
  if (!i) return "";
  const text = i.used === null ? T("контекст сжат", "context compacted") : T("контекст ", "context ") + (i.pct === null ? kTok(i.used) : i.pct + "%");
  const bar = i.pct === null ? "" : `<span class="cxmini" aria-hidden="true"><i style="width:${Math.min(i.pct, 100)}%"></i></span>`;
  return `<button type="button" class="cxbtn${i.pct >= WARN ? " warn" : ""}" data-cxtoggle="1" aria-haspopup="dialog" aria-expanded="${ch.ctx.open}"`
    + ` title="${T("Что сейчас в контексте сессии", "What is in the context of the session now")}">${bar}${esc(text)}</button>`;
}

function options(ch, i) {
  const s = ch.status || {}, now = ch.ctx.want || s.window || 0, def = s.window_default || 0;
  const list = String(ch.sid).startsWith("opencode-") ? OPENCODE_OPTIONS : OPTIONS;
  const all = list.filter(v => !i.window || v <= i.window).concat([def, now].filter(Boolean));
  return { now, def, list: [...new Set(all)].sort((a, b) => a - b) };
}

function thresholdHtml(ch, i, ended) {
  const s = ch.status || {};
  if (!s.compact) return `<div class="cxnote cxown">${T("Порог сжатия задаёт сам CLI", "The CLI itself sets the compaction threshold")}</div>`;
  const { now, def, list } = options(ch, i);
  const title = T("Сжимать контекст на", "Compact the context at");
  const off = ended ? " disabled" : ch.ctx.want ? ` aria-disabled="true"` : "";  // пока порог сохраняется, фокус не теряется
  const from = s.window_setting ? T(`из настроек проекта (${s.window_setting}, ${kTok(def)})`, `from the project settings (${s.window_setting}, ${kTok(def)})`) : kTok(def);
  return `<div class="cxth"><span>${title}</span><span class="cxopts" role="radiogroup" aria-label="${title}">`
    + list.map(v => `<button type="button" role="radio" aria-checked="${v === now}" data-cxpick="${esc(v)}"${off}>${kTok(v)}</button>`).join("") + `</span></div>`
    + `<div class="cxnote">${T("Меньше — дешевле ход: старые сообщения сжимаются в сводку раньше.", "Lower means a cheaper turn: old messages are compacted into a summary earlier.")}`
    + (def ? " " + esc(T(`По умолчанию — ${from}; здесь — только для этой сессии.`, `The default is ${from}; this one is for this session only.`)) : "")
    + (i.own && i.own < now ? " " + esc(T(`CLI сжимает контекст сам раньше: на ${kTok(i.own)}.`, `The CLI compacts by itself earlier: at ${kTok(i.own)}.`)) : "") + `</div>`;
}

const row = (cls, name, tokens, base, gap) => `<div class="cxrow${gap ? " gap" : ""}"><i class="cxdot cx-${cls}" aria-hidden="true"></i><span class="cxname">${esc(name)}</span>`
  + `<span class="cxtok">${kTok(tokens)}</span><span class="cxpct">${base ? (tokens / base * 100).toFixed(1) + "%" : ""}</span></div>`;

function groupsHtml(ch, snap) {
  const g = (snap && snap.groups) || {};
  const tools = (n) => T(`${n} ${plural(n, "инструмент", "инструмента", "инструментов")}`, `${n} ${n === 1 ? "tool" : "tools"}`);
  const total = (list) => list.reduce((n, x) => n + finite(x.tools), 0);
  const item = (name, meta, mono) => `<div class="cxitem"><span class="cxname${mono ? " mono" : ""}">${esc(name)}</span><span class="cxmeta">${esc(meta)}</span></div>`;
  const named = (key) => (x) => item(x[key], kTok(x.tokens), true);
  const all = [
    ["mcp_tools", T("Инструменты MCP", "MCP tools"), total, (x) => item(`${x.server} — ${tools(x.tools)}`, kTok(x.tokens))],
    ["memory_files", T("Файлы памяти", "Memory files"), null, named("path")],
    ["agents", T("Агенты", "Agents"), null, named("name")],
    ["skills", T("Скиллы", "Skills"), null, named("name")],
    ["mcp_deferred", T("Отложенные инструменты MCP", "Deferred MCP tools"), total, (x) => item(x.server, tools(x.tools))],
  ].filter(([key]) => Array.isArray(g[key]) && g[key].length);
  if (!all.length) return "";
  return `<div class="cxgroups">` + all.map(([key, name, count, line]) => {
    const open = ch.ctx.groups.has(key);
    const note = key === "mcp_deferred" ? item(T("подгружаются по запросу, в контекст не входят", "loaded on demand, not in the context"), "") : "";
    return `<button type="button" class="cxgroup" data-cxgroup="${key}" aria-expanded="${open}"><svg viewBox="0 0 10 10" aria-hidden="true"><path d="${CX_CHEV}" fill="none" stroke="currentColor" stroke-width="1.4" stroke-linecap="round" stroke-linejoin="round"/></svg>`
      + `<span class="cxname">${name}</span><span class="cxmeta">${count ? count(g[key]) : g[key].length}</span></button>`
      + (open ? `<div class="cxitems">${note}${g[key].map(line).join("")}</div>` : "");
  }).join("") + `</div>`;
}
function plural(n, one, few, many) {
  const d = n % 10, h = n % 100;
  return d === 1 && h !== 11 ? one : d >= 2 && d <= 4 && (h < 12 || h > 14) ? few : many;
}

function windowHtml(ch, ended) {
  const i = contextInfo(ch);
  if (!i) return "";
  const { used, base, pct, snap } = i;
  const close = T("Закрыть", "Close");
  const first = (c) => colour(c.key) === "msg" ? 0 : 1;
  const cats = ((snap && snap.categories) || []).filter(c => c.tokens > 0 && c.key !== FREE && c.key !== RESERVE)
    .sort((a, b) => first(a) - first(b) || b.tokens - a.tokens);
  const reported = ((snap && snap.categories) || []).find(c => c.key === RESERVE);
  // сжатие наступит на пороге, а окно модели может быть меньше его: свободно — до меньшего из двух
  const room = base && used !== null ? Math.max(Math.min(base, i.window) - used, 0) : 0;
  const reserve = Math.min(reported ? reported.tokens : 0, room), free = room - reserve;
  const seg = (cls, n) => n > 0 ? `<i class="cx-${cls}" style="width:${Math.min(n / base * 100, 100).toFixed(2)}%"></i>` : "";
  const head = used === null ? T("Контекст сжат", "The context is compacted")
    : T("Занято ", "Used ") + (pct === null ? kTok(used) : pct + "%");
  const side = used === null ? T("размер — после следующего хода", "the size comes with the next turn")
    : pct === null ? "" : T(`${kTok(used)} из ${kTok(base)}`, `${kTok(used)} of ${kTok(base)}`);
  return `<div class="cxhead"><span>${T("Контекст", "Context")}</span><button type="button" class="cxclose" data-cxclose="1" aria-label="${close}" title="${close}">`
    + `<svg viewBox="0 0 16 16" aria-hidden="true"><path d="${CX_CLOSE}" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round"/></svg></button></div>`
    + `<div class="cxused"><b>${head}</b><span>${side}</span></div>`
    + (pct === null ? "" : `<div class="cxbar" aria-hidden="true">${cats.length ? cats.map(c => seg(colour(c.key), c.tokens)).join("") : seg("msg", used)}${seg("reserve", reserve)}</div>`)
    + thresholdHtml(ch, i, ended)
    + `<div class="cxrows">${cats.map(c => row(colour(c.key), label(c.key), c.tokens, base)).join("")}`
    + (reserve ? row("reserve", T("Запас до сжатия", "Reserve before compaction"), reserve, base, true) : "")
    + (pct === null ? "" : row("free", T("Свободно", "Free"), free, base, !reserve && cats.length > 0)) + `</div>`
    + groupsHtml(ch, snap);
}

// Окно перерисовывается с каждым событием сессии: прокрутка и кнопка в фокусе остаются
export function paintContext(ch, ended) {
  const box = ch.el.querySelector(".cxwin");
  const html = ch.ctx.open ? windowHtml(ch, ended) : "";
  if (ch.ctx.open && !html) closeContext(ch);  // сессия начата заново: показывать нечего
  if (box.dataset.html === html) return;
  const top = box.scrollTop, at = document.activeElement;
  const key = box.contains(at) ? ["cxclose", "cxpick", "cxgroup"].find(k => at.dataset[k]) : null;
  const value = key && at.dataset[key];
  box.innerHTML = html;
  box.dataset.html = html;
  box.hidden = !html;
  box.scrollTop = top;
  const back = key && box.querySelector(`[data-${key}="${CSS.escape(value)}"]`);
  if (back) (back.disabled ? box : back).focus({ preventScroll: true });
}

// Закрывается крестиком, щелчком мимо окна и Esc, где бы ни был фокус
function openContext(ch, repaint) {
  const button = () => ch.el.querySelector("[data-cxtoggle]");
  const shut = (focus) => { closeContext(ch); repaint(); if (focus && button()) button().focus(); };
  const down = (ev) => { if (!ev.target.closest || !(ch.el.contains(ev.target) && ev.target.closest(".cxwin, [data-cxtoggle]"))) shut(false); };
  const key = (ev) => { if (ev.key === "Escape") { ev.preventDefault(); ev.stopPropagation(); shut(true); } };
  document.addEventListener("pointerdown", down, true);
  document.addEventListener("keydown", key, true);
  ch.ctx.open = true;
  ch.ctx.off = () => { document.removeEventListener("pointerdown", down, true); document.removeEventListener("keydown", key, true); };
  ch.ctx.shut = shut;
  repaint();
  const x = ch.el.querySelector("[data-cxclose]");
  if (x) x.focus({ preventScroll: true });
}
export function closeContext(ch) {
  if (ch.ctx.off) ch.ctx.off();
  ch.ctx.off = null;
  ch.ctx.open = false;
}

// Щелчок по кнопке подвала или внутри окна; true — обработан. save(tokens) шлёт session_window и отвечает, принят ли порог
export async function contextClick(ch, d, repaint, save) {
  if (d.cxtoggle) return ch.ctx.open ? ch.ctx.shut(true) : openContext(ch, repaint);
  if (d.cxclose) return ch.ctx.shut(true);
  if (d.cxgroup) { ch.ctx.groups.has(d.cxgroup) ? ch.ctx.groups.delete(d.cxgroup) : ch.ctx.groups.add(d.cxgroup); return repaint(); }
  const tokens = Number(d.cxpick), ctx = ch.ctx;
  if (ctx.want || !ch.status || ch.status.window === tokens) return;
  // выбор виден сразу; отказ возвращает прежний
  ctx.want = tokens;
  repaint();
  const ok = await save(tokens);
  if (ch.ctx !== ctx) return;  // во вкладке уже другая сессия
  if (ok && ch.status) ch.status.window = tokens;
  ctx.want = null;
  repaint();
}
export const isContextClick = (d) => !!(d.cxtoggle || d.cxclose || d.cxgroup || d.cxpick);
