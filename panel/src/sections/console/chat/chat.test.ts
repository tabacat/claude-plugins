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

/** The subscriptions of the page to new events. */
const open = () => service.connections.live.openChats;
const histories = () => service.calls.filter(({ route }) => route.endsWith("/history")).length;
const texts = () => chat.events.map((one) => ("text" in one ? one.text : one.kind));
const text = (value: string, id?: string, seq?: number) => event({ kind: "text", text: value, ...(id && { id }), ...(seq && { seq }) });

async function start(events: SessionEvent[] = [], status = {}) {
  service.histories.s1 = history(events, status);
  chat.bind("s1");
  await settle();
}

describe("events", () => {
  test("new ones come after the history, a later one with the same id takes the place of the earlier", async () => {
    await start([text("one", "a"), text("two", "b")]);
    expect(open()).toMatchObject([{ sid: "s1", after: 2 }]);
    open()[0]!.events(text("one, longer", "a"));
    open()[0]!.events(text("three", "c"));
    expect(texts()).toEqual(["one, longer", "two", "three"]);
    expect(feedRows(chat.events).map((row) => row.key)).toEqual(["hitext:a", "itext:a", "itext:b", "itext:c"]);
  });

  test("after a lost connection it goes on from the last event, without the history and without doubles", async () => {
    await start([text("one")]);
    const second = text("two");
    open()[0]!.events(second);
    const asked = histories();
    service.connections.live.drop();
    expect(open()).toHaveLength(0);
    await settle(1000);
    expect(open()).toMatchObject([{ sid: "s1", after: 2 }]);
    open()[0]!.events(second, text("three"));
    expect(texts()).toEqual(["one", "two", "three"]);
    expect(histories()).toBe(asked);
  });
});

describe("the subscription", () => {
  test("a chat has one until it stops, and a new one when it comes back", async () => {
    await start([text("one")]);
    expect(open()).toHaveLength(1);
    chat.stop();
    expect(open()).toHaveLength(0);
    chat.bind("s1");
    await settle();
    expect(open()).toMatchObject([{ sid: "s1", after: 1 }]);
    chat.bind("s2");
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

  test("a session that the service does not know any more is gone", async () => {
    await start([text("one")]);
    open()[0]!.gone();
    expect(chat.phase).toBe("gone");
    expect(open()).toHaveLength(0);
  });

  test("a session without a record is gone; other failures try again, an old token does not", async () => {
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
    const asked = histories();
    await settle(10_000);
    expect(chat.phase).toBe("error");
    expect(histories()).toBe(asked);
  });

  test("a stopped chat has no attempt waiting", async () => {
    service.histories.s1 = json({ error: "broken" }, 500);
    chat.bind("s1");
    await settle();
    chat.stop();
    await settle(10_000);
    expect(histories()).toBe(1);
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

  test("with parts open the text of the input field goes as a message in place of the answers", async () => {
    const q = ask({ questions: parts });
    await start([q], { status: "waiting" });
    chat.pick(q, "A", true);
    chat.move(q, 1);
    chat.text = "do it another way";
    service.action = () => { open()[0]!.events(event({ kind: "answer", ask_id: "q1", reply: "cancel" })); return json({ ok: true }); };
    await chat.send();
    expect(service.actions).toEqual([{ action: "session_send", project: "shop-api", value: { sid: "s1", text: "do it another way", task: "search-suggest" } }]);
    expect([chat.text, chat.unsent, chat.pending]).toEqual(["", false, null]);
  });

  test("a message that was not sent leaves the choices in the card", async () => {
    const q = ask({ questions: parts });
    await start([q], { status: "waiting" });
    chat.pick(q, "A", true);
    chat.text = "do it another way";
    service.action = () => json({ error: "no" }, 409);
    await chat.send();
    expect([chat.text, chat.draftOf(q).picked[0]]).toEqual(["do it another way", ["A"]]);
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
    open()[0]!.events(event({ kind: "answer", ask_id: "q1", reply: ["A"] }));
    expect(chat.pending).toBeNull();
  });

  test("a question that goes without an answer leaves what was typed to the message field", async () => {
    const closed = {
      "the session was stopped": () => open()[0]!.session({ status: "stopped" }),
      "a message of the queue withdrew it": () => open()[0]!.events(event({ kind: "answer", ask_id: "q1", reply: "cancel" })),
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
      open()[0]!.session({ status: "idle" });
      expect(chat.text).toBe("one more thing\nmine"); // once
    }
  });

  test("the answers to several parts go to the field with their questions", async () => {
    const q = ask({ questions: parts });
    await start([q], { status: "waiting" });
    chat.writeOwn(q, "by price");
    chat.move(q, 1);
    chat.pick(q, "X", true);
    open()[0]!.session({ status: "stopped" });
    expect(chat.text).toBe("Sort?: by price\nShow?: X");
  });

  test("an answer that the service refused because the question is gone is not lost", async () => {
    const q = ask();
    await start([q], { status: "waiting" });
    chat.writeOwn(q, "mine");
    service.action = () => { open()[0]!.session({ status: "stopped" }); return json({ error: "the session waits for no answer" }, 409); };
    await chat.answer(q);
    expect(chat.text).toBe("mine");
  });

  test("a sent answer does not come back into the field", async () => {
    const q = ask();
    await start([q], { status: "waiting" });
    chat.writeOwn(q, "mine");
    await chat.answer(q);
    open()[0]!.session({ status: "running" }); // the state can come before the answer
    expect(chat.isDropped(q, undefined)).toBe(false);
    open()[0]!.events(event({ kind: "answer", ask_id: "q1", reply: [], text: "mine" }));
    open()[0]!.session({ status: "idle" });
    expect([chat.text, chat.unsent]).toEqual(["", false]);
  });

  test("each part has its own answer; a log without the answers one by one does not say which is whose", () => {
    const given = (more: Partial<AnswerEvent>): AnswerEvent => ({ kind: "answer", ask_id: "q1", ...more });
    const q = ask({ questions: parts });
    expect(answersByQuestion(q, given({ reply: "B, Z, X", replies: ["B", "Z, X"] }))).toEqual(["B", "Z, X"]);
    expect(answersByQuestion(q, given({ reply: "B, Z, X" }))).toBeNull();
    expect(answersByQuestion(ask(), given({ reply: "A", text: "mine" }))).toEqual(["A, mine"]);
  });

  test("same-CLI model change while waiting closes the ask and moves drafts only when model or effort changed", async () => {
    const q = ask();
    await start([q], { status: "waiting", model: "opus", effort: "high", live: true });
    chat.writeOwn(q, "my draft");

    expect(await chat.setModel("opus", "high")).toBe(true);
    expect(chat.status?.status).toBe("waiting");
    expect(chat.pending?.id).toBe("q1");
    expect(chat.text).toBe("");

    expect(await chat.setModel("sonnet", "high")).toBe(true);
    expect(chat.status).toMatchObject({ status: "idle", waiting_for: null, live: false, model: "sonnet", effort: "high" });
    expect(chat.pending).toBeNull();
    expect(chat.text).toBe("my draft");
  });

  test("cross-CLI harness switch while waiting moves question drafts into the composer on the new session", async () => {
    const q = ask();
    await start([q], { status: "waiting", model: "opus", effort: "high" });
    service.histories.s2 = history([]);
    chat.writeOwn(q, "my draft");
    chat.toggleModel();
    chat.pickHarness("opencode");
    service.action = () => ({ sid: "s2", moved: "s1" });
    await chat.setModel("acme/large", "");
    expect([chat.sid, chat.text]).toEqual(["s2", "my draft"]);
  });

  test("answering a pending ask is blocked while a model change is in flight", async () => {
    const q = ask();
    await start([q], { status: "waiting" });
    chat.pick(q, "A", true);
    chat.modelSaving = true;
    expect(await chat.answer(q)).toBe(false);
    expect(service.actions).toEqual([]);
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
    expect([chat.text, chat.sending, chat.sendingMessage]).toEqual(["look", false, null]);
    expect(toasts.text).toBe("The message was not sent: the session is busy");
  });

  test("optimistic sendingMessage appears while session_send is in flight and clears on confirmation or fallback", async () => {
    await start([], { status: "idle", arriving: [{ id: "old", text: "earlier" }] });
    let resolveSend = (_: object) => undefined as void;
    service.action = () => new Promise((resolve) => (resolveSend = resolve));

    chat.text = "hello world";
    const pending = chat.send();
    expect(chat.sendingMessage).toBe("hello world");

    // Pre-existing arriving id does not clear the optimistic message.
    open()[0]!.session({ status: "idle", arriving: [{ id: "old", text: "earlier" }] });
    expect(chat.sendingMessage).toBe("hello world");

    await settle();
    resolveSend({ ok: true });
    await pending;
    expect(chat.sendingMessage).toBe("hello world");

    // A new arriving id clears it.
    open()[0]!.session({ status: "idle", arriving: [{ id: "old", text: "earlier" }, { id: "new1", text: "hello world" }] });
    expect(chat.sendingMessage).toBeNull();

    // A user event with seq > seqAtSend also clears it.
    service.action = () => ({ ok: true });
    chat.text = "second";
    await chat.send();
    expect(chat.sendingMessage).toBe("second");
    open()[0]!.events(event({ kind: "user", text: "second", source: "panel" }));
    expect(chat.sendingMessage).toBeNull();

    // Fallback timer clears it after 2000ms if no event/status arrives.
    chat.text = "third";
    await chat.send();
    expect(chat.sendingMessage).toBe("third");
    await settle(2100);
    expect(chat.sendingMessage).toBeNull();

    // Files-only message does not set sendingMessage.
    chat.files = [new File(["abc"], "a.txt")];
    const fileSend = chat.send();
    expect(chat.sendingMessage).toBeNull();
    await settle(100);
    await fileSend;
    expect(chat.sendingMessage).toBeNull();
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

  test("sendText submits via session_send without modifying chat.text or files and returns error on failure", async () => {
    await start();
    const file = new File(["abc"], "a.txt");
    chat.text = "unsent draft";
    chat.files = [file];

    const ok = await chat.sendText("1. Option A");
    expect(ok).toBeNull();
    expect(service.actions).toEqual([{ action: "session_send", project: "shop-api", value: { sid: "s1", text: "1. Option A", task: "search-suggest" } }]);
    expect(chat.text).toBe("unsent draft");
    expect(chat.files).toEqual([file]);
    expect(chat.sendingMessage).toBe("1. Option A");

    service.action = () => json({ error: "the session is busy" }, 409);
    const failed = await chat.sendText("retry answer");
    expect(failed).toBe("The message was not sent: the session is busy");
    expect(chat.text).toBe("unsent draft");
    expect(chat.files).toEqual([file]);
    expect([chat.sending, chat.sendingMessage]).toEqual([false, null]);

    chat.modelSaving = true;
    expect(await chat.sendText("while switching model")).toContain("The message was not sent:");
    chat.modelSaving = false;
  });

  test("stop and continue", async () => {
    await start([], { status: "running" });
    expect(chat.running).toBe(true);
    await chat.interrupt();
    open()[0]!.session({ status: "stopped" });
    expect(chat.ended).toBe(true);
    await chat.resume();
    expect(service.actions.map(({ action, value }) => [action, value])).toEqual([["session_interrupt", { sid: "s1" }], ["session_continue", { sid: "s1" }]]);
  });

  test("send now asks for the messages that wait, not only for a continuation", async () => {
    await start([], { status: "running", queued: [{ id: "m1", text: "look" }] });
    await chat.sendNow();
    expect(service.actions).toMatchObject([{ action: "session_continue", value: { sid: "s1", now: true } }]);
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
      open()[0]!.events(event({ kind: "system", text: "the holder ends" }));
      open()[0]!.session({ status: "running", edit: null });
      expect(chat.editing?.text).toBe("look there");
      open()[0]!.events({ ...event({ kind: "turn_start" }), turn: 2 });
      expect(chat.editing).toBeNull();

      open()[0]!.session({ status: "idle", edit: { turn: 1, rewind: false } });
      chat.startEdit();
      expect(chat.editing).not.toBeNull();
      chat.bind("s2");
      expect(chat.editing).toBeNull();
    });

    test("there is nothing to change while the agent works, waits for an answer, or in a chat that is only shown", async () => {
      await start(said(), { edit });
      expect(chat.editable).toEqual(edit);
      chat.status = { ...chat.status!, status: "running" };
      expect(chat.editable).toBeNull();
      chat.status = { ...chat.status!, status: "waiting" };
      expect(chat.editable).toBeNull();
      chat.status = { ...chat.status!, status: "idle" };
      open()[0]!.events(event({ kind: "ask", id: "q1", ask_kind: "question", text: "Which?", options: ["A", "B"] }));
      chat.status = { ...chat.status!, status: "" };
      expect(chat.pending?.id).toBe("q1");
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
