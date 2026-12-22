import { afterEach, beforeEach, expect, test, vi } from "vitest";
import { fakeTransport, json, type Routes } from "../fixtures/index.ts";
import { toasts } from "../kit/toast.svelte.ts";
import { Api, ApiError, isSilent } from "./api.ts";
import { setLang } from "./lang.svelte.ts";
import type { Mode } from "./types.ts";

const onSignedOut = vi.fn();
const onStaleToken = vi.fn();
const api = (routes: Routes, mode: Mode = "local") => new Api({ mode, token: "secret", transport: fakeTransport(routes), onSignedOut, onStaleToken });
const failure = (promise: Promise<unknown>) => promise.then(() => { throw new Error("it did not fail"); }, (error: unknown) => error as ApiError);

beforeEach(() => {
  setLang("en");
  vi.useFakeTimers();
});
afterEach(() => vi.useRealTimers());

test("a request carries the token and the body, a GET has no body", async () => {
  const transport = vi.fn<typeof fetch>(async () => json({ ok: true }));
  const client = new Api({ mode: "local", token: "secret", transport, onSignedOut, onStaleToken });
  await client.post("/api/action", { action: "pause" });
  await client.get("/api/state");
  expect(transport.mock.calls[0]![1]).toMatchObject({ method: "POST", body: '{"action":"pause"}', headers: { "X-Aiflow-Token": "secret" } });
  expect(transport.mock.calls[1]![1]).not.toHaveProperty("body");
});

test("401 is a lost sign-in on the server and a plain error on the local panel", async () => {
  const routes = { "GET /api/state": () => json({ error: "no" }, 401) };
  expect(isSilent(await failure(api(routes, "server").state()))).toBe(true);
  expect(onSignedOut).toHaveBeenCalledOnce();
  expect(isSilent(await failure(api(routes).state()))).toBe(false);
});

test("403 is a stale token on the local panel and a plain error on the server", async () => {
  const routes = { "GET /api/state": () => json({ message: "not in the group" }, 403) };
  expect(isSilent(await failure(api(routes).state()))).toBe(true);
  expect(onStaleToken).toHaveBeenCalledOnce();
  const error = await failure(api(routes, "server").state());
  expect(error).toMatchObject({ message: "not in the group", status: 403, silent: false });
});

test.each([
  ["message", json({ message: "Busy", error: "x" }, 409), "Busy"],
  ["error", json({ error: "no such task" }, 404), "no such task"],
  ["not JSON", new Response("<h1>oops</h1>", { status: 502, statusText: "Bad Gateway" }), "Bad Gateway"],
  ["nothing", new Response("", { status: 500 }), "500"],
])("the text of an error: %s", async (_, response, text) => {
  expect((await failure(api({ "GET /api/x": () => response }).get("/api/x"))).message).toBe(text);
});

test("a good answer that is not JSON is an empty one", async () => {
  expect(await api({ "POST /api/logout": () => new Response("bye") }).post("/api/logout")).toEqual({});
});

/** An action on the server whose command goes through `steps`, one for each poll. */
function command(steps: (object | Error)[]) {
  const queued = vi.fn();
  const client = api({
    "POST /api/action": () => json({ queued: true, command: "c 1" }, 202),
    "GET /api/commands/c%201": () => {
      const step = steps.shift()!;
      if (step instanceof Error) throw step;
      return step;
    },
  }, "server");
  return { queued, result: client.action({ action: "pause" }, queued) };
}

test("a queued command: delivered, a lost connection in the middle, done", async () => {
  const { queued, result } = command([{ status: "queued" }, new TypeError("network"), { status: "delivered" }, { status: "done", result: { ok: true, data: { undo: "u1" } } }]);
  await vi.advanceTimersByTimeAsync(0);
  expect(queued).toHaveBeenCalledOnce();
  expect(toasts.text).toBe("Command queued");
  await vi.advanceTimersByTimeAsync(6000);
  expect(toasts.text).toBe("Command delivered");
  await vi.advanceTimersByTimeAsync(2000);
  expect(await result).toEqual({ undo: "u1" });
});

test.each([
  ["failed", { status: "failed", result: { error: "no git" } }, "no git"],
  ["done with a refusal", { status: "done", result: { ok: false, data: { message: "Too late" } } }, "Too late"],
  ["failed without a word", { status: "failed" }, "the command failed"],
  ["expired", { status: "expired" }, "the node did not pick up the command"],
])("a command that %s is an error with its text", async (_, step, text) => {
  const error = failure(command([step]).result);
  await vi.advanceTimersByTimeAsync(2000);
  expect((await error).message).toBe(text);
});

test("an answer with an error ends the wait for the command", async () => {
  const error = failure(command([json({ error: "no such command" }, 404)]).result);
  await vi.advanceTimersByTimeAsync(2000);
  expect((await error).message).toBe("no such command");
});
