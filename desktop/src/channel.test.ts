import { test } from "node:test";
import assert from "node:assert/strict";
import { createServer, type Server } from "node:net";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { hashKey, homeKey, nextStep, parseLink, parsePing, parseReply, pipePath, plainAddress, ReadyLink, request, signInLink } from "./channel";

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

test("panel_link gives the sign-in link of the same panel, else the plain address", () => {
  const url = "http://127.0.0.1:8765/#open=p/t";
  const link = "http://127.0.0.1:8765/signin?code=1.a.b#open=p/t";
  assert.equal(parseLink({ ok: true, url: link }, url), link);
  assert.equal(parseLink({ ok: true, url }, url), url);
  // no answer, an older service, another panel, an address that is not local
  assert.equal(parseLink(undefined, url), url);
  assert.equal(parseLink({ ok: false, error: "unknown command: panel_link" }, url), url);
  assert.equal(parseLink({ ok: true }, url), url);
  assert.equal(parseLink({ ok: true, url: "http://127.0.0.1:9000/signin?code=1.a.b" }, url), url);
  assert.equal(parseLink({ ok: true, url: "http://example.com/signin?code=1.a.b" }, url), url);
});

test("without a service the sign-in link is the plain address", async () => {
  const home = join(tmpdir(), `aiflow-test-none-${process.pid}`);
  assert.equal(await signInLink(home, "http://127.0.0.1:8765/", 1000), "http://127.0.0.1:8765/");
});

test("a sign-in link of --url is loaded once and only the plain address is remembered", () => {
  const link = "http://127.0.0.1:9100/signin?code=1.a.b#open=p/t";
  const plain = "http://127.0.0.1:9100/#open=p/t";
  const ready = new ReadyLink();
  assert.equal(ready.accept(link), plain);
  assert.equal(ready.waits, true);
  assert.equal(ready.take(plain), link);
  assert.equal(ready.waits, false);
  assert.equal(ready.take(plain), undefined);
  // a plain address needs the service, and it drops a link that was not loaded
  ready.accept(link);
  assert.equal(ready.accept("http://127.0.0.1:8765/"), "http://127.0.0.1:8765/");
  assert.equal(ready.waits, false);
  // a link of another panel than the one that loads is not used
  ready.accept(link);
  assert.equal(ready.take("http://127.0.0.1:8765/"), undefined);
  assert.equal(plainAddress("http://127.0.0.1:9100/signin?code=1.a.b"), "http://127.0.0.1:9100/");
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
