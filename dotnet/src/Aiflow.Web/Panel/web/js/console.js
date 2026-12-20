// Session consoles: terminals, connections, tear-off windows.
// Moved from the inline script of ui.html; main.js calls initConsole() in the old statement order.
import { S } from "./state.js";
import { $, CON_WIN, SERVER, T, TOKEN, api, postAction, toast, toastErr } from "./core.js";
import { paintSteps } from "./columns.js";
import { boardRepaint, openOutside } from "./render.js";
import { conDetach, conPaint } from "./console-panel.js";
import { conLog } from "./conlog.js";
import { conImages } from "./console-images.js";

// ---------- консоли сессий ----------
// Только локальная панель: служба держит терминал (PTY) с claude attach / --resume, панель смотрит в него по WebSocket
// и рисует xterm.js. Закрытое окно панели консоль не останавливает: открытые вкладки и активная помнятся в
// localStorage и восстанавливаются вместе с прокруткой. × на вкладке завершает только attach — сессия работает дальше.
// Вкладка задачи помнит sid и снова зовёт open_session, вкладка координатора — open_orchestrator.
// mode: "tabs" — колонка показывает консоли (и «Открытых сессий нет», когда вкладок не осталось), "steps" — «Текущие шаги».
// Закрытие последней вкладки режим не меняет: колонка остаётся той же ширины.
export const CON = { tabs: [], active: null, wide: false, mode: "steps" };
export const CON_KEY = "aiflow.consoles";
// Координатор aiflow — один чат в домашней папке aiflow на все проекты: вкладка «h», проект консоли службы «~home»
export const CON_HOME = "~home";
export const conKey = (project, task) => project === CON_HOME ? "h" : task ? `t|${project}|${task}` : `c|${project}`;
export const conAction = (c) => c.task ? (c.kind === "reviewer" ? "open_reviewer" : "open_session") : "open_orchestrator";
export const conTab = (key) => CON.tabs.find(c => c.key === key);
export const conIcon = (d, size) => `<svg viewBox="0 0 ${size} ${size}" aria-hidden="true"><path d="${d}" fill="none" stroke="currentColor" stroke-width="${size === 10 ? 1.5 : 1.4}" stroke-linecap="round" stroke-linejoin="round"/></svg>`;
export const CON_WIDE = "M9.5 2.5h4v4M6.5 13.5h-4v-4M13.5 2.5l-4 4M2.5 13.5l4-4";
export const CON_NARROW = "M6.5 2.5v4h-4M9.5 13.5v-4h4M2.5 2.5l4 4M13.5 13.5l-4-4";
export const CON_OFF = "M6 2.5h7.5V10M2.5 6h7.5v7.5H2.5z";
export const CON_EXT = "M9 2.5h4.5V7M13.5 2.5L7.5 8.5M12 9.5v3a1 1 0 0 1-1 1H3.5a1 1 0 0 1-1-1V5a1 1 0 0 1 1-1h3";
const CON_THEME = { background: "#181C19", foreground: "#E3E7E3", cursor: "#E3E7E3", cursorAccent: "#181C19", selectionBackground: "rgba(227, 231, 227, .28)" };
let conEnc;

// Консоль в отдельном окне. Терминал один: он либо во вкладке панели, либо в своём окне. Окно и панели говорят через
// BroadcastChannel: dock (окно → панель: верни вкладку) и docked (панель → окно), ping (панель: кто держит терминал?)
// и here (окно: я), focus (панель → окно: покажись). aiflow.consoles.out — терминалы, вынесенные в окна этого профиля
// браузера: панель после перезагрузки не возвращает себе те, чьё окно ещё отвечает.
const CON_OUT = "aiflow.consoles.out";
let CON_BC;
export function conOut() {
  try { const v = JSON.parse(localStorage.getItem(CON_OUT) || "[]"); return Array.isArray(v) ? v.filter(x => typeof x === "string") : []; }
  catch (e) { return []; }
}
export function conOutSet(ids) { try { localStorage.setItem(CON_OUT, JSON.stringify([...new Set(ids)])); } catch (e) {} }
export const conOutAdd = (id) => { if (id) conOutSet([...conOut(), id]); };
export const conOutDrop = (id) => { if (id) conOutSet(conOut().filter(x => x !== id)); };
// Какие из терминалов сейчас держат окна: ответ here за полсекунды
export function conHeld(ids) {
  if (!ids.length || !CON_BC) return Promise.resolve(new Set());
  return new Promise(done => {
    const held = new Set();
    const on = (e) => { const m = e.data || {}; if (m.type === "here" && ids.includes(m.terminal)) held.add(m.terminal); };
    CON_BC.addEventListener("message", on);
    for (const id of ids) CON_BC.postMessage({ type: "ping", terminal: id });
    setTimeout(() => { CON_BC.removeEventListener("message", on); done(held); }, 500);
  });
}
// Терминал, который служба отдала панели, уже открыт в своём окне: окно выходит вперёд, вкладка не открывается
async function conElsewhere(terminal, quiet) {
  if (CON_WIN || !terminal || !conOut().includes(terminal) || !(await conHeld([terminal])).has(terminal)) return false;
  CON_BC.postMessage({ type: "focus", terminal });
  if (!quiet) toast(T("Эта консоль открыта в отдельном окне", "This console is open in its own window"));
  return true;
}

export function conSave() {
  if (CON_WIN) return;  // окно консоли не трогает вкладки панели
  // live: консоль шла — после перезапуска службы вкладка откроет свою сессию снова (conRestore, conRevive)
  const tabs = CON.tabs.map(c => ({ project: c.project, task: c.task, sid: c.sid, terminal: c.terminal, kind: c.kind, live: c.state === "running" || !!c.revive, pinned: !!c.pinned }));
  try { localStorage.setItem(CON_KEY, JSON.stringify({ tabs, active: CON.active, wide: CON.wide, mode: CON.mode })); } catch (e) {}
}
export function conAdd(project, task, kind) {
  const key = conKey(project, task);
  let c = conTab(key);
  if (!c) {
    c = { key, project, task: task || null, kind, pinned: false, sid: null, terminal: null, state: "none", exitCode: null, conn: "", busy: false,
      term: null, fit: null, el: null, ws: null };
    CON.tabs.push(c);
  }
  return c;
}
export function conDropWs(c) {
  const ws = c.ws;
  c.ws = null;
  if (!ws) return;
  ws.onopen = ws.onmessage = ws.onclose = null;
  try { ws.close(); } catch (e) {}
}
// Ответ действия с target "panel": {terminal, kind, sid}; terminal null — у задачи ещё нет сессии (kind "none")
function conBind(c, terminal, sid, kind) {
  if (CON_WIN && c.terminal !== terminal) conWinMove(c.terminal, terminal);
  if (kind) c.kind = kind;
  if (sid) c.sid = sid;
  c.revive = false;  // вкладку открыли (сама или «Продолжить»): снова открывать её после перезапуска службы не нужно
  if (!terminal) { conDropWs(c); c.terminal = null; c.state = "none"; c.conn = ""; return; }
  if (c.terminal === terminal && c.ws && c.state === "running") return;  // та же консоль уже показана
  c.terminal = terminal;
  c.state = "running";
  c.exitCode = null;
  conLog("bind", c);
  conConnect(c);
}

async function conTerm(c) {
  if (c.term) return c.term;
  if (!window.Terminal || !window.FitAddon) throw new Error("xterm.js");
  // xterm меряет знак при открытии: шрифт должен быть уже загружен, иначе сетка разойдётся с текстом
  // Cascadia Mono — локальный шрифт, загрузки не требует; JetBrains Mono грузим всегда: он запасной.
  try { await document.fonts.load('14px "JetBrains Mono"'); } catch (e) {}
  if (c.term) return c.term;
  const el = document.createElement("div");
  el.className = "cterm";
  el.hidden = CON.active !== c.key;
  // xterm открывается во внутреннем блоке без отступов: FitAddon считает строки по высоте родителя вместе с padding,
  // и при отступах на .cterm экран выходил за нижний край окна
  const host = document.createElement("div");
  host.className = "ctermhost";
  el.append(host);
  $("clog").append(el);
  // Курсор — тонкая черта (cursorWidth 1 — один CSS-пиксель). Мигает в простое: conCursorBusy выключает мигание на
  // ввод и включает через CON_IDLE_MS, иначе xterm начинает мигание заново при каждом нажатии.
  // lineHeight 1: при большей высоте строки блочные знаки (логотип claude ▐▛███▜▌) не смыкаются по вертикали — между
  // строками полосы, а ячейка выше обычной, и логотип выходит узким.
  // Шрифт: у Cascadia Mono строка (ascent+descent) около 1.17 em, у JetBrains Mono около 1.32 em, а xterm не принимает
  // lineHeight меньше 1 — с Cascadia ячейка ниже и логотип по пропорциям как в Windows Terminal. Размер 14px: при
  // devicePixelRatio 1.5 ширина ячейки чётная (≈12 device px); при нечётной квадрантные знаки (▛ ▜) режут ячейку
  // пополам, и WebGL оставляет шов в один пиксель — полосы над глазами логотипа.
  const term = new Terminal({ fontFamily: '"Cascadia Mono", "JetBrains Mono", ui-monospace, Consolas, monospace', fontSize: 14, lineHeight: 1,
    cursorStyle: "bar", cursorWidth: 1, cursorInactiveStyle: "bar", cursorBlink: true, scrollback: 10000, theme: CON_THEME,
    linkHandler: { activate: (e, uri) => conOpenLink(uri), allowNonHttpProtocols: false } });
  const fit = new FitAddon.FitAddon();
  term.loadAddon(fit);
  term.open(host);
  // WebGL-отрисовка рисует блочные знаки (логотип claude: ▐▛███▜▌) точно по ячейке; DOM-отрисовка даёт полосы.
  // Нет WebGL — остаётся DOM-отрисовка.
  if (window.WebglAddon) {
    try { const gl = new WebglAddon.WebglAddon(); gl.onContextLoss(() => gl.dispose()); term.loadAddon(gl); } catch (e) {}
  }
  conCursorReset(c);
  conCursorDefer(c, term);
  conImages(c, term);
  term.onData(d => { conCursorBusy(c); conSend(c, conEnc.encode(d)); });
  term.onBinary(d => conSend(c, Uint8Array.from(d, ch => ch.charCodeAt(0) & 255)));
  // размер, подогнанный под окно, уходит службе; размер, повторённый за владельцем (c.mirror), — нет
  term.onResize(({ cols, rows }) => { if (!c.mirror) conSendSize(c, cols, rows); });
  // Один терминал могут смотреть несколько окон; размер экрана программы задаёт то, где печатают или что активировали
  // последним. Фокус заново сообщает размер этого окна с claim: служба применяет его сразу.
  if (term.textarea) term.textarea.addEventListener("focus", () => conClaim(c));
  Object.assign(c, { term, fit, el });
  return term;
}
const CON_IDLE_MS = 700;   // тишина ввода, после которой курсор снова мигает
const CON_HIDE_MS = 1000;  // столько поток должен держать курсор скрытым (CSI ?25l без CSI ?25h), чтобы он пропал
// Ввод пользователя выключает мигание и включает его через CON_IDLE_MS: иначе xterm начинает мигание заново при
// каждом нажатии, и под набором текста оно идёт рывками. Вывод мигание не трогает: xterm перезапускает его, только
// если после записи курсор стоит в другом месте, а кадр TUI (спиннер, строка состояния) возвращает курсор в позицию
// ввода — пока агент работает, курсор мигает как обычно.
function conCursorBusy(c) {
  const t = c.term;
  if (!t) return;
  if (t.options.cursorBlink) t.options.cursorBlink = false;
  clearTimeout(c.blinkT);
  c.blinkT = setTimeout(() => { if (c.term === t) t.options.cursorBlink = true; }, CON_IDLE_MS);
}
// Вывод пишется в xterm как пришёл. Консоль службы (ConPTY из файлов aiflow) присылает кадр TUI одним сообщением:
// CSI ?25l, весь экран и CUP в позицию ввода; CSI ?25h приходит отдельным сообщением через 50–400 мс, а за это время
// часто приходят новые кадры. Скрытие курсора на этот промежуток гасило бы его между нажатиями и во время работы
// агента, поэтому оно откладывается (conCursorDefer).
// Сообщение может кончаться посреди управляющей последовательности (или знака UTF-8): незаконченный хвост ждёт в
// c.carry и идёт в начало следующего сообщения. Так каждый term.write кончается в исходном состоянии разборщика xterm,
// и метка скрытия (conCursorDefer), записанная между сообщениями, не рвёт чужую последовательность.
const CON_CARRY_MAX = 1 << 20;  // хвост длиннее (бесконечная OSC) уходит как есть
// Длина начала bytes, после которого разборщик в исходном состоянии: вне ESC-, CSI- и строковых (OSC, DCS…)
// последовательностей и не посреди знака UTF-8. Состояния: 0 — обычный текст, 1 — после ESC, 2 — CSI, 3 — строка,
// 4 — ESC внутри строки, 5 — промежуточные байты ESC-последовательности.
function conCut(bytes) {
  let st = 0, need = 0, cut = 0;
  for (let i = 0; i < bytes.length; i++) {
    const b = bytes[i];
    if (b === 0x18 || b === 0x1a) { st = 0; need = 0; }  // CAN и SUB обрывают последовательность
    else if (st === 0) {
      if (b === 0x1b) { st = 1; need = 0; }
      else if (need > 0 && (b & 0xc0) === 0x80) need--;
      else need = b >= 0xf0 && b < 0xf8 ? 3 : b >= 0xe0 && b < 0xf0 ? 2 : b >= 0xc0 && b < 0xe0 ? 1 : 0;
    } else if (st === 2) { if (b >= 0x40 && b <= 0x7e) st = 0; else if (b === 0x1b) st = 1; }
    else if (st === 3) { if (b === 0x07) st = 0; else if (b === 0x1b) st = 4; }
    else if (st === 5) { if (b >= 0x30 && b <= 0x7e) st = 0; else if (b === 0x1b) st = 1; }
    else if (st === 4 && b === 0x5c) st = 0;  // ESC \ — конец строки
    else {  // после ESC (и ESC внутри строки, за которым не «\»: строка кончилась, началась новая последовательность)
      st = b === 0x5b ? 2 : b === 0x5d || b === 0x50 || b === 0x58 || b === 0x5e || b === 0x5f ? 3
        : b >= 0x20 && b <= 0x2f ? 5 : b === 0x1b ? 1 : 0;
    }
    if (st === 0 && need === 0) cut = i + 1;
  }
  return cut;
}
function conWrite(c, term, chunk) {
  let all = chunk;
  if (c.carry.length) {
    all = new Uint8Array(c.carry.length + chunk.length);
    all.set(c.carry); all.set(chunk, c.carry.length);
  }
  const cut = all.length > CON_CARRY_MAX ? all.length : conCut(all);
  c.carry = all.slice(cut);
  if (cut) conAltWrite(c, term, all.subarray(0, cut));
}
// claude attach кончается выходом из второго экрана (CSI ?1049l) и печатает на основном «Session … has exited. Resume
// this session with: claude --resume …»: чат пропадал, в консоли оставалась только эта надпись. У вкладки attach выход
// из второго экрана не пишется в xterm: он и всё после него ждут в c.held, на экране остаётся последний экран сессии.
// Второй экран вернулся (CSI ?1049h: attach шёл дальше) — придержанное идёт в терминал, как пришло. Новое подключение
// (conCursorReset) придержанное забывает: служба пришлёт всю прокрутку заново.
const CON_ALT_OFF = /\x1b\[\?(?:1049|1047|47)l/, CON_ALT_ON = /\x1b\[\?(?:1049|1047|47)h/;
const CON_HELD_MAX = 1 << 20;  // придержано больше — attach явно идёт дальше без второго экрана: вывод идёт как есть
const conLatin = new TextDecoder("latin1");  // байт — один знак: номера знаков совпадают с номерами байтов
function conAltWrite(c, term, bytes) {
  if (c.kind !== "attach") return term.write(bytes);
  const s = conLatin.decode(bytes);
  let from = 0;
  if (c.held) {
    const on = s.search(CON_ALT_ON);
    const size = c.held.reduce((n, h) => n + h.length, bytes.length);
    if (on < 0 && size <= CON_HELD_MAX) { c.held.push(bytes); return; }
    for (const h of c.held) term.write(h);
    c.held = null;
    if (on < 0) return term.write(bytes);
    from = on;
  }
  const off = s.slice(from).search(CON_ALT_OFF);
  if (off < 0) return term.write(bytes);
  if (from + off) term.write(bytes.subarray(0, from + off));
  c.held = [bytes.subarray(from + off)];
}
// Отложенное скрытие. CSI ?25l проглатывается и включает отсрочку (c.defer) с таймером CON_HIDE_MS; CSI ?25h её
// снимает. Если отсрочка дожила до таймера, в очередь записи xterm идёт метка CSI ?25;9999l: при разборе, если
// отсрочка ещё идёт, xterm сам обрабатывает её как скрытие (режим 25; неизвестный режим 9999 пропускает). Обработчики
// стоят в разборщике, поэтому порядок CSI ?25l/h и метки — порядок потока, а не прихода сообщений.
// Программа, которая действительно прячет курсор, прячет его на CON_HIDE_MS позже.
// c.defer — отсрочка идёт, c.hideT — таймер метки скрытия.
const CON_DEFER_HIDE = "\x1b[?25;9999l";
function conCursorDefer(c, term) {
  term.parser.registerCsiHandler({ prefix: "?", final: "l" }, (p) => {
    if (p.length === 2 && p[0] === 25 && p[1] === 9999) { if (!c.defer) return true; c.defer = false; return false; }
    if (p.length !== 1 || p[0] !== 25) return false;
    if (!c.defer) {
      c.defer = true;
      clearTimeout(c.hideT);
      c.hideT = setTimeout(() => { c.hideT = null; if (c.term === term && c.defer) term.write(CON_DEFER_HIDE); }, CON_HIDE_MS);
    }
    return true;
  });
  term.parser.registerCsiHandler({ prefix: "?", final: "h" }, (p) => {
    if (p.length === 1 && p[0] === 25) { c.defer = false; clearTimeout(c.hideT); c.hideT = null; }
    return false;
  });
}
function conCursorReset(c) {
  clearTimeout(c.hideT);
  Object.assign(c, { carry: new Uint8Array(0), hideT: null, defer: false, held: null });
}
// Ссылки консоли (OSC 8). Без своего обработчика xterm спрашивает confirm «ссылка может быть опасной» и открывает
// вкладку через window.open() — после диалога браузер считает его всплывающим окном и блокирует: клик ничего не делал.
// Ссылка на эту же панель (#open=… из aiflow enqueue/status, хост 127.0.0.1 или localhost) открывается здесь же;
// в вынесенном окне консоли и для остальных ссылок — снаружи, как прочие ссылки панели.
const LOOPBACK = ["127.0.0.1", "localhost", "[::1]"];
function conOpenLink(uri) {
  let u;
  try { u = new URL(uri, location.href); } catch (e) { return; }
  if (u.protocol !== "http:" && u.protocol !== "https:") return;
  const here = u.origin === location.origin
    || (u.protocol === location.protocol && u.port === location.port
      && LOOPBACK.includes(u.hostname) && LOOPBACK.includes(location.hostname));
  if (here && !CON_WIN && u.pathname === "/" && u.hash.length > 1) { location.hash = u.hash; return; }
  openOutside(u.href);
}
export function conSend(c, bytes) { if (c.state === "running" && c.ws && c.ws.readyState === WebSocket.OPEN) c.ws.send(bytes); }
function conSendText(c, o) { if (c.ws && c.ws.readyState === WebSocket.OPEN) c.ws.send(JSON.stringify(o)); }
// Размер экрана программы один, у окна-владельца (служба шлёт {type:"size",cols,rows,owner}). Владелец подгоняет
// терминал под своё окно; остальные показывают его в размере службы (c.pty: меньшее окно обрезает правый и нижний
// край, большее оставляет пустое место), чтобы нарисованное для владельца не переносилось. Свой подогнанный размер
// окно всё равно сообщает (без claim): служба применит его, когда окно станет владельцем.
// c.owner — null, пока служба размера не прислала (подгонка как раньше); c.sent — последний сообщённый свой размер.
function conVisible(c) { return !!(c && c.fit && c.el && !c.el.hidden && c.el.offsetParent); }
function conOwnSize(c) {
  if (!conVisible(c)) return null;  // у скрытого блока FitAddon предлагает 2×1
  let d;
  try { d = c.fit.proposeDimensions(); } catch (e) { return null; }
  return d && Number.isFinite(d.cols) && Number.isFinite(d.rows) && d.cols > 0 && d.rows > 0 ? { cols: d.cols, rows: d.rows } : null;
}
function conSendSize(c, cols, rows, claim) {
  if (!c.ws || c.ws.readyState !== WebSocket.OPEN) return;
  c.sent = `${cols}x${rows}`;
  conSendText(c, claim ? { type: "resize", cols, rows, claim: true } : { type: "resize", cols, rows });
}
// окно активировали (фокус, стало видно, показана вкладка): размер программы — его
export function conClaim(c) {
  const d = conOwnSize(c);
  if (d) conSendSize(c, d.cols, d.rows, true);
}
function conSize(c, m) {
  if (!Number.isInteger(m.cols) || !Number.isInteger(m.rows)) return;
  c.pty = { cols: m.cols, rows: m.rows };
  c.owner = m.owner === true;
  conFit(c);
}
export function conFit(c) {
  if (!conVisible(c)) return;
  // Кончившаяся консоль размер не меняет. Экран TUI перерисовывает сама программа после ресайза, а её уже нет; xterm
  // второй экран не переносит — уменьшение обрезало строки навсегда, и обратное расширение их не возвращало.
  // Терминал остаётся в последнем размере: меньшее окно обрезает край (.ctermhost overflow: hidden), большее — пустое место.
  if (c.state !== "running") return;
  if (c.owner === false && c.pty) {
    const d = conOwnSize(c);
    if (d && c.sent !== `${d.cols}x${d.rows}`) conSendSize(c, d.cols, d.rows);
    if (c.term.cols !== c.pty.cols || c.term.rows !== c.pty.rows) {
      c.mirror = true;  // onResize срабатывает внутри resize: повторённый размер не уходит службе как свой
      try { c.term.resize(c.pty.cols, c.pty.rows); } catch (e) {} finally { c.mirror = false; }
    }
  } else {
    try { c.fit.fit(); } catch (e) { /* размер ещё не известен */ }
  }
  // лента сессий появляется после первой подгонки: окно уменьшилось, а экран TUI уже нарисован выше, — без этого консоль остаётся сдвинутой вниз с полосой прокрутки
  try { c.term.scrollToBottom(); } catch (e) {}
}

export async function conConnect(c) {
  conDropWs(c);
  const id = c.terminal;
  c.conn = "connecting";
  conPaint();
  let term;
  try { term = await conTerm(c); } catch (e) { c.conn = "error"; return conPaint(); }
  if (!conTab(c.key) || c.terminal !== id || c.ws) return;  // пока грузился шрифт, вкладку закрыли или переоткрыли
  // вкладку показали до создания терминала (conShow): поле ввода получает фокус, если она всё ещё активна
  if (c.wantFocus) { c.wantFocus = false; if (CON.active === c.key) requestAnimationFrame(() => term.focus()); }
  term.reset();  // служба пришлёт всю прокрутку заново
  conCursorReset(c);
  Object.assign(c, { owner: null, pty: null, sent: "" });  // размер и владельца служба пришлёт заново
  const ws = new WebSocket(`${location.protocol === "https:" ? "wss" : "ws"}://${location.host}/api/terminal/${encodeURIComponent(id)}/ws?token=${encodeURIComponent(TOKEN)}`);
  ws.binaryType = "arraybuffer";
  c.ws = ws;
  ws.onopen = () => {
    c.conn = "open";
    conLog("ws_open", c);
    conFit(c);
    const d = conOwnSize(c) || { cols: term.cols, rows: term.rows };
    // вкладка показана в активном окне: размер программы — этого окна
    conSendSize(c, d.cols, d.rows, CON.active === c.key && document.hasFocus() && conVisible(c));
    conPaint();
  };
  ws.onmessage = (e) => {
    if (typeof e.data !== "string") return conWrite(c, term, new Uint8Array(e.data));
    let m;
    try { m = JSON.parse(e.data); } catch (x) { return; }
    if (m.type === "size") return conSize(c, m);
    if (m.type === "exit") { c.state = "exited"; c.exitCode = m.code; conLog("exit", c, { code: m.code }); conSave(); }
    else if (m.type === "elsewhere") { c.state = "elsewhere"; conLog("elsewhere", c, { code: m.code ?? null }); conSave(); }  // live: false — кончившуюся консоль перезапуск службы не откроет
    conPaint();
  };
  ws.onclose = (e) => {
    if (c.ws !== ws) return;
    conLog("ws_close", c, { code: e && e.code });
    c.ws = null;
    // конец консоли служба сообщает до закрытия; закрытие без него — обрыв связи или консоли уже нет
    if (c.state === "running") conCheck(c);
    else { c.conn = ""; conPaint(); }
  };
}
// Служба не ответила (она перезапускается): c.recheck — conTick проверит ещё раз, когда состояние снова придёт.
// Консоли больше нет (службу перезапускали, например после обновления): c.revive — conTick откроет сессию снова.
export async function conCheck(c) {
  const id = c.terminal;
  let list = null;
  try { list = (await api("GET", "/api/terminals")).data.terminals || []; } catch (e) { /* служба не отвечает */ }
  if (c.terminal !== id) return;  // пока шёл запрос, вкладку привязали к другой консоли (шаг доверия сменился координатором)
  const info = list && list.find(x => x.id === id);
  c.recheck = !list;
  if (list && !info) { c.state = "exited"; c.conn = ""; c.revive = true; }  // службу перезапускали: консоли больше нет
  else if (info && info.state !== "running") { c.state = info.state; c.exitCode = info.exitCode; c.conn = ""; }  // конец без события: показать его
  else c.conn = "error";
  conLog("check", c, { why: !list ? "no answer" : !info ? "gone" : info.state, code: info ? info.exitCode ?? null : null });
  conSave();  // live в сохранённых вкладках: кончилась — false, пропала при перезапуске службы — true (revive)
  conPaint();
}

// Открыть сессию в консоли панели: действие выбирает сессию (attach или resume) и отдаёт её терминал.
// quiet — вызов самой вкладки (сессия задачи появилась): активная вкладка не меняется.
export async function conOpen(action, project, task, sid, quiet) {
  if (project === CON_HOME) return conOpenHome(false, quiet);
  const tid = action === "open_orchestrator" ? null : task || null;
  const had = conTab(conKey(project, tid));
  if (had && had.busy) return quiet ? undefined : conShow(had.key);
  if (had) had.busy = true;
  try {
    const d = await postAction({ action, project, id: tid || undefined, sid: sid || undefined, target: "panel" });
    if (await conElsewhere(d.terminal, quiet)) { if (had) had.busy = false; return; }
    const c = conAdd(project, tid, d.kind);
    c.busy = false;
    conBind(c, d.terminal || null, d.sid, d.kind);
    if (!quiet || CON.active === c.key) conShow(c.key);
    else { conSave(); conPaint(); boardRepaint(); }
    if (d.moved) toast(T("Эта сессия остановлена: открыто её продолжение", "That session is stopped: its continuation is opened"));
    else if (action === "open_orchestrator" && d.started) toast(T("Запустил координатора: напишите в консоли, что сделать", "Started the coordinator: write in the console what to do"));
  } catch (e) {
    if (had) had.busy = false;
    if (!e.silent && !quiet) toastErr(T("Консоль не открылась: ", "The console did not open: ") + e.message);
  }
}
// Координатор aiflow: вкладка видна сразу («подключение…»), действие без проекта находит или запускает его чат.
// Не открылся — вкладка «завершена» с «Продолжить».
// Папка aiflow не в доверенных у Claude Code: служба отдаёт терминал с интерактивным claude (kind "trust"), там пользователь
// отвечает на запрос. Пока вкладка в этом шаге, раз в 2 с спрашиваем home_trusted; доверили — одна автоматическая
// повторная попытка открыть координатора (auto), дальше — только «Продолжить» руками, без цикла запусков.
// quiet — вызов самой вкладки (консоль открывается снова после перезапуска службы): активная вкладка не меняется.
export async function conOpenHome(auto, quiet) {
  const c = conAdd(CON_HOME, null, "coordinator");
  const show = () => quiet && CON.active !== c.key ? (conSave(), conPaint()) : conShow(c.key);
  if (c.busy) return show();
  if (!auto) c.trustRetried = false;
  c.busy = true;
  if (c.state !== "running") { c.conn = "connecting"; c.state = "exited"; }
  show();
  try {
    const d = await postAction({ action: "open_orchestrator", home: true, target: "panel" });
    c.busy = false;
    if (await conElsewhere(d.terminal, quiet)) return conRemove(c);
    conBind(c, d.terminal || null, d.sid, d.kind);
    if (d.trust) {
      if (!c.trustRetried) conTrustWatch(c);
      return show();
    }
    show();
    if (d.started) toast(T("Запустил координатора aiflow: напишите в консоли, что сделать", "Started the aiflow coordinator: write in the console what to do"));
  } catch (e) {
    c.busy = false;
    if (c.conn === "connecting") c.conn = "";
    conPaint();
    if (!e.silent) toastErr(T("Координатор не открылся: ", "The coordinator did not open: ") + e.message);
  }
}
export function conTrustWatch(c) {
  if (c.trustTimer) return;
  c.trustTimer = setInterval(async () => {
    if (!conTab(c.key) || c.kind !== "trust" || c.busy) {
      if (!conTab(c.key) || c.kind !== "trust") { clearInterval(c.trustTimer); c.trustTimer = null; }
      return;
    }
    let trusted = false;
    try { trusted = !!(await postAction({ action: "home_trusted" })).trusted; } catch (e) { return; }
    if (!trusted || c.kind !== "trust" || !conTab(c.key)) return;
    clearInterval(c.trustTimer);
    c.trustTimer = null;
    c.trustRetried = true;
    conOpenHome(true);
  }, 2000);
}
export function conShow(key) {
  CON.active = conTab(key) ? key : null;
  CON.mode = CON.active ? "tabs" : "steps";
  S.conPickOpen = false;
  if (CON.active) {
    if (!S.stepsOpen && matchMedia("(max-width: 1439px)").matches) { S.stepsOpen = true; paintSteps(); }
  } else CON.wide = false;
  conSave();
  conPaint();
  boardRepaint();
  const c = conTab(CON.active);
  // Терминал новой вкладки создаётся позже (conConnect ждёт ответ службы и шрифт): фокус ставит conConnect по c.wantFocus
  if (c && c.term) requestAnimationFrame(() => c.term.focus());
  else if (c) c.wantFocus = true;
}
// Убрать вкладку из панели, не закрывая её терминал службы
function conRemove(c) {
  const i = CON.tabs.indexOf(c);
  if (i < 0) return;
  CON.tabs.splice(i, 1);
  conDropWs(c);
  clearTimeout(c.blinkT);
  conCursorReset(c);
  c.imgs = null;
  if (c.term) c.term.dispose();
  if (c.el) c.el.remove();
  if (CON.active === c.key) CON.active = CON.tabs.length ? CON.tabs[Math.max(0, i - 1)].key : null;
  // последняя вкладка закрыта в режиме вкладок: колонка остаётся в нём («Открытых сессий нет») и той же ширины
  if (CON.mode !== "tabs" && !CON.active) CON.wide = false;
  conSave();
  conPaint();
  boardRepaint();
}
export async function conClose(key) {
  const c = conTab(key);
  if (!c) return;
  conLog("tab_close", c);
  conRemove(c);
  boardRepaint();  // метки «в консоли» уходят с доски вместе с вкладкой
  if (!c.terminal) return;
  try { await api("DELETE", "/api/terminal/" + encodeURIComponent(c.terminal)); }
  catch (e) { if (!e.silent && e.status !== 404) toastErr(T("Консоль не закрылась: ", "The console did not close: ") + e.message); }
}
// «Вынести в окно»: тот же терминал службы открывается в окне /terminal/<id> (оно снова получает всю прокрутку),
// вкладка уходит из панели без DELETE. Только у идущей консоли.
export function conTearOff(c) {
  if (CON_WIN || !c.terminal || c.state !== "running") return;
  const id = c.terminal, box = $("cbody");
  const size = `width=${Math.max(480, box.offsetWidth || 760)},height=${Math.max(360, box.offsetHeight || 640)}`;
  const w = window.open("/terminal/" + encodeURIComponent(id), "aiflow-terminal-" + id, "popup," + size);
  if (!w) return toast(T("Окно не открылось: браузер не разрешил всплывающее окно", "The window did not open: the browser blocked the popup"));
  conOutAdd(id);
  conRemove(c);
}
// Панель: окно возвращает свою консоль. Вкладка задачи (или координатора) берётся та же или новая, в виде терминала.
async function conDocked(m) {
  if (!m.project) return;
  const c = conAdd(m.project, m.task || null, m.kind || (m.task ? "attach" : "coordinator"));
  if (m.terminal) {
    if (c.terminal && c.terminal !== m.terminal) await conDetach(c);  // у вкладки была другая консоль: её attach не нужен
    conBind(c, m.terminal, m.sid, m.kind);
  } else if (m.view === "text" && c.task) {  // старое окно: в нём был текст завершённой сессии — вкладка в терминале «завершена»
    if (c.terminal) await conDetach(c);
    Object.assign(c, { sid: m.sid || c.sid, state: "exited" });
    conLog("docked", c, { why: "old text view" });
  }
  conOutDrop(m.terminal);
  conShow(c.key);
  CON_BC.postMessage({ type: "docked", ref: m.ref, terminal: m.terminal || null });
}
// Окно: терминал сменился («Продолжить», другая сессия из ленты) — список вынесенных и адрес окна идут за ним
function conWinMove(old, next) {
  conOutDrop(old);
  if (!next) return;
  conOutAdd(next);
  try { history.replaceState(null, "", "/terminal/" + encodeURIComponent(next)); } catch (e) {}
}
// Окно: «Вернуть в панель». Нет панели, которая ответит за 1,5 с, — окно само становится панелью и подхватит консоль.
let conDockTimer = 0;
export const CON_DOCK_KEY = "aiflow.consoles.dock";
export function conDock() {
  const c = CON.tabs[0];
  if (!c || S.conDocking) return;
  S.conDocking = Math.random().toString(36).slice(2);  // пока идёт возврат, закрытие окна не закрывает консоль
  conOutDrop(c.terminal);
  // если панелью станет само окно, она откроет эту вкладку (conRestore), а не список без активной вкладки
  try { sessionStorage.setItem(CON_DOCK_KEY, c.key); } catch (e) {}
  if (!CON_BC) return location.replace("/");
  CON_BC.postMessage({ type: "dock", ref: S.conDocking, terminal: c.terminal, project: c.project, task: c.task, kind: c.kind, sid: c.sid });
  conDockTimer = setTimeout(() => location.replace("/"), 1500);
  conPaint();
}

// The top-level statements of this part of the old script, in their order.
export function initConsole() {
  conEnc = new TextEncoder();
  CON_BC = !SERVER && window.BroadcastChannel ? new BroadcastChannel("aiflow-terminal") : null;
  if (CON_BC) CON_BC.addEventListener("message", (e) => {
    const m = e.data || {};
    if (!CON_WIN) { if (m.type === "dock") conDocked(m); return; }
    const c = CON.tabs[0];
    if (m.type === "ping" && c && m.terminal && m.terminal === c.terminal && !S.conDocking) CON_BC.postMessage({ type: "here", terminal: m.terminal });
    else if (m.type === "focus" && c && m.terminal === c.terminal) window.focus();
    else if (m.type === "docked" && S.conDocking && m.ref === S.conDocking) {  // вторая панель ответила позже: её ответ не нужен
      S.conDocking = "done";
      clearTimeout(conDockTimer);
      try { sessionStorage.removeItem(CON_DOCK_KEY); } catch (e) {}
      if (c) conDropWs(c);
      window.close();
      // окно открыли не из панели (адрес вручную) — закрыть его скрипт не может: пусть станет панелью
      setTimeout(() => location.replace("/"), 500);
    }
  });
  // Окно закрыли (или перезагрузили в браузере): консоль закрывается, как × на вкладке; сессия работает дальше.
  // fetch с keepalive переживает закрытие страницы и, в отличие от sendBeacon, несёт заголовок с токеном.
  if (CON_WIN) window.addEventListener("pagehide", () => {
    const c = CON.tabs[0];
    if (S.conDocking || !c || !c.terminal) return;
    conOutDrop(c.terminal);
    try { fetch("/api/terminal/" + encodeURIComponent(c.terminal), { method: "DELETE", keepalive: true, headers: { "X-Aiflow-Token": TOKEN } }).catch(() => {}); } catch (e) {}
  });
}
