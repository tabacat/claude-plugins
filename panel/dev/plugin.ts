import { readFile } from "node:fs/promises";
import http, { type IncomingHttpHeaders, type IncomingMessage, type ServerResponse } from "node:http";
import https from "node:https";
import path from "node:path";
import type { Plugin, ProxyOptions, ViteDevServer } from "vite";
import { fillPage, pageValues } from "./page.ts";

/** Everything that the backend serves besides the page itself. */
const PROXIED = ["/api", "/signin", "/manifest.webmanifest", "/icon-192.png", "/icon-512.png"];

export function backendProxy(backend: string): Record<string, ProxyOptions> {
  const options: ProxyOptions = {
    target: backend, changeOrigin: true, ws: true, rewriteWsOrigin: true,
    // No answer must look like no answer: the panel shows Vite's own 502 as an error of the service.
    configure: (proxy) => proxy.on("error", (_error, _req, res) => res.destroy()),
  };
  return Object.fromEntries(PROXIED.map((route) => [route, options]));
}

const isPage = (url: string) => /^\/(?:terminal\/[^/?]+|preview)?(?:\?|$)/.test(url);

interface Answer {
  status: number;
  headers: IncomingHttpHeaders;
  body: Buffer;
}

/** The backend's own answer for the page, redirects included: `fetch` would hide their headers. */
function ask(backend: string, req: IncomingMessage): Promise<Answer> {
  const url = new URL(req.url ?? "/", backend);
  const headers: Record<string, string> = { accept: req.headers.accept ?? "text/html", "accept-encoding": "identity" };
  if (req.headers.cookie) headers.cookie = req.headers.cookie;
  return new Promise((resolve, reject) => {
    const request = (url.protocol === "https:" ? https : http).request(url, { headers }, (answer) => {
      const chunks: Buffer[] = [];
      answer.on("data", (chunk: Buffer) => chunks.push(chunk));
      answer.on("error", reject);
      answer.on("end", () => resolve({ status: answer.statusCode ?? 502, headers: answer.headers, body: Buffer.concat(chunks) }));
    });
    request.on("error", reject);
    request.end();
  });
}

/** Headers of the transfer from the backend to us; ours differ. */
const HOP = new Set(["connection", "keep-alive", "transfer-encoding", "content-length", "content-encoding", "date", "etag"]);

function copyHeaders(from: IncomingHttpHeaders, to: ServerResponse): void {
  for (const [name, value] of Object.entries(from)) if (value !== undefined && !HOP.has(name)) to.setHeader(name, value);
}

async function servePage(server: ViteDevServer, backend: string, req: IncomingMessage, res: ServerResponse): Promise<void> {
  let answer: Answer;
  try {
    answer = await ask(backend, req);
  } catch (error) {
    res.statusCode = 502;
    res.setHeader("content-type", "text/plain; charset=utf-8");
    res.end(`The aiflow panel at ${backend} does not answer: ${(error as Error).message}\nSee panel/README.md for how to start it.\n`);
    return;
  }
  const csp = String(answer.headers["content-security-policy"] ?? "");
  const values = answer.status === 200 ? pageValues(answer.body.toString("utf8"), csp) : null;
  let body: Buffer | string = answer.body;
  if (values) {
    const source = await readFile(path.join(server.config.root, "index.html"), "utf8");
    body = fillPage(await server.transformIndexHtml(req.url ?? "/", source), values);
  }
  res.statusCode = answer.status;
  copyHeaders(answer.headers, res);
  res.end(body);
}

/** The dev server's page: our index.html with the token, mode, nonce, CSP and cookies of the backend's answer. */
export function backendPage(backend: string): Plugin {
  return {
    name: "aiflow-backend-page",
    apply: "serve",
    configureServer(server) {
      server.middlewares.use((req, res, next) => {
        if ((req.method !== "GET" && req.method !== "HEAD") || !isPage(req.url ?? "")) return next();
        servePage(server, backend, req, res).catch(next);
      });
    },
  };
}
