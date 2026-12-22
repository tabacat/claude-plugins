// Subscription limits (service only).
// Moved from the inline script of ui.html; it only declares (no init: it had no top-level statements).
import { $, LOC, SERVER, T, esc } from "./core.js";
import { setHTML } from "./render.js";

// ---------- лимиты подписок (только служба: ключ limits есть в состоянии лишь у неё) ----------
// Состояние окна приходит от службы готовым (ok, pace, high, out, idle, no_data): панель его не пересчитывает.
const WIN_LABELS = { five_hour: [["5 часов", "5 hours"], ["5 ч", "5h"]], week: [["Неделя", "Week"], ["нед", "wk"]],
  month: [["Месяц", "Month"], ["мес", "mo"]] };
function winLabel(id, short) { const l = WIN_LABELS[id]; return l ? T(...l[short ? 1 : 0]) : String(id); }
const WIN_RANK = { ok: 0, pace: 1, high: 2, out: 3 };
const winLive = (w) => w && w.state in WIN_RANK;
// длительность в секундах: «45 мин», «2 ч 02 мин», «2 дн 9 ч»
function limDur(sec) {
  const m = Math.max(0, Math.round((sec || 0) / 60));
  if (m < 60) return m + T(" мин", " min");
  const h = Math.floor(m / 60), d = Math.floor(h / 24);
  if (d) return d + T(" дн", " d") + (h % 24 ? " " + (h % 24) + T(" ч", " h") : "");
  return h + T(" ч", " h") + (m % 60 ? " " + String(m % 60).padStart(2, "0") + T(" мин", " min") : "");
}
const untilSec = (iso) => (new Date(iso) - Date.now()) / 1000;
// время сброса: сегодня — «в 14:30», в ближайшую неделю — «пн 14:30», дальше — «1 янв»
function resetWhen(iso) {
  const d = new Date(iso);
  if (!iso || isNaN(d)) return "—";
  const now = new Date(), hm = d.toLocaleTimeString(LOC(), { hour: "2-digit", minute: "2-digit" });
  if (d.toDateString() === now.toDateString()) return T("в ", "at ") + hm;
  if (d - now < 7 * 864e5) return d.toLocaleDateString(LOC(), { weekday: "short" }).replace(/\.$/, "") + " " + hm;
  return d.toLocaleDateString(LOC(), { day: "numeric", month: "short" }).replace(/\.$/, "");
}
const pct = (v) => v == null ? "—" : Math.round(v) + "%";
// прогноз окна: «кончится через ~X, сброс через Y» при темпе выше цели, «осталось N%» почти у края
function winForecast(w) {
  if (w.state === "pace") return T(`кончится через ~${limDur(untilSec(w.runs_out_at))}, сброс через ${limDur(untilSec(w.resets_at))}`,
    `runs out in ~${limDur(untilSec(w.runs_out_at))}, resets in ${limDur(untilSec(w.resets_at))}`);
  if (w.state === "high") return T(`осталось ${100 - Math.round(w.used_percent)}%`, `${100 - Math.round(w.used_percent)}% left`);
  return "";
}
// строка сброса в карточке окна «Расхода»: цель на сейчас видна меткой на шкале, поэтому здесь её нет
function winReset(w) {
  if (w.state === "idle") return T("откроется с первым запросом", "opens with the first request");
  if (!winLive(w)) return T("нет данных", "no data");
  const r = resetWhen(w.resets_at);
  return w.state === "out" ? T(`исчерпан · сброс ${r}`, `used up · resets ${r}`) : T(`сброс ${r}`, `resets ${r}`);
}
// подсказка окна: сколько израсходовано, какая цель на сейчас и хватит ли до сброса
function winTip(w) {
  const label = winLabel(w.id);
  if (w.state === "idle") return T(`${label}: окно ещё не началось, оно откроется с первым запросом.`,
    `${label}: the window has not started; it opens with the first request.`);
  if (!winLive(w)) return T(`${label}: нет данных.`, `${label}: no data.`);
  const span = limDur(w.window_seconds), done = limDur((w.elapsed || 0) * (w.window_seconds || 0)), r = resetWhen(w.resets_at);
  // прогноз «кончится через» служба даёт только для ok и pace; у high и out — сколько осталось и когда сброс
  return T(`${label}: израсходовано ${pct(w.used_percent)}. Цель на сейчас ${pct(w.target_percent)}: прошло ${done} из ${span}. `,
    `${label}: ${pct(w.used_percent)} used. Target for now ${pct(w.target_percent)}: ${done} of ${span} passed. `)
    + (w.state === "out" ? T(`Лимит исчерпан, сброс ${r}.`, `The limit is used up, resets ${r}.`)
      : w.state === "high" ? T(`Осталось ${100 - Math.round(w.used_percent)}%, сброс ${r}.`, `${100 - Math.round(w.used_percent)}% left, resets ${r}.`)
      : w.runs_out_at ? T(`При этом темпе лимит кончится через ~${limDur(untilSec(w.runs_out_at))}, до сброса ${limDur(untilSec(w.resets_at))}.`,
      `At this pace the limit runs out in ~${limDur(untilSec(w.runs_out_at))}, ${limDur(untilSec(w.resets_at))} before the reset.`)
      : T(`При этом темпе хватит до сброса (${resetWhen(w.resets_at)}).`, `At this pace it lasts until the reset (${resetWhen(w.resets_at)}).`));
}
// провайдеры: limits: null — служба лимитов не знает, тогда обе строки «нет данных»
export function limProviders(l) {
  return l && Array.isArray(l.providers) ? l.providers
    : [{ id: "claude", name: "Claude", windows: [] }, { id: "opencode", name: "opencode", windows: [] }];
}
// худшее окно провайдера: по состоянию, при равенстве — дальше всех от цели; не начавшиеся окна не в счёт
function worstWindow(p) {
  let best = null;
  for (const w of p.windows || []) {
    if (!winLive(w)) continue;
    const gap = (w.used_percent || 0) - (w.target_percent || 0);
    if (!best || WIN_RANK[w.state] > WIN_RANK[best.state] || (WIN_RANK[w.state] === WIN_RANK[best.state] && gap > best.gap)) best = { ...w, gap };
  }
  return best;
}
const LIM_STATUS = { ok: ["в норме", "on track"], pace: ["темп выше цели", "pace above target"], high: ["почти всё", "almost used up"],
  out: ["исчерпан", "used up"] };
// данные о лимитах есть, если хоть одно окно не no_data (не начавшееся окно — тоже данные). Провайдер без данных
// служба присылает со всеми окнами в no_data, а limits: null — с пустым списком: оба случая — «нет данных».
const limHasData = (p) => (p.windows || []).some(w => w && w.state !== "no_data");
function limStatus(p) {
  const w = worstWindow(p), st = limHasData(p) ? (w ? w.state : "ok") : "none";
  return [st, st === "none" ? T("нет данных", "no data") : T(...LIM_STATUS[st])];
}
function limVerdict(p) {
  if (!limHasData(p)) return T("Нет данных о лимитах.", "No limit data.");
  const w = worstWindow(p);
  if (!w || w.state === "ok") return T("Укладываетесь: до сброса всех окон хватит с запасом.", "On track: every window lasts until its reset with room to spare.");
  const label = winLabel(w.id), name = p.name || p.id;
  if (w.state === "pace") return T(`Темп выше цели — ${label.toLowerCase()}: ${winForecast(w)}.`, `Pace above target — ${label.toLowerCase()}: ${winForecast(w)}.`);
  if (w.state === "high") return T(`Почти всё — ${label}: осталось ${100 - Math.round(w.used_percent)}%. Новые задачи на ${name} лучше отложить до сброса.`,
    `Almost used up — ${label}: ${100 - Math.round(w.used_percent)}% left. Better hold new ${name} tasks until the reset.`);
  return T(`Исчерпан — ${label}: задачи на ${name} ждут сброса.`, `Used up — ${label}: ${name} tasks wait for the reset.`);
}
// цвет счётчика окна в левой панели: красный — от порога предупреждения и при исчерпании; тёмно-жёлтый — при темпе
// выше цели и на подходе к порогу (за LIM_NEAR пунктов до него); иначе обычный
const LIM_NEAR = 20;
function winValClass(w, warn) {
  if (!winLive(w)) return "lv-none";
  if (w.state === "high" || w.state === "out") return "lv-out";
  return w.state === "pace" || (w.used_percent || 0) >= warn - LIM_NEAR ? "lv-pace" : "lv-ok";
}

// Блок «Лимиты» внизу левой колонки. Нет ключа limits (сервер, старая служба) — блока нет.
export function renderLimits(s) {
  const box = $("plimits");
  if (SERVER || !s || !("limits" in s)) { box.hidden = true; return; }
  const tip = T("Расход токенов и лимиты подробно: шкалы, цель на сейчас, прогноз", "Token usage and limits in detail: bars, target for now, forecast");
  const warn = (s.limits && Number(s.limits.warn_percent)) || 90;
  const rows = limProviders(s.limits).map(p => {
    const wins = p.windows || [];
    const right = limHasData(p) ? wins.map(w => `<span title="${esc(winTip(w))}"><span class="ls">${esc(winLabel(w.id, true))}</span> `
      + `<b class="${winValClass(w, warn)}">${winLive(w) ? pct(w.used_percent) : "—"}</b></span>`).join("")
      : `<span class="lnd" title="${esc(p.note || "")}">${T("нет данных", "no data")}</span>`;
    return `<div class="lrow"><span class="ln" title="${esc(p.name || p.id)}">${esc(p.name || p.id)}</span><span class="lw">${right}</span></div>`;
  });
  setHTML(box, `<div class="lh"><h2 id="plimttl">${T("Лимиты", "Limits")}</h2>`
    + `<button type="button" class="lk" data-usage-open title="${esc(tip)}">${T("Подробно ›", "Details ›")}</button></div>` + rows.join(""));
  box.hidden = false;
}

// карточка провайдера в окне «Расход»: вердикт, шкала каждого окна с меткой цели и прогнозом
export function limCard(p) {
  const [st, word] = limStatus(p), data = limHasData(p), wins = data ? p.windows : [];
  const plan = [p.plan, p.status === "error" && data ? T("данные не обновились", "data not refreshed") : ""].filter(Boolean).join(" · ");
  const rows = wins.map(w => {
    const live = winLive(w), used = live ? Math.max(0, Math.min(100, w.used_percent || 0)) : 0;
    const target = live && w.target_percent != null ? Math.max(0, Math.min(100, w.target_percent)) : null;
    const shift = target == null ? 0 : target < 12 ? "0" : target > 88 ? "-100%" : "-50%";
    const cap = target == null ? "" : `<span style="left:${target}%;transform:translateX(${shift})">${T(`сейчас: ${limDur((w.elapsed || 0) * (w.window_seconds || 0))} из ${limDur(w.window_seconds)}`,
      `now: ${limDur((w.elapsed || 0) * (w.window_seconds || 0))} of ${limDur(w.window_seconds)}`)}</span>`;
    // как в макете: под названием — всегда строка сброса, ниже — прогноз, только при темпе выше цели и почти у края
    const fc = live ? winForecast(w) : "";
    return `<div class="lwin" title="${esc(winTip(w))}"><div class="wt"><span class="wl">${esc(winLabel(w.id))}</span>`
      + `<span class="wres">${esc(winReset(w))}</span>${fc ? `<span class="wfc ws-${esc(w.state)}">${esc(fc)}</span>` : ""}</div>`
      + `<div class="wbar"><div class="lbar">${used > 0 ? `<i class="f ${esc(w.state)}" style="width:${used}%;min-width:4px"></i>` : ""}`
      + `${target == null ? "" : `<i class="tk" style="left:${target}%"></i>`}</div><div class="lcap">${cap}</div></div>`
      + `<div class="wp${w.state === "high" || w.state === "out" ? " lv-out" : ""}">${live ? pct(w.used_percent) : "—"}</div></div>`;
  });
  return `<section class="lcard"><div class="lch"><h3>${esc(p.name || p.id)}</h3>${plan ? `<span class="lplan">${esc(plan)}</span>` : ""}`
    + `<span class="lst ${esc(st)}"${p.note ? ` title="${esc(p.note)}"` : ""}>${esc(word)}</span></div>`
    + `<p class="lverd ${esc(st)}">${esc(limVerdict(p))}</p>${rows.join("")}`
    + (!data && p.note ? `<p class="lnote">${esc(p.note)}</p>` : "") + `</section>`;
}
