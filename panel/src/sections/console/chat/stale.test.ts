import { cleanup, fireEvent, render, screen } from "@testing-library/svelte";
import { tick } from "svelte";
import { afterEach, beforeEach, describe, expect, test, vi } from "vitest";
import { json } from "../../../fixtures/index.ts";
import Frame from "../../../frame/Frame.svelte";
import { setLang } from "../../../lib/lang.svelte.ts";
import { getConsoles } from "../consoles.svelte.ts";
import { openCoordinator } from "../index.ts";
import { event, history, resetPage, Service, settle } from "../testing/service.ts";
import { Chat } from "./chat.svelte.ts";
import { totals } from "./feed.ts";
import { staleness, STALE_MS, STALE_TOKENS } from "./stale.ts";
import type { SessionEvent } from "./types.ts";

vi.mock("../terminal/xterm.ts", () => import("../testing/xterm.ts"));

beforeEach(() => {
  resetPage();
  setLang("en");
});
afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
  vi.useRealTimers();
});

describe("when the context is stale", () => {
  const end = Date.parse("2026-01-01T00:00:00Z");
  const turn = (): SessionEvent[] => [event({ kind: "turn_start" }), event({ kind: "turn_end", reason: "stop" })];
  const idle = { status: "idle" };
  const at = (events: SessionEvent[], tokens: number | null, ms = STALE_MS, status = idle, closed: number | null = null) =>
    staleness(events, status, tokens, closed, end + ms);

  test("after an hour without a turn, with a large context or an unknown one", () => {
    const events = turn();
    expect(at(events, STALE_TOKENS)).toEqual({ idleMs: STALE_MS, tokens: STALE_TOKENS, turn: events[1]!.seq });
    expect(at(events, null)).not.toBeNull();
    expect(at(events, STALE_TOKENS - 1)).toBeNull();
    expect(at(events, STALE_TOKENS, STALE_MS - 1)).toBeNull();
  });

  test("not during a turn, before the first one has ended, or after the cross for this turn", () => {
    const events = turn();
    expect(at(events, null, STALE_MS, { status: "running" })).toBeNull();
    expect(at([...events, event({ kind: "turn_start" })], null)).toBeNull();
    expect(at([], null)).toBeNull();
    expect(at(events, null, STALE_MS, idle, events[1]!.seq)).toBeNull();
    expect(at([...events, ...turn()], null, STALE_MS, idle, events[1]!.seq)).not.toBeNull();
  });
});

describe("the chat of a coordinator", () => {
  let service: Service;
  const HOUR = 3_600_000;
  const said = (text: string, reply: string, ms = 0): SessionEvent[] => {
    const at = new Date(Date.now() - ms).toISOString();
    return [event({ kind: "turn_start" }), event({ kind: "user", text }), event({ kind: "text", text: reply }), event({ kind: "turn_end", reason: "stop" })]
      .map((one) => ({ ...one, at }));
  };
  const usage = (context: number) => event({ kind: "usage", context, window: 200_000, cost: 1 });
  const input = () => screen.getByRole<HTMLTextAreaElement>("textbox");
  const notice = () => screen.queryByText("The context is stale:");
  const header = () => screen.getAllByRole<HTMLButtonElement>("button", { name: "New session" })[0]!;

  async function open(events: SessionEvent[], status = {}) {
    service.histories.old = history(events, status);
    service.action = (body) => ({ kind: "chat", role: "coordinator", sid: body.fresh ? "new" : "old", started: !!body.fresh });
    render(Frame, { panel: service.panel });
    await settle(500);
    openCoordinator(service.panel);
    await settle(100);
    await tick();
  }

  beforeEach(() => {
    service = new Service();
  });

  test("the warning comes by itself to an open chat, and the cross hides it", async () => {
    await open([...said("a task", "queued", HOUR - 60_000), usage(84_000)]);
    expect(notice()).toBeNull();
    await settle(2 * 60_000);
    expect(notice()).not.toBeNull();
    await fireEvent.click(screen.getByRole("button", { name: "Hide the warning" }));
    expect(notice()).toBeNull();
  });

  test("a new session keeps what was typed and shows the old messages above a line", async () => {
    await open([...said("an old task", "queued", 2 * HOUR), usage(84_000)]);
    service.histories.new = history([], { previous: "old", started_at: new Date().toISOString() });
    await fireEvent.input(input(), { target: { value: "half a sentence" } });
    await fireEvent.click(header());
    await settle(100);
    expect(service.actions.at(-1)).toMatchObject({ action: "open_orchestrator", fresh: true });
    expect(input().value).toBe("half a sentence");
    expect(screen.getByText("an old task")).toBeTruthy();
    expect(screen.getByText("The coordinator does not see the messages above")).toBeTruthy();
    expect(notice()).toBeNull();
    expect(screen.queryByRole("button", { name: /context/ })).toBeNull(); // the old session does not count
    expect(screen.queryByRole("button", { name: "Show earlier messages" })).toBeNull();
  });

  test("an open question above the line takes no answer", async () => {
    await open([event({ kind: "turn_start" }), event({ kind: "ask", id: "q1", ask_kind: "permission", text: "May I?" })], { status: "waiting" });
    service.histories.new = history([], { previous: "old" });
    await fireEvent.click(header());
    await settle(100);
    expect(screen.getByText("May I?")).toBeTruthy();
    expect(screen.queryByRole("radio")).toBeNull();
  });

  test("still earlier sessions come one for each press; a missing one is no error", async () => {
    service.histories.older = history(said("the first task", "queued"), { previous: "gone" });
    service.histories.mid = history(said("the second task", "queued"), { previous: "older" });
    await open([], { previous: "mid" });
    expect(screen.queryByText("the first task")).toBeNull();
    await fireEvent.click(screen.getByRole("button", { name: "Show earlier messages" }));
    await settle();
    expect(screen.getByText("the first task")).toBeTruthy();
    expect(screen.getAllByRole("separator", { name: "New session" })).toHaveLength(2);
    await fireEvent.click(screen.getByRole("button", { name: "Show earlier messages" }));
    await settle();
    expect(screen.getAllByRole("separator", { name: "New session" })).toHaveLength(2);
    expect(screen.queryByRole("alert")).toBeNull();
  });

  test("the button waits during a turn", async () => {
    await open(said("a task", "queued"), { status: "running" });
    expect(header().disabled).toBe(true);
  });

  test("the button waits while the new session starts, and a refusal leaves the chat as it was", async () => {
    await open([...said("an old task", "queued", 2 * HOUR), usage(84_000)]);
    let refuse!: (answer: Response) => void;
    service.action = () => new Promise<Response>((done) => (refuse = done));
    await fireEvent.input(input(), { target: { value: "half a sentence" } });
    await fireEvent.click(header());
    await settle();
    expect(header().disabled).toBe(true);
    expect(screen.getByRole<HTMLButtonElement>("button", { name: "Starting…" }).disabled).toBe(true);

    refuse(json({ error: "the coordinator is working now" }, 409));
    await settle(100);
    expect(screen.getByText(/The new session did not start: the coordinator is working now/)).toBeTruthy();
    expect(screen.getByText("an old task")).toBeTruthy();
    expect(input().value).toBe("half a sentence");
    expect(header().disabled).toBe(false);
    expect(notice()).not.toBeNull();
    expect(screen.queryByRole("separator", { name: "New session" })).toBeNull();
  });

  test("attached files go along into the new session", async () => {
    await open(said("a task", "queued"));
    service.histories.new = history([], { previous: "old" });
    const picker = document.querySelector<HTMLInputElement>('input[type="file"]')!;
    await fireEvent.change(picker, { target: { files: [new File(["text"], "notes.txt", { type: "text/plain" })] } });
    await fireEvent.click(header());
    await settle(100);
    expect(screen.getByRole("separator", { name: "New session" })).toBeTruthy();
    expect(screen.getByText("notes.txt")).toBeTruthy();
  });

  test("totals and the pending question ignore the earlier session", async () => {
    service.histories.old = history([...said("a task", "queued"), usage(84_000), event({ kind: "ask", id: "q1", ask_kind: "permission", text: "May I?" })]);
    service.histories.new = history([], { previous: "old", status: "waiting" });
    const chat = new Chat(service.panel, "shop-api", null);
    chat.bind("new");
    await settle();
    expect(chat.earlier).toHaveLength(1);
    expect(chat.pending).toBeNull();
    expect(chat.context).toBeNull();
    expect(totals(chat.events, chat.status)).toMatchObject({ cost: 0, tokens: 0 });
    chat.stop();
  });

  test("the chat of a task has no button for a new session", async () => {
    service.histories.s1 = history(said("a task", "queued"));
    service.action = () => ({ kind: "chat", role: "worker", sid: "s1" });
    render(Frame, { panel: service.panel });
    await settle(500);
    await getConsoles(service.panel).open("open_session", "shop-api", "search-suggest");
    await settle(100);
    expect(screen.getByText("a task")).toBeTruthy();
    expect(screen.queryByRole("button", { name: "New session" })).toBeNull();
  });
});
