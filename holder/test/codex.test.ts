import { describe, expect, test } from "bun:test";
import { mkdtempSync, readFileSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { itemEvent } from "../src/codex";
import { adapterFor, Holder, runOnce } from "../src/holder";
import type { Harness } from "../src/record";
import { startStdio } from "../src/stdio";
import { kinds, until } from "./fake";
import { CodexLaunch, codexRig, fakeServer } from "./fakeCodex";

const usage = (last: Record<string, number>, total: Record<string, number>) => ({
  threadId: "thr_1",
  turnId: "turn_1",
  tokenUsage: { last, total, modelContextWindow: 272000 },
});

const tokens = (input: number, cached: number, output: number, reasoning: number) => ({
  inputTokens: input,
  cachedInputTokens: cached,
  cacheWriteInputTokens: 0,
  outputTokens: output,
  reasoningOutputTokens: reasoning,
  totalTokens: input + output,
});

describe("codex session", () => {
  test("opens a new thread with the launch settings and runs the pending prompt", async () => {
    const r = codexRig({}, { pending_prompt: "do the task", pending_source: "queue" });
    await r.holder.start();
    const init = r.fake.calls("initialize")[0];
    expect(init.clientInfo).toMatchObject({ name: "aiflow-holder" });
    expect(init.capabilities).toMatchObject({ experimentalApi: true });
    expect(r.fake.seen.map((s) => s.method).slice(0, 3)).toEqual(["initialize", "initialized", "thread/start"]);
    expect(r.fake.calls("thread/start")[0]).toEqual({ cwd: ".", model: "gpt-5.5", sandbox: "workspace-write", approvalPolicy: "on-request" });
    await until(() => r.fake.calls("turn/start").length === 1);
    expect(r.fake.calls("turn/start")[0]).toMatchObject({ threadId: "thr_1", effort: "high", input: [{ type: "text", text: "do the task" }] });
    expect(r.record().thread_id).toBe("thr_1");
    expect(r.record().status).toBe("running");
    await r.holder.end("test");
  });

  test("resumes the thread of the record without its history", async () => {
    const r = codexRig({}, { thread_id: "thr_old" });
    await r.holder.start();
    expect(r.fake.calls("thread/resume")[0]).toMatchObject({ threadId: "thr_old", excludeTurns: true, sandbox: "workspace-write" });
    expect(r.fake.calls("thread/start")).toHaveLength(0);
    expect(r.record().status).toBe("idle");
    await r.holder.end("test");
  });

  test("a thread that does not resume fails the session with the reason", async () => {
    const r = codexRig({}, { thread_id: "thr_gone" });
    r.fake.on("thread/resume", () => {
      throw new Error("no rollout found for thread id thr_gone");
    });
    await r.holder.start();
    expect(r.exits).toEqual([1]);
    expect(r.record().status).toBe("failed");
    expect(r.record().error).toContain("could not resume the thread thr_gone");
    expect(r.record().error).toContain("no rollout found");
  });

  test("a failed handshake names the codex version", async () => {
    const r = codexRig();
    r.fake.on("initialize", () => {
      throw new Error("unknown capability");
    });
    await r.holder.start();
    expect(r.record().error).toBe("codex-cli 0.179.0: app-server failed: initialize: unknown capability");
  });

  test("an unknown harness is a clear launch error", () => {
    const { server } = fakeServer();
    expect(() => adapterFor({ ...CodexLaunch, harness: "gemini" as Harness }, server)).toThrow('the harness "gemini" is not supported');
  });

  test("complete items become parts; the user's own message and deltas are not logged", async () => {
    const r = codexRig({}, { pending_prompt: "go" });
    await r.holder.start();
    await until(() => r.fake.calls("turn/start").length === 1);
    const at = { threadId: "thr_1", turnId: "turn_1" };
    r.fake.notify("turn/started", { threadId: "thr_1", turn: { id: "turn_1", status: "inProgress", items: [] } });
    r.fake.notify("item/completed", { ...at, item: { type: "userMessage", id: "u1", content: [{ type: "text", text: "go" }] } });
    r.fake.notify("item/started", { ...at, item: { type: "commandExecution", id: "c1", command: "git status", cwd: "/w", status: "inProgress", commandActions: [] } });
    r.fake.notify("item/completed", {
      ...at,
      item: { type: "commandExecution", id: "c1", command: "git status", cwd: "/w", status: "completed", exitCode: 0, aggregatedOutput: "clean", commandActions: [] },
    });
    r.fake.notify("item/completed", {
      ...at,
      item: { type: "fileChange", id: "f1", status: "completed", changes: [{ path: "src/a.ts", kind: { type: "update" }, diff: "@@\n-old\n+new\n+more\n" }] },
    });
    r.fake.notify("item/completed", { ...at, item: { type: "reasoning", id: "r1", summary: ["thinking about it"], content: [] } });
    r.fake.notify("item/completed", {
      ...at,
      item: { type: "mcpToolCall", id: "m1", server: "aiflow", tool: "aiflow_tasks", arguments: { query: "x" }, status: "failed", error: { message: "denied" } },
    });
    r.fake.notify("item/agentMessage/delta", { ...at, itemId: "a1", delta: "Do" });
    r.fake.notify("item/completed", { ...at, item: { type: "agentMessage", id: "a1", text: "Done." } });
    r.fake.notify("turn/completed", { threadId: "thr_1", turn: { id: "turn_1", status: "completed", items: [] } });
    await until(() => r.record().status === "idle");
    const lines = r.lines();
    expect(kinds(lines)).toEqual(["turn_start", "user", "tool", "tool", "tool", "reasoning", "tool", "text", "turn_end"]);
    const tools = lines.filter((l) => l.kind === "tool");
    expect(tools[0]).toMatchObject({ id: "c1", name: "shell", status: "running", input: { command: "git status" } });
    expect(tools[1]).toMatchObject({ id: "c1", name: "shell", status: "done", output: "clean", title: "git status" });
    expect(tools[2]).toMatchObject({ id: "f1", name: "apply_patch", input: { path: "src/a.ts" }, diff: [{ path: "src/a.ts", added: 2, removed: 1 }] });
    expect(tools[3]).toMatchObject({ id: "m1", name: "aiflow.aiflow_tasks", status: "error", output: "denied" });
    expect(lines.find((l) => l.kind === "text")).toMatchObject({ id: "a1", text: "Done." });
    expect(lines.at(-1)).toMatchObject({ kind: "turn_end", reason: "stop" });
    await r.holder.end("test");
  });

  test("usage is the turn's share of the thread total: input with cached, output without reasoning", async () => {
    const r = codexRig({}, { pending_prompt: "go", thread_id: "thr_1" });
    await r.holder.start();
    await until(() => r.fake.calls("turn/start").length === 1);
    r.fake.notify("turn/started", { threadId: "thr_1", turn: { id: "turn_1", status: "inProgress", items: [] } });
    // a resumed thread: the first update of the turn has 5000 input tokens of earlier turns in its total
    r.fake.notify("thread/tokenUsage/updated", usage(tokens(1000, 400, 300, 100), tokens(6000, 2400, 900, 300)));
    r.fake.notify("thread/tokenUsage/updated", usage(tokens(1500, 1000, 200, 50), tokens(7500, 3400, 1100, 350)));
    r.fake.notify("turn/completed", { threadId: "thr_1", turn: { id: "turn_1", status: "completed", items: [] } });
    await until(() => r.record().status === "idle");
    const rows = r.lines().filter((l) => l.kind === "usage");
    expect(rows).toHaveLength(2);
    expect(rows.every((u) => u.id === "turn_1:usage")).toBe(true);
    expect(rows[1]).toMatchObject({ input: 2500, cache_read: 1400, output: 350, reasoning: 150, cache_write: 0, cost: 0, context: 1500 });

    // the next turn starts from the last total
    await r.holder.send("next", "panel");
    await until(() => r.fake.calls("turn/start").length === 2);
    r.fake.notify("thread/tokenUsage/updated", { ...usage(tokens(800, 700, 100, 0), tokens(8300, 4100, 1200, 350)), turnId: "turn_2" });
    await until(() => r.lines().filter((l) => l.kind === "usage").length === 3);
    expect(r.lines().filter((l) => l.kind === "usage")[2]).toMatchObject({ id: "turn_2:usage", input: 800, cache_read: 700, output: 100, reasoning: 0 });
    await r.holder.end("test");
  });

  test("a failed turn keeps codex's error; an interrupted turn ends as interrupted", async () => {
    const r = codexRig({}, { pending_prompt: "go" });
    await r.holder.start();
    await until(() => r.fake.calls("turn/start").length === 1);
    r.fake.notify("turn/completed", { threadId: "thr_1", turn: { id: "turn_1", status: "failed", error: { message: "usage limit reached" }, items: [] } });
    await until(() => r.record().status === "failed");
    expect(r.record().error).toBe("usage limit reached");
    await r.holder.send("again", "panel");
    await until(() => r.fake.calls("turn/start").length === 2);
    r.fake.notify("turn/completed", { threadId: "thr_1", turn: { id: "turn_2", status: "interrupted", items: [] } });
    await until(() => r.record().status === "idle");
    expect(r.lines().at(-1)).toMatchObject({ kind: "turn_end", reason: "interrupted" });
    await r.holder.end("test");
  });

  test("a message during a turn steers it; when the turn has just ended it starts the next one", async () => {
    const r = codexRig({}, { pending_prompt: "go" });
    await r.holder.start();
    await until(() => r.fake.calls("turn/start").length === 1);
    await r.holder.send("also check the tests", "queue");
    expect(r.fake.calls("turn/steer")[0]).toMatchObject({ threadId: "thr_1", expectedTurnId: "turn_1", input: [{ type: "text", text: "also check the tests" }] });
    r.fake.on("turn/steer", () => {
      throw new Error("no active turn");
    });
    await r.holder.send("one more", "queue");
    expect(r.fake.calls("turn/start")).toHaveLength(2);
    expect(r.fake.calls("turn/start")[1]).toMatchObject({ input: [{ type: "text", text: "one more" }] });
    await r.holder.end("test");
  });

  test("approvals: once, always and reject become codex's decisions", async () => {
    const r = codexRig({}, { pending_prompt: "go" });
    await r.holder.start();
    await until(() => r.fake.calls("turn/start").length === 1);
    const ids: number[] = [];
    const cases: [string, Record<string, unknown>, string, unknown][] = [
      ["item/commandExecution/requestApproval", { command: "rm -rf build", reason: "cleanup" }, "once", { decision: "accept" }],
      ["item/fileChange/requestApproval", { grantRoot: "/other" }, "always", { decision: "acceptForSession" }],
      ["item/commandExecution/requestApproval", { command: "curl x" }, "reject", { decision: "decline" }],
      ["item/permissions/requestApproval", { permissions: { network: { enabled: true } }, cwd: "/w" }, "always", { permissions: { network: { enabled: true } }, scope: "session" }],
    ];
    for (const [method, params, reply, expected] of cases) {
      const id = r.fake.request(method, { threadId: "thr_1", turnId: "turn_1", itemId: "i", ...params });
      ids.push(id);
      await until(() => r.record().status === "waiting");
      expect(r.record().waiting_for).toMatchObject({ id: `ask-1-${ids.length}`, kind: "permission", options: ["once", "always", "reject"] });
      expect(await r.holder.answer(`ask-1-${ids.length}`, reply)).toEqual({ ok: true });
      await until(() => r.fake.answers.has(id));
      expect(r.fake.answers.get(id)).toEqual(expected);
    }
    expect(r.lines().find((l) => l.kind === "ask")).toMatchObject({ ask_kind: "permission", text: "run: rm -rf build (cleanup)" });
    await r.holder.end("test");
  });

  test("a question of request_user_input gets the chosen labels or a custom text", async () => {
    const r = codexRig({}, { pending_prompt: "go" });
    await r.holder.start();
    await until(() => r.fake.calls("turn/start").length === 1);
    const questions = [{ id: "q1", header: "Scope", question: "Which part?", options: [{ label: "api", description: "the server" }, { label: "ui", description: "" }] }];
    const first = r.fake.request("item/tool/requestUserInput", { threadId: "thr_1", turnId: "turn_1", itemId: "i", questions });
    await until(() => r.record().status === "waiting");
    expect(r.lines().find((l) => l.kind === "ask")).toMatchObject({
      ask_kind: "question",
      text: "Which part?",
      options: ["api", "ui"],
      questions: [{ descriptions: ["the server", ""] }],
    });
    await r.holder.answer(r.record().waiting_for?.id ?? "", ["ui"]);
    await until(() => r.fake.answers.has(first));
    expect(r.fake.answers.get(first)).toEqual({ answers: { q1: { answers: ["ui"] } } });

    const second = r.fake.request("item/tool/requestUserInput", { threadId: "thr_1", turnId: "turn_1", itemId: "j", questions });
    await until(() => r.record().status === "waiting");
    await r.holder.send("both, api first", "panel");
    await until(() => r.fake.answers.has(second));
    expect(r.fake.answers.get(second)).toEqual({ answers: { q1: { answers: ["both, api first"] } } });
    await r.holder.end("test");
  });

  test("an MCP elicitation is declined and logged; an ask resolved elsewhere is closed", async () => {
    const r = codexRig({}, { pending_prompt: "go" });
    await r.holder.start();
    await until(() => r.fake.calls("turn/start").length === 1);
    const e = r.fake.request("mcpServer/elicitation/request", { threadId: "thr_1", serverName: "docs", message: "login?" });
    await until(() => r.fake.answers.has(e));
    expect(r.fake.answers.get(e)).toEqual({ action: "decline" });
    expect(r.lines().find((l) => l.kind === "system")).toMatchObject({ code: "elicitation_declined" });

    const id = r.fake.request("item/commandExecution/requestApproval", { threadId: "thr_1", turnId: "turn_1", itemId: "i", command: "ls" });
    await until(() => r.record().status === "waiting");
    const askId = r.record().waiting_for?.id;
    r.fake.notify("serverRequest/resolved", { threadId: "thr_1", requestId: id });
    await until(() => r.record().status === "running");
    expect(r.lines().at(-1)).toMatchObject({ kind: "answer", ask_id: askId, reply: "resolved" });
    await r.holder.end("test");
  });

  test("an ask of a restarted server is a new ask, although codex counts its requests from the start again", async () => {
    const r = codexRig({}, { pending_prompt: "go" });
    const params = { threadId: "thr_1", turnId: "turn_1", itemId: "i", command: "ls" };
    await r.holder.start();
    const first = r.fake.request("item/commandExecution/requestApproval", params);
    await until(() => r.record().status === "waiting");
    await r.holder.answer(r.record().waiting_for?.id ?? "", "once");
    await r.holder.end("test");

    const next = fakeServer();
    const holder = new Holder(r.store, { ...r.holder.deps, startServer: async () => next.server });
    await holder.start();
    // before the first turn of the new holder: the turn in the log is still the old one
    expect(next.fake.request("item/commandExecution/requestApproval", params)).toBe(first);
    await until(() => r.record().status === "waiting");
    const asks = r.lines().filter((l) => l.kind === "ask");
    expect(asks).toHaveLength(2);
    expect(asks[1].id).not.toBe(asks[0].id);
    expect(r.record().waiting_for?.id).toBe(asks[1].id as string);
    expect(await holder.answer(asks[1].id as string, "once")).toEqual({ ok: true });
    expect(next.fake.answers.get(first)).toEqual({ decision: "accept" });
    await holder.end("test");
  });

  test("an interrupt cancels the waiting approval and interrupts the turn", async () => {
    const r = codexRig({}, { pending_prompt: "go" });
    await r.holder.start();
    await until(() => r.fake.calls("turn/start").length === 1);
    const id = r.fake.request("item/fileChange/requestApproval", { threadId: "thr_1", turnId: "turn_1", itemId: "i" });
    await until(() => r.record().status === "waiting");
    await r.holder.interrupt();
    expect(r.fake.answers.get(id)).toEqual({ decision: "cancel" });
    expect(r.fake.calls("turn/interrupt")[0]).toEqual({ threadId: "thr_1", turnId: "turn_1" });
    r.fake.notify("turn/completed", { threadId: "thr_1", turn: { id: "turn_1", status: "interrupted", items: [] } });
    await until(() => r.record().status === "idle");
    await r.holder.end("test");
  });

  test("a server that exits during a turn fails it with its output", async () => {
    const r = codexRig({}, { pending_prompt: "go" });
    await r.holder.start();
    await until(() => r.fake.calls("turn/start").length === 1);
    r.serverExit(3, "panic: out of memory");
    await until(() => r.exits.length > 0);
    const end = r.lines().find((l) => l.kind === "turn_end");
    expect(end).toMatchObject({ reason: "error" });
    expect(String(end?.error)).toContain("the codex server (codex-cli 0.179.0) exited (code 3) during the turn: panic: out of memory");
    expect(r.record().status).toBe("failed");
    expect(r.record().error).toContain("codex-cli 0.179.0");
  });

  test("a server that dies before it answers thread/start or turn/start fails with the codex version", async () => {
    const opening = codexRig();
    opening.fake.on("thread/start", () => {
      throw new Error("the server exited (code 3)");
    });
    await opening.holder.start();
    expect(opening.record()).toMatchObject({ status: "failed", error: "codex-cli 0.179.0: thread/start: the server exited (code 3)" });

    const sending = codexRig();
    await sending.holder.start();
    sending.fake.on("turn/start", () => {
      throw new Error("the server exited (code 3)");
    });
    await expect(sending.holder.send("go", "panel")).rejects.toThrow("codex-cli 0.179.0");
    await until(() => sending.record().status === "failed");
    expect(sending.record().error).toContain("codex-cli 0.179.0: turn/start: the server exited (code 3)");
    await sending.holder.end("test");
  });
});

describe("thread items", () => {
  test("a plan is a text when it is complete", () => {
    const item = { type: "plan", id: "p1", text: "1. read\n2. write" };
    expect(itemEvent(item, true)).toBeNull();
    expect(itemEvent(item, false)).toEqual({ kind: "text", id: "p1", text: "1. read\n2. write" });
    expect(itemEvent({ ...item, text: "" }, false)).toBeNull();
  });

  test("a web search is a tool with its query", () => {
    const item = { type: "webSearch", id: "w1", query: "bun spawn stdin" };
    expect(itemEvent(item, true)).toMatchObject({ kind: "tool", id: "w1", name: "web_search", status: "running", input: { query: "bun spawn stdin" } });
    expect(itemEvent(item, false)).toMatchObject({ kind: "tool", id: "w1", name: "web_search", status: "done" });
  });

  test("a dynamic tool call keeps its arguments, its text output and its failure", () => {
    const item = {
      type: "dynamicToolCall",
      id: "d1",
      tool: "lookup",
      arguments: { key: "a" },
      status: "completed",
      success: true,
      contentItems: [
        { type: "inputText", text: "found " },
        { type: "inputImage", imageUrl: "data:" },
        { type: "inputText", text: "it" },
      ],
    };
    expect(itemEvent({ ...item, status: "inProgress", success: null, contentItems: null }, true)).toMatchObject({ kind: "tool", id: "d1", status: "running", output: "" });
    expect(itemEvent(item, false)).toMatchObject({ kind: "tool", id: "d1", name: "lookup", input: { key: "a" }, status: "done", output: "found it" });
    expect(itemEvent({ ...item, success: false }, false)).toMatchObject({ status: "error" });
  });

  test("a compaction is one system event; an unknown item is not logged", () => {
    const item = { type: "contextCompaction", id: "k1" };
    expect(itemEvent(item, true)).toBeNull();
    expect(itemEvent(item, false)).toMatchObject({ kind: "system", id: "k1", code: "context_compaction" });
    expect(itemEvent({ type: "somethingNew", id: "x1" }, false)).toBeNull();
  });
});

describe("the once command", () => {
  // a process that speaks as codex app-server: the turn fails when the prompt has the word "fail"
  const server = `
    let buf = "";
    const out = (m) => process.stdout.write(JSON.stringify(m) + "\\n");
    process.stdin.on("data", (d) => {
      buf += d;
      for (let nl = buf.indexOf("\\n"); nl >= 0; nl = buf.indexOf("\\n")) {
        const m = JSON.parse(buf.slice(0, nl));
        buf = buf.slice(nl + 1);
        if (m.method === "initialize") out({ id: m.id, result: {} });
        if (m.method === "thread/start") out({ id: m.id, result: { thread: { id: "thr_1" } } });
        if (m.method === "turn/start") {
          const prompt = m.params.input[0].text;
          const failed = prompt.includes("fail");
          out({ id: m.id, result: { turn: { id: "turn_1" } } });
          if (!failed) out({ method: "item/completed", params: { threadId: "thr_1", item: { type: "agentMessage", id: "a1", text: "answer to: " + prompt } } });
          const turn = failed ? { id: "turn_1", status: "failed", error: { message: "model not found" } } : { id: "turn_1", status: "completed" };
          out({ method: "turn/completed", params: { threadId: "thr_1", turn } });
        }
      }
    });
    process.stdin.on("end", () => process.exit(0));
  `;

  async function run(prompt: string, withFiles = true) {
    const dir = mkdtempSync(join(tmpdir(), "aiflow-once-cli-"));
    const script = join(dir, "server.js");
    const launch = join(dir, "launch.json");
    const log = join(dir, "events.jsonl");
    writeFileSync(script, server);
    writeFileSync(launch, JSON.stringify({ ...CodexLaunch, serve_argv: [process.execPath, script], cwd: dir, env: {} }));
    const main = join(import.meta.dir, "..", "src", "main.ts");
    const child = Bun.spawn([process.execPath, main, "once", ...(withFiles ? ["--launch", launch, "--log", log] : [])], {
      stdin: new Blob([prompt]),
      stdout: "pipe",
      stderr: "pipe",
    });
    const [stdout, stderr, code] = await Promise.all([new Response(child.stdout).text(), new Response(child.stderr).text(), child.exited]);
    return { stdout, stderr, code, log };
  }

  test("prints the last text and exits with 0", async () => {
    const r = await run("review this");
    expect({ code: r.code, stdout: r.stdout }).toEqual({ code: 0, stdout: "answer to: review this\n" });
    expect(readFileSync(r.log, "utf8")).toContain('"turn_end"');
  }, 20_000);

  test("a failed turn exits with 1, its reason on stderr and nothing on stdout", async () => {
    const r = await run("please fail");
    expect({ code: r.code, stdout: r.stdout }).toEqual({ code: 1, stdout: "" });
    expect(r.stderr).toContain("model not found");
  }, 20_000);

  test("without its files it exits with 2 and the usage", async () => {
    const r = await run("", false);
    expect({ code: r.code, stdout: r.stdout }).toEqual({ code: 2, stdout: "" });
    expect(r.stderr).toContain("usage: aiflow-holder once");
  }, 20_000);
});

describe("one turn without a session", () => {
  const logOf = () => join(mkdtempSync(join(tmpdir(), "aiflow-once-")), "events.jsonl");
  const read = (path: string) =>
    readFileSync(path, "utf8")
      .split("\n")
      .filter((l) => l.trim())
      .map((l) => JSON.parse(l));

  test("returns the last text, declines asks at once and logs the turn", async () => {
    const { fake, server, killed } = fakeServer();
    fake.on("turn/start", () => {
      queueMicrotask(() => {
        const at = { threadId: "thr_1", turnId: "turn_1" };
        fake.request("item/commandExecution/requestApproval", { ...at, itemId: "c", command: "rm x" });
        fake.notify("item/completed", { ...at, item: { type: "agentMessage", id: "a1", text: "looking" } });
        fake.notify("item/completed", { ...at, item: { type: "agentMessage", id: "a2", text: "VERDICT: approve" } });
        fake.notify("turn/completed", { threadId: "thr_1", turn: { id: "turn_1", status: "completed", items: [] } });
      });
      return { turn: { id: "turn_1", status: "inProgress", items: [] } };
    });
    const log = logOf();
    const launch = { ...CodexLaunch, codex: { thread: { sandbox: "read-only", approvalPolicy: "never", ephemeral: true }, turn: {} } };
    const result = await runOnce(launch, log, "review this", { startServer: async () => server, adapter: adapterFor });
    expect(result).toEqual({ text: "VERDICT: approve", error: null });
    expect(fake.calls("thread/start")[0]).toEqual({ sandbox: "read-only", approvalPolicy: "never", ephemeral: true });
    expect([...fake.answers.values()]).toEqual([{ decision: "decline" }]);
    expect(kinds(read(log))).toEqual(["turn_start", "user", "ask", "answer", "text", "text", "turn_end"]);
    expect(killed.value).toBe(true);
  });

  test("a failed turn is an error with codex's message", async () => {
    const { fake, server } = fakeServer();
    fake.on("turn/start", () => {
      queueMicrotask(() =>
        fake.notify("turn/completed", { threadId: "thr_1", turn: { id: "turn_1", status: "failed", error: { message: "model not found" }, items: [] } }),
      );
      return { turn: { id: "turn_1", status: "inProgress", items: [] } };
    });
    const result = await runOnce(CodexLaunch, logOf(), "x", { startServer: async () => server, adapter: adapterFor });
    expect(result).toEqual({ text: "", error: "model not found" });
  });

  test("a server that does not start is an error", async () => {
    const result = await runOnce(CodexLaunch, logOf(), "x", {
      startServer: async () => {
        throw new Error("codex not found");
      },
      adapter: adapterFor,
    });
    expect(result).toEqual({ text: "", error: "codex not found" });
  });
});

describe("stdio server", () => {
  test("talks JSON lines with a real process and reports its exit with stderr", async () => {
    const dir = mkdtempSync(join(tmpdir(), "aiflow-stdio-"));
    const script = join(dir, "server.js");
    writeFileSync(
      script,
      [
        'let buf = "";',
        'process.stdin.on("data", (d) => {',
        "  buf += d;",
        '  let nl = buf.indexOf("\\n");',
        "  while (nl >= 0) {",
        "    const m = JSON.parse(buf.slice(0, nl));",
        "    buf = buf.slice(nl + 1);",
        '    if (m.method === "initialize") process.stdout.write(JSON.stringify({ id: m.id, result: { ok: m.params.clientInfo.name } }) + "\\r\\n");',
        '    if (m.method === "die") { console.error("fatal: bye"); process.exit(5); }',
        '    nl = buf.indexOf("\\n");',
        "  }",
        "});",
      ].join("\n"),
    );
    const server = startStdio([process.execPath, script], dir, {});
    expect(await server.rpc?.request("initialize", { clientInfo: { name: "t" } }, 10_000)).toEqual({ ok: "t" });
    const late = server.rpc?.request("die", {}, 10_000);
    const exit = await server.exited;
    expect(exit).toEqual({ code: 5, tail: "fatal: bye" });
    await expect(late).rejects.toThrow("fatal: bye");
  });
});
