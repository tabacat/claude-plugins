import { afterEach, expect, test } from "bun:test";
import { mkdtempSync, readFileSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { Withdrawn } from "../src/adapter";
import { claudeEnv, claudeServer } from "../src/claude";
import type { Launch, SessionRecord } from "../src/record";
import { until } from "./fake";
import { type ClaudeRig, claudeRig, type Turn } from "./fake-claude";

const rigs: ClaudeRig[] = [];

afterEach(async () => {
  for (const r of rigs.splice(0)) {
    await r.holder.end("test");
  }
});

function rig(launch: Partial<Launch> = {}, record: Partial<SessionRecord> = {}): ClaudeRig {
  const r = claudeRig(launch, record);
  rigs.push(r);
  return r;
}

/** Starts the holder with a first prompt that `turn` plays. */
async function play(turn: Turn, launch: Partial<Launch> = {}, record: Partial<SessionRecord> = {}): Promise<ClaudeRig> {
  const r = rig(launch, { pending_prompt: "do it", ...record });
  r.fake.turn = turn;
  await r.holder.start();
  return r;
}

const Uuid = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/;
const ended = (r: ClaudeRig, count = 1) => until(() => r.of("turn_end").length >= count);
const asked = (r: ClaudeRig, count = 1) => until(() => r.of("ask").length >= count && r.record().status === "waiting");
const answer = (r: ClaudeRig, reply: string | string[], text?: string) =>
  r.holder.command({ cmd: "answer", ask_id: (r.record().waiting_for as { id: string }).id, reply, text });

// --- the conversation ---

test("a new conversation gets a UUID before its first message, and the first init marks it as started", async () => {
  const r = rig();
  await r.holder.start();
  const id = String(r.record().thread_id);
  expect(id).toMatch(Uuid);
  expect(r.fake.options.sessionId).toBe(id);
  expect(r.fake.options.resume).toBeUndefined();
  await until(() => r.record().adapter_state?.started === false);
  r.fake.turn = (cli) => {
    cli.init();
    cli.text("Hello");
    cli.result();
  };
  await r.holder.send("hi", "queue");
  await ended(r);
  expect(r.of("text").map((l) => l.text)).toEqual(["Hello"]);
  expect(r.of("turn_end")[0].reason).toBe("stop");
  await until(() => r.record().adapter_state?.started === true);
});

test("a UUID written before the start is a new conversation until its first init", async () => {
  const id = "11111111-2222-4333-8444-555555555555";
  const r = rig({}, { thread_id: id });
  await r.holder.start();
  expect(r.fake.options.sessionId).toBe(id);
  expect(r.fake.options.resume).toBeUndefined();
  expect(r.record().thread_id).toBe(id);
});

test("a started conversation is resumed", async () => {
  const id = "11111111-2222-4333-8444-555555555555";
  const r = rig({}, { thread_id: id, adapter_state: { started: true } });
  await r.holder.start();
  expect(r.fake.options.resume).toBe(id);
  expect(r.fake.options.sessionId).toBeUndefined();
});

test("a refused start fails the session with the words of the CLI", async () => {
  const r = rig({}, { thread_id: "11111111-2222-4333-8444-555555555555", adapter_state: { started: true } });
  r.fake.refusal = new Error("No conversation found with session ID");
  await r.holder.start();
  expect(r.record().status).toBe("failed");
  expect(r.record().error).toContain("No conversation found with session ID");
  expect(r.exits).toEqual([1]);
});

test("a CLI that exits at the start fails the session with its stderr", async () => {
  const r = rig();
  r.fake.refusal = new Error("stream closed");
  r.serverExit(1, "error: unknown option");
  await r.holder.start();
  expect(r.record().error).toContain("exited (code 1): error: unknown option");
});

// --- the launch ---

test("the options of the launch go to the SDK, with the user's settings and without a second copy of the plugins", async () => {
  const claude = {
    agent: "aiflow:worker",
    systemPrompt: { type: "preset", preset: "claude_code", append: "Rules" } as const,
    permissionMode: "dontAsk" as const,
    allowedTools: ["Read", "Bash(git diff:*)"],
    additionalDirectories: ["C:/base"],
    model: "haiku",
    effort: "low" as const,
    autocompact: 150_000,
  };
  const r = rig({ claude, env: { AIFLOW_TEST_VAR: "1" } });
  await r.holder.start();
  const { autocompact: _, ...same } = claude;
  expect(r.fake.options).toMatchObject({
    ...same,
    cwd: r.home,
    settingSources: ["user", "project", "local"],
    extraArgs: { autocompact: "150000" },
    pathToClaudeCodeExecutable: "claude",
  });
  expect(r.fake.options.plugins).toBeUndefined();
  expect(r.fake.options.env?.AIFLOW_TEST_VAR).toBe("1");
});

/** A Claude Code folder of the user with this `settings.json`. */
function configDir(settings: unknown): string {
  const dir = mkdtempSync(join(tmpdir(), "aiflow-claude-config-"));
  writeFileSync(join(dir, "settings.json"), typeof settings === "string" ? settings : JSON.stringify(settings));
  return dir;
}

test("a launch without the user's settings file still gets the connection settings of the user, and nothing else of it", async () => {
  const dir = configDir({
    env: { ANTHROPIC_BASE_URL: "https://proxy.example", GH_TOKEN: "user-token", AIFLOW_TEST_VAR: "user" },
    apiKeyHelper: "print-key",
    model: "opus",
    effortLevel: "high",
    permissions: { allow: ["Bash(npm run:*)"] },
    hooks: { SessionStart: [] },
    enabledPlugins: { "x@y": true },
    enableAllProjectMcpServers: true,
  });
  const deny = { permissions: { deny: ["Write"] } };
  const r = rig({
    claude: { settingSources: [], strictMcpConfig: true, settings: { ...deny, model: "haiku" } },
    env: { CLAUDE_CONFIG_DIR: dir, GH_TOKEN: "", AIFLOW_TEST_VAR: "launch" },
  });
  await r.holder.start();
  expect(r.fake.options.settingSources).toEqual([]);
  expect(r.fake.options.strictMcpConfig).toBe(true);
  // the launch wins: its settings, and the variables of its environment
  expect(r.fake.options.settings).toEqual({
    ...deny,
    env: { ANTHROPIC_BASE_URL: "https://proxy.example" },
    apiKeyHelper: "print-key",
    model: "haiku",
    effortLevel: "high",
  });
  const written = JSON.stringify(r.record()) + JSON.stringify(r.lines());
  for (const value of ["proxy.example", "user-token", "print-key"]) {
    expect(written).not.toContain(value);
  }
});

test("a settings file of the user that is broken or missing adds nothing", async () => {
  const settings = { permissions: { deny: ["Write"] } };
  for (const dir of [configDir("{ not json"), join(tmpdir(), "aiflow-no-such-folder")]) {
    const r = rig({ claude: { settingSources: [], settings }, env: { CLAUDE_CONFIG_DIR: dir } });
    await r.holder.start();
    expect(r.record().status).not.toBe("failed");
    expect(r.fake.options.settings).toEqual(settings);
  }
});

test("a launch that loads the user's settings file gets no copy of its connection settings", async () => {
  const dir = configDir({ apiKeyHelper: "print-key" });
  for (const claude of [{ settings: { model: "haiku" } }, { settings: { model: "haiku" }, settingSources: ["user" as const] }]) {
    const r = rig({ claude, env: { CLAUDE_CONFIG_DIR: dir } });
    await r.holder.start();
    expect(r.fake.options.settings).toEqual({ model: "haiku" });
    expect(r.fake.options.settingSources).toEqual("settingSources" in claude ? ["user"] : ["user", "project", "local"]);
    expect(r.fake.options).not.toHaveProperty("strictMcpConfig");
  }
});

test("without options the prompt is still the one of Claude Code, and a small autocompact is raised to the minimum", async () => {
  const r = rig({ claude: { autocompact: 20_000 } });
  await r.holder.start();
  expect(r.fake.options.systemPrompt).toEqual({ type: "preset", preset: "claude_code" });
  expect(r.fake.options.extraArgs).toEqual({ autocompact: "100000" });
});

test("an agent that the CLI does not have fails the launch", async () => {
  const r = rig({ claude: { agent: "aiflow:absent" } });
  await r.holder.start();
  expect(r.record().status).toBe("failed");
  expect(r.record().error).toContain('no agent "aiflow:absent"');
  expect(r.record().error).toContain("aiflow:worker");
});

test("an agent that is missing in init ends the turn with that reason", async () => {
  const r = await play((cli) => cli.init({ agents: ["Explore"] }), { claude: { agent: "aiflow:worker" } });
  await ended(r);
  expect(r.of("turn_end")[0].reason).toBe("error");
  expect(r.of("turn_end")[0].error).toContain('no agent "aiflow:worker"');
});

test("the environment: the launch adds to the holder's, an empty value removes the variable", () => {
  const env = claudeEnv({ HOME: "/h", GH_TOKEN: "secret", KEEP: "1" }, { GH_TOKEN: "", ADDED: "2", KEEP: "3" });
  expect(env).toEqual({ HOME: "/h", ADDED: "2", KEEP: "3" });
});

test("the CLI starts by serve_argv: a node script gets the arguments of the SDK after its path", async () => {
  const script = join(import.meta.dir, "claude-args.js");
  const server = claudeServer({ serve_argv: [process.execPath, script], cwd: import.meta.dir });
  expect(server.pid).toBe(0);
  const child = server.spawn?.({
    command: "node",
    args: [script, "--output-format", "stream-json"],
    cwd: import.meta.dir,
    env: { ...process.env },
    signal: new AbortController().signal,
  });
  let out = "";
  child?.stdout.on("data", (chunk) => {
    out += String(chunk);
  });
  expect(server.pid).toBeGreaterThan(0);
  expect(await server.exited).toEqual({ code: 3, tail: "bye" });
  expect(JSON.parse(out)).toEqual(["--output-format", "stream-json"]);
});

test("the minimum version of Claude Code in the service is the one that the pinned SDK is made for", () => {
  const root = join(import.meta.dir, "..");
  const sdk = JSON.parse(readFileSync(join(root, "node_modules/@anthropic-ai/claude-agent-sdk/package.json"), "utf8"));
  const service = readFileSync(join(root, "../dotnet/src/Aiflow.Tools/Sessions/ClaudeHolderCli.cs"), "utf8");
  expect(/MinVersion = "([^"]+)"/.exec(service)?.[1]).toBe(sdk.claudeCodeVersion);
});

// --- turns ---

test("the steps: thinking, a tool with its output and its diff; the steps of a subagent are not logged", async () => {
  const r = await play((cli) => {
    cli.init();
    cli.assistant("m1", [{ type: "thinking", thinking: "Hm" }]);
    cli.tool("t1", "Edit", { file_path: "a.txt" });
    cli.assistant("sub", [{ type: "text", text: "inside" }], {}, { parent_tool_use_id: "t9" });
    cli.toolResult("t1", [{ type: "text", text: "ok" }], {}, {
      filePath: "a.txt",
      structuredPatch: [{ oldStart: 1, oldLines: 1, newStart: 1, newLines: 2, lines: ["-a", "+b", "+c"] }],
    });
    cli.tool("t2", "Bash", { command: "false" });
    cli.toolResult("t2", "exit 1", { is_error: true });
    cli.result();
  });
  await ended(r);
  expect(r.of("reasoning")[0].text).toBe("Hm");
  expect(r.of("text")).toEqual([]);
  const tools = r.of("tool");
  expect(tools.map((t) => [t.id, t.status])).toEqual([
    ["t1", "running"],
    ["t1", "done"],
    ["t2", "running"],
    ["t2", "error"],
  ]);
  expect(tools[1]).toMatchObject({ name: "Edit", title: "a.txt", output: "ok" });
  expect(tools[1].diff).toEqual([{ path: "a.txt", added: 2, removed: 1, patch: "@@ -1,1 +1,2 @@\n-a\n+b\n+c" }]);
  expect(tools[3].output).toBe("exit 1");
});

test("a message during a turn joins it: one turn, and it ends with the queue empty", async () => {
  const r = await play((cli, prompt) => {
    if (prompt === "do it") {
      cli.init();
      cli.text("working");
      return;
    }
    cli.result({ queued_turn_count: 1 });
    cli.init();
    cli.text("both done");
    cli.result({ queued_turn_count: 0 });
  });
  await until(() => r.of("text").length === 1);
  await r.holder.send("and this", "queue");
  await ended(r);
  expect(r.fake.prompts).toEqual(["do it", "and this"]);
  expect(r.of("user").map((l) => l.text)).toEqual(["do it", "and this"]);
  expect(r.of("turn_start").length).toBe(1);
  expect(r.of("turn_end").length).toBe(1);
  expect(r.of("text").length).toBe(2);
});

test("a background task holds the turn until the CLI has told about its end", async () => {
  const r = await play((cli) => {
    cli.init();
    cli.tasks("b1");
    cli.text("started it");
    cli.result();
  });
  await until(() => r.of("text").length === 1);
  await Bun.sleep(200); // longer than the wait for a follow-up turn
  expect(r.of("turn_end")).toEqual([]);
  expect(r.record().status).toBe("running");
  r.fake.tasks();
  await Bun.sleep(50);
  expect(r.of("turn_end")).toEqual([]);
  r.fake.init();
  r.fake.text("it is done");
  r.fake.result();
  await ended(r);
  expect(r.of("text").map((l) => l.text)).toEqual(["started it", "it is done"]);
  expect(r.of("turn_start").length).toBe(1);
});

test("a task that ends without a follow-up turn ends the turn after a short wait", async () => {
  const r = await play((cli) => {
    cli.init();
    cli.tasks("b1");
    cli.text("started it");
    cli.result();
    cli.tasks();
  });
  await ended(r);
  expect(r.of("turn_end")[0].reason).toBe("stop");
});

test("a task that ends inside the turn does not hold it", async () => {
  const r = await play((cli) => {
    cli.init();
    cli.tasks("b1");
    cli.tasks();
    cli.text("seen its output");
    cli.result();
  });
  await until(() => r.of("turn_end").length === 1, 120);
});

test("an interrupt ends the turn, and the session goes on", async () => {
  const r = await play((cli) => {
    cli.init();
    cli.tool("t1", "Bash", { command: "sleep 100" });
  });
  await until(() => r.of("tool").length === 1);
  await r.holder.interrupt();
  await ended(r);
  expect(r.fake.interrupts).toBe(1);
  expect(r.of("turn_end")[0].reason).toBe("interrupted");
  expect(r.of("tool")[1].status).toBe("error");
  r.fake.turn = (cli) => {
    cli.text("again");
    cli.result();
  };
  await r.holder.send("go on", "panel");
  await ended(r, 2);
  expect(r.of("turn_end")[1].reason).toBe("stop");
});

test("an interrupt while only background tasks run stops the tasks", async () => {
  const r = await play((cli) => {
    cli.init();
    cli.tasks("b1", "b2");
    cli.text("started them");
    cli.result();
  });
  await until(() => r.of("text").length === 1);
  await Bun.sleep(30);
  await r.holder.interrupt();
  await ended(r);
  expect(r.of("turn_end")[0].reason).toBe("interrupted");
  expect(r.fake.stopped).toEqual(["b1", "b2"]);
});

test("a usage limit ends the turn as an error with the words of the CLI, once", async () => {
  const limit = "You've hit your session limit · resets 6pm";
  const r = await play((cli) => {
    cli.init();
    cli.assistant("x", [{ type: "text", text: limit }], {}, {
      error: "rate_limit",
      message: { id: "x", model: "<synthetic>", content: [{ type: "text", text: limit }], usage: {} },
    });
    cli.result({ is_error: true, result: limit });
  });
  await ended(r);
  expect(r.of("text")).toEqual([]);
  expect(r.of("turn_end")[0]).toMatchObject({ reason: "error", error: limit });
});

test("a CLI that exits in a turn ends it with the code and the stderr", async () => {
  const r = await play((cli) => {
    cli.init();
    cli.text("working");
  });
  await until(() => r.of("text").length === 1);
  r.serverExit(137, "out of memory");
  await ended(r);
  const error = String(r.of("turn_end")[0].error);
  expect(error).toContain("Claude Code");
  expect(error).toContain("137");
  expect(error).toContain("out of memory");
});

// --- usage, context, limits ---

test("usage: one line per message, and at the end the rest with the cost", async () => {
  const r = await play((cli) => {
    cli.init();
    const usage = { input_tokens: 10, output_tokens: 1, cache_read_input_tokens: 100, cache_creation_input_tokens: 5 };
    cli.text("a", "m1", usage);
    cli.assistant("m1", [{ type: "text", text: "b" }], usage);
    cli.totals = { input: 30, output: 50, read: 100, write: 5, cost: 0.02 };
    cli.result();
  });
  await ended(r);
  const usage = r.of("usage");
  expect(usage.length).toBe(2);
  expect(usage[0]).toMatchObject({ id: "m1", input: 110, output: 1, cache_read: 100, cache_write: 5, cost: 0, context: 115 });
  expect(usage[1]).toMatchObject({ input: 20, output: 49, cache_read: 0, cache_write: 0, cost: 0.02, context: 115, window: 200_000 });
});

test("usage after a resume counts only the new turn: the CLI tells the totals of the whole conversation", async () => {
  const totals = { input: 1000, output: 200, reasoning: 0, cache_read: 0, cache_write: 0, cost: 1 };
  const r = await play(
    (cli) => {
      cli.init();
      cli.text("a", "m1", { input_tokens: 40, output_tokens: 10 });
      cli.totals = { input: 1040, output: 210, read: 0, write: 0, cost: 1.25 };
      cli.result();
    },
    {},
    { thread_id: "11111111-2222-4333-8444-555555555555", adapter_state: { started: true, totals } },
  );
  await ended(r);
  const usage = r.of("usage");
  expect(usage.reduce((sum, u) => sum + Number(u.input), 0)).toBe(40);
  expect(usage.reduce((sum, u) => sum + Number(u.output), 0)).toBe(10);
  expect(usage.reduce((sum, u) => sum + Number(u.cost), 0)).toBe(0.25);
  await until(() => (r.record().adapter_state?.totals as { cost: number }).cost === 1.25);
});

test("after a turn the log has what fills the context, by the ids of the CLI", async () => {
  const r = rig({}, { pending_prompt: "do it" });
  r.fake.contextUsage = {
    categories: [
      { id: "system_prompt", name: "System prompt", tokens: 3000, kind: "used" },
      { id: "mcp_tools_deferred", name: "MCP tools (deferred)", tokens: 900, kind: "deferred" },
      { id: "messages", name: "Messages", tokens: 500, kind: "used" },
      { id: "compact_buffer", name: "Buffer", tokens: 3000, kind: "buffer" },
      { id: "free_space", name: "Free", tokens: 100, kind: "free" },
      { name: "Something new", tokens: 7, kind: "used" },
    ],
    totalTokens: 3500,
    maxTokens: 200_000,
    autoCompactThreshold: 167_000,
    isAutoCompactEnabled: true,
    memoryFiles: [{ path: "CLAUDE.md", type: "Project", tokens: 40 }],
    mcpTools: [
      { name: "a", serverName: "s1", tokens: 10, isLoaded: true },
      { name: "b", serverName: "s1", tokens: 20 },
      { name: "c", serverName: "s2", tokens: 900, isLoaded: false },
    ],
    agents: [{ agentType: "aiflow:worker", source: "plugin", tokens: 60 }],
    skills: { skillFrontmatter: [{ name: "ui", source: "plugin", tokens: 12 }] },
  };
  await r.holder.start();
  await until(() => r.of("context").length === 1);
  expect(r.of("context")[0]).toMatchObject({
    id: "context",
    used: 3500,
    window: 200_000,
    threshold: 167_000,
    categories: [
      { key: "system_prompt", tokens: 3000 },
      { key: "messages", tokens: 500 },
      { key: "autocompact_buffer", tokens: 3000 },
      { key: "free_space", tokens: 100 },
    ],
    groups: {
      mcp_tools: [{ server: "s1", tools: 2, tokens: 30 }],
      memory_files: [{ path: "CLAUDE.md", tokens: 40 }],
      agents: [{ name: "aiflow:worker", tokens: 60 }],
      skills: [{ name: "ui", tokens: 12 }],
      mcp_deferred: [{ server: "s2", tools: 1 }],
    },
  });
});

test("a turn that still runs tells what fills the context, but not after each step", async () => {
  const r = rig({}, { pending_prompt: "do it" });
  const usage = (used: number) => ({ categories: [{ id: "messages", name: "Messages", tokens: used, kind: "used" }], totalTokens: used, maxTokens: 200_000 });
  r.fake.contextUsage = { ...r.fake.contextUsage, ...usage(500) };
  r.fake.turn = (cli) => {
    cli.init();
    cli.text("one", "m1", { input_tokens: 500 });
  };
  await r.holder.start();
  await until(() => r.of("context").length === 1);
  expect(r.of("turn_end")).toEqual([]);
  r.fake.contextUsage = { ...r.fake.contextUsage, ...usage(900) };
  r.fake.text("two", "m2", { input_tokens: 900 });
  await until(() => r.of("usage").length === 2);
  expect(r.of("context").map((l) => l.used)).toEqual([500]);
  r.fake.result();
  await until(() => r.of("context").length === 2); // the end of the turn asks again
  expect(r.of("context")[1].used).toBe(900);
});

test("the windows of the usage limits stay in the record, as percent and with their time", async () => {
  const from = Date.now();
  const r = await play((cli) => {
    cli.init();
    cli.send({
      type: "rate_limit_event",
      rate_limit_info: { status: "allowed", unifiedWindows: { five_hour: { utilization: 0.155, resetsAt: 1797919200 } } },
    });
    cli.result();
  });
  await until(() => r.record().adapter_state?.rate_limits !== undefined);
  expect(r.record().adapter_state?.rate_limits).toEqual({ five_hour: { percent: 15.5, resets_at: 1797919200 } });
  const at = Date.parse(String(r.record().adapter_state?.rate_limits_at)); // the service takes the newest of all sessions
  expect(at).toBeGreaterThanOrEqual(from);
  expect(at).toBeLessThanOrEqual(Date.now());
});

// --- compaction ---

/** A turn over the threshold, then `compact` plays the CLI's answer to `/compact`. */
const overThreshold =
  (compact: Turn): Turn =>
  (cli, prompt) => {
    if (prompt === "/compact") {
      return compact(cli, prompt);
    }
    cli.init();
    cli.text("a", undefined, { input_tokens: 150_000, output_tokens: 1 });
    cli.result();
  };

test("over the threshold the holder compacts with /compact, which is not a turn", async () => {
  const r = await play(
    overThreshold((cli) => {
      cli.system("status", { status: "compacting" });
      cli.system("status", { status: null, compact_result: "success" });
      cli.init();
      cli.system("compact_boundary", { compact_metadata: { trigger: "manual", pre_tokens: 150_000, post_tokens: 9000 } });
      cli.send({ type: "user", parent_tool_use_id: null, isSynthetic: true, message: { role: "user", content: "summary" } });
      cli.result({ num_turns: 0 });
    }),
    {},
    { window: 100_000 },
  );
  expect(r.record().compact).toBe(true);
  await until(() => r.of("system").length === 1);
  expect(r.of("system")[0].code).toBe("compacted");
  expect(r.of("system")[0].text).toContain("9");
  expect(r.of("turn_start").length).toBe(1);
  expect(r.of("user").map((l) => l.text)).toEqual(["do it"]);
});

test("a failed compaction tells the reason of the CLI, and the next message works", async () => {
  const r = await play(
    overThreshold((cli) => {
      cli.system("status", { status: null, compact_result: "failed", compact_error: "Not enough messages to compact." });
      cli.result({ num_turns: 0 });
    }),
    {},
    { window: 100_000 },
  );
  await until(() => r.of("system").length === 1);
  expect(r.of("system")[0]).toMatchObject({ code: "compact_failed" });
  expect(r.of("system")[0].text).toContain("Not enough messages to compact.");
  r.fake.turn = (cli) => {
    cli.text("fine");
    cli.result();
  };
  await r.holder.send("next", "panel");
  await ended(r, 2);
});

test("an interrupt stops the compaction", async () => {
  const r = await play(overThreshold((cli) => cli.system("status", { status: "compacting" })), {}, { window: 100_000 });
  await until(() => r.fake.prompts.includes("/compact"));
  await r.holder.interrupt();
  await until(() => r.of("system").length === 1);
  expect(r.of("system")[0].text).toContain("сжатие прервано");
});

// --- asks ---

test("a permission: once, always with the suggestions of the CLI, and a refusal with words", async () => {
  const r = await play((cli) => cli.init());
  const suggestions = [{ type: "addRules", rules: [{ toolName: "Bash" }], behavior: "allow", destination: "session" }] as never;
  const input = { command: "rm -rf dist" };

  const once = r.fake.ask("Bash", input);
  await asked(r);
  expect(r.of("ask")[0]).toMatchObject({ ask_kind: "permission", text: "Bash: rm -rf dist", options: ["once", "reject"] });
  await answer(r, "once");
  expect(await once).toEqual({ behavior: "allow", updatedInput: input });

  const always = r.fake.ask("Bash", input, { suggestions });
  await asked(r, 2);
  expect(r.of("ask")[1].options).toEqual(["once", "always", "reject"]);
  await answer(r, "always");
  expect(await always).toEqual({ behavior: "allow", updatedInput: input, updatedPermissions: suggestions });

  const refused = r.fake.ask("Bash", input);
  await asked(r, 3);
  await r.holder.send("use the clean script", "panel");
  expect(await refused).toEqual({ behavior: "deny", message: "use the clean script" });
});

test("questions go back as answers by the text of the question", async () => {
  const r = await play((cli) => cli.init());
  const questions = [
    { question: "Which color?", header: "Color", options: [{ label: "Red" }, { label: "Blue" }], multiSelect: false },
    { question: "Which size?", header: "Size", options: [{ label: "S" }, { label: "L" }], multiSelect: false },
  ];
  const both = r.fake.ask("AskUserQuestion", { questions });
  await asked(r);
  expect(r.of("ask")[0]).toMatchObject({ ask_kind: "question", text: "Which color?\nWhich size?" });
  await answer(r, ["Blue", "L"]);
  expect(await both).toEqual({
    behavior: "allow",
    updatedInput: { questions, answers: { "Which color?": "Blue", "Which size?": "L" } },
  });
  await until(() => r.of("answer").length === 1);
  expect(r.of("answer")[0]).toMatchObject({ reply: "Blue, L", replies: ["Blue", "L"] });

  const own = r.fake.ask("AskUserQuestion", { questions: [{ ...questions[0], multiSelect: true }] });
  await asked(r, 2);
  await r.holder.send("green", "panel");
  expect(await own).toMatchObject({ updatedInput: { answers: { "Which color?": "green" } } });
});

test("a message of the queue withdraws a question, also the next one, and reaches the agent; it is no answer", async () => {
  const r = await play((cli) => cli.init());
  const questions = [{ question: "Which color?", header: "Color", options: [{ label: "Red" }, { label: "Blue" }], multiSelect: false }];
  const first = r.fake.ask("AskUserQuestion", { questions });
  const second = r.fake.ask("AskUserQuestion", { questions });
  await asked(r);

  await r.holder.send("the user amended the task", "queue");
  const denied = { behavior: "deny", message: Withdrawn };
  expect(await first).toEqual(denied);
  expect(await second).toEqual(denied);
  await until(() => r.fake.prompts.includes("the user amended the task"));
  expect(r.of("ask")).toHaveLength(1);
  expect(r.of("answer")[0]).toMatchObject({ reply: "cancel" });
  expect(r.of("answer")[0].text).toBeUndefined();
  expect(r.of("user").map((u) => u.source)).not.toContain("answer");
  expect(r.record()).toMatchObject({ status: "running", waiting_for: null });
});

test("a permission is still refused with a message of the queue", async () => {
  const r = await play((cli) => cli.init());
  const refused = r.fake.ask("Bash", { command: "rm -rf dist" });
  await asked(r);
  await r.holder.send("stop that", "queue");
  expect(await refused).toEqual({ behavior: "deny", message: "stop that" });
});

test("the explanations of options go into the question; without any there is no field", async () => {
  const r = await play((cli) => cli.init());
  const options = [{ label: "Red", description: "recommended: warm" }, { label: "Blue" }];
  void r.fake.ask("AskUserQuestion", { questions: [{ question: "Which color?", options }] });
  await asked(r);
  expect((r.of("ask")[0].questions as Record<string, unknown>[])[0].descriptions).toEqual(["recommended: warm", ""]);
  await answer(r, ["Red"]);

  void r.fake.ask("AskUserQuestion", { questions: [{ question: "Which size?", options: [{ label: "S" }, { label: "L" }] }] });
  await asked(r, 2);
  expect((r.of("ask")[1].questions as Record<string, unknown>[])[0]).not.toHaveProperty("descriptions");
});

test("a plan waits for its approval, with the plan as the text", async () => {
  const r = await play((cli) => cli.init());
  const input = { plan: "1. Read\n2. Write" };
  const approved = r.fake.ask("ExitPlanMode", input);
  await asked(r);
  expect(r.of("plan")[0].text).toBe("1. Read\n2. Write");
  expect(r.of("ask")[0]).toMatchObject({ ask_kind: "permission", text: "1. Read\n2. Write" });
  await answer(r, "once");
  expect(await approved).toEqual({ behavior: "allow", updatedInput: input });
});

test("parallel asks are asked one after another, and a withdrawn one is closed", async () => {
  const r = await play((cli) => cli.init());
  const abort = new AbortController();
  const first = r.fake.ask("Bash", { command: "a" });
  const second = r.fake.ask("Bash", { command: "b" }, { signal: abort.signal });
  const third = r.fake.ask("Bash", { command: "c" });
  await asked(r);
  expect(r.of("ask").length).toBe(1);
  await answer(r, "once");
  expect(await first).toMatchObject({ behavior: "allow" });
  await asked(r, 2);
  expect(r.of("ask")[1].text).toBe("Bash: b");
  abort.abort();
  expect(await second).toMatchObject({ behavior: "deny" });
  await until(() => r.of("ask").length === 3);
  expect(r.of("answer")[1].reply).toBe("cancel");
  await asked(r, 3);
  await answer(r, "reject");
  expect(await third).toMatchObject({ behavior: "deny" });
});

test("an interrupt refuses the asks that wait", async () => {
  const r = await play((cli) => cli.init());
  const first = r.fake.ask("Bash", { command: "a" });
  const second = r.fake.ask("Bash", { command: "b" });
  await asked(r);
  await r.holder.interrupt();
  expect(await first).toMatchObject({ behavior: "deny" });
  expect(await second).toMatchObject({ behavior: "deny" });
  await ended(r);
  expect(r.of("answer").map((l) => l.reply)).toEqual(["cancel"]);
  expect(r.of("turn_end")[0].reason).toBe("interrupted");
});
