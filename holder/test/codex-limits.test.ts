import { describe, expect, test } from "bun:test";
import { mkdtempSync, readFileSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { codexLimits, limitWindows, readLimits } from "../src/codex";
import { alive } from "../src/lock";
import type { SessionRecord } from "../src/record";
import { RpcError } from "../src/stdio";
import { until } from "./fake";
import { type CodexRig, codexRig, fakeServer } from "./fakeCodex";

type Obj = Record<string, unknown>;

const Reset = 1_900_000_000;
const FiveHours = 300;
const Week = 10_080;

const window = (usedPercent: number, windowDurationMins: number | null, resetsAt: number | null = Reset) => ({ usedPercent, windowDurationMins, resetsAt });
const snapshot = (primary: unknown, secondary: unknown = null, limitId: string | null = "codex") => ({ limitId, primary, secondary, planType: null });

/** A fake app-server signed in with ChatGPT whose limits request gives `limits`. */
function signedIn(limits: () => unknown) {
  const { fake, server } = fakeServer();
  fake.on("account/read", () => ({ account: { type: "chatgpt", planType: "plus", email: "user@example.com" } }));
  fake.on("account/rateLimits/read", limits);
  return { fake, rpc: server.rpc as NonNullable<typeof server.rpc> };
}

describe("the windows of codex", () => {
  test("are recognised by their length, wherever codex puts them", () => {
    expect(limitWindows(snapshot(window(40, Week), window(10, FiveHours)))).toEqual({
      week: { percent: 40, resets_at: Reset },
      five_hour: { percent: 10, resets_at: Reset },
    });
    expect(limitWindows(snapshot(window(40, Week)))).toEqual({ week: { percent: 40, resets_at: Reset } });
    expect(Object.keys(limitWindows(snapshot(window(1, FiveHours * 1.05), window(1, Week * 0.95))))).toEqual(["five_hour", "week"]);
  });

  test("of another or no length are left out", () => {
    expect(limitWindows(snapshot(window(40, 1440), window(10, null)))).toEqual({});
    expect(limitWindows(snapshot(window(40, FiveHours * 1.06), window(10, Week * 0.94)))).toEqual({});
  });

  test("with use need a reset time", () => {
    expect(limitWindows(snapshot(window(40, Week, null), window(0, FiveHours, null)))).toEqual({ five_hour: { percent: 0, resets_at: 0 } });
  });

  test.each([[{ usedPercent: "40", windowDurationMins: Week, resetsAt: Reset }], [{ windowDurationMins: Week, resetsAt: Reset }], [window(4, Week, "soon" as never)], ["full"]])(
    "of an unknown form are an error, not a use of 0: %j",
    (value) => {
      expect(() => limitWindows(snapshot(value))).toThrow("unknown form");
    },
  );
});

describe("the read of the limits", () => {
  test("asks for the account and its limits, and starts no thread", async () => {
    const { fake, rpc } = signedIn(() => ({ rateLimits: snapshot(window(12.5, FiveHours), window(40, Week)), rateLimitsByLimitId: null }));
    expect(await readLimits(rpc, 1000)).toEqual({
      state: "ok",
      plan: "plus",
      windows: { five_hour: { percent: 12.5, resets_at: Reset }, week: { percent: 40, resets_at: Reset } },
    });
    expect(fake.seen.map((s) => s.method)).toEqual(["initialize", "initialized", "account/read", "account/rateLimits/read"]);
  });

  test("takes the limit of the subscription among those of single models", async () => {
    const { rpc } = signedIn(() => ({
      rateLimits: snapshot(window(99, Week), null, "one_model"),
      rateLimitsByLimitId: { one_model: snapshot(window(99, Week), null, "one_model"), codex: snapshot(window(7, Week)) },
    }));
    expect((await readLimits(rpc, 1000)).windows).toEqual({ week: { percent: 7, resets_at: Reset } });
  });

  test.each([
    ["only the limit of a model", { rateLimits: snapshot(window(99, Week), null, "one_model") }],
    ["no limits", {}],
    ["another form", { rateLimits: { windows: [] } }],
  ])("an answer with %s is an error", async (_, answer) => {
    await expect(readLimits(signedIn(() => answer).rpc, 1000)).rejects.toThrow("no usage limits of the subscription");
  });

  test.each([
    ["no_login", null],
    ["no_limits", { type: "apiKey" }],
    ["no_limits", { type: "amazonBedrock" }],
  ])("%s without a request for the limits", async (state, account) => {
    const { fake, rpc } = signedIn(() => ({}));
    fake.on("account/read", () => ({ account }));
    expect(await readLimits(rpc, 1000)).toEqual({ state: state as "no_login", plan: null, windows: {} });
    expect(fake.calls("account/rateLimits/read")).toHaveLength(0);
  });

  test("an account of an unknown form is an error that does not show the answer", async () => {
    const { fake, rpc } = signedIn(() => ({}));
    fake.on("account/read", () => ({ account: { email: "user@example.com" } }));
    const error = await readLimits(rpc, 1000).catch((e: Error) => e.message);
    expect(error).toBe("account/read: an unknown answer");
  });

  test("tells a provider without usage from other refusals", async () => {
    const refusal = (data: unknown) =>
      signedIn(() => {
        throw new RpcError("no usage for this provider", null, data);
      }).rpc;
    expect(await readLimits(refusal({ reason: "usageUnavailable" }), 1000)).toEqual({ state: "unavailable", plan: "plus", windows: {} });
    await expect(readLimits(refusal({ reason: "other" }), 1000)).rejects.toThrow("account/rateLimits/read: no usage for this provider");
    await expect(readLimits(refusal(undefined), 1000)).rejects.toThrow("no usage for this provider");
  });

  test("has one time limit for all requests", async () => {
    const { fake, rpc } = signedIn(() => new Promise(() => {}));
    const slow = (answer: Obj) => () => Bun.sleep(150).then(() => answer);
    fake.on("initialize", slow({}));
    fake.on("account/read", slow({ account: { type: "chatgpt" } }));
    const start = Date.now();
    await expect(readLimits(rpc, 400)).rejects.toThrow("account/rateLimits/read: no answer");
    expect(Date.now() - start).toBeLessThan(900);
  });
});

/** A codex app-server as a program: writes its pid into the file of its argument, then behaves as `mode` says. */
const Agent = `
  const [file, mode] = process.argv.slice(2);
  require("node:fs").writeFileSync(file, String(process.pid));
  if (mode === "exit") {
    console.error("the state folder\\ncannot be opened");
    process.exit(3);
  }
  let buf = "";
  process.stdin.on("data", (d) => {
    buf += d;
    for (let nl = buf.indexOf("\\n"); nl >= 0; nl = buf.indexOf("\\n")) {
      const m = JSON.parse(buf.slice(0, nl));
      buf = buf.slice(nl + 1);
      if (!m.id || mode === "silent") continue;
      const answer = {
        "initialize": { result: {} },
        "account/read": { result: { account: { type: "chatgpt", planType: "pro" } } },
        "account/rateLimits/read": { result: { rateLimits: { limitId: "codex", primary: { usedPercent: 5, windowDurationMins: 10080, resetsAt: 1900000000 } } } },
      }[m.method] ?? { error: { code: -32600, message: "unknown method" } };
      if (mode === "old" && m.method === "account/rateLimits/read") {
        process.stdout.write(JSON.stringify({ id: m.id, error: { code: -32600, message: "unknown variant" } }) + "\\n");
      } else {
        process.stdout.write(JSON.stringify({ id: m.id, ...answer }) + "\\n");
      }
    }
  });
  setInterval(() => {}, 1000);
`;

function agent(mode: string) {
  const home = mkdtempSync(join(tmpdir(), "aiflow-holder-limits-"));
  const script = join(home, "agent.js");
  const pidFile = join(home, "pid");
  writeFileSync(script, Agent);
  return { home, argv: [process.execPath, script, pidFile, mode], pid: () => Number(readFileSync(pidFile, "utf8")) };
}

describe("the command codex-limits", () => {
  const main = join(import.meta.dir, "..", "src", "main.ts");

  async function run(args: string[]) {
    const child = Bun.spawn([process.execPath, main, "codex-limits", ...args], { stdin: "ignore", stdout: "pipe", stderr: "pipe" });
    const [out, err, code] = await Promise.all([new Response(child.stdout).text(), new Response(child.stderr).text(), child.exited]);
    return { out, err, code };
  }

  test("prints one JSON object and leaves no server behind", async () => {
    const a = agent("ok");
    const { out, code } = await run(["--cwd", a.home, "--", ...a.argv]);
    expect(code).toBe(0);
    expect(JSON.parse(out)).toEqual({ state: "ok", plan: "pro", windows: { week: { percent: 5, resets_at: Reset } } });
    expect(alive(a.pid())).toBe(false);
  }, 30_000);

  test.each([
    ["old", "account/rateLimits/read: unknown variant"],
    ["exit", "the server exited (code 3): the state folder cannot be opened"],
  ])("a server that answers nothing useful (%s) is an error in one line", async (mode, cause) => {
    const a = agent(mode);
    const { out, err, code } = await run(["--cwd", a.home, "--", ...a.argv]);
    expect({ out, err: err.trimEnd(), code }).toEqual({ out: "", err: cause, code: 1 });
    expect(alive(a.pid())).toBe(false);
  }, 30_000);

  test("stops a server that does not answer", async () => {
    const a = agent("silent");
    await expect(codexLimits(a.argv, a.home, 1500)).rejects.toThrow("initialize: no answer");
    await until(() => !alive(a.pid()));
  }, 30_000);

  test("needs a folder and a program", async () => {
    expect((await run(["--cwd", "."])).code).toBe(2);
    expect((await run(["--", "codex"])).code).toBe(2);
  }, 30_000);
});

describe("the limits that a session sees", () => {
  type Seen = Record<string, { percent: number; resets_at: number; at: string }>;
  const seen = (r: CodexRig) => r.record().adapter_state?.rate_limits as Seen | undefined;
  const update = (r: CodexRig, rateLimits: Obj) => r.fake.notify("account/rateLimits/updated", { rateLimits });

  async function session(record: Partial<SessionRecord> = {}) {
    const r = codexRig({}, record);
    await r.holder.start();
    return r;
  }

  test("a sparse update keeps the other window with its time", async () => {
    const r = await session();
    update(r, snapshot(window(10, FiveHours), window(40, Week)));
    await until(() => seen(r) !== undefined);
    const first = seen(r) as Seen;
    expect(first).toMatchObject({ five_hour: { percent: 10, resets_at: Reset }, week: { percent: 40 } });
    await Bun.sleep(5);
    update(r, { limitId: null, primary: window(11, FiveHours), secondary: null });
    await until(() => seen(r)?.five_hour.percent === 11);
    const second = seen(r) as Seen;
    expect(second.week).toEqual(first.week);
    expect(second.five_hour.at > first.five_hour.at).toBe(true);
    await r.holder.end("test");
  });

  test("they stay after a restart of the holder", async () => {
    const week = { percent: 40, resets_at: Reset, at: "2026-01-01T00:00:00.000Z" };
    const r = await session({ adapter_state: { rate_limits: { week, five_hour: { percent: 1, resets_at: Reset } } } });
    update(r, snapshot(window(11, FiveHours)));
    await until(() => seen(r)?.five_hour.percent === 11);
    expect(seen(r)?.week).toEqual(week);
    await r.holder.end("test");
  });

  test("the limits of a model, an unknown form and equal values write nothing", async () => {
    const r = await session();
    const writes: Obj[] = [];
    const state = r.holder.state.bind(r.holder);
    r.holder.state = (patch) => {
      writes.push(patch);
      state(patch);
    };
    update(r, snapshot(window(40, Week)));
    update(r, snapshot(window(99, Week), null, "one_model"));
    update(r, snapshot({ usedPercent: "99", windowDurationMins: Week }));
    update(r, snapshot(window(40, Week)));
    expect(writes).toHaveLength(1);
    await r.holder.end("test");
  });
});
