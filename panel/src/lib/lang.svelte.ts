// The language of the panel. Page-wide and reactive: every text that calls T() repaints when the language changes.

export type Lang = "ru" | "en";

const LOCALES: Record<Lang, string> = { ru: "ru-RU", en: "en-GB" };

let current = $state<Lang>("ru");

export const toLang = (value: unknown): Lang => (value === "en" ? "en" : "ru");

export const lang = (): Lang => current;
export const locale = (): string => LOCALES[current];

export function setLang(value: Lang): void {
  current = value;
  document.documentElement.lang = value;
}

/** The text in the language of the panel. */
export const T = (ru: string, en: string): string => (current === "en" ? en : ru);

/** English plural. */
export const pl = (n: number, one: string, many: string): string => (n === 1 ? one : many);

/** Russian plural: 1 задача, 2 задачи, 5 задач. */
export function plRu(n: number, one: string, few: string, many: string): string {
  const units = n % 10;
  const tens = n % 100;
  if (units === 1 && tens !== 11) return one;
  return units >= 2 && units <= 4 && (tens < 12 || tens > 14) ? few : many;
}
