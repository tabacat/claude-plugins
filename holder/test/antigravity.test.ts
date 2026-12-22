import { afterEach, describe, expect, test } from "bun:test";
import { existsSync, mkdirSync, mkdtempSync, readFileSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { Antigravity } from "../src/antigravity";
import { adapterFor, Holder, type HolderDeps } from "../src/holder";
import { type Launch, RecordStore, type SessionRecord } from "../src/record";
import { kinds, until } from "./fake";

const fakeAgy = join(import.meta.dir, "fake-agy.ts");
let counter = 0;
const holders: Holder[] = [];

interface AgyRig {
  store: RecordStore;
  holder: Holder;
  exits: number[];
  agyLog: string;
  record(): SessionRecord;
  lines(): Record<string, unknown>[];
  agy(): Record<string, unknown>[];
}

/** A holder over the fake agy script, in a temporary aiflow home. */
function agyRig(
  record: Partial<SessionRecord> = {},
  options: { silenceMs?: number; env?: Record<string, string> } = {},
): AgyRig {
  const home = mkdtempSync(join(tmpdir(), "aiflow-holder-agy-"));
  const sid = `antigravity-${(0x10000000 + Math.floor(Math.random() * 0xeffffff)).toString(16)}`;
  const dir = join(home, "sessions", "hosted");
  mkdirSync(dir, { recursive: true });
  const agyLog = join(home, "agy.jsonl");
  const launch: Launch = {
    harness: "antigravity",
    serve_argv: [process.execPath, fakeAgy, "--input-format", "stream-json", "--output-format", "stream-json"],
    cwd: home,
    env: { FAKE_AGY_LOG: agyLog, ...options.env },
    model: "gemini-x",
    idle_minutes: 30,
  };
  const full: SessionRecord = {
    sid,
    tool: "antigravity",
    runner: "holder",
    format: "aiflow-events/1",
    status: "idle",
    thread_id: null,
    launch,
    ...record,
  };
  writeFileSync(join(dir, `${sid}.json`), JSON.stringify(full, null, 2));
  const store = new RecordStore(home, sid);
  const exits: number[] = [];
  const deps: HolderDeps = {
    startServer: async () => null,
    adapter: (l, _server, state) => new Antigravity(l, state, { silenceMs: options.silenceMs, closeWaitMs: 2000 }),
    channelPath: (s) =>
      process.platform === "win32"
        ? `\\\\.\\pipe\\aiflow-holder-agy-${process.pid}-${++counter}-${s}`
        : join(home, `a${++counter}.sock`),
    exit: (code) => exits.push(code),
  };
  const holder = new Holder(store, deps);
  holders.push(holder);
  const jsonl = (path: string) =>
    existsSync(path)
      ? readFileSync(path, "utf8")
          .split("\n")
          .filter((l) => l.trim())
          .map((l) => JSON.parse(l))
      : [];
  return {
    store,
    holder,
    exits,
    agyLog,
    record: () => JSON.parse(readFileSync(join(dir, `${sid}.json`), "utf8")),
    lines: () => jsonl(store.log),
    agy: () => jsonl(agyLog),
  };
}

const ended = (r: AgyRig, n = 1) => () => r.lines().filter((l) => l.kind === "turn_end").length >= n;
const starts = (r: AgyRig) => r.agy().filter((e) => e.event === "start");

afterEach(async () => {
  for (const h of holders.splice(0)) {
    await h.end("test over");
  }
});

describe("antigravity", () => {
  test("a new conversation: one stdin line per message, the agent's id becomes the thread, events are unified", async () => {
    const r = agyRig({ pending_prompt: "hi", pending_source: "queue" });
    await r.holder.start();
    await until(ended(r), 8000);

    const start = starts(r)[0];
    expect(start.argv).not.toContain("--conversation");
    const stdin = r.agy().filter((e) => e.event === "stdin");
    expect(JSON.parse(String(stdin[0].line))).toEqual({ event: "user", message: { content: "hi" } });

    await until(() => r.record().thread_id === "conv-new");
    const lines = r.lines();
    expect(kinds(lines)).toEqual(["turn_start", "user", "reasoning", "tool", "tool", "text", "usage", "turn_end"]);
    expect(lines.find((l) => l.kind === "reasoning")?.text).toBe("Let me think.");
    expect(lines.find((l) => l.kind === "text")?.text).toBe("Echo: hi");
    const tools = lines.filter((l) => l.kind === "tool");
    expect(tools.map((t) => t.status)).toEqual(["running", "done"]);
    expect(tools[0].id).toBe(tools[1].id);
    expect(tools[1].output).toBe("hello");
    expect(lines.find((l) => l.kind === "usage")).toMatchObject({ input: 100, output: 10, reasoning: 5, cache_read: 50 });
    expect(lines.at(-1)).toMatchObject({ kind: "turn_end", reason: "stop" });
    await until(() => r.record().status === "idle");
  });

  test("a known thread resumes with --conversation", async () => {
    const r = agyRig({ thread_id: "conv-7" });
    await r.holder.start();
    await until(() => starts(r).length === 1);
    expect(starts(r)[0].argv).toEqual(expect.arrayContaining(["--conversation", "conv-7"]));
    await r.holder.send("again", "panel");
    await until(ended(r), 8000);
    expect(r.record().thread_id).toBe("conv-7");
  });

  test("usage of a turn is the difference to the last result, also across a holder restart", async () => {
    const r = agyRig({ pending_prompt: "one" });
    await r.holder.start();
    await until(ended(r), 8000);
    await r.holder.send("two", "panel");
    await until(ended(r, 2), 8000);
    const usage = r.lines().filter((l) => l.kind === "usage");
    expect(usage[1]).toMatchObject({ input: 100, output: 10, reasoning: 5, cache_read: 50 });
    await until(() => (r.record().adapter_state as { usage_base?: { input: number } })?.usage_base?.input === 200);

    // a new holder on the same conversation: agy counts from its total, the base comes from the record
    await r.holder.end("restart");
    const again = new Holder(r.store, r.holder.deps);
    holders.push(again);
    const before = r.lines().filter((l) => l.kind === "turn_end").length;
    await again.start();
    // the fake agy starts its counter again: FAKE_AGY_BASE is 0, so its next total (100) is below the base
    await again.send("three", "panel");
    await until(ended(r, before + 1), 8000);
    const last = r.lines().filter((l) => l.kind === "usage").at(-1);
    expect(last).toMatchObject({ input: 100 });
  });

  test("two turns run in one agy, and the ids of the second turn do not replace the first", async () => {
    const r = agyRig({ pending_prompt: "one" });
    await r.holder.start();
    await until(ended(r), 8000);
    await r.holder.send("two", "panel");
    await until(ended(r, 2), 8000);

    expect(starts(r).length).toBe(1);
    const lines = r.lines();
    const ids = (turn: number) =>
      lines.filter((l) => l.turn === turn && typeof l.id === "string" && l.kind !== "user").map((l) => String(l.id));
    const first = new Set(ids(1));
    const second = ids(2);
    expect(second).toEqual(expect.arrayContaining(["2:0", "2:1", "2:2", "2:usage"]));
    expect(second.filter((id) => first.has(id))).toEqual([]);
    expect(lines.filter((l) => l.kind === "text").map((l) => l.text)).toEqual(["Echo: one", "Echo: two"]);
  });

  test("a tool after the text of its step keeps the text once, under its first id", async () => {
    const r = agyRig({ pending_prompt: "late" });
    await r.holder.start();
    await until(ended(r), 8000);
    const lines = r.lines();
    const texts = lines.filter((l) => l.kind === "text");
    expect(texts.map((t) => [t.id, t.text])).toEqual([
      ["1:0", "Looking"],
      ["1:1", "Done"],
    ]);
    expect(lines.find((l) => l.kind === "tool")).toMatchObject({ id: "1:0:tool", name: "list_dir", status: "done" });
  });

  test("a result without usage writes no usage and keeps the base", async () => {
    const r = agyRig({ pending_prompt: "one" });
    await r.holder.start();
    await until(ended(r), 8000);
    await r.holder.send("nousage", "panel");
    await until(ended(r, 2), 8000);
    await r.holder.send("three", "panel");
    await until(ended(r, 3), 8000);
    const usage = r.lines().filter((l) => l.kind === "usage");
    expect(usage.map((u) => u.turn)).toEqual([1, 3]);
    expect(usage[1]).toMatchObject({ input: 100, output: 10 });
  });

  test("a cumulative total above the saved base gives the difference after a restart", async () => {
    const r = agyRig(
      { thread_id: "conv-1", adapter_state: { usage_base: { input: 200, output: 20, thinking: 10, cache_read: 100 } } },
      { env: { FAKE_AGY_BASE: "2" } },
    );
    await r.holder.start();
    await r.holder.send("go", "panel");
    await until(ended(r), 8000);
    expect(r.lines().find((l) => l.kind === "usage")).toMatchObject({ input: 100, output: 10, reasoning: 5 });
  });

  test("a message to a running turn waits and becomes the next turn", async () => {
    const r = agyRig({ pending_prompt: "slow" });
    await r.holder.start();
    await until(() => r.agy().some((e) => e.event === "stdin"));
    await r.holder.send("next", "panel");
    expect(r.lines().filter((l) => l.kind === "user").length).toBe(1);
    await until(ended(r, 2), 8000);
    const lines = r.lines();
    const users = lines.filter((l) => l.kind === "user");
    expect(users.map((u) => u.text)).toEqual(["slow", "next"]);
    expect(users[1].source).toBe("panel");
    expect(kinds(lines).filter((k) => k === "turn_start").length).toBe(2);
    expect(lines.findIndex((l) => l.text === "next")).toBeGreaterThan(lines.findIndex((l) => l.kind === "turn_end"));
  });

  test("interrupt ends the turn and goes on with a new agy on the same conversation", async () => {
    const r = agyRig({ pending_prompt: "hang" });
    await r.holder.start();
    await until(() => r.agy().some((e) => e.event === "stdin"));
    await until(() => r.record().thread_id === "conv-new");
    await r.holder.interrupt();
    await until(ended(r));
    expect(r.lines().at(-1)).toMatchObject({ kind: "turn_end", reason: "interrupted" });
    await until(() => starts(r).length === 2);
    expect(starts(r)[1].argv).toEqual(expect.arrayContaining(["--conversation", "conv-new"]));
    expect(r.exits).toEqual([]);

    await r.holder.send("after", "panel");
    await until(ended(r, 2), 8000);
    expect(r.lines().at(-1)).toMatchObject({ kind: "turn_end", reason: "stop" });
  });

  test("an agy that sends nothing for the silence limit ends the turn with an error and starts again", async () => {
    const r = agyRig({ pending_prompt: "hang" }, { silenceMs: 300 });
    await r.holder.start();
    await until(ended(r), 5000);
    const end = r.lines().at(-1);
    expect(end).toMatchObject({ kind: "turn_end", reason: "error" });
    expect(String(end?.error)).toContain("agy sent nothing for");
    await until(() => starts(r).length === 2);
    expect(r.exits).toEqual([]);
  });

  test("agy exiting during a turn fails the turn with stderr and ends the holder", async () => {
    const r = agyRig({ pending_prompt: "crash" });
    await r.holder.start();
    await until(() => r.exits.length > 0, 8000);
    const end = r.lines().find((l) => l.kind === "turn_end");
    expect(end).toMatchObject({ reason: "error" });
    expect(String(end?.error)).toContain("agy exited (code 3)");
    expect(String(end?.error)).toContain("model connection broke");
    const rec = r.record();
    expect(rec.status).toBe("failed");
    expect(rec.holder).toBeNull();
  });

  test("a failed result ends the turn with its error", async () => {
    const r = agyRig({ pending_prompt: "fail" });
    await r.holder.start();
    await until(ended(r), 8000);
    expect(r.lines().at(-1)).toMatchObject({ kind: "turn_end", reason: "error", error: "quota exceeded" });
    await until(() => r.record().status === "failed");
  });

  test("a soft-deny notice on stderr shows in the log", async () => {
    const r = agyRig({ pending_prompt: "deny" });
    await r.holder.start();
    await until(ended(r), 8000);
    const notice = r.lines().find((l) => l.kind === "system" && l.code === "soft_deny");
    expect(String(notice?.text)).toContain("soft-denied");
  });

  test("close ends agy through its stdin, and the record stays idle with its thread", async () => {
    const r = agyRig({ pending_prompt: "hi" });
    await r.holder.start();
    await until(ended(r), 8000);
    await r.holder.end("closed");
    expect(r.agy().some((e) => e.event === "end")).toBe(true);
    const rec = r.record();
    expect(rec.status).toBe("idle");
    expect(rec.thread_id).toBe("conv-new");
    expect(rec.holder).toBeNull();
    expect(r.exits).toEqual([0]);
  });

  test("agy exiting while idle ends the holder and keeps the record idle", async () => {
    const r = agyRig({ pending_prompt: "hi" });
    await r.holder.start();
    await until(ended(r), 8000);
    const pid = Number(r.record().server_pid);
    expect(pid).toBeGreaterThan(0);
    process.kill(pid);
    await until(() => r.exits.length > 0, 8000);
    const rec = r.record();
    expect(rec.status).toBe("idle");
    expect(rec.holder).toBeNull();
    expect(r.lines().at(-1)).toMatchObject({ kind: "system", code: "holder_end" });
  });

  test("the harness picks the adapter; a record without it is opencode", () => {
    const launch: Launch = { harness: "antigravity", serve_argv: ["agy"], cwd: "." };
    expect(adapterFor(launch, null)).toBeInstanceOf(Antigravity);
    expect(() => adapterFor({ serve_argv: ["opencode"], cwd: ".", major: 2 }, null)).toThrow("opencode needs its server");
  });
});
