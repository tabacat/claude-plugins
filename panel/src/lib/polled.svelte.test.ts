import { flushSync } from "svelte";
import { afterEach, beforeEach, expect, test, vi } from "vitest";
import { fakeTransport, json } from "../fixtures/index.ts";
import { Api } from "./api.ts";
import { Polled } from "./polled.svelte.ts";

const MINUTE = 60_000;
let hidden = false;
let asked: string[] = [];
let answer: (url: string) => object | Promise<object>;
let stop = () => {};

beforeEach(() => {
  vi.useFakeTimers();
  hidden = false;
  asked = [];
  answer = (url) => ({ url });
  vi.spyOn(document, "hidden", "get").mockImplementation(() => hidden);
});
afterEach(() => {
  stop();
  vi.useRealTimers();
});

function follow(first: string | null) {
  let path = $state(first);
  let polled!: Polled<{ url: string }>;
  const api = new Api({ mode: "local", token: "t", onSignedOut: () => {}, onStaleToken: () => {}, transport: fakeTransport({
    "GET /data": async ({ url }) => { asked.push(url); return answer(url); },
  }) });
  stop = $effect.root(() => void (polled = new Polled(api, () => path)));
  flushSync();
  return { polled, go: (next: string | null) => { path = next; flushSync(); } };
}
const show = (on: boolean) => { hidden = !on; document.dispatchEvent(new Event("visibilitychange")); };
const settle = (ms = 0) => vi.advanceTimersByTimeAsync(ms);

test("loads at once, then every minute, and stops when the page is not shown", async () => {
  const { polled, go } = follow(null);
  await settle(MINUTE);
  expect(asked).toEqual([]);
  go("/data?a");
  await settle();
  expect(polled.data).toEqual({ url: "/data?a" });
  await settle(MINUTE);
  expect(asked).toHaveLength(2);
  go(null);
  await settle(5 * MINUTE);
  expect(asked).toHaveLength(2);
  expect(polled.data).not.toBeNull();
});

test("a hidden window does not ask; back after a minute it asks at once, back earlier it waits", async () => {
  follow("/data?a");
  await settle();
  show(false);
  await settle(3 * MINUTE);
  expect(asked).toHaveLength(1);
  show(true);
  await settle();
  expect(asked).toHaveLength(2);
  show(false);
  show(true);
  await settle(1000);
  expect(asked).toHaveLength(2);
  await settle(MINUTE);
  expect(asked).toHaveLength(3);
});

test("the answer for a choice that has changed is dropped, the old data stays until the new one", async () => {
  const waiting: Record<string, (value: object) => void> = {};
  const { polled, go } = follow("/data?a");
  await settle();
  answer = (url) => new Promise((resolve) => (waiting[url] = resolve));
  go("/data?b");
  go("/data?c");
  await settle();
  expect(polled.busy).toBe(true);
  waiting["/data?b"]!({ url: "b" });
  await settle();
  expect(polled.data).toEqual({ url: "/data?a" });
  waiting["/data?c"]!({ url: "c" });
  await settle();
  expect(polled.data).toEqual({ url: "c" });
  expect(polled.busy).toBe(false);
});

test("an error keeps the data, and the next answer clears the error", async () => {
  const { polled } = follow("/data?a");
  await settle();
  answer = () => json({ error: "locked" }, 500);
  await settle(MINUTE);
  expect(polled.error).toBe("locked");
  expect(polled.data).toEqual({ url: "/data?a" });
  answer = () => ({ url: "new" });
  await settle(MINUTE);
  expect(polled.error).toBeNull();
  expect(polled.data).toEqual({ url: "new" });
});
