// The chat of a session in the holder (format aiflow-events/1): the console tab of such a session shows it instead of
// the xterm terminal. The feed is built from /api/session/{sid}/history, then follows /api/session/{sid}/events (SSE).
// A line with a known id replaces its earlier line. The service decides chat or terminal (open_* answers kind "chat").
import { $, T, TOKEN, api, esc, postAction, toast, toastErr } from "./core.js";
import { ROLE_NAME, staleToken } from "./dialogs.js";
import { closeContext, contextButton, contextClick, contextState, isContextClick, kTok, paintContext } from "./chat-context.js";

// Чат сессии в держателе. Состояние вкладки — c.chat: события по ключу (id, иначе seq) в порядке прихода, последний
// seq, статус сессии (событие session и status истории), раскрытые карточки инструментов, шаги вопроса, файлы поля.
const CH_TAIL = 400;  // длинный вывод инструмента: раскрытая карточка показывает хвост, «показать всё» — целиком
const CH_ROLES = new Set(["planner", "worker", "reviewer", "coordinator"]);  // цвет кружка роли — класс .chav.<роль> в chat.css
const CH_ATTACH = "M13 7.5l-5.3 5.3a3.2 3.2 0 0 1-4.5-4.5L8.6 3a2.1 2.1 0 0 1 3 3L6.3 11.3a1 1 0 0 1-1.5-1.5L9.6 5";
const CH_SEND = "M8 13V3M3.5 7.5L8 3l4.5 4.5";
const CH_CHEV = "M4 2.5l3.5 3.5L4 9.5";
const chIcon = (d, size) => `<svg viewBox="0 0 ${size} ${size}" aria-hidden="true"><path d="${d}" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round"/></svg>`;
const ENDED = new Set(["stopped", "failed"]);
const RUNNING = "running";  // статус записи держателя, пока идёт ход (HostedSessions.Running)
const PERMISSION = [["once", () => T("Разрешить один раз", "Allow once")], ["always", () => T("Разрешать всегда", "Always allow")], ["reject", () => T("Отклонить", "Reject")]];

// Вкладка стала чатом (open_* ответил kind "chat"): представление создаётся один раз, смена sid начинает ленту заново
export function chatStart(c) {
  if (!c.chat) {
    const el = document.createElement("div");
    el.className = "chat";
    el.hidden = true;
    el.innerHTML = `<div class="chfeed" role="log" aria-live="polite"></div><div class="chwork" hidden></div><div class="chin"></div><div class="chfoot"></div>`
      + `<div class="cxwin" role="dialog" aria-label="${T("Контекст сессии", "Context of the session")}" tabindex="-1" hidden></div>`;
    $("clog").append(el);
    c.chat = { el, sid: undefined, events: new Map(), seq: 0, status: null, open: new Set(), all: new Set(), wiz: {}, files: [], text: "", sending: false,
      phase: "loading", shown: false, run: 0, es: null, retry: null, timer: null, ctx: contextState() };
    chatBind(c);
  }
  const ch = c.chat;
  if (ch.sid === c.sid && ch.phase !== "gone" && ch.phase !== "stopped") return chatPaint(c);
  chatStopFeed(ch);
  closeContext(ch);
  // другая сессия (или та же после остановки): лента, черновик и файлы прежней не переходят в неё
  if (ch.sid !== c.sid) { ch.text = ""; ch.files = []; ch.sending = false; ch.el.querySelector(".chin").dataset.mode = ""; }
  Object.assign(ch, { sid: c.sid || null, events: new Map(), seq: 0, status: null, open: new Set(), all: new Set(), wiz: {}, ctx: contextState(), phase: c.sid ? "loading" : "none" });
  chatPaint(c);
  if (c.sid) chatLoad(c);
}
// open_* ответил kind "chat": у вкладки нет терминала; без sid — сессии ещё нет (состояние «none», как у терминала)
export function chatBindTab(c, sid) {
  c.terminal = null;
  c.conn = "";
  if (!sid) c.sid = null;
  c.state = c.sid ? "chat" : "none";
  if (c.el) c.el.hidden = true;
  chatStart(c);
}
// Вкладка ушла из чата (терминал другой сессии) или закрыта
export function chatStop(c, remove) {
  if (!c.chat) return;
  chatStopFeed(c.chat);
  closeContext(c.chat);
  if (remove) { c.chat.el.remove(); c.chat = null; return; }
  c.chat.el.hidden = true;
  // поток закрыт: та же сессия, выбранная снова, загружает историю заново (chatStart сравнивает phase)
  c.chat.phase = "stopped";
}
function chatStopFeed(ch) {
  chatCut(ch);
  clearInterval(ch.timer);
  ch.timer = null;
}
// У чата одна связь со службой: новая (история, поток) или остановка обрывает прежнюю. Историю, которую уже
// запросили, оборвать нельзя: её ответ узнаёт по ch.run, что он устарел, и потока не открывает
function chatCut(ch) {
  ch.run += 1;
  if (ch.es) { ch.es.onerror = null; ch.es.close(); ch.es = null; }
  clearTimeout(ch.retry);
  ch.retry = null;
}
// Поток держит только показанная вкладка: по HTTP/1.1 браузер даёт на адрес шесть соединений на все вкладки, и потоки
// фоновых чатов заняли бы их все — остальные запросы панели ждали бы вечно. Показали снова — поток с последнего seq
export function chatShow(c, on) {
  const ch = c.chat;
  if (!ch || ch.shown === on) return;
  ch.shown = on;
  if (on) { if (ch.phase === "ready") chatFollow(c); }
  else if (ch.es) chatStopFeed(ch);
}
// Фоновая вкладка узнаёт новое на каждом обновлении состояния: поток открывается до первого статуса (служба шлёт его
// сразу после пропущенных событий) и закрывается. changed — статус стал другим
export function chatPeek(c, changed) {
  const ch = c.chat;
  if (ch && !ch.shown && ch.phase === "ready" && !ch.es && !ch.retry) chatFollow(c, changed);
}

async function chatLoad(c) {
  const ch = c.chat, sid = ch.sid;
  chatCut(ch);
  const run = ch.run;
  let d;
  try { d = (await api("GET", `/api/session/${encodeURIComponent(sid)}/history`)).data; }
  catch (e) {
    if (ch.run !== run) return;
    // 403: страница со старым токеном — общий путь staleToken, без повторов тем же токеном
    if (e.status === 403) { ch.phase = "error"; chatPaint(c); return staleToken(); }
    ch.phase = e.status === 404 ? "gone" : "error";
    chatPaint(c);
    if (ch.phase === "error") ch.retry = setTimeout(() => chatLoad(c), 3000);
    return;
  }
  if (ch.run !== run) return;
  for (const e of d.events || []) chatApply(ch, e);
  if (d.status) ch.status = d.status;
  ch.phase = "ready";
  chatPaint(c, true);
  if (ch.shown) chatFollow(c);
}
// Поток событий после последнего seq. Обрыв: история ещё раз (404 — сессии больше нет), затем поток с нового seq.
// peek — только до первого статуса (chatPeek)
function chatFollow(c, peek) {
  const ch = c.chat, sid = ch.sid;
  chatCut(ch);
  const es = new EventSource(`/api/session/${encodeURIComponent(sid)}/events?after=${ch.seq}&token=${encodeURIComponent(TOKEN)}`);
  ch.es = es;
  es.addEventListener("event", (m) => {
    let e;
    try { e = JSON.parse(m.data); } catch (x) { return; }
    if (chatApply(ch, e)) chatSoon(c);
  });
  es.addEventListener("session", (m) => {
    const was = status(ch);
    try { ch.status = JSON.parse(m.data); } catch (x) { return; }
    chatSoon(c);
    if (!peek) return;
    chatCut(ch);
    if (status(ch) !== was) peek();
  });
  es.onerror = () => {
    chatCut(ch);
    ch.retry = setTimeout(() => chatLoad(c), 2000);
  };
}
// Строка события в ленту: та же id заменяет прежнюю на её месте; уже виденный seq пропускается (переподключение)
function chatApply(ch, e) {
  if (!e || typeof e.seq !== "number" || e.seq <= ch.seq) return false;
  ch.seq = e.seq;
  const key = e.id ? "i" + e.kind + ":" + e.id : "s" + e.seq;
  ch.events.set(key, e);
  return true;
}
function chatSoon(c) {
  if (c.chatFrame) return;
  c.chatFrame = requestAnimationFrame(() => { c.chatFrame = 0; if (c.chat) chatPaint(c); });
}

// ---------- лента ----------
const roleName = (role) => (ROLE_NAME[role] || ROLE_NAME.worker)();
function chatHead(role, model, effort) {
  const name = roleName(role);
  const meta = [model, effort].filter(Boolean).join(" · ");
  return `<div class="chrole"><span class="chav ${CH_ROLES.has(role) ? role : "worker"}">${esc(name.charAt(0).toUpperCase())}</span>`
    + `<span class="chrn">${esc(name.toLowerCase())}</span>${meta ? `<span class="chmeta">${esc(meta)}</span>` : ""}</div>`;
}
// Markdown модели: сначала экранирование, затем абзацы, блоки и строки кода, списки, жирный; ссылки — текстом
export function chatMd(src) {
  const blocks = [], out = [];
  const text = String(src ?? "").replace(/```[^\n]*\n([\s\S]*?)(?:```|$)/g, (m, code) => { blocks.push(code.replace(/\n$/, "")); return `\u0000${blocks.length - 1}\u0000`; });
  const inline = (s) => esc(s).replace(/`([^`]+)`/g, "<code>$1</code>").replace(/\*\*([^*]+)\*\*/g, "<b>$1</b>")
    .replace(/\[([^\]]+)\]\(([^)\s]+)\)/g, "$1");
  for (const part of text.split(/\n{2,}/)) {
    const p = part.trim();
    if (!p) continue;
    const code = p.match(/^\u0000(\d+)\u0000$/);
    if (code) { out.push(`<pre><code>${esc(blocks[+code[1]])}</code></pre>`); continue; }
    const lines = p.split("\n");
    if (lines.every(l => /^\s*([-*]|\d+[.)])\s+/.test(l))) {
      const tag = /^\s*\d/.test(lines[0]) ? "ol" : "ul";
      out.push(`<${tag}>${lines.map(l => `<li>${inline(l.replace(/^\s*([-*]|\d+[.)])\s+/, ""))}</li>`).join("")}</${tag}>`);
    } else if (/^#{1,6}\s/.test(p)) out.push(`<p><b>${inline(p.replace(/^#{1,6}\s+/, ""))}</b></p>`);
    else out.push(`<p>${lines.map(l => l.replace(/\u0000(\d+)\u0000/g, (m, i) => "\u0001" + i + "\u0001")).map(inline).join("<br>")
      .replace(/\u0001(\d+)\u0001/g, (m, i) => `<code>${esc(blocks[+i])}</code>`)}</p>`);
  }
  return out.join("");
}
// Аргумент инструмента одной строкой: заголовок, команда, путь или JSON входа
function toolArg(e) {
  const i = e.input && typeof e.input === "object" ? e.input : null;
  const a = e.title || (i && (i.command || i.filePath || i.path || i.pattern || i.url)) || (i ? JSON.stringify(i) : String(e.input ?? ""));
  return String(a).split("\n")[0];
}
function toolCard(ch, e) {
  const id = e.id, open = ch.open.has(id);
  const diff = Array.isArray(e.diff) ? e.diff : [];
  const added = diff.reduce((n, d) => n + (d.added || 0), 0), removed = diff.reduce((n, d) => n + (d.removed || 0), 0);
  const first = String(e.output || "").split("\n").find(l => l.trim()) || "";
  const side = diff.length ? `<span class="chadd">+${added}</span> <span class="chdel">−${removed}</span>` : esc(first);
  let body = "";
  if (open) {
    if (diff.length) body = diff.map(d => `<div class="chdf"><div class="chdp">${esc(d.path)}</div>${d.patch ? `<pre class="chdiff">${String(d.patch).replace(/\n$/, "").split("\n").map(l =>
      `<span class="${l.startsWith("+") ? "a" : l.startsWith("-") ? "r" : l.startsWith("@@") ? "h" : ""}">${esc(l)}</span>`).join("\n")}</pre>` : ""}</div>`).join("");
    else if (!String(e.output || "").trim()) body = `<div class="chnone">${T("без вывода", "no output")}</div>`;
    else {
      const lines = String(e.output).replace(/\n$/, "").split("\n");
      const cut = lines.length > CH_TAIL && !ch.all.has(id);
      body = (cut ? `<button type="button" class="chall" data-chall="${esc(id)}">${T(`показать всё (${lines.length} строк)`, `show all (${lines.length} lines)`)}</button>` : "")
        + `<pre class="chout">${esc((cut ? lines.slice(-CH_TAIL) : lines).join("\n"))}</pre>`;
    }
  }
  const run = e.status === "running" ? `<span class="chdots" aria-label="${T("идёт", "running")}"><i></i><i></i><i></i></span>` : "";
  return `<div class="chtool${open ? " open" : ""}${e.status === "error" ? " err" : ""}"><button type="button" class="chth" data-chtool="${esc(id)}" aria-expanded="${open}">`
    + `<span class="chchev">${chIcon(CH_CHEV, 12)}</span><span class="chtn">${esc(e.name || T("Команда", "Command"))}</span><code class="chta">${esc(toolArg(e))}</code>`
    + `${run}<span class="chts">${side}</span></button>${open ? `<div class="chtb">${body}</div>` : ""}</div>`;
}
const pill = (text, cls) => `<div class="chpill${cls ? " " + cls : ""}"><span>${esc(text)}</span></div>`;
// Ответ на вопрос словами: метки (once/always/reject — названия кнопок) и свой текст
function answerText(a) {
  const reply = Array.isArray(a.reply) ? a.reply : a.reply == null ? [] : [a.reply];
  const words = reply.filter(r => r && r !== "custom").map(r => { const p = PERMISSION.find(x => x[0] === r); return p ? p[1]() : String(r); });
  if (a.text) words.push(a.text);
  return words.join(", ");
}
// Вопросы ask: questions[] или один вопрос из text и options
const questionsOf = (e) => Array.isArray(e.questions) && e.questions.length ? e.questions
  : [{ key: "q", header: "", text: e.text || "", options: e.options || [], multiple: false, custom: true }];

function askCard(c, e, answer, pending) {
  const head = `<div class="chaskl">${T("Сессия спрашивает", "The session asks")}</div>`;
  if (answer || !pending) {
    const qs = e.ask_kind === "permission" ? [{ text: e.text }] : questionsOf(e);
    return `<div class="chask done">${head}${qs.map(q => `<div class="chq">${esc(q.text || q.header)}</div>`).join("")}`
      + (answer ? `<div class="chans">${T("Ответ: ", "Answer: ")}${esc(answerText(answer) || "—")}</div>` : "") + `</div>`;
  }
  const busy = c.chat.sending ? " disabled" : "";
  if (e.ask_kind === "permission") {
    const w = chatWiz(c.chat, e);
    return `<div class="chask" data-chask="${esc(e.id)}">${head}<div class="chq">${esc(e.text)}</div><div class="chopts">`
      + PERMISSION.map(([v, label]) => `<label class="chopt"><input type="radio" name="cha-${esc(e.id)}" data-chpick="${v}"${w.answers[0] === v ? " checked" : ""}> ${esc(label())}</label>`).join("")
      + `</div><div class="chabtns"><button type="button" class="s chgo" data-chsend="1"${w.answers[0] ? busy : " disabled"}>${T("Ответить", "Answer")}</button></div></div>`;
  }
  const qs = questionsOf(e), w = chatWiz(c.chat, e), i = Math.min(w.step, qs.length - 1), q = qs[i];
  const cur = w.answers[i] || [];
  const last = i === qs.length - 1;
  const opts = (q.options || []).map(o => `<label class="chopt"><input type="${q.multiple ? "checkbox" : "radio"}" name="cha-${esc(e.id)}-${i}" data-chpick="${esc(o)}"${cur.includes(o) ? " checked" : ""}> ${esc(o)}</label>`).join("");
  const own = q.custom ? `<input type="text" class="chown" data-chown="1" placeholder="${T("Свой вариант", "Your own answer")}" value="${esc(w.own[i] || "")}">` : "";
  const ready = cur.length > 0 || !!(w.own[i] || "").trim();
  return `<div class="chask" data-chask="${esc(e.id)}">${head}`
    + (qs.length > 1 ? `<div class="chstep">${T(`${i + 1} из ${qs.length}`, `${i + 1} of ${qs.length}`)}${q.header ? ` · ${esc(q.header)}` : ""}</div>` : "")
    + `<div class="chq">${esc(q.text || q.header)}</div><div class="chopts">${opts}${own}</div><div class="chabtns">`
    + (i > 0 ? `<button type="button" class="chback" data-chback="1">${T("Назад", "Back")}</button>` : "")
    + (last ? `<button type="button" class="s chgo" data-chsend="1"${ready ? busy : " disabled"}>${T("Ответить", "Answer")}</button>`
      : `<button type="button" class="s chgo" data-chnext="1"${ready ? "" : " disabled"}>${T("Далее", "Next")}</button>`)
    + `</div></div>`;
}
// Шаги вопроса: текущий вопрос, выбранные метки и свой текст каждого. Ответ уходит одним session_answer в конце
function chatWiz(ch, e) {
  if (!ch.wiz[e.id]) ch.wiz[e.id] = { step: 0, answers: [], own: [] };
  return ch.wiz[e.id];
}
// Открытый вопрос: последний ask без answer, пока сессия ждёт
function pendingAsk(ch, answers) {
  let ask = null;
  for (const e of ch.events.values()) if (e.kind === "ask" && !answers.has(e.id)) ask = e;
  const st = ch.status && ch.status.status;
  return ask && (!st || st === "waiting") ? ask : null;
}

function feedHtml(c) {
  const ch = c.chat, role = c.role || "worker";
  const answers = new Map();
  for (const e of ch.events.values()) if (e.kind === "answer" && e.ask_id) answers.set(e.ask_id, e);
  const pending = pendingAsk(ch, answers);
  // need — шапка роли нужна перед следующей строкой модели: в начале, после сообщения человека, при смене модели или усилия
  let out = "", model = null, effort = null, need = true;
  for (const e of ch.events.values()) {
    if (e.kind === "turn_start") {
      if (e.model !== model || e.effort !== effort) need = true;
      model = e.model; effort = e.effort;
      continue;
    }
    if (e.kind === "user") {
      if (e.source === "answer") continue;
      out += `<div class="chuser"><div class="chbub">${esc(e.text)}</div></div>`;
      need = true;
      continue;
    }
    const shown = e.kind === "text" || e.kind === "tool" || e.kind === "ask";
    if (shown && need) { out += chatHead(role, model, effort); need = false; }
    if (e.kind === "text") out += `<div class="chtext">${chatMd(e.text)}</div>`;
    else if (e.kind === "tool") out += toolCard(ch, e);
    else if (e.kind === "ask") out += askCard(c, e, answers.get(e.id), pending === e);
    else if (e.kind === "system") out += pill(e.text || e.code, "sys");
    else if (e.kind === "turn_end" && e.reason === "interrupted") out += pill(T("Ход остановлен", "Turn stopped"));
    else if (e.kind === "turn_end" && e.reason === "error") out += pill(e.error || T("Ход закончился ошибкой", "The turn ended with an error"), "err");
  }
  return { html: out, pending };
}

// ---------- отрисовка ----------
const status = (ch) => (ch.status && ch.status.status) || "";
export const chatEnded = (c) => !!c.chat && ENDED.has(status(c.chat));
export const chatWorking = (c) => !!c.chat && status(c.chat) === RUNNING;
// Слово и цвет состояния вкладки чата для шапки (conInfo)
export function chatInfo(c) {
  const ch = c.chat;
  if (!ch || ch.phase === "loading") return { st: T("подключение…", "connecting…"), cls: "" };
  if (ch.phase === "gone") return { st: T("сессии нет", "no session"), cls: "fail" };
  if (ch.phase === "error") return { st: T("нет связи", "disconnected"), cls: "fail" };
  const st = status(ch);
  if (st === RUNNING) return { st: T("идёт", "running"), cls: "run" };
  if (st === "waiting") return { st: T("ждёт ответа", "waiting for your answer"), cls: "wait" };
  if (st === "failed") return { st: T("упала", "failed"), cls: "fail" };
  if (st === "stopped") return { st: T("завершена", "ended"), cls: "" };
  return { st: T("ждёт хода", "idle"), cls: "" };
}
export function chatPaint(c, bottom) {
  const ch = c.chat;
  if (!ch) return;
  const feed = ch.el.querySelector(".chfeed");
  const stick = bottom || feed.scrollHeight - feed.scrollTop - feed.clientHeight < 40;
  let html = "", pending = null;
  if (ch.phase === "none") html = c.note ? pill(c.note, "sys") : "";
  else if (ch.phase === "loading" && !ch.events.size) html = `<div class="chempty">${T("Загружаю историю…", "Loading the history…")}</div>`;
  else if (ch.phase === "gone") html = `<div class="chempty">${T("Сессии нет: её запись удалена или не найдена.", "No session: its record is deleted or not found.")}</div>`;
  else {
    ({ html, pending } = feedHtml(c));
    if (ch.phase === "error") html += pill(T("Нет связи со службой — переподключаюсь…", "No connection to the service — reconnecting…"), "err");
  }
  if (feed.dataset.html !== html) {
    // фокус в поле своего ответа вопроса: перерисовка его не сбрасывает
    const own = document.activeElement && document.activeElement.matches && document.activeElement.matches(".chown") ? document.activeElement.selectionStart : null;
    feed.innerHTML = html;
    feed.dataset.html = html;
    if (own !== null) { const i = feed.querySelector(".chown"); if (i) { i.focus(); i.setSelectionRange(own, own); } }
  }
  if (stick) feed.scrollTop = feed.scrollHeight;
  ch.pending = pending;
  paintWork(c);
  paintInput(c);
  paintFoot(c);
  paintContext(ch, chatEnded(c));
}
// Строка работы: три точки, что делает ход (инструмент, который идёт, иначе «Думаю»; между ходами — сжатие) и сколько он идёт
function paintWork(c) {
  const ch = c.chat, box = ch.el.querySelector(".chwork");
  const on = ch.phase === "ready" && status(ch) === RUNNING;
  box.hidden = !on;
  clearInterval(ch.timer);
  ch.timer = null;
  if (!on) return;
  let doing = null;
  for (const e of ch.events.values()) if (e.kind === "tool" && e.status === "running") doing = e;
  const what = ch.status.compacting ? T("Сжимаю контекст", "Compacting the context") : doing ? doing.title || doing.name || T("Команда", "Command") : T("Думаю", "Thinking");
  const at = Date.parse((ch.status && ch.status.turn_at) || "");
  const tick = () => {
    const s = Number.isFinite(at) ? Math.max(0, Math.round((Date.now() - at) / 1000)) : null;
    box.innerHTML = `<span class="chdots"><i></i><i></i><i></i></span><span class="chwt">${esc(what)}…</span>`
      + (s === null ? "" : `<span class="chwtime">${Math.floor(s / 60)}:${String(s % 60).padStart(2, "0")}</span>`);
  };
  tick();
  ch.timer = setInterval(tick, 1000);
}
function paintInput(c) {
  const ch = c.chat, box = ch.el.querySelector(".chin");
  const ended = ch.phase === "ready" && ENDED.has(status(ch));
  const mode = ch.phase === "none" ? "none" : ended ? "ended" : ch.phase === "gone" ? "gone" : "open";
  if (mode === "ended" || mode === "gone") {
    const key = mode + ch.sending;
    if (box.dataset.mode !== key) {
      box.dataset.mode = key;
      box.className = "chin chlock";
      box.innerHTML = mode === "gone" ? "" : `<span>${T("Сессия завершена", "The session has ended")}</span>`
        + `<button type="button" class="s" data-chcont="1"${ch.sending ? " disabled" : ""}>${T("Продолжить сессию", "Continue the session")}</button>`;
      box.hidden = mode === "gone";
    }
    return;
  }
  box.hidden = false;
  if (box.dataset.mode !== "input") {
    box.dataset.mode = "input";
    box.className = "chin";
    box.innerHTML = `<div class="chfiles"></div><textarea class="chtx" rows="2"></textarea>`
      + `<div class="chrow"><button type="button" class="chic" data-chattach="1" aria-label="${T("Приложить файл", "Attach a file")}" title="${T("Приложить файл", "Attach a file")}">${chIcon(CH_ATTACH, 16)}</button>`
      + `<input type="file" multiple hidden data-chfile="1"><span class="chhint">${T("Enter — отправить · Shift+Enter — новая строка", "Enter — send · Shift+Enter — new line")}</span>`
      + `<button type="button" class="chstop" data-chstop="1" aria-label="${T("Остановить ход", "Stop the turn")}" title="${T("Остановить ход", "Stop the turn")}" hidden><i></i></button>`
      + `<button type="button" class="chsend" data-chgo="1" aria-label="${T("Отправить", "Send")}" title="${T("Отправить", "Send")}">${chIcon(CH_SEND, 16)}</button></div>`;
    const ta = box.querySelector("textarea");
    ta.value = ch.text;
  }
  const ta = box.querySelector("textarea");
  ta.disabled = mode === "none";
  ta.placeholder = mode === "none" ? T("Сессии ещё нет — писать можно, когда она начнётся", "No session yet — you can write once it starts")
    : ch.pending ? T("Свой ответ на вопрос сессии…", "Your own answer to the session's question…") : T("Сообщение в сессию…", "Message to the session…");
  box.querySelector("[data-chattach]").disabled = mode === "none";
  box.querySelector("[data-chstop]").hidden = !(ch.phase === "ready" && status(ch) === RUNNING);
  box.querySelector("[data-chgo]").disabled = mode === "none" || ch.sending || (!ta.value.trim() && !ch.files.length);
  const files = box.querySelector(".chfiles");
  const fh = ch.files.map((f, i) => `<span class="chfile">${esc(f.name)}<button type="button" data-chunfile="${i}" aria-label="${T("Убрать файл", "Remove the file")}">×</button></span>`).join("");
  if (files.dataset.html !== fh) { files.innerHTML = fh; files.dataset.html = fh; }
  files.hidden = !ch.files.length;
}
function paintFoot(c) {
  const ch = c.chat, box = ch.el.querySelector(".chfoot");
  let cost = 0, tokens = 0, model = null, effort = null;
  for (const e of ch.events.values()) {
    if (e.kind === "usage") { cost += e.cost || 0; tokens += (e.input || 0) + (e.output || 0); }
    else if (e.kind === "turn_start") { model = e.model; effort = e.effort; }
  }
  const s = ch.status || {};
  const parts = [];
  const me = [s.model || model, s.effort || effort].filter(Boolean).join(" · ");
  if (me) parts.push(`<span>${esc(me)}</span>`);
  const context = contextButton(ch);
  if (context) parts.push(context);
  const spent = [cost ? `$${cost.toFixed(cost < 1 ? 3 : 2)}` : "", tokens ? `${kTok(tokens)} ${T("токенов", "tokens")}` : ""].filter(Boolean).join(" · ");
  if (spent) parts.push(`<span>${spent}</span>`);
  if (ch.sid) parts.push(`<span class="chsid">${esc(ch.sid)}</span>`);
  const html = parts.join("");
  if (box.dataset.html !== html) {
    const focused = !!document.activeElement && box.contains(document.activeElement);
    box.innerHTML = html;
    box.dataset.html = html;
    if (focused && context) box.querySelector("[data-cxtoggle]").focus({ preventScroll: true });
  }
  box.hidden = !parts.length;
}

// ---------- действия ----------
const sessionValue = (c, extra) => ({ action: extra.action, project: c.project && c.project !== "~home" ? c.project : undefined,
  value: Object.assign({ sid: c.chat.sid }, extra.value) });
async function chatAct(c, action, value, fail) {
  const ch = c.chat;
  ch.sending = true;
  chatPaint(c);
  try { await postAction(sessionValue(c, { action, value })); return true; }
  catch (e) { if (!e.silent) toastErr(fail + e.message); return false; }
  finally { if (c.chat === ch) { ch.sending = false; chatPaint(c); } }
}
// Порог сжатия этой сессии; отказ — уведомление, а окно возвращает прежний выбор
async function chatWindow(c, tokens) {
  try { await postAction(sessionValue(c, { action: "session_window", value: { tokens } })); return true; }
  catch (e) { if (!e.silent) toastErr(T("Порог сжатия не изменён: ", "The compaction threshold was not changed: ") + e.message); return false; }
}
const readFile = (f) => new Promise((ok, no) => {
  const r = new FileReader();
  r.onload = () => ok(String(r.result).replace(/^data:[^,]*,/, ""));
  r.onerror = () => no(r.error || new Error(f.name));
  r.readAsDataURL(f);
});
async function chatSend(c) {
  const ch = c.chat, ta = ch.el.querySelector(".chin textarea");
  const text = ta ? ta.value : ch.text;
  if (ch.sending || ch.phase === "none" || (!text.trim() && !ch.files.length)) return;
  const ask = ch.pending;
  // открыт вопрос из нескольких частей: набранный текст — свой ответ на текущую часть
  if (ask && ask.ask_kind !== "permission" && questionsOf(ask).length > 1) {
    const qs = questionsOf(ask), w = chatWiz(ch, ask), i = Math.min(w.step, qs.length - 1);
    if (!qs[i].custom) return toast(T("У этого вопроса нет своего ответа: выберите вариант", "This question takes no own answer: pick an option"));
    w.own[i] = text.trim();
    ta.value = ch.text = "";
    if (i < qs.length - 1) { w.step = i + 1; return chatPaint(c); }
    return chatAnswer(c, ask);
  }
  let files = [];
  try { files = await Promise.all(ch.files.map(async f => ({ name: f.name, data: await readFile(f) }))); }
  catch (e) { return toastErr(T("Файл не прочитан: ", "The file was not read: ") + e.message); }
  const task = c.task || undefined;
  if (await chatAct(c, "session_send", { text, task, files: files.length ? files : undefined }, T("Сообщение не ушло: ", "The message was not sent: "))) {
    ch.text = "";
    ch.files = [];
    const box = ch.el.querySelector(".chin textarea");
    if (box) box.value = "";
    chatPaint(c);
  }
}
// Ответ на вопрос: разрешение — once/always/reject; вопрос — по ответу на каждую часть, по порядку, одним session_answer
async function chatAnswer(c, ask) {
  const ch = c.chat, w = chatWiz(ch, ask);
  let value;
  if (ask.ask_kind === "permission") value = { ask_id: ask.id, reply: w.answers[0] };
  else {
    const qs = questionsOf(ask);
    if (qs.length === 1) {
      const own = (w.own[0] || "").trim();
      value = own && !(w.answers[0] || []).length ? { ask_id: ask.id, reply: [], text: own } : { ask_id: ask.id, reply: w.answers[0] || [], text: own || undefined };
    } else value = { ask_id: ask.id, reply: qs.map((q, i) => (w.own[i] || "").trim() || (w.answers[i] || []).join(", ")) };
  }
  await chatAct(c, "session_answer", value, T("Ответ не ушёл: ", "The answer was not sent: "));
}

function chatBind(c) {
  const el = c.chat.el;
  el.addEventListener("click", (ev) => {
    const ch = c.chat;
    if (!ch) return;
    const t = ev.target.closest("button, input");
    if (!t) return;
    const d = t.dataset;
    if (d.chtool) { ch.open.has(d.chtool) ? ch.open.delete(d.chtool) : ch.open.add(d.chtool); return chatPaint(c); }
    if (d.chall) { ch.all.add(d.chall); return chatPaint(c); }
    if (d.chattach) return el.querySelector("[data-chfile]").click();
    if (d.chunfile) { ch.files.splice(+d.chunfile, 1); return chatPaint(c); }
    if (d.chgo) return chatSend(c);
    if (d.chstop) return chatAct(c, "session_interrupt", {}, T("Ход не остановлен: ", "The turn was not stopped: "));
    if (d.chcont) return chatAct(c, "session_continue", {}, T("Сессия не продолжена: ", "The session was not continued: "));
    if (isContextClick(d)) return contextClick(ch, d, () => { if (c.chat === ch) chatPaint(c); }, (tokens) => chatWindow(c, tokens));
    const ask = ch.pending;
    if (!ask) return;
    const w = chatWiz(ch, ask);
    if (d.chpick !== undefined) {
      if (ask.ask_kind === "permission") { w.answers[0] = d.chpick; return chatPaint(c); }
      const qs = questionsOf(ask), i = Math.min(w.step, qs.length - 1), q = qs[i];
      const cur = new Set(w.answers[i] || []);
      if (q.multiple) { t.checked ? cur.add(d.chpick) : cur.delete(d.chpick); w.answers[i] = [...cur]; }
      else { w.answers[i] = [d.chpick]; w.own[i] = ""; if (i < qs.length - 1) w.step = i + 1; }
      return chatPaint(c);
    }
    if (d.chback) { w.step = Math.max(0, w.step - 1); return chatPaint(c); }
    if (d.chnext) { w.step += 1; return chatPaint(c); }
    if (d.chsend) return chatAnswer(c, ask);
  });
  el.addEventListener("input", (ev) => {
    const ch = c.chat;
    if (!ch) return;
    if (ev.target.matches(".chin textarea")) { ch.text = ev.target.value; return paintInput(c); }
    if (ev.target.matches(".chown") && ch.pending) {
      const qs = questionsOf(ch.pending), w = chatWiz(ch, ch.pending), i = Math.min(w.step, qs.length - 1);
      w.own[i] = ev.target.value;
      if (ev.target.value.trim() && !qs[i].multiple) w.answers[i] = [];
      chatPaint(c);
    }
  });
  el.addEventListener("change", (ev) => {
    const ch = c.chat;
    if (!ch || !ev.target.matches("[data-chfile]")) return;
    ch.files.push(...ev.target.files);
    ev.target.value = "";
    chatPaint(c);
  });
  el.addEventListener("keydown", (ev) => {
    if (!ev.target.matches(".chin textarea") || ev.key !== "Enter" || ev.shiftKey || ev.isComposing) return;
    ev.preventDefault();
    chatSend(c);
  });
}
