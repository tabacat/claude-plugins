// The «Статистика» tab in the layout of the v2.4 mockup: period, tiles, charts by day, time by stage, projects, day table.
// main.js calls initStats(); tabs.js calls loadDaily() when the tab opens and on every render while it is open.
import { S } from "./state.js";
import { $, LOC, T, api, esc, finite, pname } from "./core.js";
import { cacheHit, hitText, num } from "./actions.js";
import { setHTML } from "./render.js";

// ---------- статистика по дням ----------
// период помним между открытиями панели; проект — выбранный слева (S.selProj), как у «Расхода»
const PERIODS = [7, 30, 90];
export const daily = { days: 7, data: null, key: "", at: 0, busy: false, err: "" };
const ROLES = [["planner", "var(--s1)", () => T("Планировщик", "Planner")], ["worker", "var(--s2)", () => T("Исполнитель", "Worker")],
  ["reviewer", "var(--s3)", () => T("Ревьюер", "Reviewer")], ["coordinator", "var(--s4)", () => T("Координатор", "Coordinator")]];
const TASK_SERIES = [["created", "var(--s1)", () => T("Поставлено", "Given")], ["finished", "var(--d-done)", () => T("Закончено", "Finished")],
  ["cancelled", "var(--d-fail)", () => T("Снято", "Cancelled")]];
const CACHE_SERIES = [["cache_claude", "var(--s1)", () => "Claude"], ["cache_reviewer", "var(--s3)", () => T("Ревьюер", "Reviewer")]];
const LINE_SERIES = [["added", "var(--d-done)", () => T("Добавлено", "Added")], ["deleted", "var(--d-fail)", () => T("Удалено", "Deleted")]];
// строки «Где задачи проводят время»: стадии сервера (Stats.Stages) по строкам макета; «Мерж» — стадия «merge» (от одобрения ревью до мержа)
const STAGES = [
  ["plan", ["planning", "plan_check", "plan_review", "approved"], "var(--st-plan)", ["План", "Plan"],
    ["Планировщик пишет план; очередь или вы его одобряете", "The planner writes the plan; the queue or you approve it"]],
  ["human", ["needs_human"], "var(--st-human)", ["Ждёт вас", "Waits for you"],
    ["Вопрос планировщика, обсуждение плана, сбой, который решаете вы", "A planner question, a plan discussion, a failure that you resolve"]],
  ["work", ["in_progress"], "var(--st-work)", ["Реализация", "Implementation"], ["Исполнитель пишет код и тесты", "The worker writes the code and the tests"]],
  ["ready", ["ready"], "var(--st-ready)", ["Ждёт ревью", "Waits for review"],
    ["Нет свободного места или ждёт зелёной сборки", "No free slot, or waits for a green build"]],
  ["review", ["in_review"], "var(--st-review)", ["Ревью", "Review"], ["Раунды ревьюера opencode и правки исполнителя", "Rounds of the opencode reviewer and the worker's fixes"]],
  ["merge", ["merge"], "var(--st-merge)", ["Мерж", "Merge"], ["От одобрения ревью до мержа PR", "From the review approval to the PR merge"]],
];

// проект слева, если он есть в состоянии; группа или пропавший проект — все проекты
function selKey() { return S.selProj && S.last && S.last.projects.some(p => p.key === S.selProj) ? S.selProj : ""; }
const dKey = () => daily.days + "|" + selKey();

export function setDailyPeriod(v) {
  v = Number(v);
  if (!PERIODS.includes(v) || v === daily.days) return;
  daily.days = v;
  try { localStorage.setItem("aiflow.statsDays", String(v)); } catch (e) {}
  renderDaily();
  loadDaily();
}

// загрузка раз в минуту, пока вкладка открыта, и сразу при смене периода или проекта; прежние графики видны, пока грузятся новые
export async function loadDaily(force) {
  if (daily.busy) return;
  const key = dKey();
  if (!force && daily.key === key && Date.now() - daily.at < 60000) return renderDaily();
  daily.busy = true;
  renderDaily();
  try {
    daily.data = (await api("GET", `/api/daily?days=${daily.days}&project=${encodeURIComponent(selKey())}`)).data;
    daily.err = "";
  } catch (e) {
    if (!e.silent) daily.err = T("Не удалось получить статистику: ", "Could not get the statistics: ") + e.message;
  } finally {
    daily.key = key; daily.at = Date.now();  // и при ошибке: следующая попытка через минуту
    daily.busy = false;
  }
  renderDaily();
  if (S.tab === "stats" && daily.key !== dKey()) loadDaily();  // период или проект сменили, пока шла загрузка
}

const sumOf = o => Object.values(o || {}).reduce((a, b) => a + finite(b), 0);
const dateOf = d => new Date(d + "T12:00:00");
const noDot = s => s.replace(/\.$/, "");
function dayLong(d) { return dateOf(d).toLocaleDateString(LOC(), { weekday: "short", day: "numeric", month: "long" }); }
function dayShort(d, week) {
  const dt = dateOf(d);
  return dt.getDate() + " " + noDot(dt.toLocaleDateString(LOC(), week ? { weekday: "short" } : { month: "short" }));
}
function compact(n) {
  const a = Math.abs(n);
  return a >= 1e9 ? +(n / 1e9).toFixed(1) + "B" : a >= 1e6 ? +(n / 1e6).toFixed(1) + "M" : a >= 1e4 ? +(n / 1e3).toFixed(0) + "K"
    : a >= 1e3 ? +(n / 1e3).toFixed(1) + "K" : String(+n.toFixed(2));
}
function usd(v) { return v >= 1000 ? "$" + compact(v) : v >= 100 ? "$" + v.toFixed(0) : "$" + v.toFixed(2); }
const dec = v => T(v.toFixed(1).replace(".", ","), v.toFixed(1));
// часы как в макете: меньше часа — минуты, иначе часы с одним знаком, без дней
function hrs(h) {
  if (!Number.isFinite(h)) return "—";
  return h < 1 ? Math.round(h * 60) + T(" мин", " min") : dec(h) + T(" ч", " h");
}

// столбики в стиле макета: число над столбиком, подписи дней снизу, подсказка при наведении на день
const charts = {};
function chart(id, rows, o) {
  const N = rows.length, H = o.h || 150;
  const vals = rows.map(r => o.series.map(s => o.get(r, s[0])));
  const v0 = x => x || 0;
  const tot = v => v.reduce((a, b) => a + v0(b), 0);
  const peak = o.max || Math.max(1e-9, ...vals.map(v => o.stacked ? tot(v) : Math.max(...v.map(v0))));
  const px = v => v ? Math.max(2, Math.round(v / peak * H)) : 0;  // ненулевое значение — не ниже 2px
  const showNum = N <= 14, every = N <= 14 ? 1 : N <= 30 ? 5 : 14, gap = N <= 7 ? 10 : N <= 30 ? 3 : 1;
  charts[id] = { rows, vals, o };
  const legend = `<span class="dleg">${o.series.map(s => `<span><i style="--c:${s[1]}"></i>${esc(s[2]())}</span>`).join("")}</span>`;
  const days = rows.map((r, i) => {
    const v = vals[i];
    let bars;
    if (o.stacked) {
      const segs = o.series.map((s, j) => ({ j, h: v0(v[j]) })).filter(x => x.h).reverse()
        .map((x, k) => `<span style="height:${px(x.h)}px;background:${o.series[x.j][1]}${k === 0 ? ";border-radius:3px 3px 0 0" : ""}"></span>`).join("");
      const text = showNum && tot(v) ? o.short(tot(v)) : "";
      bars = `<div class="dbar st" style="max-width:${N <= 7 ? 64 : 28}px"><span class="dv">${esc(text)}</span>${segs}</div>`;
    } else {
      bars = o.series.map((s, j) => {
        const x = v0(v[j]), h = Math.max(x ? 2 : o.empty ? 2 : 0, px(x));
        const text = showNum && N <= 7 && x ? o.short(x) : "";
        return `<div class="dbar gr" style="max-width:${N <= 7 ? 26 : 12}px"><span class="dv">${esc(text)}</span>`
          + `<span style="height:${h}px;background:${x ? s[1] : "var(--line)"}"></span></div>`;
      }).join("");
    }
    return `<div class="dday" data-chart="${id}" data-i="${i}">${bars}</div>`;
  }).join("");
  const labels = rows.map((r, i) => `<span${i === N - 1 ? ' class="today"' : ""}>${(N - 1 - i) % every === 0 ? esc(dayShort(r.date, N <= 7)) : ""}</span>`).join("");
  return `<section class="dcard" aria-label="${esc(o.title)}"><div class="dch${o.legendRight ? " lr" : ""}"><h2>${esc(o.title)}</h2>`
    + (o.note ? `<span class="dsub">${esc(o.note)}</span>` : "") + (o.legendRight ? legend : "") + `</div>`
    + (o.legendRight ? "" : legend)
    + `<div class="dplot" style="gap:${gap}px;height:${H + 18}px">${days}</div><div class="dx" style="gap:${gap}px">${labels}</div></section>`;
}

// подсказка дня: каждая серия, «Всего» у составных, дополнительная строка
function showTip(day) {
  const c = charts[day.dataset.chart], i = Number(day.dataset.i), tip = $("dtip");
  if (!c) return;
  const { rows, vals, o } = c, r = rows[i], v = vals[i];
  const line = (val, name, color, cls) => `<div class="r${cls ? " " + cls : ""}"><i${color ? ` style="--c:${color}"` : ' style="visibility:hidden"'}></i>`
    + `<b>${esc(val)}</b><span>${esc(name)}</span></div>`;
  tip.innerHTML = `<div class="d">${esc(dayLong(r.date))}</div>`
    + o.series.map((s, j) => line(o.fmt(v[j]), s[2](), s[1])).join("")
    + (o.stacked ? line(o.fmt(v.reduce((a, b) => a + (b || 0), 0)), T("Всего", "Total"), null, "tot") : "")
    + (o.extra ? line(...o.extra(r)) : "");
  tip.hidden = false;
  const b = day.getBoundingClientRect(), tw = tip.offsetWidth, th = tip.offsetHeight;
  const left = b.right + 8 + tw > window.innerWidth - 4 ? b.left - tw - 8 : b.right + 8;
  tip.style.left = Math.max(4, left) + "px";
  tip.style.top = Math.max(4, Math.min(b.top + 10, window.innerHeight - th - 4)) + "px";
  for (const el of document.querySelectorAll("#daily .dday.on")) el.classList.remove("on");
  day.classList.add("on");
}
function hideTip() {
  $("dtip").hidden = true;
  for (const el of document.querySelectorAll("#daily .dday.on")) el.classList.remove("on");
}

// время на шаг: по каждому состоянию — средняя медиана проектов, взвешенная числом задач; строка — сумма своих состояний
function stagesCard(projects) {
  const by = {};
  for (const p of projects) for (const st of (p.stats && p.stats.stages) || []) {
    const a = by[st.state] || (by[st.state] = { w: 0, sum: 0 });
    a.w += finite(st.tasks); a.sum += finite(st.median) * finite(st.tasks);
  }
  const head = `<div class="dch"><h2>${T("Где задачи проводят время", "Where tasks spend their time")}</h2>`
    + `<span class="dsub dr">${T("медиана на задачу · за 30 дней", "median per task · last 30 days")}</span></div>`;
  const rows = STAGES.map(([id, states, color, name, tip]) => {
    const have = states.filter(s => by[s] && by[s].w > 0);
    return { id, color, name: T(...name), tip: T(...tip), h: have.length ? have.reduce((a, s) => a + by[s].sum / by[s].w, 0) : null };
  }).filter(r => r.h != null || r.id === "merge");
  const data = rows.filter(r => r.h != null);
  if (!data.length) return `<section class="dcard dstages" aria-label="${T("Где задачи проводят время", "Where tasks spend their time")}">${head}`
    + `<p class="dempty">${T("Нет данных за 30 дней", "No data for 30 days")}</p></section>`;
  const max = Math.max(1e-9, ...data.map(r => r.h));
  const top = data.slice().sort((a, b) => b.h - a.h)[0];
  const body = rows.map(r => `<div class="dstage" title="${esc(r.tip)}"><span class="n">${esc(r.name)}</span>`
    + `<span class="tr">${r.h != null ? `<i style="--c:${r.color};width:${Math.round(r.h / max * 100)}%"></i>` : ""}</span>`
    + `<span class="v">${r.h != null ? esc(hrs(r.h)) : "—"}</span></div>`).join("");
  const concl = T(`Дольше всего — «${top.name.toLowerCase()}»: ${hrs(top.h)} на задачу. `, `The longest is “${top.name.toLowerCase()}”: ${hrs(top.h)} per task. `)
    + (top.id === "human" ? T("Ответы на вопросы планировщика ускорят очередь сильнее всего.", "Answering the planner's questions speeds the queue up the most.")
      : T("Это работа сессий, а не ожидание вас.", "This is the sessions' work, not waiting for you."));
  return `<section class="dcard dstages" aria-label="${T("Где задачи проводят время", "Where tasks spend their time")}">${head}${body}`
    + `<p class="dconcl">${esc(concl)}</p></section>`;
}

// таблица «По проектам» из p.stats (задачи за 30 дней)
function projectsTable(projects) {
  // как в макете: проекты с большим числом задач сверху
  const list = projects.filter(p => p.stats && finite(p.stats.tasks)).sort((a, b) => b.stats.tasks - a.stats.tasks);
  if (!list.length) return "";
  const th = (ru, en, tipRu, tipEn) => `<th${tipRu ? ` title="${esc(T(tipRu, tipEn))}"` : ""}>${T(ru, en)}</th>`;
  const head = `<tr>${th("Проект", "Project")}${th("Задач", "Tasks")}${th("Выполнено", "Done")}${th("Снято", "Cancelled")}${th("Идут", "Running")}`
    + th("Уходили к вам", "Needed you", "Сколько задач хоть раз уходили к человеку; причины — при наведении", "How many tasks went to a human at least once; the reasons on hover")
    + th("До готовности", "Lead time", "От постановки до готовности, медиана; в скобках — 90% задач", "From queued to done, the median; in brackets, 90% of tasks")
    + th("Раунды ревью", "Review rounds", "Раундов ревью до одобрения в среднем", "Review rounds before approval on average")
    + th("Цена задачи", "Task cost", "Медиана цены выполненной задачи", "The median cost of a done task") + th("Всего", "Total") + `</tr>`;
  const body = list.map(p => {
    const s = p.stats, h = s.human || {}, asked = finite(h.tasks), hr = s.hours || {}, c = s.cost || {}, rd = s.rounds || {};
    const pct = Math.floor(asked * 100 / s.tasks);
    const why = asked ? T(`Всего ${h.times} раз: `, `${h.times} times in all: `) + (h.codes || []).map(x => `${x.n} — ${x.label}`).join(" · ") : T("ни разу", "never");
    const total = finite(c.total), gone = finite(s.cancelled);
    return `<tr><td class="pk">${esc(pname(p))}</td><td>${s.tasks}</td><td>${finite(s.finished)}</td>`
      + `<td class="${gone ? "bad" : "none"}">${gone || "—"}</td><td>${finite(s.active)}</td>`
      + `<td title="${esc(why)}"${asked / s.tasks > 0.3 ? ' class="warn"' : ""}>${asked ? T(`${asked} из ${s.tasks} · ${pct}%`, `${asked} of ${s.tasks} · ${pct}%`) : "—"}</td>`
      + `<td>${hr.tasks ? esc(`${hrs(hr.median)} (${hrs(hr.p90)})`) : "—"}</td>`
      + `<td>${Number.isFinite(rd.average) ? dec(rd.average) : "—"}</td>`
      + `<td>${Number.isFinite(c.median) ? "$" + c.median.toFixed(2) : "—"}</td>`
      + `<td class="tot">${"$" + (total >= 100 ? total.toFixed(0) : total.toFixed(2))}</td></tr>`;
  }).join("");
  return `<h2 id="dprojsttl">${T("По проектам", "By project")} <span>${T("· задачи за 30 дней", "· tasks of the last 30 days")}</span></h2>`
    + `<div class="dtw"><table class="st"><thead>${head}</thead><tbody>${body}</tbody></table></div>`;
}

export function renderDaily() {
  if (!S.last) return;
  const sel = selKey(), proj = sel ? S.last.projects.find(p => p.key === sel) : null;
  $("dttl").textContent = proj ? T("Статистика — ", "Statistics — ") + pname(proj) : T("Статистика", "Statistics");
  $("dall").hidden = !proj;
  for (const b of document.querySelectorAll("#dperiods [data-dperiod]")) {
    const on = Number(b.dataset.dperiod) === daily.days;
    b.setAttribute("aria-checked", String(on));
    b.tabIndex = on ? 0 : -1;
  }
  const shown = proj ? [proj] : S.last.projects;
  // плитки и графики — по данным текущего периода и проекта; пока их нет, видны прежние (бледнее)
  const d = daily.data;
  $("dcharts").classList.toggle("loading", daily.busy && !!d);
  const rows = (d && d.rows) || [];
  const cost = rows.reduce((s, r) => s + sumOf(r.cost), 0);
  const toks = rows.reduce((s, r) => s + sumOf(r.tokens), 0);
  const made = rows.reduce((s, r) => s + finite(r.created), 0), done = rows.reduce((s, r) => s + finite(r.finished), 0);
  const gone = rows.reduce((s, r) => s + finite(r.cancelled), 0);
  const active = rows.filter(r => sumOf(r.cost) > 0).length;
  const cacheOver = key => {
    const sum = { input: 0, cache_read: 0, cache_write: 0 };
    for (const r of rows) for (const k in sum) sum[k] += finite(r[key] && r[key][k]);
    return sum;
  };
  const linesOf = r => { const l = r.lines || {}; return { added: finite(l.added), deleted: finite(l.deleted), prs: finite(l.prs) }; };
  const added = rows.reduce((s, r) => s + linesOf(r).added, 0), deleted = rows.reduce((s, r) => s + linesOf(r).deleted, 0);
  const merges = rows.reduce((s, r) => s + linesOf(r).prs, 0);
  const tile = (lbl, val, sub, cls, tip) => `<div class="dtile"${tip ? ` title="${esc(tip)}"` : ""}><span class="lbl">${esc(lbl)}</span>`
    + `<span class="val">${esc(val)}</span><span class="sub2${cls ? " " + cls : ""}">${esc(sub)}</span></div>`;
  // период из ответа: при пустом ответе (нет строк) подписи всё равно называют выбранный срок
  const days = (d && d.days) || daily.days;
  setHTML($("dtiles"), [
    tile(T(`Цена за ${days} дн.`, `Cost over ${days} days`), usd(cost),
      active ? T(`в среднем ${usd(cost / active)} в рабочий день`, `${usd(cost / active)} per working day on average`) : "", "",
      T("Оценка по тарифам API; на подписке не платится", "An estimate at API prices; not paid on a subscription")),
    tile(T("Токенов", "Tokens"), compact(toks), T("вход + выход + запись в кэш", "input + output + cache write"), "", T("Без чтения из кэша", "Without cache reads")),
    tile(T("Попадание в кэш", "Cache hit rate"), hitText(cacheOver("cache")),
      CACHE_SERIES.map((s, i) => `${i ? s[2]().toLowerCase() : s[2]()} ${hitText(cacheOver(s[0]))}`).join(" · "), "",
      T("Доля входа из кэша: чтение / (вход + чтение + запись)", "Share of input from the cache: read / (input + read + write)")),
    tile(T("Задач поставлено", "Tasks given"), String(made), T("без вопросов и обсуждений", "without questions and discussions"), "", ""),
    tile(T("Закончено", "Finished"), String(done), gone ? T(`ещё снято: ${gone}`, `cancelled too: ${gone}`) : T("ни одной не сняли", "none cancelled"),
      gone ? "bad" : "good", T("Смержено или выполнено", "Merged or done")),
    tile(T("Строки кода", "Lines of code"), `+${compact(added)} / −${compact(deleted)}`, T(`смержено PR: ${merges}`, `merged PRs: ${merges}`), "",
      T("Из смерженных PR задач", "From the merged PRs of tasks")),
  ].join(""));
  const periodNote = T(`последние ${days} дней`, `last ${days} days`);
  const tasks = chart("tasks", rows, { title: T("Задачи по дням", "Tasks by day"), note: periodNote, series: TASK_SERIES, get: (r, k) => finite(r[k]),
    stacked: false, fmt: v => String(v || 0), short: String, h: 170, empty: true, legendRight: true });
  const row3 = [
    chart("cost", rows, { title: T("Цена по дням", "Cost by day"), note: "$", series: ROLES, get: (r, k) => finite((r.cost || {})[k]),
      stacked: true, fmt: v => usd(v || 0), short: v => "$" + compact(v) }),
    chart("tokens", rows, { title: T("Токены по дням", "Tokens by day"), series: ROLES, get: (r, k) => finite((r.tokens || {})[k]),
      stacked: true, fmt: v => compact(v || 0), short: compact }),
    // среднее на задачу: токены закончившихся в этот день задач / их число; без закончившихся столбика нет
    chart("tpt", rows, { title: T("Токены на задачу", "Tokens per task"), note: T("закончившиеся в этот день", "finished that day"),
      series: ROLES.filter(s => s[0] !== "coordinator"), get: (r, k) => finite(r.finished) > 0 ? finite((r.finished_tokens || {})[k]) / r.finished : 0,
      stacked: true, fmt: v => compact(v || 0), short: compact,
      extra: r => [String(r.finished || 0), T("задач закончено", "tasks finished"), null, ""] }),
  ];
  // доля чтения из кэша за день; день без входных токенов — без столбика, в подсказке «—»
  const row2 = [
    chart("cache", rows, { title: T("Попадание в кэш по дням", "Cache hit rate by day"), note: "%", series: CACHE_SERIES, get: (r, k) => cacheHit(r[k]),
      stacked: false, max: 100, fmt: v => v == null ? "—" : Math.round(v) + "%", short: v => String(Math.round(v)), legendRight: true }),
    chart("lines", rows, { title: T("Строки кода по дням", "Lines of code by day"), note: T("в смерженных PR", "in merged PRs"), series: LINE_SERIES,
      get: (r, k) => linesOf(r)[k], stacked: false, fmt: v => num(v || 0), short: compact, legendRight: true }),
  ];
  const chartsHtml = `<div class="drow d32">${tasks}${stagesCard(shown)}</div>`
    + `<div class="drow d3">${row3.join("")}</div><div class="drow d2">${row2.join("")}</div>`;
  // новая разметка заменяет дни под подсказкой: открытая подсказка показала бы прежние числа
  if ($("dcharts")._html !== chartsHtml) hideTip();
  setHTML($("dcharts"), chartsHtml);
  const pt = projectsTable(shown);
  $("dprojs").hidden = !pt;
  setHTML($("dprojs"), pt);
  // таблица: те же числа без наведения
  $("dtcount").textContent = T(`· ${days} дн.`, `· ${days} days`);
  const head = [T("День", "Day"), ...TASK_SERIES.map(s => s[2]()), ...ROLES.map(s => s[2]() + ", $"), T("Цена, $", "Cost, $"), T("Токены", "Tokens"), T("Кэш, %", "Cache hit %"),
    T("Кэш Claude, %", "Claude cache hit %"), T("Кэш ревьюера, %", "Reviewer cache hit %"), T("Строк +", "Lines +"), T("Строк −", "Lines −")];
  setHTML($("dtable"), `<table class="st sm"><thead><tr>${head.map(h => `<th>${esc(h)}</th>`).join("")}</tr></thead><tbody>`
    + rows.slice().reverse().map(r => `<tr><td>${esc(dayLong(r.date))}</td>${TASK_SERIES.map(s => `<td>${finite(r[s[0]])}</td>`).join("")}`
      + ROLES.map(s => `<td>${finite((r.cost || {})[s[0]]).toFixed(2)}</td>`).join("")
      + `<td><b>${sumOf(r.cost).toFixed(2)}</b></td><td>${num(sumOf(r.tokens))}</td><td>${hitText(r.cache)}</td>${CACHE_SERIES.map(s => `<td>${hitText(r[s[0]])}</td>`).join("")}`
      + `<td>${num(linesOf(r).added)}</td><td>${num(linesOf(r).deleted)}</td></tr>`).join("") + `</tbody></table>`);
  const note = T("Цена — оценка по тарифам API Anthropic для сессий Claude и цена от самого opencode для ревьюера; на подписке вы платите не за токены. "
    + "Дни — по местному времени. Задачи без вопросов и обсуждений; «закончено» — смержено или выполнено. Время на шаг — медиана по задачам, которые в нём были. "
    + "За другой срок по одному проекту — <code>aiflow stats --days N</code>.",
    "Cost is an estimate at Anthropic API prices for Claude sessions and opencode's own price for the reviewer; on a subscription you do not pay per token. "
    + "Days are in local time. Tasks without questions and discussions; “finished” is merged or done. Time per stage is the median over the tasks that were in it. "
    + "For another period of one project: <code>aiflow stats --days N</code>.");
  const unpriced = d && d.unpriced && d.unpriced.length ? T(" Без цены: ", " No price for: ") + d.unpriced.join(", ") + "." : "";
  setHTML($("dnote"), (daily.err ? `<span class="derr" role="alert">${esc(daily.err)}</span> ` : "") + note + esc(unpriced));
}

export function initStats() {
  try { const v = Number(localStorage.getItem("aiflow.statsDays")); if (PERIODS.includes(v)) daily.days = v; } catch (e) {}
  const per = $("dperiods");
  per.addEventListener("click", e => {
    const b = e.target.closest("[data-dperiod]");
    if (b) setDailyPeriod(b.dataset.dperiod);
  });
  // стрелки в группе переключателей, как у radiogroup
  per.addEventListener("keydown", e => {
    const i = PERIODS.indexOf(daily.days);
    const to = e.key === "ArrowRight" || e.key === "ArrowDown" ? PERIODS[(i + 1) % PERIODS.length]
      : e.key === "ArrowLeft" || e.key === "ArrowUp" ? PERIODS[(i + PERIODS.length - 1) % PERIODS.length] : null;
    if (to == null) return;
    e.preventDefault();
    setDailyPeriod(to);
    per.querySelector(`[data-dperiod="${to}"]`)?.focus();
  });
  const box = $("dcharts");
  box.addEventListener("pointerover", e => { const day = e.target.closest(".dday"); if (day) showTip(day); });
  box.addEventListener("pointerleave", hideTip);
  box.addEventListener("pointerout", e => { if (!e.relatedTarget || !e.relatedTarget.closest || !e.relatedTarget.closest(".dday")) hideTip(); });
}
