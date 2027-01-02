import { cleanup, fireEvent, render, screen, within } from "@testing-library/svelte";
import { tick } from "svelte";
import { afterEach, beforeEach, describe, expect, test, vi } from "vitest";
import { fakeActions, fakePanel, fixture, json, type Routes } from "../fixtures/index.ts";
import { FakePush, SERVER_KEY } from "../fixtures/push.ts";
import { settingsRoutes } from "../fixtures/settings.ts";
import type { DockNode } from "../kit/dock.ts";
import { addScrim } from "../kit/scrims.svelte.ts";
import { setLang } from "../lib/lang.svelte.ts";
import type { Panel, PanelOptions } from "../lib/panel.svelte.ts";
import type { NodeLink } from "../lib/types.ts";
import { makeProject, makeState, makeTask } from "../sections/board/testing.ts";
import Frame from "./Frame.svelte";

function resize(width: number): void {
  vi.stubGlobal("innerWidth", width);
  window.dispatchEvent(new Event("resize"));
}

beforeEach(() => {
  vi.useFakeTimers();
  setLang("en");
  localStorage.clear();
  history.replaceState(null, "", "/");
  vi.stubGlobal("matchMedia", () => ({ addEventListener: () => undefined, removeEventListener: () => undefined }));
  vi.stubGlobal("ResizeObserver", class { observe() {} unobserve() {} disconnect() {} }); // jsdom has none
  resize(1920);
});
afterEach(() => {
  cleanup();
  document.documentElement.removeAttribute("data-phone");
  vi.unstubAllGlobals();
  vi.useRealTimers();
});

async function open(routes: Routes = {}, options: Partial<PanelOptions> = {}): Promise<Panel> {
  const panel = fakePanel({ "GET /api/state": () => fixture("board", options.mode), ...routes }, options);
  render(Frame, { panel });
  await vi.advanceTimersByTimeAsync(0);
  return panel;
}
const sections = () => within(screen.getByRole("tablist", { name: "Panel sections" }));
const tabs = () => sections().getAllByRole("tab").map((tab) => tab.firstChild!.textContent!.trim());
const press = (name: string | RegExp) => fireEvent.click(screen.getByRole("button", { name }));
/** The panels on screen. */
const shown = () => ["projects", "tabs", "steps", "board"].filter((id) => document.getElementById(`dock-${id}`)?.hidden === false);

test("each mode has its tabs, and arrows move between them", async () => {
  await open();
  expect(tabs()).toEqual(["Usage", "Statistics", "Events", "Settings"]);
  const first = sections().getByRole("tab", { name: "Usage" });
  first.focus();
  await fireEvent.keyDown(first, { key: "ArrowLeft" });
  expect(document.activeElement).toBe(sections().getByRole("tab", { name: "Settings" }));
  expect(sections().getByRole("tab", { selected: true }).textContent).toContain("Settings");
  cleanup();
  await open({}, { mode: "server" });
  expect(tabs()).toEqual(["Usage", "Events", "Nodes", "Audit log", "Settings"]);
});

test("the permission at a limit is given below the projects, and the new state comes at once", async () => {
  const held = fixture("board");
  held.limits!.holds = [{ provider: "claude", name: "Claude", at: held.now, waiting: 1, windows: [{ id: "week", used_percent: 85, threshold_percent: 80, resets_at: held.now }] }];
  let sent: unknown;
  const routes: Routes = {
    "GET /api/state": () => (sent ? fixture("board") : held),
    ...fakeActions({ allow_limit: (request) => ((sent = request), { ok: true }) }),
  };
  await open(routes);
  press("Allow the work");
  await vi.advanceTimersByTimeAsync(0);
  expect(sent).toEqual({ action: "allow_limit", provider: "claude", windows: ["week"] });
  expect(screen.queryByRole("button", { name: "Allow the work" })).toBeNull();
});

test("on the server the permission goes to the computer that waits, and its answer is shown before the next snapshot", async () => {
  const held = fixture("board", "server");
  const [office, laptop] = held.node_limits!;
  for (const told of [office!, laptop!])
    told.limits.holds = [{ provider: "claude", name: "Claude", at: held.now, waiting: 1, windows: [{ id: "week", used_percent: 85, threshold_percent: 80, resets_at: held.now }] }];
  const sent: Record<string, unknown>[] = [];
  await open({ "GET /api/state": () => held, ...fakeActions({ allow_limit: () => ({ ok: true, limits: { ...office!.limits, holds: [] } }) }, sent) }, { mode: "server" });
  await fireEvent.click(within(screen.getByRole("region", { name: "Claude (office): paused at the limit" })).getByRole("button"));
  await vi.advanceTimersByTimeAsync(0);
  expect(sent).toEqual([{ action: "allow_limit", provider: "claude", windows: ["week"], project: office!.project }]);
  expect(screen.getAllByRole("button", { name: "Allow the work" })).toHaveLength(1);
  expect(screen.getByRole("region", { name: "Claude (laptop): paused at the limit" })).toBeTruthy();
});

test("a tab that was open keeps its page when another one shows", async () => {
  const { ui } = await open();
  ui.showTab("events");
  await tick();
  const events = document.getElementById("dock-page%3Aevents");
  expect(events?.hidden).toBe(false);
  ui.showPanel("tabs");
  await tick();
  expect(document.getElementById("dock-page%3Aevents")).toBe(events);
  expect(events!.hidden).toBe(true);
  expect(document.getElementById("dock-page%3Ausage")).toBeNull();
});

describe("the tabs of the plugins", () => {
  const plugin = (id: string, name: string) => ({ id, name, version: "1.0.0", state: "starting", tab: {} });
  const acme = plugin("acme", "Acme Board");
  const zeta = plugin("zeta", "Zeta");
  let list: typeof acme[];
  const routes: Routes = { "GET /api/state": () => ({ ...fixture("board"), app_plugins: list }) };
  const next = async (panel: Panel, ...plugins: typeof acme[]) => {
    list = plugins;
    await panel.store.load();
    await vi.advanceTimersByTimeAsync(0);
  };

  test("one stands before the settings with the name of the plugin, and its page opens as a closable dock tab", async () => {
    list = [acme];
    await open(routes);
    expect(tabs()).toEqual(["Usage", "Statistics", "Events", "Acme Board", "Settings"]);
    await fireEvent.click(sections().getByRole("tab", { name: "Acme Board" }));
    expect(within(document.getElementById("dock-page%3Aplugin%3Aacme")!).getByRole("region", { name: "Acme Board" })).toBeTruthy();
    await fireEvent.click(screen.getAllByRole("button", { name: "Close “Acme Board”" })[0]!);
    expect(document.getElementById("dock-page%3Aplugin%3Aacme")).toBeNull();
  });

  test("its button opens the settings at the plugins, also for the first time", async () => {
    Object.assign(Element.prototype, { getAnimations: () => [], animate: () => undefined, scrollIntoView: () => undefined }); // jsdom has none
    list = [{ ...acme, state: "off" }];
    const panel = await open({ ...settingsRoutes(), ...routes });
    panel.ui.showTab("plugin:acme");
    await tick();
    await press("Plugin settings");
    await vi.advanceTimersByTimeAsync(0);
    expect(panel.ui.tab).toBe("settings");
    expect(screen.getByRole("button", { name: /^Plugins/ }).getAttribute("aria-current")).toBe("true");
    expect(document.activeElement?.id).toBe("settings-plugins-title");
  });

  test("an open page is not moved or made again when the list changes, and goes with its plugin", async () => {
    list = [zeta];
    const panel = await open(routes);
    panel.ui.showTab("plugin:zeta");
    await next(panel, acme, zeta);
    panel.ui.showTab("plugin:acme");
    await tick();
    const pages = () => [...document.querySelectorAll("[id^='dock-page%3Aplugin%3A']")];
    const before = pages();
    expect(before.map(({ id }) => id)).toEqual(["dock-page%3Aplugin%3Azeta", "dock-page%3Aplugin%3Aacme"]);
    await next(panel, zeta, acme);
    expect(pages()).toEqual(before);
    await next(panel, zeta);
    expect(pages()).toEqual([before[0]]);
    expect(panel.ui.tab).toBe("tasks");
  });
});

test("the server has no coordinator and no way to add a project, but a log out", async () => {
  const logout = vi.fn(() => ({}));
  const reload = vi.fn();
  await open({ "POST /api/logout": logout }, { mode: "server", reload });
  expect(screen.queryByRole("button", { name: /Coordinator/ })).toBeNull();
  expect(screen.queryByRole("button", { name: "Add project" })).toBeNull();
  await press("Log out");
  await vi.advanceTimersByTimeAsync(0);
  expect(logout).toHaveBeenCalledOnce();
  expect(reload).toHaveBeenCalledOnce();
});

describe("the status in the header", () => {
  const line = () => within(document.querySelector("header")!).getByRole("status");
  const status = () => line().textContent;
  /** The colour of the line and of its dot. */
  const tone = () => ["ok", "bad", "idle"].filter((name) => line().firstElementChild?.classList.contains(name));
  const linked = (node: NodeLink): Routes => ({ "GET /api/state": () => ({ ...fixture("board"), node }) });
  const origin = "https://hub.example.com";

  test("nothing while all is well and the computer has no server, also on the server itself", async () => {
    await open();
    expect(status()).toBe("");
    cleanup();
    await open({}, { mode: "server" });
    expect(status()).toBe("");
  });

  test.each<[NodeLink, string]>([
    [{ status: "approved", state: "connected" }, "ok"],
    [{ status: "approved", error: true, state: "connected: error: HTTP 502" }, "bad"],
    [{ status: "revoked", state: "revoked by the server" }, "bad"],
    [{ status: "outdated", state: "connect again with a code from the panel of the server" }, "bad"],
    [{ status: "not_joined", state: "not connected" }, "bad"],
  ])("the server of the computer: %o is %s", async (node, expected) => {
    await open(linked({ origin, ...node }));
    expect([status(), tone()]).toEqual([`server hub.example.com · ${node.state}`, [expected]]);
  });

  test("a service that does not answer comes before the server", async () => {
    let works = true;
    await open({ "GET /api/state": () => { if (!works) throw new TypeError("network"); return { ...fixture("board"), node: { origin, status: "approved" } }; } });
    works = false;
    await vi.advanceTimersByTimeAsync(5000);
    expect(status()).toMatch(/^the service does not respond · data as of /);
    expect(tone()).toEqual(["bad"]);
  });
});

describe("the notifications of the server", () => {
  const device = { id: "d1", events: ["question"], projects: null, last_error: null };
  const routes = (): Routes => ({ "GET /api/push": () => ({ public_key: SERVER_KEY }), "POST /api/push/devices/sync": vi.fn(() => device) });

  test("a page that opens tells the server that this browser is in use", async () => {
    const served = routes();
    await open(served, { mode: "server", push: FakePush.subscribed() });
    expect(served["POST /api/push/devices/sync"]).toHaveBeenCalledOnce();
    cleanup();
    await open(served, { push: FakePush.subscribed() }); // the local panel has none
    expect(served["POST /api/push/devices/sync"]).toHaveBeenCalledOnce();
  });

  test("a log out ends the subscription after the answer of the server, and a failure of the browser does not stop it", async () => {
    const push = FakePush.subscribed();
    const reload = vi.fn();
    let works = false;
    await open({ ...routes(), "POST /api/logout": () => (works ? {} : json({ error: "busy" }, 500)) }, { mode: "server", reload, push });
    await press("Log out");
    await vi.advanceTimersByTimeAsync(0);
    expect(push.subscription).not.toBeNull();
    expect(reload).not.toHaveBeenCalled();

    works = true;
    await press("Log out");
    await vi.advanceTimersByTimeAsync(0);
    expect(push.subscription).toBeNull();
    expect(reload).toHaveBeenCalledOnce();

    push.sticks = true;
    await press("Log out");
    await vi.advanceTimersByTimeAsync(0);
    expect(reload).toHaveBeenCalledTimes(2);
  });
});

describe("states without a board", () => {
  test("the first load fails, then the board comes", async () => {
    let works = false;
    const { ui } = await open({ "GET /api/state": () => { if (!works) throw new TypeError("network"); return fixture("board"); } });
    ui.showPanel("board");
    await tick();
    expect(screen.getByRole("alert").textContent).toContain("The service does not respond.");
    expect(screen.getAllByText("The Takt service does not answer")).toHaveLength(2);
    works = true;
    await press("Retry now");
    await vi.advanceTimersByTimeAsync(0);
    expect(screen.queryByRole("alert")).toBeNull();
    expect(screen.getAllByText("shop-api").length).toBeGreaterThan(0);
  });

  test("a lost connection keeps the data and counts down to the next try outside of the alert", async () => {
    let works = true;
    await open({ "GET /api/state": () => { if (!works) throw new TypeError("network"); return fixture("board"); } });
    works = false;
    await vi.advanceTimersByTimeAsync(5000);
    const alert = screen.getByRole("alert").textContent;
    expect(alert).toContain("Below is the data as of");
    expect(screen.getByText("next try in 1 s.")).toBeTruthy();
    await vi.advanceTimersByTimeAsync(3000); // the third try in a row has failed
    expect(screen.getByText("next try in 5 s.")).toBeTruthy();
    await vi.advanceTimersByTimeAsync(2000);
    expect(screen.getByText("next try in 3 s.")).toBeTruthy();
    expect(screen.getByRole("alert").textContent).toBe(alert);
    expect(screen.getAllByText("shop-api").length).toBeGreaterThan(0);
  });

  test("an error of the backend is shown in its own words", async () => {
    await open({ "GET /api/state": () => json({ error: "the queue is locked" }, 500) });
    expect(screen.getByRole("alert").textContent).toContain("the queue is locked");
  });

  test("no projects: the way to add one only with the service", async () => {
    const state = fixture("noprojects");
    const { ui } = await open({ "GET /api/state": () => state });
    ui.showPanel("board");
    await tick();
    expect(screen.getAllByRole("button", { name: "Add project" })).toHaveLength(2);
    expect(screen.getByText(/No projects — no tasks either/)).toBeTruthy();
    cleanup();
    state.service = false;
    const second = await open({ "GET /api/state": () => state });
    second.ui.showPanel("board");
    await tick();
    expect(screen.queryByRole("button", { name: "Add project" })).toBeNull();
  });
});

describe("the panels", () => {
  const saved = () => localStorage.getItem("takt.dock");

  test("a layout survives a reload, also on the server", async () => {
    const { ui } = await open();
    expect(shown()).toEqual(["projects", "tabs", "steps"]);
    expect(saved()).toBeNull(); // the user has not changed anything
    await fireEvent.contextMenu(screen.getByRole("tab", { name: /^Tasks/ }));
    await fireEvent.click(screen.getByRole("menuitem", { name: "Bottom, full width" }));
    await tick();
    expect(shown()).toEqual(["projects", "tabs", "steps", "board"]);
    cleanup();
    const next = await open();
    expect(next.ui.layout).toEqual(ui.layout);
    expect(shown()).toEqual(["projects", "tabs", "steps", "board"]);
    cleanup();
    await open({}, { mode: "server" });
    expect(shown()).toEqual(["projects", "tabs", "steps", "board"]);
  });

  test("a layout of an earlier server without the tabs: they come to the steps", async () => {
    const layout: DockNode = { kind: "split", dir: "row", items: [{ kind: "stack", panels: ["steps", "board"], active: "steps" }, { kind: "stack", panels: ["projects"], active: "projects" }] };
    localStorage.setItem("takt.dock", JSON.stringify({ v: 2, layout }));
    const { ui } = await open({}, { mode: "server" });
    expect(shown()).toEqual(["projects", "steps"]);
    expect(ui.layout).toMatchObject({ items: [{ panels: ["steps", "board", "tabs"], active: "steps" }, { panels: ["projects"] }] });
  });

  test("the expanded tabs maximize and come back to their own; the saved layout stays", async () => {
    const layout: DockNode = { kind: "split", dir: "row", items: [
      { kind: "stack", panels: ["projects"], active: "projects" },
      { kind: "stack", panels: ["tabs"], active: "tabs" },
      { kind: "stack", panels: ["steps", "board"], active: "steps", size: 480 },
    ] };
    localStorage.setItem("takt.dock", JSON.stringify({ v: 2, layout }));
    const before = saved();
    const { ui } = await open();
    ui.expanded = "tabs";
    await tick();
    expect(shown()).toEqual(["tabs"]);
    expect(saved()).toBe(before);
    await press("Bring the board back");
    expect(shown()).toEqual(["projects", "tabs", "steps"]);
    expect(ui.layout).toEqual(layout);
    expect(saved()).toBe(before);
  });

  test("a tab of the header opens its page from under expanded tabs", async () => {
    const { ui } = await open();
    ui.showPanel("tabs");
    ui.expanded = "tabs";
    await tick();
    await fireEvent.click(sections().getByRole("tab", { name: "Events" }));
    expect(ui.expanded).toBeNull();
    expect(document.getElementById("dock-page%3Aevents")?.hidden).toBe(false);
  });

  test("a narrow window has its own places, and the layout is back in a wide one", async () => {
    const { ui } = await open();
    await fireEvent.contextMenu(screen.getByRole("tab", { name: /^Projects/ }));
    await fireEvent.click(screen.getByRole("menuitem", { name: "Dock right" }));
    const { layout } = ui;
    resize(1200);
    await tick();
    expect(shown()).toEqual(["projects"]);
    expect(screen.queryByRole("button", { name: "Collapse the panel" })).toBeNull();
    resize(1920);
    await tick();
    expect(shown()).toEqual(["projects", "tabs", "steps"]);
    expect(ui.layout).toEqual(layout);
  });
});

describe("the drawer", () => {
  test("the drawer opens with the focus in it; Escape and its cross give the focus back", async () => {
    resize(1200);
    const { ui } = await open();
    const button = screen.getByRole("button", { name: /Current steps · / });
    await fireEvent.click(button);
    await tick();
    expect(document.activeElement?.textContent).toContain("Current steps");
    await fireEvent.keyDown(document.activeElement!, { key: "Escape" });
    expect(ui.drawer).toBe(false);
    expect(document.activeElement).toBe(button);
    await fireEvent.click(button);
    await press("Close the panel");
    expect(ui.drawer).toBe(false);
    expect(document.activeElement).toBe(button);
    await fireEvent.click(button);
    await fireEvent.click(button);
    expect(ui.drawer).toBe(false);
  });

  test("a click beside the drawer closes it, a click in it does not", async () => {
    resize(1200);
    const { ui } = await open();
    ui.drawer = true;
    await tick();
    await fireEvent.click(document.getElementById("dock-steps")!);
    await fireEvent.click(screen.getByRole("tab", { name: /^Sessions/ }));
    expect(shown()).toEqual(["projects", "tabs"]);
    expect(ui.drawer).toBe(true);
    await fireEvent.click(document.getElementById("panel-tasks")!);
    expect(ui.drawer).toBe(false);
  });

  test("Escape in a console belongs to the session", async () => {
    resize(1200);
    localStorage.setItem("takt.consoles", JSON.stringify({ tabs: [{ project: "shop-api", task: "csv-export", sid: "s1", kind: "chat" }], mode: "tabs" }));
    const { ui } = await open({ "GET /api/terminals": () => ({ terminals: [] }), "GET /api/session/*": () => json({ error: "unknown session" }, 404) });
    await vi.advanceTimersByTimeAsync(500); // other windows have half a second to answer
    ui.showPanel("tabs");
    await tick();
    await fireEvent.keyDown(document.querySelector("[data-console]")!, { key: "Escape" });
    expect(ui.drawer).toBe(true);
  });

  test("a saved width follows the window, and comes back with it", async () => {
    localStorage.setItem("takt.sideW", '{"steps":900}');
    resize(1200);
    const { ui } = await open();
    expect(ui.column.size).toBe(900);
    resize(800);
    expect(ui.column.size).toBe(800);
    resize(1200);
    expect(ui.column.size).toBe(900);
  });
});

test("the window of a console has nothing of the page around it", async () => {
  await open({}, { terminal: "7" });
  expect(screen.queryByRole("tablist")).toBeNull();
  expect(screen.queryByText("Projects")).toBeNull();
});

test("the desktop app gets the colours of the title bar as hex and the count of waiting tasks", async () => {
  const desktop = { setTitleBar: vi.fn(), setBadge: vi.fn() };
  vi.spyOn(HTMLCanvasElement.prototype, "getContext").mockReturnValue(null);
  const state = fixture("board");
  for (const project of state.projects) for (const task of project.tasks ?? []) task.needs = null;
  await open({ "GET /api/state": () => state }, { desktop });
  expect(desktop.setTitleBar).toHaveBeenCalledWith({ color: expect.stringMatching(/^#/), symbolColor: expect.stringMatching(/^#/) });
  expect(desktop.setBadge).toHaveBeenLastCalledWith(0, "", "");
});

test("the desktop app gets the projects, the last changed first, and again only when they change", async () => {
  const desktop = { setProjects: vi.fn() };
  const task = (id: string, state_at: string) => makeTask(id, { state_at });
  const state = makeState([
    makeProject({ key: "a", name: "api", tasks: [task("t1", "2026-01-01T00:00:00Z")] }), makeProject({ key: "b", name: "blog", tasks: [task("t2", "2026-01-02T00:00:00Z")] }),
  ]);
  const { store } = await open({ "GET /api/state": () => structuredClone(state) }, { desktop });
  expect(desktop.setProjects).toHaveBeenLastCalledWith([{ key: "b", name: "blog" }, { key: "a", name: "api" }]);
  const reload = async () => { await store.load(); await tick(); };
  state.projects[1]!.tasks![0]!.activity = "writes a test";
  await reload();
  expect(desktop.setProjects).toHaveBeenCalledOnce();
  state.projects[0]!.tasks![0]!.state_at = "2026-01-03T00:00:00Z";
  await reload();
  expect(desktop.setProjects).toHaveBeenLastCalledWith([{ key: "a", name: "api" }, { key: "b", name: "blog" }]);
  state.projects.pop();
  await reload();
  expect(desktop.setProjects).toHaveBeenLastCalledWith([{ key: "a", name: "api" }]);
});

test("the panel of one project has no service and names no projects to the desktop app", async () => {
  const desktop = { setProjects: vi.fn() };
  await open({ "GET /api/state": () => ({ ...makeState([makeProject()]), service: false }) }, { desktop });
  expect(desktop.setProjects).not.toHaveBeenCalled();
});

test("a project that the user picks on the left is an opening, a new state is not", async () => {
  const desktop = { projectOpened: vi.fn() };
  const { store } = await open({ "GET /api/state": () => makeState([makeProject({ key: "a", name: "api" })]) }, { desktop });
  await store.load();
  expect(desktop.projectOpened).not.toHaveBeenCalled();
  await fireEvent.click(document.querySelector("[data-drop-project='a'] .pick, .project-row .pick")!);
  expect(desktop.projectOpened).toHaveBeenCalledExactlyOnceWith("a");
});

test("the title bar is dark while a window is open", async () => {
  const desktop = { setTitleBar: vi.fn() };
  await open({}, { desktop });
  const page = document.querySelector<HTMLElement>(".page")!;
  Object.assign(page.style, { backgroundColor: "rgb(255, 255, 255)", color: "rgb(0, 0, 0)" });
  const layer = () => Object.assign(document.createElement("div"), { style: "background-color: rgba(0, 0, 0, 0.6)" });
  const colors = () => desktop.setTitleBar.mock.lastCall![0].color;

  const removeFirst = addScrim(document.body.appendChild(layer()));
  await tick();
  expect(colors()).toBe("#666666");
  const removeSecond = addScrim(document.body.appendChild(layer()));
  await tick();
  expect(colors()).toBe("#292929");
  removeSecond();
  removeFirst();
  await tick();
  expect(colors()).toBe("#FFFFFF");
});

test("the header renders only the brand mark SVG with Takt label", async () => {
  await open();
  const brand = document.querySelector("header .brand");
  const mark = brand?.querySelector("svg.brand-mark");
  expect(mark).not.toBeNull();
  expect(mark?.getAttribute("viewBox")).toBe("0 0 32 32");
  expect(brand?.querySelector("h1")).toBeNull();
  expect(brand?.getAttribute("role")).toBe("img");
  expect(brand?.getAttribute("title")).toBe("Takt");
  expect(brand?.getAttribute("aria-label")).toBe("Takt");
});

test("header renders tabs, narrow steps toggle, and server log out inside the top bar", async () => {
  resize(1200);
  await open({}, { mode: "server" });
  const header = within(document.querySelector("header")!);
  expect(header.getAllByRole("tab").length).toBeGreaterThan(0);
  expect(header.getByRole("button", { name: /Current steps/ })).toBeTruthy();
  expect(header.getByRole("button", { name: "Log out" })).toBeTruthy();
});
