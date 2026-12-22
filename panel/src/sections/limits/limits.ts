// What the windows of the subscription limits mean. The service sends the state of a window; the panel does not count it again.
import { clock } from "../../lib/format.ts";
import { locale, T } from "../../lib/lang.svelte.ts";
import type { Limits, LimitProvider, LimitWindow } from "../../lib/types.ts";

type Used = LimitWindow["state"] & keyof typeof RANK;
/** The state of a provider: of its worst window. */
export type Status = Used | "none";

const RANK = { ok: 0, pace: 1, high: 2, out: 3 } as const;
/** So many points before the warning the number already gets a colour. */
const NEAR = 20;
export const WARN = 90;

/** A window that has started and has data. */
export const isLive = (window: LimitWindow): window is LimitWindow & { state: Used } => window.state in RANK;

const secondsTo = (iso: string | null): number => (Date.parse(iso ?? "") - Date.now()) / 1000;
const share = (value: number | null | undefined): number => Math.max(0, Math.min(100, value ?? 0));
export const percent = (value: number | null | undefined): string => (value == null ? "—" : Math.round(value) + "%");
const left = (window: LimitWindow): number => 100 - Math.round(window.used_percent ?? 0);

export function windowLabel(id: string, short = false): string {
  switch (id) {
    case "five_hour": return short ? T("5 ч", "5h") : T("5 часов", "5 hours");
    case "week": return short ? T("нед", "wk") : T("Неделя", "Week");
    case "month": return short ? T("мес", "mo") : T("Месяц", "Month");
    default: return id;
  }
}

/** 45 мин, 2 ч 02 мин, 2 дн 9 ч. */
export function span(seconds: number | null | undefined): string {
  const minutes = Math.max(0, Math.round((seconds || 0) / 60));
  if (minutes < 60) return minutes + T(" мин", " min");
  const hours = Math.floor(minutes / 60);
  const days = Math.floor(hours / 24);
  if (days) return days + T(" дн", " d") + (hours % 24 ? ` ${hours % 24}${T(" ч", " h")}` : "");
  return hours + T(" ч", " h") + (minutes % 60 ? ` ${String(minutes % 60).padStart(2, "0")}${T(" мин", " min")}` : "");
}

/** Today: the time; in a week: the weekday and the time; later: the day. */
export function resetTime(iso: string | null): string {
  const at = new Date(iso ?? "");
  if (Number.isNaN(at.getTime())) return "—";
  const noDot = (text: string) => text.replace(/\.$/, "");
  if (at.toDateString() === new Date().toDateString()) return T("в ", "at ") + clock(at);
  if (at.getTime() - Date.now() < 7 * 864e5) return `${noDot(at.toLocaleDateString(locale(), { weekday: "short" }))} ${clock(at)}`;
  return noDot(at.toLocaleDateString(locale(), { day: "numeric", month: "short" }));
}

/** Only when the pace is above the target or little is left. */
export function forecast(window: LimitWindow): string {
  if (window.state === "pace") {
    const end = span(secondsTo(window.runs_out_at));
    const reset = span(secondsTo(window.resets_at));
    return T(`кончится через ~${end}, сброс через ${reset}`, `runs out in ~${end}, resets in ${reset}`);
  }
  return window.state === "high" ? T(`осталось ${left(window)}%`, `${left(window)}% left`) : "";
}

export function resetText(window: LimitWindow): string {
  if (window.state === "idle") return T("откроется с первым запросом", "opens with the first request");
  if (!isLive(window)) return T("нет данных", "no data");
  const at = resetTime(window.resets_at);
  return window.state === "out" ? T(`исчерпан · сброс ${at}`, `used up · resets ${at}`) : T(`сброс ${at}`, `resets ${at}`);
}

const passed = (window: LimitWindow): string => span((window.elapsed ?? 0) * (window.window_seconds ?? 0));

export function windowTip(window: LimitWindow): string {
  const label = windowLabel(window.id);
  if (window.state === "idle")
    return T(`${label}: окно ещё не началось, оно откроется с первым запросом.`, `${label}: the window has not started; it opens with the first request.`);
  if (!isLive(window)) return T(`${label}: нет данных.`, `${label}: no data.`);
  const [used, target, done, all] = [percent(window.used_percent), percent(window.target_percent), passed(window), span(window.window_seconds)];
  return T(`${label}: израсходовано ${used}. Цель на сейчас ${target}: прошло ${done} из ${all}. `,
    `${label}: ${used} used. Target for now ${target}: ${done} of ${all} passed. `) + outcome(window);
}

function outcome(window: LimitWindow): string {
  const at = resetTime(window.resets_at);
  if (window.state === "out") return T(`Лимит исчерпан, сброс ${at}.`, `The limit is used up, resets ${at}.`);
  if (window.state === "high") return T(`Осталось ${left(window)}%, сброс ${at}.`, `${left(window)}% left, resets ${at}.`);
  if (!window.runs_out_at) return T(`При этом темпе хватит до сброса (${at}).`, `At this pace it lasts until the reset (${at}).`);
  const end = span(secondsTo(window.runs_out_at));
  const reset = span(secondsTo(window.resets_at));
  return T(`При этом темпе лимит кончится через ~${end}, до сброса ${reset}.`, `At this pace the limit runs out in ~${end}, ${reset} before the reset.`);
}

/** The scale of a window: how much is used, where the target is now and what is written under it. */
export function scale(window: LimitWindow): { used: number; target: number | null; caption: string } {
  if (!isLive(window)) return { used: 0, target: null, caption: "" };
  const target = window.target_percent == null ? null : share(window.target_percent);
  const [done, all] = [passed(window), span(window.window_seconds)];
  return { used: share(window.used_percent), target, caption: target === null ? "" : T(`сейчас: ${done} из ${all}`, `now: ${done} of ${all}`) };
}

/** The colour of a number in the left column. */
export function tone(window: LimitWindow, warnAt: number): "ok" | "pace" | "out" | "none" {
  if (!isLive(window)) return "none";
  if (window.state === "high" || window.state === "out") return "out";
  return window.state === "pace" || (window.used_percent ?? 0) >= warnAt - NEAR ? "pace" : "ok";
}

export type ShownProvider = Pick<LimitProvider, "id" | "windows"> & Partial<LimitProvider>;

/** Null: the service could not get the limits. Then both providers have no data. */
export const providers = (limits: Limits | null): ShownProvider[] =>
  limits?.providers ?? [{ id: "claude", name: "Claude", windows: [] }, { id: "opencode", name: "opencode", windows: [] }];

/** A window that has not started is data too. */
export const hasData = (provider: ShownProvider): boolean => provider.windows.some((window) => window.state !== "no_data");

/** By its state, then the farthest above its target. */
export function worstWindow(provider: ShownProvider): (LimitWindow & { state: Used }) | null {
  const gap = (window: LimitWindow) => (window.used_percent ?? 0) - (window.target_percent ?? 0);
  return provider.windows.filter(isLive).reduce<(LimitWindow & { state: Used }) | null>((worst, window) => {
    if (!worst) return window;
    const more = RANK[window.state] - RANK[worst.state] || gap(window) - gap(worst);
    return more > 0 ? window : worst;
  }, null);
}

export const status = (provider: ShownProvider): Status => (hasData(provider) ? worstWindow(provider)?.state ?? "ok" : "none");

export function statusWord(value: Status): string {
  switch (value) {
    case "ok": return T("в норме", "on track");
    case "pace": return T("темп выше цели", "pace above target");
    case "high": return T("почти всё", "almost used up");
    case "out": return T("исчерпан", "used up");
    case "none": return T("нет данных", "no data");
  }
}

export function verdict(provider: ShownProvider): string {
  if (!hasData(provider)) return T("Нет данных о лимитах.", "No limit data.");
  const window = worstWindow(provider);
  if (!window || window.state === "ok")
    return T("Укладываетесь: до сброса всех окон хватит с запасом.", "On track: every window lasts until its reset with room to spare.");
  const label = windowLabel(window.id);
  const name = provider.name || provider.id;
  if (window.state === "pace") return T("Темп выше цели — ", "Pace above target — ") + `${label.toLowerCase()}: ${forecast(window)}.`;
  if (window.state === "high")
    return T(`Почти всё — ${label}: осталось ${left(window)}%. Новые задачи на ${name} лучше отложить до сброса.`,
      `Almost used up — ${label}: ${left(window)}% left. Better hold new ${name} tasks until the reset.`);
  return T(`Исчерпан — ${label}: задачи на ${name} ждут сброса.`, `Used up — ${label}: ${name} tasks wait for the reset.`);
}
