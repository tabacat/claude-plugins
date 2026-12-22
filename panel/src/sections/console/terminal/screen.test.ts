import { afterEach, beforeEach, describe, expect, test, vi } from "vitest";
import { FakeConnections } from "../../../fixtures/connections.ts";
import { resetPage, settle } from "../testing/service.ts";
import { page, terminals } from "../testing/xterm.ts";
import { Screen, type ScreenOwner } from "./screen.ts";

vi.mock("./xterm.ts", () => import("../testing/xterm.ts"));

let connections: FakeConnections;
let screen: Screen;
let running: boolean;
const showImage = vi.fn();

beforeEach(() => {
  resetPage();
  connections = new FakeConnections();
  running = true;
  showImage.mockReset();
  const owner: ScreenOwner = {
    connections, token: "t", running: () => running, shown: () => true, keepsScreen: () => false, ready: () => undefined, opened: () => undefined,
    exited: () => (running = false), closed: () => undefined, openLink: () => undefined, showImage,
  };
  screen = new Screen(owner);
  document.body.append(screen.host);
});
afterEach(() => {
  screen.dispose();
  vi.unstubAllGlobals();
  vi.useRealTimers();
});

const term = () => terminals[0]!;
const socket = () => connections.openSockets[0]!;
async function connect(id = "t1") {
  const connecting = screen.connect(id);
  await settle();
  await connecting;
  socket().accept();
}

test("the socket opens for the terminal, and the program takes the size of the active window", async () => {
  await connect("a/b");
  expect(socket().path).toBe("/api/terminal/a%2Fb/ws?token=t");
  expect(socket().sent.at(-1)).toEqual({ type: "resize", cols: 100, rows: 30, claim: true });
});

test("what the user types goes to the program while it runs", async () => {
  await connect();
  socket().sent.length = 0;
  term().type("ы");
  running = false;
  term().type("x");
  expect(socket().sent).toEqual(["ы"]);
});

test("a new connection starts from an empty screen, and the old one is closed", async () => {
  await connect();
  socket().message("old\x1b[3");
  await connect("t2");
  expect(connections.openSockets).toHaveLength(1);
  socket().message("new");
  expect(term().text).toBe("new");
  expect(terminals).toHaveLength(1);
});

test("a tab that closed while xterm.js was loading leaves nothing", async () => {
  const connecting = screen.connect("t1");
  screen.dispose();
  await settle();
  await connecting;
  expect(connections.sockets).toHaveLength(0);
  expect(terminals.every((one) => one.disposed)).toBe(true);
});

test("xterm.js that did not load is tried again", async () => {
  page.fails = true;
  await expect(screen.connect("t1")).rejects.toThrow();
  page.fails = false;
  await connect();
  expect(connections.openSockets).toHaveLength(1);
});

describe("the size with two windows", () => {
  test("a window that is not the owner shows the size of the program and tells its own one time", async () => {
    await connect();
    socket().sent.length = 0;
    page.cols = 90;
    socket().message({ type: "size", cols: 120, rows: 40, owner: false });
    screen.fit();
    expect([term().cols, term().rows]).toEqual([120, 40]);
    expect(socket().sent).toEqual([{ type: "resize", cols: 90, rows: 30 }]);
  });

  test("the window that becomes active takes the size back", async () => {
    await connect();
    socket().message({ type: "size", cols: 120, rows: 40, owner: false });
    screen.claim();
    expect(socket().sent.at(-1)).toEqual({ type: "resize", cols: 100, rows: 30, claim: true });
    socket().message({ type: "size", cols: 100, rows: 30, owner: true });
    expect([term().cols, term().rows]).toEqual([100, 30]);
    page.rows = 50; // its window grows
    screen.fit();
    expect(socket().sent.at(-1)).toEqual({ type: "resize", cols: 100, rows: 50 });
  });

  test("a hidden terminal sends no size, and one that has ended keeps its own", async () => {
    await connect();
    socket().sent.length = 0;
    const place = document.createElement("div");
    place.hidden = true;
    document.body.append(place);
    place.append(screen.host);
    page.cols = 50;
    screen.fit();
    screen.claim();
    place.hidden = false;
    socket().message({ type: "exit", code: 0 });
    screen.fit();
    expect(socket().sent).toEqual([]);
    expect(term().cols).toBe(100);
  });
});

describe("pasted images", () => {
  const altV = () => term().key(new KeyboardEvent("keydown", { code: "KeyV", altKey: true }));
  const image = { types: ["text/html", "image/png"], getType: async () => new Blob(["picture"], { type: "image/png" }) };
  const clipboard = (read: () => Promise<unknown>) => vi.stubGlobal("navigator", Object.create(navigator, { clipboard: { value: { read } } }));

  test("Alt+V keeps the picture, and its mark opens it", async () => {
    clipboard(async () => [image]);
    await connect();
    expect(altV()).toBe(true); // the program gets the key too
    await settle(100);
    socket().message("look at [Image #1] and [Image #2]");
    const links = term().links();
    expect(links.map((link) => link.text)).toEqual(["[Image #1]"]);
    links[0]!.activate();
    expect(showImage).toHaveBeenCalledWith("data:image/png;base64,cGljdHVyZQ==", "[Image #1]");
  });

  test("without a permission or a picture the mark stays text", async () => {
    clipboard(async () => { throw new DOMException("no", "NotAllowedError"); });
    await connect();
    altV();
    clipboard(async () => [{ types: ["text/plain"] }]);
    altV();
    await settle(100);
    socket().message("[Image #1]");
    expect(term().links()).toEqual([]);
  });

  test("the last 20 stay", async () => {
    clipboard(async () => [image]);
    await connect();
    for (let i = 0; i < 21; i++) {
      altV();
      await settle(100);
    }
    socket().message("[Image #1] [Image #2] [Image #21]");
    expect(term().links().map((link) => link.text)).toEqual(["[Image #2]", "[Image #21]"]);
  });

  test("a tab that closes while the picture is read keeps nothing", async () => {
    clipboard(async () => [image]);
    await connect();
    altV();
    screen.dispose();
    await settle(100);
    term().text = "[Image #1]";
    expect(term().links()).toEqual([]);
  });
});

test("the cursor hides only when the program does not show it again", async () => {
  await connect();
  const { csi } = term();
  expect(csi.l!([25])).toBe(true);
  csi.h!([25]);
  await settle(2000);
  expect(term().text).toBe("");
  csi.l!([25]);
  await settle(1000);
  expect(term().text).toBe("\x1b[?25;9999l");
  expect(csi.l!([25, 9999])).toBe(false); // now xterm hides it
});
