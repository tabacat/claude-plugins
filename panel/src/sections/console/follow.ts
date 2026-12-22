// When a tab opens a session again by itself. Each rule gives the reason: it goes to the log.
import type { ConsoleKind, SessionStep } from "../../lib/types.ts";
import { isLive, itemOf } from "./session.ts";

interface Shown {
  kind: ConsoleKind;
  sid: string | null;
  state: string;
  terminal: string | null;
}

export type Decision =
  /** Open the session of the tab again: the service itself moves to the continuation. */
  | { act: "open"; why: string }
  /** The session has ended for good: look at it no more. */
  | { act: "end"; why: string }
  | { act: "skip"; why: string };

/**
 * A new state of the task. The session was stopped and another one goes on with its work: the tab follows. The session
 * waits for its next turn and `attach` has ended: it opens once more. Ended without a continuation: the tab keeps its last
 * screen, because opening it would start the session again. A session that the user continued (`resume`) stays as it is.
 */
export function follow(tab: Shown, items: SessionStep[], followed: string | null): Decision {
  const item = itemOf(items, "attach", tab.sid);
  if (followed === tab.sid) return { act: "skip", why: "already followed" };
  if (!item) return { act: "skip", why: "no session item" };
  if (item.state === "idle") {
    if (tab.kind !== "attach") return { act: "skip", why: "not an attach tab" };
    if (tab.terminal && tab.state === "running") return { act: "skip", why: "attach still running" };
    if (tab.state !== "exited") return { act: "skip", why: "terminal not ended" };
    return { act: "open", why: "idle, attach ended: reattach" };
  }
  if (item.state !== "ended" && item.state !== "failed") return { act: "skip", why: "session is running" };
  if (items.some((other) => other.kind === "claude" && other.continues === tab.sid)) return { act: "open", why: "continuation" };
  return tab.kind === "attach" ? { act: "end", why: "no continuation" } : { act: "skip", why: "not an attach tab" };
}

/**
 * The console ran, and the service restarted without it. A coordinator, a review and a continued session open again always;
 * `attach` only to a live session: opening an ended one would start it.
 */
export const revives = (tab: Shown, items: SessionStep[]): boolean => tab.kind !== "attach" || isLive(itemOf(items, tab.kind, tab.sid));
