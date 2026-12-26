import { afterEach, beforeEach, describe, expect, test, vi } from "vitest";
import { toasts } from "../../../kit/toast.svelte.ts";
import { json } from "../../../fixtures/index.ts";
import { setLang } from "../../../lib/lang.svelte.ts";
import { event, history, resetPage, Service, settle } from "../testing/service.ts";
import { answersByQuestion } from "./answers.ts";
import { Chat } from "./chat.svelte.ts";
import { feedRows } from "./feed.ts";
import type { AnswerEvent, AskEvent, SessionEvent } from "./types.ts";

let service: Service;
let chat: Chat;
beforeEach(() => {
  resetPage();
  setLang("en");
  service = new Service();
  chat = new Chat(service.panel, "shop-api", "search-suggest");
});
afterEach(() => {
  chat.stop();
  vi.unstubAllGlobals();
  vi.useRealTimers();
});

const open = () => service.connections.openStreams;
const texts = () => chat.events.map((one) => ("text" in one ? one.text : one.kind));
const text = (value: string, id?: string, seq?: number) => event({ kind: "text", text: value, ...(id && { id }), ...(seq && { seq }) });

async function start(events: SessionEvent[] = [], status = {}) {
  service.histories.s1 = history(events, status);
  chat.setLive(true);
  chat.bind("s1");
  await settle();
}

describe("events", () => {
  test("new ones come after the history, a later one with the same id takes the place of the earlier", async () => {
    await start([text("one", "a"), text("two", "b")]);
    expect(open()[0]!.path).toContain("/api/session/s1/events?after=2&token=token");
    open()[0]!.event("event", text("one, longer", "a"));
    open()[0]!.event("event", text("three", "c"));
    expect(texts()).toEqual(["one, longer", "two", "three"]);
    expect(feedRows(chat.events).map((row) => row.key)).toEqual(["hitext:a", "itext:a", "itext:b", "itext:c"]);
  });

  test("after a lost connection the history comes again without doubles", async () => {
    await start([text("one")]);
    const second = text("two");
    open()[0]!.event("event", second);
    service.histories.s1 = history([text("one", undefined, 1), second, text("three", undefined, 3)]);
    open()[0]!.fail();
    expect(open()).toHaveLength(0);
    await settle(2000);
    expect(texts()).toEqual(["one", "two", "three"]);
    expect(open()[0]!.path).toContain("after=3");
    open()[0]!.event("event", second);
    expect(texts()).toEqual(["one", "two", "three"]);
  });
});

describe("the stream", () => {
  test("only the chat on screen has one; it goes on where it stopped", async () => {
    await start([text("one")]);
    expect(open()).toHaveLength(1);
    chat.setLive(false);
    expect(open()).toHaveLength(0);
    chat.setLive(true);
    expect(open()).toHaveLength(1);
    expect(open()[0]!.path).toContain("after=1");
    chat.stop();
    expect(open()).toHaveLength(0);
  });

  test("a history that comes too late opens nothing", async () => {
    await start();
    chat.stop();
    let answer = (_: Response) => undefined as void;
    service.histories.s2 = history([text("late")]);
    vi.spyOn(service.panel.api, "get").mockReturnValueOnce(new Promise((resolve) => (answer = resolve as typeof answer)));
    chat.bind("s2");
    chat.stop();
    answer(service.histories.s2 as unknown as Response);
    await settle();
    expect(open()).toHaveLength(0);
    expect(chat.events).toEqual([]);
  });

  test("a hidden chat takes what it has missed and the status, then the stream closes", async () => {
    await start([text("one")], { status: "running" });
    chat.setLive(false);
    chat.peek();
    chat.peek();
    expect(open()).toHaveLength(1);
    open()[0]!.event("event", text("two"));
    open()[0]!.event("session", { status: "waiting" });
    expect(texts()).toEqual(["one", "two"]);
    expect(chat.status?.status).toBe("waiting");
    expect(open()).toHaveLength(0);
    chat.peek();
    open()[0]!.fail();
    await settle(10_000);
    expect(open()).toHaveLength(0); // the next state asks again
  });

  test("a session without a record is gone; other failures try again, an old token does not", async () => {
    chat.setLive(true);
    chat.bind("s1");
    await settle();
    expect(chat.phase).toBe("gone");
    for (const status of [500, 401]) {
      service.histories[status] = json({ error: "broken" }, status);
      chat.bind(String(status));
      await settle();
      expect(chat.phase).toBe("error");
      service.histories[status] = history([text("back")]);
      await settle(3000);
      expect(chat.phase).toBe("ready");
    }
    service.histories.s3 = json({}, 403);
    chat.bind("s3");
    await settle();
    const asked = service.calls.length;
    await settle(10_000);
    expect(chat.phase).toBe("error");
    expect(service.calls).toHaveLength(asked);
    expect(vi.getTimerCount()).toBe(0);
  });

  test("a stopped chat has no attempt waiting", async () => {
    await start();
    open()[0]!.fail();
    chat.stop();
    await settle(10_000);
    expect(service.connections.streams.length).toBe(1);
  });
});

describe("questions", () => {
  const ask = (more: Partial<AskEvent> = {}) => event({ kind: "ask", id: "q1", ask_kind: "question", text: "Which?", options: ["A", "B"], ...more }) as SessionEvent & AskEvent;
  const parts = [
    { key: "a", text: "Sort?", options: ["A", "B"], custom: true },
    { key: "b", text: "Show?", options: ["X", "Y", "Z"], multiple: true },
  ];
  const sent = () => service.actions.at(-1)!.value;

  test("a choice stays on its part and can change; all parts go in one request", async () => {
    const q = ask({ questions: parts });
    await start([q], { status: "waiting" });
    expect(chat.pending?.id).toBe("q1");
    chat.pick(q, "A", true);
    chat.pick(q, "B", true);
    expect(chat.draftOf(q).step).toBe(0);
    chat.move(q, 1);
    chat.pick(q, "Z", true);
    chat.pick(q, "X", true);
    chat.pick(q, "Y", true);
    chat.pick(q, "Y", false);
    expect(chat.draftOf(q).step).toBe(1);
    await chat.answer(q);
    expect(service.actions).toEqual([{ action: "session_answer", project: "shop-api", value: { sid: "s1", ask_id: "q1", reply: ["B", "Z, X"] } }]);
  });

  test("the user's own words and a choice exclude each other", async () => {
    const q = ask();
    await start([q], { status: "waiting" });
    chat.pick(q, "A", true);
    chat.writeOwn(q, " mine ");
    await chat.answer(q);
    expect(sent()).toEqual({ sid: "s1", ask_id: "q1", reply: [], text: "mine" });
    chat.pick(q, "A", true);
    await chat.answer(q);
    expect(sent()).toEqual({ sid: "s1", ask_id: "q1", reply: ["A"] });
  });

  test("with parts open the input field answers the current part, when it takes own words", async () => {
    const q = ask({ questions: parts });
    await start([q], { status: "waiting" });
    chat.text = "by price";
    await chat.send();
    expect([chat.text, chat.draftOf(q).step, service.actions.length]).toEqual(["", 1, 0]);
    chat.text = "all";
    await chat.send();
    expect([chat.text, service.actions.length]).toEqual(["all", 0]);
    expect(toasts.text).toBe("This question takes no own answer: pick an option");
    chat.pick(q, "X", true);
    await chat.answer(q);
    expect(sent()).toMatchObject({ reply: ["by price", "X"] });
  });

  test("a permission sends its short answer", async () => {
    const q = ask({ ask_kind: "permission", text: "Run it?" });
    await start([q], { status: "waiting" });
    chat.pick(q, "once", true);
    await chat.answer(q);
    expect(sent()).toEqual({ sid: "s1", ask_id: "q1", reply: "once" });
  });

  test("an answered question waits no more", async () => {
    await start([ask()], { status: "waiting" });
    open()[0]!.event("event", event({ kind: "answer", ask_id: "q1", reply: ["A"] }));
    expect(chat.pending).toBeNull();
  });

  test("a question that goes without an answer leaves what was typed to the message field", async () => {
    const closed = {
      "the session was stopped": () => open()[0]!.event("session", { status: "stopped" }),
      "a message of the queue withdrew it": () => open()[0]!.event("event", event({ kind: "answer", ask_id: "q1", reply: "cancel" })),
    };
    for (const close of Object.values(closed)) {
      chat.stop();
      chat = new Chat(service.panel, "shop-api", "search-suggest");
      const q = ask();
      await start([q], { status: "waiting" });
      chat.text = "one more thing";
      chat.writeOwn(q, "mine");
      expect(chat.unsent).toBe(true);
      close();
      expect(chat.text).toBe("one more thing\nmine");
      expect(toasts.text).toContain("your text is in the message field");
      open()[0]!.event("session", { status: "idle" });
      expect(chat.text).toBe("one more thing\nmine"); // once
    }
  });

  test("the answers to several parts go to the field with their questions", async () => {
    const q = ask({ questions: parts });
    await start([q], { status: "waiting" });
    chat.writeOwn(q, "by price");
    chat.move(q, 1);
    chat.pick(q, "X", true);
    open()[0]!.event("session", { status: "stopped" });
    expect(chat.text).toBe("Sort?: by price\nShow?: X");
  });

  test("an answer that the service refused because the question is gone is not lost", async () => {
    const q = ask();
    await start([q], { status: "waiting" });
    chat.writeOwn(q, "mine");
    service.action = () => { open()[0]!.event("session", { status: "stopped" }); return json({ error: "the session waits for no answer" }, 409); };
    await chat.answer(q);
    expect(chat.text).toBe("mine");
  });

  test("a sent answer does not come back into the field", async () => {
    const q = ask();
    await start([q], { status: "waiting" });
    chat.writeOwn(q, "mine");
    await chat.answer(q);
    open()[0]!.event("session", { status: "running" }); // the state can come before the answer
    expect(chat.isDropped(q, undefined)).toBe(false);
    open()[0]!.event("event", event({ kind: "answer", ask_id: "q1", reply: [], text: "mine" }));
    open()[0]!.event("session", { status: "idle" });
    expect([chat.text, chat.unsent]).toEqual(["", false]);
  });

  test("each part has its own answer; a log without the answers one by one does not say which is whose", () => {
    const given = (more: Partial<AnswerEvent>): AnswerEvent => ({ kind: "answer", ask_id: "q1", ...more });
    const q = ask({ questions: parts });
    expect(answersByQuestion(q, given({ reply: "B, Z, X", replies: ["B", "Z, X"] }))).toEqual(["B", "Z, X"]);
    expect(answersByQuestion(q, given({ reply: "B, Z, X" }))).toBeNull();
    expect(answersByQuestion(ask(), given({ reply: "A", text: "mine" }))).toEqual(["A, mine"]);
  });
});

describe("what the user sends", () => {
  test("a text with files", async () => {
    await start();
    chat.text = "look";
    chat.files = [new File(["abc"], "a.txt")];
    const sending = chat.send();
    await settle(100); // the file reader of jsdom has timers
    await sending;
    expect(service.actions).toEqual([{ action: "session_send", project: "shop-api", value: { sid: "s1", text: "look", task: "search-suggest", files: [{ name: "a.txt", data: "YWJj" }] } }]);
    expect([chat.text, chat.files, chat.sending]).toEqual(["", [], false]);
  });

  test("a refused message stays in the field", async () => {
    await start();
    service.action = () => json({ error: "the session is busy" }, 409);
    chat.text = "look";
    await chat.send();
    expect([chat.text, chat.sending]).toEqual(["look", false]);
    expect(toasts.text).toBe("The message was not sent: the session is busy");
  });

  test("what the user has written meanwhile stays", async () => {
    await start();
    service.action = () => { chat.text = "and this"; return {}; };
    chat.text = "look";
    await chat.send();
    expect(chat.text).toBe("and this");
  });

  test("a key pressed right after Enter does not leave the sent message in the field", async () => {
    await start();
    service.action = () => { chat.text += "\\"; return {}; };
    chat.text = "look";
    await chat.send();
    expect(chat.text).toBe("\\");
  });

  test("a refused message returns before what the user has written meanwhile", async () => {
    await start();
    service.action = () => { chat.text += "and this"; return json({ error: "the session is busy" }, 409); };
    const file = new File(["abc"], "a.txt");
    chat.text = "look";
    chat.files = [file];
    const sending = chat.send();
    expect([chat.text, chat.files]).toEqual(["", []]);
    await settle(100); // the file reader of jsdom has timers
    await sending;
    expect([chat.text, chat.files]).toEqual(["look\nand this", [file]]);
  });

  test("a refused message goes along into the new session of a coordinator, not into that of a task", async () => {
    for (const [task, left] of [[null, "look"], ["search-suggest", ""]] as const) {
      chat.stop();
      chat = new Chat(service.panel, "shop-api", task);
      await start();
      service.histories.s2 = history([]);
      service.action = () => { chat.bind("s2"); return json({ error: "the session is closed" }, 409); };
      chat.text = "look";
      await chat.send();
      expect([chat.sid, chat.text]).toEqual(["s2", left]);
    }
  });

  test("a chat that the user moves to another CLI takes the text and the files along, also in a task", async () => {
    await start();
    service.histories.s2 = history([]);
    const file = new File(["abc"], "a.txt");
    chat.toggleModel();
    chat.pickHarness("opencode");
    let answer = (_: object) => undefined as void;
    service.action = () => new Promise((resolve) => (answer = resolve));
    chat.text = "look";
    chat.files = [file];
    const moving = chat.setModel("", "");
    await chat.send(); // the old session takes nothing any more
    await settle();
    expect(service.actions.filter(({ action }) => action === "session_send")).toEqual([]);
    answer({ sid: "s2", moved: "s1" });
    await moving;
    expect([chat.sid, chat.text, chat.files]).toEqual(["s2", "look", [file]]);
    chat.bind("s3");
    expect([chat.text, chat.files]).toEqual(["", []]);
  });

  test("stop and continue", async () => {
    await start([], { status: "running" });
    expect(chat.running).toBe(true);
    await chat.interrupt();
    open()[0]!.event("session", { status: "stopped" });
    expect(chat.ended).toBe(true);
    await chat.resume();
    expect(service.actions.map(({ action, value }) => [action, value])).toEqual([["session_interrupt", { sid: "s1" }], ["session_continue", { sid: "s1" }]]);
  });

  describe("a changed message", () => {
    const said = () => [event({ kind: "turn_start" }), event({ kind: "user", text: "look", source: "panel" }), event({ kind: "turn_end", reason: "interrupted" })];
    const edit = { turn: 1, rewind: true };
    const write = (words: string) => (chat.editing!.text = words);

    test("it goes with its turn; the input field stays as it is", async () => {
      await start(said(), { edit });
      chat.text = "my next message";
      chat.startEdit();
      expect(chat.editing).toEqual({ turn: 1, rewind: true, text: "look" });
      write("look there");
      await chat.saveEdit();
      expect(service.actions).toEqual([{ action: "session_edit", project: "shop-api", value: { sid: "s1", turn: 1, text: "look there" } }]);
      expect([chat.editing, chat.editable, chat.editSaving, chat.text]).toEqual([null, null, false, "my next message"]);
    });

    test("a refused one stays open with its text", async () => {
      await start(said(), { edit });
      service.action = () => json({ error: "the agent is at work" }, 409);
      chat.startEdit();
      write("look there");
      await chat.saveEdit();
      expect([chat.editing?.text, chat.editSaving]).toEqual(["look there", false]);
      expect(toasts.text).toBe("The message was not changed: the agent is at work");
    });

    test("new events and a new status leave the open editor, a new turn and another session close it", async () => {
      await start(said(), { edit });
      chat.startEdit();
      write("look there");
      open()[0]!.event("event", event({ kind: "system", text: "the holder ends" }));
      open()[0]!.event("session", { status: "running", edit: null });
      expect(chat.editing?.text).toBe("look there");
      open()[0]!.event("event", { ...event({ kind: "turn_start" }), turn: 2 });
      expect(chat.editing).toBeNull();

      open()[0]!.event("session", { status: "idle", edit: { turn: 1, rewind: false } });
      chat.startEdit();
      expect(chat.editing).not.toBeNull();
      chat.bind("s2");
      expect(chat.editing).toBeNull();
    });

    test("there is nothing to change while the agent works and in a chat that is only shown", async () => {
      await start(said(), { edit });
      expect(chat.editable).toEqual(edit);
      chat.status = { ...chat.status!, status: "running" };
      expect(chat.editable).toBeNull();
      chat.status = { ...chat.status!, status: "idle" };
      chat.readOnly = true;
      expect(chat.editable).toBeNull();
      chat.startEdit();
      expect(chat.editing).toBeNull();
    });
  });

  test("a new threshold shows at once; when the service refuses it, the old one comes back", async () => {
    await start([event({ kind: "usage", context: 50_000, window: 1_000_000 })], { compact: true, window: 200_000 });
    let refuse = (_: Response) => undefined as void;
    service.action = () => new Promise((resolve) => (refuse = resolve));
    const choice = chat.setWindow(500_000);
    expect(chat.context?.percent).toBe(10);
    await settle();
    refuse(json({ error: "no" }, 409));
    await choice;
    expect(chat.context?.percent).toBe(25);
    service.action = () => ({});
    await chat.setWindow(500_000);
    expect(service.actions.at(-1)).toMatchObject({ action: "session_window", value: { sid: "s1", tokens: 500_000 } });
    expect(chat.context?.percent).toBe(10);
  });
});
