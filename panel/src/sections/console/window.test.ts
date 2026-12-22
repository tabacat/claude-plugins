import { afterEach, beforeEach, expect, test, vi } from "vitest";
import { getConsoles, type Consoles } from "./consoles.svelte.ts";
import { resetPage, Service, settle, terminal } from "./testing/service.ts";

vi.mock("./terminal/xterm.ts", () => import("./testing/xterm.ts"));

let service: Service;
let consoles: Consoles;
let stop: (() => void) | undefined;
const replace = vi.fn();
const close = vi.fn();

beforeEach(() => {
  resetPage();
  service = new Service({ terminal: "t1" });
  service.terminals = [terminal("t1", "cache-cart-totals"), terminal("t2", "csv-export")];
  replace.mockReset();
  close.mockReset();
  vi.stubGlobal("close", close);
  vi.stubGlobal("location", { ...location, href: "http://localhost/terminal/t1", replace });
});
afterEach(() => {
  stop?.();
  vi.unstubAllGlobals();
  vi.useRealTimers();
});

async function start() {
  consoles = getConsoles(service.panel);
  stop = consoles.start();
  await settle();
}
const out = () => JSON.parse(localStorage.getItem("aiflow.consoles.out") ?? "[]");
const dock = { type: "dock", terminal: "t1", project: "shop-api", task: "cache-cart-totals", kind: "attach", sid: "c-cache-cart-totals-work" };

test("the window shows its console and answers for it", async () => {
  await start();
  expect(consoles.window!.state).toBe("shown");
  expect(consoles.active?.task).toBe("cache-cart-totals");
  expect(service.connections.openSockets).toHaveLength(1);
  expect(out()).toEqual(["t1"]);
  service.connections.receive({ type: "ping", terminal: "t2" });
  service.connections.receive({ type: "ping", terminal: "t1" });
  expect(service.connections.posted).toEqual([{ type: "here", terminal: "t1" }]);
  const focus = vi.spyOn(window, "focus").mockReturnValue();
  service.connections.receive({ type: "focus", terminal: "t1" });
  expect(focus).toHaveBeenCalledOnce();
  expect(localStorage.getItem("aiflow.consoles")).toBeNull(); // the tabs are the panel's
});

test("no such console, and a service that does not answer yet", async () => {
  service.terminals = null;
  await start();
  expect(consoles.window!.state).toBe("offline");
  service.terminals = [];
  await service.tick();
  expect(consoles.window!.state).toBe("missing");
});

test("back to the panel: the window closes when a panel has taken the console", async () => {
  await start();
  consoles.window!.dock();
  const [message] = service.connections.posted;
  expect(message).toEqual({ ...dock, ref: expect.any(String) });
  expect(out()).toEqual([]);
  service.connections.receive({ type: "docked", ref: "of another window", terminal: "t1" });
  expect(close).not.toHaveBeenCalled();
  service.connections.receive({ type: "docked", ref: message!.ref as string, terminal: "t1" });
  expect(close).toHaveBeenCalledOnce();
  expect(service.connections.openSockets).toHaveLength(0);
  window.dispatchEvent(new Event("pagehide"));
  expect(service.closed).toEqual([]); // the console lives on in the panel
  expect(sessionStorage.getItem("aiflow.consoles.dock")).toBeNull();
});

test("without a panel the window becomes one, with this tab shown", async () => {
  await start();
  consoles.window!.dock();
  await settle(1500);
  expect(replace).toHaveBeenCalledWith("/");
  stop!();
  vi.stubGlobal("innerWidth", 800);
  const next = new Service();
  next.terminals = [terminal("t2", "csv-export"), terminal("t1", "cache-cart-totals")];
  expect(sessionStorage.getItem("aiflow.consoles.dock")).toBe("t|shop-api|cache-cart-totals");
  consoles = getConsoles(next.panel);
  stop = consoles.start();
  await settle(500);
  expect(consoles.active?.task).toBe("cache-cart-totals");
  expect(next.panel.ui.drawer).toBe(true); // a narrow window shows the column only in the drawer
  expect(sessionStorage.getItem("aiflow.consoles.dock")).toBeNull();
});

test("a window that the user closes ends its console", async () => {
  await start();
  window.dispatchEvent(new Event("pagehide"));
  expect(service.closed).toEqual(["t1"]);
  expect(service.calls.find((call) => call.route.startsWith("DELETE"))!.keepalive).toBe(true);
  expect(out()).toEqual([]);
});
