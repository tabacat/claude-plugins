// Connections that a test or a story drives by hand: what the page opened, what it sent, and what comes to it.
import type { Connections } from "../lib/connections.ts";

export interface FakeStream {
  path: string;
  open: boolean;
  event(name: "event" | "session", data: object): void;
  fail(): void;
}

export interface FakeSocket {
  path: string;
  open: boolean;
  /** JSON messages as objects, bytes as text. */
  sent: unknown[];
  accept(): void;
  /** An object goes as a JSON message, a text as the bytes of the program. */
  message(data: object | string | Uint8Array): void;
  /** The service or the network closes it. */
  drop(): void;
}

export class FakeConnections implements Connections {
  readonly streams: FakeStream[] = [];
  readonly sockets: FakeSocket[] = [];
  /** What the page has posted to the other windows. */
  posted: Record<string, unknown>[] = [];
  /** Another window: it can answer what the page posts. */
  onpost: (message: Record<string, unknown>) => void = () => undefined;
  channels = 0;
  readonly #listeners = new Set<(message: unknown) => void>();

  get openStreams(): FakeStream[] {
    return this.streams.filter((stream) => stream.open);
  }
  get openSockets(): FakeSocket[] {
    return this.sockets.filter((socket) => socket.open);
  }

  /** A message of another window. */
  receive(message: object): void {
    for (const listener of this.#listeners) listener(message);
  }

  stream: Connections["stream"] = (path, _names, listener) => {
    const stream: FakeStream = {
      path,
      open: true,
      event: (name, data) => { if (stream.open) listener.event(name, JSON.stringify(data)); },
      fail: () => {
        if (!stream.open) return;
        stream.open = false;
        listener.failed();
      },
    };
    this.streams.push(stream);
    return { close: () => { stream.open = false; } };
  };

  socket: Connections["socket"] = (path, listener) => {
    let accepted = false;
    const socket: FakeSocket = {
      path,
      open: true,
      sent: [],
      accept: () => {
        accepted = true;
        listener.opened();
      },
      message: (data) => {
        if (!socket.open) return;
        listener.message(typeof data === "string" ? new TextEncoder().encode(data) : data instanceof Uint8Array ? data : JSON.stringify(data));
      },
      drop: () => {
        if (!socket.open) return;
        socket.open = false;
        listener.closed();
      },
    };
    this.sockets.push(socket);
    return {
      send: (data) => { if (accepted && socket.open) socket.sent.push(typeof data === "string" ? JSON.parse(data) : new TextDecoder().decode(data)); },
      close: () => { socket.open = false; },
    };
  };

  channel: Connections["channel"] = (_name, onmessage) => {
    this.channels++;
    this.#listeners.add(onmessage);
    return {
      post: (message) => {
        this.posted.push(message as Record<string, unknown>);
        this.onpost(message as Record<string, unknown>);
      },
      close: () => {
        this.channels--;
        this.#listeners.delete(onmessage);
      },
    };
  };
}
