import { afterEach, beforeEach, expect, test, vi } from "vitest";
import { fakePanel, json } from "../fixtures/index.ts";
import { followExternalLinks } from "./external-links.ts";
import type { Mode } from "./types.ts";

let stop: () => void;
const asked = vi.fn();
const opened = vi.fn();

function start(answer: () => object = () => ({ ok: true }), mode: Mode = "local"): void {
  const panel = fakePanel({ "POST /api/action": ({ body }) => (asked(body), answer()) }, { mode });
  stop = followExternalLinks(panel);
}

beforeEach(() => {
  asked.mockReset();
  opened.mockReset();
  vi.stubGlobal("open", opened);
  document.body.innerHTML = '<a id="out" href="https://git.test/1" target="_blank"><b>PR</b></a><a id="in" href="#tasks">x</a><a id="mail" href="mailto:a@b.test" target="_blank">m</a>';
});
afterEach(() => {
  stop();
  vi.unstubAllGlobals();
  document.body.innerHTML = "";
});

/** True: the browser would follow the link itself. */
const click = (selector: string, init: MouseEventInit = {}) => document.querySelector(selector)!.dispatchEvent(new MouseEvent("click", { bubbles: true, cancelable: true, ...init }));
const settle = () => new Promise((resolve) => setTimeout(resolve));

test("a plain click asks the service to open the link", async () => {
  start();
  expect(click("#out b")).toBe(false);
  await settle();
  expect(asked).toHaveBeenCalledExactlyOnceWith({ action: "open_url", value: "https://git.test/1" });
  expect(opened).not.toHaveBeenCalled();
});

test("other links and clicks with a key are the browser's", () => {
  start();
  expect([click("#in"), click("#mail"), click("#out", { ctrlKey: true }), click("#out", { shiftKey: true }), click("#out", { button: 1 })]).toEqual(Array(5).fill(true));
  expect(asked).not.toHaveBeenCalled();
});

test("when the service cannot open it, a new tab does; a stale token opens nothing", async () => {
  start(() => json({ error: "no browser" }, 500));
  click("#out");
  await settle();
  expect(opened).toHaveBeenCalledExactlyOnceWith("https://git.test/1", "_blank", "noopener");
  stop();
  opened.mockReset();
  sessionStorage.setItem("aiflow-reloaded", "token");
  start(() => json({}, 403));
  click("#out");
  await settle();
  expect(opened).not.toHaveBeenCalled();
});

test("the server leaves the links alone", () => {
  start(undefined, "server");
  expect(click("#out")).toBe(true);
  expect(asked).not.toHaveBeenCalled();
});
