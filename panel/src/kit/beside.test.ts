import { afterEach, beforeEach, expect, test, vi } from "vitest";
import { beside } from "./beside.ts";

/** An anchor and a list of the given height; jsdom has no layout, so the sizes are given. */
function open(at: DOMRect, height: number, options: Parameters<typeof beside>[2] = {}) {
  const anchor = document.body.appendChild(document.createElement("button"));
  const list = document.body.appendChild(document.createElement("div"));
  vi.spyOn(anchor, "getBoundingClientRect").mockImplementation(() => at);
  Object.defineProperties(list, {
    offsetWidth: { get: () => 200 },
    offsetHeight: { get: () => Math.min(height, parseFloat(list.style.maxHeight || "Infinity")) },
  });
  const onaway = vi.fn();
  close = beside(() => anchor, onaway, options)(list) as () => void;
  return { style: list.style, onaway, move: (to: DOMRect) => { at = to; vi.advanceTimersByTime(20); } };
}
let close = () => {};

beforeEach(() => {
  vi.useFakeTimers();
  vi.stubGlobal("innerWidth", 1000);
  vi.stubGlobal("innerHeight", 800);
});
afterEach(() => {
  close();
  document.body.replaceChildren();
  vi.unstubAllGlobals();
  vi.useRealTimers();
});

test("a list opens under its button when it fits there, and over it at the bottom of the window", () => {
  const { style, move } = open(new DOMRect(100, 100, 80, 30), 300);
  expect([style.left, style.top, style.bottom]).toEqual(["100px", "134px", "auto"]);
  move(new DOMRect(100, 700, 80, 30)); // the page was scrolled
  expect([style.left, style.top, style.bottom]).toEqual(["100px", "auto", "104px"]);
});

test("without room on both sides the list takes the larger one and is not higher than it", () => {
  const { style } = open(new DOMRect(100, 500, 80, 30), 700);
  expect([style.top, style.bottom, style.maxHeight]).toEqual(["auto", "304px", "488px"]);
});

test("`up` prefers the place over the button, but not without room for it", () => {
  const { style, move } = open(new DOMRect(100, 400, 80, 30), 300, { up: true });
  expect(style.bottom).toBe("404px");
  move(new DOMRect(100, 50, 80, 30));
  expect(style.top).toBe("84px");
});

test("a list never crosses the left and the right edge", () => {
  const { style, move } = open(new DOMRect(950, 100, 40, 30), 300);
  expect(style.left).toBe("792px");
  move(new DOMRect(-20, 100, 40, 30));
  expect(style.left).toBe("8px");
});

test("a list closes when its button is scrolled out of sight", () => {
  let see = (_: boolean) => {};
  vi.stubGlobal("IntersectionObserver", class {
    constructor(tell: (entries: { isIntersecting: boolean }[]) => void) { see = (isIntersecting) => tell([{ isIntersecting }]); }
    observe() {}
    disconnect() {}
  });
  const { onaway } = open(new DOMRect(100, 100, 80, 30), 300);
  see(true);
  expect(onaway).not.toHaveBeenCalled();
  see(false);
  expect(onaway).toHaveBeenCalledOnce();
});
