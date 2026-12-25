import { afterEach, beforeEach, describe, expect, test, vi } from "vitest";
import { fakePanel, fixture, json, type Routes } from "../fixtures/index.ts";
import { toasts } from "../kit/toast.svelte.ts";
import { setLang } from "./lang.svelte.ts";
import { Links } from "./links.ts";
import type { Panel, PanelOptions } from "./panel.svelte.ts";
import { findTask } from "./tasks.ts";
import type { PanelState, Task } from "./types.ts";

let state: PanelState;
let project: string;
let task: Task;
let stop: () => void = () => undefined;
const action = vi.fn<(request: { url: string; body: unknown }) => object>();

beforeEach(() => {
  vi.useFakeTimers();
  setLang("en");
  localStorage.clear();
  toasts.hide();
  history.replaceState(null, "", "/");
  action.mockReset().mockReturnValue({ ok: true });
  state = fixture("board");
  const owner = state.projects.find((item) => item.tasks?.some((one) => one.state === "in_progress" && one.session?.id))!;
  project = owner.key;
  task = owner.tasks!.find((one) => one.state === "in_progress" && one.session?.id)!;
});
afterEach(() => {
  stop();
  vi.useRealTimers();
});

async function open(routes: Routes = {}, options: Partial<PanelOptions> = {}): Promise<Panel> {
  const panel = fakePanel({ "GET /api/state": () => structuredClone(state), "POST /api/action": action, ...routes }, options);
  stop = panel.start();
  await vi.advanceTimersByTimeAsync(0);
  return panel;
}
const reload = async (panel: Panel) => {
  await panel.store.load();
};

describe("busy", () => {
  test("a pressed task stays busy until its state changes, not when another field does", async () => {
    const { actions, ...panel } = await open();
    await actions.act({ action: "hold", project, id: task.id });
    expect(actions.isBusy(project, task.id)).toBe(true);
    expect(actions.isBusy(project)).toBe(false);
    task.activity = "something else";
    await reload(panel as Panel);
    expect(actions.isBusy(project, task.id)).toBe(true);
    task.hold = { at: state.now, reason: "manual" };
    await reload(panel as Panel);
    expect(actions.isBusy(project, task.id)).toBe(false);
    task.hold = null; // back to the same look: the old press must not come back
    await reload(panel as Panel);
    expect(actions.isBusy(project, task.id)).toBe(false);
  });

  test("it ends after three minutes without a change", async () => {
    const { actions } = await open();
    await actions.act({ action: "retry", project, id: task.id });
    await vi.advanceTimersByTimeAsync(179_000);
    expect(actions.isBusy(project, task.id)).toBe(true);
    await vi.advanceTimersByTimeAsync(2_000);
    expect(actions.isBusy(project, task.id)).toBe(false);
  });

  test("queue actions share one mark of the project", async () => {
    const { actions } = await open();
    await actions.act({ action: "pause", project });
    expect(actions.isBusy(project)).toBe(true);
    expect(actions.isBusy(project, task.id)).toBe(false);
  });

  test("a failed action frees the button and says why", async () => {
    action.mockReturnValue(json({ error: "no such task" }, 404));
    const { actions } = await open();
    await actions.act({ action: "retry", project, id: task.id });
    expect(actions.isBusy(project, task.id)).toBe(false);
    expect(toasts).toMatchObject({ text: "Failed: no such task", error: true });
  });

  test("a cancel also holds the dependent tasks of the same project", async () => {
    const { actions } = await open();
    const other = state.projects.find((item) => item.key === project)!.tasks!.find((one) => one !== task)!;
    await actions.act({ action: "cancel", project, id: task.id, value: JSON.stringify({ confirmed: [other.id, "elsewhere/x"] }) });
    expect(actions.isBusy(project, other.id)).toBe(true);
    expect(localStorage.getItem("aiflow.busy")).not.toContain("elsewhere");
  });

  test.each([
    [{ queued: true }, "The cancel applies after the current queue pass"],
    [{ warnings: ["the PR is still open"] }, "Cancelled, but: the PR is still open"],
    [{ cancelled: ["a", "b", "c"] }, "Tasks cancelled: 3"],
  ])("a cancel says how it went: %o", async (result, text) => {
    action.mockReturnValue(json(result));
    const { actions } = await open();
    await actions.act({ action: "cancel", project, id: task.id });
    expect(toasts.text).toBe(text);
  });

  test("the mark survives a reload and reaches the other windows", async () => {
    const first = await open();
    await first.actions.act({ action: "retry", project, id: task.id });
    const saved = localStorage.getItem("aiflow.busy")!;
    stop();
    const second = await open();
    expect(second.actions.isBusy(project, task.id)).toBe(true);
    window.dispatchEvent(new StorageEvent("storage", { key: "aiflow.busy", newValue: "[]" }));
    expect(second.actions.isBusy(project, task.id)).toBe(false);
    window.dispatchEvent(new StorageEvent("storage", { key: "aiflow.busy", newValue: saved }));
    expect(second.actions.isBusy(project, task.id)).toBe(true);
    window.dispatchEvent(new StorageEvent("storage", { key: "aiflow.busy", newValue: "{broken" }));
    expect(second.actions.isBusy(project, task.id)).toBe(false);
  });

  test("on the server the task is busy while its command runs", async () => {
    state = fixture("board", "server");
    const owner = state.projects.find((item) => item.tasks?.length)!;
    const id = owner.tasks![0]!.id;
    action.mockReturnValue(json({ queued: true, command: "c1" }, 202));
    const { actions } = await open({ "GET /api/commands/c1": () => ({ status: "done", result: { ok: true, data: {} } }) }, { mode: "server" });
    const done = actions.act({ action: "amend", project: owner.key, id, value: "text" });
    await vi.advanceTimersByTimeAsync(0);
    expect(actions.isBusy(owner.key, id)).toBe(true);
    await vi.advanceTimersByTimeAsync(2000);
    await done;
    expect(actions.isBusy(owner.key, id)).toBe(false);
  });
});

test("resume says when a reason of the pause stays", async () => {
  state.projects.find((item) => item.key === project)!.paused = { reasons: ["limit"], kept: [{ reason: "limit", lifts: "the limit resets at 12:00" }] };
  const { actions } = await open();
  await actions.act({ action: "resume", project });
  expect(toasts.text).toBe("The queue is still stopped: the limit resets at 12:00");
});

test("resume names the subscriptions that still wait for the permission at a limit", async () => {
  state.limits!.holds = [{ provider: "claude", name: "Claude", at: state.now, waiting: 1, windows: [] }];
  const { actions } = await open();
  await actions.act({ action: "resume", project });
  expect(toasts.text).toBe("Queue resumed. At a limit, waiting for your permission: Claude — “Allow the work” below the list of projects");
});

test("when the terminal does not open, the command goes to the clipboard", async () => {
  const writeText = vi.fn(async () => undefined);
  vi.stubGlobal("navigator", { clipboard: { writeText } });
  action.mockReturnValue(json({ error: "no terminal", command: "claude attach 1" }, 500));
  const { actions } = await open();
  await actions.act({ action: "open_session", project, id: task.id });
  expect(writeText).toHaveBeenCalledWith("claude attach 1");
  expect(toasts.text).toContain("claude attach 1");
  vi.unstubAllGlobals();
});

describe("notification links", () => {
  const openSession = vi.fn();
  const openProjectChat = vi.fn();
  const openAddProject = vi.fn();
  async function follow(hash: string, options: Partial<PanelOptions> = {}, routes: Routes = {}): Promise<Panel> {
    for (const mock of [openSession, openProjectChat, openAddProject]) mock.mockClear();
    stop(); // the page of an earlier link must not follow this address too
    const panel = await open(routes, options);
    panel.ui.showTab("events");
    const links = new Links({ ...panel, openSession, openProjectChat, openAddProject });
    const stopPanel = stop;
    const stopLinks = links.start();
    stop = () => { stopLinks(); stopPanel(); };
    location.hash = hash;
    links.open();
    await vi.advanceTimersByTimeAsync(0);
    return panel;
  }

  test("approve needs the token, can be undone, and leaves the address clean", async () => {
    action.mockReturnValueOnce({ ok: true, undo: "u1" }).mockReturnValueOnce({ ok: true, cmd: "approve" });
    const { actions, ui } = await follow(`#approve=${task.id}&project=${project}&k=token`);
    expect(ui.tab).toBe("tasks");
    expect(location.hash).toBe("#tasks");
    expect(action.mock.lastCall![0].body).toEqual({ action: "approve", project, id: task.id, later: true });
    expect(actions.isBusy(project, task.id)).toBe(true);
    toasts.undo!.run();
    await vi.advanceTimersByTimeAsync(0);
    expect(action.mock.lastCall![0].body).toEqual({ action: "undo", project, id: task.id, value: "u1" });
    expect(actions.isBusy(project, task.id)).toBe(false);
    expect(toasts.text).toBe("Plan approval cancelled");
  });

  test.each(["approve=x", "retry=x", "fixbase=1", "acceptred=1"])("%s with a wrong token does nothing", async (asked) => {
    await follow(`#${asked}&project=${project}&k=old`);
    expect(action).not.toHaveBeenCalled();
    expect(toasts.text).toContain("out of date");
  });

  test("an answer about a red branch is an action of the queue", async () => {
    await follow(`#fixbase=1&project=${project}&k=token`);
    expect(action.mock.lastCall![0].body).toEqual({ action: "fix_base", project });
  });

  test("open goes to the session at once, or when the session starts", async () => {
    await follow(`#open=${task.id}&project=${project}`);
    expect(openSession).toHaveBeenCalledExactlyOnceWith(project, task.id);

    const { session } = task;
    task.session = null;
    const panel = await follow(`#open=${task.id}&project=${project}`);
    expect(openSession).not.toHaveBeenCalled();
    task.session = session;
    await panel.store.load();
    await panel.store.load();
    expect(openSession).toHaveBeenCalledExactlyOnceWith(project, task.id);
  });

  test("the wait for a session ends after 15 minutes and with the task", async () => {
    task.session = null;
    await follow(`#open=${task.id}&project=${project}`);
    await vi.advanceTimersByTimeAsync(15 * 60_000 + 6_000);
    expect(toasts.text).toContain("never started");

    const panel = await follow(`#open=${task.id}&project=${project}`);
    findTask(state, project, task.id)!.state = "cancelled";
    await panel.store.load();
    expect(toasts.text).toContain("never started");
    expect(openSession).not.toHaveBeenCalled();
  });

  test("the server opens no sessions", async () => {
    await follow(`#open=${task.id}&project=${project}`, { mode: "server" });
    expect(openSession).not.toHaveBeenCalled();
  });

  test("a link to a project opens the chat of its coordinator, once", async () => {
    await follow(`#chat=1&project=${project}`);
    expect(openProjectChat).toHaveBeenCalledExactlyOnceWith(project);
    expect(location.hash).toBe("#tasks");
  });

  test("a project that is gone: a word about it, and nothing opens", async () => {
    await follow("#chat=1&project=0123456789");
    expect(openProjectChat).not.toHaveBeenCalled();
    expect(toasts.text).toContain("no longer in the panel");
  });

  test("a link that comes before the first state waits for it", async () => {
    let works = false;
    const panel = await follow(`#chat=1&project=${project}`, {}, { "GET /api/state": () => { if (!works) throw new TypeError("network"); return structuredClone(state); } });
    expect(openProjectChat).not.toHaveBeenCalled();
    expect(location.hash).toContain("chat=1");
    works = true;
    await panel.store.load();
    expect(openProjectChat).toHaveBeenCalledExactlyOnceWith(project);
  });

  test("“Add project” opens its window only with the service", async () => {
    await follow("#add-project=1");
    expect(openAddProject).toHaveBeenCalledOnce();
    expect(location.hash).toBe("#tasks");
    state.service = false;
    await follow("#add-project=1");
    expect(openAddProject).not.toHaveBeenCalled();
    expect(location.hash).toBe("#tasks");
  });

  test.each(["chat=1", "add-project=1"])("the server ignores %s", async (asked) => {
    await follow(`#${asked}&project=${project}`, { mode: "server" });
    expect(openProjectChat).not.toHaveBeenCalled();
    expect(openAddProject).not.toHaveBeenCalled();
  });
});
