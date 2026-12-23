// @vitest-environment node
import http, { type IncomingMessage, type ServerResponse } from "node:http";
import type { AddressInfo } from "node:net";
import type { Duplex } from "node:stream";
import path from "node:path";
import { createServer, type ViteDevServer } from "vite";
import { afterAll, beforeAll, beforeEach, expect, test } from "vitest";
import { NONCE } from "./page.ts";
import { backendPage, backendProxy } from "./plugin.ts";

const CSP = "default-src 'self'; script-src 'nonce-ab+/9=='; frame-ancestors 'none'";
const PAGE = `<html><head><meta name="aiflow-token" content="t&amp;1"><meta name="aiflow-lang" content="en">
<meta name="aiflow-mode" content="server"><meta name="aiflow-terminal" content="$&amp;x"></head></html>`;

const asked: { url: string; cookie: string | undefined }[] = [];
let respond: (req: IncomingMessage, res: ServerResponse) => void;
let upgrade: (req: IncomingMessage, socket: Duplex) => void = () => undefined;
const backend = http.createServer((req, res) => {
  asked.push({ url: req.url ?? "", cookie: req.headers.cookie });
  respond(req, res);
});
backend.on("upgrade", (req, socket) => upgrade(req, socket));

let vite: ViteDevServer;
let url = "";

beforeAll(async () => {
  await new Promise<void>((resolve) => backend.listen(0, "127.0.0.1", resolve));
  const target = `http://127.0.0.1:${(backend.address() as AddressInfo).port}`;
  vite = await createServer({
    configFile: false,
    root: path.join(import.meta.dirname, ".."),
    logLevel: "silent",
    html: { cspNonce: NONCE },
    optimizeDeps: { noDiscovery: true },
    plugins: [backendPage(target)],
    server: { host: "127.0.0.1", port: 0, watch: null, proxy: backendProxy(target) },
  });
  await vite.listen();
  url = `http://127.0.0.1:${(vite.httpServer!.address() as AddressInfo).port}`;
});

afterAll(async () => {
  await vite.close();
  backend.closeAllConnections();
  await new Promise((resolve) => backend.close(resolve));
});

beforeEach(() => {
  asked.length = 0;
  respond = (_, res) => {
    res.writeHead(200, { "content-type": "text/html", "content-security-policy": CSP, "set-cookie": ["a=1; Path=/", "b=2"] });
    res.end(PAGE);
  };
});

test("the page gets the backend's values and every script gets its nonce", async () => {
  const answer = await fetch(`${url}/`);
  const html = await answer.text();
  expect(html).not.toContain("__AIFLOW_");
  expect(html).toContain('name="aiflow-token" content="t&amp;1"');
  expect(html).toContain('<html lang="en">');
  expect(html).toContain('name="aiflow-mode" content="server"');
  expect(html).toContain('name="aiflow-terminal" content="$&amp;x"');
  const scripts = html.match(/<script\b[^>]*>/g) ?? [];
  expect(scripts.length).toBeGreaterThan(1);
  for (const script of scripts) expect(script).toContain('nonce="ab+/9=="');
});

test("the query and the cookie go to the backend, its CSP and cookies come back", async () => {
  const answer = await fetch(`${url}/terminal/7?demo=console`, { headers: { cookie: "aiflow_demo=board" } });
  await answer.text();
  expect(asked).toEqual([{ url: "/terminal/7?demo=console", cookie: "aiflow_demo=board" }]);
  expect(answer.headers.get("content-security-policy")).toBe(CSP);
  expect(answer.headers.getSetCookie()).toEqual(["a=1; Path=/", "b=2"]);
});

test("the window of the preview is a page of the backend too, and a path below it is not", async () => {
  await (await fetch(`${url}/preview?project=p&task=t`)).text();
  expect(asked).toEqual([{ url: "/preview?project=p&task=t", cookie: undefined }]);
  await (await fetch(`${url}/preview/x`)).text();
  expect(asked.some((one) => one.url === "/preview/x")).toBe(false);
});

test("a sign-in page and a redirect pass through as they are", async () => {
  respond = (_, res) => res.writeHead(401, { "content-type": "text/html", "content-security-policy": "sandbox" }).end("<p>sign in</p>");
  const signIn = await fetch(`${url}/`);
  expect(signIn.status).toBe(401);
  expect(signIn.headers.get("content-security-policy")).toBe("sandbox");
  expect(await signIn.text()).toBe("<p>sign in</p>");

  respond = (_, res) => res.writeHead(303, { location: "/signin/start", "set-cookie": "s=1" }).end();
  const redirect = await fetch(`${url}/`, { redirect: "manual" });
  expect(redirect.status).toBe(303);
  expect(redirect.headers.get("location")).toBe("/signin/start");
  expect(redirect.headers.getSetCookie()).toEqual(["s=1"]);
});

test("a backend that does not answer gives a readable error", async () => {
  respond = (_, res) => res.destroy();
  const answer = await fetch(`${url}/`);
  expect(answer.status).toBe(502);
  expect(await answer.text()).toContain("does not answer");
});

test("an API request without an answer fails as one, not as an error of the service", async () => {
  respond = (_, res) => res.destroy();
  await expect(fetch(`${url}/api/state`)).rejects.toThrow();
});

test("server-sent events arrive one by one, not after the end", async () => {
  let finish = () => {};
  respond = (_, res) => {
    res.writeHead(200, { "content-type": "text/event-stream" });
    res.write("data: 1\n\n");
    finish = () => res.end("data: 2\n\n");
  };
  const answer = await fetch(`${url}/api/session/events?token=x`);
  const reader = answer.body!.getReader();
  expect(new TextDecoder().decode((await reader.read()).value)).toBe("data: 1\n\n");
  finish();
  expect(new TextDecoder().decode((await reader.read()).value)).toBe("data: 2\n\n");
});

test("a WebSocket reaches the backend with the backend's own origin", async () => {
  const seen = new Promise<IncomingMessage>((resolve) => {
    upgrade = (req, socket) => {
      resolve(req);
      socket.end("HTTP/1.1 403 Forbidden\r\nConnection: close\r\n\r\n");
    };
  });
  // Node's own WebSocket sends no Origin; a browser always does.
  http
    .get(`${url}/api/terminal/7/ws?token=x`, {
      headers: {
        connection: "Upgrade",
        upgrade: "websocket",
        origin: url,
        "sec-websocket-version": "13",
        "sec-websocket-key": "dGhlIHNhbXBsZSBub25jZQ==",
      },
    })
    .on("error", () => undefined);
  const req = await seen;
  const own = `127.0.0.1:${(backend.address() as AddressInfo).port}`;
  expect(req.url).toBe("/api/terminal/7/ws?token=x");
  expect(req.headers.host).toBe(own);
  expect(req.headers.origin).toBe(`http://${own}`);
});
