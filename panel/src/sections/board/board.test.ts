// The board in the frame, as the user has it: what a click does, and what stays when a new state comes.
import { cleanup, fireEvent, render, screen, within } from "@testing-library/svelte";
import { tick } from "svelte";
import { afterEach, beforeEach, describe, expect, test, vi } from "vitest";
import { fakePanel, fixture, json, type Routes } from "../../fixtures/index.ts";
import { resizeTo } from "../../fixtures/phone.ts";
import Frame from "../../frame/Frame.svelte";
import { setLang } from "../../lib/lang.svelte.ts";
import type { Panel } from "../../lib/panel.svelte.ts";
import type { ActionRequest, GoalInfo, ManualWorkflow, Mode, PanelState, Project, Task, WorkflowInput } from "../../lib/types.ts";
import { openProjectChat, openSession } from "../console/index.ts";
import { openProjectSettings } from "../project-settings/index.ts";
import { depsOf } from "./model/live.ts";
import type { RunAnswer } from "./model/result.ts";
import { boardOf } from "./state.svelte.ts";
import { makeProject, makeState, makeTask } from "./testing.ts";

vi.mock("../console/index.ts", async (original) => ({ ...(await original<object>()), openSession: vi.fn(), openProjectChat: vi.fn() }));
vi.mock("../project-settings/index.ts", async (original) => ({ ...(await original<object>()), openProjectSettings: vi.fn() }));

const scrolled = vi.fn();
/** The chip of the open window of the checks goes off the screen, or comes on it. */
let seeChip: (isIntersecting: boolean) => void;

beforeEach(() => {
  vi.useFakeTimers();
  setLang("en");
  localStorage.clear();
  history.replaceState(null, "", "/");
  vi.stubGlobal("matchMedia", () => ({ addEventListener: () => undefined, removeEventListener: () => undefined }));
  vi.stubGlobal("ResizeObserver", class { observe() {} unobserve() {} disconnect() {} }); // jsdom has none
  vi.stubGlobal("IntersectionObserver", class {
    constructor(callback: IntersectionObserverCallback) {
      seeChip = (isIntersecting) => callback([{ isIntersecting } as IntersectionObserverEntry], this as unknown as IntersectionObserver);
    }
    observe() {}
    disconnect() {}
  });
  vi.stubGlobal("innerWidth", 1920);
  Element.prototype.scrollIntoView = scrolled; // nor this
  scrolled.mockClear();
  for (const mock of [openSession, openProjectChat, openProjectSettings]) vi.mocked(mock).mockClear();
});
afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
  vi.useRealTimers();
});

interface Opened {
  panel: Panel;
  /** The actions that came to the backend. */
  sent: ActionRequest[];
  /** How many times the panel has asked for the state. */
  loads: () => number;
  /** A new state comes. */
  update: (change: (state: PanelState) => void) => Promise<void>;
}

/** The fields of the answer, or a whole response. */
type Reply = (request: ActionRequest) => object | Promise<object>;

async function open(projects: Project[], { mode = "local", reply = () => ({}), groups, routes = {} }: { mode?: Mode; reply?: Reply; groups?: PanelState["project_groups"]; routes?: Routes } = {}): Promise<Opened> {
  const state: PanelState = { ...makeState(projects), ...(groups && { project_groups: groups }) };
  const sent: ActionRequest[] = [];
  let loaded = 0;
  const panel = fakePanel(
    {
      "GET /api/state": () => { loaded++; return state; },
      "POST /api/action": async ({ body }) => {
        if ((body as { action: string }).action === "get_tools") return { ok: true }; // the wizard of the first run, not the board
        sent.push(body as ActionRequest);
        const answer = await reply(body as ActionRequest);
        return answer instanceof Response ? answer : { ok: true, ...answer };
      },
      ...routes,
    },
    { mode },
  );
  panel.ui.layout = {
    kind: "split", dir: "row", items: [
      { kind: "stack", panels: ["projects"], active: "projects" },
      { kind: "stack", panels: ["board"], active: "board" },
      { kind: "stack", panels: ["steps", "tabs"], active: "steps" },
    ],
  };
  render(Frame, { panel });
  await settle();
  const update: Opened["update"] = async (change) => {
    change(state);
    await panel.store.load();
    await tick();
  };
  return { panel, sent, loads: () => loaded, update };
}

/** The answers that are on their way come. */
const settle = () => vi.advanceTimersByTimeAsync(0);
const rowOf = (id: string) => [...document.querySelectorAll<HTMLElement>("[data-row]")].find((row) => row.dataset.row!.endsWith(`|${id}`))!;
const inRow = (id: string) => within(rowOf(id));
const button = (name: string | RegExp) => screen.getByRole("button", { name });
const click = (element: HTMLElement) => fireEvent.click(element);
const dialog = () => within(screen.getByRole("dialog"));

async function choose(id: string, item: string | RegExp): Promise<void> {
  await click(button(`Task actions ${id}`));
  await click(screen.getByRole("menuitem", { name: item }));
}

const webshop = (tasks: Task[], fields: Partial<Project> = {}) => makeProject({ key: "shop", name: "webshop", monitor_pid: 1, concurrency: 2, tasks, ...fields });

const goalOf = (id: string, info: Partial<GoalInfo> = {}, fields: Partial<Task> = {}) =>
  makeTask(id, { kind: "goal", goal_info: { state: "waiting", round: 2, max: 3, tasks: 2, finished: 1, text: "", log: [], ...info }, ...fields });

test("the brick of the current step names the CLI, the model and the effort of its session", async () => {
  const item = { key: "w1", kind: "claude", sid: "w1", role: "worker", step: 3, round: null, half: null, label: "", started_at: null, state: "working", tool: "claude", model: "opus", effort: "high" };
  await open([webshop([makeTask("a", { stage: 3, session_steps: { items: [item], rounds: [] } })])]);
  expect(rowOf("a").querySelector("[data-brick]")!.textContent).toContain("claude/opus · high");
});

test("automatic approval: the chip is on the row while it is on, and the menu turns it on and off", async () => {
  const { sent, update } = await open([webshop([makeTask("a", { auto_approve: false }), makeTask("old")])]);
  expect(inRow("a").queryByText("auto-approval")).toBeNull();
  await choose("a", "Approve without me");
  await settle();
  await update(({ projects }) => void (projects[0]!.tasks![0]!.auto_approve = true));
  expect(inRow("a").getByText("auto-approval")).toBeTruthy();
  expect(inRow("old").queryByText("auto-approval")).toBeNull();
  await choose("a", "I approve myself");
  await settle();
  expect(sent).toEqual([true, false].map((value) => ({ action: "auto_approve", project: "shop", id: "a", value })));
});

test("the row names the plugin that queued the task, and its id when it has no name here", async () => {
  const { update } = await open([webshop([makeTask("a", { queued_by: "acme-board" }), makeTask("mine", { queued_by: null })])]);
  expect(inRow("a").getByText("plugin: acme-board")).toBeTruthy();
  expect(rowOf("mine").textContent).not.toContain("plugin:");
  await update((state) => void (state.app_plugins = [{ id: "acme-board", name: "Acme Board", version: "1.2.0", state: "running" }]));
  expect(inRow("a").getByText("plugin: Acme Board")).toBeTruthy();
});

describe("a new state", () => {
  test("a row that changed is the same element, with its focus and its open menu", async () => {
    const { update } = await open([webshop([makeTask("a"), makeTask("b")])]);
    const row = rowOf("a");
    const more = button("Task actions a");
    await click(more);
    await tick();
    const item = screen.getByRole("menuitem", { name: "Amend…" });
    item.focus();
    await update(({ projects }) => {
      projects[0]!.tasks![0]!.title = "Another title";
      projects[0]!.tasks!.push(makeTask("c", { created_at: "2026-02-01T00:00:00Z" }));
    });
    expect(rowOf("a")).toBe(row);
    expect(row.textContent).toContain("Another title");
    expect(rowOf("c")).toBeTruthy();
    expect(more.getAttribute("aria-expanded")).toBe("true");
    expect(document.activeElement).toBe(item);
  });

  test("a window keeps the typed text, also when its task is gone; the action then reports the error", async () => {
    const { update, sent } = await open([webshop([makeTask("a"), makeTask("b")])], { reply: () => json({ error: "no such task" }, 404) });
    await choose("a", "Amend…");
    const field = dialog().getByRole("textbox") as HTMLTextAreaElement;
    await fireEvent.input(field, { target: { value: "also the footer" } });
    await update(({ projects }) => void projects[0]!.tasks!.shift());
    expect(rowOf("a")).toBeUndefined();
    expect(dialog().getByRole("textbox")).toBe(field);
    expect(field.value).toBe("also the footer");
    await click(dialog().getByRole("button", { name: "Send the amendment" }));
    await settle();
    expect(sent).toEqual([{ action: "amend", project: "shop", id: "a", value: "also the footer" }]);
    expect(screen.getByText(/no such task/)).toBeTruthy();
  });

  test("the steps window stays open and closes with its task", async () => {
    const { update } = await open([webshop([makeTask("a"), makeTask("b")])]);
    await click(inRow("a").getByRole("button", { name: /All steps/ }));
    const window = screen.getByRole("dialog");
    await update(({ projects }) => void (projects[0]!.tasks![0]!.stage = 4));
    expect(screen.getByRole("dialog")).toBe(window);
    await update(({ projects }) => void projects[0]!.tasks!.shift());
    expect(screen.queryByRole("dialog")).toBeNull();
  });

  test("a text over an element changes with the state", async () => {
    const { update } = await open([webshop([makeTask("a", { label: "writes the code" })])]);
    await fireEvent.mouseEnter(inRow("a").getByText("running"));
    expect(screen.getByRole("tooltip").textContent).toBe("writes the code");
    await update(({ projects }) => void (projects[0]!.tasks![0]!.label = "runs the tests"));
    expect(screen.getByRole("tooltip").textContent).toBe("runs the tests");
  });

  test("an unknown state, a project that cannot be read and a dependency nobody knows are shown", async () => {
    await open([
      webshop([makeTask("odd", { state: "teleporting", label: "teleporting" }), makeTask("waits", { state: "new", stage: 0, waits_for: ["elsewhere/thing"], depends_on: ["elsewhere/thing"] })]),
      makeProject({ key: "bad", name: "broken", error: "takt.json: unexpected end of file" }),
    ]);
    expect(rowOf("odd")).toBeTruthy();
    expect(inRow("waits").getByText("elsewhere / thing")).toBeTruthy();
    expect(screen.getAllByText("takt.json: unexpected end of file").length).toBeGreaterThan(0);
  });
});

describe("the two modes", () => {
  const checks = { stage: 5, state: "in_review", pr: 5, pr_url: "https://github.com/acme/webshop/pull/5", ci_checks: { sha: "abc", started_at: null, url: null, jobs: [{ name: "build", status: "failure", run_id: 7 }] } } as unknown as Partial<Task>;

  test("local: the queue talks to the user in sessions", async () => {
    await open([webshop([makeTask("a", { session: { id: "s1", role: "worker", state: "working" } as Task["session"] })])]);
    await click(rowOf("a").querySelector<HTMLElement>("[data-head]")!);
    expect(openSession).toHaveBeenCalledWith(expect.anything(), "shop", "a", undefined);
    await click(button("Give a task"));
    expect(openProjectChat).toHaveBeenCalledWith(expect.anything(), "shop");
    expect(screen.queryByRole("dialog")).toBeNull();
  });

  test("server: a computer that gives its chats has the sessions and the chat of the project, but no terminal", async () => {
    const session = { id: "s1", role: "worker", state: "working" } as Task["session"];
    await open([webshop([makeTask("a", { session })], { chats: true, node: { id: "n1", name: "office", online: true } })], { mode: "server" });
    await click(rowOf("a").querySelector<HTMLElement>("[data-head]")!);
    expect(openSession).toHaveBeenCalledWith(expect.anything(), "shop", "a", undefined);
    await click(button("Task actions a"));
    expect(screen.queryByRole("menuitem", { name: "In an external terminal" })).toBeNull();
    await click(button("Give a task"));
    expect(openProjectChat).toHaveBeenCalledWith(expect.anything(), "shop");
    expect(screen.queryByRole("dialog")).toBeNull();
  });

  test("server: no session, folder or removal, and a form gives the task", async () => {
    const { sent } = await open([webshop([makeTask("a", { session: { id: "s1", role: "worker", state: "working" } as Task["session"] })], { node: { id: "n1", name: "office", online: true } as Project["node"] })], { mode: "server" });
    expect(rowOf("a").querySelector("[data-head]")).toBeNull();
    expect(screen.queryByRole("button", { name: "Open the project folder" })).toBeNull();
    expect(screen.queryByRole("button", { name: "Remove" })).toBeNull();
    await click(button("Give a task"));
    const window = dialog();
    await click(window.getByRole("button", { name: "Give the task" }));
    await settle();
    expect(window.getByRole("alert").textContent).toBe("A title and the task text are needed.");
    await fireEvent.input(window.getByLabelText("Title"), { target: { value: "Footer" } });
    await fireEvent.input(window.getByLabelText("What to do"), { target: { value: "Add a footer" } });
    await click(window.getByRole("button", { name: "Give the task" }));
    await settle();
    expect(sent).toEqual([{ action: "enqueue", project: "shop", value: { title: "Footer", text: "Add a footer" } }]);
    expect(screen.queryByRole("dialog")).toBeNull();
  });

  test("server: a task can start with the interface design when the project has a preview", async () => {
    const node = { node: { id: "n1", name: "office", online: true } as Project["node"] };
    const { sent } = await open([webshop([], { ...node, can_design: true }), makeProject({ key: "zapi", name: "zapi", ...node })], { mode: "server" });
    await click(screen.getAllByRole("button", { name: "Give a task" })[0]!);
    const window = dialog();
    const design = () => window.queryByRole<HTMLInputElement>("checkbox", { name: "Interface design first" });
    expect(design()!.disabled).toBe(false);
    await click(design()!);

    // a goal has no design stage
    await click(window.getByRole("radio", { name: "Goal" }));
    expect(design()).toBeNull();
    await click(window.getByRole("radio", { name: "Task" }));

    // the other project has no preview: the choice cannot be sent
    const project = window.getByRole("combobox", { name: "Project" });
    await fireEvent.change(project, { target: { value: "zapi" } });
    expect(design()!.disabled).toBe(true);
    expect(design()!.checked).toBe(false);
    expect(window.getByText("The project has no UI preview setting")).toBeTruthy();
    await fireEvent.change(project, { target: { value: "shop" } });

    await fireEvent.input(window.getByLabelText("Title"), { target: { value: "Footer" } });
    await fireEvent.input(window.getByLabelText("What to do"), { target: { value: "Add a footer" } });
    await click(window.getByRole("button", { name: "Give the task" }));
    await settle();
    expect(sent).toEqual([{ action: "enqueue", project: "shop", value: { title: "Footer", text: "Add a footer", design: true } }]);
  });

  test.each([["local", true], ["server", false]] as const)("%s: what the board offers", async (mode, local) => {
    const node = local ? {} : { node: { id: "n1", name: "office", online: true } };
    const session = { id: "s1", role: "worker", state: "idle", waiting: true };
    const step = { key: "s1", kind: "claude", sid: "s1", role: "worker", step: 3, round: null, half: null, label: "worker", started_at: null, state: "idle" };
    const red = { reasons: ["integration_red"], lifts: "a green build", can_fix: true } as unknown as Project["review_hold"];
    await open([webshop([
      makeTask("plan", { state: "plan_review", stage: 2, needs: "approve the plan" }),
      makeTask("stuck", { state: "needs_human", needs: "protected path .github/**", asks_paths: true, session, reviewer_session: "r1", session_steps: { items: [step], rounds: [] } }),
      makeTask("checked", checks),
      goalOf("goal", { state: "human", round: 3 }, { session }),
      goalOf("spent", { state: "out", round: 3 }),
    ], { ...node, review_hold: red })], { mode, groups: [{ id: "g", name: "Shop", collapsed: false, keys: ["shop"] }] });
    const has = (id: string, name: string | RegExp) => !!inRow(id).queryByRole("button", { name });
    const menu = async (id: string) => {
      await click(button(`Task actions ${id}`));
      const items = screen.getAllByRole("menuitem").map((item) => item.textContent!.trim());
      await click(button(`Task actions ${id}`));
      return items;
    };

    // In both modes.
    expect(has("plan", "Approve plan")).toBe(true);
    expect(has("stuck", "Retry")).toBe(true);
    expect(has("goal", "More rounds…")).toBe(true);
    expect(has("spent", "5 more rounds")).toBe(true);
    expect(button("Pause queue")).toBeTruthy();
    expect(await menu("plan")).toEqual(expect.arrayContaining(["After…", "Amend…", "Pause", "Cancel"]));

    // Only on the local panel.
    expect(has("stuck", "Allow paths…")).toBe(local);
    expect(has("stuck", "Open session")).toBe(local);
    expect(has("goal", "Answer")).toBe(local);
    expect(rowOf("stuck").querySelector("[data-head]") !== null).toBe(local);
    const items = await menu("stuck");
    for (const item of ["Allow paths…", "Reviewer", "In an external terminal", "Add files…"]) expect(items.includes(item), item).toBe(local);
    for (const name of ["Add a fix task", "Continue review and merge", "Add project"]) expect(!!screen.queryByRole("button", { name }), name).toBe(local);
    expect(document.querySelector("[draggable]") !== null).toBe(local);
    await click(inRow("stuck").getByRole("button", { name: /All steps/ }));
    expect(!!screen.getByRole("dialog").querySelector("[data-session]:not(:disabled)")).toBe(local);
    await click(rowOf("checked").querySelector<HTMLElement>("button.ci")!);
    expect(!!screen.queryByRole("button", { name: "Rerun failed" })).toBe(local);
  });

  test("server: projects stand under their node; one that is off says so, one without a name is still there", async () => {
    await open([
      webshop([makeTask("a")], { node: { id: "n1", name: "office", online: true, last_seen: "2026-01-01T10:00:00Z" } }),
      makeProject({ key: "docs", name: "docs", node: { id: "n2", name: "laptop", online: false, last_seen: "2026-01-01T10:00:00Z", plugin_version: "3.3.2" } }),
      makeProject({ key: "api", name: "api", node: { id: "n3" } }),
      makeProject({ key: "bad", name: "broken", error: "unreadable" }),
    ], { mode: "server" });
    const node = (name: string) => screen.getByRole("heading", { name }).closest("section")!;
    expect(node("office").textContent).toContain("online");
    expect(node("office").textContent).not.toMatch(/last seen|snapshot/);
    expect(node("office").querySelector("h2 i")!.classList.contains("online")).toBe(true);
    expect(node("laptop").textContent).toMatch(/offline.*snapshot from.*client 3\.3\.2/s);
    expect(node("laptop").textContent).toContain("docs");
    expect(node("laptop").querySelector("h2 i")!.classList.contains("online")).toBe(false);
    expect(node("n3").textContent).toContain("api");
    expect(node("node").textContent).toMatch(/broken.*unreadable/s);
  });

  test("both gears open the settings of the project; one that cannot be read has none", async () => {
    await open([webshop([makeTask("a")]), makeProject({ key: "bad", name: "broken", error: "unreadable" })]);
    const gears = screen.getAllByRole("button", { name: /^Project settings/ });
    expect(gears).toHaveLength(2);
    for (const gear of gears) await click(gear);
    expect(vi.mocked(openProjectSettings).mock.calls.map(([, key]) => key)).toEqual(["shop", "shop"]);
  });

  test("a project in the list links to its repository with the avatar of the owner, or the letter without a picture", async () => {
    const { panel } = await open([webshop([], { repo_url: "https://github.com/acme/webshop" }), makeProject({ key: "local", name: "local" })]);
    const links = screen.getAllByRole("link", { name: /^Open the repository/ }) as HTMLAnchorElement[];
    expect(links.map((link) => link.href)).toEqual(["https://github.com/acme/webshop"]);
    const picture = links[0]!.querySelector("img")!;
    expect(picture.src).toBe("https://github.com/acme.png?size=40");
    const before = panel.ui.project;
    await click(links[0]!);
    expect(panel.ui.project).toBe(before);
    await fireEvent.error(picture);
    expect(links[0]!.querySelector("img")).toBeNull();
    expect(links[0]!.textContent!.trim()).toBe("A");
  });

  test("the checks open for a look, stay after a click and close with the second one", async () => {
    await open([webshop([makeTask("a", checks)])]);
    const chip = rowOf("a").querySelector<HTMLElement>("button.ci")!;
    await fireEvent.mouseEnter(chip);
    expect(screen.getByRole("dialog").textContent).toContain("build");
    await fireEvent.mouseLeave(chip);
    await vi.advanceTimersByTimeAsync(300);
    expect(screen.queryByRole("dialog")).toBeNull();
    await click(chip);
    await fireEvent.mouseLeave(chip);
    await vi.advanceTimersByTimeAsync(300);
    expect(screen.getByRole("dialog")).toBeTruthy();
    await click(chip);
    expect(screen.queryByRole("dialog")).toBeNull();
  });

  test("the CI chip in the list of projects opens the checks of the branch and does not select the project; the CD chip selects it", async () => {
    const base_ci = { state: "fail", branch: "master", sha: "abc", url: null, workflows: [{ name: "nightly", state: "fail", url: null, at: null }] } as unknown as Project["base_ci"];
    const { panel } = await open([webshop([makeTask("a")], { base_ci, cd: "ok" })]);
    const row = document.querySelector<HTMLElement>(".project-row")!;
    const chip = within(row).getByRole("button", { name: /^CI master/ });
    expect(chip.closest(".pick")).toBeNull();
    await click(chip);
    expect(dialog().getByText("nightly")).toBeTruthy();
    expect(panel.ui.project).toBeFalsy();
    await click(chip);
    expect(screen.queryByRole("dialog")).toBeNull();
    await click(within(row).getByRole("img", { name: /^CD after/ }));
    expect(panel.ui.project).toBe("shop");
  });

  test("the window of the checks stands at the lower right corner of the CI chip in the list of projects, not of the card, and under the chip on the board", async () => {
    const base_ci = { state: "ok", branch: "master", sha: "abc", url: null, workflows: [{ name: "nightly", state: "ok", url: null, at: null }] } as unknown as Project["base_ci"];
    await open([webshop([makeTask("a", checks)], { base_ci, cd: "ok" })]);
    const at = (element: Element, x: number, y: number, width: number) => vi.spyOn(element, "getBoundingClientRect").mockReturnValue(new DOMRect(x, y, width, 22));
    const place = () => {
      const { left, top } = screen.getByRole("dialog").style;
      return { left, top };
    };

    const inList = within(document.querySelector<HTMLElement>(".project-row")!).getByRole("button", { name: /^CI master/ });
    at(inList, 180, 100, 70);
    at(inList.parentElement!, 174, 100, 136);
    await click(inList);
    expect(place()).toEqual({ left: "250px", top: "128px" });
    await click(inList);

    const onBoard = rowOf("a").querySelector<HTMLElement>("button.ci")!;
    at(onBoard, 600, 200, 70);
    await click(onBoard);
    expect(place()).toEqual({ left: "600px", top: "228px" });
  });

  test("with the list at the right edge the window stands to the left of the chip; it follows its chip and goes away with it", async () => {
    const base_ci = { state: "ok", branch: "master", sha: "abc", url: null, workflows: [{ name: "nightly", state: "ok", url: null, at: null }] } as unknown as Project["base_ci"];
    const size = vi.spyOn(HTMLElement.prototype, "offsetWidth", "get").mockReturnValue(400);
    await open([webshop([makeTask("a")], { base_ci })]);
    const chip = within(document.querySelector<HTMLElement>(".project-row")!).getByRole("button", { name: /^CI master/ });
    const place = vi.spyOn(chip, "getBoundingClientRect").mockReturnValue(new DOMRect(1700, 100, 70, 22));
    await click(chip);
    expect(screen.getByRole("dialog").style.left).toBe("1300px");
    place.mockReturnValue(new DOMRect(180, 100, 70, 22)); // the user docks the list on the left
    await vi.advanceTimersByTimeAsync(20);
    expect(screen.getByRole("dialog").style.left).toBe("250px");
    seeChip(true);
    await tick();
    expect(screen.getByRole("dialog")).toBeTruthy();
    seeChip(false);
    await tick();
    expect(screen.queryByRole("dialog")).toBeNull();
    size.mockRestore();
  });

  test("the window of the checks closes when its chip leaves the page", async () => {
    const { update } = await open([webshop([makeTask("a", checks)])]);
    await click(rowOf("a").querySelector<HTMLElement>("button.ci")!);
    await update(({ projects }) => Object.assign(projects[0]!.tasks![0]!, { stage: 3, state: "in_progress" }));
    expect(screen.queryByRole("dialog")).toBeNull();
  });
});

describe("a workflow is started by hand", () => {
  const input = (name: string, fields: Partial<WorkflowInput> = {}): WorkflowInput => ({ name, type: "string", description: "", required: false, default: "", options: [], ...fields });
  const manual = (name: string, ...inputs: WorkflowInput[]): ManualWorkflow => ({ id: name.length, path: `.github/workflows/${name}.yml`, name, inputs, last: null });
  const deploy = () => manual("deploy", input("version", { required: true }), input("dry_run", { type: "boolean", default: "true" }), input("target", { type: "choice", default: "staging", options: ["staging", "production"] }));
  const project = (...manual_workflows: ManualWorkflow[]) => webshop([makeTask("a")], { base: "main", manual_workflows });
  const chip = () => button("CI/CD of branch main: manual start only");
  const run = () => dialog().getByRole("button", { name: "Run" }) as HTMLButtonElement;
  const version = () => dialog().getByRole("textbox") as HTMLInputElement;

  test("the form sends its values after the second button; the window then shows the run of the new state", async () => {
    const { sent, update } = await open([project(deploy())]);
    await click(chip());
    await click(dialog().getByRole("button", { name: "Run deploy" }));
    expect(run().disabled).toBe(true);
    await fireEvent.input(version(), { target: { value: "1.2" } });
    await click(dialog().getByRole("switch"));
    await click(dialog().getByRole("button", { name: /^target/ }));
    await click(dialog().getByRole("option", { name: "production" }));
    expect(sent).toEqual([]);
    await click(run());
    await settle();
    expect(sent).toEqual([{ action: "run_workflow", project: "shop", value: { path: ".github/workflows/deploy.yml", inputs: { version: "1.2", dry_run: "false", target: "production" } } }]);
    expect(dialog().queryByRole("form")).toBeNull();
    await update(({ projects }) => (projects[0]!.manual_workflows![0]!.last = { state: "run", url: "https://example.test/1", at: null }));
    expect((dialog().getByRole("link", { name: "deploy" }) as HTMLAnchorElement).href).toBe("https://example.test/1");
  });

  test("a workflow without inputs also asks once more, and its cancel leaves the window", async () => {
    const { sent } = await open([project(manual("cleanup"))]);
    await click(chip());
    await click(dialog().getByRole("button", { name: "Run cleanup" }));
    expect(run().disabled).toBe(false);
    await click(dialog().getByRole("button", { name: "Cancel" }));
    expect(dialog().queryByRole("form")).toBeNull();
    expect(sent).toEqual([]);
  });

  test("a refusal stands in the form, and the values stay, also after a new state", async () => {
    const { update } = await open([project(deploy())], { reply: () => json({ error: "HTTP 403: no access" }, 502) });
    await click(chip());
    await click(dialog().getByRole("button", { name: "Run deploy" }));
    await fireEvent.input(version(), { target: { value: "1.2" } });
    await click(run());
    await settle();
    expect(dialog().getByRole("alert").textContent).toBe("HTTP 403: no access");
    await update(({ projects }) => (projects[0]!.manual_workflows = [deploy()]));
    expect(version().value).toBe("1.2");
    expect(run().disabled).toBe(false);
  });

  test("while one start is on its way there is no second one, also when the window was closed", async () => {
    let answer: (value: object) => void = () => undefined;
    const { sent } = await open([project(manual("cleanup"))], { reply: () => new Promise<object>((resolve) => (answer = resolve)) });
    await click(chip());
    await click(dialog().getByRole("button", { name: "Run cleanup" }));
    await click(run());
    expect((dialog().getByRole("button", { name: "Starting…" }) as HTMLButtonElement).disabled).toBe(true);
    await click(chip());
    await click(chip());
    const again = dialog().getByRole("button", { name: "Run cleanup" }) as HTMLButtonElement;
    expect(again.disabled).toBe(true);
    answer({});
    await settle();
    expect(again.disabled).toBe(false);
    expect(sent).toHaveLength(1);
  });

  test("an open form keeps the window that only hover has opened, also over another chip", async () => {
    const pr = { stage: 5, state: "in_review", pr: 5, ci_checks: { sha: "abc", started_at: null, url: null, jobs: [{ name: "build", status: "success" }] } } as unknown as Partial<Task>;
    await open([webshop([makeTask("a", pr)], { manual_workflows: [deploy()] })]);
    await fireEvent.mouseEnter(chip());
    await click(dialog().getByRole("button", { name: "Run deploy" }));
    await fireEvent.mouseLeave(screen.getByRole("dialog"));
    await fireEvent.mouseEnter(rowOf("a").querySelector("button.ci")!);
    await vi.advanceTimersByTimeAsync(300);
    expect(dialog().getByRole("form", { name: "Run deploy" })).toBeTruthy();
  });

  test("the window stays while the project has manual workflows and closes without them", async () => {
    const { update } = await open([project(deploy())]);
    await click(chip());
    await update(({ projects }) => (projects[0]!.now = "later"));
    expect(screen.getByRole("dialog")).toBeTruthy();
    await update(({ projects }) => delete projects[0]!.manual_workflows);
    expect(screen.queryByRole("dialog")).toBeNull();
  });

  test.each(["local", "server"] as const)("%s: the button needs the list of the computer", async (mode) => {
    const base_ci: Project["base_ci"] = { state: "ok", branch: "main", sha: "abc", checked_at: "", url: null, workflows: [{ name: "deploy", state: "ok", url: null, at: null }] };
    const { update } = await open([webshop([makeTask("a")], { base_ci })], { mode });
    await click(button(/^CI\/CD of branch main/));
    expect(dialog().getByText("deploy")).toBeTruthy();
    expect(dialog().queryByRole("button", { name: "Run deploy" })).toBeNull();
    await update(({ projects }) => (projects[0]!.manual_workflows = [deploy()]));
    expect(dialog().getAllByText("deploy")).toHaveLength(1);
    expect(dialog().getByRole("button", { name: "Run deploy" })).toBeTruthy();
  });
});

describe("the windows of a task", () => {
  test("cancel names the dependents before it can be confirmed", async () => {
    let answer: (value: object) => void = () => undefined;
    const { sent } = await open([webshop([makeTask("a")])], {
      reply: ({ action }) => (action === "cancel_preview" ? new Promise<object>((resolve) => (answer = resolve)) : {}),
    });
    await choose("a", "Cancel");
    await tick();
    expect((dialog().getByRole("button", { name: "checking dependents…" }) as HTMLButtonElement).disabled).toBe(true);
    answer({ dependents: [{ id: "b", title: "Footer" }, { id: "c", project: "docs" }] });
    await settle();
    await click(dialog().getByRole("button", { name: "Cancel all (3)" }));
    await settle();
    expect(sent.at(-1)).toMatchObject({ action: "cancel", project: "shop", id: "a" });
    expect(JSON.parse(sent.at(-1)!.value as string)).toEqual({ with_dependents: true, confirmed: ["b", "docs/c"] });
  });

  test("cancel without the list of the dependents is the plain question", async () => {
    const { sent } = await open([webshop([makeTask("a")])], {
      reply: ({ action }) => (action === "cancel_preview" ? json({ error: "busy" }, 500) : {}),
    });
    await choose("a", "Cancel");
    await settle();
    await click(dialog().getByRole("button", { name: "Cancel the task" }));
    await settle();
    expect(sent.at(-1)).toEqual({ action: "cancel", project: "shop", id: "a" });
  });

  test("after: one request for each change, none without a change", async () => {
    const { sent } = await open([webshop([makeTask("a", { state: "new", stage: 0, depends_on: ["b"], waits_for: ["b"] }), makeTask("b"), makeTask("c")])]);
    await choose("a", "After…");
    await click(dialog().getByRole("button", { name: "Save" }));
    await settle();
    expect(dialog().getByRole("alert").textContent).toBe("Nothing changed.");
    await click(dialog().getByRole("checkbox", { name: /^b/ }));
    await click(dialog().getByRole("checkbox", { name: /^c/ }));
    await click(dialog().getByRole("button", { name: "Save" }));
    await vi.advanceTimersByTimeAsync(100);
    expect(sent).toHaveLength(2);
    expect(sent.every(({ action, id }) => action === "after" && id === "a")).toBe(true);
  });

  test("allow paths: the ticked ones and the typed ones, at least one", async () => {
    const { sent } = await open([webshop([makeTask("a", { state: "needs_human", needs: "protected path", asks_paths: true, wants_paths: [".github/**", "deploy/**"] })])]);
    await click(inRow("a").getByRole("button", { name: "Allow paths…" }));
    for (const box of dialog().getAllByRole("checkbox")) await click(box);
    await click(dialog().getByRole("button", { name: "Allow" }));
    await settle();
    expect(dialog().getByRole("alert").textContent).toBe("Tick or type at least one path.");
    await click(dialog().getByRole("checkbox", { name: "deploy/**" }));
    await fireEvent.input(dialog().getByLabelText("Other paths"), { target: { value: "infra/**, docs/*" } });
    await click(dialog().getByRole("button", { name: "Allow" }));
    await settle();
    expect(sent).toEqual([{ action: "allow_paths", project: "shop", id: "a", value: "deploy/**, infra/**, docs/*" }]);
  });

  test("approve plan with requested paths opens dialog, runs allow_paths then approve, and stops on error", async () => {
    const plan = makeTask("a", { state: "plan_review", needs: "approve the plan", asks_paths: true, wants_paths: [".github/**", "deploy/**"], allowed_paths: ["docs/**"] });
    const { sent } = await open([webshop([plan])]);
    expect(inRow("a").queryByRole("button", { name: "Allow paths…" })).toBeNull();
    await click(inRow("a").getByRole("button", { name: "Approve plan" }));
    expect(dialog().getByText(/Already allowed:/)).toBeTruthy();
    await click(dialog().getByRole("checkbox", { name: ".github/**" }));
    await fireEvent.input(dialog().getByLabelText("Other paths"), { target: { value: "infra/**" } });
    await click(dialog().getByRole("button", { name: "Approve plan" }));
    await settle();
    expect(screen.queryByRole("dialog")).toBeNull();
    expect(sent).toEqual([
      { action: "allow_paths", project: "shop", id: "a", value: "deploy/**, infra/**" },
      { action: "approve", project: "shop", id: "a" },
    ]);

    // Unchecking every path approves directly without calling allow_paths.
    cleanup();
    const unchecked = await open([webshop([plan])]);
    await click(inRow("a").getByRole("button", { name: "Approve plan" }));
    for (const box of dialog().getAllByRole("checkbox")) await click(box);
    await click(dialog().getByRole("button", { name: "Approve plan" }));
    await settle();
    expect(screen.queryByRole("dialog")).toBeNull();
    expect(unchecked.sent).toEqual([{ action: "approve", project: "shop", id: "a" }]);

    // Error on allow_paths stays inline in the dialog and never sends approve.
    cleanup();
    const failed = await open([webshop([plan])], {
      reply: (req) => (req.action === "allow_paths" ? json({ error: "bad path" }, 400) : {}),
    });
    await click(inRow("a").getByRole("button", { name: "Approve plan" }));
    await click(dialog().getByRole("button", { name: "Approve plan" }));
    await settle();
    expect(dialog().getByRole("alert").textContent).toBe("bad path");
    expect(failed.sent).toEqual([{ action: "allow_paths", project: "shop", id: "a", value: ".github/**, deploy/**" }]);
  });

  test("approve plan stays 1-click without requested paths or in server mode", async () => {
    const plain = makeTask("a", { state: "plan_review", needs: "approve the plan" });
    const local = await open([webshop([plain])]);
    await click(inRow("a").getByRole("button", { name: "Approve plan" }));
    await settle();
    expect(screen.queryByRole("dialog")).toBeNull();
    expect(local.sent).toEqual([{ action: "approve", project: "shop", id: "a" }]);

    cleanup();
    const withPaths = makeTask("a", { state: "plan_review", needs: "approve the plan", asks_paths: true, wants_paths: [".github/**"] });
    const remote = await open([webshop([withPaths], { node: { id: "n1", name: "office", online: true } })], { mode: "server" });
    await click(inRow("a").getByRole("button", { name: "Approve plan" }));
    await settle();
    expect(screen.queryByRole("dialog")).toBeNull();
    expect(remote.sent).toEqual([{ action: "approve", project: "shop", id: "a" }]);
  });

  test("allow_paths from task menu in plan_review does not hold busy state", async () => {
    const plan = makeTask("a", { state: "plan_review", needs: "approve the plan", asks_paths: true, wants_paths: [".github/**"] });
    const { panel, sent } = await open([webshop([plan])]);
    await choose("a", "Allow paths…");
    expect(dialog().getByText(/worker will get them on start/)).toBeTruthy();
    await click(dialog().getByRole("button", { name: "Allow" }));
    await settle();
    expect(sent).toEqual([{ action: "allow_paths", project: "shop", id: "a", value: ".github/**" }]);
    expect(panel.actions.isBusy("shop", "a")).toBe(false);
    expect(inRow("a").getByRole<HTMLButtonElement>("button", { name: "Approve plan" }).disabled).toBe(false);
  });

  test("files go with their content and the note", async () => {
    const { panel, sent } = await open([webshop([makeTask("a")])]);
    boardOf(panel).dialog = { kind: "files", project: "shop", task: "a", files: [new File(["total"], "totals.csv")] };
    await tick();
    await fireEvent.input(dialog().getByRole("textbox"), { target: { value: "use these" } });
    await click(dialog().getByRole("button", { name: "Attach" }));
    await vi.waitFor(() => expect(sent).toHaveLength(1));
    expect(sent).toEqual([{ action: "add_files", project: "shop", id: "a", value: { files: [{ name: "totals.csv", data: btoa("total") }], note: "use these" } }]);
  });

  test("a project leaves the service only after the question", async () => {
    const { sent } = await open([webshop([])]);
    await click(button("Remove"));
    expect(sent).toEqual([]);
    await click(dialog().getByRole("button", { name: "Remove project" }));
    await settle();
    expect(sent).toEqual([{ action: "forget", project: "shop" }]);
  });

  test("the question about a project names the sessions that work now", async () => {
    const session = { id: "s1", role: "worker", state: "working", waiting: false };
    await open([webshop([makeTask("a", { sessions: [session] } as unknown as Partial<Task>)])]);
    await click(button("Remove"));
    expect(dialog().getByText(/1 session is working now — it finishes its turn and stops/)).toBeTruthy();
  });

  test("the session of the reviewer opens from the menu", async () => {
    const { sent } = await open([webshop([makeTask("a", { reviewer_session: "r1" })])]);
    await choose("a", "Reviewer");
    await settle();
    expect(sent).toEqual([{ action: "open_reviewer", project: "shop", id: "a" }]);
  });

  test("the output of a script is read again until the script ends", async () => {
    const running = (status: string) => ({ step_scripts: [{ hook: "after_merge", scripts: [{ cmd: "deploy", status }] }] }) as unknown as Partial<Task>;
    const asked = vi.fn(() => ({ text: "line", truncated: false }));
    const { panel, update } = await open([webshop([makeTask("a", running("run"))])], { routes: { "GET /api/script_log": asked } });
    boardOf(panel).dialog = { kind: "script", project: "shop", task: "a", index: 0 };
    await settle();
    expect(asked).toHaveBeenCalledOnce();
    await vi.advanceTimersByTimeAsync(3000);
    expect(asked).toHaveBeenCalledTimes(2);
    await update(({ projects }) => Object.assign(projects[0]!.tasks![0]!, { state: "merged", ...running("ok") }));
    await vi.advanceTimersByTimeAsync(3000);
    const last = asked.mock.calls.length;
    await vi.advanceTimersByTimeAsync(9000);
    expect(asked).toHaveBeenCalledTimes(last);
    expect(dialog().getByText("line")).toBeTruthy();
  });
});

describe("the result of a run of a plugin's agent", () => {
  const run = (more: Partial<RunAnswer> = {}): RunAnswer => ({ state: "done", format: "text", result: "ready", attempt: 1, attempts: 3, refusal: null, ...more });
  const agentTask = (state = "agent_working") => makeTask("a", { title: "Sort ideas", kind: "agent", state });
  const openResult = async (answer: () => object) => {
    const asked = vi.fn(answer);
    await open([webshop([agentTask()])], { routes: { "GET /api/agent_result": asked } });
    await click(inRow("a").getByRole("button", { name: "Result: Sort ideas" }));
    await settle();
    return asked;
  };
  const text = () => screen.getByRole("dialog").textContent;

  test("only the row of a run has the button, and only on this computer", async () => {
    await open([webshop([agentTask(), makeTask("b", { title: "Footer" })])]);
    expect(inRow("a").getByRole("button", { name: /^Result/ })).toBeTruthy();
    expect(inRow("b").queryByRole("button", { name: /^Result/ })).toBeNull();
    cleanup();
    await open([webshop([agentTask()], { node: { id: "n1", name: "office", online: true } as Project["node"] })], { mode: "server" });
    expect(rowOf("a").textContent).toContain("Sort ideas");
    expect(screen.queryByRole("button", { name: /^Result/ })).toBeNull();
  });

  test("it is read again until the run is over, and says how far it is", async () => {
    let now = run({ state: "new", result: null, attempt: 0 });
    const asked = await openResult(() => now);
    expect(text()).toContain("The agent has not begun");
    const next = async (more: Partial<RunAnswer>) => {
      now = run({ result: null, ...more });
      await vi.advanceTimersByTimeAsync(3000);
    };
    await next({ state: "agent_working", attempt: 2, refusal: { at: "2026-12-16T10:00:00+00:00", kind: "check", reason: "<b>no links</b>" } });
    expect(text()).toContain("Attempt 2 of 3");
    expect(text()).toContain("Last refusal: the plugin did not accept the result");
    expect(text()).toContain("<b>no links</b>");
    expect(text()).toContain("There is no result yet");
    await next({ state: "agent_checking" });
    expect(text()).toContain("The plugin checks the work");
    await next({ state: "needs_human", attempt: 3 }); // the user can still retry it
    expect(text()).toContain("The agent is stopped");
    await next({ state: "done", result: "ready" });
    expect(dialog().getByText("ready")).toBeTruthy();
    const last = asked.mock.calls.length;
    await vi.advanceTimersByTimeAsync(9000);
    expect(asked).toHaveBeenCalledTimes(last);
  });

  test("a failed reading is told, keeps what is there and is tried again", async () => {
    let answer: () => object = () => run({ state: "agent_working", result: null });
    await openResult(() => answer());
    answer = () => json({ error: "the files of the agent run are damaged" }, 500);
    await vi.advanceTimersByTimeAsync(3000);
    expect(dialog().getByRole("alert").textContent).toContain("the files of the agent run are damaged");
    expect(text()).toContain("Attempt 1 of 3");
    answer = () => run();
    await vi.advanceTimersByTimeAsync(3000);
    expect(dialog().queryByRole("alert")).toBeNull();
    expect(dialog().getByText("ready")).toBeTruthy();
  });

  test.each(["markdown", "text", "json"] as const)("HTML and a link to a script stay text: %s", async (format) => {
    const result = '"<img src=x onerror=alert(1)> <script>alert(2)</script> [press](javascript:alert(3))"';
    await openResult(() => run({ format, result }));
    const window = screen.getByRole("dialog");
    expect(window.querySelector("img, script, [onerror], a")).toBeNull();
    expect(window.textContent).toContain("<img src=x onerror=alert(1)>");
    expect(window.textContent).toContain("press");
  });

  test("JSON has indents, a large number keeps its digits, and the copy is what the agent gave", async () => {
    const writeText = vi.fn(async (_: string) => undefined);
    vi.stubGlobal("navigator", Object.assign(Object.create(navigator), { clipboard: { writeText } }));
    const result = '{"id":12345678901234567890,"list":[1]}';
    await openResult(() => run({ format: "json", result }));
    expect(screen.getByRole("dialog").querySelector("pre")!.textContent).toBe('{\n  "id": 12345678901234567890,\n  "list": [\n    1\n  ]\n}');
    await click(dialog().getByRole("button", { name: "Copy" }));
    await settle();
    expect(writeText).toHaveBeenCalledExactlyOnceWith(result);
    expect(dialog().getByRole("button", { name: "Copied" })).toBeTruthy();
  });

  test("an empty result and a lost file are not the same", async () => {
    await openResult(() => run({ result: "" }));
    expect(text()).toContain("The result is empty.");
    cleanup();
    await openResult(() => run({ result: null }));
    expect(text()).toContain("The file of the result is not there.");
  });
});

describe("after an action the panel asks for the state again", () => {
  /** Before the next poll. */
  const expectReload = async ({ loads }: Opened, act: () => Promise<unknown>) => {
    const before = loads();
    await act();
    await vi.advanceTimersByTimeAsync(2000);
    expect(loads()).toBe(before + 1);
  };
  const press = (name: string) => click(dialog().getByRole("button", { name }));

  test("more rounds: the number that was chosen, or five at once", async () => {
    const opened = await open([webshop([goalOf("g", { state: "human" }), goalOf("spent", { state: "out" })])]);
    await click(inRow("g").getByRole("button", { name: "More rounds…" }));
    await fireEvent.change(dialog().getByLabelText("How many rounds to add"), { target: { value: "10" } });
    await expectReload(opened, () => press("Give the rounds"));
    await expectReload(opened, () => click(inRow("spent").getByRole("button", { name: "5 more rounds" })));
    expect(opened.sent).toEqual([
      { action: "goal_rounds", project: "shop", id: "g", value: 10 },
      { action: "goal_rounds", project: "shop", id: "spent", value: 5 },
    ]);
  });

  test("a new task from the form", async () => {
    const opened = await open([webshop([])], { mode: "server" });
    await click(button("Give a task"));
    await fireEvent.input(dialog().getByLabelText("Title"), { target: { value: "Footer" } });
    await fireEvent.input(dialog().getByLabelText("What to do"), { target: { value: "Add a footer" } });
    await expectReload(opened, () => press("Give the task"));
    expect(opened.sent.map(({ action }) => action)).toEqual(["enqueue"]);
  });

  test("a new project", async () => {
    const found = { path: "C:/docs", name: "docs", exists: true, git: true, branch: "main", branches: ["main"], base: "main", concurrency: 2, review_concurrency: 2, origin: false, origin_url: null, registered: false, initialized: false };
    const opened = await open([webshop([])], { reply: ({ action }) => (action === "add_project" ? { key: "docs" } : found) });
    await click(button("Add project"));
    await fireEvent.input(dialog().getByLabelText("Repository folder"), { target: { value: "C:/docs" } });
    await vi.advanceTimersByTimeAsync(400);
    await expectReload(opened, () => press("Add project"));
    expect(opened.sent.at(-1)!.action).toBe("add_project");
  });

  test("the failed checks and one script run again", async () => {
    const pr = { stage: 5, state: "in_review", pr: 5, ci_checks: { sha: "abc", started_at: null, url: null, jobs: [{ name: "build", status: "failure", run_id: 7 }] } } as unknown as Partial<Task>;
    const scripts = { step_scripts: [{ hook: "after_merge", status: "fail", busy: false, scripts: [{ cmd: "build", status: "ok" }, { cmd: "deploy", status: "fail" }] }] } as unknown as Partial<Task>;
    const opened = await open([webshop([makeTask("a", pr), makeTask("b", scripts)])]);
    await click(rowOf("a").querySelector<HTMLElement>("button.ci")!);
    await expectReload(opened, () => press("Rerun failed"));
    await click(rowOf("b").querySelector<HTMLElement>("button.ci")!);
    await expectReload(opened, () => click(dialog().getAllByRole("button", { name: "Rerun" })[1]!));
    expect(opened.sent).toEqual([
      { action: "rerun_ci", project: "shop", id: "a" },
      { action: "rerun_script", project: "shop", id: "b", hook: "after_merge", index: 1 },
    ]);
  });
});

describe("a new project", () => {
  const found = (path: string, name: string) => ({
    path, name, exists: true, git: true, branch: "main", branches: ["main", "develop"], base: "develop", concurrency: 2, review_concurrency: 3, origin: false, origin_url: null, registered: false, initialized: false,
  });
  const folder = () => dialog().getByLabelText("Repository folder");
  const type = (value: string) => fireEvent.input(folder(), { target: { value } });

  test("an answer for a folder that is not in the field any more is dropped", async () => {
    const answers = new Map<string, (value: object) => void>();
    await open([webshop([])], { reply: ({ value }) => new Promise<object>((resolve) => answers.set(value as string, resolve)) });
    await click(button("Add project"));
    await type("C:/first");
    await vi.advanceTimersByTimeAsync(400);
    await type("C:/second");
    await vi.advanceTimersByTimeAsync(400);
    answers.get("C:/second")!(found("C:/second", "second"));
    await settle();
    answers.get("C:/first")!(found("C:/first", "first"));
    await settle();
    expect((dialog().getByLabelText("Project name") as HTMLInputElement).value).toBe("second");
  });

  test("a folder without a repository cannot be added", async () => {
    await open([webshop([])], { reply: () => ({ ...found("C:/x", "x"), git: false }) });
    await click(button("Add project"));
    await type("C:/x");
    await vi.advanceTimersByTimeAsync(400);
    expect(dialog().getByText(/no git repository/)).toBeTruthy();
    expect((dialog().getByRole("button", { name: "Add project" }) as HTMLButtonElement).disabled).toBe(true);
  });

  test.each([
    [{ registered: true }, /already in the service/, true],
    [{ origin: false }, /no origin — PRs and CI will not be visible/, false],
  ])("the check of the folder says: %o", async (fields, text, disabled) => {
    await open([webshop([])], { reply: () => ({ ...found("C:/x", "x"), ...fields }) });
    await click(button("Add project"));
    await type("C:/x");
    await vi.advanceTimersByTimeAsync(400);
    expect(dialog().getByText(text)).toBeTruthy();
    expect((dialog().getByRole("button", { name: "Add project" }) as HTMLButtonElement).disabled).toBe(disabled);
  });

  test("any number of sessions and reviewers can be typed, an empty or a zero one is refused", async () => {
    const { sent } = await open([webshop([])], { reply: ({ action }) => (action === "add_project" ? { key: "docs" } : found("C:/docs", "docs")) });
    await click(button("Add project"));
    const sessions = () => dialog().getByLabelText("Sessions at once") as HTMLInputElement;
    const reviewers = () => dialog().getByLabelText("Reviewers at once") as HTMLInputElement;
    const add = () => click(dialog().getByRole("button", { name: "Add project" }));
    expect([sessions().disabled, reviewers().disabled]).toEqual([true, true]);
    await type("C:/docs");
    await vi.advanceTimersByTimeAsync(400);
    expect([sessions().value, reviewers().value]).toEqual(["2", "3"]);

    await fireEvent.input(sessions(), { target: { value: "" } });
    await add();
    expect(dialog().getByRole("alert").textContent).toMatch(/Sessions at once/);
    await fireEvent.input(sessions(), { target: { value: "25" } });
    await fireEvent.input(reviewers(), { target: { value: "0" } });
    await add();
    expect(dialog().getByRole("alert").textContent).toMatch(/Reviewers at once/);
    expect(sent.some(({ action }) => action === "add_project")).toBe(false);

    await fireEvent.input(reviewers(), { target: { value: "7" } });
    await add();
    await settle();
    expect(JSON.parse(sent.at(-1)!.value as string)).toMatchObject({ concurrency: 25, review_concurrency: 7 });
  });

  test("it is selected when the state has it", async () => {
    const { panel, sent, update } = await open([webshop([])], { reply: ({ action }) => (action === "add_project" ? { key: "docs" } : found("C:/docs", "docs")) });
    await click(button("Add project"));
    await type("C:/docs");
    await vi.advanceTimersByTimeAsync(400);
    await click(dialog().getByRole("button", { name: "Add project" }));
    await settle();
    expect(JSON.parse(sent.at(-1)!.value as string)).toEqual({ path: "C:/docs", base: "develop", concurrency: 2, review_concurrency: 3, name: "docs" });
    expect(panel.ui.project).toBe("");
    await update(({ projects }) => void projects.push(makeProject({ key: "docs", name: "docs" })));
    expect(panel.ui.project).toBe("docs");
  });
});

describe("groups of projects", () => {
  const three = () => ["one", "two", "three"].map((key) => makeProject({ key, name: key }));
  const place = (key: string) => document.querySelector<HTMLElement>(`[data-drop-project="${key}"]`)!;
  const dataTransfer = () => ({ setData: () => undefined, effectAllowed: "", dropEffect: "" });
  const GROUPS = () => [{ id: "g", name: "Shop", collapsed: false, keys: ["one", "two"] }];
  const grab = (key: string) => fireEvent.dragStart(place(key).querySelector("[draggable]")!, { dataTransfer: dataTransfer() });

  test("a drop on a project joins the two; the new groups are shown at once", async () => {
    const { sent } = await open(three(), { groups: [], reply: () => ({ project_groups: [{ id: "g", name: "Shop", collapsed: false, keys: ["two", "one"] }] }) });
    await grab("one");
    await fireEvent.dragOver(place("two"), { dataTransfer: dataTransfer() });
    await fireEvent.drop(place("two"), { dataTransfer: dataTransfer() });
    await settle();
    expect(sent).toEqual([{ action: "project_groups", op: "join", key: "one", target: "two" }]);
    expect(document.querySelector("[data-drop-group=g]")).toBeTruthy();
  });

  test("a drop on the head of the column takes a project out", async () => {
    const { sent } = await open(three(), { groups: GROUPS() });
    await grab("one");
    const head = screen.getByRole("combobox", { name: "Project order" });
    await fireEvent.dragOver(head, { dataTransfer: dataTransfer() });
    await fireEvent.drop(head, { dataTransfer: dataTransfer() });
    await settle();
    expect(sent).toEqual([{ action: "project_groups", op: "leave", key: "one" }]);
  });

  test("a drag goes on while a new state comes; a drop on a project that is gone does nothing", async () => {
    const { sent, update } = await open(three(), { groups: [] });
    await grab("one");
    const target = place("two");
    await update(({ projects }) => void projects.splice(1, 1));
    expect(place("two")).toBe(target);
    await fireEvent.dragOver(target, { dataTransfer: dataTransfer() });
    await fireEvent.drop(target, { dataTransfer: dataTransfer() });
    await settle();
    expect(sent).toEqual([]);
    expect(place("two")).toBeNull();
  });

  test("no group changes without a connection", async () => {
    let works = true;
    const state = { ...makeState(three()), project_groups: GROUPS() };
    const { panel, sent } = await open([], { routes: { "GET /api/state": () => { if (!works) throw new TypeError("network"); return state; } } });
    works = false;
    await vi.advanceTimersByTimeAsync(5000);
    expect(document.querySelector("[draggable]")).toBeNull();
    await fireEvent.dblClick(screen.getByText("Shop"));
    expect(screen.queryByLabelText("Group name")).toBeNull();
    const fold = button("Collapse group Shop") as HTMLButtonElement;
    expect(fold.disabled).toBe(true);
    await click(fold);
    await boardOf(panel).changeGroups({ op: "rename", id: "g", value: "Store" }); // a name typed before the connection went away
    expect(sent).toEqual([]);
  });

  describe("on the server", () => {
    const on = (id: string, name: string, groups: boolean) => makeProject({ key: `${id}/${name}`, name, node: { id, name: `pc-${id}`, online: true, ...(groups && { groups }) } });
    const shop = { id: "n1/g", name: "Shop", collapsed: false, keys: ["n1/one", "n1/two"] };
    const tools = { id: "n3/g", name: "Tools", collapsed: false, keys: ["n3/one", "n3/two"] };
    const all = () => [on("n1", "one", true), on("n1", "two", true), on("n1", "three", true), on("n2", "old", false), on("n3", "one", true), on("n3", "two", true)];
    const drop = async (target: HTMLElement) => {
      await fireEvent.dragOver(target, { dataTransfer: dataTransfer() });
      await fireEvent.drop(target, { dataTransfer: dataTransfer() });
      await settle();
    };

    test("only the projects of a computer that knows groups can be dragged, and only within it", async () => {
      const { sent } = await open(all(), { mode: "server", groups: [shop, tools] });
      expect(place("n2/old")).toBeNull();
      expect(document.querySelectorAll("[draggable]")).toHaveLength(5);
      await grab("n1/three");
      await drop(place("n3/one"));
      await grab("n1/three");
      await drop(document.querySelector<HTMLElement>("[data-drop-group='n3/g']")!);
      expect(sent).toEqual([]);
      await grab("n1/three");
      await drop(document.querySelector<HTMLElement>("[data-drop-group='n1/g']")!);
      expect(sent).toEqual([{ action: "project_groups", op: "join", key: "n1/three", target: "n1/g", project: "n1/three" }]);
    });

    test("a change replaces the groups of its computer only, and a row names the computer", async () => {
      const { panel, sent } = await open(all(), { mode: "server", groups: [shop, tools], reply: () => ({ project_groups: [{ ...shop, collapsed: true }] }) });
      await click(button("Collapse group pc-n1 / Shop"));
      await settle();
      expect(sent).toEqual([{ action: "project_groups", op: "collapse", id: "n1/g", value: true, project: "n1/one" }]);
      expect(panel.store.state!.project_groups).toEqual([tools, { ...shop, collapsed: true }]);
    });

    test("one computer is not named", async () => {
      await open(all().slice(0, 3), { mode: "server", groups: [shop] });
      expect(button("Collapse group Shop")).toBeTruthy();
    });
  });

  test("a group folds and unfolds", async () => {
    const { sent } = await open(three(), { groups: GROUPS(), reply: ({ value }) => ({ project_groups: [{ ...GROUPS()[0]!, collapsed: value }] }) });
    await click(button("Collapse group Shop"));
    await settle();
    expect(place("one")).toBeNull();
    await click(button("Expand group Shop"));
    await settle();
    expect(place("one")).toBeTruthy();
    expect(sent.map(({ op, id, value }) => [op, id, value])).toEqual([["collapse", "g", true], ["collapse", "g", false]]);
  });

  const rename = async () => {
    await fireEvent.dblClick(screen.getByText("Shop"));
    return screen.getByLabelText("Group name") as HTMLInputElement;
  };

  test("a new name: Enter or leaving the field saves it, once", async () => {
    const { sent } = await open(three(), { groups: GROUPS() });
    let field = await rename();
    await fireEvent.input(field, { target: { value: " Store " } });
    await fireEvent.keyDown(field, { key: "Enter" });
    await settle();
    field = await rename();
    await fireEvent.input(field, { target: { value: "Market" } });
    field.blur();
    await settle();
    expect(sent.map(({ op, value }) => [op, value])).toEqual([["rename", "Store"], ["rename", "Market"]]);
  });

  test("Escape, an empty and an unchanged name send nothing", async () => {
    const { sent } = await open(three(), { groups: GROUPS() });
    for (const [value, key] of [["Store", "Escape"], ["  ", "Enter"], ["Shop", "Enter"]] as const) {
      const field = await rename();
      await fireEvent.input(field, { target: { value } });
      await fireEvent.keyDown(field, { key });
      await settle();
      expect(screen.queryByLabelText("Group name")).toBeNull();
    }
    expect(sent).toEqual([]);
  });

  test("a new state leaves the field with its text and focus", async () => {
    const { update } = await open(three(), { groups: GROUPS() });
    const field = await rename();
    await fireEvent.input(field, { target: { value: "Sto" } });
    await update(({ projects }) => void projects.unshift(makeProject({ key: "zero", name: "zero" })));
    expect(screen.getByLabelText("Group name")).toBe(field);
    expect(field.value).toBe("Sto");
    expect(document.activeElement).toBe(field);
  });
});

describe("the way to a task", () => {
  test("it opens the tab, all projects, the folded project, the goal and the finished tasks", async () => {
    const tasks = [goalOf("g", { log: [{ round: 1, summary: "", tasks: ["inside"], total: 1, merged: 1 }] }), makeTask("inside", { goal: "g", goal_round: 1, state: "merged" }), makeTask("done", { state: "merged" })];
    const { panel } = await open([webshop(tasks), makeProject({ key: "docs", name: "docs" })]);
    const board = boardOf(panel);
    for (const id of ["inside", "done"]) {
      board.toggleProject("shop", false);
      panel.ui.select({ project: "docs" });
      panel.ui.showTab("events");
      await tick();
      scrolled.mockClear();
      await board.goTo("shop", id);
      expect(panel.ui.tab).toBe("tasks");
      expect(panel.ui.project).toBe("");
      expect(rowOf(id)).toBeTruthy();
    }
    expect(scrolled).toHaveBeenCalled();
    expect(board.highlight).not.toBeNull();
    await vi.advanceTimersByTimeAsync(2500);
    expect(board.highlight).toBeNull();
  });

  test("it opens the finished tasks of the current round", async () => {
    const { panel } = await open([webshop([goalOf("g"), makeTask("ready", { goal: "g", goal_round: 2, state: "merged" }), makeTask("live", { goal: "g", goal_round: 2 })])]);
    const fold = () => button("Finished tasks: 1 (merged 1)");
    expect(fold().getAttribute("aria-expanded")).toBe("false");
    expect(rowOf("ready")).toBeUndefined();
    expect(rowOf("live")).toBeTruthy();
    await boardOf(panel).goTo("shop", "ready");
    expect(fold().getAttribute("aria-expanded")).toBe("true");
    expect(boardOf(panel).highlight).toBe(rowOf("ready").dataset.row);
    await click(fold());
    expect(rowOf("ready")).toBeUndefined();
  });

  test("a round with only finished tasks shows the line alone", async () => {
    await open([webshop([goalOf("g"), makeTask("ready", { goal: "g", goal_round: 2, state: "done" })])]);
    expect(button("Finished tasks: 1 (done 1)")).toBeTruthy();
    expect(screen.queryByText(/The tasks of round 2 are running/)).toBeNull();
  });

  test("expanded finished tasks render inside a scrollable history container", async () => {
    const ended = Array.from({ length: 8 }, (_, index) => makeTask(`done-${index + 1}`, { state: "merged" }));
    await open([webshop(ended)]);
    await click(button("Finished tasks: 8 (merged 8)"));
    const list = rowOf("done-1").parentElement;
    expect(list?.classList.contains("rows")).toBe(true);
    expect(list?.classList.contains("finished")).toBe(true);
    expect(list?.querySelectorAll("[data-row]")).toHaveLength(8);
  });

  test("a click on a task card or its id in current steps opens the session chat", async () => {
    const item = { key: "w1", kind: "claude" as const, sid: "w1", role: "worker", step: 3, round: null, half: null, label: "", started_at: null, state: "working", tool: "claude", model: "opus", effort: "high" };
    const { panel } = await open([webshop([makeTask("a", { stage: 3, title: "Fix layout", session_steps: { items: [item], rounds: [] } })])]);
    const card = document.querySelector<HTMLElement>("[data-step$='|a']")!;
    await click(within(card).getByRole("button", { name: "a" }));
    expect(openSession).toHaveBeenCalledWith(panel, "shop", "a", "w1");
    vi.mocked(openSession).mockClear();
    await click(within(card).getByText("Fix layout"));
    expect(openSession).toHaveBeenCalledWith(panel, "shop", "a", "w1");
    expect(boardOf(panel).highlight).toBeNull();
  });

  test("a click on a goal card in current steps opens the goal session chat", async () => {
    const { panel } = await open([webshop([goalOf("g", { state: "human" }, { title: "Ship release", session: { role: "goal", id: "g1", state: "waiting", waiting: true } })])]);
    const card = document.querySelector<HTMLElement>("[data-step$='|g']")!;
    await click(within(card).getByText("Ship release"));
    expect(openSession).toHaveBeenCalledWith(panel, "shop", "g", undefined);
  });

  test("the secondary board button on a current steps card jumps to the row without opening chat", async () => {
    const { panel } = await open([webshop([makeTask("a", { depends_on: [] }), makeTask("b")])]);
    const card = document.querySelector<HTMLElement>("[data-step$='|a']")!;
    await click(within(card).getByRole("button", { name: "Show the task on the board" }));
    await tick();
    expect(openSession).not.toHaveBeenCalled();
    expect(boardOf(panel).highlight).toBe(rowOf("a").dataset.row);
    expect(scrolled).toHaveBeenCalled();
  });

  test("nested buttons and PR links inside a current steps card do not open chat", async () => {
    await open([webshop([makeTask("a", { state: "needs_human", needs: "Approve plan", pr: 415, pr_url: "https://example.test/pr/415" })])]);
    const card = document.querySelector<HTMLElement>("[data-step$='|a']")!;
    await click(within(card).getByRole("link", { name: "PR #415" }));
    expect(openSession).not.toHaveBeenCalled();
    await click(within(card).getByRole("button", { name: "Cancel" }));
    expect(openSession).not.toHaveBeenCalled();
  });

  test("current steps card falls back to showing the row when chats are disabled on the server", async () => {
    const { panel } = await open([webshop([makeTask("a", { title: "Server task" })])], { mode: "server" });
    const card = document.querySelector<HTMLElement>("[data-step$='|a']")!;
    await click(within(card).getByText("Server task"));
    await tick();
    expect(openSession).not.toHaveBeenCalled();
    expect(boardOf(panel).highlight).toBe(rowOf("a").dataset.row);
    expect(scrolled).toHaveBeenCalled();
  });

  test("current steps cards show task and goal titles once", async () => {
    await open([webshop([
      makeTask("run-task", { state: "working", title: "Fix login redirect" }),
      makeTask("wait-task", { state: "needs_human", needs: "Approve plan", title: "Approve migration" }),
      { ...goalOf("g"), title: "Ship release" },
    ])]);
    const runCard = document.querySelector<HTMLElement>("[data-step$='|run-task']")!;
    const waitCard = document.querySelector<HTMLElement>("[data-step$='|wait-task']")!;
    const goalCard = document.querySelector<HTMLElement>("[data-step$='|g']")!;
    expect(within(runCard).getByText("Fix login redirect")).toBeTruthy();
    expect(within(waitCard).getAllByText(/Approve migration/)).toHaveLength(1);
    expect(within(goalCard).getByText("Ship release")).toBeTruthy();
  });

  test("switching projects on the left keeps current steps on all projects", async () => {
    const second = { ...webshop([makeTask("b")]), key: "other", name: "Other" };
    await open([webshop([makeTask("a")]), second]);
    expect(document.querySelector("[data-step$='|a']")).toBeTruthy();
    expect(document.querySelector("[data-step$='|b']")).toBeTruthy();
    await click(screen.getByRole("button", { name: /^Other/ }));
    expect(screen.getByRole("radio", { name: "All projects", checked: true })).toBeTruthy();
    expect(document.querySelector("[data-step$='|a']")).toBeTruthy();
    expect(document.querySelector("[data-step$='|b']")).toBeTruthy();
  });

  test("Escape closes the window of the row first, then the highlight, and gives the focus back", async () => {
    const { panel } = await open([webshop([makeTask("a"), makeTask("b")])]);
    const board = boardOf(panel);
    board.toggleHighlight(rowOf("a").dataset.row as never, rowOf("a").dataset.row as never);
    const steps = inRow("a").getByRole("button", { name: /All steps/ });
    await click(steps);
    await fireEvent.keyDown(document.body, { key: "Escape" });
    expect(screen.queryByRole("dialog")).toBeNull();
    expect(document.activeElement).toBe(steps);
    expect(board.highlight).not.toBeNull();
    await fireEvent.keyDown(document.body, { key: "Escape" });
    expect(board.highlight).toBeNull();
  });

  test("a press outside closes the window of a row and does its own work", async () => {
    await open([webshop([makeTask("a"), makeTask("b")])]);
    await click(inRow("a").getByRole("button", { name: /All steps/ }));
    const other = inRow("b").getByRole("button", { name: /All steps/ });
    await fireEvent.mouseDown(other);
    await click(other);
    expect(screen.getAllByRole("dialog")).toHaveLength(1);
    expect(rowOf("b").contains(screen.getByRole("dialog"))).toBe(true);
  });
});

test.each(["board", "rows", "goalhuman"] as const)("the header, the list and the title of the steps count the same: %s", async (name) => {
  await open([], { routes: { "GET /api/state": () => fixture(name) } });
  const waiting = within(screen.getByRole("tab", { name: /^Current steps/ })).getByTitle(/^Waiting for you:/).textContent!;
  expect(screen.getByRole("button", { name: /^All projects/, pressed: true }).textContent).toContain(`waiting for you: ${waiting}`);
});

test("a refusal of the backend is shown and the row works again", async () => {
  await open([webshop([makeTask("a")])], { routes: { "POST /api/action": () => json({ error: "the queue is locked" }, 409) } });
  await choose("a", "Pause");
  await settle();
  expect(screen.getAllByText(/the queue is locked/).length).toBeGreaterThan(0);
});

describe("inline project rename", () => {
  const nameText = (key: string) => document.querySelector<HTMLElement>(`.project-row[data-drop-project="${key}"] .name-text`)
    ?? [...document.querySelectorAll<HTMLElement>(".project-row .name-text")].find((el) => el.textContent === key)!;

  test("unselected click selects only; clicking .name-text of selected project opens rename; clicking outside .name-text does not", async () => {
    const { panel } = await open([webshop([], { repo: "webshop" }), makeProject({ key: "api", name: "api", repo: "api" })]);
    const el = nameText("webshop");
    await click(el);
    expect(panel.ui.project).toBe("shop");
    expect(screen.queryByLabelText("Project name")).toBeNull();

    // clicking <b> outside .name-text does not open rename
    await click(el.parentElement!);
    expect(screen.queryByLabelText("Project name")).toBeNull();

    // clicking .name-text when already selected opens rename
    await click(el);
    const input = screen.getByLabelText("Project name") as HTMLInputElement;
    expect(input.value).toBe("webshop");
    expect(document.activeElement).toBe(input);
  });

  test("Enter and blur commit; empty resets; unchanged and Escape+blur send nothing", async () => {
    const { panel, sent } = await open([webshop([], { repo: "webshop" })], {
      reply: (req) => {
        const value = req.value as { set?: { name?: string }; reset?: string[] };
        if (value.reset?.includes("name")) return { project_name: "webshop" };
        return { project_name: value.set?.name };
      },
    });
    panel.ui.select({ project: "shop" });
    await tick();

    // Enter commits
    await click(nameText("webshop"));
    let input = screen.getByLabelText("Project name") as HTMLInputElement;
    await fireEvent.input(input, { target: { value: "  Storefront  " } });
    await fireEvent.keyDown(input, { key: "Enter" });
    await settle();
    expect(panel.store.state!.projects[0]!.name).toBe("Storefront");

    // Unchanged sends nothing
    await click(nameText("Storefront"));
    input = screen.getByLabelText("Project name") as HTMLInputElement;
    await fireEvent.keyDown(input, { key: "Enter" });
    await settle();

    // Escape cancels and subsequent blur is ignored
    await click(nameText("Storefront"));
    input = screen.getByLabelText("Project name") as HTMLInputElement;
    await fireEvent.input(input, { target: { value: "Cancelled" } });
    await fireEvent.keyDown(input, { key: "Escape" });
    input.blur();
    await settle();
    expect(screen.queryByLabelText("Project name")).toBeNull();
    expect(panel.store.state!.projects[0]!.name).toBe("Storefront");

    // Blur commits
    await click(nameText("Storefront"));
    input = screen.getByLabelText("Project name") as HTMLInputElement;
    await fireEvent.input(input, { target: { value: "Market" } });
    input.blur();
    await settle();
    expect(panel.store.state!.projects[0]!.name).toBe("Market");

    // Empty resets back to folder name
    await click(nameText("Market"));
    input = screen.getByLabelText("Project name") as HTMLInputElement;
    await fireEvent.input(input, { target: { value: "   " } });
    await fireEvent.keyDown(input, { key: "Enter" });
    await settle();
    expect(panel.store.state!.projects[0]!.name).toBe("webshop");

    expect(sent.map(({ action, project, value }) => ({ action, project, value }))).toEqual([
      { action: "set_project_config", project: "shop", value: { set: { name: "Storefront" } } },
      { action: "set_project_config", project: "shop", value: { set: { name: "Market" } } },
      { action: "set_project_config", project: "shop", value: { reset: ["name"] } },
    ]);
  });

  test("row order stays frozen during rename and API error keeps old name", async () => {
    const { panel, update } = await open([webshop([], { repo: "webshop" })], {
      reply: () => json({ error: "disk full" }, 500),
    });
    panel.ui.select({ project: "shop" });
    await tick();

    await click(nameText("webshop"));
    const input = screen.getByLabelText("Project name") as HTMLInputElement;
    await fireEvent.input(input, { target: { value: "Broken" } });
    await update(({ projects }) => void projects.unshift(makeProject({ key: "aaa", name: "aaa" })));
    expect(screen.getByLabelText("Project name")).toBe(input);
    expect(input.value).toBe("Broken");
    expect(document.activeElement).toBe(input);

    await fireEvent.keyDown(input, { key: "Enter" });
    await settle();
    expect(panel.store.state!.projects.find((p) => p.key === "shop")!.name).toBe("webshop");
    expect(screen.getAllByText(/disk full/).length).toBeGreaterThan(0);
  });

  test("Hub node prefix stays visible in overlay and is not part of the editable input", async () => {
    const hubProject = makeProject({ key: "n1:shop", name: "webshop", repo: "webshop", node: { id: "n1", name: "mac", online: true } });
    const { panel } = await open([hubProject], { mode: "server" });
    panel.ui.select({ project: "n1:shop" });
    await tick();

    // clicking prefix does not start rename
    await click(document.querySelector<HTMLElement>(".project-row .prefix")!);
    expect(screen.queryByLabelText("Project name")).toBeNull();

    // clicking .name-text starts rename with prefix rendered in overlay
    await click(document.querySelector<HTMLElement>(".project-row .name-text")!);
    const overlay = document.querySelector<HTMLElement>(".rename-overlay")!;
    expect(overlay.querySelector(".prefix")!.textContent).toBe("mac / ");
    expect((overlay.querySelector("input") as HTMLInputElement).value).toBe("webshop");
  });

  test("rename is disabled on error, offline node, phone, and connection trouble", async () => {
    const offline = makeProject({ key: "off", name: "off", node: { id: "n2", name: "box", online: false } });
    const broken = makeProject({ key: "bad", name: "bad", error: "no config" });
    const ok = webshop([], { repo: "webshop" });
    const { panel } = await open([ok, offline, broken], { mode: "server" });

    for (const key of ["off", "bad"]) {
      panel.ui.select({ project: key });
      await tick();
      await click(nameText(key));
      expect(screen.queryByLabelText("Project name")).toBeNull();
    }

    panel.ui.select({ project: "shop" });
    resizeTo(390);
    await tick();
    expect(boardOf(panel).canRename(ok)).toBe(false);

    resizeTo(1200);
    panel.store.trouble = { message: "offline" };
    await tick();
    await click(nameText("webshop"));
    expect(screen.queryByLabelText("Project name")).toBeNull();
  });

  test("cross-project dependencies resolve via repo even when a project is renamed to another project's folder", async () => {
    const projA = makeProject({
      key: "a",
      name: "core",
      repo: "app",
      tasks: [makeTask("feat", { state: "new", stage: 0, depends_on: ["core/t1"], waits_for: ["core/t1"] })],
    });
    const projB = makeProject({
      key: "b",
      name: "Core Library",
      repo: "core",
      tasks: [makeTask("t1", { state: "in_progress", title: "Base API" })],
    });
    const { panel } = await open([projA, projB]);
    const blocker = depsOf(panel.store.state).blockers(projA, projA.tasks![0]!)[0]!;
    expect(blocker.ref).toBe("b|t1");
    expect(blocker.task?.title).toBe("Base API");
  });
});
