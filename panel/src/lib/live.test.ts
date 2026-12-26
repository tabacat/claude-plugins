// The local panel: one socket to the service. `Service` sends by hand what a test needs; the last tests go through the fake
// service of the stories.
import { afterEach, beforeEach, describe, expect, test, vi } from "vitest";
import { FakeConnections, type FakeSocket } from "../fixtures/connections.ts";
import { fakePanel, fakeTransport, fixture, json, type Routes } from "../fixtures/index.ts";
import { setLang } from "./lang.svelte.ts";
import { applyPatch } from "./live.ts";
import { Panel, type PanelOptions } from "./panel.svelte.ts";
import type { PanelState, Project, StatePatch, Task } from "./types.ts";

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
const settle = (ms = 0) => vi.advanceTimersByTimeAsync(ms);

/** The other end of the socket, by hand. */
class Service {
  readonly connections = new FakeConnections();
  readonly calls: string[] = [];
  readonly panel: Panel;
  #rev = 0;

  constructor(routes: Routes = {}, options: Partial<PanelOptions> = {}) {
    const answer = fakeTransport({ "GET /api/version": () => ({}), ...routes });
    const transport: typeof fetch = (url, init) => {
      this.calls.push(String(url));
      return answer(url, init);
    };
    this.panel = new Panel({ mode: "local", token: "a b", reload: () => undefined, transport, connections: this.connections, ...options });
  }

  get socket(): FakeSocket {
    return this.connections.openSockets.at(-1)!;
  }
  get sent(): object[] {
    return this.socket.sent as object[];
  }
  state(version: string): void {
    this.socket.message({ type: "state", rev: ++this.#rev, state: state(version) });
  }
  async start(): Promise<void> {
    stop = this.panel.start();
    this.socket.accept();
    this.state("1");
    await settle();
  }
}

/** Tells when each load has ended. */
function loads({ store }: Panel) {
  const ended: string[] = [];
  return { ended, load: (name: string) => void store.load().then(() => ended.push(name)) };
}

describe("a patch", () => {
  const task = (id: string, more: Partial<Task> = {}) => ({ id, state: "new", ...more }) as Task;
  const project = (key: string, tasks: Task[], more: Partial<Project> = {}): Project => ({ key, name: key, tasks, ...more });
  const base = { ...state("1"), projects: [project("a", [task("1"), task("2"), task("3")], { cost: 1, error: "x" }), project("b", [task("9")])] };
  const [a, b] = base.projects as [Project, Project];
  const patch = (more: Partial<StatePatch>): StatePatch => ({ type: "patch", from: 1, rev: 2, projects: [], ...more });

  test("gives the new state and keeps what has not changed; the old state stays as it was", () => {
    const old = structuredClone(base);
    const next = applyPatch(base, patch({
      set: { version: "2" }, unset: ["limits"],
      projects: [
        { key: "a", set: { cost: 2 }, unset: ["error"], tasks: [task("2", { state: "done" }), task("4")], order: ["4", "3", "2"] },
        { key: "c", set: { key: "c", name: "c", tasks: [task("5")] } },
      ],
      order: ["c", "a", "b"],
    }));
    const { limits: _, ...rest } = base;
    expect(next).toEqual({ ...rest, version: "2", projects: [
      project("c", [task("5")]), project("a", [task("4"), task("3"), task("2", { state: "done" })], { cost: 2 }), b,
    ] });
    expect(next.projects[2]).toBe(b);
    expect(next.projects[1]!.tasks![1]).toBe(a.tasks![2]);
    expect(base).toEqual(old);
  });

  test("without a change of the projects the list is the same", () => {
    const next = applyPatch(base, patch({ set: { now: "later" } }));
    expect(next).not.toBe(base);
    expect(next.projects).toBe(base.projects);
    expect(applyPatch(base, patch({ projects: [{ key: "a", set: { cost: 3 } }] })).projects[0]!.tasks).toBe(a.tasks);
  });

  test("what is not in the order is gone", () => {
    expect(applyPatch(base, patch({ order: ["b"] })).projects).toEqual([b]);
    expect(applyPatch(base, patch({ projects: [{ key: "a", order: ["2"] }] })).projects[0]!.tasks).toEqual([a.tasks![1]]);
  });
});

describe("the board", () => {
  test("one socket and no request for the state; the changes come through it", async () => {
    const service = new Service();
    await service.start();
    expect(service.socket.path).toBe("/api/live?token=a%20b");
    expect(service.sent).toEqual([{ type: "state", visible: true }]);
    service.socket.message({ type: "patch", from: 1, rev: 2, set: { version: "2" }, projects: [] });
    expect(service.panel.store.state?.version).toBe("2");
    await settle(60_000);
    expect(service.connections.sockets).toHaveLength(1);
    expect(service.calls).toEqual([]);
  });

  test("a patch of another revision starts the connection again, from the whole state", async () => {
    const service = new Service();
    await service.start();
    service.socket.message({ type: "patch", from: 7, rev: 8, set: { version: "8" }, projects: [] });
    expect(service.connections.sockets).toHaveLength(2);
    expect(service.panel.store).toMatchObject({ state: { version: "1" }, trouble: null });
    service.socket.accept();
    service.state("9");
    expect(service.panel.store.state?.version).toBe("9");
  });

  test("a load ends with a state that was asked for after it", async () => {
    const service = new Service();
    const { ended, load } = loads(service.panel);
    load("before the socket");
    service.socket.accept();
    load("before the first state");
    await settle();
    expect(ended).toEqual([]);
    service.state("1");
    await settle();
    expect(ended).toEqual(["before the socket"]);
    expect(service.sent).toEqual([{ type: "state", visible: true }, { type: "refresh", id: 2 }]);
    service.socket.message({ type: "refreshed", id: 2 });
    await settle();
    expect(ended).toEqual(["before the socket", "before the first state"]);
  });

  test("an error of the service shows its text and ends the loads; the next state ends the trouble", async () => {
    const service = new Service();
    await service.start();
    const { ended, load } = loads(service.panel);
    load("one");
    service.socket.message({ type: "error", message: "the queue is locked" });
    await settle();
    expect(ended).toEqual(["one"]);
    expect(service.panel.store).toMatchObject({ trouble: { message: "the queue is locked" }, state: { version: "1" } });
    service.state("2");
    expect(service.panel.store).toMatchObject({ trouble: null, state: { version: "2" } });
  });

  test("a hidden page tells it, and so does a page that is shown again; the focus after more than a second asks", async () => {
    const service = new Service();
    await service.start();
    const flip = (now: boolean) => {
      hidden = now;
      document.dispatchEvent(new Event("visibilitychange"));
    };
    flip(true);
    await settle(3000);
    flip(false);
    window.dispatchEvent(new Event("focus")); // the same return to the page
    expect(service.sent.slice(1)).toEqual([{ type: "state", visible: false }, { type: "state", visible: true }]);
    await settle(1001);
    window.dispatchEvent(new Event("focus"));
    expect(service.sent.at(-1)).toEqual({ type: "refresh", id: 2 });
  });

  test("the end of the panel closes the socket and ends the loads", async () => {
    const service = new Service();
    await service.start();
    const { ended, load } = loads(service.panel);
    load("one");
    stop();
    await settle(60_000);
    expect(ended).toEqual(["one"]);
    expect(service.connections.sockets).toHaveLength(1);
    expect(service.connections.openSockets).toEqual([]);
    expect(vi.getTimerCount()).toBe(0);
  });
});

describe("without a connection", () => {
  test("the data stays with the trouble; the page connects again after 1 s, 2 s and then every 5 s", async () => {
    const service = new Service();
    await service.start();
    const { store } = service.panel;
    const { dataAt } = store;
    const { ended, load } = loads(service.panel);
    load("one");
    service.socket.drop();
    await settle();
    expect(ended).toEqual(["one"]);
    expect(store).toMatchObject({ trouble: { message: null }, dataAt, state: { version: "1" }, nextAt: Date.now() + 1000 });
    const { sockets } = service.connections;
    for (const [index, wait] of [1000, 2000, 5000, 5000].entries()) {
      await settle(wait - 1);
      expect(sockets).toHaveLength(index + 1);
      await settle(1);
      expect(sockets).toHaveLength(index + 2);
      service.socket.drop();
      await settle();
    }
    expect(store.trouble).toEqual({ message: null });

    await settle(5000);
    service.socket.accept();
    service.state("2");
    expect(store).toMatchObject({ trouble: null, state: { version: "2" } });
    service.socket.drop();
    expect(store.nextAt).toBe(Date.now() + 1000); // from the start
  });

  test("a load connects at once, and ends also when the service does not take the connection", async () => {
    const service = new Service({ "GET /api/version": () => { throw new TypeError("network"); } });
    await service.start();
    service.socket.drop();
    const { ended, load } = loads(service.panel);
    load("one");
    expect(service.connections.sockets).toHaveLength(2);
    load("two");
    expect(service.connections.sockets).toHaveLength(2);
    service.socket.drop();
    await settle();
    expect(ended).toEqual(["one", "two"]);
    expect(service.panel.store.trouble).toEqual({ message: null });
  });

  test("a service that is silent for a minute: the load ends, and the page connects again", async () => {
    for (const accepted of [true, false]) {
      const service = new Service();
      const { ended, load } = loads(service.panel);
      load("one");
      if (accepted) service.socket.accept();
      await settle(59_999);
      expect(ended).toEqual([]);
      await settle(1);
      expect(ended).toEqual(["one"]);
      expect(service.panel.store.trouble).toEqual({ message: null });
      expect(service.connections.sockets.map(({ open }) => open)).toEqual([false, true]);
      service.panel.live!.stop();
    }
  });

  test("a stale token reloads the page once, without a word about the connection", async () => {
    sessionStorage.clear();
    const reload = vi.fn();
    const service = new Service({ "GET /api/version": () => json({}, 403) }, { reload });
    for (let i = 0; i < 2; i++) {
      const load = service.panel.store.load();
      service.socket.drop();
      await settle();
      await load;
    }
    expect(reload).toHaveBeenCalledOnce();
    expect(service.panel.store.trouble).toBeNull();
    service.panel.live!.stop();
  });
});

describe("a chat", () => {
  const listener = () => ({ events: vi.fn(), session: vi.fn(), gone: vi.fn() });

  test("gets what comes for it until it closes", async () => {
    const service = new Service();
    await service.start();
    const [one, two] = [listener(), listener()];
    const chat = service.panel.live!.chat("s1", () => 4, one);
    service.panel.live!.chat("s2", () => 0, two);
    expect(service.sent.slice(1)).toEqual([{ type: "chat", sub: 1, sid: "s1", after: 4 }, { type: "chat", sub: 2, sid: "s2", after: 0 }]);
    service.socket.message({ type: "events", sub: 1, events: [{ seq: 5 }, { seq: 6 }] });
    service.socket.message({ type: "session", sub: 1, status: { status: "idle" } });
    service.socket.message({ type: "gone", sub: 2 });
    expect(one.events.mock.calls).toEqual([[[{ seq: 5 }, { seq: 6 }]]]);
    expect(one.session.mock.calls).toEqual([[{ status: "idle" }]]);
    expect([one.gone.mock.calls.length, two.gone.mock.calls.length, two.events.mock.calls.length]).toEqual([0, 1, 0]);
    chat.close();
    chat.close();
    expect(service.sent.slice(3)).toEqual([{ type: "chat_end", sub: 1 }]);
    service.socket.message({ type: "events", sub: 1, events: [{ seq: 7 }] });
    expect(one.events).toHaveBeenCalledOnce();
  });

  test("goes on in a new connection from its last event", async () => {
    const service = new Service();
    await service.start();
    let last = 4;
    service.panel.live!.chat("s1", () => last, listener());
    const closed = service.panel.live!.chat("s2", () => 0, listener());
    last = 9;
    service.socket.drop();
    closed.close();
    await settle(1000);
    service.socket.accept();
    expect(service.sent).toEqual([{ type: "state", visible: true }, { type: "chat", sub: 1, sid: "s1", after: 9 }]);
  });

  test("before the first load it opens the connection itself", () => {
    const service = new Service();
    service.panel.live!.chat("s1", () => 0, listener());
    service.socket.accept();
    expect(service.sent).toEqual([{ type: "state", visible: true }, { type: "chat", sub: 1, sid: "s1", after: 0 }]);
    service.panel.live!.stop();
  });
});

describe("the fake service of the stories answers from the state route", () => {
  test("a state, no connection, an error and the connection again", async () => {
    let reply: () => object = () => state("1");
    const panel = fakePanel({ "GET /api/state": () => reply() });
    stop = panel.start();
    await settle();
    expect(panel.store.state?.version).toBe("1");
    reply = () => json({ error: "the queue is locked" }, 500);
    await settle(5000);
    expect(panel.store).toMatchObject({ trouble: { message: "the queue is locked" }, state: { version: "1" } });
    reply = () => { throw new TypeError("network"); };
    await settle(5000);
    expect(panel.store.trouble).toEqual({ message: null });
    reply = () => state("2");
    await panel.store.load();
    expect(panel.store).toMatchObject({ trouble: null, state: { version: "2" } });
  });

  test("a service that never answers leaves the page waiting", async () => {
    const panel = fakePanel({ "GET /api/state": () => new Promise<object>(() => undefined) });
    stop = panel.start();
    await settle(30_000);
    expect(panel.store).toMatchObject({ trouble: null, state: null });
  });
});
