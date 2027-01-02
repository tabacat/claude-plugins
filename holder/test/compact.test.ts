import { afterEach, describe, expect, test } from "bun:test";
import { Holder, short } from "../src/holder";
import type { Launch } from "../src/record";
import { type AdapterRig, kinds, rig, started, until } from "./helpers";

let current: AdapterRig | null = null;
afterEach(async () => {
  if (current) {
    await current.stop();
    current.cleanup();
    current = null;
  }
});

function make(launch: Partial<Launch> = {}, record: Parameters<typeof rig>[1] = {}): AdapterRig {
  current = rig(launch, record);
  return current;
}

const systems = (r: AdapterRig) => r.lines().filter((l) => l.kind === "system").map((l) => [l.code, l.text]);
const prompts = (r: AdapterRig) => r.adapter.sent.map((s) => s.text);

/** A compact() handler that waits until released. */
function gateCompact(r: AdapterRig, result: { after?: number; unsupported?: boolean } = {}): { release: () => void; fail: (e: Error) => void } {
  let release = () => {};
  let fail = (_e: Error) => {};
  const gate = new Promise<{ after?: number; unsupported?: boolean }>((resolve, reject) => {
    release = () => resolve(result);
    fail = reject;
  });
  r.adapter.compactHandler = () => gate;
  return { release: () => release(), fail: (e: Error) => fail(e) };
}

let step = 0;

/** Runs one turn whose last usage has this context size, to its end. */
async function turn(r: AdapterRig, context: number, text = "go"): Promise<void> {
  await r.holder.send(text, "queue");
  r.adapter.sink?.part({
    kind: "usage",
    id: `s${++step}`,
    input: context,
    output: 1,
    reasoning: 0,
    cache_read: 0,
    cache_write: 0,
    cost: 0,
    context,
  });
  r.adapter.endTurn("stop");
  await until(() => r.lines().some((l) => l.kind === "turn_end" && l.turn === r.holder.log.turn));
}

describe("the compaction threshold", () => {
  test("a turn that ends over the threshold is compacted once, without turn lines", async () => {
    const r = make({}, { window: 0, window_default: 150_000 });
    const route = gateCompact(r);
    await started(r);
    expect(r.record().compact).toBe(true);
    await turn(r, 160_000);
    await until(() => r.record().compacting === true);
    expect(r.record().status).toBe("running");
    route.release();
    await until(() => r.record().status === "idle");
    expect(r.adapter.compacts).toBe(1);
    expect(kinds(r.lines())).toEqual(["turn_start", "user", "usage", "turn_end", "system"]);
    expect(systems(r)).toEqual([["compacted", "Контекст сжат: 160K"]]);
    expect(r.record().compacting).toBe(false);
  });

  test("post-compaction size is reported when adapter returns after", async () => {
    const r = make({}, { window: 100_000 });
    r.adapter.compactHandler = async () => ({ after: 11_500 });
    await started(r);
    await turn(r, 120_000);
    await until(() => r.record().status === "idle");
    expect(systems(r)).toEqual([["compacted", "Контекст сжат: 120K → 11.5K"]]);
  });

  test("contextUsage snapshot is written after a turn", async () => {
    const r = make({}, { window: 200_000 });
    r.adapter.contextUsageHandler = async () => ({
      kind: "context",
      total: 42_000,
      window: 200_000,
      groups: { system: 2_000, user: 10_000, assistant: 30_000 },
    });
    await started(r);
    await turn(r, 42_000);
    await until(() => r.lines().some((l) => l.kind === "context"));
    expect(r.lines().find((l) => l.kind === "context")).toMatchObject({ total: 42_000, window: 200_000 });
  });

  test("under the threshold, or without one, nothing is compacted", async () => {
    const r = make({}, { window: 200_000, window_default: 100_000 });
    await started(r);
    await turn(r, 199_999);
    await r.store.update((x) => {
      x.window = 0;
      x.window_default = 0;
    });
    await turn(r, 900_000);
    await until(() => r.record().status === "idle");
    expect(r.adapter.compacts).toBe(0);
  });

  test("the window command sets the threshold of the session for the next turn end", async () => {
    const r = make({}, { window: 500_000, window_source: "project", window_default: 500_000 });
    gateCompact(r).release();
    await started(r);
    expect(await r.holder.command({ cmd: "window", tokens: 100_000 })).toEqual({ ok: true });
    expect(r.record()).toMatchObject({ window: 100_000, window_source: "session", window_default: 500_000 });
    for (const tokens of [0, -1, 1.5, "100000"]) {
      expect((await r.holder.command({ cmd: "window", tokens: tokens as number })).ok).toBe(false);
    }
    await turn(r, 100_000);
    await until(() => r.adapter.compacts === 1);
  });

  test("a close that needs an idle session is refused during a compaction", async () => {
    const r = make({}, { window: 100_000 });
    const route = gateCompact(r);
    await started(r);
    await turn(r, 120_000);
    await until(() => r.record().compacting === true);
    expect(await r.holder.command({ cmd: "close", if_idle: true })).toMatchObject({ ok: false, busy: true });
    expect(await r.holder.command({ cmd: "close", if_idle: true, allow_waiting: true })).toMatchObject({ ok: false, busy: true });
    route.release();
    await until(() => r.record().compacting === false);
    expect(systems(r).map(([code]) => code)).toEqual(["compacted"]);
  });

  test("messages during a compaction become one turn after it", async () => {
    const r = make({}, { window: 100_000 });
    const route = gateCompact(r);
    await started(r);
    await turn(r, 120_000);
    await until(() => r.record().compacting === true);
    await r.holder.send("second", "panel");
    await r.holder.send("third", "queue");
    expect(prompts(r)).toEqual(["go"]);
    route.release();
    await until(() => prompts(r).length === 2);
    expect(prompts(r)[1]).toBe("second\n\nthird");
    expect(r.lines().filter((l) => l.kind === "turn_start").map((l) => l.turn)).toEqual([1, 2]);
    expect(kinds(r.lines()).slice(-3)).toEqual(["system", "turn_start", "user"]);
    await until(() => r.record().status === "running" && r.record().compacting === false);
  });

  test("an interrupt cancels the compaction and the session stays usable", async () => {
    const r = make({}, { window: 100_000 });
    const route = gateCompact(r);
    await started(r);
    await turn(r, 120_000);
    await until(() => r.adapter.compacts === 1);
    await r.holder.interrupt();
    expect(r.adapter.interrupts).toBe(1);
    route.fail(new Error("сжатие прервано"));
    await until(() => r.record().status === "idle");
    expect(systems(r)).toEqual([["compact_failed", "Не удалось сжать контекст: сжатие прервано"]]);
    await r.holder.send("next", "panel");
    expect(prompts(r)).toEqual(["go", "next"]);
  });

  test("a failed compaction is logged and tried again only at the next turn end", async () => {
    const r = make({}, { window: 100_000 });
    r.adapter.compactHandler = async () => {
      throw new Error("HTTP 500 overloaded");
    };
    await started(r);
    for (const n of [1, 2]) {
      await turn(r, 120_000);
      await until(() => systems(r).length === n && r.record().status === "idle");
      expect(r.adapter.compacts).toBe(n);
    }
    expect(r.record().compact).toBe(true);
  });

  test("a missing route turns the support off, also for the next holders of the same version", async () => {
    const r = make({ version: "1.2.0" }, { window: 100_000 });
    r.adapter.compactHandler = async () => {
      throw new Error("POST /compact: HTTP 404 no route");
    };
    await started(r);
    await turn(r, 120_000);
    await until(() => r.record().compact === false && r.record().status === "idle");
    await turn(r, 130_000);
    await until(() => r.record().status === "idle");
    expect(r.adapter.compacts).toBe(1);
    expect(systems(r).map((s) => s[0])).toEqual(["compact_failed"]);
    expect((await r.holder.command({ cmd: "window", tokens: 50_000 })).ok).toBe(false);

    await r.holder.end("closed");
    r.holder = new Holder(r.store, r.holder.deps);
    await started(r);
    expect(r.record().compact).toBe(false);
    await turn(r, 140_000);
    await until(() => r.record().status === "idle");
    expect(r.adapter.compacts).toBe(1);

    await r.holder.end("closed");
    await r.store.update((x) => {
      x.launch = { ...(x.launch as Launch), version: "1.3.0" };
    });
    r.holder = new Holder(r.store, r.holder.deps);
    await started(r);
    expect(r.record()).toMatchObject({ compact: true, compact_missing: null });
    await turn(r, 150_000);
    await until(() => r.adapter.compacts === 2);
  });

  test("a message held when the holder ends goes to the next holder", async () => {
    const r = make({}, { window: 100_000 });
    gateCompact(r);
    await started(r);
    await turn(r, 120_000);
    await until(() => r.record().compacting === true);
    await r.holder.send("later", "panel");
    r.serverExit(1, "killed");
    await until(() => r.exits.length > 0);
    expect(r.record()).toMatchObject({ pending: [{ text: "later", source: "panel" }], compacting: false, status: "idle" });
    expect(kinds(r.lines()).filter((k) => k === "turn_end")).toHaveLength(1);
  });

  test("a held message that the agent does not take ends the holder and stays in the record", async () => {
    const r = make({}, { window: 100_000 });
    const route = gateCompact(r);
    await started(r);
    await turn(r, 120_000);
    await until(() => r.record().compacting === true);
    await r.holder.send("later", "panel");
    r.adapter.sendHandler = async () => {
      throw new Error("HTTP 500 overloaded");
    };
    route.release();
    await until(() => r.exits.length > 0);
    expect(r.exits).toEqual([1]);
    expect(r.killed.value).toBe(true);
    expect(r.record()).toMatchObject({ status: "failed", holder: null, pending: [{ text: "later", source: "panel" }] });
    expect(r.record().error).toContain("HTTP 500 overloaded");
    expect(kinds(r.lines()).slice(-2)).toEqual(["turn_end", "system"]);
  });

  test("sizes in the log are short", () => {
    expect([950, 18_400, 200_000, 1_000_000].map(short)).toEqual(["950", "18.4K", "200K", "1M"]);
  });
});
