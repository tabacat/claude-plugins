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
    localStorage.setItem("aiflow.consoles", JSON.stringify({ tabs: [], mode: "tabs" }));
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
      expect(screen.getByRole("button", { name: "Continue the session" })).toBeTruthy();
      await fireEvent.input(field(), { target: { value: "go on" } });
      expect(screen.queryByRole("button", { name: "Continue the session" })).toBeNull();
      await fireEvent.click(screen.getByRole("button", { name: "Send" }));
      await settle();
      expect(service.actions).toContainEqual(expect.objectContaining({ action: "session_send" }));
    });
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
    const dock = async (task: string, where = "Dock at the bottom") => {
      await fireEvent.contextMenu(inStrip(task));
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
      expect(document.querySelector("[data-dock-panel=tabs]")!.textContent).toContain("2");

      await fireEvent.contextMenu(titleOf(CSV)!);
      expect(items().slice(0, 2)).toEqual(["Pin", "Back into “Tabs”"]);
      expect(items()).not.toContain("Close other tabs");
      await menuItem("Back into “Tabs”");
      await settle(20);
      expect(titleOf(CSV)).toBeNull();
      expect(names()).toEqual([CART, DARK, CSV]);
      expect(inStrip(CSV).getAttribute("aria-selected")).toBe("true");
      await fireEvent.contextMenu(inStrip(CSV));
      expect(items().slice(0, 2)).toEqual(["Close other tabs", "Pin"]);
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
      const board = document.querySelector<HTMLElement>(".centre")!;
      const { layout } = service.panel.ui;
      await fireEvent.click(within(bodyOf(CSV)).getByRole("button", { name: "Expand the console over the board" }));
      expect([board.hidden, onScreen()]).toEqual([true, [CART, CSV]]);
      await fireEvent.contextMenu(titleOf(CSV)!);
      expect(items()).toEqual(["Pin"]);
      await fireEvent.keyDown(document.activeElement!, { key: "Escape" });
      await fireEvent.click(within(bodyOf(CSV)).getByRole("button", { name: "Bring the board back" }));
      expect([board.hidden, service.panel.ui.layout]).toEqual([false, layout]);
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

  test("the server has no console and opens no connection", async () => {
    service = new Service({ mode: "server" });
    render(Frame, { panel: service.panel });
    await settle(500);
    expect(document.querySelector("[data-console]")?.textContent ?? "").toBe("");
    expect(screen.queryByRole("tablist", { name: "Consoles" })).toBeNull();
    openSession(service.panel, "shop-api", "cache-cart-totals");
    openProjectChat(service.panel, "shop-api");
    openCoordinator(service.panel);
    await settle(3000);
    expect(openedSession(service.panel, "shop-api", "cache-cart-totals")).toBe("");
    expect(service.calls.filter((call) => call.route.startsWith("POST "))).toEqual([]);
    expect(service.connections.channels).toBe(0);
    expect(service.connections.sockets).toHaveLength(0);
    expect(service.calls.some((call) => ["GET /api/terminals", "POST /api/panel-log"].includes(call.route))).toBe(false);
  });
});

describe("the chat", () => {
  let service: Service;
  let chat: Chat;
  async function open(record = chatFixture()) {
    service = new Service();
    service.histories.s1 = record;
    chat = new Chat(service.panel, "shop-api", "search-suggest");
    chat.setLive(true);
    chat.bind("s1");
    render(ChatView, { chat, role: "worker" });
    await settle();
  }
  afterEach(() => chat.stop());
  const come = async (one: ReturnType<typeof event>) => {
    service.connections.openStreams[0]!.event("event", one);
    await tick();
  };

  test("a read-only chat has no input, no answer buttons and no threshold", async () => {
    await open();
    chat.readOnly = true;
    chat.status = { ...chat.status!, queued: [{ id: "m1", text: "a message of the queue" }] };
    await tick();
    expect(screen.queryByRole("button", { name: "Take back" })).toBeNull();
    expect(screen.getByText("The queue leads the reviewer: view only")).toBeTruthy();
    expect(screen.queryByRole("textbox")).toBeNull();
    expect(screen.queryAllByRole("radio")).toEqual([]);
    expect(screen.queryByRole("button", { name: /Answer|Next|Send|Continue/ })).toBeNull();
    await fireEvent.click(screen.getByRole("button", { name: /context \d+%/ }));
    expect(within(screen.getByRole("dialog")).queryByRole("radiogroup")).toBeNull();
    await chat.send();
    expect(service.actions).toEqual([]);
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
    expect(screen.getAllByText("Coordinator · the aiflow queue")).toHaveLength(1);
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
      service.connections.openStreams[0]!.event("session", { status: "idle", edit: { turn: 1, rewind: true } });
      await tick();
      expect(button()).not.toBeNull();
      service.connections.openStreams[0]!.event("session", { status: "running", edit: null });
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

    test("text stays a paste of text, also with its picture beside it", async () => {
      await open(history([], { status: "running" }));
      expect(await paste([], "hello")).toBe(true);
      expect(await paste([picture()], "hello")).toBe(true);
      expect(chat.files).toEqual([]);
    });
  });

  test("a message that waits is taken back into the input field", async () => {
    await open(history([], { status: "running", queued: [{ id: "m1", text: "first" }, { id: "m2", text: "second" }] }));
    const field = screen.getByRole<HTMLTextAreaElement>("textbox", { name: "Message to the session" });
    const feed = within(screen.getByRole("log"));
    expect(feed.getByText("second")).toBeTruthy(); // a message of the feed, like the sent ones
    await fireEvent.input(field, { target: { value: "draft" } });
    await fireEvent.click(feed.getAllByRole("button", { name: "Take back" })[0]!);
    await settle();
    expect(service.actions).toMatchObject([{ action: "session_unsend", value: { id: "m1" } }]);
    expect(field.value).toBe("first\ndraft");
    expect(screen.queryByText("first")).toBeNull();
    expect(screen.getByText("second")).toBeTruthy();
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
      expect(feed.getAllByRole("button", { name: "Take back" })).toHaveLength(2);
      await fireEvent.click(feed.getByRole("button", { name: "Send now" }));
      await settle();
      expect(service.actions).toMatchObject([{ action: "session_continue" }]);
    });

    test("a limit that ends on another day names the day", async () => {
      vi.useFakeTimers({ toFake: ["Date"], now: new Date(2026, 4, 10, 15, 0) });
      await held(new Date(2026, 4, 13, 9, 30).toISOString());
      expect(screen.getByText(/Will be sent .*13.* at 0?9:30/)).toBeTruthy();
    });

    test("when aiflow has stopped trying, the limit is still in force and the button stays", async () => {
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
    expect(feed.queryByRole("button", { name: "Take back" })).toBeNull();
    const stream = service.connections.openStreams[0]!;
    stream.event("event", event({ kind: "turn_start" }));
    stream.event("event", event({ kind: "user", text: "look at the tests", source: "panel", messages: ["p1"] }));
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
