import { cleanup, fireEvent, render, screen, within } from "@testing-library/svelte";
import { tick } from "svelte";
import { afterEach, beforeEach, describe, expect, test, vi } from "vitest";
import Frame from "../../frame/Frame.svelte";
import { bodyId, titleId } from "../../kit/Dock.svelte";
import { setLang } from "../../lib/lang.svelte.ts";
import type { PanelOptions } from "../../lib/panel.svelte.ts";
import type { ServeProcess } from "../../lib/types.ts";
import { openSession } from "../console/index.ts";
import { event, history, resetPage, Service, settle } from "../console/testing/service.ts";
import { addressOf, canShow, findLink, pick } from "./address.ts";

vi.mock("../console/terminal/xterm.ts", () => import("../console/testing/xterm.ts"));

const SHOP = "shop-api";
const DESIGNER = "dark-mode";
const WORKER = "cache-cart-totals";
const PLAIN = "csv-export";
const process = (name: string, port: number, more: Partial<ServeProcess> = {}): ServeProcess =>
  ({ name, port, url: `http://127.0.0.1:${port}/`, alive: true, status: "running", at: "2026-01-01T10:00:00Z", ...more });

let service: Service;
/** Whether each process answers on its port. */
let answers: (name: string) => boolean;

beforeEach(() => {
  resetPage();
  setLang("en");
  Element.prototype.scrollIntoView = () => undefined; // jsdom has no layout
  answers = () => true;
  service = make();
});
afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
  vi.useRealTimers();
});

function make(options: Partial<PanelOptions> = {}): Service {
  const made = new Service(options);
  const designer = made.task(DESIGNER);
  designer.session!.role = "designer";
  for (const item of made.items(DESIGNER)) if (item.key === "work") item.role = "designer";
  designer.serve = [process("preview", 5173)];
  made.task(WORKER).serve = [process("web", 3000)];
  for (const task of [DESIGNER, WORKER, PLAIN]) made.histories[`c-${task}-work`] = history([]);
  made.action = ({ action, name, id }) => {
    if (action === "serve_ready") return { ready: answers(String(name)) };
    return action === "open_session" ? { kind: "chat", sid: `c-${id}-work`, role: id === DESIGNER ? "designer" : "worker" } : {};
  };
  return made;
}

/** The page with the chats of these tasks in the tabs; the last one that was on screen shows again. */
async function open(tasks = [WORKER, DESIGNER, PLAIN], active: string | null = WORKER): Promise<void> {
  const tabs = tasks.map((task) => ({ project: SHOP, task, sid: `c-${task}-work`, kind: "chat", role: task === DESIGNER ? "designer" : "worker" }));
  localStorage.setItem("takt.consoles", JSON.stringify({ tabs, active: active && `t|${SHOP}|${active}`, mode: "tabs" }));
  render(Frame, { panel: service.panel });
  await settle(20);
}
/** The page loads again: what is in localStorage stays. */
async function reload(more: (next: Service) => void = () => undefined): Promise<void> {
  cleanup();
  service = make();
  more(service);
  render(Frame, { panel: service.panel });
  await settle(20);
}

const width = async (value: number) => {
  vi.stubGlobal("innerWidth", value);
  window.dispatchEvent(new Event("resize"));
  await settle();
};
const press = async (name: string | RegExp) => {
  await fireEvent.click(screen.getByRole("button", { name }));
  await settle(20);
};
const goTo = async (task: string) => {
  await fireEvent.click(within(screen.getByRole("tablist", { name: "Consoles" })).getByRole("tab", { name: new RegExp(task) }));
  await settle(20);
};
const toggle = () => screen.queryByRole("button", { name: "Preview" });
const pane = () => screen.queryByRole("region", { name: "Interface preview" });
const frames = () => [...document.querySelectorAll("iframe")];
const shownFrame = () => frames().find((frame) => !frame.hidden)?.getAttribute("src") ?? null;
const asked = () => service.actions.filter((body) => body.action === "serve_ready").length;
const bodyOf = (task: string) => document.getElementById(bodyId(`console:t|${SHOP}|${task}`))!;

describe("the address", () => {
  test("only the origin of the process is shown, and always on localhost", () => {
    const preview = process("preview", 5173, { url: "http://127.0.0.1:5173/app/?a=1" });
    expect(addressOf(preview, "")).toBe("http://localhost:5173/app/?a=1");
    expect(addressOf(preview, "/cart?x=1#top")).toBe("http://localhost:5173/cart?x=1#top");
    for (const foreign of ["https://evil.example/", "//evil.example/x", "http://localhost:9999/", "javascript:alert(1)", "http://"])
      expect(addressOf(preview, foreign)).toBe("http://localhost:5173/app/?a=1");
    expect(addressOf(process("a", 4000, { url: "http://u:p@localhost:4000/" }), "")).toBe("http://localhost:4000/");
  });

  test("a process with another host shows by its port, and one without a port has no preview", () => {
    expect(addressOf(process("a", 4000, { url: "https://evil.example/" }), "/x")).toBe("http://localhost:4000/x");
    expect(canShow(process("a", 0, { url: "https://evil.example/", port: null }))).toBe(false);
    expect(canShow(process("a", 0, { url: null, port: null }))).toBe(false);
  });

  test("a link counts when its port is that of a running process, whichever local name it has", () => {
    const list = [process("web", 3000), process("preview", 5173, { url: null }), process("old", 4000, { alive: false })];
    expect(findLink(list, "http://127.0.0.1:5173/cart?a=1#x")).toEqual({ name: "preview", path: "/cart?a=1#x" });
    expect(findLink(list, "http://localhost:3000")).toEqual({ name: "web", path: "/" });
    for (const other of ["http://localhost:4000/", "http://localhost:3001/", "https://localhost:3000/", "http://example.com:3000/", "nothing"])
      expect(findLink(list, other)).toBeNull();
  });

  test("the process: the chosen one, else `preview`, else the first that runs", () => {
    const list = [process("old", 1, { alive: false }), process("web", 2), process("preview", 3)];
    expect(pick(list, "web")?.name).toBe("web");
    expect(pick(list, "gone")?.name).toBe("preview");
    expect(pick(list.slice(0, 2), undefined)?.name).toBe("web");
    expect(pick([], undefined)).toBeUndefined();
  });
});

describe("when it opens", () => {
  test("the button of the tab opens it in the place of the board, and closes it", async () => {
    await open();
    expect(pane()).toBeNull();
    expect(toggle()!.getAttribute("aria-pressed")).toBe("false");
    await press("Preview");
    expect(shownFrame()).toBe("http://localhost:3000/");
    expect(pane()).not.toBeNull();
    expect(toggle()!.getAttribute("aria-pressed")).toBe("true");
    await press("Preview");
    expect(pane()).toBeNull();
  });

  test("a task without a process has no button, and neither has the coordinator", async () => {
    await open([PLAIN], PLAIN);
    expect(toggle()).toBeNull();
    service.task(PLAIN).serve = [process("web", 3000, { alive: false })];
    await service.tick();
    expect(toggle()).toBeNull();
    service.action = () => ({ kind: "chat", sid: "home", role: "coordinator" });
    await press("Coordinator");
    expect(toggle()).toBeNull();
  });

  test("the chat of the designer opens it, the chat of another role does not", async () => {
    await open([WORKER, DESIGNER], null);
    await goTo(WORKER);
    expect(pane()).toBeNull();
    await goTo(DESIGNER);
    expect(shownFrame()).toBe("http://localhost:5173/");
    cleanup();
    localStorage.clear();
    service = make();
    render(Frame, { panel: service.panel });
    await settle();
    openSession(service.panel, SHOP, DESIGNER); // from the board
    await settle(20);
    expect(shownFrame()).toBe("http://localhost:5173/");
  });

  test("a preview that the user collapsed stays closed for the chat of the designer, also after a reload", async () => {
    await open();
    await goTo(DESIGNER);
    await press("Collapse the preview");
    await goTo(WORKER);
    await goTo(DESIGNER);
    expect(pane()).toBeNull();
    await reload();
    await goTo(DESIGNER);
    expect(pane()).toBeNull();
    await press("Preview");
    expect(pane()).not.toBeNull();
  });

  test("interactive sessions (kind: session and interactive: true) auto-open on tab select and respect collapse", async () => {
    service.task(WORKER).kind = "session";
    await open([WORKER, PLAIN], null);
    await goTo(WORKER);
    expect(shownFrame()).toBe("http://localhost:3000/");
    await press("Collapse the preview");
    await goTo(PLAIN);
    await goTo(WORKER);
    expect(pane()).toBeNull();

    cleanup();
    localStorage.clear();
    service = make();
    service.task(WORKER).interactive = true;
    await open([WORKER, PLAIN], null);
    await goTo(WORKER);
    expect(shownFrame()).toBe("http://localhost:3000/");
  });

  test("a process that starts while a non-interactive chat is open brings only the button", async () => {
    const { serve } = service.task(WORKER);
    service.task(WORKER).serve = [];
    await open([WORKER], WORKER);
    await goTo(WORKER);
    expect(toggle()).toBeNull();
    service.task(WORKER).serve = serve;
    await service.tick();
    expect(toggle()!.getAttribute("aria-pressed")).toBe("false");
    expect(pane()).toBeNull();
    expect(asked()).toBe(0);
  });

  test.each([
    ["designer", (s: Service) => { s.task(DESIGNER).serve = []; return DESIGNER; }, () => [process("preview", 5173)], "http://localhost:5173/"],
    ["kind: session", (s: Service) => { s.task(WORKER).kind = "session"; s.task(WORKER).serve = []; return WORKER; }, () => [process("web", 3000)], "http://localhost:3000/"],
    ["interactive: true", (s: Service) => { s.task(WORKER).interactive = true; s.task(WORKER).serve = []; return WORKER; }, () => [process("web", 3000)], "http://localhost:3000/"],
  ])("a process that starts while a %s chat is open auto-opens the preview", async (_, setup, nextServe, expected) => {
    const taskId = setup(service);
    await open([taskId], taskId);
    expect(toggle()).toBeNull();
    expect(pane()).toBeNull();
    service.task(taskId).serve = nextServe();
    await service.tick();
    await settle(20);
    expect(toggle()!.getAttribute("aria-pressed")).toBe("true");
    expect(shownFrame()).toBe(expected);
  });

  test("a live process start does not auto-open when collapsed, detached, on another header tab, expanded, or on initial load", async () => {
    // Initial load: restored active designer tab does not auto-open on first state
    await open([DESIGNER], DESIGNER);
    expect(pane()).toBeNull();

    // Collapsed: stays closed after process stops and starts again
    await goTo(DESIGNER);
    expect(pane()).not.toBeNull();
    await press("Collapse the preview");
    service.task(DESIGNER).serve = [];
    await service.tick();
    service.task(DESIGNER).serve = [process("preview", 5173)];
    await service.tick();
    await settle(20);
    expect(pane()).toBeNull();

    // Detached (/preview window): stays closed on 0 -> running
    cleanup();
    localStorage.clear();
    service = make();
    service.task(DESIGNER).serve = [];
    await open([DESIGNER], DESIGNER);
    service.connections.receive({ type: "here", project: SHOP, task: DESIGNER });
    await settle();
    service.task(DESIGNER).serve = [process("preview", 5173)];
    await service.tick();
    await settle(20);
    expect(pane()).toBeNull();

    // Another header tab (ui.tab !== "tasks"): stays closed on 0 -> running
    cleanup();
    localStorage.clear();
    service = make();
    service.task(WORKER).kind = "session";
    service.task(WORKER).serve = [];
    await open([WORKER], WORKER);
    await fireEvent.click(screen.getByRole("tab", { name: "Usage" }));
    await settle(20);
    service.task(WORKER).serve = [process("web", 3000)];
    await service.tick();
    await settle(20);
    expect(pane()).toBeNull();

    // Expanded wide console (ui.expanded !== null): stays closed on 0 -> running
    cleanup();
    localStorage.clear();
    service = make();
    service.task(WORKER).interactive = true;
    service.task(WORKER).serve = [];
    await open([WORKER], WORKER);
    await press("Expand the console over the board");
    service.task(WORKER).serve = [process("web", 3000)];
    await service.tick();
    await settle(20);
    expect(pane()).toBeNull();
  });

  test("after a reload the open preview is back with its tab, and what belongs to a task that is gone is dropped", async () => {
    await open();
    await press("Preview");
    await reload();
    expect(shownFrame()).toBe("http://localhost:3000/");
    await reload((next) => (next.task(WORKER).serve = []));
    expect(pane()).toBeNull();
    await reload((next) => {
      const project = next.state.projects.find((one) => one.key === SHOP)!;
      project.tasks = project.tasks!.filter((task) => task.id !== WORKER);
    });
    expect(localStorage.getItem("takt.preview")).toBe("[]");
  });

  test("the server has no preview", async () => {
    service = make({ mode: "server" });
    localStorage.setItem("takt.preview", JSON.stringify([{ project: SHOP, task: WORKER, open: true }]));
    render(Frame, { panel: service.panel });
    await settle(20);
    expect(frames()).toEqual([]);
    expect(document.querySelector("[aria-label='Interface preview']")).toBeNull();
    expect(service.connections.posted).toEqual([]);
  });
});

describe("the processes", () => {
  const two = () => { service.task(WORKER).serve = [process("api-docs", 4000), process("preview", 5000), process("old", 6000, { alive: false })]; };
  const choice = () => within(pane()!).getAllByRole("radio").map((radio) => [radio.textContent, radio.getAttribute("aria-checked")]);

  test("the switch shows those that run; the choice of a task is kept", async () => {
    two();
    await open();
    await press("Preview");
    expect(choice()).toEqual([["api-docs", "false"], ["preview", "true"]]);
    const first = frames()[0];
    await fireEvent.click(screen.getByRole("radio", { name: "api-docs" }));
    await settle(20);
    expect(shownFrame()).toBe("http://localhost:4000/");
    expect(frames()[0]).toBe(first); // the page of the other process goes on
    await reload(two);
    expect(shownFrame()).toBe("http://localhost:4000/");
    await reload(); // the chosen process is gone: another one does not open by itself
    expect(pane()).toBeNull();
  });

  test("a process that does not answer yet is asked once a second, only while its preview is on screen", async () => {
    let up = false;
    answers = () => up;
    await open();
    await press("Preview");
    expect(screen.getByText("The preview is starting")).toBeTruthy();
    expect(frames()).toEqual([]);
    expect(service.actions.at(-1)).toEqual({ action: "serve_ready", project: SHOP, id: WORKER, name: "web" });
    const before = asked();
    await settle(3000);
    expect(asked()).toBe(before + 3);
    await goTo(PLAIN);
    const hidden = asked();
    await settle(5000);
    expect(asked()).toBe(hidden);
    await goTo(WORKER);
    up = true;
    await settle(1000);
    expect(shownFrame()).toBe("http://localhost:3000/");
    const ready = asked();
    await settle(5000);
    expect(asked()).toBe(ready);
  });

  test("a preview that stopped says so and closes nothing; after a restart the last address loads again by itself", async () => {
    await open();
    await press("Preview");
    service.panel.ui.setWidth("preview", 500);
    const frame = frames()[0];
    service.task(WORKER).serve = [process("web", 3000, { alive: false })];
    await service.tick();
    expect(screen.getByText("The preview is stopped")).toBeTruthy();
    expect(shownFrame()).toBeNull();
    expect(pane()).not.toBeNull();
    service.task(WORKER).serve = [process("web", 3000, { at: "2026-01-01T11:00:00Z" })];
    await service.tick();
    await settle(20);
    expect(shownFrame()).toBe("http://localhost:3000/");
    expect(frames()[0]).not.toBe(frame);
  });

  describe.each([
    ["ended", [process("web", 3000, { alive: false }), process("docs", 4000)]],
    ["was stopped and is gone from the task", [process("docs", 4000)]],
  ])("another process does not take the place of the one that %s", (_, left) => {
    const both = () => { service.task(WORKER).serve = [process("web", 3000), process("docs", 4000)]; };
    const stop = async () => {
      service.task(WORKER).serve = left;
      await service.tick();
      expect(screen.getByText("The preview is stopped")).toBeTruthy();
      expect(shownFrame()).toBeNull();
      expect(choice()).toEqual([["web", "true"], ["docs", "false"]]);
    };

    test("when it opened without a choice, also after another tab", async () => {
      both();
      await open();
      await press("Preview");
      await stop();
      await goTo(PLAIN);
      await goTo(WORKER);
      expect(screen.getByText("The preview is stopped")).toBeTruthy();
      await fireEvent.click(screen.getByRole("radio", { name: "docs" }));
      await settle(20);
      expect(shownFrame()).toBe("http://localhost:4000/");
    });

    test("when the user chose it", async () => {
      both();
      await open();
      await press("Preview");
      await fireEvent.click(screen.getByRole("radio", { name: "docs" }));
      await fireEvent.click(screen.getByRole("radio", { name: "web" }));
      await stop();
    });

    test("when it came back with a load of the page", async () => {
      both();
      await open();
      await press("Preview");
      await reload(both);
      expect(shownFrame()).toBe("http://localhost:3000/");
      await stop();
    });

    test("in the own window", async () => {
      service = make({ preview: `?project=${SHOP}&task=${WORKER}` });
      both();
      render(Frame, { panel: service.panel });
      await settle(20);
      await stop();
    });
  });

  test("after the chosen process is gone a new press opens the one that runs, and a load of the page keeps it", async () => {
    two();
    await open();
    await press("Preview");
    await fireEvent.click(screen.getByRole("radio", { name: "api-docs" }));
    await press("Collapse the preview");
    service.task(WORKER).serve = [process("web", 3000)];
    await service.tick();
    await press("Preview");
    expect(shownFrame()).toBe("http://localhost:3000/");
    await reload();
    expect(shownFrame()).toBe("http://localhost:3000/");
  });
});

describe("links of the chat", () => {
  const LINK = "http://127.0.0.1:3000/cart?a=1";
  beforeEach(async () => {
    service.histories[`c-${WORKER}-work`] = history([
      event({ kind: "text", id: "t", text: `See [the cart](${LINK}) and [the docs](https://example.com/) and [another port](http://127.0.0.1:3999/).` }),
    ]);
    await open();
  });
  const link = (name: string) => screen.getByRole("link", { name });
  const opened = () => service.actions.filter((body) => body.action === "open_url").map((body) => body.value);

  test("an address of a process of the task opens in the preview, on its page", async () => {
    await fireEvent.click(link("the cart"));
    await settle(20);
    expect(shownFrame()).toBe("http://localhost:3000/cart?a=1");
    expect(opened()).toEqual([]);
    const frame = frames()[0];
    await fireEvent.click(link("the cart")); // the same link again loads the page again
    await settle(20);
    expect(frames()[0]).not.toBe(frame);
    expect(screen.getByRole("link", { name: "Open in the browser" }).getAttribute("href")).toBe("http://localhost:3000/cart?a=1");
    await press("Reload");
    expect(shownFrame()).toBe("http://localhost:3000/cart?a=1");
  });

  test("with Ctrl it goes to the browser, and so does any other link", async () => {
    await fireEvent.click(link("the cart"), { ctrlKey: true });
    await fireEvent.click(link("the docs"));
    await fireEvent.click(link("another port"));
    await settle(20);
    expect(opened()).toEqual([LINK, "https://example.com/", "http://127.0.0.1:3999/"]);
    expect(pane()).toBeNull();
  });
});

describe("the place on the page", () => {
  const listShown = () => !document.getElementById("dock-projects")!.hidden;
  const chats = () => document.getElementById("dock-tabs")!;
  const isDrawer = () => !!chats().dataset.drawer;
  const drawerButton = () => document.querySelector("header [aria-controls=dock-steps]");
  const showPanel = async (name: RegExp) => {
    await fireEvent.click(screen.getByRole("tab", { name }));
    await settle(20);
  };

  test("the column stands beside the preview from 861 px, the list of projects from 1200 px", async () => {
    await open();
    await press("Preview");
    for (const [size, beside, projects] of [[1440, true, true], [1200, true, true], [1199, true, false], [861, true, false], [860, false, false]] as const) {
      await width(size);
      expect([size, !isDrawer(), listShown(), !!drawerButton()]).toEqual([size, beside, projects, !beside]);
      expect(pane()).not.toBeNull();
    }
    await width(1300);
    await press("Collapse the preview");
    expect(listShown()).toBe(true);
    expect([isDrawer(), chats().hidden]).toEqual([true, false]); // the chat stays on screen, over the board
  });

  test("on a small screen the preview takes the page, and the chat of the designer comes over it", async () => {
    await width(800);
    await open([WORKER, DESIGNER], WORKER);
    await fireEvent.click(drawerButton()!);
    await press("Preview");
    expect(pane()).not.toBeNull();
    expect(service.panel.ui.drawer).toBe(false);
    await fireEvent.click(drawerButton()!);
    await goTo(DESIGNER);
    expect(shownFrame()).toBe("http://localhost:5173/");
    expect(service.panel.ui.drawer).toBe(true);
  });

  test("the tab of another task and the current steps hide it, and its page stays loaded", async () => {
    await open();
    await press("Preview");
    const frame = frames()[0];
    await goTo(PLAIN);
    expect(pane()).toBeNull();
    await goTo(WORKER);
    expect(shownFrame()).toBe("http://localhost:3000/");
    expect(frames()).toEqual([frame]);
    await fireEvent.click(screen.getByRole("button", { name: `Close console ${WORKER}` }));
    await settle(20);
    expect(pane()).toBeNull();
    expect(frames()).toEqual([]);
  });

  test("a tab of the header and the task on the board take the place back, without a refusal", async () => {
    await open();
    await goTo(DESIGNER);
    await fireEvent.click(screen.getByRole("tab", { name: "Usage" }));
    await settle(20);
    expect(pane()).toBeNull();
    await showPanel(/^Sessions/);
    await goTo(WORKER);
    await goTo(DESIGNER);
    expect(pane()).not.toBeNull();
    await fireEvent.click(within(bodyOf(DESIGNER)).getByTitle("Show the task on the board"));
    await settle(20);
    expect(pane()).toBeNull();
    expect(service.panel.ui.tab).toBe("tasks");
  });

  test("the wide console and the preview take the place from each other", async () => {
    await open();
    await press("Preview");
    await press("Expand the console over the board");
    expect(pane()).toBeNull();
    expect(service.panel.ui.expanded).toBe("tabs");
    await press("Preview");
    expect(pane()).not.toBeNull();
    expect(service.panel.ui.expanded).toBeNull();
  });

  test("while the user drags the border the frame does not take the pointer", async () => {
    await width(1300);
    await open();
    await fireEvent.click(drawerButton()!);
    await press("Preview");
    const grip = screen.getByRole("separator", { name: "Border of the panels" });
    grip.setPointerCapture = () => undefined;
    await fireEvent.pointerDown(grip, { button: 0, pointerId: 1, clientX: 840 }); // 460 px from the right
    await fireEvent.pointerMove(grip, { clientX: 780 });
    expect(frames()[0]!.classList).toContain("still");
    await fireEvent(grip, new Event("lostpointercapture"));
    expect(frames()[0]!.classList).not.toContain("still");
    expect(service.panel.ui.widths).toEqual({ preview: 520 });
    await press("Collapse the preview");
    expect(service.panel.ui.columnKind).toBe("con");
  });
});

describe("several chats on screen", () => {
  const LINK = "http://127.0.0.1:3000/cart?a=1";
  /** `placed` has a place of its own at the bottom, the others are in the tabs. */
  async function openPlaced(placed: string, active: string): Promise<void> {
    localStorage.setItem("takt.dock", JSON.stringify({ v: 2, layout: { kind: "split", dir: "column", items: [
      { kind: "split", dir: "row", items: [{ kind: "stack", panels: ["projects"], active: "projects" }, { kind: "stack", panels: ["board"], active: "board" }, { kind: "stack", panels: ["steps", "tabs"], active: "tabs" }] },
      { kind: "stack", panels: [`console:t|${SHOP}|${placed}`], active: `console:t|${SHOP}|${placed}` },
    ] } }));
    service = make(); // it reads the layout
    service.histories[`c-${WORKER}-work`] = history([event({ kind: "text", id: "t", text: `See [the cart](${LINK}).` })]);
    await open(undefined, active);
  }
  /** Of a session with a place of its own. */
  const pressTitle = async (task: string) => {
    await fireEvent.click(document.getElementById(titleId(`console:t|${SHOP}|${task}`))!, { detail: 1 });
    await settle(20);
  };
  const previewOf = (task: string) => within(bodyOf(task)).getByRole("button", { name: "Preview" });

  test("it follows the title that the user pressed, not a click in a body", async () => {
    await openPlaced(PLAIN, WORKER);
    await press("Preview");
    expect(shownFrame()).toBe("http://localhost:3000/");
    const frame = frames()[0];
    await fireEvent.pointerDown(bodyOf(PLAIN));
    await fireEvent.click(bodyOf(PLAIN).querySelector("textarea")!);
    await settle(20);
    expect(shownFrame()).toBe("http://localhost:3000/");
    await pressTitle(PLAIN);
    expect(pane()).toBeNull();
    expect(bodyOf(WORKER).hidden).toBe(false); // both stay on screen
    await goTo(WORKER);
    expect(frames()).toEqual([frame]);
    expect(shownFrame()).toBe("http://localhost:3000/");
  });

  test("a link in the other chat opens the preview of its own task", async () => {
    await openPlaced(WORKER, PLAIN);
    await pressTitle(WORKER);
    await goTo(PLAIN);
    await fireEvent.click(screen.getByRole("link", { name: "the cart" }));
    await settle(20);
    expect(shownFrame()).toBe("http://localhost:3000/cart?a=1");
    await goTo(PLAIN);
    expect(pane()).toBeNull();
  });

  test("the button of the other chat opens its own preview, and only that button is pressed", async () => {
    await openPlaced(WORKER, DESIGNER);
    expect([previewOf(WORKER), previewOf(DESIGNER)].map((button) => button.getAttribute("aria-pressed"))).toEqual(["false", "false"]);
    await fireEvent.click(previewOf(WORKER));
    await settle(20);
    expect(shownFrame()).toBe("http://localhost:3000/");
    expect([previewOf(WORKER), previewOf(DESIGNER)].map((button) => button.getAttribute("aria-pressed"))).toEqual(["true", "false"]);
    await pressTitle(WORKER); // it was active already
    expect(shownFrame()).toBe("http://localhost:3000/");
  });
});

describe("the own window", () => {
  const posted = (type: string) => service.connections.posted.filter((message) => message.type === type);
  const shop = { project: SHOP, task: WORKER };
  const receive = async (message: object) => {
    service.connections.receive(message);
    await settle();
  };
  let popup: ReturnType<typeof vi.fn>;
  beforeEach(() => {
    popup = vi.fn(() => ({ focus: () => undefined }));
    vi.stubGlobal("open", popup);
  });

  test("it opens at the address of the preview, and the panel gives its place back to the board", async () => {
    await open();
    await press("Preview");
    await press("Open in a window");
    const [address, name] = popup.mock.calls[0]! as [string, string];
    expect(address.split("?")[0]).toBe("/preview");
    expect(Object.fromEntries(new URLSearchParams(address.split("?")[1]))).toEqual({ ...shop, name: "web" });
    expect(name).toContain(WORKER);
    expect(pane()).toBeNull();
  });

  test("a window that the browser blocks takes nothing from the panel", async () => {
    popup.mockReturnValue(null);
    await open();
    await press("Preview");
    await press("Open in a window");
    expect(screen.getByText(/the browser blocked the popup/)).toBeTruthy();
    expect(pane()).not.toBeNull();
  });

  test("while it is open the button and the links go to it; when it closes nothing opens by itself", async () => {
    service.histories[`c-${WORKER}-work`] = history([event({ kind: "text", id: "t", text: "[cart](http://localhost:3000/cart)" })]);
    await open();
    await press("Preview");
    await press("Open in a window");
    service.connections.onpost = ({ type }) => void (type === "show" && service.connections.receive({ type: "here", ...shop }));
    await fireEvent.click(screen.getByRole("link", { name: "cart" }));
    await press("Preview");
    await settle(1000);
    expect(posted("show")).toEqual([{ type: "show", ...shop, name: "web", path: "/cart" }, { type: "show", ...shop }]);
    expect(pane()).toBeNull();
    await receive({ type: "gone", ...shop });
    expect(pane()).toBeNull();
    await press("Preview");
    expect(pane()).not.toBeNull();
    expect(posted("show")).toHaveLength(2);
  });

  test("a window that does not answer is gone: the preview opens in the panel", async () => {
    await open();
    await receive({ type: "here", ...shop });
    await press("Preview");
    expect(pane()).toBeNull();
    await settle(500);
    expect(pane()).not.toBeNull();
  });

  test("two presses before the window answers both go to it, and it stays known", async () => {
    await open();
    await receive({ type: "here", ...shop });
    await press("Preview");
    await settle(400);
    await press("Preview");
    await settle(400); // a slow window: the first press alone would have given up by now
    await receive({ type: "here", ...shop });
    await settle(1000);
    expect(pane()).toBeNull();
    await press("Preview");
    expect(posted("show")).toHaveLength(3);
  });

  test("after a reload the panel asks for the windows,and the chat of the designer leaves its preview there", async () => {
    service.connections.onpost = ({ type, project, task }) => void (type === "ping" && task === DESIGNER && service.connections.receive({ type: "here", project, task }));
    await open();
    expect(posted("ping")).toContainEqual({ type: "ping", ...shop });
    await goTo(DESIGNER);
    expect(pane()).toBeNull();
    expect(toggle()!.getAttribute("aria-pressed")).toBe("false");
  });

  describe("its page", () => {
    async function openWindow(more = "", options: Partial<PanelOptions> = {}): Promise<void> {
      service = make({ preview: `?project=${SHOP}&task=${WORKER}${more}`, ...options });
      render(Frame, { panel: service.panel });
      await settle(20);
    }

    test("it has only the preview, at the address of the query, and says that it is there", async () => {
      await openWindow("&name=web&path=%2Fcart%3Fa%3D1");
      expect(shownFrame()).toBe("http://localhost:3000/cart?a=1");
      expect(document.title).toBe(`Preview: ${WORKER} · Takt`);
      expect(screen.queryByRole("tab")).toBeNull();
      expect(screen.queryByRole("button", { name: /Collapse|Open in a window/ })).toBeNull();
      expect(screen.getByRole("button", { name: "Reload" })).toBeTruthy();
      expect(service.connections.posted).toEqual([{ type: "here", ...shop }]);
      expect(service.connections.channels).toBe(1);
      window.dispatchEvent(new Event("pagehide"));
      expect(posted("gone")).toHaveLength(1);
    });

    test("it follows the panel, answers it, and keeps its address for a reload", async () => {
      await openWindow();
      expect(shownFrame()).toBe("http://localhost:3000/");
      const focus = vi.spyOn(window, "focus").mockImplementation(() => undefined);
      service.connections.posted = [];
      await receive({ type: "show", project: SHOP, task: DESIGNER, path: "/x" });
      await receive({ type: "ping", project: SHOP, task: DESIGNER });
      expect(service.connections.posted).toEqual([]);
      await receive({ type: "show", ...shop, name: "web", path: "/cart" });
      expect(shownFrame()).toBe("http://localhost:3000/cart");
      expect(focus).toHaveBeenCalledOnce();
      await receive({ type: "ping", ...shop });
      expect(service.connections.posted).toEqual([{ type: "here", ...shop }, { type: "here", ...shop }]);
      const query = location.search;
      expect(new URLSearchParams(query).get("path")).toBe("/cart");
      cleanup();
      service = make({ preview: query });
      render(Frame, { panel: service.panel });
      await settle(20);
      expect(shownFrame()).toBe("http://localhost:3000/cart");
    });

    test("a foreign address in the query does not get into the frame", async () => {
      await openWindow("&name=web&path=https%3A%2F%2Fevil.example%2F");
      expect(shownFrame()).toBe("http://localhost:3000/");
    });

    test("in the desktop app its bar is the title bar", async () => {
      await openWindow("", { desktop: { version: "1", setTitleBar: () => undefined } as unknown as NonNullable<PanelOptions["desktop"]> });
      await tick();
      expect(screen.getByRole("heading", { name: "Preview" }).closest("header")!.classList).toContain("titlebar");
    });
  });
});
