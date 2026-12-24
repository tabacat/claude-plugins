import { cleanup, fireEvent, render, screen } from "@testing-library/svelte";
import { tick } from "svelte";
import { afterEach, beforeEach, describe, expect, test, vi } from "vitest";
import { fakePanel, fixture, json, type Routes } from "../fixtures/index.ts";
import { addScrim } from "../kit/scrims.svelte.ts";
import { setLang } from "../lib/lang.svelte.ts";
import type { Panel, PanelOptions } from "../lib/panel.svelte.ts";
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
  vi.unstubAllGlobals();
  vi.useRealTimers();
});

async function open(routes: Routes = {}, options: Partial<PanelOptions> = {}): Promise<Panel> {
  const panel = fakePanel({ "GET /api/state": () => fixture("board", options.mode), ...routes }, options);
  render(Frame, { panel });
  await vi.advanceTimersByTimeAsync(0);
  return panel;
}
const tabs = () => screen.getAllByRole("tab").map((tab) => tab.firstChild!.textContent!.trim());
const press = (name: string | RegExp) => fireEvent.click(screen.getByRole("button", { name }));

test("each mode has its tabs, and arrows move between them", async () => {
  await open();
  expect(tabs()).toEqual(["Tasks", "Usage", "Statistics", "Events", "Settings"]);
  const first = screen.getByRole("tab", { name: /Tasks/ });
  first.focus();
  await fireEvent.keyDown(first, { key: "ArrowLeft" });
  expect(document.activeElement).toBe(screen.getByRole("tab", { name: "Settings" }));
  expect(screen.getByRole("tab", { selected: true }).textContent).toContain("Settings");
  cleanup();
  await open({}, { mode: "server" });
  expect(tabs()).toEqual(["Tasks", "Usage", "Events", "Nodes", "Audit log", "Settings"]);
});

test("a tab that was open keeps its page when another one shows", async () => {
  const { ui } = await open();
  ui.showTab("events");
  await tick();
  const events = document.getElementById("panel-events");
  ui.showTab("tasks");
  await tick();
  expect(document.getElementById("panel-events")).toBe(events);
  expect(events!.hidden).toBe(true);
  expect(document.getElementById("panel-usage")).toBeNull();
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

describe("states without a board", () => {
  test("the first load fails, then the board comes", async () => {
    let works = false;
    await open({ "GET /api/state": () => { if (!works) throw new TypeError("network"); return fixture("board"); } });
    expect(screen.getByRole("alert").textContent).toContain("The service does not respond.");
    expect(screen.getAllByText("The aiflow service does not answer")).toHaveLength(2);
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
    await open({ "GET /api/state": () => state });
    expect(screen.getAllByRole("button", { name: "Add project" })).toHaveLength(2);
    expect(screen.getByText(/No projects — no tasks either/)).toBeTruthy();
    cleanup();
    state.service = false;
    await open({ "GET /api/state": () => state });
    expect(screen.queryByRole("button", { name: "Add project" })).toBeNull();
  });
});

describe("right column", () => {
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
    await fireEvent.click(document.getElementById("steps")!);
    expect(ui.drawer).toBe(true);
    await fireEvent.click(document.getElementById("panel-tasks")!);
    expect(ui.drawer).toBe(false);
  });

  test("Escape in a console belongs to the session", async () => {
    resize(1200);
    const { ui } = await open();
    Object.assign(ui, { drawer: true, console: true, consoles: 1 });
    await tick();
    await fireEvent.keyDown(document.querySelector("[data-console]")!, { key: "Escape" });
    expect(ui.drawer).toBe(true);
  });

  test("the strip opens the column again, its steps button also leaves the console", async () => {
    const { ui } = await open();
    Object.assign(ui, { console: true, consoles: 1 });
    await tick();
    await press("Collapse the column");
    await press(/^Current steps: \d+ · waiting for you: \d+$/);
    expect(ui).toMatchObject({ rail: false, console: false });
  });

  test("a saved width follows the window, and comes back with it", async () => {
    localStorage.setItem("aiflow.sideW", '{"steps":900}');
    await open();
    const width = () => document.querySelector<HTMLElement>(".page")!.style.getPropertyValue("--steps-w");
    expect(width()).toBe("900px");
    resize(1440);
    await tick();
    expect(width()).toBe("768px");
    resize(1920);
    await tick();
    expect(width()).toBe("900px");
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

test("the title bar and the scrollbar of the page are dark while a window is open", async () => {
  const desktop = { setTitleBar: vi.fn() };
  await open({}, { desktop });
  const page = document.querySelector<HTMLElement>(".page")!;
  Object.assign(page.style, { backgroundColor: "rgb(255, 255, 255)", color: "rgb(0, 0, 0)" });
  const layer = () => Object.assign(document.createElement("div"), { style: "background-color: rgba(0, 0, 0, 0.6)" });
  const scrollbar = () => document.documentElement.style.getPropertyValue("scrollbar-color");
  const colors = () => desktop.setTitleBar.mock.lastCall![0].color;

  const removeFirst = addScrim(document.body.appendChild(layer()));
  await tick();
  expect(colors()).toBe("#666666");
  expect(scrollbar()).toContain("60%");
  const removeSecond = addScrim(document.body.appendChild(layer()));
  await tick();
  expect(colors()).toBe("#292929");
  removeSecond();
  removeFirst();
  await tick();
  expect(colors()).toBe("#FFFFFF");
  expect(scrollbar()).toBe("");
});
