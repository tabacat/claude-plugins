import { afterEach, beforeEach, expect, test, vi } from "vitest";
import { FakeConnections } from "../fixtures/connections.ts";
import { fakePanel, fixture, json } from "../fixtures/index.ts";
import { toasts } from "../kit/toast.svelte.ts";
import type { Panel } from "./panel.svelte.ts";
import { lang, setLang } from "./lang.svelte.ts";
import type { PanelState } from "./types.ts";

// The store of the server, which polls; what both modes do. The socket of the local panel is in live.test.ts.
let stop: () => void = () => undefined;
let hidden = false;

beforeEach(() => {
  setLang("en");
  vi.useFakeTimers();
  hidden = false;
  vi.spyOn(document, "hidden", "get").mockImplementation(() => hidden);
});
afterEach(() => {
  stop();
  vi.useRealTimers();
});

const state = (version: string): PanelState => ({ ...fixture("noprojects"), version });
const server = { mode: "server" } as const;
const start = (panel: Panel) => {
  stop = panel.start();
  return vi.advanceTimersByTimeAsync(0);
};

test("the calls during a request share one more request, and end with its answer", async () => {
  const answers: ((state: PanelState) => void)[] = [];
  const { store } = fakePanel({ "GET /api/state": () => new Promise<PanelState>((resolve) => answers.push(resolve)) }, server);
  const ended: string[] = [];
  const load = (name: string) => void store.load().then(() => ended.push(name));
  load("first");
  load("second");
  load("third");
  await vi.advanceTimersByTimeAsync(0);
  expect(answers).toHaveLength(1);

  answers[0]!(state("old"));
  await vi.advanceTimersByTimeAsync(0);
  expect(ended).toEqual(["first"]); // the answer in flight can be older than the change of the later calls
  expect(answers).toHaveLength(2);

  answers[1]!(state("new"));
  await vi.advanceTimersByTimeAsync(0);
  expect(ended).toEqual(["first", "second", "third"]);
  expect(answers).toHaveLength(2);
  expect(store.state?.version).toBe("new");
});

test("a failed request blocks neither the one that waits nor a later one", async () => {
  let asked = 0;
  const { store } = fakePanel({ "GET /api/state": () => {
    if (++asked === 1) throw new TypeError("network");
    return state(String(asked));
  } }, server);
  await Promise.all([store.load(), store.load()]);
  expect(store.state?.version).toBe("2");
  await store.load();
  expect(store.state?.version).toBe("3");
});

test("without a connection the last data stays, and the next answer ends the trouble", async () => {
  let reply: () => object = () => state("1");
  const panel = fakePanel({ "GET /api/state": () => reply() }, server);
  await start(panel);
  const { dataAt } = panel.store;
  reply = () => { throw new TypeError("network"); };
  await vi.advanceTimersByTimeAsync(5000);
  expect(panel.store).toMatchObject({ trouble: { message: null }, dataAt });
  expect(panel.store.state?.version).toBe("1");
  reply = () => json({ error: "the queue is locked" }, 500);
  await vi.advanceTimersByTimeAsync(5000);
  expect(panel.store.trouble).toEqual({ message: "the queue is locked" });
  reply = () => state("2");
  await vi.advanceTimersByTimeAsync(5000);
  expect(panel.store.trouble).toBeNull();
  expect(panel.store.state?.version).toBe("2");
});

test("it asks every 5 s, every 15 s in the background, and at once when the page comes back", async () => {
  const ask = vi.fn(() => state("1"));
  await start(fakePanel({ "GET /api/state": ask }, { mode: "server" }));
  await vi.advanceTimersByTimeAsync(10_000);
  expect(ask).toHaveBeenCalledTimes(3);
  hidden = true;
  await vi.advanceTimersByTimeAsync(30_000);
  expect(ask).toHaveBeenCalledTimes(5);
  hidden = false;
  document.dispatchEvent(new Event("visibilitychange"));
  await vi.advanceTimersByTimeAsync(0);
  expect(ask).toHaveBeenCalledTimes(6);
  window.dispatchEvent(new Event("focus")); // the same return to the page
  expect(ask).toHaveBeenCalledTimes(6);
});

test("the merge of the last live task is announced once: the board becomes empty", async () => {
  const now = fixture("board");
  const project = now.projects.find(({ tasks }) => tasks?.length)!;
  const task = project.tasks!.find(({ state }) => !["merged", "done", "cancelled"].includes(state))!;
  project.tasks = [task];
  now.projects = [project];
  await start(fakePanel({ "GET /api/state": () => structuredClone(now) }));
  toasts.text = "";
  task.state = "merged";
  await vi.advanceTimersByTimeAsync(5000);
  expect(toasts.text).toBe(`Task ${task.id} is merged`);
  toasts.text = "";
  await vi.advanceTimersByTimeAsync(5000);
  expect(toasts.text).toBe("");
});

test("the server has no socket", async () => {
  const connections = new FakeConnections();
  const panel = fakePanel({ "GET /api/state": () => state("1") }, { mode: "server", connections });
  await start(panel);
  expect(panel.live).toBeNull();
  expect([connections.live.sockets, connections.sockets]).toEqual([[], []]);
});

test("while the sessions of a project are loading, it asks again in a second", async () => {
  let loading = true;
  const ask = vi.fn(() => {
    const now = fixture("board");
    now.projects[0]!.sessions_loading = loading;
    return now;
  });
  await start(fakePanel({ "GET /api/state": ask }, server));
  loading = false;
  await vi.advanceTimersByTimeAsync(1000);
  expect(ask).toHaveBeenCalledTimes(2);
  await vi.advanceTimersByTimeAsync(2000);
  expect(ask).toHaveBeenCalledTimes(2);
});

test("the language of the state becomes the language of the page", async () => {
  await start(fakePanel({ "GET /api/state": () => ({ ...state("1"), lang: "ru" }) }));
  expect(lang()).toBe("ru");
  expect(document.documentElement.lang).toBe("ru");
  expect(localStorage.getItem("aiflow.lang")).toBe("ru");
});
