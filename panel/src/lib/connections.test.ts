import { afterEach, expect, test, vi } from "vitest";
import { browserConnections } from "./connections.ts";

afterEach(() => vi.unstubAllGlobals());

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
