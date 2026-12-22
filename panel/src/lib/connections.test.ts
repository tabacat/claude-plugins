import { afterEach, expect, test, vi } from "vitest";
import { browserConnections } from "./connections.ts";

afterEach(() => vi.unstubAllGlobals());

test("a stream that breaks is closed: the browser must not go on from an old place", () => {
  const sources: (EventTarget & { onerror: (() => void) | null; closed: boolean })[] = [];
  vi.stubGlobal("EventSource", class extends EventTarget {
    onerror = null;
    closed = false;
    constructor() { super(); sources.push(this); }
    close() { this.closed = true; }
  });
  const listener = { event: vi.fn(), failed: vi.fn() };
  const stream = browserConnections.stream("/api/x", ["event"], listener);
  sources[0]!.dispatchEvent(new MessageEvent("event", { data: "1" }));
  sources[0]!.dispatchEvent(new MessageEvent("other", { data: "2" }));
  expect(listener.event.mock.calls).toEqual([["event", "1"]]);
  sources[0]!.onerror!();
  expect([sources[0]!.closed, listener.failed.mock.calls.length]).toEqual([true, 1]);
  stream.close();
  expect(sources[0]!.onerror).toBeNull();
});

test("a socket sends only while it is open, and after `close` nobody hears it", () => {
  const sockets: { url: URL; readyState: number; sent: unknown[]; onopen: (() => void) | null; onclose: (() => void) | null; onmessage: ((event: { data: unknown }) => void) | null }[] = [];
  vi.stubGlobal("WebSocket", class {
    static OPEN = 1;
    readyState = 0;
    sent: unknown[] = [];
    onopen = null;
    onclose = null;
    onmessage = null;
    url: URL;
    constructor(url: URL) { this.url = url; sockets.push(this); }
    send(data: unknown) { this.sent.push(data); }
    close() {}
  });
  const listener = { opened: vi.fn(), message: vi.fn(), closed: vi.fn() };
  const socket = browserConnections.socket("/api/ws?token=t", listener);
  const [real] = sockets;
  expect(real!.url.href).toBe(`ws://${location.host}/api/ws?token=t`);
  socket.send("early");
  real!.readyState = 1;
  socket.send("now");
  expect(real!.sent).toEqual(["now"]);
  real!.onmessage!({ data: "text" });
  real!.onmessage!({ data: Uint8Array.of(1).buffer });
  expect(listener.message.mock.calls).toEqual([["text"], [Uint8Array.of(1)]]);
  socket.close();
  expect([real!.onopen, real!.onclose, real!.onmessage]).toEqual([null, null, null]);
});
