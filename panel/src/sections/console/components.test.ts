import { cleanup, fireEvent, render, screen, within } from "@testing-library/svelte";
import { tick } from "svelte";
import { afterEach, beforeEach, describe, expect, test, vi } from "vitest";
import { chatFixture } from "../../fixtures/index.ts";
import { bodyId } from "../../kit/Dock.svelte";
import { HEAD } from "../../kit/dock.ts";
import { toasts } from "../../kit/toast.svelte.ts";
import { setLang } from "../../lib/lang.svelte.ts";
import Frame from "../../frame/Frame.svelte";
import { Chat } from "./chat/chat.svelte.ts";
import ChatView from "./chat/ChatView.svelte";
import PlanQuestionsCard from "./chat/PlanQuestionsCard.svelte";
import { openCoordinator, openedSession, openProjectChat, openSession } from "./index.ts";
import { event, history, resetPage, Service, settle, terminal } from "./testing/service.ts";
import { page, terminals } from "./testing/xterm.ts";
import Lightbox from "./terminal/Lightbox.svelte";

vi.mock("./terminal/xterm.ts", () => import("./testing/xterm.ts"));

beforeEach(() => {
  resetPage();
  setLang("en");
});
afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
  vi.useRealTimers();
  vi.restoreAllMocks();
});

describe("the console on the page", () => {
  let service: Service;
  const strip = () => screen.getByRole("tablist", { name: "Consoles" });
  const tabs = () => within(strip()).getAllByRole("tab");
  const names = () => tabs().map((tab) => tab.dataset.key!.split("|").at(-1));
  const menuItem = (name: string) => fireEvent.click(screen.getByRole("menuitem", { name }));

  async function open(options: ConstructorParameters<typeof Service>[0] = {}) {
    service = new Service(options);
    service.terminals = ["cache-cart-totals", "csv-export", "dark-mode"].map((task) => terminal(`t-${task}`, task));
    localStorage.setItem("takt.consoles", JSON.stringify({ tabs: [], mode: "tabs" }));
    render(Frame, { panel: service.panel });
    await settle(500);
    for (const socket of service.connections.openSockets) socket.accept();
    await tick();
  }

  test("a click shows a tab with its terminal, and the terminal takes the focus", async () => {
    await open();
    await fireEvent.click(tabs()[1]!);
    await settle(20);
    expect(tabs()[1]!.getAttribute("aria-selected")).toBe("true");
    expect(document.activeElement).toBe(terminals[1]!.textarea);
    expect(terminals.map((term) => term.host.offsetParent !== null)).toEqual([false, true, false]);
  });

  test("clicking another task's brick clears the highlight on the previous brick", async () => {
    await open();
    const brickOf = (task: string) => document.querySelector<HTMLElement>(`[data-row="shop-api|${task}"] [data-brick]`)!;
    await fireEvent.click(brickOf("cache-cart-totals"));
    await settle(20);
    expect(brickOf("cache-cart-totals").classList.contains("opened")).toBe(true);
    expect(brickOf("csv-export").classList.contains("opened")).toBe(false);
    await fireEvent.click(brickOf("csv-export"));
    await settle(20);
    expect(brickOf("cache-cart-totals").classList.contains("opened")).toBe(false);
    expect(brickOf("csv-export").classList.contains("opened")).toBe(true);
  });

  describe("the message field of a chat that the user opens", () => {
    const field = () => screen.getByRole("textbox", { name: "Message to the session" });
    async function openChat(status = {}) {
      await open();
      service.histories.s1 = history([], status);
      service.action = () => ({ kind: "chat", sid: "s1" });
    }

    test("takes the focus by the button that gives a task, also when the chat is open already", async () => {
      await openChat();
      const button = screen.getAllByRole("button", { name: "Give a task to shop-api" })[0]!;
      for (let i = 0; i < 2; i++) {
        button.focus();
        await fireEvent.click(button);
        await settle();
        expect(document.activeElement).toBe(field());
      }
    });

    test("takes the focus in the chat of the shared coordinator, whose tab shows before its chat", async () => {
      await openChat();
      openCoordinator(service.panel);
      await settle();
      expect(document.activeElement).toBe(field());
    });

    test.each(["stopped", "failed"])("an ended session (%s) has the field too: it takes the focus and a message goes to it", async (status) => {
      await openChat({ status });
      for (let i = 0; i < 2; i++) { // the second time it is known that the session has ended
        openProjectChat(service.panel, "shop-api");
        await settle();
      }
      expect(document.activeElement).toBe(field());
      await fireEvent.input(field(), { target: { value: "go on" } });
      await fireEvent.click(screen.getByRole("button", { name: "Send" }));
      await settle();
      expect(service.actions).toContainEqual(expect.objectContaining({ action: "session_send" }));
    });
  });

  test("the chat of a task that waits for the approval of its plan has the button, and a press approves", async () => {
    await open();
    Object.assign(service.task("search-suggest"), { state: "plan_review", needs: "the plan waits for your approval", pr_url: "https://example.com/pull/61", pr: 61 });
    await service.tick();
    service.histories.s1 = history([]);
    service.action = () => ({ kind: "chat", sid: "s1" });
    openSession(service.panel, "shop-api", "search-suggest");
    await settle(100);
    const strip = within(screen.getByRole("region", { name: "What is needed from you" }));
    expect(strip.getByRole("link", { name: "PR #61" })).toBeTruthy();
    await fireEvent.click(strip.getByRole("button", { name: "Approve plan" }));
    await settle();
    expect(service.actions).toContainEqual({ action: "approve", project: "shop-api", id: "search-suggest" });
  });

  test("plan questions render inline in the current planner chat and compactly in another session tab", async () => {
    await open();
    const task = service.task("search-suggest");
    Object.assign(task, {
      state: "plan_review",
      needs: "the plan has questions",
      questions: ["Which index?\n- Option A\n- Option B", "How many rows?"],
      pr: 61,
      pr_url: "https://example.com/pull/61",
      session: { id: "s1", role: "planner", state: "idle" },
      session_steps: {
        items: [
          { key: "k0", sid: "s0", role: "worker", kind: "session", chat: true, state: "ended" },
          { key: "k1", sid: "s1", role: "planner", kind: "session", chat: true, state: "idle" },
        ],
        rounds: [],
      },
    });
    await service.tick();
    service.histories.s1 = history([]);
    service.histories.s0 = history([]);
    service.action = (req) => ({ kind: "chat", sid: (req as { sid?: string }).sid ?? "s1" });

    // Current planner tab shows PlanQuestionsCard and hides yellow ChatActions.
    openSession(service.panel, "shop-api", "search-suggest");
    await settle(100);
    const card = within(screen.getByRole("region", { name: "Planner's questions" }));
    expect(card.getByText(/Which index\?/)).toBeTruthy();
    expect(card.getByText("Option A")).toBeTruthy();
    expect(card.getByText(/How many rows\?/)).toBeTruthy();
    expect(card.getByRole("link", { name: /PR #61/ })).toBeTruthy();
    expect(screen.queryByRole("region", { name: "What is needed from you" })).toBeNull();

    // Typing in the bottom chat box is preserved when submitting via PlanQuestionsCard.
    const chatBox = screen.getByRole<HTMLTextAreaElement>("textbox", { name: "Message to the session" });
    await fireEvent.input(chatBox, { target: { value: "keep this note" } });
    await fireEvent.input(card.getByRole("textbox", { name: "Answer to question 1" }), { target: { value: "Option A" } });
    await fireEvent.click(card.getByRole("button", { name: "Answer" }));
    await settle();
    expect(service.actions).toContainEqual({
      action: "session_send",
      project: "shop-api",
      value: { sid: "s1", text: "1. Option A", task: "search-suggest" },
    });
    expect(chatBox.value).toBe("keep this note");

    // Non-current session tab hides PlanQuestionsCard and shows compact ChatActions without <ol>.
    openSession(service.panel, "shop-api", "search-suggest", "k0");
    await settle(100);
    expect(screen.queryByRole("region", { name: "Planner's questions" })).toBeNull();
    const stripRegion = screen.getByRole("region", { name: "What is needed from you" });
    expect(stripRegion.querySelector("ol")).toBeNull();
    expect(within(stripRegion).getByRole("button", { name: "Answer" })).toBeTruthy();
    expect(within(stripRegion).getByRole("link", { name: "PR #61" })).toBeTruthy();
  });

  test("the menu of a tab, by mouse and by keyboard", async () => {
    await open();
    await fireEvent.contextMenu(tabs()[2]!);
    await menuItem("Pin");
    expect(names()).toEqual(["dark-mode", "cache-cart-totals", "csv-export"]);
    const last = tabs()[2]!;
    last.focus();
    await fireEvent.contextMenu(last); // the menu key does the same
    await fireEvent.keyDown(document.activeElement!, { key: "Escape" });
    expect(screen.queryByRole("menu")).toBeNull();
    expect(document.activeElement).toBe(last);
    await fireEvent.contextMenu(last);
    await menuItem("Close other tabs");
    await settle();
    expect(names()).toEqual(["dark-mode", "csv-export"]);
    expect(service.closed).toEqual(["t-cache-cart-totals"]);
    await fireEvent.click(screen.getByRole("button", { name: "Close console csv-export" }));
    await fireEvent.contextMenu(tabs()[0]!);
    expect(screen.getByRole("menuitem", { name: "Close other tabs" }).hasAttribute("disabled")).toBe(true);
    expect(screen.getByRole("menuitem", { name: "Unpin" })).toBeTruthy();
  });

  describe("sessions with places of their own", () => {
    const [CART, CSV, DARK] = ["cache-cart-totals", "csv-export", "dark-mode"] as const;
    const idOf = (task: string) => `console:t|shop-api|${task}`;
    const bodyOf = (task: string) => document.getElementById(bodyId(idOf(task)))!;
    const inStrip = (task: string) => tabs().find((tab) => tab.dataset.key!.endsWith(task))!;
    /** The title in the dock, not in the strip. */
    const titleOf = (task: string) => document.querySelector<HTMLElement>(`[data-dock-panel="${idOf(task)}"]`);
    const items = () => screen.getAllByRole("menuitem").map((item) => item.textContent!.trim());
    const onScreen = () => [CART, CSV, DARK].filter((task) => !bodyOf(task).hidden);
    const dock = async (task: string, where = "Bottom, full width") => {
      await fireEvent.contextMenu(inStrip(task));
      await menuItem("Move");
      await tick();
      await menuItem(where);
      await settle(20);
    };
    /** Terminals that left the document for a moment have lost their picture. */
    function watch(): () => boolean {
      const changes = new MutationObserver(() => undefined);
      changes.observe(document.body, { childList: true, subtree: true });
      return () => changes.takeRecords().flatMap(({ removedNodes }) => [...removedNodes]).some((node) => terminals.some((term) => node.contains(term.host)));
    }

    test("a session goes out by the menu and back; its title closes it, and its terminal never leaves the page", async () => {
      await open();
      const left = watch();
      await dock(CSV);
      expect(names()).toEqual([CART, DARK]);
      expect(titleOf(CSV)!.textContent).toContain(CSV);
      expect(document.activeElement).toBe(titleOf(CSV));
      expect(onScreen()).toEqual([CART, CSV]);
      expect(within(bodyOf(CSV)).getByRole("button", { name: "Interrupt" })).toBeTruthy(); // its own header

      await fireEvent.contextMenu(titleOf(CSV)!);
      expect(items()).toEqual(["Pin", "Move"]);
      await menuItem("Move");
      await tick();
      expect(screen.getByRole("menuitem", { name: "Back into “Sessions”" })).toBeTruthy();
      await menuItem("Back into “Sessions”");
      await settle(20);
      expect(titleOf(CSV)).toBeNull();
      expect(names()).toEqual([CART, DARK, CSV]);
      expect(inStrip(CSV).getAttribute("aria-selected")).toBe("true");
      await fireEvent.contextMenu(inStrip(CSV));
      expect(items()).toEqual(["Close other tabs", "Pin", "Move"]);
      await fireEvent.keyDown(document.activeElement!, { key: "Escape" });
      expect(left()).toBe(false);

      await dock(DARK);
      await fireEvent.click(screen.getByRole("button", { name: `Close console ${DARK}` }));
      await settle();
      expect([titleOf(DARK), service.closed]).toEqual([null, [`t-${DARK}`]]);
    });

    test("two terminals on screen take the sizes of their places, and both take input", async () => {
      await open();
      await dock(CSV);
      Object.assign(page, { cols: 77, rows: 20 });
      await dock(DARK); // one more comes, and the places of the others change
      const cols = (task: string) => terminals.find((term) => bodyOf(task).contains(term.host))!;
      expect([CART, CSV, DARK].map((task) => cols(task).cols)).toEqual([77, 77, 77]);
      for (const task of [CSV, DARK]) cols(task).type(`to ${task}`);
      expect(service.connections.openSockets.flatMap(({ sent }) => sent).filter((text) => String(text).startsWith("to "))).toEqual([`to ${CSV}`, `to ${DARK}`]);
    });

    test("with all of them outside the tabs say so", async () => {
      await open();
      for (const task of [CART, CSV, DARK]) await dock(task);
      expect(onScreen()).toEqual([CART, CSV, DARK]);
      expect(screen.queryByRole("tablist", { name: "Consoles" })).toBeNull();
      expect(screen.getByText("All open sessions are in their own panels")).toBeTruthy();
      await fireEvent.contextMenu(titleOf(CSV)!);
      await menuItem("Move");
      await tick();
      await menuItem("Default layout");
      await settle(20);
      expect(names()).toEqual([CART, CSV, DARK]);
      expect(onScreen()).toEqual([CSV]);
    });

    test("they come back to their places after a load of the page, with a name before the service has answered", async () => {
      await open();
      await dock(CSV);
      cleanup();
      const { terminals: before } = service;
      service = new Service();
      service.terminals = before;
      render(Frame, { panel: service.panel });
      await tick();
      expect(titleOf(CSV)!.textContent).toBe(CSV);
      expect(bodyOf(CSV).textContent).toBe("connecting…");
      expect(bodyOf(CSV).querySelector("[data-console]")).toBeNull();
      await settle(500);
      expect(names()).toEqual([CART, DARK]);
      expect(onScreen()).toEqual([CART, CSV]);
      expect(terminals.some((term) => !term.disposed && bodyOf(CSV).contains(term.host))).toBe(true);
    });

    test("under 1440 px all are in one column, and nothing leaves the page on the way there and back", async () => {
      await open();
      await dock(CSV);
      const left = watch();
      const width = async (value: number) => {
        vi.stubGlobal("innerWidth", value);
        window.dispatchEvent(new Event("resize"));
        await settle(20);
      };
      await width(1200);
      service.panel.ui.showPanel("tabs"); // the drawer
      await settle();
      expect(names()).toEqual([CART, CSV, DARK]);
      await fireEvent.contextMenu(inStrip(CSV));
      expect(items()).toEqual(["Close other tabs", "Pin"]);
      await fireEvent.keyDown(document.activeElement!, { key: "Escape" });
      await width(1920);
      expect([names(), titleOf(CSV) !== null]).toEqual([[CART, DARK], true]);
      expect(left()).toBe(false);
    });

    test("the tab of a finished task closes by itself: its open menu goes, the other places stay", async () => {
      await open();
      await dock(CSV);
      await dock(DARK);
      const { ui } = service.panel;
      service.action = ({ action }) => (action === "get_machine_settings" ? { console_close_finished: true } : {});
      await service.tick();
      await fireEvent.contextMenu(titleOf(DARK)!);
      expect(screen.getByRole("menu")).toBeTruthy();
      service.task(DARK).state = "merged";
      for (const item of service.items(DARK)) item.state = "ended";
      await service.tick();
      expect(screen.queryByRole("menu")).toBeNull();
      expect(ui.places).toEqual([idOf(CSV)]);
      expect(onScreenOf([CART, CSV])).toEqual([CART, CSV]);
    });
    const onScreenOf = (tasks: string[]) => tasks.filter((task) => !bodyOf(task).hidden);

    test("the button of its header puts it over the board and back", async () => {
      await open();
      await dock(CSV);
      const { layout } = service.panel.ui;
      await fireEvent.click(within(bodyOf(CSV)).getByRole("button", { name: "Expand the console over the board" }));
      expect([service.panel.ui.expanded, onScreen()]).toEqual([idOf(CSV), [CSV]]);
      await fireEvent.contextMenu(titleOf(CSV)!);
      expect(items()).toEqual(["Pin"]);
      await fireEvent.keyDown(document.activeElement!, { key: "Escape" });
      await fireEvent.click(within(bodyOf(CSV)).getByRole("button", { name: "Bring the board back" }));
      expect([service.panel.ui.expanded, onScreen(), service.panel.ui.layout]).toEqual([null, [CART, CSV], layout]);
    });

    test("tabs change their order by a drag in the strip", async () => {
      vi.spyOn(HTMLElement.prototype, "clientWidth", "get").mockReturnValue(1920);
      vi.spyOn(HTMLElement.prototype, "clientHeight", "get").mockReturnValue(900);
      vi.spyOn(HTMLElement.prototype, "offsetHeight", "get").mockReturnValue(40);
      HTMLElement.prototype.setPointerCapture = () => undefined;
      await open();
      const left = watch();
      const first = inStrip(CART);
      vi.spyOn(first, "getBoundingClientRect").mockReturnValue({ left: 1400, width: 100 } as DOMRect);
      document.elementsFromPoint = () => [first];
      const over = { clientX: 1410, clientY: HEAD + 10, buttons: 1 };
      const dragged = inStrip(DARK);
      await fireEvent.pointerDown(dragged, { button: 0, clientX: 1700, clientY: HEAD + 10, buttons: 1 });
      await fireEvent.pointerMove(dragged, over);
      await fireEvent.pointerUp(dragged, over);
      await settle(20);
      expect(names()).toEqual([DARK, CART, CSV]);
      expect(tabs()[0]).toBe(dragged);
      expect(left()).toBe(false);
    });
  });

  test("the sessions of a task: a choice opens one, Escape goes back to the button", async () => {
    await open();
    const button = screen.getByRole("button", { name: /sessions: 2/ });
    await fireEvent.click(button);
    await fireEvent.keyDown(document.activeElement!, { key: "Escape" });
    expect(screen.queryByRole("listbox")).toBeNull();
    expect(document.activeElement).toBe(button);
    await fireEvent.click(button);
    await fireEvent.click(within(screen.getByRole("listbox")).getAllByRole("option")[0]!);
    await settle();
    expect(screen.getByRole("button", { name: "Continue" })).toBeTruthy(); // the ended planner
    expect(service.connections.openSockets).toHaveLength(2);
  });

  test("the chat of a project has the name of the project, the shared one is the coordinator", async () => {
    await open();
    service.state.projects.find(({ key }) => key === "shop-api")!.name = "Web shop";
    await service.tick();
    service.histories.s1 = history([]);
    service.action = () => ({ kind: "chat", sid: "s1" });
    openProjectChat(service.panel, "shop-api");
    await settle();
    expect(within(strip()).getByRole("tab", { name: /^Web shop/ }).getAttribute("aria-selected")).toBe("true");
    expect(within(strip()).queryByRole("tab", { name: /Coordinator/ })).toBeNull();
    openCoordinator(service.panel);
    await settle();
    expect(within(strip()).getByRole("tab", { name: /^Coordinator/ }).getAttribute("aria-selected")).toBe("true");
  });

  test("“Interrupt” sends Escape to the program", async () => {
    await open();
    await fireEvent.click(screen.getByRole("button", { name: "Interrupt" }));
    expect(service.connections.openSockets[0]!.sent.at(-1)).toBe("\x1b");
  });

  test("the last closed console leaves the column with a word about it", async () => {
    await open();
    for (const button of screen.getAllByRole("button", { name: /^Close console / })) await fireEvent.click(button);
    expect(screen.getByText("No open sessions")).toBeTruthy();
  });

  test("a new state leaves the rows of the strip and the terminals in place", async () => {
    await open();
    const before = tabs();
    const hosts = terminals.map((term) => term.host.parentElement);
    await service.tick();
    expect(tabs()).toEqual(before);
    tabs().forEach((tab, i) => expect(tab).toBe(before[i]));
    expect(terminals.map((term) => term.host.parentElement)).toEqual(hosts);
  });

  test("a page that is older than the app says so and reloads only by the button", async () => {
    page.fails = true;
    const reload = vi.fn();
    await open({ reload });
    expect(screen.getByText(/The panel was updated while this page was open/)).toBeTruthy();
    expect(reload).not.toHaveBeenCalled();
    await fireEvent.click(screen.getByRole("button", { name: "Reload" }));
    expect(reload).toHaveBeenCalledOnce();
  });

  test("the coordinator that waits for trust says so too: there is no console to answer in", async () => {
    await open();
    page.fails = true;
    service.action = ({ action }) => (action === "home_trusted" ? { trusted: false } : { terminal: "t-trust", kind: "trust", trust: true });
    openCoordinator(service.panel);
    await settle();
    expect(screen.getByRole("button", { name: "Reload" })).toBeTruthy();
    expect(screen.queryByText(/answer the prompt in the console below/)).toBeNull();
  });

  test("a task that has not started says what it waits for", async () => {
    await open();
    Object.assign(service.task("dark-mode"), { state: "new", session: null, sessions: [], session_steps: { items: [], rounds: [] }, waits_for: ["csv-export (merge)"] });
    await service.tick();
    await fireEvent.click(screen.getByRole("button", { name: "Close console dark-mode" }));
    openSession(service.panel, "shop-api", "dark-mode");
    await settle();
    expect(screen.getByText("◆ Does not start until this is ready: csv-export")).toBeTruthy();
    expect(screen.getByText(/not started yet/)).toBeTruthy();
  });

  test("the server opens nothing of a project that does not give its chats, and no connection", async () => {
    service = new Service({ mode: "server" });
    for (const project of service.state.projects) delete project.chats;
    const { key } = service.state.projects[0]!;
    render(Frame, { panel: service.panel });
    await settle(500);
    expect(document.querySelector("[data-console]")?.textContent ?? "").toBe("");
    expect(screen.queryByRole("tablist", { name: "Consoles" })).toBeNull();
    openSession(service.panel, key, "cache-cart-totals");
    openProjectChat(service.panel, key);
    openCoordinator(service.panel);
    await settle(3000);
    expect(openedSession(service.panel, key, "cache-cart-totals")).toBe("");
    expect(service.calls.filter((call) => call.route.startsWith("POST "))).toEqual([]);
    expect(service.connections.channels).toBe(0);
    expect([...service.connections.sockets, ...service.connections.live.sockets]).toHaveLength(0);
    expect(service.calls.some((call) => ["GET /api/terminals", "POST /api/panel-log"].includes(call.route))).toBe(false);
  });
});

describe("the chat", () => {
  let service: Service;
  let chat: Chat;
  async function open(record = chatFixture(), role = "worker", onimage?: (src: string, name: string) => void) {
    service = new Service();
    service.histories.s1 = record;
    chat = new Chat(service.panel, "shop-api", "search-suggest");
    chat.bind("s1");
    render(ChatView, { chat, role, onimage });
    await settle();
  }
  afterEach(() => chat.stop());
  const come = async (one: ReturnType<typeof event>) => {
    service.connections.live.openChats[0]!.events(one);
    await tick();
  };

  test("a read-only chat has no input, no answer buttons and no threshold", async () => {
    await open();
    chat.readOnly = true;
    chat.status = { ...chat.status!, queued: [{ id: "m1", text: "a message of the queue" }] };
    await tick();
    expect(screen.getByText("a message of the queue")).toBeTruthy();
    expect(screen.queryByRole("button", { name: "Take the message back" })).toBeNull();
    expect(screen.getByText("The queue leads the reviewer: view only")).toBeTruthy();
    expect(screen.queryByRole("textbox")).toBeNull();
    expect(screen.queryAllByRole("radio")).toEqual([]);
    expect(screen.queryByRole("button", { name: /Answer|Next|Send|Continue/ })).toBeNull();
    await fireEvent.click(screen.getByRole("button", { name: /context \d+%/ }));
    expect(within(screen.getByRole("dialog")).queryByRole("radiogroup")).toBeNull();
    await chat.send();
    expect(service.actions).toEqual([]);
  });

  const waiting = { status: "stopped", queued: [{ id: "m1", text: "check the empty query" }] };
  const button = (name: string) => screen.queryByRole("button", { name });

  test("a message that the stopped session did not get has the button that sends it again", async () => {
    await open(history([], waiting));
    expect(button("Send now")).toBeNull();
    await fireEvent.click(button("Send again")!);
    await settle();
    expect(service.actions).toEqual([expect.objectContaining({ action: "session_continue", value: { sid: "s1" } })]);
  });

  test("a message that waits for a limit can only be sent now", async () => {
    await open(history([], { ...waiting, limit: { at: null } }));
    expect(button("Send again")).toBeNull();
    expect(button("Send now")).toBeTruthy();
  });

  test.each([
    ["without a message that waits", history([], { status: "stopped" }), false],
    ["in a read-only chat", history([], waiting), true],
  ])("an ended session %s has no button to continue it", async (_, record, readOnly) => {
    await open(record);
    chat.readOnly = readOnly;
    await tick();
    expect(button("Send again")).toBeNull();
    expect(button("Continue the session")).toBeNull();
  });

  test("a new event leaves the DOM of the other rows", async () => {
    await open();
    const rows = () => [...screen.getByRole("log").firstElementChild!.children];
    await fireEvent.click(screen.getByRole("button", { name: /command/ })); // the calls stand under one line
    const before = rows();
    await fireEvent.click(screen.getByRole("button", { name: /^read/ }));
    await come(event({ kind: "text", id: "new", text: "one more", seq: 1000 }));
    expect(rows()).toHaveLength(before.length + 1);
    before.forEach((row, i) => expect(rows()[i]).toBe(row));
    expect(screen.getByRole("button", { name: /^read/ }).getAttribute("aria-expanded")).toBe("true");
  });

  const call = (id: string, more = {}) => event({ kind: "tool", id, name: "Bash", title: `call ${id}`, status: "done", output: `output ${id}`, ...more });
  const expanded = (name: RegExp) => screen.getByRole("button", { name }).getAttribute("aria-expanded");

  test("an open card stays open when the next call joins it", async () => {
    await open(history([event({ kind: "turn_start" }), call("a")], { status: "running" }));
    await fireEvent.click(screen.getByRole("button", { name: /call a/ }));
    await come(call("b", { status: "running" }));
    expect(screen.getAllByRole("button", { name: /call b/ })).toHaveLength(2); // the line of the run and the card
    expect(expanded(/call a/)).toBe("true");
    await come(call("b"));
    expect(expanded(/^Ran 2 commands/)).toBe("true");
    await fireEvent.click(screen.getByRole("button", { name: /^Ran 2 commands/ }));
    expect(screen.queryByRole("button", { name: /call a/ })).toBeNull();
  });

  test("the end of a turn folds its work, but not under the eyes of a reader", async () => {
    const work = () => [event({ kind: "turn_start" }), call("a"), event({ kind: "text", text: "done" })];
    await open(history(work(), { status: "running" }));
    await come(event({ kind: "turn_end", reason: "stop" }));
    expect(expanded(/^Worked for/)).toBe("false");
    expect(screen.queryByRole("button", { name: /call a/ })).toBeNull();
    expect(screen.getByText("done")).toBeTruthy();

    await fireEvent.click(screen.getByRole("button", { name: /^Worked for/ }));
    expect(screen.getByRole("button", { name: /call a/ })).toBeTruthy();

    const log = screen.getByRole("log");
    Object.defineProperty(log, "scrollHeight", { value: 5000 });
    await fireEvent.scroll(log); // the end is far below
    for (const one of [event({ kind: "turn_start" }), call("c"), event({ kind: "turn_end", reason: "stop" })]) await come(one);
    expect(expanded(/call c/)).toBe("false"); // the card itself is closed, but in view
  });

  test("one click opens the calls of a turn; with more than one run each run stays one line", async () => {
    const end = () => event({ kind: "turn_end", reason: "stop" });
    await open(history([event({ kind: "turn_start" }), call("a"), call("b"), event({ kind: "text", text: "done" }), end()], { status: "idle" }));
    await fireEvent.click(screen.getByRole("button", { name: /^Worked for/ }));
    expect(screen.getAllByRole("button", { name: /call [ab]/ })).toHaveLength(2);
    expect(screen.queryByRole("button", { name: /^Ran 2 commands/ })).toBeNull();

    for (const one of [event({ kind: "turn_start" }), call("c"), call("d"), event({ kind: "text", text: "half" }), call("e"), call("f"), end()]) await come(one);
    await fireEvent.click(screen.getAllByRole("button", { name: /^Worked for/ })[1]!);
    expect(screen.getAllByRole("button", { name: /^Ran 2 commands/ })).toHaveLength(2);
  });

  test("a link to a task of this panel opens in the panel, another one in the browser of the system", async () => {
    const here = `${location.origin}/#open=csv-export&project=shop-api`;
    await open(history([event({ kind: "text", text: `[csv-export](${here}) and [PR #7](https://example.com/pull/7)` })]));
    await fireEvent.click(screen.getByRole("link", { name: "csv-export" }));
    expect(location.hash).toBe("#open=csv-export&project=shop-api");
    expect(service.actions).toEqual([]);
    await fireEvent.click(screen.getByRole("link", { name: "PR #7" }));
    await settle();
    expect(service.actions).toEqual([{ action: "open_url", value: "https://example.com/pull/7" }]);
  });

  test("a message that the user has not typed says who it is from", async () => {
    await open(history([event({ kind: "user", text: "the task", source: "queue" }), event({ kind: "user", text: "my words", source: "panel" })]));
    expect(screen.getAllByText("Coordinator · the Takt queue")).toHaveLength(1);
    expect(screen.getByText("the task").closest(".row")!.textContent).toContain("Coordinator");
    expect(screen.getByText("my words").closest(".row")!.textContent).not.toContain("Coordinator");
  });

  test("a message of the coordinator is Markdown with its tables, the words of the user stay as typed", async () => {
    const source = "**Amounts**\n\n| Item | Count |\n|---|--:|\n| [tea](https://example.com/tea) | 7 |";
    await open(history([event({ kind: "user", text: source, source: "queue" }), event({ kind: "user", text: source, source: "panel" })]));
    const table = within(screen.getByRole("table"));
    expect(table.getAllByRole("columnheader").map((cell) => cell.textContent)).toEqual(["Item", "Count"]);
    expect(table.getByRole("cell", { name: "7" }).style.textAlign).toBe("right");
    await fireEvent.click(table.getByRole("link", { name: "tea" }));
    await settle();
    expect(service.actions).toEqual([{ action: "open_url", value: "https://example.com/tea" }]);
    expect(screen.getByRole("log").textContent).toContain(source);
  });

  test("a card named by the description of a command shows the command when it opens", async () => {
    await open(history([call("a", { title: "Run the tests", input: { command: "npm test", description: "Run the tests" } })]));
    expect(screen.queryByText("npm test")).toBeNull();
    await fireEvent.click(screen.getByRole("button", { name: /Run the tests/ }));
    expect(screen.getByText("npm test")).toBeTruthy();
  });

  test("hovering a collapsed command card shows the full command in a tooltip; expanding hides the tooltip and shows the full command", async () => {
    const full = "git log --oneline\ngit status --short";
    await open(history([call("cmd1", { title: full, input: { command: full }, output: "ok" })]));
    const head = screen.getByRole("button", { name: /git log --oneline/ });
    await fireEvent.mouseEnter(head);
    const tooltip = screen.getByRole("tooltip");
    expect(tooltip.textContent).toBe(full);
    await fireEvent.mouseLeave(head);
    expect(screen.queryByRole("tooltip")).toBeNull();

    await fireEvent.click(head);
    expect(head.getAttribute("aria-expanded")).toBe("true");
    expect(head.querySelector("code")!.textContent).toBe(full);
    await fireEvent.mouseEnter(head);
    expect(screen.queryByRole("tooltip")).toBeNull();
  });

  test("a read tool card renders a clickable normalized file path locally (including read-only chats) and plain text on the server", async () => {
    const readEvt = event({
      kind: "tool",
      id: "r1",
      name: "Read",
      title: "/C:/repo/src/app.ts",
      input: { file_path: "/C:/repo/src/app.ts" },
      status: "done",
      output: "export {};",
    });
    await open(history([readEvt]));
    chat.readOnly = true;
    await tick();

    const toggle = screen.getByRole("button", { name: /^Read$/ });
    const fileBtn = screen.getByRole("button", { name: "C:/repo/src/app.ts" });
    expect(toggle.getAttribute("aria-expanded")).toBe("false");

    await fireEvent.click(fileBtn);
    await settle();
    expect(toggle.getAttribute("aria-expanded")).toBe("false");
    expect(service.actions).toEqual([{ action: "open_file", value: "C:/repo/src/app.ts", sid: "s1", project: "shop-api" }]);

    // on the remote server panel the path is plain text and does not trigger open_file
    const remote = new Service({ mode: "server" });
    remote.histories.s2 = history([readEvt]);
    const remoteChat = new Chat(remote.panel, "shop-api", "search-suggest");
    remoteChat.bind("s2");
    const view = render(ChatView, { chat: remoteChat, role: "worker" });
    await settle();
    expect(within(view.container).queryByRole("button", { name: "C:/repo/src/app.ts" })).toBeNull();
    expect(within(view.container).getByRole("button", { name: /Read.*C:\/repo\/src\/app\.ts/ })).toBeTruthy();
  });

  test("diff headers strip spurious leading slashes before Windows drive letters", async () => {
    const editEvt = event({
      kind: "tool",
      id: "e1",
      name: "Edit",
      title: "/C:/repo/src/app.ts",
      status: "done",
      diff: [{ path: "/C:/repo/src/app.ts", added: 1, removed: 0, patch: "+line\n" }],
    });
    await open(history([editEvt]));
    await fireEvent.click(screen.getByRole("button", { name: /C:\/repo\/src\/app\.ts/ }));
    expect(document.querySelector(".path")!.textContent).toBe("C:/repo/src/app.ts");
  });

  test("a question of two parts is answered in the card", async () => {
    await open();
    await fireEvent.click(screen.getAllByRole("radio")[1]!);
    expect(screen.queryAllByRole("checkbox")).toEqual([]); // the choice alone does not go on
    await fireEvent.click(screen.getByRole("button", { name: "Next" }));
    const boxes = screen.getAllByRole("checkbox");
    await fireEvent.click(boxes[0]!);
    await fireEvent.click(boxes[2]!);
    await fireEvent.click(screen.getByRole("button", { name: "Answer" }));
    await settle();
    expect(service.actions[0]).toMatchObject({ action: "session_answer", value: { reply: ["По алфавиту", "Товары, Бренды"] } });
    await come(event({ kind: "answer", ask_id: "que_1", reply: "По алфавиту, Товары, Бренды", replies: ["По алфавиту", "Товары, Бренды"], seq: 1000 }));
    expect(screen.queryByRole("button", { name: "Answer" })).toBeNull();
    expect(screen.getAllByText(/^Answer: /).map((one) => one.textContent)).toEqual(["Answer: По алфавиту", "Answer: Товары, Бренды"]);
  });

  test("a question can be skipped, also after a choice; the skipped one says so afterwards", async () => {
    await open();
    await fireEvent.click(screen.getAllByRole("radio")[1]!);
    await fireEvent.click(screen.getByRole("button", { name: "Next" }));
    await fireEvent.click(screen.getAllByRole("checkbox")[0]!);
    await fireEvent.click(screen.getByRole("button", { name: "Skip" }));
    await settle();
    expect(service.actions).toMatchObject([{ action: "session_answer", value: { reply: ["По алфавиту", ""] } }]);
    await come(event({ kind: "answer", ask_id: "que_1", reply: "По алфавиту", replies: ["По алфавиту", ""], seq: 1000 }));
    expect(screen.getAllByText(/^Answer: |^Skipped$/).map((one) => one.textContent)).toEqual(["Answer: По алфавиту", "Skipped"]);
  });

  test("a single question can be skipped, a permission cannot", async () => {
    await open(history([event({ kind: "ask", id: "q1", ask_kind: "question", text: "Which?", options: ["A", "B"] })], { status: "waiting" }));
    await fireEvent.click(screen.getByRole("button", { name: "Skip" }));
    await settle();
    expect(service.actions).toMatchObject([{ action: "session_answer", value: { ask_id: "q1", reply: [] } }]);
    await come(event({ kind: "answer", ask_id: "q1", reply: "", seq: 1000 }));
    expect(screen.getByText("Skipped")).toBeTruthy();
    await come(event({ kind: "ask", id: "p1", ask_kind: "permission", text: "Run it?", options: ["once", "reject"], seq: 1001 }));
    expect(screen.getByText("Run it?")).toBeTruthy();
    expect(screen.queryByRole("button", { name: "Skip" })).toBeNull();
  });

  test("a question that was closed without an answer says so", async () => {
    const asked = (id: string) => event({ kind: "ask", id, ask_kind: "question", text: `${id}?`, options: ["A", "B"] });
    await open(history([asked("q1"), event({ kind: "answer", ask_id: "q1", reply: "cancel" }), asked("q2")], { status: "stopped" }));
    expect(screen.getAllByText("Not answered")).toHaveLength(2);
    expect(screen.queryByText(/^Answer: /)).toBeNull();
  });

  test("each answer stands under its own question; an older log has one line with all the answers under the questions", async () => {
    const part = (text: string) => ({ key: text, text, options: ["A", "B"], multiple: false, custom: true });
    const asked = (id: string, first: string, second: string) =>
      event({ kind: "ask", id, ask_kind: "question", text: `${first}\n${second}`, options: [], questions: [part(first), part(second)] });
    await open(history([
      asked("q1", "Sort?", "Show?"), event({ kind: "answer", ask_id: "q1", reply: "A, B", replies: ["A", "B"] }),
      asked("q2", "Color?", "Size?"), event({ kind: "answer", ask_id: "q2", reply: "B, A" }),
    ]));
    const lines = screen.getAllByText(/^(Sort|Show|Color|Size)\?$|^Answer: /).map((one) => one.textContent);
    expect(lines).toEqual(["Sort?", "Answer: A", "Show?", "Answer: B", "Color?", "Size?", "Answer: B, A"]);
  });

  test("the options of a question show their explanations, and the answer is still the label", async () => {
    const question = { key: "q", header: "Color", text: "Which color?", options: ["Red", "Blue"], descriptions: ["advised: warm", ""], multiple: false, custom: true };
    await open(history([event({ kind: "ask", id: "que_2", ask_kind: "question", text: question.text, options: question.options, questions: [question] })],
      { status: "waiting" }));
    expect(screen.getByText("advised: warm")).toBeTruthy();
    expect(screen.getByRole("radio", { name: "Blue" })).toBeTruthy(); // nothing under an option without one
    await fireEvent.click(screen.getByRole("radio", { name: /^Red/ }));
    await fireEvent.click(screen.getByRole("button", { name: "Answer" }));
    await settle();
    expect(service.actions[0]).toMatchObject({ action: "session_answer", value: { reply: ["Red"] } });
  });

  test("Enter in the field of an own answer goes to the next part, and on the last one sends the answer", async () => {
    const part = (key: string) => ({ key, text: `${key}?`, options: ["A", "B"], multiple: false, custom: true });
    await open(history([event({ kind: "ask", id: "que_3", ask_kind: "question", text: "first?", questions: [part("first"), part("second")] })], { status: "waiting" }));
    const field = () => screen.getByRole("textbox", { name: "Your own answer" });
    await fireEvent.keyDown(field(), { key: "Enter" }); // nothing to send yet
    expect(screen.getByText("first?")).toBeTruthy();
    await fireEvent.input(field(), { target: { value: "one" } });
    await fireEvent.keyDown(field(), { key: "Enter" });
    expect(screen.getByText("second?")).toBeTruthy();
    expect(service.actions).toEqual([]);
    await fireEvent.input(field(), { target: { value: "two" } });
    await fireEvent.keyDown(field(), { key: "Enter" });
    await settle();
    expect(service.actions).toMatchObject([{ action: "session_answer", value: { ask_id: "que_3", reply: ["one", "two"] } }]);
  });

  test.each([true, false])("an optionless question (custom=%s) always renders the text field labeled Your answer", async (custom) => {
    const question = { key: "q", text: "Which table name?", options: [], multiple: false, custom };
    await open(history([event({ kind: "ask", id: "que_optless", ask_kind: "question", text: question.text, options: [], questions: [question] })], { status: "waiting" }));
    const field = screen.getByRole<HTMLTextAreaElement>("textbox", { name: "Your answer" });
    expect(field.placeholder).toBe("Your answer");
    await fireEvent.input(field, { target: { value: "audit_log" } });
    await fireEvent.click(screen.getByRole("button", { name: "Answer" }));
    await settle();
    expect(service.actions).toMatchObject([{ action: "session_answer", value: { ask_id: "que_optless", reply: [], text: "audit_log" } }]);
  });

  test("Enter sends, Shift+Enter does not", async () => {
    await open(history([], { status: "running" }));
    const field = screen.getByRole("textbox", { name: "Message to the session" });
    await fireEvent.input(field, { target: { value: "hello" } });
    await fireEvent.keyDown(field, { key: "Enter", shiftKey: true });
    expect(service.actions).toEqual([]);
    await fireEvent.keyDown(field, { key: "Enter" });
    await settle();
    expect(service.actions).toMatchObject([{ action: "session_send", value: { text: "hello" } }]);
    expect((field as HTMLTextAreaElement).value).toBe("");
    await fireEvent.click(screen.getByRole("button", { name: "Stop the turn" }));
    await settle();
    expect(service.actions).toMatchObject([{}, { action: "session_interrupt" }]);
  });

  test("a sent message appears in the feed while session_send is pending, scrolls to the end, transitions cleanly, and disappears on failure", async () => {
    await open(history([], { status: "idle" }));
    const field = screen.getByRole<HTMLTextAreaElement>("textbox", { name: "Message to the session" });
    const log = screen.getByRole("log");
    // Scroll away from the end so `atEnd` becomes false.
    Object.defineProperty(log, "scrollHeight", { value: 5000, configurable: true });
    await fireEvent.scroll(log);

    let resolveSend = (_: object | Response) => undefined as void;
    service.action = () => new Promise((resolve) => (resolveSend = resolve));

    await fireEvent.input(field, { target: { value: "optimistic hello" } });
    await fireEvent.keyDown(field, { key: "Enter" });
    await tick();
    expect(field.value).toBe("");
    expect(within(log).getAllByText("optimistic hello")).toHaveLength(1);

    // Sending reset `atEnd` to true, so a subsequent completed turn stays folded rather than auto-opening.
    for (const one of [event({ kind: "turn_start" }), call("opt"), event({ kind: "turn_end", reason: "stop" })]) await come(one);
    expect(expanded(/^Worked for/)).toBe("false");
    expect(screen.queryByRole("button", { name: /call opt/ })).toBeNull();

    resolveSend({ ok: true });
    await settle();
    expect(within(log).getAllByText("optimistic hello")).toHaveLength(1);

    service.connections.live.openChats[0]!.session({ status: "idle", arriving: [{ id: "m1", text: "optimistic hello" }] });
    await tick();
    expect(within(log).getAllByText("optimistic hello")).toHaveLength(1);

    // A message confirmed via `status.queued` also transitions without duplicates.
    service.action = () => new Promise((resolve) => (resolveSend = resolve));
    await fireEvent.input(field, { target: { value: "queued hello" } });
    await fireEvent.keyDown(field, { key: "Enter" });
    await tick();
    expect(within(log).getAllByText("queued hello")).toHaveLength(1);

    resolveSend({ ok: true });
    await settle();
    service.connections.live.openChats[0]!.session({ status: "running", queued: [{ id: "q1", text: "queued hello" }] });
    await tick();
    expect(within(log).getAllByText("queued hello")).toHaveLength(1);

    // On failure, the optimistic bubble is removed and the text returns to the input field.
    service.action = () => new Promise((resolve) => (resolveSend = resolve));
    await fireEvent.input(field, { target: { value: "will fail" } });
    await fireEvent.keyDown(field, { key: "Enter" });
    await tick();
    expect(within(log).getAllByText("will fail")).toHaveLength(1);

    resolveSend(new Response(JSON.stringify({ error: "boom" }), { status: 500 }));
    await settle();
    expect(within(log).queryByText("will fail")).toBeNull();
    expect(field.value).toBe("will fail");
  });

  test("the chat of a plugin agent shows the model as a text, and its stopped turn can still be edited", async () => {
    const turn = [event({ kind: "turn_start" }), event({ kind: "user", text: "look", source: "panel" }), event({ kind: "turn_end", reason: "interrupted" })];
    await open(history(turn, { status: "idle", model: "opus", effort: "high", edit: { turn: 1, rewind: true } }));
    chat.fixedModel = true;
    await tick();
    expect(screen.getByText("opus · high")).toBeTruthy();
    expect(screen.queryByRole("button", { name: /opus/ })).toBeNull();
    expect(screen.getByRole("button", { name: "Edit" })).toBeTruthy();
  });

  test("the feed signs a plugin agent with its name and avatar, and its task with the queue", async () => {
    await open(history([event({ kind: "turn_start" }), event({ kind: "user", text: "the task", source: "queue" }), event({ kind: "text", text: "hello" })]), "agent");
    const log = screen.getByRole("log");
    expect(screen.getByText("the task").closest(".row")!.textContent).toContain("The Takt queue");
    expect(log.textContent).not.toContain("Coordinator");
    expect(within(log).getByText("Plugin agent")).toBeTruthy();
    expect(log.querySelector(".avatar")!.classList).toContain("agent");
  });

  describe("a message whose answer was stopped", () => {
    const said = (words: string) => event({ kind: "user", text: words, source: "panel" });
    const stopped = () => [event({ kind: "turn_start" }), said("look"), said("and there"), event({ kind: "text", text: "half" }), event({ kind: "turn_end", reason: "interrupted" })];
    const later = (one: ReturnType<typeof event>) => ({ ...one, turn: 2 });
    const editor = () => screen.queryByRole<HTMLTextAreaElement>("textbox", { name: "Text of the message" });
    const button = () => screen.queryByRole("button", { name: "Edit" });
    async function openStopped(rewind = true) {
      await open(history(stopped(), { status: "idle", edit: { turn: 1, rewind } }));
      expect(screen.getAllByRole("button", { name: "Edit" })).toHaveLength(1);
      expect(button()!.closest(".row")!.textContent).toContain("and there"); // the last own message of the turn
      await fireEvent.click(button()!);
    }

    test("the button is there only while the turn is the last one", async () => {
      await open(history(stopped(), { status: "running" }));
      expect(button()).toBeNull();
      service.connections.live.openChats[0]!.session({ status: "idle", edit: { turn: 1, rewind: true } });
      await tick();
      expect(button()).not.toBeNull();
      service.connections.live.openChats[0]!.session({ status: "running", edit: null });
      await tick();
      expect(button()).toBeNull();
    });

    test("Shift+Enter does not send, Escape changes nothing, Enter sends the new text", async () => {
      await openStopped();
      expect(editor()!.value).toBe("look\n\nand there");
      expect(document.activeElement).toBe(editor());
      await fireEvent.input(editor()!, { target: { value: "look here" } });
      await fireEvent.keyDown(editor()!, { key: "Enter", shiftKey: true });
      await fireEvent.keyDown(editor()!, { key: "Escape" });
      expect(editor()).toBeNull();
      expect(service.actions).toEqual([]);
      expect(screen.getByText("and there")).toBeTruthy();

      await fireEvent.click(button()!);
      await fireEvent.input(editor()!, { target: { value: "look here" } });
      await fireEvent.keyDown(editor()!, { key: "Enter" });
      await settle();
      expect(service.actions).toMatchObject([{ action: "session_edit", value: { sid: "s1", turn: 1, text: "look here" } }]);
      expect(editor()).toBeNull();
    });

    test("a refusal leaves the editor open with its text", async () => {
      await openStopped();
      service.action = () => new Response(JSON.stringify({ error: "the agent is at work" }), { status: 409 });
      await fireEvent.input(editor()!, { target: { value: "look here" } });
      await fireEvent.click(within(screen.getByRole("group", { name: "Editing the message" })).getByRole("button", { name: "Send" }));
      await settle();
      expect(editor()!.value).toBe("look here");
      expect(toasts.text).toContain("the agent is at work");
    });

    test("a rewind folds the old turn, and the new message is marked", async () => {
      await openStopped();
      await come(later(event({ kind: "turn_start", replaces: 1, rewound: true })));
      await come(later(said("look here")));
      expect(editor()).toBeNull();
      expect(screen.queryByText("half")).toBeNull();
      expect(screen.getByText("look here").closest(".row")!.textContent).toContain("Edited");
      await fireEvent.click(screen.getByRole("button", { name: "Earlier version of the message" }));
      expect(screen.getByText("half")).toBeTruthy();
      expect(screen.getByText("and there")).toBeTruthy();
    });

    test("a correction says so before and after, and the old turn stays in view", async () => {
      await openStopped(false);
      expect(editor()!.value).toBe("and there");
      expect(screen.getByText(/^The agent remembers the earlier version/)).toBeTruthy();
      await come(later(event({ kind: "turn_start", replaces: 1, rewound: false })));
      await come(later(said("look here")));
      expect(screen.getByText("half")).toBeTruthy();
      expect(screen.queryByRole("button", { name: "Earlier version of the message" })).toBeNull();
      expect(screen.getByText("look here").closest(".row")!.textContent).toContain("Corrects the earlier message");
    });
  });

  describe("bold text in the field", () => {
    let field: HTMLTextAreaElement;
    beforeEach(async () => {
      await open(history([], { status: "running" }));
      field = screen.getByRole<HTMLTextAreaElement>("textbox", { name: "Message to the session" });
      field.focus();
    });
    /** The textarea, after a look at the text under it: both must be the same. */
    const view = () => {
      const under = [...field.parentElement!.querySelectorAll(".under > div")].map((line) => line.textContent).join("\n");
      expect(under).toBe(field.value);
      return field.value;
    };
    const mark = async (start: number, end = start) => {
      field.setSelectionRange(start, end);
      await fireEvent(document, new Event("selectionchange"));
    };
    /** Puts the words over the selection, as the browser does. */
    const insert = async (words: string, inputType = "insertText") => {
      field.setRangeText(words, field.selectionStart, field.selectionEnd, "end");
      await fireEvent(field, new InputEvent("input", { inputType, bubbles: true }));
    };
    const write = async (words: string) => {
      for (const letter of words) await insert(letter);
    };
    const press = (key: string, more: KeyboardEventInit = {}) => fireEvent.keyDown(field, { key, ctrlKey: true, ...more });
    const clip = async (kind: "copy" | "cut") => {
      const setData = vi.fn();
      expect(await fireEvent[kind](field, { clipboardData: { setData } })).toBe(false);
      return setData.mock.calls;
    };

    test("its asterisks leave the field when it is closed, and go with the message", async () => {
      await write("a **b*");
      expect(view()).toBe("a **b*");
      await write("*");
      expect(view()).toBe("a b");
      expect(field.selectionStart).toBe(3);
      await write(" c");
      expect(view()).toBe("a b c");
      expect(chat.text).toBe("a **b** c");
      await fireEvent.keyDown(field, { key: "Enter" });
      await settle();
      expect(service.actions).toMatchObject([{ action: "session_send", value: { text: "a **b** c" } }]);
      expect(view()).toBe("");
    });

    test("they come back with the caret inside, and go when it or the focus leaves", async () => {
      await write("a **word** c");
      await mark(4);
      expect(view()).toBe("a **word** c");
      expect(field.selectionStart).toBe(6);
      await mark(11);
      expect(view()).toBe("a word c");
      expect(field.selectionStart).toBe(7);
      await mark(4);
      field.blur();
      await tick();
      expect(view()).toBe("a word c");
      expect(chat.text).toBe("a **word** c");
    });

    test("copy and cut give the text with its asterisks", async () => {
      await write("a **word** c");
      await mark(2, 6);
      expect(await clip("copy")).toEqual([["text/plain", "**word**"]]);
      expect(await clip("cut")).toEqual([["text/plain", "**word**"]]);
      expect(view()).toBe("a  c");
      await press("z");
      expect(view()).toBe("a word c");
      expect([field.selectionStart, field.selectionEnd]).toEqual([2, 6]);
    });

    test("undo and redo go across the changes of the view, also in another keyboard layout", async () => {
      await write("a **b**");
      await insert(" pasted", "insertFromPaste");
      expect(await press("я", { code: "KeyZ" })).toBe(false);
      expect(view()).toBe("a b");
      await press("z");
      expect(view()).toBe("");
      await press("Z", { shiftKey: true });
      expect(view()).toBe("a b");
      await press("н", { code: "KeyY" });
      expect(chat.text).toBe("a **b** pasted");
      const menu = new InputEvent("beforeinput", { inputType: "historyUndo", bubbles: true, cancelable: true });
      await fireEvent(field, menu);
      expect(menu.defaultPrevented).toBe(true);
      expect(chat.text).toBe("a **b**");
    });

    test("a text from outside takes the place of the old one and of its history", async () => {
      await write("a **b**");
      chat.text = "**c** d";
      await tick();
      expect(view()).toBe("c d");
      await press("z");
      expect(chat.text).toBe("**c** d");
    });

    test("nothing moves under the button of the mouse", async () => {
      await write("a **word** c");
      await fireEvent.pointerDown(field, { button: 0 });
      await mark(4);
      expect(view()).toBe("a word c");
      await fireEvent.pointerUp(document);
      expect(view()).toBe("a **word** c");
      expect(field.selectionStart).toBe(6);
    });

    test("nothing moves during a composition, and the composition is one step of undo", async () => {
      await write("a **b*");
      await mark(0);
      await mark(6);
      const clock = vi.spyOn(Date, "now");
      await fireEvent.compositionStart(field);
      for (const [i, words] of ["*", " ", "c"].entries()) {
        clock.mockReturnValue(5000 * i); // slower than letters in a row
        await insert(words, "insertCompositionText");
      }
      clock.mockRestore();
      expect(view()).toBe("a **b** c");
      await fireEvent.compositionEnd(field);
      expect(view()).toBe("a b c");
      expect(chat.text).toBe("a **b** c");
      await press("z");
      expect(chat.text).toBe("a **b*");
    });

    test("a word that is dragged to another place takes its asterisks along, in one step of undo", async () => {
      await write("a **word** c");
      await mark(2, 6);
      const setData = vi.fn();
      await fireEvent.dragStart(field, { dataTransfer: { setData } });
      expect(setData.mock.calls).toEqual([["text/plain", "**word**"]]);
      await insert("", "deleteByDrag");
      field.setSelectionRange(4, 4);
      field.setRangeText("**word**", 4, 4, "select");
      await fireEvent(field, new InputEvent("input", { inputType: "insertFromDrop", bubbles: true }));
      await fireEvent.dragEnd(field);
      expect(chat.text).toBe("a  c**word**");
      expect(view()).toBe("a  cword");
      expect([field.selectionStart, field.selectionEnd]).toEqual([4, 8]);
      await press("z");
      expect(chat.text).toBe("a **word** c");
    });

    test("letters that are dragged out from between their asterisks leave none behind", async () => {
      await write("a **word** c");
      await mark(4);
      await mark(4, 8);
      expect(view()).toBe("a **word** c");
      await fireEvent.dragStart(field, { dataTransfer: { setData: vi.fn() } });
      await insert("", "deleteByDrag");
      field.setRangeText("word", 8, 8, "select");
      await fireEvent(field, new InputEvent("input", { inputType: "insertFromDrop", bubbles: true }));
      await fireEvent.dragEnd(field);
      expect(chat.text).toBe("a  cword");
      expect(view()).toBe("a  cword");
      expect([field.selectionStart, field.selectionEnd]).toEqual([4, 8]);
      await press("z");
      expect(chat.text).toBe("a **word** c");
    });
  });

  describe("a paste into the field", () => {
    const picture = () => new File(["abc"], "image.png", { type: "image/png" });
    const paste = (files: File[], text = "") =>
      fireEvent.paste(screen.getByRole("textbox", { name: "Message to the session" }), { clipboardData: { files, getData: () => text } });

    test("a picture shows above the field and goes with the message", async () => {
      await open(history([], { status: "running" }));
      expect(await paste([picture()])).toBe(false); // the browser does not paste it as well
      await paste([picture()]);
      await settle(100); // the file reader of jsdom has timers
      expect(screen.getAllByRole("img", { name: "image.png" }).map((img) => img.getAttribute("src"))).toEqual(Array(2).fill("data:image/png;base64,YWJj"));
      await fireEvent.click(screen.getAllByRole("button", { name: "Remove the file" })[0]!);
      expect(screen.getAllByRole("img", { name: "image.png" })).toHaveLength(1);
      await fireEvent.click(screen.getByRole("button", { name: "Send" }));
      await settle(100);
      expect(service.actions).toMatchObject([{ action: "session_send", value: { text: "", files: [{ name: "image.png", data: "YWJj" }] } }]);
      expect(screen.queryByRole("img", { name: "image.png" })).toBeNull();
    });

    test("clicking a pasted picture opens it in the preview", async () => {
      const onimage = vi.fn();
      await open(history([], { status: "running" }), "worker", onimage);
      await paste([picture()]);
      await settle(100);
      await fireEvent.click(screen.getByRole("button", { name: "Open image: image.png" }));
      expect(onimage).toHaveBeenCalledWith("data:image/png;base64,YWJj", "image.png");
    });

    test("text stays a paste of text, also with its picture beside it", async () => {
      await open(history([], { status: "running" }));
      expect(await paste([], "hello")).toBe(true);
      expect(await paste([picture()], "hello")).toBe(true);
      expect(chat.files).toEqual([]);
    });

    test("long text attaches as pasted.txt with an undo toast that inserts it at the caret", async () => {
      await open(history([], { status: "running" }));
      const field = screen.getByRole<HTMLTextAreaElement>("textbox", { name: "Message to the session" });
      field.focus();
      await tick();
      field.setRangeText("ab", 0, 0, "end");
      await fireEvent(field, new InputEvent("input", { inputType: "insertText", bubbles: true }));
      field.setSelectionRange(1, 1);
      await fireEvent(document, new Event("selectionchange"));

      const longText = "x".repeat(1500);
      expect(await paste([], longText)).toBe(false);
      expect(chat.files.map((file) => file.name)).toEqual(["pasted.txt"]);
      expect(toasts.text).toContain("pasted.txt");
      expect(toasts.undo?.label).toBe("Paste as text");

      toasts.undo!.run();
      await tick();
      expect(chat.files).toEqual([]);
      expect(chat.text).toBe(`a${longText}b`);
    });

    test("late toast undo does nothing after the file is removed or the session switches", async () => {
      await open(history([], { status: "running" }));
      const longText = Array(20).fill("line").join("\n");
      expect(await paste([], longText)).toBe(false);
      const undoRemoved = toasts.undo!;
      chat.files = [];
      undoRemoved.run();
      await tick();
      expect(chat.text).toBe("");

      expect(await paste([], longText)).toBe(false);
      const undoSwitched = toasts.undo!;
      chat.bind("s2");
      undoSwitched.run();
      await tick();
      expect(chat.text).toBe("");
    });

    test("image alongside long text attaches the text as pasted.txt, not the image", async () => {
      await open(history([], { status: "running" }));
      const longText = "z".repeat(1500);
      expect(await paste([picture()], longText)).toBe(false);
      expect(chat.files.map((file) => file.name)).toEqual(["pasted.txt"]);
    });

    test("Ctrl+Shift+V bypasses long-text auto-attachment", async () => {
      await open(history([], { status: "running" }));
      const field = screen.getByRole<HTMLTextAreaElement>("textbox", { name: "Message to the session" });
      await fireEvent.keyDown(field, { key: "V", code: "KeyV", ctrlKey: true, shiftKey: true });
      expect(await paste([], "y".repeat(1500))).toBe(true);
      expect(chat.files).toEqual([]);
    });
  });

  describe("context menu and formatting in the field", () => {
    beforeEach(() => toasts.hide());
    const field = () => screen.getByRole<HTMLTextAreaElement>("textbox", { name: "Message to the session" });
    const openMenu = async (target: Element = field(), init: MouseEventInit = { clientX: 40, clientY: 60 }) => {
      await fireEvent.contextMenu(target, init);
      await tick();
    };
    const stubClipboard = (clipboard: Partial<Clipboard> | undefined) => {
      Object.defineProperty(navigator, "clipboard", { configurable: true, value: clipboard });
    };
    const setText = async (target: HTMLTextAreaElement, text: string, start = text.length, end = start) => {
      target.focus();
      await tick();
      target.setRangeText(text, 0, target.value.length, "end");
      await fireEvent(target, new InputEvent("input", { inputType: "insertText", bubbles: true }));
      target.setSelectionRange(start, end);
      await fireEvent(document, new Event("selectionchange"));
    };

    test("toolbar Paste auto-attaches long text while Paste as text inserts it inline", async () => {
      const longText = "a".repeat(1500);
      stubClipboard({ readText: vi.fn().mockResolvedValue(longText), writeText: vi.fn().mockResolvedValue(undefined) });
      await open(history([], { status: "running" }));

      await openMenu();
      await fireEvent.click(screen.getByRole("button", { name: "Paste" }));
      await settle();
      expect(chat.files.map((file) => file.name)).toEqual(["pasted.txt"]);
      expect(chat.text).toBe("");

      await openMenu();
      await fireEvent.click(screen.getByRole("menuitem", { name: /Paste as text/ }));
      await settle();
      expect(chat.text).toBe(longText);
    });

    test("Paste as file attaches short text, notifies on empty clipboard, and reports readText errors", async () => {
      const readText = vi.fn<() => Promise<string>>();
      stubClipboard({ readText, writeText: vi.fn().mockResolvedValue(undefined) });
      await open(history([], { status: "running" }));

      readText.mockResolvedValueOnce("short snippet");
      await openMenu();
      await fireEvent.click(screen.getByRole("menuitem", { name: /Paste as file/ }));
      await settle();
      expect(chat.files.map((file) => file.name)).toEqual(["pasted.txt"]);
      expect(toasts.undo).toBeNull();

      readText.mockResolvedValueOnce("");
      await openMenu();
      await fireEvent.click(screen.getByRole("menuitem", { name: /Paste as file/ }));
      await settle();
      expect(toasts.text).toContain("no text");

      readText.mockRejectedValueOnce(Object.assign(new Error("denied"), { name: "NotAllowedError" }));
      await openMenu();
      await fireEvent.click(screen.getByRole("menuitem", { name: /Paste as file/ }));
      await settle();
      expect(toasts.error).toBe(true);
      expect(toasts.text).toContain("clipboard");
    });

    test("Cut and Copy preserve bold asterisks, guard against writeText rejection, and disable when unavailable", async () => {
      const writeText = vi.fn<(text: string) => Promise<void>>().mockResolvedValue(undefined);
      stubClipboard({ readText: vi.fn().mockResolvedValue(""), writeText });
      await open(history([], { status: "running" }));
      await setText(field(), "a **word** b", 2, 6);

      await openMenu();
      await fireEvent.click(screen.getByRole("button", { name: "Copy" }));
      await settle();
      expect(writeText).toHaveBeenCalledWith("**word**");
      expect(chat.text).toBe("a **word** b");

      writeText.mockRejectedValueOnce(new Error("blocked"));
      await openMenu();
      await fireEvent.click(screen.getByRole("button", { name: "Cut" }));
      await settle();
      expect(toasts.error).toBe(true);
      expect(toasts.text).toBe("Could not copy");
      expect(chat.text).toBe("a **word** b");

      writeText.mockResolvedValueOnce(undefined);
      await openMenu();
      await fireEvent.click(screen.getByRole("button", { name: "Cut" }));
      await settle();
      expect(chat.text).toBe("a  b");

      stubClipboard(undefined);
      await setText(field(), "hello", 0, 5);
      await openMenu();
      expect((screen.getByRole("button", { name: "Cut" }) as HTMLButtonElement).disabled).toBe(true);
      expect((screen.getByRole("button", { name: "Copy" }) as HTMLButtonElement).disabled).toBe(true);
      expect((screen.getByRole("button", { name: "Paste" }) as HTMLButtonElement).disabled).toBe(true);
    });

    test("keyboard contextmenu uses menuPoint, and Undo, Redo, Select all work from the menu", async () => {
      stubClipboard({ readText: vi.fn().mockResolvedValue(""), writeText: vi.fn().mockResolvedValue(undefined) });
      await open(history([], { status: "running" }));
      const area = field();
      vi.spyOn(area, "getBoundingClientRect").mockReturnValue({ left: 25, bottom: 80, top: 40, right: 200, width: 175, height: 40, x: 25, y: 40, toJSON: () => ({}) });
      await setText(area, "hello");

      await openMenu(area, { clientX: 0, clientY: 0 });
      const flyout = screen.getByRole("toolbar", { name: "Clipboard and formatting" }).parentElement!;
      expect(flyout.style.left).toBe("25px");
      expect(flyout.style.top).toBe("80px");

      await fireEvent.click(screen.getByRole("menuitem", { name: /Select all/ }));
      await tick();
      expect([area.selectionStart, area.selectionEnd]).toEqual([0, 5]);

      await openMenu();
      await fireEvent.click(screen.getByRole("menuitem", { name: /Undo/ }));
      await tick();
      expect(chat.text).toBe("");

      await openMenu();
      await fireEvent.click(screen.getByRole("menuitem", { name: /Redo/ }));
      await tick();
      expect(chat.text).toBe("hello");
    });

    test("dismissing the menu by clicking inside the field preserves the clicked caret position", async () => {
      await open(history([], { status: "running" }));
      const area = field();
      await setText(area, "a **word** b", 4, 4);
      expect(area.value).toBe("a **word** b");
      expect(area.selectionStart).toBe(6);

      await openMenu(area);
      expect(screen.getByRole("toolbar", { name: "Clipboard and formatting" })).toBeTruthy();

      await fireEvent.pointerDown(area, { button: 0 });
      await settle(10);
      expect(area.value).toBe("a **word** b");
      area.focus();
      area.setSelectionRange(12, 12);
      await fireEvent(document, new Event("selectionchange"));
      await fireEvent.pointerUp(document);
      await tick();

      expect(screen.queryByRole("toolbar", { name: "Clipboard and formatting" })).toBeNull();
      expect(area.value).toBe("a word b");
      expect(area.selectionStart).toBe(8);
    });

    test("formatting buttons show aria-pressed and shortcuts work across layouts", async () => {
      stubClipboard({ readText: vi.fn().mockResolvedValue(""), writeText: vi.fn().mockResolvedValue(undefined) });
      await open(history([], { status: "running" }));
      const area = field();
      await setText(area, "word", 0, 4);

      await fireEvent.keyDown(area, { key: "и", code: "KeyB", ctrlKey: true });
      await tick();
      expect(chat.text).toBe("**word**");

      await openMenu();
      const bold = screen.getByRole("button", { name: "Bold" });
      expect(bold.getAttribute("aria-pressed")).toBe("true");
      await fireEvent.click(bold);
      await tick();
      expect(chat.text).toBe("word");

      await fireEvent.keyDown(area, { key: "e", code: "KeyE", ctrlKey: true });
      await tick();
      expect(chat.text).toBe("`word`");
      await fireEvent.keyDown(area, { key: "e", code: "KeyE", ctrlKey: true });
      await tick();
      expect(chat.text).toBe("word");

      await fireEvent.keyDown(area, { key: "E", code: "KeyE", ctrlKey: true, shiftKey: true });
      await tick();
      expect(chat.text).toBe("```\nword\n```");
      await fireEvent.keyDown(area, { key: "E", code: "KeyE", ctrlKey: true, shiftKey: true });
      await tick();
      expect(chat.text).toBe("word");

      await fireEvent.keyDown(area, { key: ">", code: "Period", ctrlKey: true, shiftKey: true });
      await tick();
      expect(chat.text).toBe("> word");
    });

    test("OwnMessage and AskCard omit attachment items in the context menu", async () => {
      stubClipboard({ readText: vi.fn().mockResolvedValue("hi"), writeText: vi.fn().mockResolvedValue(undefined) });
      const turn = [event({ kind: "turn_start" }), event({ kind: "user", text: "mine", source: "panel" }), event({ kind: "turn_end", reason: "interrupted" })];
      await open(history(turn, { status: "idle", edit: { turn: 1, rewind: true } }));

      await fireEvent.click(screen.getByRole("button", { name: "Edit" }));
      const editField = screen.getByRole("textbox", { name: "Text of the message" });
      await openMenu(editField);
      expect(screen.getByRole("toolbar", { name: "Clipboard and formatting" })).toBeTruthy();
      expect(screen.queryByRole("menuitem", { name: /Paste as file/ })).toBeNull();
      expect(screen.queryByRole("menuitem", { name: /Paste as text/ })).toBeNull();

      cleanup();
      const part = { key: "mode", text: "Pick one?", options: ["A", "B"], multiple: false, custom: true };
      await open(history([event({ kind: "ask", id: "q1", ask_kind: "question", text: "Pick one?", questions: [part] })], { status: "waiting" }));
      const askField = screen.getByRole("textbox", { name: "Your own answer" });
      await openMenu(askField);
      expect(screen.getByRole("toolbar", { name: "Clipboard and formatting" })).toBeTruthy();
      expect(screen.queryByRole("menuitem", { name: /Paste as file/ })).toBeNull();
      expect(screen.queryByRole("menuitem", { name: /Paste as text/ })).toBeNull();
    });

    test("disabled fields and coarse-pointer / phone mode do not open FieldMenu", async () => {
      service = new Service();
      chat = new Chat(service.panel, "shop-api", "search-suggest");
      render(ChatView, { chat, role: "worker" });
      await settle();
      expect(field().disabled).toBe(true);
      await openMenu();
      expect(screen.queryByRole("toolbar", { name: "Clipboard and formatting" })).toBeNull();

      cleanup();
      const origMatchMedia = window.matchMedia;
      vi.stubGlobal("matchMedia", (query: string) => ({
        matches: query === "(pointer: coarse)",
        media: query,
        addEventListener: () => undefined,
        removeEventListener: () => undefined,
      }));
      await open(history([], { status: "running" }));
      await openMenu();
      expect(screen.queryByRole("toolbar", { name: "Clipboard and formatting" })).toBeNull();
      vi.stubGlobal("matchMedia", origMatchMedia);

      document.documentElement.dataset.phone = "";
      await openMenu();
      expect(screen.queryByRole("toolbar", { name: "Clipboard and formatting" })).toBeNull();
      delete document.documentElement.dataset.phone;
    });
  });

  test("a message that waits is taken back into the input field", async () => {
    await open(history([], { status: "running", queued: [{ id: "m1", text: "first" }, { id: "m2", text: "second" }] }));
    const field = screen.getByRole<HTMLTextAreaElement>("textbox", { name: "Message to the session" });
    const feed = within(screen.getByRole("log"));
    expect(feed.getByText("second")).toBeTruthy(); // a message of the feed, like the sent ones
    await fireEvent.input(field, { target: { value: "draft" } });
    await fireEvent.click(feed.getAllByRole("button", { name: "Take the message back" })[0]!);
    await settle();
    expect(service.actions).toMatchObject([{ action: "session_unsend", value: { id: "m1" } }]);
    expect(field.value).toBe("first\ndraft");
    expect(screen.queryByText("first")).toBeNull();
    expect(screen.getByText("second")).toBeTruthy();
  });

  describe("messages that wait", () => {
    const own = { id: "m1", text: "check the empty query", source: "panel" };
    const amendment = { id: "m2", text: "show ten rows", source: "queue" };
    const question = event({ kind: "ask", id: "q1", ask_kind: "question", text: "Which index?", options: ["new", "old"] });
    const feed = () => within(screen.getByRole("log"));
    const crosses = () => feed().queryAllByRole("button", { name: "Take the message back" }).length;
    const sendNow = () => feed().queryAllByRole("button", { name: "Send now" });

    test("an amendment during a question has its sender and no cross, and the question can still be answered", async () => {
      await open(history([question], { status: "waiting", queued: [amendment] }));
      expect(feed().getByText("show ten rows")).toBeTruthy();
      expect(feed().getByText("Goes with the answer")).toBeTruthy();
      expect(crosses()).toBe(0);
      expect(feed().getAllByRole("radio")).not.toHaveLength(0);
      await fireEvent.click(sendNow()[0]!);
      await settle();
      expect(service.actions).toMatchObject([{ action: "session_continue", value: { sid: "s1", now: true } }]);
    });

    test("only the last one sends them all, and each own one has its cross", async () => {
      await open(history([], { status: "running", queued: [own, { ...own, id: "m3", text: "and the docs" }, amendment] }));
      expect(crosses()).toBe(2);
      expect(sendNow()).toHaveLength(1);
      expect(feed().getByText("show ten rows").compareDocumentPosition(sendNow()[0]!) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
    });

    test.each([
      ["a compaction", { status: "running", compacting: true, live: true }, 0],
      ["a compaction that ended with its holder", { status: "running", compacting: true, live: false }, 1],
      ["a session without a turn", { status: "idle" }, 0],
    ])("during %s the message can be taken back, and only a turn can be stopped for it", async (_, status, buttons) => {
      await open(history([], { ...status, queued: [own] }));
      expect(crosses()).toBe(1);
      expect(sendNow()).toHaveLength(buttons);
    });

    test("a read-only chat shows them without buttons", async () => {
      await open(history([question], { status: "waiting", queued: [own, amendment] }));
      chat.readOnly = true;
      await tick();
      expect(feed().getByText("show ten rows")).toBeTruthy();
      expect(crosses() + sendNow().length).toBe(0);
    });

    test("one that the log has already is not shown twice", async () => {
      await open(history([], { status: "running", queued: [amendment] }));
      await come(event({ kind: "user", text: "show ten rows", source: "queue", messages: ["m2"], seq: 1000 }));
      expect(feed().getAllByText("show ten rows")).toHaveLength(1);
      expect(sendNow()).toHaveLength(0);
    });
  });

  describe("messages held back by the usage limit", () => {
    const queued = [{ id: "m1", text: "first" }, { id: "m2", text: "second" }];
    const held = (at: string | null) => open(history([], { status: "failed", queued, limit: { at } }));

    test("the last one tells when they go, and the user can send them at once", async () => {
      vi.useFakeTimers({ toFake: ["Date"], now: new Date(2026, 4, 10, 15, 0) });
      await held(new Date(2026, 4, 10, 17, 2).toISOString());
      const feed = within(screen.getByRole("log"));
      const line = feed.getByText(/^Usage limit\. Will be sent at 0?5:02 PM$|^Usage limit\. Will be sent at 17:02$/);
      expect(feed.getByText("second").compareDocumentPosition(line) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
      expect(feed.getAllByRole("button", { name: "Take the message back" })).toHaveLength(2);
      await fireEvent.click(feed.getByRole("button", { name: "Send now" }));
      await settle();
      expect(service.actions).toMatchObject([{ action: "session_continue", value: { now: true } }]);
    });

    test("a limit that ends on another day names the day", async () => {
      vi.useFakeTimers({ toFake: ["Date"], now: new Date(2026, 4, 10, 15, 0) });
      await held(new Date(2026, 4, 13, 9, 30).toISOString());
      expect(screen.getByText(/Will be sent .*13.* at 0?9:30/)).toBeTruthy();
    });

    test("when Takt has stopped trying, the limit is still in force and the button stays", async () => {
      await held(null);
      expect(screen.getByText("The limit is still in force")).toBeTruthy();
      expect(screen.getByRole("button", { name: "Send now" })).toBeTruthy();
    });

    test("a read-only chat shows the time without the button", async () => {
      await held(new Date(Date.now() + 36e5).toISOString());
      chat.readOnly = true;
      await tick();
      expect(screen.getByText(/^Usage limit\. Will be sent/)).toBeTruthy();
      expect(screen.queryByRole("button", { name: "Send now" })).toBeNull();
    });
  });

  test("while the agent starts, its messages stand above the line of its work; in the log they show once", async () => {
    const arriving = [{ id: "p1", text: "look at the tests", source: "panel" }, { id: "p2", text: "the plan is approved", source: "queue" }];
    await open(history([], { status: "running", arriving }));
    const feed = within(screen.getByRole("log"));
    const above = (text: string) => feed.getByText(text).compareDocumentPosition(feed.getByText("Thinking…")) & Node.DOCUMENT_POSITION_FOLLOWING;
    expect(above("look at the tests")).toBeTruthy();
    expect(above("the plan is approved")).toBeTruthy();
    expect(feed.queryByRole("button", { name: /Take|Send now/ })).toBeNull();
    service.connections.live.openChats[0]!.events(event({ kind: "turn_start" }), event({ kind: "user", text: "look at the tests", source: "panel", messages: ["p1"] }));
    await tick();
    expect(above("look at the tests")).toBeTruthy();
    expect(feed.getByText("the plan is approved")).toBeTruthy();
  });

  test("the feed names the agent without its model, which stays under the message field", async () => {
    await open(history([event({ kind: "turn_start", model: "opus", effort: "high" }), event({ kind: "text", text: "hello" })], { model: "opus", effort: "high" }));
    expect(screen.getByRole("log").textContent).toContain("hello");
    expect(screen.getByRole("log").textContent).not.toContain("opus");
    expect(screen.getByRole("button", { name: "opus · high" })).toBeTruthy();
  });

  test("the text of a model and of a tool never becomes markup", async () => {
    const evil = "<img src=x onerror=alert(1)><b>b</b>";
    await open(history([
      event({ kind: "user", text: evil }), event({ kind: "user", text: `| a |\n|---|\n| ${evil} |`, source: "queue" }), event({ kind: "text", text: `**${evil}**\n\n\`\`\`\n${evil}\n\`\`\`` }),
      event({ kind: "tool", id: "t", name: evil, status: "done", output: evil }),
      event({ kind: "turn_end", reason: "error", error: evil }),
    ]));
    await fireEvent.click(document.querySelector("button[aria-expanded]")!);
    const log = screen.getByRole("log");
    expect(log.querySelector("img, b b, script")).toBeNull();
    expect(log.textContent!.split(evil).length - 1).toBeGreaterThanOrEqual(7);
  });

  test("estimated parts of the context are named as an estimate", async () => {
    await open();
    const parts = (estimated: boolean) => event({ kind: "context", seq: estimated ? 1001 : 1000, used: 50_000, window: 1_000_000, estimated, categories: [{ key: "opencode:other_tools", tokens: 5000 }] });
    await come(parts(false));
    await fireEvent.click(screen.getByRole("button", { name: /context \d+%/ }));
    const dialog = screen.getByRole("dialog", { name: "Context of the session" });
    expect(within(dialog).getByText("Tools: other")).toBeTruthy();
    expect(within(dialog).queryByText(/are an estimate/)).toBeNull();
    await come(parts(true));
    expect(within(dialog).getByText("The parts are an estimate: opencode tells only the total size.")).toBeTruthy();
  });

  test("the window of the context: a threshold, and the focus goes back", async () => {
    await open();
    const button = screen.getByRole("button", { name: /context \d+%/ });
    await fireEvent.click(button);
    const dialog = screen.getByRole("dialog", { name: "Context of the session" });
    await fireEvent.click(within(dialog).getByRole("radio", { name: "300K" }));
    await settle();
    expect(service.actions).toMatchObject([{ action: "session_window", value: { sid: "s1", tokens: 300_000 } }]);
    expect(within(dialog).getByRole("radio", { name: "300K" }).getAttribute("aria-checked")).toBe("true");
    await fireEvent.keyDown(document.activeElement!, { key: "Escape" });
    expect(screen.queryByRole("dialog")).toBeNull();
    expect(document.activeElement).toBe(button);
  });

  describe("the model of the chat", () => {
    const LISTS = { tool: "claude", name: "Claude Code", models: [{ value: "opus", label: "Opus" }, { value: "sonnet", label: "Sonnet" }], efforts: ["low", "high"] };
    const footer = (name: RegExp) => screen.getByRole("button", { name });
    const dialog = () => screen.getByRole("dialog", { name: "The model of this chat" });
    /** The button of a list, by the name of the list; it says what is picked. */
    const list = (name: string) => within(dialog()).getByRole("button", { name: new RegExp(`^${name}: `) });
    const picked = (name: string) => list(name).getAttribute("aria-label")!.slice(name.length + 2);
    const offered = () => within(dialog()).getAllByRole("option").map((option) => option.textContent!.trim());
    async function pick(name: string, option: string) {
      await fireEvent.click(list(name));
      await fireEvent.click(within(dialog()).getByRole("option", { name: option }));
    }
    const change = () => within(dialog()).getByRole<HTMLButtonElement>("button", { name: "Change" });
    const context = () => event({ kind: "usage", id: "u1", context: 128_000, window: 200_000 });
    const TOOLS = { tool: "claude", tools: [{ id: "claude", name: "Claude Code" }, { id: "opencode", name: "opencode" }] };
    type Answer = (body: { action: string; value: { tool?: string } }) => object | Promise<object>;

    /** An idle chat on `opus · high` with its window open. */
    async function openWindow(status = {}, answer: Answer = ({ action }) => (action === "session_tools" ? TOOLS : LISTS)) {
      await open(history([event({ kind: "turn_start", model: "opus", effort: "high" }), event({ kind: "turn_end", reason: "stop" }), context()], { model: "opus", effort: "high", ...status }));
      service.action = answer as typeof service.action;
      await fireEvent.click(footer(/^opus · high$/));
      await settle();
    }

    test("the button opens the window, the warning comes with a pick, and both values are sent", async () => {
      await openWindow();
      expect(["Harness", "Model", "Effort"].map(picked)).toEqual(["Claude Code", "Opus", "high"]);
      expect(change().disabled).toBe(true);
      expect(within(dialog()).queryByText(/cache of the context/)).toBeNull();

      await pick("Model", "Sonnet");
      expect(within(dialog()).getByText(/cache of the context will be lost/).parentElement!.textContent).toContain("128K tokens");
      await fireEvent.click(change());
      await settle();
      expect(service.actions.at(-1)).toEqual({ action: "session_model", project: "shop-api", value: { sid: "s1", model: "sonnet", effort: "high" } });
      expect(screen.queryByRole("dialog")).toBeNull();
      expect(document.activeElement).toBe(footer(/^sonnet · high$/));
    });

    test("the default of the CLI hides the model of the last turn, and the way back stays", async () => {
      await openWindow();
      await pick("Model", "default");
      await pick("Effort", "default");
      await fireEvent.click(change());
      await settle();
      expect(service.actions.at(-1)).toMatchObject({ value: { model: "", effort: "" } });
      await fireEvent.click(footer(/^default model$/));
      await settle();
      expect(picked("Model")).toBe("default");
    });

    test("a refusal keeps the window with what is picked and says why", async () => {
      await openWindow({}, ({ action }) => (action === "session_models" ? LISTS : new Response(JSON.stringify({ error: "the agent is at work" }), { status: 409 })));
      await pick("Effort", "low");
      await fireEvent.click(change());
      await settle();
      expect(toasts.text).toContain("the agent is at work");
      expect(picked("Effort")).toBe("low");
      expect(change().disabled).toBe(false);
      expect(footer(/^opus · high$/)).toBeTruthy();
    });

    test("a turn that starts takes the button away, not the pick", async () => {
      await openWindow();
      await pick("Model", "Sonnet");
      chat.status = { ...chat.status!, status: "running" };
      await tick();
      expect(change().disabled).toBe(true);
      expect(within(dialog()).getByText(/The agent is working now/)).toBeTruthy();
      chat.status = { ...chat.status, status: "idle" };
      await tick();
      expect(picked("Model")).toBe("Sonnet");
      expect(change().disabled).toBe(false);
    });

    test("waiting for a user answer keeps the change button enabled", async () => {
      await open(history([
        event({ kind: "turn_start", model: "opus", effort: "high" }),
        event({ kind: "ask", id: "q1", ask_kind: "question", text: "Which?", options: ["A", "B"] }),
      ], { status: "waiting", model: "opus", effort: "high", waiting_for: { id: "q1", kind: "question", text: "Which?", options: ["A", "B"] } }));
      service.action = (({ action }) => (action === "session_tools" ? TOOLS : LISTS)) as typeof service.action;
      await fireEvent.click(footer(/^opus · high$/));
      await settle();
      await pick("Model", "Sonnet");
      expect(chat.pending?.id).toBe("q1");
      expect(change().disabled).toBe(false);
      expect(within(dialog()).queryByText(/The agent is working now/)).toBeNull();
    });

    test("a compaction blocks the change only while its holder lives", async () => {
      await openWindow({ status: "failed", compacting: true, live: false });
      await pick("Model", "Sonnet");
      expect(change().disabled).toBe(false);
      chat.status = { ...chat.status!, status: "idle", live: true };
      await tick();
      expect(change().disabled).toBe(true);
      expect(within(dialog()).getByText(/The agent is working now/)).toBeTruthy();
    });

    test("an effort that the CLI no longer takes is dropped by the change", async () => {
      await openWindow({}, () => ({ ...LISTS, efforts: null }));
      expect(change().disabled).toBe(false);
      await fireEvent.click(change());
      await settle();
      expect(service.actions.at(-1)).toMatchObject({ action: "session_model", value: { model: "opus", effort: "" } });
      expect(footer(/^opus$/)).toBeTruthy();
    });

    test("only one window is open, and another session closes it", async () => {
      await openWindow();
      await fireEvent.click(footer(/context \d+%/));
      expect(screen.getAllByRole("dialog").map((one) => one.getAttribute("aria-label"))).toEqual(["Context of the session"]);
      await fireEvent.click(footer(/^opus · high$/));
      await settle();
      expect(screen.getAllByRole("dialog")).toEqual([dialog()]);
      service.histories.s2 = history([]);
      chat.bind("s2");
      await settle();
      expect(screen.queryByRole("dialog")).toBeNull();
    });

    test("lists that do not come can be asked for again", async () => {
      let fails = true;
      await openWindow({}, () => (fails ? { ...LISTS, models: [], error: "opencode is not found" } : LISTS));
      expect(within(dialog()).getByRole("alert").textContent).toContain("opencode is not found");
      fails = false;
      await fireEvent.click(within(dialog()).getByRole("button", { name: "Try again" }));
      await settle();
      expect(picked("Model")).toBe("Opus");
    });

    test("more than eight models have a search field", async () => {
      const models = (count: number) => Array.from({ length: count }, (_, i) => ({ value: `m${i + 1}`, label: `Model ${i + 1}` }));
      let count = 8;
      await openWindow({}, ({ action }) => (action === "session_tools" ? TOOLS : { ...LISTS, models: models(count) }));
      await fireEvent.click(list("Model"));
      expect(within(dialog()).queryByRole("combobox")).toBeNull();
      await fireEvent.keyDown(document.activeElement!, { key: "Escape" });
      expect(document.activeElement).toBe(list("Model")); // Escape closes the list, not the window

      count = 9;
      for (let i = 0; i < 2; i++) await fireEvent.click(footer(/^opus · high$/));
      await settle();
      await fireEvent.click(list("Model"));
      await fireEvent.input(within(dialog()).getByRole("combobox", { name: "Find a model" }), { target: { value: "model 9" } });
      expect(offered()).toEqual(["Model 9"]);
      await fireEvent.keyDown(document.activeElement!, { key: "Enter" });
      expect(picked("Model")).toBe("Model 9");
    });

    describe("another harness", () => {
      const OPENCODE = { tool: "opencode", name: "opencode", models: [{ value: "acme/large", label: "acme/large" }], efforts: ["max"] };
      const lists: Answer = ({ action, value }) => (action === "session_tools" ? TOOLS : value.tool ? OPENCODE : LISTS);
      const refuse = (error: string, status = 409) => new Response(JSON.stringify({ error }), { status });

      test("its own lists come with it, what was picked before goes, and the choice is sent", async () => {
        await openWindow({}, (body) => (body.action === "session_model" ? { sid: "opencode-2", moved: "s1", tool: "opencode", model: "acme/large", effort: "" } : lists(body)));
        await pick("Model", "Sonnet");
        await pick("Harness", "opencode");
        await settle();
        expect(service.actions.at(-1)).toEqual({ action: "session_models", project: "shop-api", value: { sid: "s1", tool: "opencode" } });
        expect(["Harness", "Model", "Effort"].map(picked)).toEqual(["opencode", "default", "default"]);
        expect(within(dialog()).getByText("The chat goes on in a new session of opencode.")).toBeTruthy();
        expect(within(dialog()).queryByText(/cache of the context/)).toBeNull();
        await pick("Model", "acme/large");

        service.histories["opencode-2"] = history([], { model: "acme/large", previous: "s1" });
        chat.text = "and one more thing";
        await fireEvent.click(change());
        await settle();
        expect(service.actions.at(-1)).toEqual(
          { action: "session_model", project: "shop-api", value: { sid: "s1", tool: "opencode", task: "search-suggest", model: "acme/large", effort: "" } });
        expect([chat.sid, chat.text]).toEqual(["opencode-2", "and one more thing"]);
        expect(chat.earlier.map(({ sid }) => sid)).toEqual(["s1"]);
        expect(screen.queryByRole("dialog")).toBeNull();
        expect(document.activeElement).toBe(screen.getByRole("textbox", { name: "Message to the session" }));
      });

      test("the way back to the own one shows what is in force", async () => {
        await openWindow({}, lists);
        await pick("Harness", "opencode");
        await settle();
        await pick("Harness", "Claude Code");
        await settle();
        expect(["Harness", "Model", "Effort"].map(picked)).toEqual(["Claude Code", "Opus", "high"]);
        expect(change().disabled).toBe(true);
      });

      test("a late answer for a harness that is no longer picked changes nothing", async () => {
        let answer = (_: object) => undefined as void;
        await openWindow({}, (body) => (body.action === "session_models" && body.value.tool ? new Promise((resolve) => (answer = resolve)) : lists(body)));
        await pick("Harness", "opencode");
        expect(within(dialog()).getByText(/Loading the list of models/)).toBeTruthy();
        await pick("Harness", "Claude Code");
        await settle();
        answer(OPENCODE);
        await settle();
        expect(["Harness", "Model"].map(picked)).toEqual(["Claude Code", "Opus"]);
      });

      test("its lists do not come: the own one can still be picked", async () => {
        await openWindow({}, (body) => (body.value.tool ? refuse("exit code 1", 500) : lists(body)));
        await pick("Harness", "opencode");
        await settle();
        expect(within(dialog()).getByRole("alert").textContent).toContain("exit code 1");
        await pick("Harness", "Claude Code");
        await settle();
        expect(picked("Model")).toBe("Opus");
      });

      test.each([["has not come yet", () => new Promise<object>(() => undefined)], ["has failed", () => refuse("no such action", 400)]] as const)(
        "the list of harnesses %s: the model of this one can be changed", async (_, tools) => {
          await openWindow({}, (body) => (body.action === "session_tools" ? tools() : lists(body)));
          await fireEvent.click(list("Harness"));
          expect(offered()).toEqual(["Claude Code"]);
          await pick("Model", "Sonnet");
          await fireEvent.click(change());
          await settle();
          expect(service.actions.at(-1)).toMatchObject({ action: "session_model", value: { sid: "s1", model: "sonnet", effort: "high" } });
        });

      test.each([
        ["a refusal", () => refuse("a message waits"), "a message waits"],
        ["the demo", () => ({ notice: "the action was not run" }), "the action was not run"],
      ] as const)("%s leaves the chat in its session and the window with what is picked", async (_, answer, why) => {
        await openWindow({}, (body) => (body.action === "session_model" ? answer() : lists(body)));
        await pick("Harness", "opencode");
        await settle();
        await pick("Effort", "max");
        await fireEvent.click(change());
        await settle();
        expect(toasts.text).toBe(`The chat did not move to the other harness: ${why}`);
        expect(chat.sid).toBe("s1");
        expect(["Harness", "Effort"].map(picked)).toEqual(["opencode", "max"]);
        expect(change().disabled).toBe(false);
      });
    });

    test("a chat that never had a model has the button; a read-only one shows only the text", async () => {
      await open(history([]));
      expect(footer(/^default model$/)).toBeTruthy();
      chat.readOnly = true;
      await tick();
      expect(screen.queryByText("default model")).toBeNull();
      chat.status = { ...chat.status!, model: "opus" };
      await tick();
      expect(screen.getByText("opus")).toBeTruthy();
      expect(screen.queryByRole("button", { name: /opus/ })).toBeNull();
    });
  });

  describe("quoting selected text in messages", () => {
    const field = () => screen.getByRole<HTMLTextAreaElement>("textbox", { name: "Message to the session" });
    const quoteButton = () => screen.queryByRole("button", { name: "Quote" });

    function selectNodeText(node: Node, text: string, collapsed = false) {
      const rect = { left: 120, top: 180, right: 320, bottom: 200, width: 200, height: 20, x: 120, y: 180, toJSON: () => ({}) } as DOMRect;
      const range = {
        startContainer: node,
        endContainer: node,
        commonAncestorContainer: node,
        getBoundingClientRect: () => rect,
      } as unknown as Range;
      const removeAllRanges = vi.fn();
      const selection = {
        isCollapsed: collapsed,
        rangeCount: 1,
        toString: () => text,
        getRangeAt: () => range,
        removeAllRanges,
      } as unknown as Selection;
      vi.spyOn(window, "getSelection").mockReturnValue(selection);
      document.dispatchEvent(new Event("selectionchange"));
      return { removeAllRanges };
    }

    test("selecting text in agent and user messages shows Quote, appends Markdown blockquote, and focuses the composer", async () => {
      await open(history([
        event({ kind: "turn_start" }),
        event({ kind: "text", text: "First line\nSecond line" }),
        event({ kind: "user", text: "My own message", source: "panel" }),
      ], { status: "idle" }));

      const agentText = screen.getByText(/First line/).firstChild!;
      const { removeAllRanges } = selectNodeText(agentText, "First line\nSecond line");
      await tick();

      const btn = quoteButton();
      expect(btn).not.toBeNull();
      // Mounting the popover must not steal focus from the selection
      expect(document.activeElement).not.toBe(btn);

      await fireEvent.click(btn!);
      await tick();
      expect(removeAllRanges).toHaveBeenCalledOnce();
      expect(quoteButton()).toBeNull();
      expect(field().value).toBe("> First line\n> Second line\n\n");
      expect(document.activeElement).toBe(field());
      expect(field().selectionStart).toBe(field().value.length);

      // Selecting text in an own user message appends after existing composer text without redundant blank lines
      const ownText = screen.getByText("My own message").firstChild!;
      selectNodeText(ownText, "own message");
      await tick();
      expect(quoteButton()).not.toBeNull();
      await fireEvent.click(quoteButton()!);
      await tick();
      expect(field().value).toBe("> First line\n> Second line\n\n> own message\n\n");
      expect(document.activeElement).toBe(field());
    });

    test("quoting appends at the end and preserves a pre-blur selection in the composer", async () => {
      await open(history([event({ kind: "text", text: "Agent reply" })], { status: "idle" }));
      const area = field();
      area.focus();
      await tick();
      area.setRangeText("keep this selected", 0, area.value.length, "end");
      await fireEvent(area, new InputEvent("input", { inputType: "insertText", bubbles: true }));
      area.setSelectionRange(5, 18);
      await fireEvent(document, new Event("selectionchange"));
      area.blur();
      await tick();

      const agentText = screen.getByText("Agent reply").firstChild!;
      selectNodeText(agentText, "Agent reply");
      await tick();
      await fireEvent.click(quoteButton()!);
      await tick();

      expect(area.value).toBe("keep this selected\n\n> Agent reply\n\n");
      expect(document.activeElement).toBe(area);
      expect(area.selectionStart).toBe(area.value.length);
    });

    test("does not show Quote in read-only chats, collapsed selections, non-quotable DOM, or after scrolling", async () => {
      await open(history([
        event({ kind: "turn_start" }),
        event({ kind: "user", text: "editable", source: "panel" }),
        event({ kind: "text", text: "Agent words" }),
        event({ kind: "turn_end", reason: "interrupted" }),
      ], { status: "idle", edit: { turn: 1, rewind: true } }));

      // Collapsed selection
      const agentText = screen.getByText("Agent words").firstChild!;
      selectNodeText(agentText, "", true);
      await tick();
      expect(quoteButton()).toBeNull();

      // Selection outside quotable message (role header)
      const header = screen.getByText("Worker").firstChild!;
      selectNodeText(header, "Worker");
      await tick();
      expect(quoteButton()).toBeNull();

      // Selection inside own-message Edit button
      const editBtn = screen.getByRole("button", { name: "Edit" });
      selectNodeText(editBtn.firstChild!, "Edit");
      await tick();
      expect(quoteButton()).toBeNull();

      // Selection inside inline OwnMessage edit textarea
      await fireEvent.click(editBtn);
      await tick();
      const inlineEditor = screen.getByRole<HTMLTextAreaElement>("textbox", { name: "Text of the message" });
      selectNodeText(inlineEditor, "editable");
      await tick();
      expect(quoteButton()).toBeNull();
      await fireEvent.keyDown(inlineEditor, { key: "Escape" });
      await tick();

      // Valid selection hides on scroll
      selectNodeText(agentText, "Agent");
      await tick();
      expect(quoteButton()).not.toBeNull();
      await fireEvent.scroll(screen.getByRole("log"));
      await tick();
      expect(quoteButton()).toBeNull();

      // Valid selection hides when switching session (chat.sid changes)
      selectNodeText(agentText, "Agent");
      await tick();
      expect(quoteButton()).not.toBeNull();
      service.histories.s2 = history([event({ kind: "text", text: "Other session" })], { status: "idle" });
      chat.bind("s2");
      await tick();
      expect(quoteButton()).toBeNull();
      await settle();

      // Read-only chat suppresses Quote
      const otherText = screen.getByText("Other session").firstChild!;
      chat.readOnly = true;
      await tick();
      selectNodeText(otherText, "Other");
      await tick();
      expect(quoteButton()).toBeNull();
    });
  });
});

test.each(["Escape", "backdrop", "button"])("a pasted picture closes by the %s and gives the focus back", async (way) => {
  const before = document.createElement("textarea");
  document.body.append(before);
  before.focus();
  const onclose = vi.fn();
  const { unmount } = render(Lightbox, { src: "data:image/png;base64,", name: "[Image #1]", onclose });
  const dialog = screen.getByRole("dialog", { name: "[Image #1]" });
  await fireEvent.mouseDown(screen.getByRole("img"));
  expect(onclose).not.toHaveBeenCalled();
  if (way === "Escape") await fireEvent.keyDown(document.activeElement!, { key: "Escape" });
  else if (way === "backdrop") await fireEvent.mouseDown(dialog);
  else await fireEvent.click(screen.getByRole("button", { name: "Close" }));
  expect(onclose).toHaveBeenCalledOnce();
  unmount();
  expect(document.activeElement).toBe(before);
});

describe("PlanQuestionsCard", () => {
  test("single question submits trimmed text and clears draft on success", async () => {
    const onsend = vi.fn(async () => null);
    render(PlanQuestionsCard, {
      questions: ["Which cleanup mode?"],
      pr: { number: 61, url: "https://example.com/pull/61" },
      onsend,
    });
    const field = screen.getByRole<HTMLTextAreaElement>("textbox", { name: "Answer to the planner's question" });
    await fireEvent.input(field, { target: { value: "  Keep files  " } });
    await fireEvent.click(screen.getByRole("button", { name: "Answer" }));
    await settle();
    expect(onsend).toHaveBeenCalledWith("Keep files");
    expect(field.value).toBe("");
  });

  test("multiple questions: per-question Decide yourself fills field, Answer formats numbered lines, global Decide yourself sends immediately", async () => {
    const onsend = vi.fn(async () => null);
    render(PlanQuestionsCard, {
      questions: ["Sync endpoint?", "Retention window?"],
      onsend,
    });
    const first = screen.getByRole<HTMLTextAreaElement>("textbox", { name: "Answer to question 1" });
    const second = screen.getByRole<HTMLTextAreaElement>("textbox", { name: "Answer to question 2" });
    await fireEvent.input(first, { target: { value: "Move to /sync/queue" } });
    // Only question 2 still has a per-question "Decide yourself" button, plus the footer global button.
    const decideButtons = screen.getAllByRole("button", { name: "Decide yourself" });
    await fireEvent.click(decideButtons[0]!);
    expect(second.value).toBe("Decide yourself");
    expect(onsend).not.toHaveBeenCalled();

    await fireEvent.click(screen.getByRole("button", { name: "Answer" }));
    await settle();
    expect(onsend).toHaveBeenCalledWith("1. Move to /sync/queue\n2. Decide yourself");

    // Global "Decide yourself" sends immediately.
    await fireEvent.click(screen.getAllByRole("button", { name: "Decide yourself" }).at(-1)!);
    await settle();
    expect(onsend).toHaveBeenLastCalledWith("Decide yourself");
  });

  test("preserves typed drafts across same-content prop refreshes and on send error", async () => {
    const onsend = vi.fn<(_: string) => Promise<string | null>>(async () => "The message was not sent: offline");
    const { rerender } = render(PlanQuestionsCard, {
      questions: ["Which index?"],
      onsend,
    });
    const field = screen.getByRole<HTMLTextAreaElement>("textbox", { name: "Answer to the planner's question" });
    await fireEvent.input(field, { target: { value: "New index" } });

    // Simulate store.state replacement with a fresh array instance containing the same question.
    await rerender({ questions: ["Which index?"], onsend });
    expect(field.value).toBe("New index");

    await fireEvent.click(screen.getByRole("button", { name: "Answer" }));
    await settle();
    expect(screen.getByRole("alert").textContent).toBe("The message was not sent: offline");
    expect(field.value).toBe("New index");
  });

  test("updating and readOnly states hide inputs and buttons", () => {
    const { unmount } = render(PlanQuestionsCard, { questions: ["Which index?"], updating: true });
    expect(screen.getByRole("status").textContent).toContain("updating the plan");
    expect(screen.queryByRole("textbox")).toBeNull();
    expect(screen.queryByRole("button", { name: "Answer" })).toBeNull();
    unmount();

    render(PlanQuestionsCard, { questions: ["Which index?"], readOnly: true });
    expect(screen.queryByRole("textbox")).toBeNull();
    expect(screen.queryByRole("button", { name: "Answer" })).toBeNull();
  });
});
