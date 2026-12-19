// Daily stats.
// Moved from the inline script of ui.html; main.js calls initStats() in the old statement order.
import { S } from "./state.js";
import { $, LOC, T, api, esc } from "./core.js";
import { cacheHit, hitText, num } from "./actions.js";
import { setHTML } from "./render.js";

// ---------- статистика по дням ----------
export const daily = { data: null, at: 0, keys: "", busy: false };
const ROLES = [["planner", "--s1", () => T("Планировщик", "Planner")], ["worker", "--s2", () => T("Исполнитель", "Worker")],
  ["reviewer", "--s3", () => T("Ревьюер", "Reviewer")], ["coordinator", "--s4", () => T("Координатор", "Coordinator")]];
const TASK_SERIES = [["created", "--s1", () => T("Поставлено", "Given")], ["finished", "--s2", () => T("Закончено", "Finished")],
  ["cancelled", "--s3", () => T("Снято", "Cancelled")]];

export function fillProjects() {
  const sel = $("dproj"), keep = sel.value;
  const all = `<option value="">${esc(T("все проекты", "all projects"))}</option>`;
  sel.innerHTML = all + (S.last ? S.last.projects : []).map(p => `<option value="${esc(p.key)}">${esc(p.name)}</option>`).join("");
  sel.value = [...sel.options].some(o => o.value === keep) ? keep : "";
}

export async function loadDaily(force) {
  if (daily.busy || (!force && daily.data && Date.now() - daily.at < 60000)) return render2();
  daily.busy = true;
  $("dcharts").classList.add("loading");  // прежние графики видны, пока грузятся новые
  try {
    const q = `days=${encodeURIComponent($("dperiod").value)}&project=${encodeURIComponent($("dproj").value)}`;
    daily.data = (await api("GET", "/api/daily?" + q)).data;
    daily.at = Date.now();
  } catch (e) {
    $("dnote").textContent = T("Не удалось получить статистику: ", "Could not get the statistics: ") + e.message;
  } finally {
    daily.busy = false;
    $("dcharts").classList.remove("loading");
  }
  render2();

  function render2() {
    if (daily.data && S.tab === "stats") renderDaily(daily.data);
  }
}
let resizeTimer = null;

const sumOf = o => Object.values(o || {}).reduce((a, b) => a + b, 0);
function dayLabel(d, long) {
  const dt = new Date(d + "T12:00:00");
  return dt.toLocaleDateString(LOC(), long ? { weekday: "short", day: "numeric", month: "long" } : { day: "numeric", month: "short" });
}
function compact(n) {
  const a = Math.abs(n);
  return a >= 1e9 ? +(n / 1e9).toFixed(1) + "B" : a >= 1e6 ? +(n / 1e6).toFixed(1) + "M" : a >= 1e4 ? +(n / 1e3).toFixed(0) + "K"
    : a >= 1e3 ? +(n / 1e3).toFixed(1) + "K" : String(+n.toFixed(2));
}
function usd(v) { return v >= 1000 ? "$" + compact(v) : v >= 100 ? "$" + v.toFixed(0) : "$" + v.toFixed(2); }

function renderDaily(d) {
  const rows = d.rows || [];
  const cost = rows.reduce((s, r) => s + sumOf(r.cost), 0);
  const toks = rows.reduce((s, r) => s + sumOf(r.tokens), 0);
  const made = rows.reduce((s, r) => s + r.created, 0), done = rows.reduce((s, r) => s + r.finished, 0);
  const gone = rows.reduce((s, r) => s + r.cancelled, 0);
  const active = rows.filter(r => sumOf(r.cost) > 0).length;
  // попадание в кэш: всё вместе и отдельно сессии Claude и ревьюер opencode — у него другая модель и свой кэш
  const CACHE_SERIES = [["cache_claude", "--s1", () => "Claude"], ["cache_reviewer", "--s3", () => T("Ревьюер", "Reviewer")]];
  const cacheOver = key => {
    const sum = { input: 0, cache_read: 0, cache_write: 0 };
    for (const r of rows) for (const k in sum) sum[k] += (r[key] && r[key][k]) || 0;
    return sum;
  };
  const cacheSum = cacheOver("cache");
  const linesOf = r => r.lines || { added: 0, deleted: 0, prs: 0 };
  const added = rows.reduce((s, r) => s + linesOf(r).added, 0), deleted = rows.reduce((s, r) => s + linesOf(r).deleted, 0);
  const merges = rows.reduce((s, r) => s + linesOf(r).prs, 0);
  const LINE_SERIES = [["added", "--done", () => T("Добавлено", "Added")], ["deleted", "--fail", () => T("Удалено", "Deleted")]];
  const tile = (lbl, val, sub) => `<div class="tile"><div class="lbl">${esc(lbl)}</div><div class="val">${esc(val)}</div>${sub ? `<div class="sub2">${esc(sub)}</div>` : ""}</div>`;
  setHTML($("dtiles"), [
    tile(T(`Цена за ${rows.length} дн.`, `Cost over ${rows.length} days`), usd(cost),
      active ? T(`в среднем ${usd(cost / active)} в рабочий день`, `${usd(cost / active)} per working day on average`) : ""),
    tile(T("Токенов", "Tokens"), compact(toks), T("вход + выход + запись в кэш", "input + output + cache write")),
    tile(T("Попадание в кэш", "Cache hit rate"), hitText(cacheSum), CACHE_SERIES.map(s => `${s[2]()} ${hitText(cacheOver(s[0]))}`).join(" · ")),
    tile(T("Задач поставлено", "Tasks given"), String(made), ""),
    tile(T("Закончено", "Finished"), String(done), gone ? T(`ещё снято: ${gone}`, `cancelled: ${gone}`) : ""),
    tile(T("Строки кода", "Lines of code"), `+${compact(added)} / −${compact(deleted)}`, T(`смержено PR: ${merges}`, `merged PRs: ${merges}`)),
  ].join(""));
  barChart($("ch-cost"), { title: T("Цена по дням, $", "Cost by day, $"), rows, series: ROLES, get: (r, k) => r.cost[k] || 0,
    stacked: true, fmt: usd, axis: v => "$" + compact(v), total: true });
  barChart($("ch-tokens"), { title: T("Токены по дням", "Tokens by day"), rows, series: ROLES, get: (r, k) => r.tokens[k] || 0,
    stacked: true, fmt: compact, axis: compact, total: true });
  // среднее на задачу: токены закончившихся в этот день задач / их число; без закончившихся столбика нет
  barChart($("ch-tpt"), { title: T("Токены на задачу", "Tokens per task"), rows, series: ROLES.filter(s => s[0] !== "coordinator"),
    get: (r, k) => r.finished > 0 ? ((r.finished_tokens || {})[k] || 0) / r.finished : 0,
    stacked: true, fmt: compact, axis: compact, total: true,
    extra: r => [String(r.finished), T("задач закончено", "tasks finished"), null, ""] });
  // доля чтения из кэша за день; день без входных токенов — без столбика, в подсказке «—»
  barChart($("ch-cache"), { title: T("Попадание в кэш по дням, %", "Cache hit rate by day, %"), rows,
    series: CACHE_SERIES, get: (r, k) => cacheHit(r[k]),
    stacked: false, max: 100, fmt: v => v == null ? "—" : Math.round(v) + "%", axis: v => v + "%" });
  barChart($("ch-tasks"), { title: T("Задачи по дням", "Tasks by day"), rows, series: TASK_SERIES, get: (r, k) => r[k] || 0,
    stacked: false, fmt: v => String(v), axis: v => String(v), integer: true });
  barChart($("ch-lines"), { title: T("Строки кода по дням", "Lines of code by day"), rows, series: LINE_SERIES, get: (r, k) => linesOf(r)[k] || 0,
    stacked: false, fmt: compact, axis: compact, integer: true });
  // таблица: те же числа без наведения
  const head = [T("День", "Day"), ...TASK_SERIES.map(s => s[2]()), ...ROLES.map(s => s[2]() + ", $"), T("Цена, $", "Cost, $"), T("Токены", "Tokens"), T("Кэш, %", "Cache hit %"),
    T("Кэш Claude, %", "Claude cache hit %"), T("Кэш ревьюера, %", "Reviewer cache hit %"), T("Строк +", "Lines +"), T("Строк −", "Lines −")];
  setHTML($("dtable"), `<table><thead><tr>${head.map(h => `<th>${esc(h)}</th>`).join("")}</tr></thead><tbody>`
    + rows.slice().reverse().map(r => `<tr><td>${esc(dayLabel(r.date, true))}</td>${TASK_SERIES.map(s => `<td>${r[s[0]]}</td>`).join("")}`
      + ROLES.map(s => `<td>${(r.cost[s[0]] || 0).toFixed(2)}</td>`).join("")
      + `<td><b>${sumOf(r.cost).toFixed(2)}</b></td><td>${num(sumOf(r.tokens))}</td><td>${hitText(r.cache)}</td>${CACHE_SERIES.map(s => `<td>${hitText(r[s[0]])}</td>`).join("")}<td>${num(linesOf(r).added)}</td><td>${num(linesOf(r).deleted)}</td></tr>`).join("") + `</tbody></table>`);
  $("dnote").textContent = T("Цена — оценка по тарифам API Anthropic для сессий Claude и цена от самого opencode для ревьюера; на подписке вы платите не за токены. "
    + "Дни — по местному времени. Задачи без вопросов и обсуждений; «закончено» — смержено или выполнено.",
    "Cost is an estimate at Anthropic API prices for Claude sessions and opencode's own price for the reviewer; on a subscription you do not pay per token. "
    + "Days are in local time. Tasks without questions and discussions; “finished” is merged or done.")
    + (d.unpriced && d.unpriced.length ? T(" Без цены: ", " No price for: ") + d.unpriced.join(", ") + "." : "");
}

// Столбчатый график на SVG: по дню — столбик (stacked) или группа столбиков. Подсказка на наведении по всему дню.
function barChart(fig, o) {
  const NS = "http://www.w3.org/2000/svg";
  fig.textContent = "";
  const h3 = document.createElement("h3");
  h3.textContent = o.title;
  fig.appendChild(h3);
  const legend = document.createElement("div");
  legend.className = "legend";
  for (const [, c, name] of o.series) {
    const s = document.createElement("span");
    s.style.setProperty("--c", `var(${c})`);
    s.textContent = name();
    legend.appendChild(s);
  }
  fig.appendChild(legend);
  const W = Math.max(280, fig.clientWidth - 28), H = 220, L = 46, R = 6, Tp = 8, B = 22;
  const pw = W - L - R, ph = H - Tp - B, n = Math.max(1, o.rows.length);
  const totals = o.rows.map(r => o.series.map(s => o.get(r, s[0])));
  const peak = Math.max(0, ...totals.map(v => o.stacked ? v.reduce((a, b) => a + b, 0) : Math.max(...v)));
  const ticks = o.max ? [0, 0.25, 0.5, 0.75, 1].map(f => f * o.max) : niceTicks(peak, o.integer);  // max — ось фиксирована
  const top = ticks[ticks.length - 1] || 1;
  const y = v => Tp + ph - (v / top) * ph;
  const svg = document.createElementNS(NS, "svg");
  svg.setAttribute("viewBox", `0 0 ${W} ${H}`);
  svg.setAttribute("role", "img");
  svg.setAttribute("aria-label", o.title);
  const el = (tag, attrs, parent) => {
    const e = document.createElementNS(NS, tag);
    for (const [k, v] of Object.entries(attrs)) e.setAttribute(k, v);
    (parent || svg).appendChild(e);
    return e;
  };
  for (const v of ticks) {
    el("line", { x1: L, x2: W - R, y1: y(v), y2: y(v), class: v === 0 ? "base" : "grid" });
    const tx = el("text", { x: L - 6, y: y(v) + 3.5, "text-anchor": "end" });
    tx.textContent = o.axis(v);
  }
  const band = pw / n;
  const every = Math.max(1, Math.ceil(54 / band));  // подпись дня — не теснее 54px
  o.rows.forEach((r, i) => {
    const cx = L + band * i + band / 2;
    if ((n - 1 - i) % every === 0) {
      const tx = el("text", { x: cx, y: H - 6, "text-anchor": "middle" });
      tx.textContent = dayLabel(r.date);
    }
    const vals = totals[i];
    if (o.stacked) {
      const bw = Math.min(24, band * 0.72);
      let acc = 0;
      const last = vals.reduce((k, v, j) => v > 0 ? j : k, -1);
      vals.forEach((v, j) => {
        if (v <= 0) return;
        const y1 = y(acc + v), y0 = y(acc);
        acc += v;
        const gap = j === last ? 0 : 2;  // 2px поверхности между сегментами
        const hgt = Math.max(0, y0 - y1 - gap);
        if (hgt < 0.5) return;
        bar(cx - bw / 2, y1 + gap, bw, hgt, `var(${o.series[j][1]})`, j === last);
      });
    } else {
      const k = vals.length, inner = band * 0.8, bw = Math.min(14, (inner - 2 * (k - 1)) / k);
      const gw = bw * k + 2 * (k - 1);
      vals.forEach((v, j) => {
        if (v <= 0) return;
        const hgt = Math.max(2, y(0) - y(v));  // малое число рядом с пиком — не меньше 2px: день не выглядит пустым
        bar(cx - gw / 2 + j * (bw + 2), y(0) - hgt, bw, hgt, `var(${o.series[j][1]})`, true);
      });
    }
    const hit = el("rect", { x: L + band * i, y: Tp, width: band, height: ph, class: "hit" });
    hit.addEventListener("pointerenter", () => tip(i, cx));
    hit.addEventListener("pointerleave", () => { hit.classList.remove("on"); tipEl.hidden = true; });
    hit.addEventListener("pointerenter", () => hit.classList.add("on"));
  });
  fig.appendChild(svg);
  const tipEl = document.createElement("div");
  tipEl.className = "ctip";
  tipEl.hidden = true;
  fig.appendChild(tipEl);

  // столбик: скруглённый конец данных 4px, у основания прямой угол
  function bar(x, yTop, w, hgt, fill, round) {
    const rr = round ? Math.min(4, w / 2, hgt) : 0;
    const d = `M${x},${yTop + hgt}V${yTop + rr}` + (rr ? `Q${x},${yTop} ${x + rr},${yTop}H${x + w - rr}Q${x + w},${yTop} ${x + w},${yTop + rr}` : `H${x + w}`)
      + `V${yTop + hgt}Z`;
    const pth = el("path", { d });
    pth.style.fill = fill;
  }

  function tip(i, cx) {
    const r = o.rows[i], vals = totals[i];
    tipEl.textContent = "";
    const head = document.createElement("div");
    head.className = "d";
    head.textContent = dayLabel(r.date, true);
    tipEl.appendChild(head);
    const row = (val, name, color, cls) => {
      const d = document.createElement("div");
      d.className = "r" + (cls ? " " + cls : "");
      const key = document.createElement("i");
      if (color) key.style.setProperty("--c", `var(${color})`); else key.style.visibility = "hidden";
      const b = document.createElement("b");
      b.textContent = val;
      const s = document.createElement("span");
      s.textContent = name;
      d.append(key, b, s);
      tipEl.appendChild(d);
    };
    o.series.forEach(([, c, name], j) => row(o.fmt(vals[j]), name(), c));
    if (o.total) row(o.fmt(vals.reduce((a, b) => a + b, 0)), T("всего", "total"), null, "tot");
    if (o.extra) row(...o.extra(r));
    tipEl.hidden = false;
    const fw = fig.clientWidth, tw = tipEl.offsetWidth;
    const px = (cx / W) * (fw - 28) + 14;
    tipEl.style.left = Math.min(Math.max(4, px + 12 + tw > fw ? px - tw - 12 : px + 12), fw - tw - 4) + "px";
    tipEl.style.top = "44px";
  }
}

// круглые деления оси: 0 и 3–5 шагов по 1/2/2.5/5 × 10^k
function niceTicks(max, integer) {
  if (!(max > 0)) return [0, integer ? 1 : 1];
  const raw = max / 4, mag = Math.pow(10, Math.floor(Math.log10(raw)));
  let step = [1, 2, 2.5, 5, 10].map(m => m * mag).find(s => s >= raw) || 10 * mag;
  if (integer) step = Math.max(1, Math.ceil(step));
  const out = [];
  for (let v = 0; v < max + step * 0.999; v += step) out.push(+v.toFixed(10));
  return out.length > 1 ? out : [0, step];
}

// The top-level statements of this part of the old script, in their order.
export function initStats() {
  $("dperiod").addEventListener("change", () => loadDaily(true));
  $("dproj").addEventListener("change", () => loadDaily(true));
  window.addEventListener("resize", () => {
    clearTimeout(resizeTimer);
    resizeTimer = setTimeout(() => { if (S.tab === "stats" && daily.data) renderDaily(daily.data); }, 150);
  });
}
