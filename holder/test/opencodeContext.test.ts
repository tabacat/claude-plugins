import { describe, expect, test } from "bun:test";
import { type ContextEntry, estimatedContext, promptSize, toolPart } from "../src/opencodeContext";

/** A text of `tokens` estimated tokens. */
const text = (key: string, tokens: number) => ({ key, text: "x".repeat(tokens * 4) });
const tokensOf = (event: ReturnType<typeof estimatedContext>) => Object.fromEntries(event!.categories.map((c) => [c.key, c.tokens]));
const sum = (event: ReturnType<typeof estimatedContext>) => event!.categories.reduce((all, c) => all + c.tokens, 0);

describe("the estimated context", () => {
  const entries: ContextEntry[] = [
    { parts: [text("chat", 100)] },
    { total: 1100, parts: [text("reasoning", 200)] },
    { total: 1700, parts: [text("chat", 5000)] },
    { parts: [text("chat", 5000)] },
  ];

  test("the parts before the last step, scaled to its size; the rest is the baseline", () => {
    const event = estimatedContext(entries, 200_000);
    expect(event).toMatchObject({ kind: "context", id: "context", used: 1700, window: 200_000, estimated: true });
    // the first step: 1100 - 100 = 1000 baseline; 700 for the estimated 300; the last step's own output is not in it
    expect(tokensOf(event)).toEqual({ "opencode:baseline": 1001, chat: 233, reasoning: 466 });
    expect(sum(event)).toBe(1700);
  });

  test("one step: its own output is not counted", () => {
    const event = estimatedContext([{ parts: [text("chat", 100)] }, { total: 900, parts: [text("reasoning", 50)] }], 1000);
    expect(tokensOf(event)).toEqual({ "opencode:baseline": 800, chat: 100 });
  });

  test("under the baseline everything shrinks", () => {
    const event = estimatedContext(
      [{ total: 1000, parts: [text("files", 250)] }, { total: 500, parts: [] }],
      2000,
    );
    expect(tokensOf(event)).toEqual({ "opencode:baseline": 400, files: 100 });
    expect(sum(event)).toBe(500);
  });

  test("null without a measured step or a window", () => {
    expect(estimatedContext([], 1000)).toBeNull();
    expect(estimatedContext([{ parts: [text("chat", 10)] }, { total: 0, parts: [] }], 1000)).toBeNull();
    expect(estimatedContext(entries, undefined)).toBeNull();
  });

  test("the category of each kind of tool", () => {
    const kinds = {
      files: ["read", "write", "edit", "multiedit", "patch", "apply_patch", "grep", "glob", "list"],
      shell: ["bash", "shell"],
      agents: ["task", "subagent"],
      codemode: ["execute"],
      skills: ["skill"],
      other_tools: ["webfetch", "todowrite"],
    };
    for (const [key, names] of Object.entries(kinds)) {
      for (const name of names) {
        expect(toolPart(name, {}, "").key).toBe(`opencode:${key}`);
      }
    }
    expect(toolPart("read", { a: 1 }, "out").text).toBe('{"a":1}out');
  });

  test("the size of a prompt counts the cached tokens", () => {
    expect(promptSize({ input: 10, output: 99, cache: { read: 4, write: 2 } })).toBe(16);
    expect(promptSize(undefined)).toBe(0);
  });
});
