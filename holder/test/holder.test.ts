import { describe, expect, test } from "bun:test";
import { appendFileSync, existsSync, mkdtempSync, readFileSync, rmSync, unlinkSync, writeFileSync } from "node:fs";
import net from "node:net";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { EventLog } from "../src/events";
import { adapterFor } from "../src/holder";
import { acquire } from "../src/lock";
import { type AdapterRig, rig, started, until } from "./helpers";

function client(path: string) {
  const socket = net.connect(path);
  let buffer = "";
  const waiting: ((v: Record<string, unknown>) => void)[] = [];
  socket.setEncoding("utf8");
  socket.on("data", (d: string) => {
    buffer += d;
    let nl = buffer.indexOf("\n");
    while (nl >= 0) {
      const line = buffer.slice(0, nl);
      buffer = buffer.slice(nl + 1);
      waiting.shift()?.(JSON.parse(line));
      nl = buffer.indexOf("\n");
    }
  });
  return {
    ask(cmd: Record<string, unknown>): Promise<Record<string, unknown>> {
      return new Promise((resolve) => {
        waiting.push(resolve);
        socket.write(`${JSON.stringify(cmd)}\n`);
      });
    },
    end: () => socket.end(),
  };
}

describe("event log", () => {
  test("seq and turn go on across holder restarts", () => {
    const dir = mkdtempSync(join(tmpdir(), "aiflow-log-"));
    try {
      const path = join(dir, "s.jsonl");
      const first = new EventLog(path);
      first.turn = 1;
      first.write({ kind: "user", text: "a", source: "queue" });
      first.write({ kind: "text", id: "m:t0", text: "b" });
      const second = new EventLog(path);
      expect(second.seq).toBe(2);
      expect(second.turn).toBe(1);
      second.write({ kind: "text", id: "m:t1", text: "c" });
      const seqs = readFileSync(path, "utf8").trim().split("\n").map((l) => JSON.parse(l).seq);
      expect(seqs).toEqual([1, 2, 3]);
    } finally {
      rmSync(dir, { recursive: true, force: true });
    }
  });

  test("a part with the same id is written again only when it changed", () => {
    const dir = mkdtempSync(join(tmpdir(), "aiflow-log-"));
    try {
      const log = new EventLog(join(dir, "s.jsonl"));
      expect(log.write({ kind: "text", id: "x", text: "a" })).toBe(true);
      expect(log.write({ kind: "text", id: "x", text: "a" })).toBe(false);
      expect(log.write({ kind: "text", id: "x", text: "ab" })).toBe(true);
      expect(new EventLog(join(dir, "s.jsonl")).write({ kind: "text", id: "x", text: "ab" })).toBe(false);
    } finally {
      rmSync(dir, { recursive: true, force: true });
    }
  });

  test("what it keeps of a part does not grow with the part", () => {
    const dir = mkdtempSync(join(tmpdir(), "aiflow-log-"));
    try {
      const log = new EventLog(join(dir, "s.jsonl"));
      const tool = (id: string, output: string) => ({ kind: "tool", id, name: "shell", title: "ls", input: {}, status: "done", output }) as const;
      log.write(tool("a", "x"));
      log.write(tool("b", "x".repeat(1 << 20)));
      const kept = [...(log as unknown as { seen: Map<string, string> }).seen.values()];
      expect(kept).toHaveLength(2);
      expect(kept[1].length).toBe(kept[0].length);
      expect(log.write(tool("b", "x".repeat(1 << 20)))).toBe(false);
      expect(log.write(tool("b", `${"x".repeat(1 << 20)}y`))).toBe(true);
    } finally {
      rmSync(dir, { recursive: true, force: true });
    }
  });

  test("a log read in parts gives the same parts, also when a part ends inside a character or a line", () => {
    const dir = mkdtempSync(join(tmpdir(), "aiflow-log-"));
    try {
      const path = join(dir, "s.jsonl");
      const first = new EventLog(path);
      first.turn = 3;
      const texts = ["привет, 世界 🙂", "two\nlines", "x".repeat(50)];
      texts.forEach((text, i) => first.write({ kind: "text", id: `t${i}`, text }));
      appendFileSync(path, '{"v":1,"seq":9'); // a torn last line
      for (const chunk of [1, 2, 3, 7, 64, 1 << 20]) {
        const again = new EventLog(path, chunk);
        expect({ chunk, seq: again.seq, turn: again.turn }).toEqual({ chunk, seq: 3, turn: 3 });
        expect(texts.map((text, i) => again.write({ kind: "text", id: `t${i}`, text }))).toEqual([false, false, false]);
      }
    } finally {
      rmSync(dir, { recursive: true, force: true });
    }
  });
});

describe("channel", () => {
  test("needs hello with the record's token, then takes commands", async () => {
    const r = rig();
    try {
      await started(r);
      const channel = r.record().holder!;
      const c = client(channel.channel);
      expect(await c.ask({ cmd: "send", text: "x" })).toEqual({ ok: false, error: "hello first" });
      expect((await c.ask({ cmd: "hello", protocol: 1, token: "wrong" })).ok).toBe(false);
      expect(await c.ask({ cmd: "hello", protocol: 1, token: channel.token })).toEqual({ ok: true, protocol: 1 });
      expect(await c.ask({ cmd: "send", text: "from the panel" })).toEqual({ ok: true });
      expect(r.adapter.sent[0]).toMatchObject({ text: "from the panel", busy: false });
      expect(await c.ask({ cmd: "status" })).toMatchObject({ ok: true, status: "running", turn: 1 });
      expect((await c.ask({ cmd: "answer", ask_id: "nope", reply: "once" })).ok).toBe(false);
      expect(await c.ask({ cmd: "close" })).toEqual({ ok: true });
      c.end();
      await until(() => r.exits.length > 0);
      expect(r.exits).toEqual([0]);
    } finally {
      r.cleanup();
    }
  });
});

describe("close", () => {
  const ends = (r: AdapterRig) => r.lines().filter((l) => l.code === "holder_end").map((l) => l.text);

  test("without conditions it ends the holder, also in a turn", async () => {
    const r = rig();
    await started(r);
    await r.holder.send("go", "queue");
    expect(await r.holder.command({ cmd: "close" })).toEqual({ ok: true });
    await until(() => r.exits.length > 0);
    expect(ends(r)).toEqual(["closed"]);
    r.cleanup();
  });

  test("between turns it ends with the text of why, and takes no more messages", async () => {
    const r = rig();
    await started(r);
    expect(await r.holder.command({ cmd: "close", if_idle: true, why: "the model was changed: acme/one" })).toEqual({ ok: true });
    const refused = await r.holder.command({ cmd: "send", text: "one more" });
    expect(refused.ok).toBe(false);
    await until(() => r.exits.length > 0);
    expect(r.exits).toEqual([0]);
    expect(ends(r)).toEqual(["the model was changed: acme/one"]);
    expect(r.adapter.sent).toHaveLength(0);
    r.cleanup();
  });

  test("in a turn or with an open question it is refused, and the turn goes on", async () => {
    const r = rig();
    await started(r);
    await r.holder.send("go", "queue");
    expect(await r.holder.command({ cmd: "close", if_idle: true })).toMatchObject({ ok: false, busy: true });
    r.adapter.sink?.asked({ id: "per_1", kind: "permission", text: "ls", options: ["once", "always", "reject"] });
    await until(() => r.record().status === "waiting");
    expect(await r.holder.command({ cmd: "close", if_idle: true })).toMatchObject({ ok: false, busy: true });
    await Bun.sleep(50);
    expect(r.exits).toEqual([]);
    expect(await r.holder.command({ cmd: "send", text: "and this" })).toEqual({ ok: true });
    await r.holder.end("test end");
    r.cleanup();
  });

  for (const kind of ["question", "permission"] as const) {
    test(`with allow_waiting it closes cleanly while waiting on a ${kind}`, async () => {
      const r = rig();
      await started(r);
      await r.holder.send("go", "queue");
      r.adapter.sink?.asked({ id: "ask_1", kind, text: "proceed?", options: ["yes", "no"] });
      await until(() => r.record().status === "waiting");
      expect(await r.holder.command({ cmd: "close", if_idle: true, allow_waiting: true, why: "the model was changed" })).toEqual({ ok: true });
      expect((await r.holder.command({ cmd: "send", text: "too late" })).ok).toBe(false);
      await until(() => r.exits.length > 0);
      expect(r.exits).toEqual([0]);
      expect(r.lines().some((l) => l.kind === "answer" && l.ask_id === "ask_1" && l.reply === "cancel")).toBe(true);
      expect(r.lines().some((l) => l.kind === "turn_end" && l.reason === "interrupted")).toBe(true);
      expect(ends(r)).toEqual(["the model was changed"]);
      expect(r.record().status).toBe("idle");
      expect(r.record().waiting_for).toBeNull();
      r.cleanup();
    });
  }

  test("with allow_waiting it closes when idle, and still refuses when running or when messages are queued", async () => {
    const idleRig = rig();
    await started(idleRig);
    expect(await idleRig.holder.command({ cmd: "close", if_idle: true, allow_waiting: true, why: "idle close" })).toEqual({ ok: true });
    await until(() => idleRig.exits.length > 0);
    expect(idleRig.exits).toEqual([0]);
    idleRig.cleanup();

    const r = rig();
    await started(r);
    await r.holder.send("go", "queue");
    expect(await r.holder.command({ cmd: "close", if_idle: true, allow_waiting: true })).toMatchObject({ ok: false, busy: true });

    r.adapter.sink?.asked({ id: "q_1", kind: "question", text: "Which?", options: ["A", "B"] });
    await until(() => r.record().status === "waiting");
    expect(await r.holder.command({ cmd: "send", text: "amendment", source: "queue", id: "m1", with_answer: true })).toMatchObject({ ok: true, held: true });
    expect(await r.holder.command({ cmd: "close", if_idle: true, allow_waiting: true })).toMatchObject({ ok: false, busy: true });
    await Bun.sleep(50);
    expect(r.exits).toEqual([]);
    await r.holder.end("test end");
    r.cleanup();
  });
});

describe("launch", () => {
  test("an unknown harness is a clear error", () => {
    expect(() =>
      adapterFor({ serve_argv: ["x"], cwd: ".", harness: "opencode" as never }, { url: "", password: null, pid: 0, exited: new Promise(() => {}), kill() {} }),
    ).toThrow("not supported");
  });

  test("a launch error fails the record", async () => {
    const r = rig();
    r.holder.deps.startServer = async () => {
      throw new Error("adapter not found");
    };
    await r.holder.start();
    expect(r.exits).toEqual([1]);
    expect(r.record().status).toBe("failed");
    expect(r.record().error).toBe("adapter not found");
    r.cleanup();
  });
});

describe("lock", () => {
  test("takes over a lock whose owner is dead and waits for a live one", async () => {
    const dir = mkdtempSync(join(tmpdir(), "aiflow-lock-"));
    try {
      const path = join(dir, "x.lock");
      writeFileSync(path, JSON.stringify({ pid: 999999, at: new Date().toISOString() }));
      expect(await acquire(path, 1)).toBe(true);
      expect(JSON.parse(readFileSync(path, "utf8")).pid).toBe(process.pid);
      expect(await acquire(path, 0.6)).toBe(false); // held by this live process
    } finally {
      rmSync(dir, { recursive: true, force: true });
    }
  });

  test("a change waits for a lock that is held for a few seconds", async () => {
    const r = rig();
    const lock = `${r.store.path}.lock`;
    let timer: ReturnType<typeof setTimeout> | undefined;
    try {
      expect(await acquire(lock, 1)).toBe(true);
      timer = setTimeout(() => {
        try {
          unlinkSync(lock);
        } catch {}
      }, 5500);
      await r.store.update((x) => {
        x.error = "mark";
      });
      expect(r.record().error).toBe("mark");
      expect(existsSync(lock)).toBe(false);
    } finally {
      if (timer) clearTimeout(timer);
      r.cleanup();
    }
  }, 15_000);

  test("a record that is not readable is an error, not a missing record", async () => {
    const r = rig();
    try {
      writeFileSync(r.store.path, "{ torn");
      expect(() => r.store.read()).toThrow();
      await expect(r.store.update(() => {})).rejects.toThrow();
      unlinkSync(r.store.path);
      expect(r.store.read()).toBeNull();
    } finally {
      r.cleanup();
    }
  });

  test.if(process.platform === "win32")("a program that has the record and the lock open for a moment does not lose a change", async () => {
    const r = rig();
    const lock = `${r.store.path}.lock`;
    let reader: ReturnType<typeof Bun.spawn> | undefined;
    try {
      writeFileSync(lock, JSON.stringify({ pid: 999999 })); // of a dead owner: it is removed first
      const esc = (p: string) => p.replace(/'/g, "''");
      const script = [
        `$a=[IO.File]::Open('${esc(r.store.path)}','Open','Read','ReadWrite')`,
        `$b=[IO.File]::Open('${esc(lock)}','Open','Read','ReadWrite')`,
        "[Console]::WriteLine('open')",
        "Start-Sleep -Milliseconds 700",
        "$b.Dispose()",
        "Start-Sleep -Milliseconds 500",
        "$a.Dispose()",
      ].join(";");
      reader = Bun.spawn(["powershell", "-NoProfile", "-Command", script], { stdout: "pipe" });
      const stdoutReader = (reader.stdout as ReadableStream<Uint8Array>).getReader();
      await stdoutReader.read();
      stdoutReader.releaseLock();
      await r.store.update((x) => {
        x.error = "mark";
      });
      expect(r.record().error).toBe("mark");
      expect(existsSync(lock)).toBe(false);
    } finally {
      if (reader) await reader.exited;
      r.cleanup();
    }
  }, 20_000);
});
