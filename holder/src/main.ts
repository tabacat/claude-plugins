import { readFileSync } from "node:fs";
import { codexLimits } from "./codex";
import { defaultDeps, Holder, runOnce } from "./holder";
import { alive } from "./lock";
import { type Launch, RecordStore } from "./record";
import { Version } from "./version";

export { Version };

function arg(name: string): string | undefined {
  const i = process.argv.indexOf(name);
  return i >= 0 ? process.argv[i + 1] : undefined;
}

async function stdin(): Promise<string> {
  const chunks: Buffer[] = [];
  for await (const chunk of process.stdin) {
    chunks.push(typeof chunk === "string" ? Buffer.from(chunk) : chunk);
  }
  return Buffer.concat(chunks).toString("utf8");
}

/** `aiflow-holder once --launch <file> --log <file>`: one turn with the prompt from stdin, its answer on stdout. */
async function once(): Promise<number> {
  const launchFile = arg("--launch");
  const log = arg("--log");
  if (!launchFile || !log) {
    console.error("usage: aiflow-holder once --launch <launch.json> --log <events.jsonl> < prompt");
    return 2;
  }
  const launch = JSON.parse(readFileSync(launchFile, "utf8")) as Launch;
  const prompt = await stdin();
  const result = await runOnce(launch, log, prompt);
  if (result.text) {
    process.stdout.write(result.text.endsWith("\n") ? result.text : `${result.text}\n`);
  }
  if (result.error) {
    console.error(result.error);
    return 1;
  }
  return 0;
}

/** The time for all requests of `codex-limits`. The service waits 20 s: this process stops codex itself before that. */
const LimitsMs = 15_000;

/**
 * `aiflow-holder codex-limits --cwd <folder> -- <codex app-server>`: the usage windows of the codex account as one JSON
 * object on stdout (`CodexLimits`); without an answer the cause in one line on stderr and the exit code 1.
 */
async function limits(): Promise<number> {
  const cwd = arg("--cwd");
  const at = process.argv.indexOf("--");
  const argv = at > 0 ? process.argv.slice(at + 1) : [];
  if (!cwd || !argv.length) {
    console.error("usage: aiflow-holder codex-limits --cwd <folder> -- <program words of codex app-server>");
    return 2;
  }
  try {
    process.stdout.write(`${JSON.stringify(await codexLimits(argv, cwd, LimitsMs))}\n`);
    return 0;
  } catch (e) {
    console.error((e instanceof Error ? e.message : String(e)).replace(/\s+/g, " "));
    return 1;
  }
}

/** The service reads stderr; when it restarts, the pipe has no reader, and the session goes on without it. */
process.stdout.on("error", () => {});
process.stderr.on("error", () => {});

async function main(): Promise<number> {
  if (process.argv.includes("--version")) {
    console.log(`aiflow-holder ${Version}`);
    return 0;
  }
  if (process.argv[2] === "once") {
    return once();
  }
  if (process.argv[2] === "codex-limits") {
    return limits();
  }
  const home = arg("--home");
  const sid = arg("--sid");
  if (!home || !sid) {
    console.error("usage: aiflow-holder --home <aiflow home> [--start <claim id>] --sid <session id>");
    return 2;
  }
  const store = new RecordStore(home, sid);
  const record = store.read();
  if (!record) {
    console.error(`no session record ${store.path}`);
    return 1;
  }
  const other = record.holder?.pid;
  if (other && other !== process.pid && alive(other)) {
    console.error(`session ${sid} already has a holder (pid ${other})`);
    return 1;
  }
  const holder = new Holder(store, defaultDeps, arg("--start"));
  const stop = () => void holder.end("signal");
  process.on("SIGTERM", stop);
  process.on("SIGINT", stop);
  await holder.start();
  return -1; // keeps running; the holder exits by itself
}

main().then(
  (code) => {
    if (code >= 0) {
      process.exit(code);
    }
  },
  (e) => {
    console.error(e instanceof Error ? (e.stack ?? e.message) : String(e));
    process.exit(1);
  },
);
