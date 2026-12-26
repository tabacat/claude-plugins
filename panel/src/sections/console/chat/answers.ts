// A question of the session and the answer that the user puts together before it goes, all parts in one request.
import { T } from "../../../lib/lang.svelte.ts";
import type { AnswerEvent, AskEvent, AskQuestion } from "./types.ts";

export const PERMISSIONS: { reply: string; label: () => string }[] = [
  { reply: "once", label: () => T("Разрешить один раз", "Allow once") },
  { reply: "always", label: () => T("Разрешать всегда", "Always allow") },
  { reply: "reject", label: () => T("Отклонить", "Reject") },
];

/** For each part of the question: the picked options and the user's own words. */
export interface Draft {
  step: number;
  picked: string[][];
  own: string[];
}

export const emptyDraft = (): Draft => ({ step: 0, picked: [], own: [] });

/** A permission is one question with the three answers; an ask without parts is one question with any answer. */
export function questionsOf(ask: AskEvent): AskQuestion[] {
  if (ask.ask_kind !== "permission" && ask.questions?.length) return ask.questions;
  return [{ key: "q", text: ask.text || "", options: ask.options ?? [], multiple: false, custom: ask.ask_kind !== "permission" }];
}

export const stepOf = (ask: AskEvent, draft: Draft): number => Math.min(draft.step, questionsOf(ask).length - 1);
const ownText = (draft: Draft, i: number): string => (draft.own[i] ?? "").trim();
export const isReady = (draft: Draft, i: number): boolean => !!draft.picked[i]?.length || !!ownText(draft, i);

/** One choice and the user's own words exclude each other. The part stays: only the user goes to the next one. */
export function pick(ask: AskEvent, draft: Draft, option: string, on: boolean): void {
  const i = stepOf(ask, draft);
  if (questionsOf(ask)[i]!.multiple) {
    const others = (draft.picked[i] ?? []).filter((other) => other !== option);
    draft.picked[i] = on ? [...others, option] : others;
    return;
  }
  draft.picked[i] = [option];
  draft.own[i] = "";
}

export function writeOwn(ask: AskEvent, draft: Draft, text: string): void {
  const i = stepOf(ask, draft);
  draft.own[i] = text;
  if (text.trim() && !questionsOf(ask)[i]!.multiple) draft.picked[i] = [];
}

/** What session_answer sends. */
export function answerValue(ask: AskEvent, draft: Draft): { ask_id: string; reply: string | string[]; text?: string } {
  const questions = questionsOf(ask);
  const picked = (i: number) => [...(draft.picked[i] ?? [])];
  if (ask.ask_kind === "permission") return { ask_id: ask.id, reply: picked(0)[0] ?? "" };
  if (questions.length > 1) return { ask_id: ask.id, reply: questions.map((_, i) => ownText(draft, i) || picked(i).join(", ")) };
  const text = ownText(draft, 0);
  return { ask_id: ask.id, reply: picked(0), ...(text ? { text } : {}) };
}

/** What the user has put together, in words: a question that is gone leaves it to the message field. A permission leaves nothing. */
export function draftText(ask: AskEvent, draft: Draft): string {
  if (ask.ask_kind === "permission") return "";
  const questions = questionsOf(ask);
  const given = questions.map((question, i) => ({ question, words: ownText(draft, i) || (draft.picked[i] ?? []).join(", ") })).filter(({ words }) => words);
  return given.map(({ question, words }) => (questions.length > 1 ? `${question.text || question.header}: ${words}` : words)).join("\n");
}

/** The question was closed without the user: a message of the queue, a stopped turn or an error did it. */
export const isWithdrawn = (ask: AskEvent, { reply, text }: AnswerEvent): boolean =>
  reply === "cancel" && !text && !questionsOf(ask).some((question) => question.options?.includes("cancel"));

/** The answer in words. */
export function answerText({ reply, text }: AnswerEvent): string {
  const words = (Array.isArray(reply) ? reply : [reply]).filter((one): one is string => !!one && one !== "custom")
    .map((one) => PERMISSIONS.find((permission) => permission.reply === one)?.label() ?? one);
  return [...words, ...(text ? [text] : [])].join(", ");
}

/** The answer to each question of the ask, in their order; null when the log does not say which answer is for which question. */
export function answersByQuestion(ask: AskEvent, answer: AnswerEvent): string[] | null {
  const { length } = questionsOf(ask);
  if (length === 1) return [answerText(answer)];
  return answer.replies?.length === length ? answer.replies : null;
}
