// When the context of a coordinator is stale: the prompt cache of the model has expired, so the next message pays for the
// whole conversation again.
import type { SessionEvent, SessionStatus } from "./types.ts";

export const STALE_MS = 60 * 60 * 1000;
/** A smaller context costs little to read again. */
export const STALE_TOKENS = 50_000;

export interface Stale {
  idleMs: number;
  /** Null: the size is not known. */
  tokens: number | null;
  /** The `seq` of the end of the last turn. */
  turn: number;
}

/** `closed`: the turn after which the user has hidden the warning. */
export function staleness(events: SessionEvent[], status: SessionStatus | null, tokens: number | null, closed: number | null, now: number): Stale | null {
  if (!status || status.status === "running") return null;
  const last = events.findLast((event) => event.kind === "turn_start" || event.kind === "turn_end");
  if (last?.kind !== "turn_end" || last.seq === closed) return null;
  const idleMs = now - Date.parse(last.at);
  if (!(idleMs >= STALE_MS) || (tokens !== null && tokens < STALE_TOKENS)) return null;
  return { idleMs, tokens, turn: last.seq };
}
