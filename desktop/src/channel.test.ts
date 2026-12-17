import { test } from "node:test";
import assert from "node:assert/strict";
import { createServer, type Server } from "node:net";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { hashKey, homeKey, nextStep, parsePing, parseReply, pipePath, request } from "./channel";

// the same vector is in ServiceInstanceTests of the aiflow service: both sides find one pipe
test("the key is the start of sha256 of the home path, shared with the service", () => {
  assert.equal(hashKey("c:\\users\\u\\.aiflow"), "d2005583265c2f72");
  assert.equal(homeKey("C:\\Users\\U\\.aiflow\\", "win32"), "d2005583265c2f72");
  assert.equal(pipePath("C:\\Users\\U\\.aiflow", "win32"), "\\\\.\\pipe\\aiflow-d2005583265c2f72");
});

test("a reply is one JSON object", () => {
  assert.deepEqual(parseReply('{"ok":true,"how":"x"}'), { ok: true, how: "x" });
  assert.equal(parseReply("not json"), undefined);
  assert.equal(parseReply("[1]"), undefined);
  assert.equal(parseReply(undefined), undefined);
});

test("ping keeps a local panel address only", () => {
  assert.deepEqual(parsePing({ ok: true, pid: 7, version: "2.1.0", url: "http://127.0.0.1:8765/" }), {
    pid: 7,
    version: "2.1.0",
    url: "http://127.0.0.1:8765/",
  });
  assert.equal(parsePing({ ok: true, pid: 7, version: "2.1.0", url: "" })?.url, undefined);
  assert.equal(parsePing({ ok: true, url: "http://example.com/" })?.url, undefined);
  assert.equal(parsePing({ ok: false, error: "x" }), undefined);
});

test("the next step loads the panel, keeps an address of the same service, or waits", () => {
  const up = { pid: 1, version: "2.1.0", url: "http://127.0.0.1:8765/" };
  assert.deepEqual(nextStep(up, undefined, true), { kind: "load", url: "http://127.0.0.1:8765/" });
  assert.deepEqual(nextStep(up, "http://127.0.0.1:8765/#open=p/t", true), { kind: "load", url: "http://127.0.0.1:8765/#open=p/t" });
  assert.deepEqual(nextStep(up, "http://127.0.0.1:9000/#open=p/t", true), { kind: "load", url: "http://127.0.0.1:8765/" });
  assert.deepEqual(nextStep(undefined, undefined, true), { kind: "wait", startUp: true });
  assert.deepEqual(nextStep(undefined, undefined, false), { kind: "wait", startUp: false });
  // the service answers without its panel: nothing to start
  assert.deepEqual(nextStep({ pid: 1, version: "2.1.0" }, undefined, true), { kind: "wait", startUp: false });
});

function serve(onLine: (line: string, reply: (text: string) => void) => void): Promise<{ server: Server; path: string }> {
  const name = `aiflow-test-${process.pid}-${Math.random().toString(16).slice(2)}`;
  const path = process.platform === "win32" ? `\\\\.\\pipe\\${name}` : join(tmpdir(), `${name}.sock`);
  const server = createServer((socket) => {
    let text = "";
    socket.on("data", (chunk) => {
      text += chunk.toString("utf8");
      const end = text.indexOf("\n");
      if (end >= 0) onLine(text.slice(0, end), (answer) => socket.end(`${answer}\n`));
    });
  });
  return new Promise((done) => server.listen(path, () => done({ server, path })));
}

test("request sends one line and reads the reply", async () => {
  const { server, path } = await serve((line, reply) => {
    const message = JSON.parse(line) as { cmd: string };
    reply(JSON.stringify({ ok: true, pid: 7, version: "2.1.0", url: "http://127.0.0.1:8765/", got: message.cmd }));
  });
  try {
    const answer = await request(path, { cmd: "ping" });
    assert.equal(answer?.got, "ping");
    assert.equal(parsePing(answer)?.url, "http://127.0.0.1:8765/");
  } finally {
    server.close();
  }
});

test("a silent service is no answer after the timeout", async () => {
  const { server, path } = await serve(() => {
    // never replies
  });
  try {
    assert.equal(await request(path, { cmd: "ping" }, 200), undefined);
  } finally {
    server.close();
  }
});

test("no service is no answer", async () => {
  const path = process.platform === "win32" ? "\\\\.\\pipe\\aiflow-test-none" : join(tmpdir(), "aiflow-test-none.sock");
  assert.equal(await request(path, { cmd: "ping" }, 1000), undefined);
});
