// Numbers, money and times as the panel shows them.
import { locale, T } from "./lang.svelte.ts";

/** Zero for what is not a number: an older service can leave a field out. */
export const finite = (value: unknown): number => (Number.isFinite(value) ? (value as number) : 0);
const isDate = (date: Date): boolean => !Number.isNaN(date.getTime());

/** Hours and minutes. */
export const clock = (at: Date | number | string): string => {
  const date = new Date(at);
  return isDate(date) ? date.toLocaleTimeString(locale(), { hour: "2-digit", minute: "2-digit" }) : "";
};

/** The time of today, else the day. */
export function time(iso: string | null | undefined): string {
  const date = new Date(iso ?? "");
  if (!isDate(date)) return "";
  return new Date().toDateString() === date.toDateString() ? clock(date) : date.toLocaleDateString(locale(), { day: "numeric", month: "short" });
}

export function fullTime(iso: string | null | undefined): string {
  const date = new Date(iso ?? "");
  return isDate(date)
    ? date.toLocaleString(locale(), { day: "numeric", month: "long", year: "numeric", hour: "2-digit", minute: "2-digit" })
    : "";
}

export function duration(minutes: number): string {
  if (minutes < 1) return T("меньше минуты", "under a minute");
  if (minutes < 90) return Math.round(minutes) + T(" мин", " min");
  return minutes < 2880 ? (minutes / 60).toFixed(1) + T(" ч", " h") : (minutes / 1440).toFixed(1) + T(" дн", " d");
}

export const number = (value: unknown): string => finite(value).toLocaleString(locale());

/** 950, 12k, 3.4M. */
export function tokens(value: unknown): string {
  const n = finite(value);
  if (n >= 1e6) return (n / 1e6).toFixed(1) + "M";
  return n >= 1e3 ? Math.round(n / 1e3) + "k" : String(n);
}

export function money(value: unknown): string {
  if (!Number.isFinite(value)) return "—";
  const n = value as number;
  return "$" + (n >= 100 ? n.toFixed(0) : n >= 0.995 ? n.toFixed(2) : n > 0 ? n.toFixed(3) : "0");
}

/** The price in a task row: cents; less than a cent as `money`. */
export const rowMoney = (value: unknown): string =>
  Number.isFinite(value) && (value as number) >= 0.01 && (value as number) < 100 ? "$" + (value as number).toFixed(2) : money(value);

export const shortModel = (model: string | null | undefined): string => (model || "?").replace(/^claude-/, "");

/** "claude-opus-5-5" as "opus 5.5", "deepseek-v4 · opencode" as "deepseek v4 · opencode". */
export const modelName = (model: string): string =>
  model.replace(/(^|\s)claude-/g, "$1").replace(/-(\d+)-(\d+)(?=$|\s|-)/g, " $1.$2").replace(/(\S)-(?=\S)/g, "$1 ");

export interface InputTokens {
  input?: number;
  cache_read?: number;
  cache_write?: number;
}

/** The share of input tokens that came from the cache, in percent; null without input tokens. */
export function cacheShare(usage: InputTokens | null | undefined): number | null {
  const read = finite(usage?.cache_read);
  const total = finite(usage?.input) + read + finite(usage?.cache_write);
  return total > 0 ? (read / total) * 100 : null;
}

export function cacheHit(usage: InputTokens | null | undefined): string {
  const share = cacheShare(usage);
  return share === null ? "—" : Math.round(share) + "%";
}
