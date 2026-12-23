import { beforeEach, expect, test } from "vitest";
import { setLang } from "../../../lib/lang.svelte.ts";
import { event } from "../testing/service.ts";
import { contextInfo, contextParts, kilo, thresholds } from "./context.ts";
import type { ContextEvent, SessionStatus } from "./types.ts";

beforeEach(() => setLang("en"));

const status = (more: Partial<SessionStatus> = {}): SessionStatus => ({ status: "idle", compact: true, window: 200_000, window_default: 200_000, ...more });
const usage = (seq: number, context: number | null, window: number | null = null) => event({ kind: "usage", seq, context, window });
const snapshot = (seq: number, more: Partial<ContextEvent> = {}) => event({ kind: "context", seq, used: 50_000, window: 1_000_000, categories: [], ...more });
const compacted = (seq: number) => event({ kind: "system", seq, text: "", code: "compacted" });

test("the share is of the threshold and not of the window of the model", () => {
  expect(contextInfo([usage(1, 50_000, 1_000_000)], status(), null)).toMatchObject({ used: 50_000, window: 1_000_000, base: 200_000, percent: 25 });
  expect(contextInfo([usage(1, 50_000, 1_000_000)], status(), 100_000)).toMatchObject({ base: 100_000, percent: 50 });
  // The session has no threshold of its own: the one of the CLI, else the window.
  expect(contextInfo([usage(1, 50_000, 1_000_000), snapshot(2, { threshold: 500_000 })], status({ compact: false }), null)).toMatchObject({ percent: 10 });
  expect(contextInfo([usage(1, 50_000, 1_000_000)], status({ compact: false }), null)).toMatchObject({ percent: 5 });
});

test("the newest turn gives the context, the newest one that names a window gives the window", () => {
  const events = [usage(7, 60_000), usage(3, 10_000, 400_000), usage(5, null, 800_000), usage(6, 40_000)];
  expect(contextInfo(events, status(), null)).toMatchObject({ used: 60_000, window: 800_000 });
});

test("without a window nothing is a share of it", () => {
  const info = contextInfo([usage(1, 50_000)], status(), null)!;
  expect(info).toMatchObject({ used: 50_000, base: 0, percent: null });
  expect(contextParts(info)).toMatchObject({ reserve: 0, free: 0 });
});

test("after a compaction the size is not known until the next turn, and the old parts are gone", () => {
  const before = [usage(1, 190_000, 1_000_000), snapshot(2), compacted(3)];
  expect(contextInfo(before, status(), null)).toMatchObject({ used: null, percent: null, snapshot: null });
  expect(contextInfo([...before, snapshot(4, { used: 20_000 })], status(), null)).toMatchObject({ used: 20_000 });
  expect(contextInfo([...before, usage(5, 30_000)], status(), null)).toMatchObject({ used: 30_000, percent: 15 });
  expect(contextInfo([], status(), null)).toBeNull();
});

test("the compactions of the holder and of the CLI itself count, the failed ones do not", () => {
  const system = (seq: number, code: string) => event({ kind: "system", seq, text: "", code });
  expect(contextInfo([usage(1, 50_000)], status(), null)).toMatchObject({ compactions: 0 });
  const events = [usage(1, 50_000), compacted(2), usage(3, 60_000), system(4, "context_compaction"), system(5, "compact_failed"), system(6, "restarted")];
  expect(contextInfo(events, status(), null)).toMatchObject({ compactions: 2, used: 60_000 });
});

test("the messages stand first, then the bigger parts; the reserve is a part of what is left", () => {
  const categories = [
    { key: "skills", tokens: 10 }, { key: "mcp_tools", tokens: 30 }, { key: "messages", tokens: 20 }, { key: "new_kind", tokens: 5 },
    { key: "autocompact_buffer", tokens: 33_000 }, { key: "free_space", tokens: 900_000 }, { key: "custom_agents", tokens: 0 },
  ];
  const events = [snapshot(1, { categories }), usage(2, 180_000)];
  const { parts, reserve, free } = contextParts(contextInfo(events, status(), null)!);
  expect(parts.map((part) => part.name)).toEqual(["Messages", "MCP tools", "Skills", "new_kind"]);
  expect([reserve, free]).toEqual([20_000, 0]);
});

test("the thresholds to pick fit the window, with the default and the one in force", () => {
  expect(thresholds("abc", 400_000, status({ window_default: 250_000 }), 120_000)).toEqual([120_000, 200_000, 250_000, 300_000, 400_000]);
  expect(thresholds("abc", 0, status(), 200_000)).toEqual([200_000, 300_000, 400_000, 500_000, 700_000, 1_000_000]);
  expect(thresholds("opencode-1", 0, status(), 200_000)).toEqual([100_000, 150_000, 200_000]);
});

test("short numbers", () => {
  expect([950, 12_500, 200_000, 999_960, 1_500_000, null].map(kilo)).toEqual(["950", "12.5K", "200K", "1M", "1.5M", "0"]);
});
