import { describe, expect, test } from "vitest";
import { backgroundTasksOf } from "./tasks.ts";
import type { SessionEvent, ToolEvent } from "./types.ts";

const ev = (seq: number, body: (ToolEvent | { kind: "plan"; entries: unknown[] }) & { id?: string }): SessionEvent =>
  ({ v: 1, seq, at: "2026-01-01T10:00:00Z", turn: 1, ...body });

describe("backgroundTasksOf", () => {
  test("extracts subagents, background shell commands, and plan entries sorted by status", () => {
    const events: SessionEvent[] = [
      ev(1, { kind: "tool", id: "t1", name: "Read", title: "Read file", status: "done", input: { path: "a.ts" } }),
      ev(2, { kind: "tool", id: "a1", name: "agent", title: "Explore dock", status: "done", input: { role: "Explorer" }, output: "Done" }),
      ev(3, { kind: "tool", id: "s1", name: "bash", title: "npm run dev", status: "running", input: { run_in_background: true }, output: "ready" }),
      ev(4, { kind: "tool", id: "s2", name: "bash", title: "vitest", status: "error", input: { run_in_background: true }, output: "fail" }),
      ev(5, { kind: "plan", id: "plan", entries: [
        { content: "Step 1", status: "completed" },
        { content: "Step 2", status: "pending" },
        { content: "Cancelled step", status: "cancelled" },
      ] }),
    ];

    const list = backgroundTasksOf(events, true);
    expect(list.map((t) => [t.kind, t.title, t.status])).toEqual([
      ["shell", "npm run dev", "running"],
      ["task", "Step 2", "pending"],
      ["shell", "vitest", "error"],
      ["agent", "Explore dock", "done"],
      ["task", "Step 1", "done"],
    ]);
    expect(list.find((t) => t.id === "a1")?.subtitle).toBe("Explorer");
  });

  test("marks running tools as done when the session is no longer running", () => {
    const events: SessionEvent[] = [
      ev(1, { kind: "tool", id: "a1", name: "invoke_subagent", title: "Research", status: "running", input: { Role: "Researcher" } }),
    ];
    expect(backgroundTasksOf(events, false)).toEqual([
      expect.objectContaining({ id: "a1", kind: "agent", status: "done" }),
    ]);
  });

  test("extracts latest TodoWrite entries", () => {
    const events: SessionEvent[] = [
      ev(1, { kind: "tool", id: "td1", name: "TodoWrite", title: "Todos", status: "done", input: { todos: [{ content: "Old", status: "pending" }] } }),
      ev(2, { kind: "tool", id: "td2", name: "TodoWrite", title: "Todos", status: "done", input: { todos: [{ content: "Current", status: "in_progress" }, { content: "Next", status: "pending" }] } }),
    ];
    expect(backgroundTasksOf(events, true).map((t) => [t.title, t.status])).toEqual([
      ["Current", "running"],
      ["Next", "pending"],
    ]);
  });

  test("drops stale foreground shell entry on unmerged running-then-done stream", () => {
    const events: SessionEvent[] = [
      ev(1, { kind: "tool", id: "fg1", name: "bash", title: "git status", status: "running", input: { command: "git status" } }),
      ev(2, { kind: "tool", id: "fg1", name: "bash", title: "git status", status: "done", input: { command: "git status" }, output: "clean" }),
    ];
    expect(backgroundTasksOf(events, true)).toEqual([]);
  });
});
