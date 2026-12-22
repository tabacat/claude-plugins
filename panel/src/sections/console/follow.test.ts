import { describe, expect, test } from "vitest";
import type { SessionStep } from "../../lib/types.ts";
import { follow, revives } from "./follow.ts";

const item = (sid: string, state: string, more: Partial<SessionStep> = {}): SessionStep =>
  ({ key: sid, kind: "claude", sid, role: "worker", step: 3, round: null, half: null, label: "", started_at: null, state, ...more });
const tab = (more = {}) => ({ kind: "attach" as const, sid: "a", state: "running", terminal: "t", ...more });
const ended = tab({ state: "exited" });

describe("a tab follows its session", () => {
  test.each([
    ["the work goes on in another session", tab(), [item("a", "ended"), item("b", "working", { continues: "a" })], "open"],
    ["it waits for its next turn and the program has ended", ended, [item("a", "idle")], "open"],
    ["it waits, and the program still runs", tab(), [item("a", "idle")], "skip"],
    ["it runs", ended, [item("a", "working")], "skip"],
    ["it has ended for good", ended, [item("a", "failed")], "end"],
    ["the user continued it himself", tab({ kind: "resume" }), [item("a", "ended")], "skip"],
    ["the task does not list it", ended, [], "skip"],
  ])("%s", (_, shown, items, act) => {
    expect(follow(shown, items, null).act).toBe(act);
  });

  test("one time for one session", () => {
    expect(follow(ended, [item("a", "idle")], "a").act).toBe("skip");
  });
});

test("after a restart of the service `attach` comes back only to a live session, other consoles always", () => {
  expect(revives(ended, [item("a", "idle")])).toBe(true);
  expect(revives(ended, [item("a", "ended")])).toBe(false);
  expect(revives(tab({ kind: "coordinator", sid: null }), [])).toBe(true);
  expect(revives(tab({ kind: "resume" }), [item("a", "ended")])).toBe(true);
});
